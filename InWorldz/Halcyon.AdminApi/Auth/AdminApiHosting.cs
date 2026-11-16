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
        public static void Attach(AdminApiServer server, IConfig security)
        {
            if (server == null)
                return;
            PrincipalInvalidation.Current = new TokenStorePrincipalInvalidator(server.TokenStore);
            if (LoginThrottle.ViewerThrottleEnabled(security))
                LoginThrottle.ConfigureViewer(security, new TokenStoreThrottleCounters(server.TokenStore));
        }

        /// <summary>Undoes <see cref="Attach"/> before the server and its store go away.</summary>
        public static void Detach(IConfig security)
        {
            PrincipalInvalidation.Current = null;
            LoginThrottle.ConfigureViewer(security, null);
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
