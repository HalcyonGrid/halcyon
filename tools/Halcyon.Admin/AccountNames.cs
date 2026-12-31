using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Admin
{
    /// <summary>An account a name was resolved to: the name as the server shows it, and its id.</summary>
    internal sealed class ResolvedAccount
    {
        public string Name { get; init; }

        public Guid Id { get; init; }

        /// <summary><c>Name (id)</c>: how the tool says which account it acts on.</summary>
        public string Label => Name + " (" + Id.ToString("D") + ")";
    }

    /// <summary>A command line whose account names have been replaced by ids, and which accounts those were.</summary>
    internal sealed class ResolvedLine
    {
        public ParsedCommandLine Line { get; init; }

        /// <summary>Each account a name resolved to, in the order the names were first met.</summary>
        public IReadOnlyList<ResolvedAccount> Accounts { get; init; } = Array.Empty<ResolvedAccount>();

        /// <summary>The line as a confirmation shows it: the accounts that were named as <c>Name (id)</c>, every other word as it was given.</summary>
        public string Describe()
        {
            Dictionary<string, ResolvedAccount> byId = Accounts.ToDictionary(a => a.Id.ToString("D"), StringComparer.Ordinal);
            List<string> words = Line.Positionals.Select(p => byId.TryGetValue(p, out ResolvedAccount account) ? account.Label : CommandLineParser.Safe(p)).ToList();
            foreach (ParamSpec param in Line.Command.Params.Where(p => p.Account && !p.Positional))
            {
                if (!Line.Options.TryGetValue(param.OptionName, out List<string> values))
                    continue;
                foreach (string value in values.Where(byId.ContainsKey))
                    words.Add("--" + param.OptionName + " " + byId[value].Label);
            }
            return string.Join(" ", words);
        }
    }

    /// <summary>
    /// An account's name where the tool takes an account's id. A value that parses as a UUID is an id and is left alone; any other is a name, looked up with the account search
    /// (<c>GET /v1/users?name=</c>, which the user server answers and a token with <c>users:read</c> may call) and filtered to the account whose name is exactly it. Nothing about the
    /// server changes: this is the client doing what an operator would do with <c>user list --name</c> and a pair of eyes.
    /// </summary>
    /// <remarks>
    /// How a name is compared is how the grid compares one at login: the text composed (NFC, so a decomposed spelling is the same name), one or two words (a name is a first name and a
    /// last name; a first name alone is the single-name account, whose last name is stored as Resident), and case does not matter. The grid's database also ignores accents, which this
    /// does not copy: it cannot reproduce a collation, and an operator who types Jose for José is told there is no such account rather than shown the account of a look-alike. The search
    /// only returns the candidates (a beginning of a first and of a last name); the decision is made here, on the whole name.
    /// </remarks>
    internal static class AccountNames
    {
        /// <summary>The last name of a single-name account, as the grid stores it.</summary>
        private const string SingleNameLastName = "Resident";

        private const int PageSize = 200;

        /// <summary>The server's <c>offset</c> goes to 100000, so more pages than this cannot be a real answer.</summary>
        private const int MaxPages = 600;

        private const int MaxSearchLength = 255;

        /// <summary>Whether a value is an id (a dashed UUID, as the tool has always taken); anything else a name argument holds is a name.</summary>
        public static bool IsId(string value) => Guid.TryParseExact(value, "D", out _);

        /// <summary>Replaces each account name in the line by the id of the account that has it. A line with no name in it is returned as it is, and nothing is asked of the server.</summary>
        public static async Task<ResolvedLine> ResolveAsync(ParsedCommandLine line, Credentials credentials, CliEnvironment env, TimeSpan timeout, CancellationToken cancel)
        {
            if (line.Command == null || !line.Command.Params.Any(p => p.Account))
                return new ResolvedLine { Line = line };

            List<string> names = new List<string>();
            foreach (string value in ValuesOf(line))
            {
                if (value.Length > 0 && !IsId(value) && !names.Contains(value))
                    names.Add(value);
            }

            if (names.Count == 0)
                return new ResolvedLine { Line = line };

            Dictionary<string, ResolvedAccount> found = new Dictionary<string, ResolvedAccount>(StringComparer.Ordinal);
            using (ApiClient client = new ApiClient(credentials.BaseUri(), credentials.Token(), env, timeout))
            {
                foreach (string name in names)
                    found[name] = await FindAsync(name, client, cancel);
            }

            // Said once for each account, however many ways it was named, and on standard error: standard output stays what the command prints.
            List<ResolvedAccount> accounts = new List<ResolvedAccount>();
            foreach (string name in names)
            {
                ResolvedAccount account = found[name];
                if (!accounts.Any(a => a.Id == account.Id))
                {
                    accounts.Add(account);
                    env.Error.WriteLine("halcyon-admin: account: " + account.Label);
                }
            }

            return new ResolvedLine { Line = Replace(line, found), Accounts = accounts };
        }

        /// <summary>Every value an account argument or option holds on the line, in the order the table lists them: the positional ones first.</summary>
        private static IEnumerable<string> ValuesOf(ParsedCommandLine line)
        {
            ParamSpec[] positional = line.Command.Params.Where(p => p.Positional).ToArray();
            for (int i = 0; i < positional.Length && i < line.Positionals.Count; i++)
            {
                if (positional[i].Account)
                    yield return line.Positionals[i];
            }

            foreach (ParamSpec param in line.Command.Params.Where(p => p.Account && !p.Positional))
            {
                if (line.Options.TryGetValue(param.OptionName, out List<string> values))
                {
                    foreach (string value in values)
                        yield return value;
                }
            }
        }

        private static ParsedCommandLine Replace(ParsedCommandLine line, Dictionary<string, ResolvedAccount> found)
        {
            string Swap(string value) => found.TryGetValue(value, out ResolvedAccount account) ? account.Id.ToString("D") : value;

            ParamSpec[] positional = line.Command.Params.Where(p => p.Positional).ToArray();
            List<string> positionals = line.Positionals.Select((value, i) => i < positional.Length && positional[i].Account ? Swap(value) : value).ToList();

            Dictionary<string, List<string>> options = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, List<string>> option in line.Options)
            {
                bool account = line.Command.Params.Any(p => p.Account && !p.Positional && p.OptionName == option.Key);
                options[option.Key] = account ? option.Value.Select(Swap).ToList() : new List<string>(option.Value);
            }

            return new ParsedCommandLine { Command = line.Command, Options = options, Positionals = positionals };
        }

        /// <summary>The one account whose name is <paramref name="typed"/>, or the failure that says there is none or more than one.</summary>
        private static async Task<ResolvedAccount> FindAsync(string typed, ApiClient client, CancellationToken cancel)
        {
            if (!TrySplit(typed, out string first, out string last))
                throw NoSuchAccount(typed);

            CommandSpec search = CommandTable.Find("user", "list");
            string path = "/v1/users?name=" + Uri.EscapeDataString(first + " " + last) + "&limit=" + PageSize.ToString(CultureInfo.InvariantCulture) + "&offset=";
            List<ResolvedAccount> matches = new List<ResolvedAccount>();

            int offset = 0;
            for (int page = 0; ; page++)
            {
                if (page >= MaxPages)
                    throw new ApiFailure(200, "bad_answer", "The account search did not end.");

                ApiResponse response;
                try
                {
                    response = await client.SendAsync(new PlannedRequest { Command = search, PathAndQuery = path + offset.ToString(CultureInfo.InvariantCulture) }, cancel);
                }
                catch (ApiFailure e) when (e.Status == 403)
                {
                    throw new ApiFailure(403, "forbidden", "\"" + CommandLineParser.Safe(typed) + "\" is a name, and looking a name up is an account search, which needs the users:read scope; this token lacks it. Give the account's id instead, or use a token with users:read.");
                }
                catch (ApiFailure e) when (e.Status == 404)
                {
                    throw new ApiFailure(404, "not_found", "\"" + CommandLineParser.Safe(typed) + "\" is a name, and the process at this address does not search accounts (the user server does). Point --url at the user server, or give the account's id.");
                }

                JsonObject root;
                try
                {
                    root = JsonNode.Parse(response.Body, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject;
                }
                catch (Exception e) when (e is JsonException || e is ArgumentException || e is InvalidOperationException)
                {
                    root = null;
                }

                if (root == null || !root.TryGetPropertyValue("users", out JsonNode users) || users is not JsonArray rows)
                    throw new ApiFailure(response.Status, "bad_answer", "The server's answer to the account search is not a list of accounts.");

                foreach (JsonNode row in rows)
                {
                    ResolvedAccount account = Match(row, first, last);
                    if (account != null && !matches.Any(m => m.Id == account.Id))
                        matches.Add(account);
                }

                root.TryGetPropertyValue("next", out JsonNode next);
                if (next == null)
                    break;
                if (next is not JsonValue value || !value.TryGetValue(out int following) || following <= offset)
                    throw new ApiFailure(response.Status, "bad_answer", "The account search's answer does not say where its next page starts.");
                offset = following;
            }

            if (matches.Count == 0)
                throw NoSuchAccount(typed);
            if (matches.Count > 1)
                throw new ApiFailure(0, "ambiguous_name", "More than one account is named " + CommandLineParser.Safe(typed) + ": " + string.Join(", ", matches.Select(m => m.Label)) + ". Give the id of the one you mean.");
            return matches[0];
        }

        private static ApiFailure NoSuchAccount(string typed)
        {
            return new ApiFailure(0, "not_found", "No account is named " + CommandLineParser.Safe(typed) + ".");
        }

        /// <summary>
        /// A typed name as the grid's two columns hold one: composed text, one word (a single-name account, whose last name is Resident) or two. A name has no space and no control
        /// character in it and is searched for at no more than the length the server accepts, so anything else is the name of no account and costs no request.
        /// </summary>
        private static bool TrySplit(string typed, out string first, out string last)
        {
            first = last = null;
            string composed;
            try
            {
                composed = typed.Normalize(NormalizationForm.FormC);
            }
            catch (ArgumentException)
            {
                return false;
            }

            string[] words = composed.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 1 || words.Length > 2 || composed.Length > MaxSearchLength || composed.Any(char.IsControl))
                return false;

            first = words[0];
            last = words.Length == 2 ? words[1] : SingleNameLastName;
            return true;
        }

        /// <summary>The account a row of the search is, if its name is the one asked for; a row that is not an account of the shape the API sends is no match.</summary>
        private static ResolvedAccount Match(JsonNode row, string first, string last)
        {
            if (row is not JsonObject account)
                return null;

            string id = StringOf(account, "id");
            string rowFirst = StringOf(account, "firstName");
            string rowLast = StringOf(account, "lastName");
            if (id == null || !Guid.TryParseExact(id, "D", out Guid guid) || rowFirst == null || rowLast == null)
                return null;

            if (!SameName(rowFirst, first) || !SameName(rowLast, last))
                return null;

            string shown = StringOf(account, "name") ?? rowFirst + " " + rowLast;
            return new ResolvedAccount { Id = guid, Name = Text.Clean(shown, 100) };
        }

        private static bool SameName(string stored, string typed)
        {
            try
            {
                return string.Equals(stored.Normalize(NormalizationForm.FormC), typed, StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        private static string StringOf(JsonObject node, string name)
        {
            return node.TryGetPropertyValue(name, out JsonNode value) && value is JsonValue text && text.TryGetValue(out string result) ? result : null;
        }
    }
}
