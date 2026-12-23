using System;
using System.Collections.Generic;
using System.Linq;

namespace Halcyon.Admin
{
    /// <summary>
    /// Every command of halcyon-admin, one per route of the admin API that exists today, and the routes that have none on purpose. A group of routes is a group of
    /// commands: the typed operations (alerts, process and region lifecycle, sessions, moderation, content, diagnostics, jobs) are each one more block here.
    /// <c>CommandTableTests</c> holds this table to <c>/v1/openapi.json</c> of a process serving every group and to the route table of docs/admin-api.md:
    /// a route that is neither a command nor in <see cref="NoCommand"/> fails the build.
    /// </summary>
    internal static class CommandTable
    {
        /// <summary>Routes of the API that have no command, and why. The test fails for a route in neither list, and for an entry here that has gone from the API.</summary>
        public static readonly IReadOnlyDictionary<string, string> NoCommand = new Dictionary<string, string>
        {
            ["POST /v1/users/credentials:check"] = "an operator checks no password by hand",
        };

        private const int MaxOffset = 100000;

        /// <summary>What every argument that names an account says: an id as today, or a name the tool looks up (<see cref="AccountNames"/>).</summary>
        private const string AccountHelp = "The account's id, or its full name (\"First Last\"; a single-name account by its first name alone)." + AccountNote;

        private const string AccountNote = " A name is looked up with user list, which needs users:read.";

        /// <summary>The positional argument of a route that acts on an account: an id, or a name that <see cref="AccountNames"/> turns into one before the request is built.</summary>
        private static ParamSpec AccountId() => new ParamSpec { Name = "id", In = ParamIn.Path, Type = ParamType.Guid, Required = true, Arg = "USER", Help = AccountHelp, Account = true };

        private static ParamSpec Id(string name, string arg, string help) => new ParamSpec { Name = name, In = ParamIn.Path, Type = ParamType.Guid, Required = true, Arg = arg, Help = help };

        private static ParamSpec Body(string name, ParamType type, string help, bool required = false, string arg = null, string flag = null, long min = long.MinValue, long max = long.MaxValue, bool account = false)
            => new ParamSpec { Name = name, In = ParamIn.Body, Type = type, Required = required, Arg = account ? "USER" : arg ?? DefaultArg(type), Help = account ? help + AccountNote : help, Flag = flag, Min = min, Max = max, Account = account };

        private static ParamSpec Query(string name, ParamType type, string help, string arg = null, string flag = null, long min = long.MinValue, long max = long.MaxValue, bool required = false, bool account = false)
            => new ParamSpec { Name = name, In = ParamIn.Query, Type = type, Required = required, Arg = account ? "USER" : arg ?? DefaultArg(type), Help = account ? help + AccountNote : help, Flag = flag, Min = min, Max = max, Account = account };

        private static ParamSpec Limit() => Query("limit", ParamType.Integer, "How many to list (1 to 200, default 50).", min: 1, max: 200);

        private static ParamSpec Offset() => Query("offset", ParamType.Integer, "Where in the list to start (0 to " + MaxOffset + "); the answer's next offset continues it.", min: 0, max: MaxOffset);

        /// <summary>An optional secret (a second-factor code): never an option's value; read from <c>--NAME-env</c> or <c>--NAME-file</c> when either is given, and left out of the request when neither is.</summary>
        private static ParamSpec OptionalSecret(string name, string arg, string help) => new ParamSpec { Name = name, In = ParamIn.Body, Type = ParamType.Secret, Required = false, Arg = arg, Help = help };

        private static ParamSpec Password(string help, bool confirm) => new ParamSpec { Name = "password", In = ParamIn.Body, Type = ParamType.Secret, Required = true, Arg = "PASSWORD", Help = help, Confirm = confirm };

        private static string DefaultArg(ParamType type)
        {
            switch (type)
            {
                case ParamType.Integer: return "N";
                case ParamType.Boolean: return "true|false";
                case ParamType.OnOff: return "on|off";
                case ParamType.Guid: return "UUID";
                case ParamType.Scope: return "SCOPE";
                case ParamType.ScopeList: return "SCOPE";
                case ParamType.DateTime: return "WHEN";
                case ParamType.Host: return "HOST";
                default: return "TEXT";
            }
        }

        /// <summary>The body of a shutdown or restart: the process's name as <c>confirm</c> (the server says what it must be when it is left out), an optional countdown, an alert text and a run id.</summary>
        private static ParamSpec[] StopFields() => new[]
        {
            Body("delaySeconds", ParamType.Integer, "Count down this many seconds first (0 to 86400): agents are alerted and the countdown is a job that can be cancelled. Default: stop now.", min: 0, max: 86400, flag: "delay-seconds"),
            Body("message", ParamType.String, "The lead of the countdown's alerts (at most 200 characters; needs --delay-seconds).", arg: "TEXT"),
            Body("runId", ParamType.String, "The run id from process info: a request for another run is refused (a retry that lands on the process a restart started).", arg: "RUN_ID", flag: "run-id"),
            Body("confirm", ParamType.String, "The process's name, from process info: the guard against stopping the wrong process. With --all, \"all\" uses each process's own name. Left out, the server says what it must be.", arg: "NAME"),
        };

        private static readonly string[] JobColumns = { "jobId", "kind", "target", "state", "createdAt", "startedAt", "finishedAt", "progress", "result", "error" };

        private static readonly string[] RunningRegionColumns = { "id", "name", "locationX", "locationY", "port", "maturity", "agentCount" };

        private static ParamSpec RegionId() => Id("id", "REGION_ID", "The running region's id (running-region list shows them).");

        private static ParamSpec JobArg() => new ParamSpec { Name = "id", In = ParamIn.Path, Type = ParamType.JobId, Required = true, Arg = "JOB_ID", Help = "The job's id (job list shows them; an id is only good until the process restarts)." };

        private static ParamSpec Message() => Body("message", ParamType.String, "The text of the alert (1 to 230 characters of plain text).", required: true, arg: "TEXT");


        private static ParamSpec Confirm(string help) => Body("confirm", ParamType.String, help, arg: "TEXT");

        private static ParamSpec DryRun(string what) => Body("dryRun", ParamType.Switch, "Count " + what + " and do nothing.", flag: "dry-run");

        private static ParamSpec File() => Body("file", ParamType.FileName, "The name of a file in the process's content folder (archive list shows them): a name, never a path. The administrator puts files there and collects them by their own means.", required: true, arg: "NAME");

        private static ParamSpec Num(string name, string help, bool required = true) => Body(name, ParamType.Number, help, required: required, arg: "METERS");

        private static ParamSpec EstateId() => new ParamSpec { Name = "id", In = ParamIn.Path, Type = ParamType.Integer, Required = true, Arg = "ESTATE_ID", Min = 1, Max = uint.MaxValue, Help = "The estate's id (estate list shows them)." };

        private static readonly string[] TerrainColumns = { "operation", "applied" };

        private static ParamSpec AgentId() => Id("agentId", "AGENT_ID", "The agent's id (running-region agents shows them).");

        private static ParamSpec BlacklistKind() => Body("kind", ParamType.String, "owner (objects of an owner), creator (objects with a part by a creator), name (objects whose name starts with the text) or user (kicked, refused entry).", required: true, arg: "KIND");

        private static ParamSpec BlacklistValue() => Body("value", ParamType.String, "The UUID (or, for a name entry, the text).", required: true, arg: "VALUE");

        private static readonly string[] JobAcceptedColumns = { "jobId", "state", "kind", "target" };

        private static readonly string[] Locations = { "locations" };

        private static readonly string[] OutcomeFields = { "changed", "state", "revoked", "revocation", "note" };

        private static readonly ViewSpec RegionRecord = ViewSpec.Record("id", "name", "locationX", "locationY", "externalHost", "internalAddress", "internalPort", "httpPort", "ownerId", "enabled",
            "allowAlternatePorts", "primLimit", "physicalPrimMax", "clampPrimSize", "product", "access", "outsideIp", "created", "updated");

        private static readonly string[] RegionColumns = { "id", "name", "locationX", "locationY", "externalHost", "internalPort", "httpPort", "enabled" };

        /// <summary>The fields a region definition takes, on create (all of them) and on update (the same, none required).</summary>
        private static ParamSpec[] RegionFields(bool create)
        {
            List<ParamSpec> fields = new List<ParamSpec>();
            if (create)
                fields.Add(Body("id", ParamType.Guid, "The definition's id. Leave it out for a new, empty region; give the id a region already has (a toolkit grid's, or one this grid ran) to keep its stored objects, parcels and terrain."));
            fields.AddRange(new[]
            {
                Body("name", ParamType.String, "The region's name, 2 to 32 characters (code points; any script, no control or invisible character). It must not look like another region's name or match a reserved pattern.", create),
                Body("locationX", ParamType.Integer, "Grid X of the region, 0 to 1048575.", create, min: 0, max: 1048575),
                Body("locationY", ParamType.Integer, "Grid Y of the region, 0 to 1048575.", create, min: 0, max: 1048575),
                Body("internalAddress", ParamType.String, "The address the region's UDP socket binds (default 0.0.0.0)."),
                Body("internalPort", ParamType.Integer, "The region's UDP port, 1 to 65535.", create, min: 1, max: 65535),
                Body("externalHost", ParamType.Host, "The name or address viewers and neighbours reach the region at.", create),
                Body("httpPort", ParamType.Integer, "The process's http_listener_port (default: the UDP port); the definition is found by it.", min: 1, max: 65535),
                Body("allowAlternatePorts", ParamType.Boolean, "Whether a viewer may reach the region on another port."),
                Body("ownerId", ParamType.Guid, "The account that owns the region (an account's id or name).", create, account: true),
                Body("primLimit", ParamType.Integer, "The region's prim COUNT limit, 0 to 1000000 (0: the default, 45000). It is the most prims the region holds, not a prim size.", min: 0, max: 1000000),
                Body("nonphysicalPrimMax", ParamType.Integer, "The old name of primLimit (the same count, in spite of the name; kept for scripts written against it). primLimit wins when both are given.", min: 0, max: 1000000),
                Body("physicalPrimMax", ParamType.Integer, "The largest size in metres on any axis of a physical prim, 0 to 1000000 (0: the process's [Startup] PhysicalPrimMax, 10 m by default).", min: 0, max: 1000000),
                Body("clampPrimSize", ParamType.Boolean, "Whether prim sizes are clamped."),
                Body("product", ParamType.Integer, "The region's product type, 0 to 4.", min: 0, max: 4),
                Body("access", ParamType.Integer, "The region's maturity access, 0 or 1.", min: 0, max: 1),
                Body("outsideIp", ParamType.String, "An IPv4 address or a DNS name the region resolves each time it registers with the grid server, or empty."),
                Body("enabled", ParamType.Boolean, "Whether a region process starts the region. false keeps it offline across a restart."),
                Body("allowReservedName", ParamType.Switch, "Use the name although it matches a reserved name pattern (names reserved-list). Needs the names:override scope and is audited on its own; it never lets a look-alike of another region's name through.", flag: "allow-reserved-name"),
            });
            return fields.ToArray();
        }

        public static readonly IReadOnlyList<CommandSpec> All = new[]
        {
            // The process.
            new CommandSpec
            {
                Verb = "health", Method = "GET", Route = "/v1/health", Needs = "nothing",
                Summary = "Whether the API is up (no token needed).", View = ViewSpec.Record("status"),
                Examples = new[] { "halcyon-admin health --url http://127.0.0.1:9701" },
            },
            new CommandSpec
            {
                Verb = "capabilities", Method = "GET", Route = "/v1/capabilities", Needs = "nothing",
                Summary = "The route groups this process serves (no token needed).", View = ViewSpec.Record("groups"),
            },

            // Logging in and out.
            new CommandSpec
            {
                Verb = "login", Method = "POST", Route = "/v1/auth/login", Needs = "nothing", IssuesToken = true, View = ViewSpec.TokenDetails(),
                Summary = "Logs in as an avatar that holds the auth:login scope and prints the token (a login token lapses after an hour unused and after twelve hours in any case).",
                Params = new[]
                {
                    Body("name", ParamType.String, "The avatar's name, \"First Last\".", required: true, arg: "\"First Last\""),
                    Password("The password is asked for at the terminal without echo, or read from the variable (--password-env) or file (--password-file) you name.", confirm: false),
                    OptionalSecret("code", "CODE", "For an account with a second factor: the code from the authenticator app, or a recovery code, read from the variable (--code-env) or file (--code-file) you name. Without either, when the grid asks for a code and there is a terminal, it is asked for there without echo, and the login is sent once more."),
                },
                Examples = new[]
                {
                    "halcyon-admin login --name \"Grid Owner\"                          # asks for the password; prints the token",
                    "halcyon-admin login --name \"Grid Owner\"                          # an account with a second factor: asks for the code after the password",
                    "export HALCYON_ADMIN_TOKEN=$(halcyon-admin login --name \"Grid Owner\" --password-env GRID_PASSWORD)",
                    "halcyon-admin login --name \"Grid Owner\" --token-out ~/.halcyon-token   # the token goes to a file only you can read",
                },
            },
            new CommandSpec
            {
                Verb = "logout", Method = "POST", Route = "/v1/auth/logout", Needs = "a token", View = ViewSpec.Record("tokenId", "revoked"),
                Summary = "Revokes the token this command line carries.",
            },
            new CommandSpec
            {
                Group = "token", Verb = "whoami", Method = "GET", Route = "/v1/auth/whoami", Needs = "a token",
                Summary = "What the token holds: its account, scopes, estate roles and lifetimes. Never the token itself.",
                View = ViewSpec.Record("tokenId", "kind", "userId", "userName", "scopes", "estateRoles", "issuedAt", "expiresAt", "idleTimeoutSeconds", "label", "origin", "regionPort"),
            },

            // Service tokens.
            new CommandSpec
            {
                Group = "token", Verb = "create", Method = "POST", Route = "/v1/tokens", Needs = "tokens:admin", IssuesToken = true, View = ViewSpec.TokenDetails(),
                Summary = "Makes a service token for automation (a grid website) and prints it; it is shown this once. It holds no more than the scopes you give, which you must hold yourself.",
                Params = new[]
                {
                    Body("label", ParamType.String, "A name for the token, to tell it from others in token list.", required: true),
                    Body("scopes", ParamType.ScopeList, "A scope the token holds; repeat the option, or give a comma-separated list (1 to 32 in all).", required: true, arg: "SCOPE", flag: "scope"),
                    Body("expiresAt", ParamType.DateTime, "When the token stops working (at least a minute ahead, at most ten years; ISO 8601, for example 2027-01-01T00:00:00Z). Without it the token lasts until revoked."),
                },
                Examples = new[] { "halcyon-admin token create --label \"website\" --scope users:read --scope users:write --token-out /etc/website/halcyon-token" },
            },
            new CommandSpec
            {
                Group = "token", Verb = "list", Method = "GET", Route = "/v1/tokens", Needs = "tokens:admin", View = ViewSpec.Rows("tokens", "tokenId", "kind", "label", "scopes", "expiresAt", "lastUsedAt"),
                Summary = "Lists an account's live tokens (yours unless --user names another account).",
                Params = new[] { Query("user", ParamType.Guid, "The account whose tokens to list (an id or a name); default: your own.", account: true) },
            },
            new CommandSpec
            {
                Group = "token", Verb = "revoke", Method = "DELETE", Route = "/v1/tokens/{id}", Needs = "tokens:admin", View = ViewSpec.Record("tokenId", "revoked"),
                Summary = "Revokes one token by its identifier (the 32 characters token list shows; never the token).",
                Params = new[] { new ParamSpec { Name = "id", In = ParamIn.Path, Type = ParamType.TokenId, Required = true, Arg = "TOKEN_ID", Help = "The token's identifier." } },
            },
            new CommandSpec
            {
                Group = "token", Verb = "revoke-all", Method = "POST", Route = "/v1/tokens/revoke-all", Needs = "tokens:admin", Destructive = true, View = ViewSpec.Record("userId", "notValidBefore"),
                Summary = "Revokes every token an account holds, service tokens it made included, in every process at once; logging in again afterwards works.",
                Params = new[] { Query("user", ParamType.Guid, "The account whose tokens to revoke (an id or a name).", required: true, account: true) },
            },

            // Accounts.
            new CommandSpec
            {
                Group = "user", Verb = "create", Method = "POST", Route = "/v1/users", Needs = "users:write", View = ViewSpec.Record("id", "name", "email", "state", "created", "inventory"),
                Summary = "Creates an account with its starting inventory. It holds no scope: give it access with access apply.",
                Params = new[]
                {
                    Body("firstName", ParamType.String, "First name, 1 to 32 characters: letters, marks and digits of any script (no space, no dot, no colon). Today's viewers can only type ASCII at login: see docs/unicode.md.", required: true, arg: "NAME", flag: "first"),
                    Body("lastName", ParamType.String, "Last name, 1 to 32 characters of the same kind (no space, no colon; a dot is allowed). Left out, the account is a single-name account: its last name is Resident, which viewers hide.", arg: "NAME", flag: "last"),
                    Password("The password (8 to 128 characters) is asked for twice at the terminal without echo, or read from --password-env or --password-file.", confirm: true),
                    Body("email", ParamType.String, "An email address (optional)."),
                    Body("startRegionX", ParamType.Integer, "Grid X of the region the account starts in (default 1000).", min: 0, max: 1048575),
                    Body("startRegionY", ParamType.Integer, "Grid Y of the region the account starts in (default 1000).", min: 0, max: 1048575),
                    Body("allowReservedName", ParamType.Switch, "Make the account although its name matches a reserved name pattern (names reserved-list). Needs the names:override scope and is audited on its own; it never lets a look-alike of an existing name through.", flag: "allow-reserved-name"),
                },
                Examples = new[] { "halcyon-admin user create --first Jane --last Doe --email jane@example.org --password-env JANE_PASSWORD" },
            },
            new CommandSpec
            {
                Group = "user", Verb = "list", Method = "GET", Route = "/v1/users", Needs = "users:read", View = ViewSpec.Rows("users", "id", "name", "email", "state", "lastLogin"),
                Summary = "Lists accounts a page at a time.",
                Params = new[]
                {
                    Query("name", ParamType.String, "One word (a first or last name beginning with it) or two (a first and last name beginning with them)."),
                    Query("email", ParamType.String, "The exact email address."),
                    Limit(), Offset(),
                },
            },
            new CommandSpec
            {
                Group = "user", Verb = "password-stats", Method = "GET", Route = "/v1/users/password-stats", Needs = "users:read",
                View = ViewSpec.Record("argon2id", "legacyOnly", "unsaltedLegacy", "blocked", "total"),
                Summary = "Shows how many accounts are in each state of the password migration: Argon2id, legacy-only (and how many of those are unsalted), blocked, and the total. Five counts, nothing about any account (the user server).",
            },
            new CommandSpec
            {
                Group = "user", Verb = "show", Method = "GET", Route = "/v1/users/{id}", Needs = "users:read", View = ViewSpec.Record("id", "firstName", "lastName", "email", "state", "created", "lastLogin", "home", "partnerId", "preferences"),
                Summary = "Shows one account.",
                Params = new[] { AccountId() },
            },
            new CommandSpec
            {
                Group = "user", Verb = "terms", Method = "GET", Route = "/v1/users/{id}/terms", Needs = "users:read",
                View = ViewSpec.RowsWithFooter("accepted", new[] { "version", "acceptedCurrent" }, "version", "accepted", "via"),
                Summary = "Shows the terms an account accepted, newest first, with when and how (sign-up, login or account-page), and after them the version in force now and whether the account accepted it.",
                Params = new[] { AccountId() },
            },
            new CommandSpec
            {
                Group = "user", Verb = "end-web-sessions", Method = "DELETE", Route = "/v1/users/{id}/web-sessions", Needs = "sessions:write", Idempotent = true,
                View = ViewSpec.Record("ended"),
                Summary = "Signs an account out of every browser at once: ends every session of the grid pages' sign-in and says how many ended (none is not an error). The viewer's own login is not touched (agent logoff does that).",
                Params = new[] { AccountId() },
            },
            new CommandSpec
            {
                Group = "user", Verb = "two-factor", Method = "GET", Route = "/v1/users/{id}/two-factor", Needs = "users:read",
                View = ViewSpec.Record("state", "confirmed", "recoveryCodesLeft", "rememberedComputers", "lockedUntil"),
                Summary = "Shows whether an account has two-factor login (off, pending or on), when it was turned on, how many recovery codes are unused, how many computers are remembered and until when it is locked. Never a key or a code.",
                Params = new[] { AccountId() },
            },
            new CommandSpec
            {
                Group = "user", Verb = "reset-two-factor", Method = "DELETE", Route = "/v1/users/{id}/two-factor", Needs = "users:write", Idempotent = true,
                View = ViewSpec.Record("removed", "sessionsEnded", "revocation", "note"),
                Summary = "Removes an account's two-factor login for a resident who lost the authenticator and every recovery code: the key, the recovery codes and the remembered computers go, and the account's browser sessions and admin tokens end and its viewer is logged off. After the reset the password alone logs in, so if the password may be known to someone else, set a new password (user passwd) first and reset after. You must hold every scope the account holds.",
                Params = new[] { AccountId() },
            },
            new CommandSpec
            {
                Group = "user", Verb = "reset-all-two-factor", Method = "POST", Route = "/v1/users/two-factor/reset-all", Needs = "users:write", Destructive = true,
                View = ViewSpec.Record("reset", "skipped", "failed", "sessionsEnded", "note"),
                Summary = "Removes the second factor of every account that has one, for the operator who is switching two-factor login off (a grid with the switch off does not start while any account has one): switch [TwoFactor] enabled on, run this, then switch it off. Each account's rule applies, as for reset-two-factor: an account that holds a scope you lack is skipped and counted, never silently. Each account's viewer is logged off too. Once an account's second factor is gone the password alone logs in: for an account whose password may be known to someone else, set a new password (user passwd) before this. Says how many were reset, skipped and failed, and how many browser sessions ended; never which account.",
            },
            new CommandSpec
            {
                Group = "user", Verb = "forget-computers", Method = "DELETE", Route = "/v1/users/{id}/remembered-computers", Needs = "users:write", Idempotent = true,
                View = ViewSpec.Record("forgotten"),
                Summary = "Forgets every computer the account asked the grid to remember, so that the next login from each asks for a code again. The second factor stays. You must hold every scope the account holds.",
                Params = new[] { AccountId() },
            },
            new CommandSpec
            {
                Group = "user", Verb = "reset-code", Method = "POST", Route = "/v1/users/{id}/password-reset-code", Needs = "users:write",
                View = ViewSpec.Record("code", "expires"),
                Summary = "Makes a password reset code for a resident who cannot log in and prints it: the one time it is shown (only a hash is kept, and no list, log or audit line holds it). Give it to the resident, who enters it with a new password on the grid's password reset page. One per account: running this again replaces the code, and it ends after [PasswordReset] code_hours (a day by default). You must hold every scope the account holds; an account with an in-world god level is refused. Needs a [PasswordReset] channel configured on the grid. Treat the output as a secret.",
                Params = new[] { AccountId() },
                Examples = new[] { "halcyon-admin user reset-code 6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c" },
            },
            new CommandSpec
            {
                Group = "user", Verb = "cancel-reset-code", Method = "DELETE", Route = "/v1/users/{id}/password-reset-code", Needs = "users:write", Idempotent = true,
                View = ViewSpec.Record("removed"),
                Summary = "Removes an account's password reset code, so that a code you gave out can no longer be used. Says whether there was one. Works whether or not a [PasswordReset] channel is configured, so it clears what is left when the feature is switched off. You must hold every scope the account holds.",
                Params = new[] { AccountId() },
            },
            new CommandSpec
            {
                Group = "user", Verb = "passwd", Method = "PUT", Route = "/v1/users/{id}/password", Needs = "users:write", View = ViewSpec.Record("id", "changed", "state", "revoked", "revocation", "note"),
                Summary = "Sets an account's password and revokes its tokens. A blocked account stays blocked.",
                Params = new[]
                {
                    AccountId(),
                    Password("The new password (8 to 128 characters), asked for twice at the terminal without echo, or read from --password-env or --password-file.", confirm: true),
                },
            },
            new CommandSpec
            {
                Group = "user", Verb = "rename", Method = "PUT", Route = "/v1/users/{id}/name", Needs = "users:write", View = ViewSpec.Record("changed", "firstName", "lastName", "name"),
                Summary = "Renames an account (the user server): a first name and an optional last name, read as user create reads them (a last name left out is Resident, a single-name account). A name that is another account's is refused, as is a look-alike of one or a reserved name (with one message for both); --allow-reserved-name lets a reserved pattern through and needs names:override. The old name's look-alike keys stay with the account, so nobody else can take the old name. Refused while the account is logged in (agent logoff first) or deleted. Ends no token. A region may keep showing the old name for a while.",
                Params = new[]
                {
                    AccountId(),
                    Body("firstName", ParamType.String, "The new first name, 1 to 32 characters: letters, marks and digits of any script (no space, no dot, no colon).", required: true, arg: "NAME", flag: "first"),
                    Body("lastName", ParamType.String, "The new last name, 1 to 32 characters of the same kind (no space, no colon; a dot is allowed). Left out, the account is a single-name account: its last name is Resident.", arg: "NAME", flag: "last"),
                    Body("allowReservedName", ParamType.Switch, "Rename although the name matches a reserved name pattern (names reserved-list). Needs the names:override scope and is audited on its own; it never lets a look-alike of an existing name through.", flag: "allow-reserved-name"),
                },
                Examples = new[] { "halcyon-admin user rename 6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c --first Jane --last Doe" },
            },
            new CommandSpec
            {
                Group = "user", Verb = "email", Method = "PUT", Route = "/v1/users/{id}/email", Needs = "users:write", View = ViewSpec.Record("changed"),
                Summary = "Sets an account's email, or clears it with an empty value (--email \"\"): printable ASCII, one @, a dotted domain, at most 250 characters. Two accounts may share an address. An account the website blocked by its salt stays blocked; one whose only password is a legacy hash is refused (password_would_be_lost) an address that is empty or longer than 32 characters, because it cannot stay blocked without losing the password: unblock it first. Refused for a deleted account. Ends no token; no region uses an email.",
                Params = new[]
                {
                    AccountId(),
                    new ParamSpec { Name = "email", In = ParamIn.Body, Type = ParamType.String, Required = true, Arg = "ADDRESS", EmptyIsNull = true, Help = "The address, or an empty value to clear it." },
                },
                Examples = new[] { "halcyon-admin user email 6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c --email jane@example.org" },
            },
            new CommandSpec
            {
                Group = "user", Verb = "home", Method = "PUT", Route = "/v1/users/{id}/home", Needs = "users:write", View = ViewSpec.Record("changed", "regionId", "position", "lookAt"),
                Summary = "Sets an account's home: a region (the grid server is asked for it by id), a position in it and, if wanted, the direction faced on arriving (normalised; default 1,0,0). The numbers are kept to six significant digits. The columns written are the ones an in-world set home writes, and the later write wins. A region may keep the old home for up to five minutes, or while the resident stays in it. Refused for a deleted account.",
                Params = new[]
                {
                    AccountId(),
                    Body("regionId", ParamType.Guid, "The region's id (the grid server must know it).", required: true, arg: "REGION_ID", flag: "region"),
                    Body("position", ParamType.Vector, "Where in the region: x,y,z in metres, x and y from 0 to 256, z from 0 to 10000.", required: true, arg: "X,Y,Z"),
                    Body("lookAt", ParamType.Vector, "The direction faced on arriving: x,y,z, not all zero. Left out, 1,0,0.", arg: "X,Y,Z"),
                },
                Examples = new[] { "halcyon-admin user home 6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c --region 7a1c0f0e-5b0a-4c4e-9d3b-0e5f6a7b8c9d --position 128,128,25" },
            },
            new CommandSpec
            {
                Group = "user", Verb = "preferences", Method = "PUT", Route = "/v1/users/{id}/preferences", Needs = "users:write", NeedsABodyProperty = true, View = ViewSpec.Record("changed", "imToEmail", "listedInDirectory"),
                Summary = "Sets an account's preferences: whether instant messages go to its email, and whether it is listed in the directory. One left out keeps its stored value, or the in-world default (messages to email on, listing off) when none are stored. A region sees a change at once. Refused for a deleted account.",
                Params = new[]
                {
                    AccountId(),
                    Body("imToEmail", ParamType.OnOff, "on to send instant messages to the account's email, off not to.", arg: "on|off"),
                    Body("listedInDirectory", ParamType.OnOff, "on to list the account in the directory, off not to.", arg: "on|off"),
                },
                Examples = new[] { "halcyon-admin user preferences 6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c --im-to-email off" },
            },
            new CommandSpec
            {
                Group = "user", Verb = "partner", Method = "PUT", Route = "/v1/users/{id}/partner", Needs = "users:write", View = ViewSpec.Record("changed", "partnerId"),
                Summary = "Records a partnership between two accounts: the website's statement that both residents agreed (the website keeps each one's consent; the grid keeps the partnership and who recorded it). Sets each account's partner to the other in one transaction. Two accounts that are partners already answer changed false; a pair with one row written is completed. Refused when either account has another partner (partner_taken, naming neither), is deleted, or holds a scope the token lacks. A region may keep the old partner for up to five minutes, or while the account stays in it.",
                Params = new[]
                {
                    AccountId(),
                    Body("partnerId", ParamType.Guid, "The other account's id.", required: true, arg: "PARTNER_ID", flag: "partner"),
                },
                Examples = new[] { "halcyon-admin user partner 6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c --partner 9b2d6f1e-3c4a-4d5b-8e7f-0a1b2c3d4e5f" },
            },
            new CommandSpec
            {
                Group = "user", Verb = "partner-end", Method = "DELETE", Route = "/v1/users/{id}/partner", Needs = "users:write", View = ViewSpec.Record("changed", "formerPartnerId"),
                Summary = "Ends a partnership on the word of one of the two: clears the account's partner and, when the partner's row points back, the partner's too, in one transaction. An account with no partner answers changed false. Refused for a deleted account or one that holds a scope the token lacks. A region may keep the old partner for up to five minutes, or while the account stays in it.",
                Params = new[] { AccountId() },
                Examples = new[] { "halcyon-admin user partner-end 6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c" },
            },
            new CommandSpec
            {
                Group = "user", Verb = "block", Method = "POST", Route = "/v1/users/{id}/block", Needs = "users:write", View = ViewSpec.Record("id", "changed", "state", "revoked", "revocation", "note"),
                Summary = "Blocks an account (it cannot log in, to a viewer or the API) and revokes its tokens.",
                Params = new[] { AccountId() },
            },
            new CommandSpec
            {
                Group = "user", Verb = "unblock", Method = "POST", Route = "/v1/users/{id}/unblock", Needs = "users:write", View = ViewSpec.Record("id", "changed", "state", "revoked", "revocation", "note"),
                Summary = "Unblocks an account.",
                Params = new[] { AccountId() },
            },
            new CommandSpec
            {
                Group = "user", Verb = "delete", Method = "DELETE", Route = "/v1/users/{id}", Needs = "users:write", Destructive = true, View = ViewSpec.Record("id", "changed", "state", "revoked", "revocation", "note"),
                Summary = "Soft-deletes an account: blocked for good, its password and email replaced, its tokens revoked; every row and the name are kept.",
                Params = new[] { AccountId() },
            },

            // Region definitions.
            new CommandSpec
            {
                Group = "region", Verb = "create", Method = "POST", Route = "/v1/regions", Needs = "regions:write", View = RegionRecord,
                Summary = "Creates a region definition: what a region process needs to start a region. It starts nothing.",
                Params = RegionFields(create: true),
                Examples = new[] { "halcyon-admin region create --name \"Welcome Island\" --location-x 1000 --location-y 1000 --internal-port 9000 --external-host sim.example.org --owner-id <account id>" },
            },
            new CommandSpec
            {
                Group = "region", Verb = "list", Method = "GET", Route = "/v1/regions", Needs = "regions:read", View = ViewSpec.Rows("regions", RegionColumns),
                Summary = "Lists region definitions a page at a time.",
                Params = new[] { Query("name", ParamType.String, "The beginning of a region's name."), Limit(), Offset() },
            },
            new CommandSpec
            {
                Group = "region", Verb = "show", Method = "GET", Route = "/v1/regions/{id}", Needs = "regions:read", View = RegionRecord,
                Summary = "Shows one region definition.",
                Params = new[] { Id("id", "REGION_ID", "The definition's id (from region list).") },
            },
            new CommandSpec
            {
                Group = "region", Verb = "by-port", Method = "GET", Route = "/v1/regions/by-port/{port}", Needs = "regions:read or region:self", CanBeXml = true, View = ViewSpec.Rows("regions", RegionColumns),
                Summary = "Lists the definitions of the process whose HTTP listener is on a port, disabled ones included (what a region process reads at start-up). --xml prints the website toolkit's region XML of the enabled ones instead.",
                Params = new[]
                {
                    new ParamSpec { Name = "port", In = ParamIn.Path, Type = ParamType.Integer, Required = true, Arg = "PORT", Help = "The process's http_listener_port.", Min = 1, Max = 65535 },
                    Query("host", ParamType.Host, "Only the definitions on this external host (for a grid where two hosts use one port number)."),
                },
            },
            new CommandSpec
            {
                Group = "region", Verb = "update", Method = "PUT", Route = "/v1/regions/{id}", Needs = "regions:write", NeedsABodyProperty = true, View = RegionRecord,
                Summary = "Changes the fields you give and no others. A running region keeps what it loaded; --enabled false keeps a region offline across a restart.",
                Params = new[] { Id("id", "REGION_ID", "The definition's id.") }.Concat(RegionFields(create: false)).ToArray(),
                Examples = new[] { "halcyon-admin region update <id> --enabled false" },
            },
            new CommandSpec
            {
                Group = "region", Verb = "delete", Method = "DELETE", Route = "/v1/regions/{id}", Needs = "regions:write", Destructive = true, View = ViewSpec.Record("id", "deleted", "note"),
                Summary = "Deletes the definition: the row only. A running region, its content and the grid's record of it are untouched.",
                Params = new[] { Id("id", "REGION_ID", "The definition's id.") },
            },
            new CommandSpec
            {
                Group = "region", Verb = "token", Method = "POST", Route = "/v1/regions/{id}/tokens", Needs = "tokens:admin", IssuesToken = true, View = ViewSpec.TokenDetails(),
                Summary = "Makes the region:self token of a definition's process and prints it (shown once). The token reads the definitions of that port and host and nothing else; you need tokens:admin and regions:read.",
                Params = new[]
                {
                    Id("id", "REGION_ID", "The definition's id."),
                    Body("expiresAt", ParamType.DateTime, "When the token stops working (ISO 8601). Not with --expires-in-days."),
                    Body("expiresInDays", ParamType.Integer, "Days until the token stops working, 1 to 3650 (recommended for a grid that rotates tokens). Without either the token lasts until revoked.", min: 1, max: 3650),
                },
                Examples = new[] { "halcyon-admin region token <id> --expires-in-days 90 --token-out region-a.token" },
            },

            // Access: role templates and an account's scopes.
            new CommandSpec
            {
                Group = "role-template", Verb = "list", Method = "GET", Route = "/v1/role-templates", Needs = "access:read", View = ViewSpec.Rows("templates", "name", "builtIn", "description", "scopes"),
                Summary = "Lists the role templates: the built-ins (administrator, observer) first, then the custom ones. A template is a list of scopes that access apply copies onto an account.",
                Params = new[] { Limit(), Offset() },
            },
            new CommandSpec
            {
                Group = "role-template", Verb = "show", Method = "GET", Route = "/v1/role-templates/{name}", Needs = "access:read", View = ViewSpec.Record("name", "builtIn", "description", "scopes"),
                Summary = "Shows one role template.",
                Params = new[] { new ParamSpec { Name = "name", In = ParamIn.Path, Type = ParamType.TemplateName, Required = true, Arg = "NAME", Help = "The template's name." } },
            },
            new CommandSpec
            {
                Group = "role-template", Verb = "put", Method = "PUT", Route = "/v1/role-templates/{name}", Needs = "access:write", View = ViewSpec.Record("name", "builtIn", "description", "scopes"),
                Summary = "Creates or replaces a custom template. It changes no account and revokes nothing; you must hold every scope of the old list and of the new one.",
                Params = new[]
                {
                    new ParamSpec { Name = "name", In = ParamIn.Path, Type = ParamType.TemplateName, Required = true, Arg = "NAME", Help = "The template's name: 2 to 32 lower-case letters, digits and dashes." },
                    Body("description", ParamType.String, "What the template is for.", required: true),
                    Body("scopes", ParamType.ScopeList, "A scope on the list; repeat the option, or give a comma-separated list.", required: true, arg: "SCOPE", flag: "scope"),
                },
            },
            new CommandSpec
            {
                Group = "role-template", Verb = "delete", Method = "DELETE", Route = "/v1/role-templates/{name}", Needs = "access:write", Destructive = true, View = ViewSpec.Record("name", "deleted"),
                Summary = "Deletes a custom template. It changes no account.",
                Params = new[] { new ParamSpec { Name = "name", In = ParamIn.Path, Type = ParamType.TemplateName, Required = true, Arg = "NAME", Help = "The template's name." } },
            },
            new CommandSpec
            {
                Group = "access", Verb = "show", Method = "GET", Route = "/v1/users/{id}/scopes", Needs = "access:read", View = ViewSpec.Rows("scopes", "scope", "via", "granted", "grantedBy"),
                Summary = "Shows the scopes an account holds.",
                Params = new[] { AccountId() },
            },
            new CommandSpec
            {
                Group = "access", Verb = "apply", Method = "POST", Route = "/v1/users/{id}/scopes:apply", Needs = "access:write", View = ViewSpec.Record("userId", "template", "granted", "alreadyHeld", "skipped", "note"),
                Summary = "Applies a role template: grants the account each scope on its list that it lacks, and that is all. You must hold every scope of the template. observer and administrator include auth:login, so the account can log in at once.",
                Params = new[]
                {
                    AccountId(),
                    Body("template", ParamType.TemplateName, "The template's name (administrator, observer, or a custom one).", required: true, arg: "NAME"),
                },
                Examples = new[] { "halcyon-admin access apply <account id> --template observer" },
            },
            new CommandSpec
            {
                Group = "access", Verb = "grant", Method = "PUT", Route = "/v1/users/{id}/scopes/{scope}", Needs = "access:write", View = ViewSpec.Record("userId", "scope", "changed", "revoked", "revocation", "note"),
                Summary = "Grants one scope you hold; safe to repeat. Revokes nothing: the account logs in again to use it.",
                Params = new[] { AccountId(), ScopeArg() },
            },
            new CommandSpec
            {
                Group = "access", Verb = "remove", Method = "DELETE", Route = "/v1/users/{id}/scopes/{scope}", Needs = "access:write", View = ViewSpec.Record("userId", "scope", "changed", "revoked", "revocation", "note"),
                Summary = "Removes one scope you hold and revokes the account's tokens. Refused (last_holder) when no other account that can log in would hold the scope.",
                Params = new[] { AccountId(), ScopeArg() },
            },
            new CommandSpec
            {
                Group = "access", Verb = "remove-all", Method = "DELETE", Route = "/v1/users/{id}/scopes", Needs = "access:write", Destructive = true, View = ViewSpec.Record("userId", "removed", "revoked", "revocation", "note"),
                Summary = "Removes every scope of an account and revokes its tokens. Refused whole when the account holds a scope you lack, or would leave a scope with no holder.",
                Params = new[] { AccountId() },
            },
            new CommandSpec
            {
                Group = "access", Verb = "holders", Method = "GET", Route = "/v1/scopes/{scope}/holders", Needs = "access:read", View = ViewSpec.Rows("holders", "userId", "counts", "via", "granted", "grantedBy"),
                Summary = "Lists the accounts (by id) that hold a scope; counts says whether the holder can log in and is not blocked.",
                Params = new[] { ScopeArg(), Limit(), Offset() },
            },

            // The instant-message bridge's links (served by the bridge process: point --url at it).
            new CommandSpec
            {
                Group = "im", Verb = "list", Method = "GET", Route = "/v1/im/links", Needs = "im:read", View = ViewSpec.Rows("links", "avatarId", "state", "account", "createdAt", "activatedAt", "lastUsedAt"),
                Summary = "Lists the links between avatars and phone accounts (served by the instant-message bridge: point --url at its admin API).",
                Params = new[] { Query("state", ParamType.String, "Only links in this state: pending, active or revoked."), Limit(), Offset() },
            },
            new CommandSpec
            {
                Group = "im", Verb = "show", Method = "GET", Route = "/v1/im/links/{avatarId}", Needs = "im:read", View = ViewSpec.Record("avatarId", "state", "account", "createdAt", "activatedAt", "lastUsedAt", "inviteExpiresAt"),
                Summary = "Shows one link.",
                Params = new[] { Id("avatarId", "AVATAR_ID", "The avatar's id.") },
            },
            new CommandSpec
            {
                Group = "im", Verb = "revoke", Method = "DELETE", Route = "/v1/im/links/{avatarId}", Needs = "im:write", Destructive = true, View = ViewSpec.Record("avatarId", "state", "changed", "note"),
                Summary = "Revokes a link. The row stays and the phone account is left on the XMPP server for you to remove; the phone is not told.",
                Params = new[] { Id("avatarId", "AVATAR_ID", "The avatar's id.") },
            },

            // The process (ADR 0037): what it is, and stopping it. These act on the process the address names: "every region" is one call to each region process (--all).
            new CommandSpec
            {
                Group = "process", Verb = "info", Method = "GET", Route = "/v1/process", Needs = "diagnostics:read", Fanout = true,
                View = ViewSpec.Record("name", "version", "startedAt", "uptimeSeconds", "runId", "regions", "exitCodes"),
                Summary = "Shows the process: its name (what --confirm must be for a stop), version, uptime, run id, the regions it hosts and what its exit codes mean.",
                Examples = new[] { "halcyon-admin --url http://127.0.0.1:9701 process info" },
            },
            new CommandSpec
            {
                Group = "process", Verb = "shutdown", Method = "POST", Route = "/v1/process/shutdown", Needs = "process:control", Destructive = true, Idempotent = true, StartsJob = true, Fanout = true,
                View = ViewSpec.Record("exitCode", "runId", "jobId", "state", "kind", "target"),
                Summary = "Stops the process with exit code 64, every region in it included (a supervisor that restarts on any exit starts it again). With --delay-seconds, counts down first as a job.",
                Params = StopFields(),
                Examples = new[]
                {
                    "halcyon-admin process shutdown --confirm simulator-pod-1-9000 --delay-seconds 300 --message \"Maintenance\" --wait   # asks for a yes at a terminal",
                    "halcyon-admin process shutdown --yes --all --urls http://region-a:9701,http://region-b:9701 --confirm all --idempotency-key stop-2026-11-17",
                },
            },
            new CommandSpec
            {
                Group = "process", Verb = "restart", Method = "POST", Route = "/v1/process/restart", Needs = "process:control", Destructive = true, Idempotent = true, StartsJob = true, Fanout = true,
                View = ViewSpec.Record("exitCode", "runId", "jobId", "state", "kind", "target"),
                Summary = "Restarts the process with exit code 63: the whole process and every region in it (there is no per-region restart here). A region process only.",
                Params = StopFields(),
                Examples = new[] { "halcyon-admin process restart --confirm simulator-pod-1-9000 --delay-seconds 120 --wait" },
            },
            new CommandSpec
            {
                Group = "process", Verb = "cancel-shutdown", Method = "DELETE", Route = "/v1/process/shutdown", Needs = "process:control", Fanout = true,
                View = ViewSpec.Record(JobColumns),
                Summary = "Cancels the countdown of a shutdown that has not fired; agents are told it was aborted.",
            },
            new CommandSpec
            {
                Group = "process", Verb = "cancel-restart", Method = "DELETE", Route = "/v1/process/restart", Needs = "process:control", Fanout = true,
                View = ViewSpec.Record(JobColumns),
                Summary = "Cancels the countdown of a restart that has not fired; agents are told it was aborted.",
            },

            // Alerts to agents.
            new CommandSpec
            {
                Group = "alert", Verb = "process", Method = "POST", Route = "/v1/process/alerts", Needs = "announce:write", Idempotent = true, Fanout = true,
                View = ViewSpec.Record("delivered"),
                Summary = "Sends a general alert to every agent of every region this process runs. To alert several processes, use --all.",
                Params = new[] { Message() },
                Examples = new[] { "halcyon-admin alert process --message \"Restart in 5 minutes\"" },
            },
            new CommandSpec
            {
                Group = "alert", Verb = "region", Method = "POST", Route = "/v1/running-regions/{id}/alerts", Needs = "announce:write", Idempotent = true,
                View = ViewSpec.Record("delivered"),
                Summary = "Sends a general alert to every agent of one running region.",
                Params = new[] { RegionId(), Message() },
            },
            new CommandSpec
            {
                Group = "alert", Verb = "agent", Method = "POST", Route = "/v1/running-regions/{id}/agents/{agentId}/alerts", Needs = "announce:write", Idempotent = true,
                View = ViewSpec.Record("delivered"),
                Summary = "Sends an alert to one agent, by id, in one running region.",
                Params = new[] { RegionId(), Id("agentId", "AGENT_ID", "The agent's id (running-region agents shows them)."), Message() },
            },

            // The regions a process is running now (not definitions: those are `region`).
            new CommandSpec
            {
                Group = "running-region", Verb = "list", Method = "GET", Route = "/v1/running-regions", Needs = "regions:read",
                View = ViewSpec.Rows("regions", RunningRegionColumns),
                Summary = "Lists the regions this process is running now.",
            },
            new CommandSpec
            {
                Group = "running-region", Verb = "show", Method = "GET", Route = "/v1/running-regions/{id}", Needs = "regions:read",
                View = ViewSpec.Record(RunningRegionColumns),
                Summary = "Shows one running region.",
                Params = new[] { RegionId() },
            },
            new CommandSpec
            {
                Group = "running-region", Verb = "agents", Method = "GET", Route = "/v1/running-regions/{id}/agents", Needs = "diagnostics:read",
                View = ViewSpec.Rows("agents", "id", "name", "kind", "regionId"),
                Summary = "Lists the agents in a running region: id, name, kind (root, child or bot) and the region.",
                Params = new[] { RegionId() },
            },
            new CommandSpec
            {
                Group = "running-region", Verb = "owners", Method = "GET", Route = "/v1/running-regions/{id}/owners", Needs = "diagnostics:read",
                View = ViewSpec.Rows("owners", "ownerId", "name", "objects", "prims"),
                Summary = "Lists who owns objects in a running region, most prims first: id, name, objects and prims (at most 1000 owners).",
                Params = new[] { RegionId(), Query("minPrims", ParamType.Integer, "Leave out owners with fewer prims (0 to 10000000; default 1).", flag: "min-prims", min: 0, max: 10000000) },
            },
            new CommandSpec
            {
                Group = "running-region", Verb = "object", Method = "GET", Route = "/v1/running-regions/{id}/objects/{uuid}", Needs = "diagnostics:read",
                View = ViewSpec.Record("id", "localId", "name", "isRoot", "position", "root"),
                Summary = "Shows one part of an object in a running region, by its UUID: name, local id, position and its root prim.",
                Params = new[] { RegionId(), Id("uuid", "OBJECT_UUID", "The object part's UUID.") },
            },

            // The lifecycle of a running region (ADR 0037 decision 5a): a region goes offline and online inside its process, which stays up. Offline deletes nothing.
            new CommandSpec
            {
                Group = "running-region", Verb = "backup", Method = "POST", Route = "/v1/running-regions/{id}/backup", Needs = "regions:control", Idempotent = true, StartsJob = true,
                View = ViewSpec.Record(JobAcceptedColumns),
                Summary = "Persists every changed object of a running region now, as a job (one at a time per region).",
                Params = new[] { RegionId() },
            },
            // The lag-storm lever (ADR 0037 "Console leftovers, 2026-11-18"): a region's scripts, script collision events and physics, on or off, now and not stored.
            new CommandSpec
            {
                Group = "running-region", Verb = "debug-show", Method = "GET", Route = "/v1/running-regions/{id}/debug", Needs = "diagnostics:read",
                View = ViewSpec.Record("scripting", "collisions", "physics"),
                Summary = "Shows whether a running region's scripts, script collision events and physics are running (true) or stopped (false).",
                Params = new[] { RegionId() },
            },
            new CommandSpec
            {
                Group = "running-region", Verb = "debug", Method = "PUT", Route = "/v1/running-regions/{id}/debug", Needs = "regions:control", NeedsABodyProperty = true,
                View = ViewSpec.Record("scripting", "collisions", "physics"),
                Summary = "The lag-storm lever: stops (off) or starts (on) a running region's scripts, script collision events and physics, now. Not stored: the region runs everything its settings allow when it starts again. Deletes nothing, so it asks for no confirmation. Give at least one switch.",
                Params = new[]
                {
                    RegionId(),
                    Body("scripting", ParamType.OnOff, "on to run the region's scripts, off to unload them all (a script switched on again resumes from the state stored with its object).", arg: "on|off"),
                    Body("collisions", ParamType.OnOff, "on to deliver collision events to scripts, off to drop them.", arg: "on|off"),
                    Body("physics", ParamType.OnOff, "on to step the region's physics, off to stop it (objects freeze where they are).", arg: "on|off"),
                },
                Examples = new[] { "halcyon-admin running-region debug 123e4567-e89b-12d3-a456-426614174000 --scripting off --physics off" },
            },
            // The wind of a running region (ADR physics/0007 item 6): the Zephyr settings objects feel, now and not stored.
            new CommandSpec
            {
                Group = "running-region", Verb = "wind-show", Method = "GET", Route = "/v1/running-regions/{id}/wind", Needs = "diagnostics:read",
                View = ViewSpec.Record("plugin", "avgStrength", "varStrength", "avgDirection", "varDirection", "rateChangeAloft", "rateChangeFlutter", "avgWaterStrength", "varWaterStrength"),
                Summary = "Shows the settings of a running region's wind: the active wind model, the strength (m/s), direction (degrees) and rates of its wind, and the strength of the sea's currents (m/s). A setting the model does not have is empty.",
                Params = new[] { RegionId() },
            },
            new CommandSpec
            {
                Group = "running-region", Verb = "wind", Method = "PUT", Route = "/v1/running-regions/{id}/wind", Needs = "regions:control", NeedsABodyProperty = true,
                View = ViewSpec.Record("plugin", "avgStrength", "varStrength", "avgDirection", "varDirection", "rateChangeAloft", "rateChangeFlutter", "avgWaterStrength", "varWaterStrength"),
                Summary = "Sets the wind of a running region, which objects feel through the air and the sea: any of the settings, at least one. Takes effect at the wind model's next update (about three seconds) and is not stored: the region reads its [Wind] settings when it starts again. Deletes nothing, so it asks for no confirmation.",
                Params = new[]
                {
                    RegionId(),
                    Body("avgStrength", ParamType.Number, "The mean wind speed, 0 to 100 m/s (the default is 1.5).", arg: "M_PER_S", flag: "avg-strength"),
                    Body("varStrength", ParamType.Number, "How far the wind speed varies from the mean, 0 to 100 m/s (the default is 0.4).", arg: "M_PER_S", flag: "var-strength"),
                    Body("avgDirection", ParamType.Number, "The mean direction the wind blows towards, -360 to 360 degrees.", arg: "DEGREES", flag: "avg-direction"),
                    Body("varDirection", ParamType.Number, "How far the direction varies, 0 to 360 degrees (the default is 30).", arg: "DEGREES", flag: "var-direction"),
                    Body("rateChangeAloft", ParamType.Number, "How fast the wind aloft changes, 0 to 1000 (the default is 1).", arg: "RATE", flag: "rate-change-aloft"),
                    Body("rateChangeFlutter", ParamType.Number, "How fast the wind's direction flutters, 0 to 1000 (the default is 64).", arg: "RATE", flag: "rate-change-flutter"),
                    Body("avgWaterStrength", ParamType.Number, "The mean speed of the sea's currents, 0 to 50 m/s (the default is 0.2).", arg: "M_PER_S", flag: "avg-water-strength"),
                    Body("varWaterStrength", ParamType.Number, "How far the currents' speed varies, 0 to 50 m/s (the default is 0.2).", arg: "M_PER_S", flag: "var-water-strength"),
                },
                Examples = new[] { "halcyon-admin running-region wind 123e4567-e89b-12d3-a456-426614174000 --avg-strength 8 --var-strength 3 --avg-direction 90" },
            },
            // The combat settings of a running region (ADR scripting/0010 point 13): the two damage switches, Second Life's eight settings and Halcyon's four; stored, and live at once.
            new CommandSpec
            {
                Group = "running-region", Verb = "combat-show", Method = "GET", Route = "/v1/running-regions/{id}/combat", Needs = "diagnostics:read",
                View = ViewSpec.Record("entireRegionDamage", "allowDamage", "allowDamageAdjust", "restrictCombatLog", "restoreHealth", "invulnerabilityTime", "damageThrottle", "healthRegenRate", "deathAction", "damageLimit", "damageAdjustFloor", "damageAdjustCeiling", "healThrottle", "impactDamage"),
                Summary = "Shows the combat settings of a running region: the two damage switches (entireRegionDamage, the estate window's Allow Damage, and allowDamage, the old setting that must be on for any damage), Second Life's eight settings and Halcyon's four. A bound that is not set is empty.",
                Params = new[] { RegionId() },
            },
            new CommandSpec
            {
                Group = "running-region", Verb = "combat", Method = "PUT", Route = "/v1/running-regions/{id}/combat", Needs = "regions:control", NeedsABodyProperty = true,
                View = ViewSpec.Record("entireRegionDamage", "allowDamage", "allowDamageAdjust", "restrictCombatLog", "restoreHealth", "invulnerabilityTime", "damageThrottle", "healthRegenRate", "deathAction", "damageLimit", "damageAdjustFloor", "damageAdjustCeiling", "healThrottle", "impactDamage"),
                Summary = "Sets the combat settings of a running region: any of them, at least one. The change is stored and takes effect at once; when a damage switch changes, every viewer is sent the region's flags again. Deletes nothing, so it asks for no confirmation.",
                Params = new[]
                {
                    RegionId(),
                    Body("entireRegionDamage", ParamType.OnOff, "on to make the whole region damage land (what ticking Allow Damage in the estate window does, with allow-damage); off to leave damage to the parcels' own flag.", arg: "on|off", flag: "entire-region-damage"),
                    Body("allowDamage", ParamType.OnOff, "The old setting: off, and no damage happens in the region at all, whatever the parcels say (a region that was safe stays safe until it is turned on).", arg: "on|off", flag: "allow-damage"),
                    Body("allowDamageAdjust", ParamType.OnOff, "on to let scripts adjust incoming damage with on_damage (the default), off to apply it as it comes.", arg: "on|off", flag: "allow-damage-adjust"),
                    Body("restrictCombatLog", ParamType.OnOff, "on to drop what a script says on the combat log's channel (the region's own lines are not affected), off to let scripts write there (the default).", arg: "on|off", flag: "restrict-combat-log"),
                    Body("restoreHealth", ParamType.OnOff, "on to restore an avatar's health to 100 when it dies (the default), off to leave it at 0.", arg: "on|off", flag: "restore-health"),
                    Body("invulnerabilityTime", ParamType.Number, "Seconds after a death in which the avatar can neither deal nor receive damage, 0 to 60 (the default is 0).", arg: "SECONDS", flag: "invulnerability-time"),
                    Body("damageThrottle", ParamType.Number, "The most damage one source object may do to one target in a second, 0 or more; 0 is none (the default).", arg: "PER_SECOND", flag: "damage-throttle"),
                    Body("healthRegenRate", ParamType.Number, "Points of health regained a second, 0 to 100; 0 is never (the default is one every six seconds).", arg: "POINTS_PER_SECOND", flag: "health-regen-rate"),
                    Body("deathAction", ParamType.Integer, "What happens to an avatar that dies: 0 home (the default), 1 the parcel's landing point, 2 the region's telehub, 3 nothing.", arg: "N", flag: "death-action", min: 0, max: 3),
                    Body("damageLimit", ParamType.Number, "The most one damage event may do, 0 or more; 0 is no limit (the default).", arg: "AMOUNT", flag: "damage-limit"),
                    Body("damageAdjustFloor", ParamType.Number, "The least a script's llAdjustDamage may set (Halcyon's own setting); unset by default, and the floor must not be above the ceiling.", arg: "AMOUNT", flag: "damage-adjust-floor"),
                    Body("damageAdjustCeiling", ParamType.Number, "The most a script's llAdjustDamage may set (Halcyon's own setting); unset by default.", arg: "AMOUNT", flag: "damage-adjust-ceiling"),
                    Body("healThrottle", ParamType.Number, "The most healing one source may do to one target in a second, 0 or more (Halcyon's own setting); unset by default: healing is not capped.", arg: "PER_SECOND", flag: "heal-throttle"),
                    Body("impactDamage", ParamType.OnOff, "on to let a prim that hits an avatar hurt it by its momentum (the default), off for no impact damage (Halcyon's own setting).", arg: "on|off", flag: "impact-damage"),
                    Body("unset", ParamType.StringList, "A bound to put back to unset: damageAdjustFloor, damageAdjustCeiling or healThrottle (repeat the option).", arg: "NAME", flag: "unset"),
                },
                Examples = new[] { "halcyon-admin running-region combat 123e4567-e89b-12d3-a456-426614174000 --death-action 3 --damage-limit 50 --unset damageAdjustFloor" },
            },
            new CommandSpec
            {
                Group = "running-region", Verb = "stop", Method = "DELETE", Route = "/v1/running-regions/{id}", Needs = "regions:control", Destructive = true, Idempotent = true, StartsJob = true, KeepStoppedOption = true,
                View = ViewSpec.Record("jobId", "state", "kind", "target", "dryRun", "regionName", "agents"),
                Summary = "Takes a running region offline inside its process, which stays up: the agents are logged out, the objects are persisted, the region leaves the grid. It deletes nothing. A job. With --keep-stopped once the stop is accepted it also disables the region's definition so it stays offline across a restart.",
                Params = new[]
                {
                    RegionId(),
                    Confirm("The region's name (running-region show): the guard against the wrong region. Left out, the server says what it must be."),
                    Body("delaySeconds", ParamType.Integer, "Count down this many seconds first (0 to 86400), alerting the region's agents; the job can be cancelled while it counts. Default: now.", min: 0, max: 86400, flag: "delay-seconds"),
                    Body("message", ParamType.String, "What the agents are told (at most 200 characters; needs --delay-seconds).", arg: "TEXT"),
                    DryRun("the agents that would be logged out"),
                },
                Examples = new[]
                {
                    "halcyon-admin running-region stop 123e4567-e89b-12d3-a456-426614174000 --confirm \"Plaza\" --delay-seconds 300 --message \"Maintenance\" --wait",
                    "halcyon-admin running-region stop REGION_ID --confirm Plaza --keep-stopped --definitions-url http://userserver:9701 --yes",
                },
            },
            new CommandSpec
            {
                Group = "running-region", Verb = "start", Method = "POST", Route = "/v1/running-regions", Needs = "regions:control", Idempotent = true, StartsJob = true,
                View = ViewSpec.Record(JobAcceptedColumns),
                Summary = "Brings a region this process is configured for online (its region file or definition), as a job: 404 for one that is not this process's, 409 for one that is running, one whose definition is disabled (region update --enabled true first) or while this process already runs a region.",
                Params = new[] { Body("regionId", ParamType.String, "The id of the region to bring online (region list shows the definitions).", required: true, arg: "REGION_ID", flag: "region-id") },
            },

            // The logins of a region process.
            new CommandSpec
            {
                Group = "process", Verb = "logins", Method = "GET", Route = "/v1/process/logins", Needs = "regions:read", Fanout = true,
                View = ViewSpec.Record("enabled"),
                Summary = "Shows whether this process admits viewer logins.",
            },
            new CommandSpec
            {
                Group = "process", Verb = "set-logins", Method = "PUT", Route = "/v1/process/logins", Needs = "regions:control", Fanout = true,
                View = ViewSpec.Record("enabled"),
                Summary = "Turns this process's viewer logins on or off (agents already in a region stay). Idempotent.",
                Params = new[] { Body("enabled", ParamType.Boolean, "true to admit logins, false to refuse them.", required: true, arg: "true|false") },
            },

            // Sessions: an agent, by id.
            new CommandSpec
            {
                Group = "agent", Verb = "caps", Method = "GET", Route = "/v1/running-regions/{id}/agents/{agentId}/capabilities", Needs = "diagnostics:read",
                View = ViewSpec.Record("agentId", "capabilities"),
                Summary = "Lists the names of the capabilities registered for an agent in a running region. Names only: a capability's path is a secret and is never shown.",
                Params = new[] { RegionId(), AgentId() },
            },
            new CommandSpec
            {
                Group = "agent", Verb = "kick", Method = "POST", Route = "/v1/running-regions/{id}/agents/{agentId}/kick", Needs = "sessions:write", Idempotent = true,
                View = ViewSpec.Record("kicked"),
                Summary = "Kicks one agent, by id, from one running region: it is told, and its circuit is closed.",
                Params = new[] { RegionId(), AgentId(), Body("message", ParamType.String, "What the agent is shown (1 to 230 characters of plain text). Default: a standard text.", arg: "TEXT") },
            },
            new CommandSpec
            {
                Group = "agent", Verb = "teleport", Method = "POST", Route = "/v1/running-regions/{id}/agents/{agentId}/teleport", Needs = "sessions:write", Idempotent = true,
                View = ViewSpec.Record("requested"),
                Summary = "Force-teleports one agent, by id, to a region (by name) and a position in it. Whether the destination exists is the grid's answer to the viewer.",
                Params = new[]
                {
                    RegionId(), AgentId(),
                    Body("regionName", ParamType.String, "The destination region's name.", required: true, arg: "NAME", flag: "region-name"),
                    Body("x", ParamType.Integer, "X in the region, 0 to 255.", required: true, min: 0, max: 255),
                    Body("y", ParamType.Integer, "Y in the region, 0 to 255.", required: true, min: 0, max: 255),
                    Body("z", ParamType.Integer, "Z (altitude), 0 to 4000.", required: true, min: 0, max: 4000),
                },
            },
            new CommandSpec
            {
                Group = "agent", Verb = "logoff", Method = "POST", Route = "/v1/users/{id}/logoff", Needs = "sessions:write", Idempotent = true,
                View = ViewSpec.Record("loggedOff"),
                Summary = "Logs an account off the grid, by account id (point --url at the user server): the region it is in is told to log the agent off, and the agent is marked offline.",
                Note = "a log-off does not end the browser sessions made on the grid pages' sign-in page. If the account may be in the wrong hands and the grid has the sign-in page, also run: halcyon-admin user end-web-sessions USER",
                Params = new[] { AccountId(), Body("message", ParamType.String, "What the agent is shown (1 to 230 characters of plain text). Default: a standard text.", arg: "TEXT") },
            },

            // Moderation. Adding an entry deletes nothing; `nuke` and `blacklist purge` are the only routes that delete content, per region.
            new CommandSpec
            {
                Group = "blacklist", Verb = "list", Method = "GET", Route = "/v1/process/blacklist", Needs = "diagnostics:read",
                View = ViewSpec.Rows("entries", "kind", "value"),
                Summary = "Lists the blacklist this process's regions enforce.",
            },
            new CommandSpec
            {
                Group = "blacklist", Verb = "add", Method = "POST", Route = "/v1/process/blacklist", Needs = "moderation:write", Idempotent = true,
                View = ViewSpec.Record("added", "persisted"),
                Summary = "Adds a blacklist entry to every region of the process. It deletes nothing: objects already there stay until blacklist purge.",
                Params = new[] { BlacklistKind(), BlacklistValue() },
            },
            new CommandSpec
            {
                Group = "blacklist", Verb = "remove", Method = "DELETE", Route = "/v1/process/blacklist", Needs = "moderation:write",
                View = ViewSpec.Record("removed", "persisted"),
                Summary = "Removes one blacklist entry (a kind and a value).",
                Params = new[]
                {
                    Query("kind", ParamType.String, "owner, creator, name or user.", arg: "KIND", required: true),
                    Query("value", ParamType.String, "The entry's UUID (or text).", arg: "VALUE", required: true),
                },
            },
            new CommandSpec
            {
                Group = "blacklist", Verb = "clear", Method = "POST", Route = "/v1/process/blacklist:clear", Needs = "moderation:write", Destructive = true, Idempotent = true,
                View = ViewSpec.Record("cleared"),
                Summary = "Removes every blacklist entry of every kind: it lifts every ban.",
                Params = new[] { Confirm("The word clear: the guard. Left out, the server says what it must be.") },
            },
            new CommandSpec
            {
                Group = "blacklist", Verb = "purge", Method = "POST", Route = "/v1/running-regions/{id}/blacklist:purge", Needs = "moderation:write", Destructive = true, Idempotent = true, StartsJob = true,
                View = ViewSpec.Record("jobId", "state", "kind", "target", "dryRun", "objects", "prims", "total"),
                Summary = "Deletes the objects one blacklist entry names from ONE region, from the region and the database, as a job. --dry-run counts them.",
                Params = new[]
                {
                    RegionId(), BlacklistKind(), BlacklistValue(),
                    Confirm("The word purge: the guard. Left out, the server says what it must be."),
                    Body("confirmMany", ParamType.Switch, "Needed when the purge would delete more than half of the region's objects (--dry-run shows the count).", flag: "confirm-many"),
                    DryRun("the objects"),
                },
            },
            new CommandSpec
            {
                Verb = "nuke", Method = "POST", Route = "/v1/running-regions/{id}/nuke", Needs = "moderation:write", Destructive = true, Idempotent = true, StartsJob = true,
                View = ViewSpec.Record("jobId", "state", "kind", "target", "dryRun", "objects", "prims", "total"),
                Summary = "Deletes every object of one owner from ONE region, from the region and the database, as a job; the owner is also barred from rezzing for an hour. --dry-run counts them and deletes nothing.",
                Params = new[]
                {
                    RegionId(),
                    Body("ownerId", ParamType.String, "The owner's UUID, or all for every owner's objects (attachments spared).", required: true, arg: "UUID|all", flag: "owner-id"),
                    Confirm("The same text as --owner-id (a lower-case UUID, or all): the guard. Left out, the server says what it must be."),
                    DryRun("the objects"),
                },
                Examples = new[] { "halcyon-admin nuke REGION_ID --owner-id 123e4567-e89b-12d3-a456-426614174000 --confirm 123e4567-e89b-12d3-a456-426614174000 --dry-run" },
            },

            // Content (ADR 0037 decision 8): a file name in the process's content folder, never a path; every route names its region by id.
            new CommandSpec
            {
                Group = "archive", Verb = "list", Method = "GET", Route = "/v1/process/content", Needs = "content:read",
                View = ViewSpec.Rows("files", "name", "size", "modified"),
                Summary = "Lists the files in this process's content folder (point --url at a region process): the archives and heightmaps an administrator has put there, and what a save wrote.",
            },
            new CommandSpec
            {
                Group = "archive", Verb = "scan", Method = "POST", Route = "/v1/running-regions/{id}/archives:scan", Needs = "content:read", Idempotent = true, StartsJob = true,
                View = ViewSpec.Record(JobAcceptedColumns),
                Summary = "Reads an archive in the content folder and reports who created the assets its objects use, as a job. Changes nothing.",
                Params = new[] { RegionId(), File() },
            },
            new CommandSpec
            {
                Group = "archive", Verb = "load", Method = "POST", Route = "/v1/running-regions/{id}/archives:load", Needs = "content:write", Destructive = true, Idempotent = true, StartsJob = true,
                View = ViewSpec.Record("jobId", "state", "kind", "target", "dryRun", "file", "archiveObjects", "archiveAssets", "replacesTerrain", "replacesSettings", "regionObjects"),
                Summary = "Loads an archive from the content folder into ONE region, REPLACING its objects (no-copy ones stay), terrain and settings, as a job. A job cancelled before it has read the whole archive leaves the region as it was. --dry-run counts what it holds and would replace.",
                Params = new[]
                {
                    RegionId(), File(),
                    Confirm("The word load: the guard. Left out, the server says what it must be."),
                    Body("allowReassign", ParamType.Switch, "Give objects whose owner is not an account on this grid to the estate owner instead.", flag: "allow-reassign"),
                    Body("ignoreErrors", ParamType.Switch, "Skip objects that cannot be read instead of stopping (a filtered load does by default).", flag: "ignore-errors"),
                    Body("allowedIds", ParamType.StringList, "A filtered load: only objects owned or created by this id (repeat the option; up to 1000).", flag: "allowed-id", arg: "UUID"),
                    DryRun("what the archive holds and what would be replaced"),
                },
                Examples = new[] { "halcyon-admin archive load REGION_ID --file plaza.oar --confirm load --dry-run", "halcyon-admin archive load REGION_ID --file plaza.oar --confirm load --wait" },
            },
            new CommandSpec
            {
                Group = "archive", Verb = "save", Method = "POST", Route = "/v1/running-regions/{id}/archives:save", Needs = "content:write", Idempotent = true, StartsJob = true,
                View = ViewSpec.Record(JobAcceptedColumns),
                Summary = "Saves ONE region to an archive in the content folder, as a job. Written under a temporary name and renamed when complete: a failed or cancelled save leaves nothing under the name. An existing file is refused unless --overwrite.",
                Params = new[]
                {
                    RegionId(), File(),
                    Body("storeAssets", ParamType.Boolean, "true to include the assets (a larger archive), false for the objects, terrain and settings only.", required: true, flag: "store-assets"),
                    Body("overwrite", ParamType.Switch, "Replace the file if it exists."),
                    Body("allowedCreators", ParamType.StringList, "A portable archive: assets included, only those this creator made (repeat the option; up to 1000).", flag: "allowed-creator", arg: "UUID"),
                },
            },
            new CommandSpec
            {
                Group = "terrain", Verb = "fill", Method = "POST", Route = "/v1/running-regions/{id}/terrain:fill", Needs = "content:write", Destructive = true, Idempotent = true,
                View = ViewSpec.Record(TerrainColumns),
                Summary = "Sets every height of ONE region's terrain to a value, REPLACING the terrain.",
                Params = new[] { RegionId(), Num("value", "The height in meters, -10000 to 10000."), Confirm("The word fill: the guard. Left out, the server says what it must be.") },
            },
            new CommandSpec
            {
                Group = "terrain", Verb = "elevate", Method = "POST", Route = "/v1/running-regions/{id}/terrain:elevate", Needs = "content:write", Idempotent = true,
                View = ViewSpec.Record(TerrainColumns),
                Summary = "Raises every height of ONE region's terrain by an amount.",
                Params = new[] { RegionId(), Num("amount", "Meters to add, -10000 to 10000.") },
            },
            new CommandSpec
            {
                Group = "terrain", Verb = "lower", Method = "POST", Route = "/v1/running-regions/{id}/terrain:lower", Needs = "content:write", Idempotent = true,
                View = ViewSpec.Record(TerrainColumns),
                Summary = "Lowers every height of ONE region's terrain by an amount.",
                Params = new[] { RegionId(), Num("amount", "Meters to take away, -10000 to 10000.") },
            },
            new CommandSpec
            {
                Group = "terrain", Verb = "multiply", Method = "POST", Route = "/v1/running-regions/{id}/terrain:multiply", Needs = "content:write", Idempotent = true,
                View = ViewSpec.Record(TerrainColumns),
                Summary = "Multiplies every height of ONE region's terrain by a factor (0 is refused: use terrain fill).",
                Params = new[] { RegionId(), Num("factor", "The factor, -10000 to 10000.") },
            },
            new CommandSpec
            {
                Group = "terrain", Verb = "flip", Method = "POST", Route = "/v1/running-regions/{id}/terrain:flip", Needs = "content:write", Idempotent = true,
                View = ViewSpec.Record(TerrainColumns),
                Summary = "Mirrors ONE region's terrain about the x or y axis.",
                Params = new[] { RegionId(), Body("direction", ParamType.String, "x or y.", required: true, arg: "x|y") },
            },
            new CommandSpec
            {
                Group = "terrain", Verb = "rescale", Method = "POST", Route = "/v1/running-regions/{id}/terrain:rescale", Needs = "content:write", Idempotent = true,
                View = ViewSpec.Record(TerrainColumns),
                Summary = "Rescales ONE region's terrain to fit between two heights. Equal limits are refused (use terrain fill); a flat terrain has nothing to stretch.",
                Params = new[] { RegionId(), Num("min", "The lowest height after rescaling, in meters."), Num("max", "The highest height after rescaling, in meters.") },
            },
            new CommandSpec
            {
                Group = "terrain", Verb = "bake", Method = "POST", Route = "/v1/running-regions/{id}/terrain:bake", Needs = "content:write", Idempotent = true,
                View = ViewSpec.Record(TerrainColumns),
                Summary = "Saves ONE region's current terrain as its revert map (replacing the old revert map).",
                Params = new[] { RegionId() },
            },
            new CommandSpec
            {
                Group = "terrain", Verb = "revert", Method = "POST", Route = "/v1/running-regions/{id}/terrain:revert", Needs = "content:write", Destructive = true, Idempotent = true,
                View = ViewSpec.Record(TerrainColumns),
                Summary = "Loads ONE region's revert map (what bake last saved, or the terrain as it was last loaded) into its terrain, REPLACING the terrain.",
                Params = new[] { RegionId(), Confirm("The word revert: the guard. Left out, the server says what it must be.") },
            },
            new CommandSpec
            {
                Group = "terrain", Verb = "load", Method = "POST", Route = "/v1/running-regions/{id}/terrain:load", Needs = "content:write", Destructive = true, Idempotent = true,
                View = ViewSpec.Record(TerrainColumns),
                Summary = "Loads a heightmap file from the content folder into ONE region's terrain, REPLACING it (the extension chooses the format: .r32, .raw, .png, .bmp, .tif ...). The four --file-width ... --start-y options together load one section of a larger file.",
                Params = new[]
                {
                    RegionId(), File(),
                    Confirm("The word load: the guard. Left out, the server says what it must be."),
                    Body("fileWidth", ParamType.Integer, "A tile load: the file's width in regions (1 to 4096).", min: 1, max: 4096, flag: "file-width"),
                    Body("fileHeight", ParamType.Integer, "A tile load: the file's height in regions (1 to 4096).", min: 1, max: 4096, flag: "file-height"),
                    Body("startX", ParamType.Integer, "A tile load: the region X coordinate of the file's first section.", min: 0, max: 1048575, flag: "start-x"),
                    Body("startY", ParamType.Integer, "A tile load: the region Y coordinate of the file's first section.", min: 0, max: 1048575, flag: "start-y"),
                },
            },
            new CommandSpec
            {
                Group = "terrain", Verb = "save", Method = "POST", Route = "/v1/running-regions/{id}/terrain:save", Needs = "content:write", Idempotent = true,
                View = ViewSpec.Record("file"),
                Summary = "Saves ONE region's terrain to a heightmap file in the content folder (the extension chooses the format), through a temporary file. An existing file is refused unless --overwrite.",
                Params = new[] { RegionId(), File(), Body("overwrite", ParamType.Switch, "Replace the file if it exists.") },
            },

            // Estates: the user server serves them.
            new CommandSpec
            {
                Group = "estate", Verb = "list", Method = "GET", Route = "/v1/estates", Needs = "estates:read",
                View = ViewSpec.Rows("estates", "id", "name", "ownerId", "regions"),
                Summary = "Lists the estates, a page at a time (point --url at the user server).",
                Params = new[] { Limit(), Offset() },
            },
            new CommandSpec
            {
                Group = "estate", Verb = "show", Method = "GET", Route = "/v1/estates/{id}", Needs = "estates:read",
                View = ViewSpec.Record("id", "name", "ownerId", "managers", "regions"),
                Summary = "Shows one estate: its owner, its managers and the regions in it.",
                Params = new[] { EstateId() },
            },
            new CommandSpec
            {
                Group = "estate", Verb = "put-region", Method = "PUT", Route = "/v1/estates/{id}/regions/{regionId}", Needs = "estates:write",
                View = ViewSpec.Record("estateId", "regionId", "previousEstateId", "revocation"),
                Summary = "Puts a region in an estate, replacing the one it was in. A region that is running keeps the estate it loaded until it is taken offline and brought online again.",
                Params = new[] { EstateId(), Id("regionId", "REGION_ID", "The region's id (region list shows the definitions; a region that has run is known too).") },
            },
            new CommandSpec
            {
                Group = "estate", Verb = "set-owner", Method = "PUT", Route = "/v1/estates/{id}/owner", Needs = "estates:write",
                View = ViewSpec.Record("estateId", "ownerId", "previousOwnerId", "revocation"),
                Summary = "Sets an estate's owner to an account. Refused (estate_region_running) while any region of the estate is registered with the grid: a running region would write the old owner back, so take it offline first. The old and the new owner's admin API tokens are revoked.",
                Params = new[] { EstateId(), Body("ownerId", ParamType.String, "The account's id or name.", required: true, flag: "owner-id", account: true) },
            },
            new CommandSpec
            {
                Group = "estate", Verb = "set-managers", Method = "PUT", Route = "/v1/estates/{id}/managers", Needs = "estates:write",
                View = ViewSpec.Record("estateId", "managers", "added", "removed", "revocation"),
                Summary = "Replaces an estate's list of managers (0 to 100 accounts; give no --manager for none). Refused (estate_region_running) while any region of the estate is registered with the grid. The tokens of every manager added or removed are revoked.",
                Params = new[] { EstateId(), Body("managers", ParamType.StringList, "A manager's account id or name (repeat the option). A single empty value, --manager \"\", is the empty list.", required: true, flag: "manager", account: true) },
            },

            // Look-alike names: the user server serves them.
            new CommandSpec
            {
                Group = "names", Verb = "reserved-list", Method = "GET", Route = "/v1/names/reserved", Needs = "names:read",
                View = ViewSpec.Rows("patterns", "id", "pattern", "created", "createdBy"),
                Summary = "Lists the reserved name patterns (at most 200; plain text with * for any run of characters). A name that matches one is refused as an account, group, region or estate name unless the creator holds the override (point --url at the user server).",
            },
            new CommandSpec
            {
                Group = "names", Verb = "reserved-add", Method = "POST", Route = "/v1/names/reserved", Needs = "names:write",
                View = ViewSpec.Record("id", "pattern", "created", "createdBy"),
                Summary = "Adds a reserved name pattern: plain text with * for any run of characters, not a regular expression. It is matched against the case folded, skeletonised name with its combining marks removed. Every process sees it within five seconds. Names that exist are not changed.",
                Params = new[] { Body("pattern", ParamType.String, "The pattern, 1 to 64 characters, for example *halcyon* or admin.", required: true, arg: "PATTERN") },
                Examples = new[] { "halcyon-admin names reserved-add \"*moderator*\"" },
            },
            new CommandSpec
            {
                Group = "names", Verb = "reserved-remove", Method = "DELETE", Route = "/v1/names/reserved/{id}", Needs = "names:write",
                View = ViewSpec.Record("id", "removed"),
                Summary = "Removes a reserved name pattern by its id (reserved-list shows them). Every process sees it within five seconds. Names that exist are not changed.",
                Params = new[] { new ParamSpec { Name = "id", In = ParamIn.Path, Type = ParamType.Integer, Required = true, Arg = "PATTERN_ID", Min = 1, Max = int.MaxValue, Help = "The pattern's id (reserved-list shows them)." } },
            },
            new CommandSpec
            {
                Group = "names", Verb = "conflicts", Method = "GET", Route = "/v1/names/conflicts", Needs = "names:read",
                View = ViewSpec.RowsWithFooter("conflicts", new[] { "unrecordedTotal" }, "id", "name", "kind", "otherIds"),
                Summary = "Reports the names that exist already and conflict: a name that looks like another of its set (lookalike, with the other ids) or matches a reserved pattern (reserved). One page of at most 200 names of the set; run it again with --cursor until it stops saying More. A report: nothing is changed. The first page ends with unrecordedTotal, how many names of the whole set hold no key of their own (names status says it too); names backfill records them. names:read shows the names and ids of accounts: by design, as users:read does.",
                Params = new[] { Query("set", ParamType.String, "accounts, groups, regions or estates.", required: true, arg: "SET"), Query("cursor", ParamType.String, "Where the last page ended (its More line gives it)."), Limit() },
            },
            new CommandSpec
            {
                Group = "names", Verb = "backfill", Method = "POST", Route = "/v1/names/backfill", Needs = "names:write",
                View = ViewSpec.Record("set", "scanned", "written", "next"),
                Summary = "Records the look-alike keys of one page of the accounts or groups that exist (at most 200). Run it again with --cursor until next is empty. Bounded and safe to repeat; the first holder of a key keeps it, and an existing conflict is never changed, only reported (names conflicts). The user server does the first full pass itself at start-up.",
                Params = new[] { Query("set", ParamType.String, "accounts or groups.", required: true, arg: "SET"), Query("cursor", ParamType.String, "Where the last page ended (the answer's next)."), Limit() },
            },
            new CommandSpec
            {
                Group = "names", Verb = "status", Method = "GET", Route = "/v1/names/status", Needs = "names:read",
                View = ViewSpec.Rows("sets", "set", "names", "unrecorded", "orphanKeys"),
                Summary = "Shows how the look-alike keys of the accounts and the groups stand, counted over the whole sets: the names of each, how many hold no key of their own (the user server records the ones not recorded yet at every start; names backfill does it on demand; a name every key of which is another's stays here and is a conflict) and how many keys have no owner (names orphans). Counts only, no name (point --url at the user server).",
            },
            new CommandSpec
            {
                Group = "names", Verb = "orphans", Method = "GET", Route = "/v1/names/orphans", Needs = "names:read",
                View = ViewSpec.Rows("orphans", "key", "ownerId", "recorded"),
                Summary = "Lists the look-alike keys whose owner no longer exists (a crash between recording a key and storing the account or group, or an account the website toolkit deleted): such a key makes a name look like one nobody has. One page of at most 200, run it again with --cursor until it stops saying More. Only keys older than ten minutes. names release frees one.",
                Params = new[] { Query("set", ParamType.String, "accounts or groups.", required: true, arg: "SET"), Query("cursor", ParamType.String, "Where the last page ended (its More line gives it)."), Limit() },
            },
            new CommandSpec
            {
                Group = "names", Verb = "release", Method = "DELETE", Route = "/v1/names/orphans/{set}/{key}", Needs = "names:write",
                View = ViewSpec.Record("set", "key", "released"),
                Summary = "Frees one orphan look-alike key by its key id (names orphans lists them), so the name it blocked can be used again. Only an orphan is deleted: a key of an account or group that exists is refused (key_not_found). The audit line names the set, never the key. No name is changed.",
                Params = new[]
                {
                    new ParamSpec { Name = "set", In = ParamIn.Path, Type = ParamType.String, Required = true, Arg = "SET", Help = "accounts or groups." },
                    new ParamSpec { Name = "key", In = ParamIn.Path, Type = ParamType.String, Required = true, Arg = "KEY", Help = "The key's id: the 32 hexadecimal characters names orphans shows." },
                },
            },
            new CommandSpec
            {
                Group = "names", Verb = "lookalikes", Method = "GET", Route = "/v1/names/lookalikes", Needs = "names:read",
                View = ViewSpec.Rows("matches", "accountId", "displayName"),
                Summary = "Finds the display names that look like a name (the same confusable skeleton): one page of at most 200 display names, run it again with --cursor until it stops saying More. A read; display names are not held to the look-alike rule, so this is how an operator finds who is posing as a name. Resetting a display name is still done in the database.",
                Params = new[] { Query("name", ParamType.String, "The name to look for, for example an account's user name or a staff member's display name.", required: true, arg: "NAME"), Query("cursor", ParamType.String, "Where the last page ended (its More line gives it)."), Limit() },
            },

            // The grid's settings: shared by every copy of the service, so none of these sets one copy's memory (ADR 0037, AGENTS.md rule 13).
            new CommandSpec
            {
                Group = "grid", Verb = "login", Method = "GET", Route = "/v1/grid/login", Needs = "diagnostics:read",
                View = ViewSpec.Record("minLevel", "text"),
                Summary = "Shows the grid's login level (a god level: an account below it cannot log in to a viewer) and its message of the day (point --url at the user server).",
            },
            new CommandSpec
            {
                Group = "grid", Verb = "set-login", Method = "PUT", Route = "/v1/grid/login", Needs = "grid:write", NeedsABodyProperty = true,
                View = ViewSpec.Record("minLevel", "text"),
                Summary = "Sets the grid's login level, its message of the day or both, for every copy of the user server. --min-level 0 reopens the grid.",
                Params = new[]
                {
                    Body("minLevel", ParamType.Integer, "The god level an account needs to log in to a viewer, 0 or more.", min: 0, max: int.MaxValue, flag: "min-level", arg: "N"),
                    Body("text", ParamType.String, "The message of the day (at most 2048 characters).", arg: "TEXT"),
                },
            },
            new CommandSpec
            {
                Group = "grid", Verb = "default-regions", Method = "GET", Route = "/v1/grid/default-regions", Needs = "diagnostics:read",
                View = ViewSpec.Record(Locations),
                Summary = "Shows where a returning user is sent when the region they asked for is down.",
            },
            new CommandSpec
            {
                Group = "grid", Verb = "set-default-regions", Method = "PUT", Route = "/v1/grid/default-regions", Needs = "grid:write",
                View = ViewSpec.Record(Locations),
                Summary = "Replaces that list, for every copy of the user server (at most 100 locations, each \"Region Name/x/y/z\"). --location \"\" makes it empty.",
                Params = new[] { Body("locations", ParamType.StringList, "A location, Region Name/x/y/z; repeat the option for each.", required: true, arg: "LOCATION", flag: "location") },
            },
            new CommandSpec
            {
                Group = "grid", Verb = "default-logins", Method = "GET", Route = "/v1/grid/default-logins", Needs = "diagnostics:read",
                View = ViewSpec.Record(Locations),
                Summary = "Shows where a new account first logs in.",
            },
            new CommandSpec
            {
                Group = "grid", Verb = "set-default-logins", Method = "PUT", Route = "/v1/grid/default-logins", Needs = "grid:write",
                View = ViewSpec.Record(Locations),
                Summary = "Replaces that list, for every copy of the user server. --location \"\" makes it empty.",
                Params = new[] { Body("locations", ParamType.StringList, "A location, Region Name/x/y/z; repeat the option for each.", required: true, arg: "LOCATION", flag: "location") },
            },
            new CommandSpec
            {
                Group = "grid", Verb = "sign-up", Method = "GET", Route = "/v1/grid/sign-up", Needs = "diagnostics:read",
                View = ViewSpec.Record("modes"),
                Summary = "Shows the sign-up modes in force: invite, open, approval, or none (an empty list: sign-up is closed). Point --url at the user server.",
            },
            new CommandSpec
            {
                Group = "grid", Verb = "set-sign-up", Method = "PUT", Route = "/v1/grid/sign-up", Needs = "grid:write",
                View = ViewSpec.Record("modes"),
                Summary = "Sets the sign-up modes for every copy of the user server: any of invite, open and approval (open and approval cannot both be in force). --mode \"\" closes sign-up whatever the configuration says.",
                Params = new[] { Body("modes", ParamType.StringList, "A mode: invite, open or approval; repeat the option for each.", required: true, arg: "MODE", flag: "mode") },
            },
            new CommandSpec
            {
                Group = "grid", Verb = "terms", Method = "GET", Route = "/v1/grid/terms", Needs = "diagnostics:read",
                View = ViewSpec.Record("version", "require"),
                Summary = "Shows the version of the terms in force (empty when none is set) and where they are asked, as configured: signup, login, both, or neither. Point --url at the user server.",
            },
            new CommandSpec
            {
                Group = "grid", Verb = "set-terms", Method = "PUT", Route = "/v1/grid/terms", Needs = "grid:write",
                View = ViewSpec.Record("version", "require"),
                Summary = "Sets the version of the terms for every copy of the user server: 1 to 32 letters, digits, dots, dashes and underscores (a date is a good one). Where the terms are asked at login, every account is asked again at its next login.",
                Params = new[] { Body("version", ParamType.String, "The label of the terms: 1 to 32 letters, digits, dots, dashes and underscores.", required: true, arg: "VERSION", flag: "terms-version") },
            },
            new CommandSpec
            {
                Group = "grid", Verb = "counts", Method = "GET", Route = "/v1/grid/counts", Needs = "grid:read",
                View = ViewSpec.Record("asOf", "online", "accounts", "logins"),
                Summary = "Shows the grid's public figures (point --url at the user server): the agents online (approximate: a viewer that crashed leaves its row until the account logs in or off), the accounts that are not soft-deleted, and the viewer logins of the last day, week and month with the distinct residents of each. Kept 60 seconds by the server; asOf says when it was read.",
            },
            new CommandSpec
            {
                Group = "grid", Verb = "registration", Method = "GET", Route = "/v1/grid/registration", Needs = "diagnostics:read",
                View = ViewSpec.Record("enabled"),
                Summary = "Shows whether regions may register with the grid server (point --url at the grid server).",
            },
            new CommandSpec
            {
                Group = "grid", Verb = "set-registration", Method = "PUT", Route = "/v1/grid/registration", Needs = "grid:write",
                View = ViewSpec.Record("enabled"),
                Summary = "Turns region registration on or off for every copy of the grid server. Off, a registered region that restarts cannot register again either.",
                Params = new[] { Body("enabled", ParamType.Boolean, "true to allow registration, false to refuse it.", required: true, arg: "true|false") },
            },

            // Jobs: what long operations run as.
            new CommandSpec
            {
                Group = "job", Verb = "list", Method = "GET", Route = "/v1/jobs", Needs = "jobs:read",
                View = ViewSpec.Rows("jobs", "jobId", "kind", "target", "state", "createdAt", "finishedAt"),
                Summary = "Lists this process's jobs, newest first (at most 200; finished ones are kept an hour).",
            },
            new CommandSpec
            {
                Group = "job", Verb = "show", Method = "GET", Route = "/v1/jobs/{id}", Needs = "jobs:read",
                View = ViewSpec.Record(JobColumns),
                Summary = "Shows one job: its state, progress, result or error.",
                Params = new[] { JobArg() },
            },
            new CommandSpec
            {
                Group = "job", Verb = "cancel", Method = "DELETE", Route = "/v1/jobs/{id}", Needs = "jobs:read",
                View = ViewSpec.Record(JobColumns),
                Summary = "Cancels a job where its work can stop (a countdown). Needs the scope that started the job as well as jobs:read.",
                Params = new[] { JobArg() },
            },

            // The process's log: the typed replacement of the console's output stream, for reading the log only.
            new CommandSpec
            {
                Group = "log", Verb = "tail", Method = "GET", Route = "/v1/diagnostics/log", Needs = "diagnostics:read", Streams = true, LogLines = true,
                View = ViewSpec.Record("line", "time", "level", "text"),
                Summary = "Prints the process's log as it is written, one entry per line: time, level, text. The scrollback first (the last 1000 entries, or those after --last-event-id), until --max-events, Ctrl-C or the server ends the stream (a revoked token ends it). Never a command's output; the server has already cleaned secrets out of every line.",
                Examples = new[] { "halcyon-admin --url http://127.0.0.1:9701 log tail --max-events 50", "halcyon-admin log tail --json" },
            },
            new CommandSpec
            {
                Group = "log", Verb = "set-level", Method = "PUT", Route = "/v1/diagnostics/log-level", Needs = "diagnostics:write",
                View = ViewSpec.Record("level", "previous"),
                Summary = "Sets the level of the process's console log (the terminal's and the stream's, not the log file's) to DEBUG, INFO, WARN or ERROR. ALL, FATAL and OFF are not set through the API.",
                Params = new[] { Body("level", ParamType.String, "DEBUG, INFO, WARN or ERROR (any case).", required: true, arg: "LEVEL") },
                Examples = new[] { "halcyon-admin log set-level --level debug" },
            },

            // The stream of job events.
            new CommandSpec
            {
                Group = "events", Verb = "tail", Method = "GET", Route = "/v1/events", Needs = "jobs:read", Streams = true,
                View = ViewSpec.Record("jobId", "kind", "target", "state", "progress"),
                Summary = "Prints every job's changes as they happen, one line each, until --max-events, Ctrl-C or the server ends the stream (a revoked token ends it).",
                Examples = new[] { "halcyon-admin events tail --max-events 20", "halcyon-admin events tail --json" },
            },

            // Sign-up invitation codes (ADR 0051 decisions 5 and 14): the user server serves them.
            new CommandSpec
            {
                Group = "sign-up", Verb = "invite", Method = "POST", Route = "/v1/sign-up/invites", Needs = "signup:write",
                View = ViewSpec.Record("id", "code", "created", "expires", "maxUses", "label", "forFirst", "forLast"),
                Summary = "Makes an invitation code and prints it: the one time it is shown (only a hash is kept, and no list, log or audit line holds it). One use and one week unless chosen. Treat the output as a secret.",
                Params = new[]
                {
                    Body("maxUses", ParamType.Integer, "How many accounts the code may make (default 1).", flag: "uses", arg: "COUNT", min: 1, max: 1000000),
                    Body("unlimited", ParamType.Switch, "Any number of uses. Not with --uses."),
                    Body("lifetimeHours", ParamType.Integer, "How long the code lasts, in hours, from one up with no limit (default 168, a week).", flag: "hours", arg: "HOURS", min: 1, max: int.MaxValue),
                    Body("noExpiry", ParamType.Switch, "The code never expires (it can still be revoked). Not with --hours.", flag: "no-expiry"),
                    Body("label", ParamType.String, "A note for you, up to 64 characters, shown in the list (never in the code).", arg: "LABEL"),
                    Body("forFirst", ParamType.String, "Bind the code to this first name: only an account of that name can use it.", flag: "for-first", arg: "FIRST"),
                    Body("forLast", ParamType.String, "Bind the code to this last name (with --for-first).", flag: "for-last", arg: "LAST"),
                },
                Examples = new[] { "halcyon-admin sign-up invite --uses 5 --hours 48 --label friends" },
            },
            new CommandSpec
            {
                Group = "sign-up", Verb = "invites", Method = "GET", Route = "/v1/sign-up/invites", Needs = "signup:read",
                View = ViewSpec.Rows("invites", "id", "label", "state", "uses", "maxUses", "created", "expires", "createdBy"),
                Summary = "Lists invitation codes by label and count, never the codes themselves. Filter by state, maker and time.",
                Params = new[]
                {
                    new ParamSpec { Name = "state", In = ParamIn.Query, Type = ParamType.String, Arg = "STATE", Help = "live, partly_used, used_up, expired, revoked or all (default all)." },
                    Query("createdBy", ParamType.Guid, "Only the codes this account made (an id or a name).", flag: "created-by", account: true),
                    Query("createdBefore", ParamType.DateTime, "Only the codes made before this time (ISO 8601).", flag: "created-before"),
                    Query("cursor", ParamType.String, "Where the last page ended (its More line gives it)."),
                    Limit(),
                },
            },
            new CommandSpec
            {
                Group = "sign-up", Verb = "revoke-invite", Method = "DELETE", Route = "/v1/sign-up/invites/{id}", Needs = "signup:write", Destructive = true,
                View = ViewSpec.Record("id", "state"),
                Summary = "Revokes one invitation code by its id (invites shows them): it can no longer be used. Accounts it already made stay.",
                Params = new[] { new ParamSpec { Name = "id", In = ParamIn.Path, Type = ParamType.Guid, Required = true, Arg = "INVITE_ID", Help = "The code's id." } },
            },
            new CommandSpec
            {
                Group = "sign-up", Verb = "clear-invite", Method = "POST", Route = "/v1/sign-up/invites/{id}/clear", Needs = "signup:write", Destructive = true,
                View = ViewSpec.Record("id", "cleared"),
                Summary = "Deletes one invitation code that can no longer be used (used up, expired or revoked), with its record of uses.",
                Params = new[] { new ParamSpec { Name = "id", In = ParamIn.Path, Type = ParamType.Guid, Required = true, Arg = "INVITE_ID", Help = "The code's id." } },
            },
            new CommandSpec
            {
                Group = "sign-up", Verb = "retire-invites", Method = "POST", Route = "/v1/sign-up/invites/retire", Needs = "signup:write", Destructive = true,
                View = ViewSpec.Record("retired"),
                Summary = "Stops every chosen code that can still be used, a partly used one too, and prints how many. A state is required (use all for every code).",
                Params = FilterParams(),
            },
            new CommandSpec
            {
                Group = "sign-up", Verb = "clear-invites", Method = "POST", Route = "/v1/sign-up/invites/clear", Needs = "signup:write", Destructive = true,
                View = ViewSpec.Record("cleared", "usesRemoved"),
                Summary = "Deletes every chosen code that can no longer be used, with its record of uses, and prints how many of each. Codes that can still be used are never cleared. A state is required.",
                Params = FilterParams(),
            },

            // The approval queue (ADR 0051 decisions 6 and 14).
            new CommandSpec
            {
                Group = "sign-up", Verb = "applications", Method = "GET", Route = "/v1/sign-up/applications", Needs = "signup:read",
                View = ViewSpec.Rows("applications", "id", "firstName", "lastName", "state", "applied", "expires", "note"),
                Summary = "Lists the applications that have not lapsed, oldest first: the name, the state (waiting, approved, rejected), the times and the note the applicant wrote (cleaned of control characters, as it is a stranger's text). Never a code.",
                Params = new[]
                {
                    new ParamSpec { Name = "state", In = ParamIn.Query, Type = ParamType.String, Arg = "STATE", Help = "waiting, approved, rejected or all (default all)." },
                    Query("cursor", ParamType.String, "Where the last page ended (its More line gives it)."),
                    Limit(),
                },
                Examples = new[] { "halcyon-admin sign-up applications --state waiting" },
            },
            new CommandSpec
            {
                Group = "sign-up", Verb = "application", Method = "GET", Route = "/v1/sign-up/applications/{id}", Needs = "signup:read",
                View = ViewSpec.RecordShowingWhole(new[] { "note" }, "id", "firstName", "lastName", "state", "applied", "expires", "decided", "decidedBy", "note"),
                Summary = "Shows one application by its id (applications lists them), with the whole note (up to 500 characters; cleaned of control characters, as it is a stranger's text).",
                Params = new[] { new ParamSpec { Name = "id", In = ParamIn.Path, Type = ParamType.Guid, Required = true, Arg = "APPLICATION_ID", Help = "The application's id." } },
            },
            new CommandSpec
            {
                Group = "sign-up", Verb = "approve", Method = "POST", Route = "/v1/sign-up/applications/{id}:approve", Needs = "signup:write",
                View = ViewSpec.Record("id", "state"),
                Summary = "Approves an application: the code its applicant holds becomes an invitation for that one name, and the applicant may come back to the status page and set a password. Safe to do twice.",
                Params = new[] { new ParamSpec { Name = "id", In = ParamIn.Path, Type = ParamType.Guid, Required = true, Arg = "APPLICATION_ID", Help = "The application's id." } },
                Examples = new[] { "halcyon-admin sign-up approve 123e4567-e89b-12d3-a456-426614174000" },
            },
            new CommandSpec
            {
                Group = "sign-up", Verb = "reject", Method = "POST", Route = "/v1/sign-up/applications/{id}:reject", Needs = "signup:write", Destructive = true,
                View = ViewSpec.Record("id", "state"),
                Summary = "Rejects an application. It is kept seven days, its name held, and then removed. Safe to do twice.",
                Params = new[] { new ParamSpec { Name = "id", In = ParamIn.Path, Type = ParamType.Guid, Required = true, Arg = "APPLICATION_ID", Help = "The application's id." } },
            },
            new CommandSpec
            {
                Group = "sign-up", Verb = "reject-applications", Method = "POST", Route = "/v1/sign-up/applications/reject", Needs = "signup:write", Destructive = true,
                View = ViewSpec.Record("rejected", "invitationsRevoked"),
                Summary = "Rejects every waiting application a filter names, in bulk, and prints how many were rejected and how many invitations an approval that stopped half way had left (revoked). A state is required and is waiting; --applied-before and --applied-after narrow it. Each is kept seven days, its name held, as one rejected alone.",
                Params = new[]
                {
                    new ParamSpec { Name = "state", In = ParamIn.Body, Type = ParamType.String, Required = true, Arg = "STATE", Help = "waiting (the only state that can be rejected)." },
                    Body("appliedBefore", ParamType.DateTime, "Only the applications made before this time (ISO 8601).", flag: "applied-before"),
                    Body("appliedAfter", ParamType.DateTime, "Only the applications made after this time (ISO 8601).", flag: "applied-after"),
                },
                Examples = new[] { "halcyon-admin sign-up reject-applications --state waiting --applied-before 2026-12-01T00:00:00Z" },
            },
        };

        private static ParamSpec[] FilterParams() => new[]
        {
            new ParamSpec { Name = "state", In = ParamIn.Body, Type = ParamType.String, Required = true, Arg = "STATE", Help = "live, partly_used, used_up, expired, revoked or all." },
            Body("createdBy", ParamType.Guid, "Only the codes this account made (an id or a name).", flag: "created-by", account: true),
            Body("createdBefore", ParamType.DateTime, "Only the codes made before this time (ISO 8601).", flag: "created-before"),
        };

        private static ParamSpec ScopeArg() => new ParamSpec { Name = "scope", In = ParamIn.Path, Type = ParamType.Scope, Required = true, Arg = "SCOPE", Help = "A scope name, for example users:read." };

        /// <summary>The groups, in the order the help lists them, with the line the help gives each.</summary>
        public static readonly IReadOnlyList<(string Name, string Summary)> Groups = new[]
        {
            ("token", "Service tokens: make, list, revoke; and what the token in use holds"),
            ("user", "Accounts: create, list, show, set a password, block, unblock, delete"),
            ("region", "Region definitions: create, list, show, update, delete, and the region:self token of a region process"),
            ("role-template", "Role templates: lists of scopes that access apply copies onto an account"),
            ("access", "Who may do what: an account's scopes, applying a template, granting and removing, who holds a scope"),
            ("im", "The instant-message bridge's links to phones (point --url at the bridge)"),
            ("process", "The process: what it is, stopping and restarting it (point --url at a region process; --all for several)"),
            ("alert", "Alerts to agents: a process, a running region or one agent (a region process)"),
            ("running-region", "The regions a process is running now: list, show, agents, backup, debug (the scripts, collisions and physics lever), wind-show and wind (the wind and the sea's currents objects feel), combat-show and combat (the damage and health settings), stop (offline) and start (online) (a region process)"),
            ("agent", "An agent: kick, teleport (a region process) or log off the grid (the user server)"),
            ("blacklist", "The blacklist a region process enforces: list, add, remove, clear, purge (nuke is a command of its own)"),
            ("archive", "Archives in a region process's content folder: list, scan, load, save (a file name, never a path)"),
            ("terrain", "A running region's terrain: fill, elevate, lower, multiply, flip, rescale, bake, revert, load, save (a region process)"),
            ("estate", "Estates: list, show, put a region in an estate, set the owner and the managers (the user server)"),
            ("sign-up", "Sign-up invitation codes (make, list, revoke, retire, clear) and the approval queue (applications, application, approve, reject) (the user server)"),
            ("names", "Look-alike names: the reserved name patterns, the report of names that conflict, the backfill of their skeletons, the display names that look like a name (the user server)"),
            ("grid", "The grid's settings, shared by every copy: login level and message, default regions and logins (user server), registration (grid server), and the public counts (user server)"),
            ("job", "Jobs: what long operations run as: list, show, cancel"),
            ("events", "The stream of job changes"),
            ("log", "The process's log: read it as it is written, and set its level (the simulator, the user server and the grid server)"),
        };

        public static CommandSpec Find(string group, string verb)
        {
            return All.FirstOrDefault(c => string.Equals(c.Group, group, StringComparison.Ordinal) && string.Equals(c.Verb, verb, StringComparison.Ordinal));
        }

        public static bool IsGroup(string word)
        {
            return All.Any(c => c.Group != null && string.Equals(c.Group, word, StringComparison.Ordinal));
        }

        public static IEnumerable<CommandSpec> InGroup(string group)
        {
            return All.Where(c => string.Equals(c.Group, group, StringComparison.Ordinal));
        }

        /// <summary>The commands with no group.</summary>
        public static IEnumerable<CommandSpec> TopLevel => All.Where(c => c.Group == null);
    }
}
