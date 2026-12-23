using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.AdminApi.Tokens;
using Halcyon.Configuration;
using Halcyon.Security;
using LibreMetaverse;
using Microsoft.AspNetCore.Routing;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Names;
using MySqlConnector;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>What every process that hosts the API does with it besides serving routes.</summary>
    public static class AdminApiHosting
    {
        /// <summary>
        /// Hands the server's token store to the rest of the process: the permission-change hook revokes through it, and the
        /// viewer login's throttle (if on) counts in it, so every process sharing the store counts together.
        /// </summary>
        /// <param name="coreConnection">The core database's connection string: a revocation the store cannot take (it is away) is
        /// recorded there, so a restart does not lose it. Null or empty: kept in memory only.</param>
        public static void Attach(AdminApiServer server, IConfig security, string coreConnection = null)
        {
            if (server == null)
                return;
            IPendingRevocations durable = String.IsNullOrWhiteSpace(coreConnection) ? null : new MySQLPendingRevocations(coreConnection);
            TokenStorePrincipalInvalidator invalidator = new TokenStorePrincipalInvalidator(server.TokenStore, durable);
            PrincipalInvalidation.Current = invalidator;
            invalidator.Start();
            if (LoginThrottle.ViewerThrottleEnabled(security))
                LoginThrottle.ConfigureViewer(security, new TokenStoreThrottleCounters(server.TokenStore));
        }

        /// <summary>Undoes <see cref="Attach"/> before the server and its store go away.</summary>
        public static void Detach(IConfig security)
        {
            IPrincipalInvalidator current = PrincipalInvalidation.Current;
            PrincipalInvalidation.Current = null;
            (current as IDisposable)?.Dispose();
            LoginThrottle.ConfigureViewer(security, null);
        }

        /// <summary>
        /// The scopes each account was granted, read from the core database (<c>adminapi_account_scopes</c>, ADR 0036) at each login.
        /// No core database (null or empty connection): nothing is granted to anyone, so nobody can log in (deny by default).
        /// </summary>
        public static Func<Guid, IReadOnlyList<string>> GrantsFrom(string coreConnection)
        {
            if (String.IsNullOrWhiteSpace(coreConnection))
            {
                // Said once, at start-up, so an operator who sees every login refused knows why: by design nothing can be granted here.
                m_log.Warn("[ADMIN API]: This process has no core database connection, so no account holds any scope and every admin API login is refused "
                    + "(401, the same answer as any other refusal). Configure the core connection for the accounts' grants (ADR 0036).");
                return null;
            }

            MySQLAdminAccess access = new MySQLAdminAccess(coreConnection);
            return GrantsFrom(userId => access.GrantsOf(userId), IsMissingTable);
        }

        private static bool IsMissingTable(Exception e)
        {
            return e is MySqlConnector.MySqlException mysql && mysql.ErrorCode == MySqlConnector.MySqlErrorCode.NoSuchTable;
        }

        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private static long s_lastMissingTableLog;

        /// <summary>For tests: forgets when the missing-table error was last logged.</summary>
        internal static void ResetMissingTableLog()
        {
            System.Threading.Interlocked.Exchange(ref s_lastMissingTableLog, 0);
        }

        /// <summary>For tests in other assemblies (see <see cref="ResetMissingTableLog"/>).</summary>
        public static void ResetMissingTableLogForTests()
        {
            ResetMissingTableLog();
        }

        /// <summary>The seconds between two logs of the same missing-table error, so a stream of logins does not fill the log.</summary>
        internal const int MissingTableLogSeconds = 60;

        /// <summary>
        /// Grants read through <paramref name="read"/>. A database that has not had core upgrade 7 has no grants table: that is an operator's
        /// mistake to be told about (an error in the log, at most once a minute), and every login is refused the ordinary way (nothing is granted: 401,
        /// the one answer), not answered with a 500 whose body differs.
        /// </summary>
        internal static Func<Guid, IReadOnlyList<string>> GrantsFrom(Func<Guid, IReadOnlyList<ScopeGrant>> read, Func<Exception, bool> isMissingTable)
        {
            return userId =>
            {
                try
                {
                    return read(userId).Select(g => g.Scope).ToArray();
                }
                catch (Exception e) when (isMissingTable(e))
                {
                    long now = Environment.TickCount64;
                    long last = System.Threading.Interlocked.Read(ref s_lastMissingTableLog);
                    if ((last == 0 || now - last >= MissingTableLogSeconds * 1000L) && System.Threading.Interlocked.CompareExchange(ref s_lastMissingTableLog, now == 0 ? 1 : now, last) == last)
                    {
                        m_log.Error("[ADMIN API]: The core database has no admin API access tables (adminapi_account_scopes): core upgrade 7 has not been run. "
                            + "Every login is refused until it is: run hc-database --upgrade --type core, and then give an account access with hc-database --access-apply.");
                    }

                    return Array.Empty<string>();
                }
            };
        }

        /// <summary>
        /// The routes that live in the core database and are served wherever <c>auth</c> is (the user server): the access routes (role templates, an
        /// account's scopes, the holders of a scope: <see cref="AccessRoutes"/>), the account routes in the <c>users</c> group beside them, and the region definitions
        /// (<see cref="Regions.RegionRoutes"/>, the <c>regions</c> group). No core database (null or empty connection): none, as there is nothing to read or write
        /// (<see cref="GrantsFrom(string)"/> says so at start-up).
        /// </summary>
        /// <param name="users">The process's user data layer: when given, the account routes (<see cref="AccountRoutes"/>: create, read, search, password, block, unblock, delete) are served in the <c>users</c> group beside the access routes, which share its path segment.</param>
        /// <param name="applicationDays">How long an approved application may be finished (<c>[SignUp] application_days</c>): the lifetime of the invitation that approving makes.</param>
        /// <param name="terms">When given, <c>GET /v1/users/{id}/terms</c> (<c>users:read</c>, <see cref="Grid.UserTermsRoutes"/>) is served in the <c>users</c> group too: the user server holds the record of what an account accepted.</param>
        /// <param name="endWebSessions">When given, <c>DELETE /v1/users/{id}/web-sessions</c> (<c>sessions:write</c>, <see cref="Grid.WebSessionRoutes"/>) is served in the <c>users</c> group too: the login service keeps the browser sessions and says how many it ended.</param>
        /// <param name="passwordReset">When given, <c>POST</c> and <c>DELETE /v1/users/{id}/password-reset-code</c> (<c>users:write</c>, <see cref="Grid.PasswordResetRoutes"/>) are served in the <c>users</c> group too: the operator's code of the password reset.</param>
        /// <param name="credentials">When given, <c>POST /v1/users/credentials:check</c> (<c>users:authenticate</c>, <see cref="CredentialsRoutes"/>) is served in the <c>users</c> group too: a website's password check, through the viewer login's own throttle.</param>
        /// <param name="homeRegion">Where <c>PUT /v1/users/{id}/home</c> asks the grid server for a region by id (as the login asks for a home region): null for an unknown region, an exception while the grid server does not answer. Without it the route answers 503.</param>
        /// <param name="logoff">When given, <c>POST /v1/users/{id}/logoff</c> (<c>sessions:write</c>, <see cref="Grid.LogoffRoutes"/>) is served in the <c>users</c> group too: the user server knows where an account is.</param>
        public static IEnumerable<AdminApiRouteGroup> AccessGroups(AdminAccounts accounts, string coreConnection, UserProfileManager users = null, Func<Guid, string, Grid.LogoffResult> logoff = null, int applicationDays = 14, Func<Guid, Grid.UserTermsModel> terms = null, Func<Guid, int> endWebSessions = null, Halcyon.Framework.Communications.Services.AccountTwoFactor twoFactor = null, Grid.PasswordResetControl passwordReset = null, CredentialsControl credentials = null, Func<Guid, HomeRegion> homeRegion = null)
        {
            if (accounts == null || String.IsNullOrWhiteSpace(coreConnection))
                return Array.Empty<AdminApiRouteGroup>();

            // The look-alike policy of the names: the user layer's own guard when the process gave it one, the default (refuse) otherwise.
            MySQLNameStore nameStore = new MySQLNameStore(coreConnection);
            NameGuard guard = users?.Names ?? new NameGuard(nameStore, new NamePolicySettings());

            Action<RouteGroupBuilder> accountRoutes = users == null ? null : group =>
            {
                AccountRoutes.Map(group, users, new MySQLAdminAccounts(coreConnection));
                // What an account is (ADR 0052 point 5): its name now, and the routes that share its rules after it.
                AccountChangeRoutes.Map(group, users, new MySQLAdminAccounts(coreConnection), guard, homeRegion);
                if (logoff != null)
                    Grid.LogoffRoutes.Map(group, logoff);
                if (terms != null)
                    Grid.UserTermsRoutes.Map(group, terms);
                if (endWebSessions != null)
                    Grid.WebSessionRoutes.Map(group, endWebSessions);
                // The second factor (ADR 0051 decisions 12 and 14): served where the accounts are, and only on a grid that has switched it on.
                if (twoFactor != null)
                {
                    MySQLAdminAccounts accountRows = new MySQLAdminAccounts(coreConnection);
                    Grid.TwoFactorRoutes.Map(group, new Grid.TwoFactorControl
                    {
                        Read = id => accountRows.Find(id) == null ? null : Grid.TwoFactorRoutes.ModelOf(twoFactor.Status(id)),
                        Lacking = (id, held) => accountRows.LacksToTakeOver(id, held),
                        Reset = twoFactor.TurnOff,
                        ForgetComputers = twoFactor.ForgetComputers,
                        // A reset logs the account's viewer session off too (L4 of the C5 review); the account having no agent record, or being gone, is nothing to log off.
                        LogOff = logoff == null ? null : id => logoff(id, Grid.TwoFactorRoutes.LogOffMessage) == Grid.LogoffResult.Done,
                        ConfirmedAccounts = twoFactor.ConfirmedAccounts,
                    });
                }

                // Password reset by the resident (ADR 0051 decisions 9 and 14): the operator's code, served where the accounts are and answering "off" on a grid with no channel configured.
                if (passwordReset != null)
                    Grid.PasswordResetRoutes.Map(group, passwordReset);

                // A website's password check (ADR 0052 point 4): the viewer login's own gate, throttle and two-factor rule behind a scope granted one by one.
                if (credentials != null)
                    CredentialsRoutes.Map(group, credentials);
            };
            List<AdminApiRouteGroup> groups = AccessRoutes.Groups(accounts, new MySQLAdminAccess(coreConnection), accountRoutes)
                .Concat(new[] { Regions.RegionRoutes.Group(new MySQLRegionDefinitions(coreConnection), guard) })
                .ToList();
            if (users != null)
            {
                groups.Add(Names.NameRoutes.Group(nameStore, guard));
                // The invitation codes of sign-up (ADR 0051 decisions 5 and 14): served where the accounts are.
                groups.Add(SignUp.SignUpRoutes.Group(new SignUpInviteStore(coreConnection), new SignUpApplicationStore(coreConnection), applicationDays));
            }

            // The estates (ADR 0037): where the accounts are, because an owner or a manager must be one.
            if (users != null)
            {
                MySQLEstateStore estates = new MySQLEstateStore();
                estates.Initialize(coreConnection);
                MySQLAdminAccounts accountRows = new MySQLAdminAccounts(coreConnection);
                groups.Add(Estates.EstateRoutes.Group(Estates.EstateControl.From(estates, id =>
                {
                    AccountRow row = accountRows.Find(id);
                    return row != null && !row.Blocked;
                })));
            }

            return groups;
        }

        /// <summary>The estate roles of an account, read from the core database.</summary>
        public static Func<Guid, IReadOnlyList<EstateRole>> EstateRolesFrom(string coreConnection)
        {
            if (String.IsNullOrWhiteSpace(coreConnection))
                return null;

            MySQLEstateRoles roles = new MySQLEstateRoles(coreConnection);
            return userId => roles.For(new UUID(userId), NewPrincipal.MaxEstateRoles)
                .Select(r => new EstateRole(r.EstateId, r.Role))
                .ToArray();
        }
    }
}
