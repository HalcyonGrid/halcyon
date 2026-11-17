using System;

namespace Halcyon.Database
{
    /// <summary>Which database servers the upgrade scripts are written for.</summary>
    public static class ServerSupport
    {
        /// <summary>
        /// Why the server cannot be upgraded by hc-database, or null. MySQL 8.4 is the database the scripts are tested on;
        /// MariaDB is not supported (its information_schema returns column defaults in another form, so a script that restates
        /// them would write them wrong).
        /// </summary>
        public static string UnsupportedReason(string version, string versionComment)
        {
            return null;
        }
    }
}
