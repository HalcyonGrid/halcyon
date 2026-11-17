using System;
using Halcyon.Security;
using LibreMetaverse;
using Halcyon.Data.MySQL;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Gives an account its admin API access the way an operator does on the server (ADR 0036): by writing grants to the core database
    /// through the framework's data layer, which is what <c>hc-database --access-*</c> and the API both use. God level gives nothing.
    /// </summary>
    internal static class AdminAccessSupport
    {
        public static MySQLAdminAccess Open()
        {
            return new MySQLAdminAccess(HalcyonDatabase.CoreConnectionString);
        }

        /// <summary>Applies <c>administrator</c> and then grants the two console scopes, which the template leaves out: what the upgrade gives a god-level-250 account.</summary>
        public static void GrantEverything(UUID user)
        {
            MySQLAdminAccess access = Open();
            access.Grant(user.Guid, AdminScopes.Administrator, MySQLAdminAccess.NobodyGranted, AdminScopes.AdministratorName);
            access.Grant(user.Guid, new[] { AdminScopes.ConsoleExecute, AdminScopes.ConsoleRead }, MySQLAdminAccess.NobodyGranted, null);
        }
    }
}
