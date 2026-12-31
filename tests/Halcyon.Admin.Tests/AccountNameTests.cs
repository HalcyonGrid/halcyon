using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// An account's name wherever the tool takes an account's id: a value that is not a UUID is looked up with <c>GET /v1/users?name=</c> and filtered to the account whose
    /// name is exactly it (how the grid matches a name at login: composed text, and case does not matter). The fake server answers the search the way the real one does
    /// (a beginning of a first and a last name, a page at a time, with <c>next</c>).
    /// </summary>
    [TestFixture]
    public sealed class AccountNameTests
    {
        private static readonly string Token = new string('a', 64);
        private static readonly Guid JaneId = Guid.Parse("123e4567-e89b-12d3-a456-426614174000");
        private static readonly Guid OtherId = Guid.Parse("223e4567-e89b-12d3-a456-426614174000");

        private static Dictionary<string, string> Shell() => new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701", ["HALCYON_ADMIN_TOKEN"] = Token };

        private sealed record Account(Guid Id, string First, string Last);

        private static string Json(Account a) => JsonSerializer.Serialize(new { id = a.Id, firstName = a.First, lastName = a.Last, name = a.First + " " + a.Last, email = "", state = "active" });

        private static string Answer(Guid id) => "{\"id\":\"" + id + "\",\"firstName\":\"Jane\",\"lastName\":\"Doe\",\"email\":\"\",\"state\":\"active\"}";

        private static string Outcome(Guid id) => "{\"id\":\"" + id + "\",\"changed\":true,\"state\":\"blocked\",\"revoked\":true,\"revocation\":\"applied\",\"note\":\"n\"}";

        private static bool IsSearch(HttpRequestMessage request) => request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == "/v1/users";

        /// <summary>The server of the account search: the beginning of a first and a last name (or of either, for one word), a page at a time in the order given, then <paramref name="other"/> for any other route.</summary>
        private static RecordingHandler Server(IReadOnlyList<Account> accounts, Func<HttpRequestMessage, (int, string, Action<HttpResponseMessage>)> other = null)
        {
            return new RecordingHandler(request =>
            {
                if (!IsSearch(request))
                    return other != null ? other(request) : (200, Answer(JaneId), null);

                System.Collections.Specialized.NameValueCollection query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
                string[] words = query["name"].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int limit = int.Parse(query["limit"] ?? "50");
                int offset = int.Parse(query["offset"] ?? "0");
                List<Account> found = accounts.Where(a => words.Length == 1
                    ? a.First.StartsWith(words[0], StringComparison.OrdinalIgnoreCase) || a.Last.StartsWith(words[0], StringComparison.OrdinalIgnoreCase)
                    : a.First.StartsWith(words[0], StringComparison.OrdinalIgnoreCase) && a.Last.StartsWith(words[1], StringComparison.OrdinalIgnoreCase)).ToList();
                List<Account> page = found.Skip(offset).Take(limit).ToList();
                string next = found.Count > offset + limit ? (offset + limit).ToString() : "null";
                return (200, "{\"users\":[" + string.Join(",", page.Select(Json)) + "],\"offset\":" + offset + ",\"limit\":" + limit + ",\"next\":" + next + "}", null);
            });
        }

        private static Account Jane() => new Account(JaneId, "Jane", "Doe");

        private static string Query(string uri, string key) => System.Web.HttpUtility.ParseQueryString(new Uri(uri).Query)[key];

        [Test]
        public async Task AnIdIsStillAnIdAndNoSearchIsMade()
        {
            RecordingHandler handler = Server(new[] { Jane() });

            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", JaneId.ToString() }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent, Has.Count.EqualTo(1));
            Assert.That(handler.Sent[0].Uri, Does.EndWith("/v1/users/" + JaneId));
            Assert.That(result.Error, Is.Empty, "an id is not reported: nothing was resolved");
        }

        [Test]
        public async Task ANotAnIdValueThatIsNotADashedUuidIsAName()
        {
            RecordingHandler handler = Server(new[] { Jane() });

            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", JaneId.ToString("N") }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(1), "the 32 digits without dashes are not an id today either: they are looked up as a name, and no account has it");
            Assert.That(result.Error, Does.Contain("No account is named " + JaneId.ToString("N") + "."));
        }

        [Test]
        public async Task ANameIsSearchedForWithTheAccountSearchAndItsIdIsUsed()
        {
            RecordingHandler handler = Server(new[] { Jane() });

            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", "Jane Doe" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent, Has.Count.EqualTo(2));
            Assert.That(handler.Sent[0].Method, Is.EqualTo("GET"));
            Assert.That(handler.Sent[0].Uri, Does.Contain("/v1/users?"));
            Assert.That(Query(handler.Sent[0].Uri, "name"), Is.EqualTo("Jane Doe"));
            Assert.That(Query(handler.Sent[0].Uri, "limit"), Is.EqualTo("200"));
            Assert.That(Query(handler.Sent[0].Uri, "offset"), Is.EqualTo("0"));
            Assert.That(handler.Sent[0].Authorization, Is.EqualTo("Bearer " + Token));
            Assert.That(handler.Sent[1].Uri, Does.EndWith("/v1/users/" + JaneId));
        }

        [Test]
        public async Task TheResolvedAccountIsSaidOnStandardErrorAndStandardOutputIsWhatTheIdGives()
        {
            CliResult byId = await Cli.Run(Shell(), new[] { "user", "show", JaneId.ToString() }, handler: Server(new[] { Jane() }));
            CliResult byName = await Cli.Run(Shell(), new[] { "user", "show", "Jane Doe" }, handler: Server(new[] { Jane() }));
            CliResult byNameAsJson = await Cli.Run(Shell(), new[] { "user", "show", "Jane Doe", "--json" }, handler: Server(new[] { Jane() }));
            CliResult byIdAsJson = await Cli.Run(Shell(), new[] { "user", "show", JaneId.ToString(), "--json" }, handler: Server(new[] { Jane() }));

            Assert.That(byName.Error, Does.Contain("Jane Doe (" + JaneId + ")"));
            Assert.That(byName.Out, Is.EqualTo(byId.Out));
            Assert.That(byName.Out, Is.Not.Empty);
            Assert.That(byNameAsJson.Out, Is.EqualTo(byIdAsJson.Out));
            Assert.That(byNameAsJson.Error, Does.Contain("Jane Doe (" + JaneId + ")"));
        }

        [Test]
        public async Task TheExactNameIsChosenAmongResultsThatOnlyStartWithIt()
        {
            Account[] accounts =
            {
                new Account(OtherId, "Jane", "Doerr"),
                new Account(Guid.Parse("323e4567-e89b-12d3-a456-426614174000"), "Janet", "Doe"),
                Jane(),
                new Account(Guid.Parse("423e4567-e89b-12d3-a456-426614174000"), "Jane", "Doe2"),
            };
            RecordingHandler handler = Server(accounts);

            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", "Jane Doe" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent[1].Uri, Does.EndWith("/v1/users/" + JaneId));
        }

        [Test]
        public async Task TheSearchIsFollowedPageByPageUntilTheNameIsFound()
        {
            List<Account> accounts = Enumerable.Range(0, 200).Select(i => new Account(Guid.NewGuid(), "Jane", "Doe" + i)).ToList();
            accounts.Add(Jane());
            RecordingHandler handler = Server(accounts);

            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", "Jane Doe" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent, Has.Count.EqualTo(3));
            Assert.That(Query(handler.Sent[0].Uri, "offset"), Is.EqualTo("0"));
            Assert.That(Query(handler.Sent[1].Uri, "offset"), Is.EqualTo("200"));
            Assert.That(handler.Sent[2].Uri, Does.EndWith("/v1/users/" + JaneId));
        }

        [Test]
        public async Task ANextThatDoesNotMoveForwardIsABadAnswerAndNotALoop()
        {
            RecordingHandler handler = new RecordingHandler(_ => (200, "{\"users\":[],\"offset\":0,\"limit\":200,\"next\":0}", null));

            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", "Jane Doe" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("bad_answer"));
            Assert.That(handler.Sent, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task NoAccountOfThatNameIsExitOneAndNothingElseIsSent()
        {
            RecordingHandler handler = Server(new[] { Jane(), new Account(OtherId, "Jane", "Doerr") });

            CliResult result = await Cli.Run(Shell(), new[] { "user", "delete", "Jane Do", "--yes" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("No account is named Jane Do."));
            Assert.That(result.Out, Is.Empty);
            Assert.That(handler.Sent, Has.Count.EqualTo(1), "the search, and no delete");
        }

        [Test]
        public async Task ThreeWordsAreNoAccountsNameAndAreNotSearchedFor()
        {
            RecordingHandler handler = Server(new[] { Jane() });

            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", "Jane Q Doe" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("No account is named Jane Q Doe."));
            Assert.That(handler.Sent, Is.Empty);
        }

        [Test]
        public async Task TwoAccountsOfOneNameAreRefusedWithBothListedAndNothingIsChanged()
        {
            RecordingHandler handler = Server(new[] { Jane(), new Account(OtherId, "Jane", "Doe") });

            CliResult result = await Cli.Run(Shell(), new[] { "user", "block", "Jane Doe" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("Jane Doe (" + JaneId + ")").And.Contain("Jane Doe (" + OtherId + ")"));
            Assert.That(handler.Sent, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task ASingleNameAccountIsFoundByItsFirstNameAlone()
        {
            Guid single = Guid.Parse("523e4567-e89b-12d3-a456-426614174000");
            RecordingHandler handler = Server(new[] { Jane(), new Account(single, "Jane", "Resident") });

            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", "Jane" }, handler: handler);
            CliResult spelled = await Cli.Run(Shell(), new[] { "user", "show", "Jane Resident" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(Query(handler.Sent[0].Uri, "name"), Is.EqualTo("Jane Resident"), "searched as the grid stores it: the last name is Resident");
            Assert.That(handler.Sent[1].Uri, Does.EndWith("/v1/users/" + single));
            Assert.That(result.Error, Does.Contain("Jane Resident (" + single + ")"));
            Assert.That(spelled.Exit, Is.EqualTo(0), spelled.Error);
            Assert.That(handler.Sent[3].Uri, Does.EndWith("/v1/users/" + single));
        }

        [Test]
        public async Task AFirstNameThatIsOnlyAnAccountWithALastNameIsNotASingleNameAccount()
        {
            RecordingHandler handler = Server(new[] { Jane() });

            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", "Jane" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("No account is named Jane."));
        }

        [TestCase("José Müller", "José Müller")]
        [TestCase("山田 太郎", "山田 太郎")]
        [TestCase("José Müller", "José Müller")]
        [TestCase("josé MÜLLER", "José Müller")]
        public async Task ANonAsciiNameIsMatchedAsComposedTextWithoutRegardToCase(string typed, string stored)
        {
            string[] parts = stored.Split(' ');
            Account account = new Account(JaneId, parts[0], parts[1]);
            RecordingHandler handler = Server(new[] { account });

            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", typed }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(Query(handler.Sent[0].Uri, "name"), Is.EqualTo(stored.Normalize(NormalizationForm.FormC)).IgnoreCase, "sent composed, as the grid stores and looks up a name");
            Assert.That(handler.Sent[1].Uri, Does.EndWith("/v1/users/" + JaneId));
            Assert.That(result.Error, Does.Contain(stored + " (" + JaneId + ")"));
        }

        [Test]
        public async Task AnAccentIsNotIgnoredWhenTheNameIsChecked()
        {
            // The grid's search would find José for "Jose" (the database collation ignores accents); the tool takes only an exact name, so it never acts on a near miss.
            RecordingHandler handler = new RecordingHandler(request => IsSearch(request)
                ? (200, "{\"users\":[" + Json(new Account(JaneId, "José", "Müller")) + "],\"offset\":0,\"limit\":200,\"next\":null}", null)
                : (200, Answer(JaneId), null));

            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", "Jose Muller" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("No account is named Jose Muller."));
            Assert.That(handler.Sent, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task ATokenWithoutUsersReadGetsAClearMessageAndNothingElseIsSent()
        {
            RecordingHandler handler = new RecordingHandler(_ => (403, "{\"error\":\"forbidden\",\"message\":\"The token lacks users:read.\"}", null));

            CliResult result = await Cli.Run(Shell(), new[] { "user", "block", "Jane Doe" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(3));
            Assert.That(result.Error, Does.Contain("users:read").And.Contain("id"));
            Assert.That(result.Error, Does.Contain("Jane Doe"));
            Assert.That(handler.Sent, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task AProcessThatServesNoAccountsSaysSo()
        {
            RecordingHandler handler = new RecordingHandler(_ => (404, "{\"error\":\"not_found\",\"message\":\"No such route.\"}", null));

            CliResult result = await Cli.Run(Shell(), new[] { "user", "block", "Jane Doe" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("user server").And.Contain("id"));
        }

        [Test]
        public async Task TheConfirmationOfADestructiveCommandNamesTheAccountAndItsId()
        {
            RecordingHandler handler = Server(new[] { Jane() }, _ => (200, Outcome(JaneId), null));

            CliResult declined = await Cli.Run(Shell(), new[] { "user", "delete", "Jane Doe" }, input: "no\n", terminal: true, handler: handler);

            Assert.That(declined.Exit, Is.EqualTo(2));
            Assert.That(declined.Error, Does.Contain("About to run \"user delete Jane Doe (" + JaneId + ")\""));
            Assert.That(handler.Sent, Has.Count.EqualTo(1), "only the search");

            CliResult accepted = await Cli.Run(Shell(), new[] { "user", "delete", "Jane Doe" }, input: "yes\n", terminal: true, handler: handler);

            Assert.That(accepted.Exit, Is.EqualTo(0), accepted.Error);
            Assert.That(handler.Sent.Last().Method, Is.EqualTo("DELETE"));
            Assert.That(handler.Sent.Last().Uri, Does.EndWith("/v1/users/" + JaneId));
        }

        [Test]
        public async Task TheConfirmationOfACommandWhoseAccountIsAnOptionNamesItToo()
        {
            RecordingHandler handler = Server(new[] { Jane() }, _ => (200, "{\"userId\":\"" + JaneId + "\",\"notValidBefore\":\"2026-12-13T00:00:00Z\"}", null));

            CliResult result = await Cli.Run(Shell(), new[] { "token", "revoke-all", "--user", "Jane Doe" }, input: "yes\n", terminal: true, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Error, Does.Contain("About to run \"token revoke-all --user Jane Doe (" + JaneId + ")\""));
            Assert.That(handler.Sent.Last().Uri, Does.Contain("user=" + JaneId));
        }

        [Test]
        public async Task AConfirmationForAnIdIsWhatItWasBefore()
        {
            RecordingHandler handler = Server(new[] { Jane() }, _ => (200, Outcome(JaneId), null));

            CliResult result = await Cli.Run(Shell(), new[] { "user", "delete", JaneId.ToString() }, input: "yes\n", terminal: true, handler: handler);

            Assert.That(result.Error, Does.Contain("About to run \"user delete " + JaneId + "\": "));
        }

        [Test]
        public async Task TheResetCodeIsPrintedForAnAccountGivenByName()
        {
            RecordingHandler handler = Server(new[] { Jane() }, _ => (200, "{\"code\":\"ABCD-EFGH\",\"expires\":\"2026-12-14T00:00:00Z\"}", null));

            CliResult result = await Cli.Run(Shell(), new[] { "user", "reset-code", "Jane Doe" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Last().Method, Is.EqualTo("POST"));
            Assert.That(handler.Sent.Last().Uri, Does.EndWith("/v1/users/" + JaneId + "/password-reset-code"));
            Assert.That(result.Out, Does.Contain("ABCD-EFGH"));
            Assert.That(result.Out, Does.Not.Contain("Jane"));
        }

        [Test]
        public async Task AnOptionThatNamesAnAccountTakesAName()
        {
            RecordingHandler handler = Server(new[] { Jane() }, _ => (200, "{\"tokens\":[]}", null));

            CliResult result = await Cli.Run(Shell(), new[] { "token", "list", "--user", "Jane Doe" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent[1].Uri, Does.EndWith("/v1/tokens?user=" + JaneId));
        }

        [Test]
        public async Task EachValueOfARepeatedOptionIsResolvedAndAnEmptyOneIsLeftAlone()
        {
            RecordingHandler handler = Server(new[] { Jane() }, _ => (200, "{\"estateId\":1,\"managers\":[],\"added\":[],\"removed\":[],\"revocation\":\"applied\"}", null));

            CliResult named = await Cli.Run(Shell(), new[] { "estate", "set-managers", "1", "--manager", "Jane Doe", "--manager", OtherId.ToString() }, handler: handler);
            Assert.That(named.Exit, Is.EqualTo(0), named.Error);
            Assert.That(handler.Sent, Has.Count.EqualTo(2));
            Assert.That(handler.Sent[1].Body, Does.Contain(JaneId.ToString()).And.Contain(OtherId.ToString()));

            handler.Sent.Clear();
            CliResult empty = await Cli.Run(Shell(), new[] { "estate", "set-managers", "1", "--manager", "" }, handler: handler);
            Assert.That(empty.Exit, Is.EqualTo(0), empty.Error);
            Assert.That(handler.Sent, Has.Count.EqualTo(1), "an empty value is the empty list, not a name");
        }

        [Test]
        public async Task AccessAndRegionCommandsTakeANameToo()
        {
            RecordingHandler handler = Server(new[] { Jane() }, _ => (200, "{\"scopes\":[]}", null));

            CliResult access = await Cli.Run(Shell(), new[] { "access", "show", "Jane Doe" }, handler: handler);
            Assert.That(access.Exit, Is.EqualTo(0), access.Error);
            Assert.That(handler.Sent[1].Uri, Does.EndWith("/v1/users/" + JaneId + "/scopes"));

            handler.Sent.Clear();
            await Cli.Run(Shell(), new[] { "region", "update", "6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c", "--owner-id", "Jane Doe" }, handler: handler);
            Assert.That(handler.Sent[1].Body, Does.Contain(JaneId.ToString()));
        }

        [Test]
        public async Task TheTokenIsAskedForOnceWhenANameNeedsASearch()
        {
            Dictionary<string, string> shell = new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701" };
            int asked = 0;

            CliResult result = await Cli.Run(shell, new[] { "user", "show", "Jane Doe" }, secrets: _ => { asked++; return Token; }, handler: Server(new[] { Jane() }));

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(asked, Is.EqualTo(1));
        }

        [Test]
        public async Task ANameIsResolvedBeforeAPasswordIsAskedFor()
        {
            RecordingHandler handler = Server(new[] { Jane() });
            int asked = 0;

            CliResult result = await Cli.Run(Shell(), new[] { "user", "passwd", "Nobody Here" }, secrets: _ => { asked++; return "a password"; }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(asked, Is.EqualTo(0));
        }
    }
}
