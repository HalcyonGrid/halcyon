using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.AdminApi.Tokens;
using Halcyon.Configuration;
using Halcyon.Security;
using LibreMetaverse;
using OpenSim.Data.MySQL;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>What every process that hosts the API does with it besides serving routes (brief 10 stage 3 items 1 and 4).</summary>
    public static class AdminApiHosting
    {
        /// <summary>
        /// Hands the server's token store to the rest of the process: the permission-change hook revokes through it, and the
        /// viewer login's throttle (if on) counts in it, so every process sharing the store counts together.
        /// </summary>
        /// <param name="coreConnection">The core database's connection string: a revocation the store cannot take (it is away) is
        /// recorded there, so a restart does not lose it (review F4). Null or empty: kept in memory only.</param>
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
                return null;

            MySQLAdminAccess access = new MySQLAdminAccess(coreConnection);
            return userId => access.GrantsOf(userId).Select(g => g.Scope).ToArray();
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
