using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.Security;
using MySqlConnector;
using Halcyon.Data.MySQL;
using Halcyon.Data.SimpleDB;

namespace Halcyon.Database
{
    /// <summary>
    /// The <c>--access-*</c> commands (ADR 0036 point 7): who may use the admin API, changed directly in the core database by someone
    /// who has the server and its database credentials, not through the console or the API.
    ///
    /// <para>They are <b>not</b> subject to the API's no-escalation rule (whoever has the database credentials already has everything),
    /// not even <c>last_holder</c>: a removal that leaves a scope with no holder prints a warning and goes ahead, because this is the way
    /// to fix a grid that lost every holder of a scope. They log what they did, one line per change in the shape of the API's audit lines
    /// (the operator is <c>database</c>), and a removal revokes: the tool has no token store connection of its own (a user server's memory token store is
    /// in its process, out of reach), so it <b>records the revocation in <c>adminapi_pending_revocations</c></b> (core upgrade 4) and every process that
    /// hosts the API collects recorded revocations on a timer, within about ten seconds, and at start-up.</para>
    ///
    /// <para>Nothing here prints a password. An avatar's name is not echoed either: accounts are named by id in the output.</para>
    /// </summary>
    public static class AccessCommands
    {
        public static int Run(CommandLineOptions options, TextWriter output, TextWriter error)
        {
            int actions = (options.AccessApply != null ? 1 : 0) + (options.AccessGrant != null ? 1 : 0) + (options.AccessRemove != null ? 1 : 0)
                + (options.AccessShow ? 1 : 0) + (options.AccessHolders != null ? 1 : 0);
            if (actions != 1)
            {
                error.WriteLine("Give exactly one of --access-apply, --access-grant, --access-remove, --access-show and --access-holders.");
                return 1;
            }

            if (string.IsNullOrEmpty(options.Host) || string.IsNullOrEmpty(options.User))
            {
                CommandLineOptions.WriteUsage(output);
                return 1;
            }

            if (!string.IsNullOrEmpty(options.Type) && options.Type != "core")
            {
                error.WriteLine("The access commands work on the core database: leave out --type, or give --type core.");
                return 1;
            }

            string schema = string.IsNullOrEmpty(options.Schema) ? Schemas.CoreDefaultName : options.Schema;
            string connect = new MySqlConnectionStringBuilder
            {
                Server = options.Host,
                Port = (uint)(options.Port ?? 3306),
                UserID = options.User,
                Password = options.Password ?? string.Empty,
                Database = schema,
                Pooling = false,
                SslMode = options.SslMode == null ? MySqlSslMode.Preferred : Enum.Parse<MySqlSslMode>(options.SslMode),
            }.ConnectionString;

            try
            {
                MySQLAdminAccess access = new MySQLAdminAccess(connect);

                if (options.AccessHolders != null)
                    return Holders(access, options.AccessHolders, output, error);

                Guid userId;
                if (!TryFindAccount(connect, options.Account, out userId, error))
                    return 1;

                if (options.AccessShow)
                    return Show(access, connect, userId, output);
                if (options.AccessApply != null)
                    return Apply(access, userId, options.AccessApply, output, error);
                if (options.AccessGrant != null)
                    return Grant(access, userId, options.AccessGrant, output, error);
                return Remove(access, connect, userId, options.AccessRemove, output, error);
            }
            catch (MySqlException e)
            {
                // The tables are core upgrade 7's; a database that has not had it is the one case worth a hint. The message itself names no secret.
                if (e.ErrorCode == MySqlErrorCode.NoSuchTable)
                    error.WriteLine("The database '{0}' has no admin API access tables: run hc-database --upgrade --type core first (core upgrade 7).", schema);
                else
                    error.WriteLine("The database refused the command: {0}", e.Message);
                return 1;
            }
        }

        private static bool TryFindAccount(string connect, string name, out Guid userId, TextWriter error)
        {
            userId = Guid.Empty;
            string[] parts = (name ?? string.Empty).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2)
            {
                error.WriteLine("Name the account with --account \"First Last\".");
                return false;
            }

            // A name with a four-byte character cannot be stored in the name columns (utf8mb3): it can only find nothing, and the server
            // would refuse the comparison (error 1267) if asked. The same rule as the user lookup (IdentifierText).
            if (IdentifierText.CannotMatchAnIdentifier(parts[0]) || IdentifierText.CannotMatchAnIdentifier(parts[1]))
            {
                error.WriteLine("There is no account with that name.");
                return false;
            }

            using (ISimpleDB conn = new ConnectionFactory("MySQL", connect).GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT UUID FROM users WHERE username = ?first AND lastname = ?last",
                    new Dictionary<string, object> { ["?first"] = parts[0], ["?last"] = parts[1] });
                if (rows.Count != 1 || !Guid.TryParse(rows[0]["UUID"], out userId))
                {
                    error.WriteLine("There is no account with that name.");
                    return false;
                }
            }

            return true;
        }

        private static string Shown(string scope)
        {
            // A name from the command line or a stored row: written out only when it is made of a scope's own characters.
            return AdminScopes.LooksLikeAScope(scope) ? scope : "(a name that is not a scope's)";
        }

        private static void Audit(TextWriter output, string op, Guid user, string scope, string via, string outcome)
        {
            // The shape of the API's audit lines (ADR 0019, ADR 0036 point 10); the operator is "database": whoever has the credentials.
            output.WriteLine("[ADMIN API]: user database token - kind database op {0} target {1} scope {2} via {3} outcome {4}", op, user, Shown(scope), via ?? "-", outcome);
        }

        private static int Apply(MySQLAdminAccess access, Guid userId, string templateName, TextWriter output, TextWriter error)
        {
            RoleTemplate template = access.Resolve(templateName);
            if (template == null)
            {
                error.WriteLine("There is no role template with that name (the built-in ones are {0}).", string.Join(" and ", AdminScopes.BuiltInTemplates.Select(t => t.Name)));
                return 1;
            }

            ApplyPlan plan = AdminScopes.PlanApply(access.GrantsOf(userId).Select(g => g.Scope), template);
            (IReadOnlyList<string> granted, IReadOnlyList<string> held) = access.Grant(userId, plan.ToGrant, MySQLAdminAccess.NobodyGranted, template.Name);

            foreach (string scope in granted)
                Audit(output, "access.grant", userId, scope, template.Name, "granted");
            foreach (string scope in held.Concat(plan.AlreadyHeld).Distinct(StringComparer.Ordinal))
                Audit(output, "access.grant", userId, scope, template.Name, "already held");
            foreach (string scope in plan.Skipped)
                Audit(output, "access.grant", userId, scope, template.Name, "skipped: " + AdminScopes.SkipReason(scope));

            output.WriteLine("Applied the template {0} to account {1}: {2} granted, {3} already held{4}.", template.Name, userId, granted.Count,
                held.Concat(plan.AlreadyHeld).Distinct(StringComparer.Ordinal).Count(), plan.Skipped.Count == 0 ? string.Empty : ", " + plan.Skipped.Count + " skipped");
            if (granted.Count > 0)
                output.WriteLine("Tokens the account holds keep the scopes they were issued with: it logs in again to use the new ones.");
            return 0;
        }

        private static int Grant(MySQLAdminAccess access, Guid userId, string scope, TextWriter output, TextWriter error)
        {
            if (!AdminScopes.CanBeHeld(scope))
            {
                error.WriteLine("That is not a scope an account may hold. They are: {0}.", string.Join(", ", AdminScopes.AccountGrantable));
                return 1;
            }

            (IReadOnlyList<string> granted, IReadOnlyList<string> _) = access.Grant(userId, new[] { scope }, MySQLAdminAccess.NobodyGranted, null);
            Audit(output, "access.grant", userId, scope, null, granted.Count > 0 ? "granted" : "already held");
            output.WriteLine(granted.Count > 0
                ? "Granted " + scope + " to account " + userId + ". Tokens it holds keep the scopes they were issued with: it logs in again to use it."
                : "Account " + userId + " already holds " + scope + ".");
            return 0;
        }

        private static int Remove(MySQLAdminAccess access, string connect, Guid userId, string what, TextWriter output, TextWriter error)
        {
            List<string> removing;
            if (string.Equals(what, "all", StringComparison.Ordinal))
            {
                removing = access.GrantsOf(userId).Select(g => g.Scope).ToList();
            }
            else if (AdminScopes.CanBeRemoved(what))
            {
                // A removed console scope's name is accepted too: a stray row an old binary wrote during a rolling upgrade can then be cleared by name.
                removing = access.GrantsOf(userId).Select(g => g.Scope).Where(s => string.Equals(s, what, StringComparison.Ordinal)).ToList();
            }
            else
            {
                // Exactly a scope an account may hold: the stored column ignores case and trailing spaces, so a loose spelling would match the real name.
                // (A stray row of a name this version never knew goes with "all"; the name of a removed console scope can be removed by name.)
                error.WriteLine("That is not a scope an account may hold, spelled exactly. They are: {0}. Or give all.", string.Join(", ", AdminScopes.AccountGrantable));
                return 1;
            }

            if (removing.Count == 0)
            {
                output.WriteLine("Account {0} holds nothing to remove.", userId);
                return 0;
            }

            // The warning of decision 4's last_holder: this tool goes ahead, but says what it leaves behind. Counted before the removal.
            // A holder is an account that exists, is not blocked and holds auth:login (ADR 0036, second amendment), so removing auth:login also leaves the
            // account's other scopes without it as a holder: those are checked as well.
            List<string> lastOf = new List<string>();
            IEnumerable<string> affected = removing.Contains(AdminScopes.AuthLogin, StringComparer.Ordinal)
                ? access.GrantsOf(userId).Select(g => g.Scope).Union(removing, StringComparer.Ordinal)
                : removing;
            foreach (string scope in affected.Where(AdminScopes.HasLastHolderGuard).OrderBy(sc => sc, StringComparer.Ordinal))
            {
                if (access.HoldersOf(scope, 0, int.MaxValue / 2).Any(h => h.UserId == userId && h.Counts) && access.CountHolders(scope) == 1)
                    lastOf.Add(scope);
            }

            // Removing access revokes the account's tokens (service tokens it made included). This tool has no token store connection, so it
            // records the revocation: every process that hosts the API collects it within about ten seconds (and at its next start).
            RemoveAndRevoke(
                () =>
                {
                    if (string.Equals(what, "all", StringComparison.Ordinal))
                        access.RemoveAll(userId);
                    else
                        access.Remove(userId, what);
                },
                () => new MySQLPendingRevocations(connect).Record(userId, DateTimeOffset.UtcNow + RevocationMargin));

            foreach (string scope in removing)
                Audit(output, "access.remove", userId, scope, null, "removed");

            foreach (string scope in lastOf)
                output.WriteLine("Warning: account {0} was the last holder of {1} (the last account that can log in and hold it): none does now, and the API cannot grant it again. Apply a template with this tool to restore it.", userId, scope);

            output.WriteLine("Removed {0} scope(s) of account {1}. Recorded the revocation of its admin API tokens: processes serving the API apply it within about ten seconds, and at their next start.", removing.Count, userId);
            return 0;
        }

        /// <summary>
        /// How far ahead of this machine's clock the recorded revocation time is set, so a token store whose clock is a little ahead of this
        /// one still refuses a token issued just before the removal (the store refuses what it issued before the marker). The store accepts a
        /// recorded time up to a minute ahead of its own clock; a login made in these seconds after the removal is refused too, which is harmless.
        /// </summary>
        public static readonly TimeSpan RevocationMargin = TimeSpan.FromSeconds(2);

        /// <summary>
        /// Runs a removal and then records the revocation <b>whatever the removal did</b>: a removal that fails part way may have deleted
        /// some rows, and revoking tokens that did not need it is harmless where leaving revocable ones alive is not. The record is
        /// made after the removal (<paramref name="record"/> reads the clock then), in a <c>finally</c>.
        /// </summary>
        public static void RemoveAndRevoke(Action removal, Action record)
        {
            try
            {
                removal();
            }
            finally
            {
                record();
            }
        }

        private static int Show(MySQLAdminAccess access, string connect, Guid userId, TextWriter output)
        {
            IReadOnlyList<ScopeGrant> grants = access.GrantsOf(userId);
            output.WriteLine("Account {0} holds {1} scope(s){2}.", userId, grants.Count,
                grants.Any(g => g.Scope == AdminScopes.AuthLogin) ? " and can log in to the admin API" : " and cannot log in to the admin API (it does not hold " + AdminScopes.AuthLogin + ")");
            foreach (ScopeGrant grant in grants)
            {
                output.WriteLine("  {0}  granted {1:yyyy-MM-dd HH:mm} UTC by {2}{3}{4}", Shown(grant.Scope), grant.GrantedUtc, grant.GrantedBy == Guid.Empty ? "the server" : grant.GrantedBy.ToString(),
                    string.IsNullOrEmpty(grant.Via) ? string.Empty : " via " + Shown(grant.Via),
                    AdminScopes.CanBeHeld(grant.Scope) ? string.Empty : "  (not a scope this version knows: ignored at login)");
            }

            return 0;
        }

        private static int Holders(MySQLAdminAccess access, string scope, TextWriter output, TextWriter error)
        {
            if (!AdminScopes.LooksLikeAScope(scope))
            {
                error.WriteLine("That is not the name of a scope.");
                return 1;
            }

            IReadOnlyList<ScopeHolder> holders = access.HoldersOf(scope, 0, 1000);
            output.WriteLine("{0} account(s) hold {1}{2}.", holders.Count, scope, holders.Count == 1000 ? " (the first 1000 are listed)" : string.Empty);
            foreach (ScopeHolder holder in holders)
                output.WriteLine("  {0}{1}", holder.UserId, holder.Counts ? string.Empty : "  (blocked, no longer an account or without auth:login: does not count as a holder)");
            return 0;
        }
    }
}
