using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Halcyon.Security;
using MySqlConnector;
using Halcyon.Data.SimpleDB;

namespace Halcyon.Data.MySQL
{
    /// <summary>One scope an account was granted (<c>adminapi_account_scopes</c>). <see cref="Via"/> names the template that granted it and is for people: nothing decides by it.</summary>
    public sealed record ScopeGrant(string Scope, DateTime GrantedUtc, Guid GrantedBy, string Via);

    /// <summary>
    /// A holder of a scope. <see cref="Counts"/> is true only for an account that exists, is not blocked <b>and holds <c>auth:login</c></b>: an account that cannot log in
    /// cannot use a scope, so it is not a holder for <c>last_holder</c> (ADR 0036 point 4 and its second amendment, which overrules the first definition).
    /// </summary>
    public sealed record ScopeHolder(Guid UserId, DateTime GrantedUtc, Guid GrantedBy, string Via, bool Counts);

    /// <summary>A custom role template as stored (<c>adminapi_role_templates</c> and its scopes).</summary>
    public sealed record StoredRoleTemplate(string Name, string Description, IReadOnlyList<string> Scopes, DateTime CreatedUtc, DateTime UpdatedUtc);

    /// <summary><see cref="MySQLAdminAccess.Grant"/> was asked for an account that does not exist: nothing is stored (no row without an account).</summary>
    public sealed class NoSuchAccountException : InvalidOperationException
    {
        public NoSuchAccountException() : base("There is no such account.")
        {
        }
    }

    /// <summary>What <see cref="MySQLAdminAccess.RemoveGuarded"/> did.</summary>
    public sealed record GuardedRemoval(IReadOnlyList<string> Removed, string LastHolderOf);

    /// <summary><see cref="MySQLAdminAccess.PutTemplate"/> was asked to create a template when <see cref="MySQLAdminAccess.MaxCustomTemplates"/> exist already.</summary>
    public sealed class TooManyTemplatesException : InvalidOperationException
    {
        public TooManyTemplatesException() : base("There are as many custom templates as there may be.")
        {
        }
    }

    /// <summary>
    /// The admin API's grants and custom role templates in the core database (core upgrade 7, ADR 0036 point 3). It is in the
    /// framework so that the API's library and <c>hc-database</c> both reach it (ADR 0031). It never joins <c>adminapi_account_scopes</c>
    /// to <c>users</c> (their columns differ in character set, and a join would convert the indexed side): it asks for the ids and
    /// then asks <c>users</c> about those ids as literals.
    ///
    /// <para>This class checks <b>nothing</b> about who is asking: the no-escalation rule (a caller grants and removes only what they hold:
    /// <see cref="AdminScopes.Escalates"/>) is the caller's, and <see cref="RemoveGuarded"/> is the one place that enforces <c>last_holder</c>,
    /// under row locks. It does check what is written: a scope must be exactly a string an account may hold (<see cref="AdminScopes.CanBeHeld"/>;
    /// the column's collation ignores case and trailing spaces, so a loose spelling would match the exact name), compared in SQL with a binary
    /// collation, and a grant needs an account that exists. <c>last_holder</c> counts only accounts in the <c>users</c> table of this
    /// connection's schema, and is not atomic against a concurrent block of the other holder (the block route has its own check).
    /// Nothing here logs a scope, a name or an id: the callers audit.</para>
    /// </summary>
    public sealed class MySQLAdminAccess
    {
        public const string AccountScopesTable = "adminapi_account_scopes";

        /// <summary>The id <c>grantedBy</c> holds for a grant the upgrade script or the server-side tool made.</summary>
        public static readonly Guid NobodyGranted = Guid.Empty;

        private const int MaxDeadlockRetries = 3;

        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly HashSet<string> s_namedRemoved = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The most custom role templates there may be (a template is a few rows; a hundred is more than a grid has ever needed).</summary>
        public const int MaxCustomTemplates = 100;

        // Scope names are compared as bytes: the columns are utf8mb4_unicode_520_ci, which ignores case and trailing spaces. The plain comparison comes first so
        // that the index on scope serves the lookup (a collation conversion alone would defeat it); the BINARY comparison then keeps only the exact spelling. (It is a function of the column on purpose: two equalities on one column are merged by the optimizer, and the stricter one would be dropped.)
        internal const string ScopeIs = "scope = ?scope AND BINARY scope = BINARY ?scope";

        private static void RequireScope(string scope)
        {
            if (!AdminScopes.CanBeHeld(scope))
                throw new ArgumentException("That is not a scope an account may hold (it must be spelled exactly).", nameof(scope));
        }

        private static void RequireRemovable(string scope)
        {
            if (!AdminScopes.CanBeRemoved(scope))
                throw new ArgumentException("That is not a scope an account may hold or a removed one (it must be spelled exactly).", nameof(scope));
        }

        /// <summary>Runs a whole transaction again when a deadlock rolled it back (MySQLSimpleDB says to), a few times.</summary>
        internal static T Retrying<T>(Func<T> transaction)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    return transaction();
                }
                catch (MySqlException e) when (e.Number == 1213 && attempt < MaxDeadlockRetries)
                {
                }
            }
        }

        private readonly ConnectionFactory m_connections;

        /// <param name="connect">The core database's connection string.</param>
        public MySQLAdminAccess(string connect)
        {
            m_connections = new ConnectionFactory("MySQL", connect);
        }

        // ---- an account's grants ----

        /// <summary>The scopes this account was granted, by scope name. Read at each login: one query.</summary>
        public IReadOnlyList<ScopeGrant> GrantsOf(Guid userId)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return ReadGrants(conn, userId, false);
            }
        }

        internal static List<ScopeGrant> ReadGrants(ISimpleDB conn, Guid userId, bool forUpdate)
        {
            List<ScopeGrant> grants = new List<ScopeGrant>();
            foreach (Dictionary<string, string> row in conn.QueryWithResults(
                "SELECT scope, granted, grantedBy, via FROM adminapi_account_scopes WHERE userId = ?user ORDER BY scope" + (forUpdate ? " FOR UPDATE" : String.Empty),
                new Dictionary<string, object> { ["?user"] = Text(userId) }))
            {
                grants.Add(new ScopeGrant(
                    row["scope"],
                    ParseTime(row["granted"]),
                    Guid.TryParse(row["grantedBy"], out Guid by) ? by : Guid.Empty,
                    row["via"]));
            }
            return grants;
        }

        /// <summary>
        /// Grants each scope the account does not hold already, in one transaction, and says which it granted and which it held. Nothing is
        /// checked here (not that the scopes may be held, not that the caller holds them): see the class remarks.
        /// </summary>
        public (IReadOnlyList<string> Granted, IReadOnlyList<string> AlreadyHeld) Grant(Guid userId, IEnumerable<string> scopes, Guid grantedBy, string via)
        {
            string[] wanted = scopes.Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray();
            foreach (string scope in wanted)
                RequireScope(scope);
            if (via != null && (via.Length > AdminScopes.MaxTemplateNameLength || !AdminScopes.HasTemplateNameShape(via)))
                throw new ArgumentException("The template name a grant records is a template's name: lower-case letters, digits and dashes, 2 to 32 characters.", nameof(via));

            return Retrying(() => TryGrant(userId, wanted, grantedBy, via));
        }

        private (IReadOnlyList<string> Granted, IReadOnlyList<string> AlreadyHeld) TryGrant(Guid userId, string[] wanted, Guid grantedBy, string via)
        {
            List<string> granted = new List<string>();
            List<string> held = new List<string>();

            using (ISimpleDB conn = m_connections.GetConnection())
            using (ITransaction transaction = conn.BeginTransaction())
            {
                // No row without an account.
                if (conn.QueryWithResults("SELECT UUID FROM users WHERE UUID = ?user", new Dictionary<string, object> { ["?user"] = Text(userId) }).Count == 0)
                    throw new NoSuchAccountException();

                foreach (string scope in wanted)
                {
                    // INSERT IGNORE on the primary key: 1 when the row is new, 0 when it was there (or another request just made it).
                    int inserted = conn.QueryNoResults(
                        "INSERT IGNORE INTO adminapi_account_scopes (userId, scope, granted, grantedBy, via) VALUES (?user, ?scope, UTC_TIMESTAMP(), ?by, ?via)",
                        new Dictionary<string, object> { ["?user"] = Text(userId), ["?scope"] = scope, ["?by"] = Text(grantedBy), ["?via"] = (object)via ?? DBNull.Value });
                    if (inserted == 0 && conn.QueryWithResults("SELECT scope FROM adminapi_account_scopes WHERE userId = ?user AND " + ScopeIs,
                            new Dictionary<string, object> { ["?user"] = Text(userId), ["?scope"] = scope }).Count == 0)
                        throw new InvalidOperationException("The grant was not stored.");   // an ignored error is not "already held"
                    (inserted > 0 ? granted : held).Add(scope);
                }

                transaction.Commit();
            }

            return (granted, held);
        }

        /// <summary>
        /// Removes one scope of an account without the <c>last_holder</c> check (the server-side tool's). True when the account held it. The name of a removed console scope is accepted
        /// (<see cref="AdminScopes.CanBeRemoved"/>), so that a stray row an old binary wrote during a rolling upgrade can be cleared.
        /// </summary>
        public bool Remove(Guid userId, string scope)
        {
            RequireRemovable(scope);
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryNoResults("DELETE FROM adminapi_account_scopes WHERE userId = ?user AND " + ScopeIs,
                    new Dictionary<string, object> { ["?user"] = Text(userId), ["?scope"] = scope }) > 0;
            }
        }

        /// <summary>Removes every scope of an account without the <c>last_holder</c> check (the server-side tool's). Returns the scopes removed.</summary>
        public IReadOnlyList<string> RemoveAll(Guid userId)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            using (ITransaction transaction = conn.BeginTransaction())
            {
                List<string> held = ReadGrants(conn, userId, true).Select(g => g.Scope).ToList();
                conn.QueryNoResults("DELETE FROM adminapi_account_scopes WHERE userId = ?user", new Dictionary<string, object> { ["?user"] = Text(userId) });
                transaction.Commit();
                return held;
            }
        }

        /// <summary>
        /// Removes the named scopes of an account, all or none, refusing when that would leave a scope an account may hold with no
        /// holder that counts (ADR 0036 point 4). The holders' rows of each scope are locked, in scope order, so two removals at once
        /// cannot both see the other's holder still there. <see cref="GuardedRemoval.LastHolderOf"/> names the scope that blocked it
        /// (nothing was removed), or is null. Scopes the account does not hold are skipped, not an error.
        /// </summary>
        public GuardedRemoval RemoveGuarded(Guid userId, IEnumerable<string> scopes)
        {
            string[] wanted = scopes.Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray();
            foreach (string scope in wanted)
                RequireRemovable(scope);

            return Retrying(() => TryRemoveGuarded(userId, wanted));
        }

        /// <summary>
        /// Every guarded removal takes its locks in the same order: first the <c>auth:login</c> rows (who can log in decides who counts), then the holders of
        /// each scope to check in scope order, each by user id. Two removals at once therefore wait for each other instead of both passing.
        /// </summary>
        private GuardedRemoval TryRemoveGuarded(Guid userId, string[] wanted)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            using (ITransaction transaction = conn.BeginTransaction())
            {
                HashSet<Guid> loginHolders = LockLoginHolders(conn);

                HashSet<string> held = new HashSet<string>(ReadGrants(conn, userId, false).Select(g => g.Scope).Where(AdminScopes.CanBeRemoved), StringComparer.Ordinal);
                string[] removing = wanted.Where(held.Contains).ToArray();
                if (removing.Length == 0)
                    return new GuardedRemoval(Array.Empty<string>(), null);

                // Removing auth:login stops the account counting as a holder of everything else it holds as well, so each of those is checked too.
                // A scope granted one by one has no last holder to protect (ADR 0052 point 3): it is not checked, and its holders' rows are not locked.
                string[] toCheck = (removing.Contains(AdminScopes.AuthLogin, StringComparer.Ordinal) ? held.Union(removing) : removing)
                    .Where(scope => !AdminScopes.IsGrantedOneByOne(scope)).OrderBy(s => s, StringComparer.Ordinal).ToArray();

                // All the checks first, against the state as it is now, then the deletes: a refusal removes nothing, and the order of the scopes does not matter.
                foreach (string scope in toCheck)
                {
                    List<Guid> holders = new List<Guid>();
                    foreach (Dictionary<string, string> row in conn.QueryWithResults(
                        "SELECT userId FROM adminapi_account_scopes WHERE " + ScopeIs + " ORDER BY userId FOR UPDATE", new Dictionary<string, object> { ["?scope"] = scope }))
                    {
                        if (Guid.TryParse(row["userId"], out Guid holder))
                            holders.Add(holder);
                    }

                    HashSet<Guid> counting = Counting(conn, holders, loginHolders);
                    if (counting.Contains(userId) && !counting.Any(h => h != userId) && IsAccountScope(scope))
                        return new GuardedRemoval(Array.Empty<string>(), scope);   // dispose rolls the transaction back
                }

                foreach (string scope in removing)
                {
                    conn.QueryNoResults("DELETE FROM adminapi_account_scopes WHERE userId = ?user AND " + ScopeIs,
                        new Dictionary<string, object> { ["?user"] = Text(userId), ["?scope"] = scope });
                }

                transaction.Commit();
                return new GuardedRemoval(removing, null);
            }
        }

        /// <summary>Locks the <c>auth:login</c> rows (all of them: a few) and returns who holds it.</summary>
        internal static HashSet<Guid> LockLoginHolders(ISimpleDB conn)
        {
            HashSet<Guid> holders = new HashSet<Guid>();
            foreach (Dictionary<string, string> row in conn.QueryWithResults(
                "SELECT userId FROM adminapi_account_scopes WHERE " + ScopeIs + " ORDER BY userId FOR UPDATE", new Dictionary<string, object> { ["?scope"] = AdminScopes.AuthLogin }))
            {
                if (Guid.TryParse(row["userId"], out Guid holder))
                    holders.Add(holder);
            }

            return holders;
        }

        // Only a scope an account may hold can be "left with no holder" (a stray row of a scope the code does not know has no one to grant it), and not one granted one by one.
        private static bool IsAccountScope(string scope)
        {
            return AdminScopes.HasLastHolderGuard(scope);
        }

        // ---- holders ----

        /// <summary>The accounts that hold a scope, by user id, <paramref name="take"/> from <paramref name="skip"/>.</summary>
        public IReadOnlyList<ScopeHolder> HoldersOf(string scope, int skip, int take)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<(Guid, DateTime, Guid, string)> rows = new List<(Guid, DateTime, Guid, string)>();
                foreach (Dictionary<string, string> row in conn.QueryWithResults(
                    "SELECT userId, granted, grantedBy, via FROM adminapi_account_scopes WHERE " + ScopeIs + " ORDER BY userId LIMIT " + Math.Max(0, skip) + ", " + Math.Max(0, take),
                    new Dictionary<string, object> { ["?scope"] = scope }))
                {
                    if (Guid.TryParse(row["userId"], out Guid user))
                        rows.Add((user, ParseTime(row["granted"]), Guid.TryParse(row["grantedBy"], out Guid by) ? by : Guid.Empty, row["via"]));
                }

                HashSet<Guid> counting = Counting(conn, rows.Select(r => r.Item1).ToList());
                return rows.Select(r => new ScopeHolder(r.Item1, r.Item2, r.Item3, r.Item4, counting.Contains(r.Item1))).ToList();
            }
        }

        /// <summary>How many accounts hold a scope and count as holders (not blocked, still existing): what <c>last_holder</c> counts.</summary>
        public int CountHolders(string scope)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Guid> holders = new List<Guid>();
                foreach (Dictionary<string, string> row in conn.QueryWithResults(
                    "SELECT userId FROM adminapi_account_scopes WHERE " + ScopeIs, new Dictionary<string, object> { ["?scope"] = scope }))
                {
                    if (Guid.TryParse(row["userId"], out Guid holder))
                        holders.Add(holder);
                }

                return Counting(conn, holders).Count;
            }
        }

        /// <summary>
        /// The ids among <paramref name="holders"/> that count as holders: they still exist, are not blocked (the website's two markers) and hold <c>auth:login</c>
        /// (an account that cannot log in cannot use a scope). <paramref name="loginHolders"/> is who holds it when the caller has that already (and has locked it).
        /// </summary>
        internal static HashSet<Guid> Counting(ISimpleDB conn, IReadOnlyList<Guid> holders, HashSet<Guid> loginHolders = null)
        {
            HashSet<Guid> counting = new HashSet<Guid>();
            const int batch = 200;
            for (int start = 0; start < holders.Count; start += batch)
            {
                List<Guid> chunk = holders.Skip(start).Take(batch).ToList();
                Dictionary<string, object> parms = new Dictionary<string, object>();
                for (int i = 0; i < chunk.Count; i++)
                    parms["?u" + i] = Text(chunk[i]);

                foreach (Dictionary<string, string> row in conn.QueryWithResults(
                    "SELECT UUID, passwordHash, passwordSalt, email FROM users WHERE UUID IN (" + String.Join(", ", parms.Keys) + ")", parms))
                {
                    if (Guid.TryParse(row["UUID"], out Guid id) && !PasswordVerifier.IsBlocked(row["passwordHash"], row["passwordSalt"], row["email"]))
                        counting.Add(id);
                }

                if (loginHolders == null)
                {
                    Dictionary<string, object> loginParms = new Dictionary<string, object>(parms) { ["?scope"] = AdminScopes.AuthLogin };
                    HashSet<Guid> canLogIn = new HashSet<Guid>();
                    foreach (Dictionary<string, string> row in conn.QueryWithResults(
                        "SELECT userId FROM adminapi_account_scopes WHERE userId IN (" + String.Join(", ", parms.Keys) + ") AND " + ScopeIs, loginParms))
                    {
                        if (Guid.TryParse(row["userId"], out Guid id))
                            canLogIn.Add(id);
                    }

                    counting.RemoveWhere(id => chunk.Contains(id) && !canLogIn.Contains(id));
                }
            }

            if (loginHolders != null)
                counting.IntersectWith(loginHolders);
            return counting;
        }

        // ---- custom role templates ----

        /// <summary>Every custom template, by name (there are at most <see cref="MaxCustomTemplates"/>).</summary>
        public IReadOnlyList<StoredRoleTemplate> Templates()
        {
            return Templates(0, MaxCustomTemplates + 1);
        }

        /// <summary>The custom templates by name, <paramref name="take"/> from <paramref name="skip"/>.</summary>
        public IReadOnlyList<StoredRoleTemplate> Templates(int skip, int take)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> headers = conn.QueryWithResults(
                    "SELECT name, description, created, updated FROM adminapi_role_templates ORDER BY name LIMIT " + Math.Max(0, skip) + ", " + Math.Max(0, take));
                Dictionary<string, List<string>> scopes = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (Dictionary<string, string> header in headers)
                    scopes[header["name"]] = new List<string>();
                if (headers.Count > 0)
                {
                    Dictionary<string, object> parms = new Dictionary<string, object>();
                    for (int i = 0; i < headers.Count; i++)
                        parms["?n" + i] = headers[i]["name"];
                    foreach (Dictionary<string, string> row in conn.QueryWithResults(
                        "SELECT template, scope FROM adminapi_role_template_scopes WHERE template IN (" + String.Join(", ", parms.Keys) + ") ORDER BY template, scope", parms))
                    {
                        if (scopes.TryGetValue(row["template"], out List<string> list))
                            list.Add(row["scope"]);
                    }
                }

                return headers.Select(row => new StoredRoleTemplate(row["name"], row["description"] ?? String.Empty, WithoutRemoved(row["name"], scopes[row["name"]]),
                    ParseTime(row["created"]), ParseTime(row["updated"]))).ToList();
            }
        }

        /// <summary>The custom template with this name, or null.</summary>
        public StoredRoleTemplate Template(string name)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return ReadTemplate(conn, name);
            }
        }

        /// <summary>
        /// A stored template that still names a scope that was removed with the remote console (<see cref="AdminScopes.Removed"/>) is read back without it, the rest kept, and the name is
        /// logged once per process. Core upgrade 15 deletes such rows; one that is there anyway (written by hand) is not an error and is not reported again on every read or apply.
        /// </summary>
        private static IReadOnlyList<string> WithoutRemoved(string template, IReadOnlyList<string> scopes)
        {
            foreach (string removed in scopes.Where(AdminScopes.IsRemoved))
            {
                bool first;
                lock (s_namedRemoved)
                    first = s_namedRemoved.Add(removed);
                if (first)
                    m_log.WarnFormat("[ADMIN API]: A role template names the scope {0}, which was removed with the remote console (ADR 0037): ignored. Core upgrade 15 deletes such rows; the template is {1}.",
                        removed, AdminScopes.HasTemplateNameShape(template) ? "\"" + template + "\"" : "(a name of an odd shape)");
            }

            return AdminScopes.WithoutRemoved(scopes);
        }

        /// <summary>Forgets which removed scopes were named, so the next read that meets one logs it again (for tests: the log is once per process).</summary>
        public static void ForgetNamedRemovedScopes()
        {
            lock (s_namedRemoved)
                s_namedRemoved.Clear();
        }

        private static StoredRoleTemplate ReadTemplate(ISimpleDB conn, string name)
        {
            Dictionary<string, object> parms = new Dictionary<string, object> { ["?name"] = name };
            List<Dictionary<string, string>> header = conn.QueryWithResults("SELECT name, description, created, updated FROM adminapi_role_templates WHERE name = ?name", parms);
            if (header.Count == 0)
                return null;

            List<string> scopes = conn.QueryWithResults("SELECT scope FROM adminapi_role_template_scopes WHERE template = ?name ORDER BY scope", parms)
                .Select(row => row["scope"]).ToList();
            return new StoredRoleTemplate(header[0]["name"], header[0]["description"] ?? String.Empty, WithoutRemoved(header[0]["name"], scopes), ParseTime(header[0]["created"]), ParseTime(header[0]["updated"]));
        }

        /// <summary>
        /// Creates a custom template or replaces its description and scopes (the name and creation time stay). Changes no account.
        /// <exception cref="TooManyTemplatesException">A new template when <see cref="MaxCustomTemplates"/> exist already (two creations at once may overshoot by one each).</exception>
        /// </summary>
        public void PutTemplate(string name, string description, IEnumerable<string> scopes)
        {
            string[] list = scopes.Distinct(StringComparer.Ordinal).ToArray();
            Retrying(() =>
            {
                TryPutTemplate(name, description, list);
                return 0;
            });
        }

        private void TryPutTemplate(string name, string description, string[] scopes)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            using (ITransaction transaction = conn.BeginTransaction())
            {
                if (conn.QueryWithResults("SELECT name FROM adminapi_role_templates WHERE name = ?name FOR UPDATE", new Dictionary<string, object> { ["?name"] = name }).Count == 0
                    && Convert.ToInt32(conn.QueryWithResults("SELECT COUNT(*) AS n FROM adminapi_role_templates")[0]["n"], CultureInfo.InvariantCulture) >= MaxCustomTemplates)
                    throw new TooManyTemplatesException();

                conn.QueryNoResults(
                    "INSERT INTO adminapi_role_templates (name, description, created, updated) VALUES (?name, ?description, UTC_TIMESTAMP(), UTC_TIMESTAMP()) "
                    + "ON DUPLICATE KEY UPDATE description = ?description, updated = UTC_TIMESTAMP()",
                    new Dictionary<string, object> { ["?name"] = name, ["?description"] = description ?? String.Empty });
                conn.QueryNoResults("DELETE FROM adminapi_role_template_scopes WHERE template = ?name", new Dictionary<string, object> { ["?name"] = name });
                foreach (string scope in scopes)
                {
                    conn.QueryNoResults("INSERT INTO adminapi_role_template_scopes (template, scope) VALUES (?name, ?scope)",
                        new Dictionary<string, object> { ["?name"] = name, ["?scope"] = scope });
                }

                transaction.Commit();
            }
        }

        /// <summary>Deletes a custom template. True when there was one. Changes no account.</summary>
        public bool DeleteTemplate(string name)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            using (ITransaction transaction = conn.BeginTransaction())
            {
                Dictionary<string, object> parms = new Dictionary<string, object> { ["?name"] = name };
                conn.QueryNoResults("DELETE FROM adminapi_role_template_scopes WHERE template = ?name", parms);
                bool existed = conn.QueryNoResults("DELETE FROM adminapi_role_templates WHERE name = ?name", parms) > 0;
                transaction.Commit();
                return existed;
            }
        }

        /// <summary>How many custom templates there are.</summary>
        public int CountTemplates()
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return Convert.ToInt32(conn.QueryWithResults("SELECT COUNT(*) AS n FROM adminapi_role_templates")[0]["n"], CultureInfo.InvariantCulture);
            }
        }

        /// <summary>The template to apply: a built-in's list as the code has it now, else a custom one from the table, else null.</summary>
        public RoleTemplate Resolve(string name)
        {
            RoleTemplate builtIn = AdminScopes.BuiltIn(name);
            if (builtIn != null)
                return builtIn;

            StoredRoleTemplate stored = HasShape(name) ? Template(name) : null;
            return stored == null ? null : new RoleTemplate(stored.Name, stored.Description, stored.Scopes, false);
        }

        private static bool HasShape(string name)
        {
            return AdminScopes.HasTemplateNameShape(name);
        }

        internal static string Text(Guid id)
        {
            return id.ToString("D");
        }

        internal static DateTime ParseTime(string text)
        {
            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime time) ? time : DateTime.MinValue;
        }
    }
}
