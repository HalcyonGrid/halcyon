using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Halcyon.Security;
using MySqlConnector;
using OpenSim.Data.SimpleDB;

namespace OpenSim.Data.MySQL
{
    /// <summary>One scope an account was granted (<c>adminapi_account_scopes</c>). <see cref="Via"/> names the template that granted it and is for people: nothing decides by it.</summary>
    public sealed record ScopeGrant(string Scope, DateTime GrantedUtc, Guid GrantedBy, string Via);

    /// <summary>A holder of a scope. <see cref="Counts"/> is false for a blocked account or one that no longer exists, which does not count as a holder for <c>last_holder</c> (ADR 0036 point 4).</summary>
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

        // Scope names are compared as bytes in SQL: the columns are utf8mb4_unicode_520_ci, which ignores case and trailing spaces.
        private const string ScopeIs = "scope = ?scope COLLATE utf8mb4_bin";

        private static void RequireScope(string scope)
        {
            if (!AdminScopes.CanBeHeld(scope))
                throw new ArgumentException("That is not a scope an account may hold (it must be spelled exactly).", nameof(scope));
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

        private static List<ScopeGrant> ReadGrants(ISimpleDB conn, Guid userId, bool forUpdate)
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

        /// <summary>Removes one scope of an account without the <c>last_holder</c> check (the server-side tool's). True when the account held it.</summary>
        public bool Remove(Guid userId, string scope)
        {
            RequireScope(scope);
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
                RequireScope(scope);

            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    return TryRemoveGuarded(userId, wanted);
                }
                catch (MySqlException e) when (e.Number == 1213 && attempt < MaxDeadlockRetries)
                {
                    // A deadlock rolled the whole transaction back: run all of it again (MySQLSimpleDB says so).
                }
            }
        }

        private GuardedRemoval TryRemoveGuarded(Guid userId, string[] wanted)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            using (ITransaction transaction = conn.BeginTransaction())
            {
                List<string> removed = new List<string>();
                foreach (string scope in wanted)
                {
                    List<Guid> holders = new List<Guid>();
                    foreach (Dictionary<string, string> row in conn.QueryWithResults(
                        "SELECT userId FROM adminapi_account_scopes WHERE " + ScopeIs + " ORDER BY userId FOR UPDATE", new Dictionary<string, object> { ["?scope"] = scope }))
                    {
                        if (Guid.TryParse(row["userId"], out Guid holder))
                            holders.Add(holder);
                    }

                    if (!holders.Contains(userId))
                        continue;

                    HashSet<Guid> counting = Counting(conn, holders);
                    if (counting.Contains(userId) && !counting.Any(h => h != userId) && IsAccountScope(scope))
                        return new GuardedRemoval(Array.Empty<string>(), scope);   // dispose rolls the transaction back

                    conn.QueryNoResults("DELETE FROM adminapi_account_scopes WHERE userId = ?user AND " + ScopeIs,
                        new Dictionary<string, object> { ["?user"] = Text(userId), ["?scope"] = scope });
                    removed.Add(scope);
                }

                transaction.Commit();
                return new GuardedRemoval(removed, null);
            }
        }

        // Only a scope an account may hold can be "left with no holder": a stray row of a scope the code does not know has no one to grant it.
        private static bool IsAccountScope(string scope)
        {
            return AdminScopes.CanBeHeld(scope);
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

        /// <summary>The ids among <paramref name="holders"/> that still exist and are not blocked (the website's two markers).</summary>
        private static HashSet<Guid> Counting(ISimpleDB conn, IReadOnlyList<Guid> holders)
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
            }

            return counting;
        }

        // ---- custom role templates ----

        /// <summary>Every custom template, by name.</summary>
        public IReadOnlyList<StoredRoleTemplate> Templates()
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                Dictionary<string, List<string>> scopes = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (Dictionary<string, string> row in conn.QueryWithResults("SELECT template, scope FROM adminapi_role_template_scopes ORDER BY template, scope"))
                {
                    if (!scopes.TryGetValue(row["template"], out List<string> list))
                        scopes[row["template"]] = list = new List<string>();
                    list.Add(row["scope"]);
                }

                return conn.QueryWithResults("SELECT name, description, created, updated FROM adminapi_role_templates ORDER BY name")
                    .Select(row => new StoredRoleTemplate(row["name"], row["description"] ?? String.Empty,
                        scopes.TryGetValue(row["name"], out List<string> list) ? list : new List<string>(), ParseTime(row["created"]), ParseTime(row["updated"])))
                    .ToList();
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

        private static StoredRoleTemplate ReadTemplate(ISimpleDB conn, string name)
        {
            Dictionary<string, object> parms = new Dictionary<string, object> { ["?name"] = name };
            List<Dictionary<string, string>> header = conn.QueryWithResults("SELECT name, description, created, updated FROM adminapi_role_templates WHERE name = ?name", parms);
            if (header.Count == 0)
                return null;

            List<string> scopes = conn.QueryWithResults("SELECT scope FROM adminapi_role_template_scopes WHERE template = ?name ORDER BY scope", parms)
                .Select(row => row["scope"]).ToList();
            return new StoredRoleTemplate(header[0]["name"], header[0]["description"] ?? String.Empty, scopes, ParseTime(header[0]["created"]), ParseTime(header[0]["updated"]));
        }

        /// <summary>Creates a custom template or replaces its description and scopes (the name and creation time stay). Changes no account.</summary>
        public void PutTemplate(string name, string description, IEnumerable<string> scopes)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            using (ITransaction transaction = conn.BeginTransaction())
            {
                conn.QueryNoResults(
                    "INSERT INTO adminapi_role_templates (name, description, created, updated) VALUES (?name, ?description, UTC_TIMESTAMP(), UTC_TIMESTAMP()) "
                    + "ON DUPLICATE KEY UPDATE description = ?description, updated = UTC_TIMESTAMP()",
                    new Dictionary<string, object> { ["?name"] = name, ["?description"] = description ?? String.Empty });
                conn.QueryNoResults("DELETE FROM adminapi_role_template_scopes WHERE template = ?name", new Dictionary<string, object> { ["?name"] = name });
                foreach (string scope in scopes.Distinct(StringComparer.Ordinal))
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

        private static string Text(Guid id)
        {
            return id.ToString("D");
        }

        private static DateTime ParseTime(string text)
        {
            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime time) ? time : DateTime.MinValue;
        }
    }
}
