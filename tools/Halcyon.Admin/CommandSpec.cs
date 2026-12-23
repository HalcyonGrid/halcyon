using System;
using System.Collections.Generic;
using System.Linq;

namespace Halcyon.Admin
{
    /// <summary>Where a command's argument goes in the request.</summary>
    internal enum ParamIn
    {
        /// <summary>A <c>{name}</c> segment of the route; a positional argument on the command line.</summary>
        Path,
        Query,
        /// <summary>A property of the JSON body.</summary>
        Body,
    }

    /// <summary>What a value must be, checked before a request is made (so nothing malformed reaches a URL or a body).</summary>
    internal enum ParamType
    {
        String,
        Integer,
        Boolean,
        /// <summary>The word <c>on</c> or <c>off</c> (a switch), sent as the JSON boolean <c>true</c> or <c>false</c>.</summary>
        OnOff,
        /// <summary>A UUID in its dashed form.</summary>
        Guid,
        /// <summary>The 32 hex characters of a token's identifier (never the token).</summary>
        TokenId,
        /// <summary>A scope name such as <c>users:read</c>.</summary>
        Scope,
        /// <summary>A role template's name: 2 to 32 lower-case letters, digits and dashes.</summary>
        TemplateName,
        /// <summary>A host name or address (letters, digits and <c>. - _ :</c>).</summary>
        Host,
        /// <summary>A repeatable option, sent as a JSON array of strings; each value a scope name or one comma-separated list of them.</summary>
        ScopeList,
        /// <summary>An ISO 8601 date and time.</summary>
        DateTime,
        /// <summary>A secret (a password): never an option value; read from the terminal, <c>--NAME-env</c> or <c>--NAME-file</c>.</summary>
        Secret,
        /// <summary>A job's id: the process's run tag (8 lower-case hex digits), a dash and a number.</summary>
        JobId,

        /// <summary>A repeatable option, sent as a JSON array of strings (each value is one string, commas and all). A single empty value is the empty list.</summary>
        StringList,

        /// <summary>An option with no value (<c>--dry-run</c>): present, it sends <c>true</c>; absent, the property is left out.</summary>
        Switch,

        /// <summary>A finite decimal number (terrain heights, in meters), sent as a JSON number.</summary>
        Number,

        /// <summary>Three finite numbers separated by commas (<c>128,64.5,25</c>), sent as the JSON object <c>{"x": 128, "y": 64.5, "z": 25}</c> (a position, or a direction to face).</summary>
        Vector,

        /// <summary>A file's name in the process's content folder (never a path): the server's rules, checked here first so that a mistake costs no request.</summary>
        FileName,
    }

    /// <summary>One argument of a command: a path segment, a query parameter or a body property of the route it calls.</summary>
    internal sealed class ParamSpec
    {
        /// <summary>The name in the API: the path parameter, the query key or the JSON property (the test holds these to the OpenAPI document).</summary>
        public string Name { get; init; }

        public ParamIn In { get; init; }

        public ParamType Type { get; init; }

        public bool Required { get; init; }

        /// <summary>The option's name on the command line, without the dashes; null for a path argument, which is positional. Defaults to the kebab-case of <see cref="Name"/> for the rest.</summary>
        public string Flag { get; init; }

        /// <summary>What the help calls the value.</summary>
        public string Arg { get; init; }

        public string Help { get; init; }

        public long Min { get; init; } = long.MinValue;

        public long Max { get; init; } = long.MaxValue;

        public string[] Choices { get; init; }

        /// <summary>An empty value is sent as JSON <c>null</c> (<c>--email ""</c> clears the email), where any other value is sent as the string it is.</summary>
        public bool EmptyIsNull { get; init; }

        /// <summary>For a secret read from the terminal: ask twice and compare (a password being chosen, not typed to log in).</summary>
        public bool Confirm { get; init; }

        /// <summary>
        /// The value names an account: its id, or its full name, which <see cref="AccountNames"/> looks up with the account search and puts the id in its place before the request is built. Only for
        /// a route the user server serves, which is the process that answers the search.
        /// </summary>
        public bool Account { get; init; }

        public bool Positional => In == ParamIn.Path;

        /// <summary>The option name: the explicit <see cref="Flag"/> or the kebab-case of the API name.</summary>
        public string OptionName => Flag ?? Kebab(Name);

        public static string Kebab(string name)
        {
            System.Text.StringBuilder text = new System.Text.StringBuilder();
            foreach (char c in name)
            {
                if (char.IsUpper(c))
                {
                    text.Append('-').Append(char.ToLowerInvariant(c));
                }
                else
                {
                    text.Append(c);
                }
            }
            return text.ToString();
        }
    }

    /// <summary>How an answer is shown as a table.</summary>
    internal sealed class ViewSpec
    {
        /// <summary>For a list answer: the property that holds the rows. Null for a single record.</summary>
        public string List { get; init; }

        /// <summary>The property of the answer the view is of, when it is not the whole answer (the details of an issued token); null for the answer itself.</summary>
        public string Path { get; init; }

        /// <summary>The columns of a list, or the fields of a record, by API name (the test holds them to the answer's schema), in order.</summary>
        public string[] Columns { get; init; }

        /// <summary>For a list: scalar properties of the answer printed after the rows as <c>name: value</c> when the answer has them (the whole-set count of a page of the conflict report). The test holds them to the answer's schema.</summary>
        public string[] Footer { get; init; } = Array.Empty<string>();

        /// <summary>
        /// For a record: fields of <see cref="Columns"/> whose text is shown whole (up to <see cref="Printer.WholeTextLimit"/> characters) instead of cut at the table's 200, still with every control, format and escape character replaced.
        /// A command whose help promises the whole of a field (an applicant's note) names it here; a list never does, since many long texts would drown it.
        /// </summary>
        public string[] Whole { get; init; } = Array.Empty<string>();

        public static ViewSpec Record(params string[] fields) => new ViewSpec { Columns = fields };

        /// <summary>A record in which the named fields are shown whole.</summary>
        public static ViewSpec RecordShowingWhole(string[] whole, params string[] fields) => new ViewSpec { Columns = fields, Whole = whole };

        public static ViewSpec Rows(string list, params string[] columns) => new ViewSpec { List = list, Columns = columns };

        /// <summary>The same rows, with scalar properties of the answer printed after them.</summary>
        public static ViewSpec RowsWithFooter(string list, string[] footer, params string[] columns) => new ViewSpec { List = list, Columns = columns, Footer = footer };

        /// <summary>The fields of an issued token's details: shown beside the token, never the token.</summary>
        public static ViewSpec TokenDetails() => new ViewSpec { Path = "details", Columns = new[] { "tokenId", "kind", "label", "scopes", "issuedAt", "expiresAt" } };
    }

    /// <summary>
    /// One command of <c>halcyon-admin</c>: a route of the API, how it is spelled on the command line, what it needs and how its answer is shown.
    /// The command table is the one place a route is known to the client; the tests compare it with <c>/v1/openapi.json</c> and the route table of
    /// docs/admin-api.md, so that a route cannot be added without a command (or an entry in <see cref="CommandTable.NoCommand"/> that says why not).
    /// </summary>
    internal sealed class CommandSpec
    {
        /// <summary>The group (<c>user</c>), or null for a top-level command (<c>login</c>).</summary>
        public string Group { get; init; }

        public string Verb { get; init; }

        public string Method { get; init; }

        /// <summary>The route as the OpenAPI document spells it, <c>{name}</c> segments included.</summary>
        public string Route { get; init; }

        /// <summary>What the route needs, as <c>docs/admin-api.md</c> writes it: <c>nothing</c>, <c>a token</c>, a scope, or two scopes joined by <c> or </c>.</summary>
        public string Needs { get; init; }

        public string Summary { get; init; }

        public ParamSpec[] Params { get; init; } = Array.Empty<ParamSpec>();

        public ViewSpec View { get; init; }

        /// <summary>The command asks for a yes (<c>--yes</c>, or typed at a terminal) before it sends anything.</summary>
        public bool Destructive { get; init; }

        /// <summary>The answer holds a token, shown once: printed bare on standard output, or written to <c>--token-out</c>.</summary>
        public bool IssuesToken { get; init; }

        /// <summary>A body with no property to send is a usage error (an update with nothing to update).</summary>
        public bool NeedsABodyProperty { get; init; }

        /// <summary>The route accepts an <c>Idempotency-Key</c> (ADR 0037 decision 9): <c>--idempotency-key KEY</c> sends it, and a repeat is answered with the first answer.</summary>
        public bool Idempotent { get; init; }

        /// <summary>The route may start a job (<c>202</c>): <c>--wait</c> follows it to its end and exits with how it ended.</summary>
        public bool StartsJob { get; init; }

        /// <summary>The operation is on one process, and "every region" is the client's work (ADR 0037 decision 13): <c>--all</c> calls each address of <c>--urls</c> (or HALCYON_ADMIN_URLS) in turn.</summary>
        public bool Fanout { get; init; }

        /// <summary>The command also takes <c>--keep-stopped</c> and <c>--definitions-url</c>: before it takes a region offline it sets the region's definition to <c>enabled: false</c> at the other address (the definitions are the user server's), so the region stays offline across a restart (ADR 0037 decision 5a).</summary>
        public bool KeepStoppedOption { get; init; }

        /// <summary>The route is a server-sent event stream (<c>events tail</c>): printed as it comes, at most <c>--max-events</c> events, until Ctrl-C or the server ends it.</summary>
        public bool Streams { get; init; }

        /// <summary>The stream's events are the process's log lines (<c>log tail</c>), printed as time, level and text, and not job changes.</summary>
        public bool LogLines { get; init; }

        /// <summary>The answer is not JSON (the toolkit's region XML): <c>--xml</c> asks for it.</summary>
        public bool CanBeXml { get; init; }

        /// <summary>The route sends no token (health, capabilities, login).</summary>
        public bool NeedsToken => Needs != "nothing";

        /// <summary>A line printed to standard error after the command has succeeded (<c>halcyon-admin: note: ...</c>), for what the command does not do and the operator may think it did. Never in the answer, so a script reads the same output.</summary>
        public string Note { get; init; }

        public string[] Examples { get; init; } = Array.Empty<string>();

        public string Name => Group == null ? Verb : Group + " " + Verb;

        public bool HasBody => Params.Any(p => p.In == ParamIn.Body);
    }
}
