using System;
using MySqlConnector;

namespace Halcyon.Database
{
    /// <summary>Which database servers the upgrade scripts are written for.</summary>
    public static class ServerSupport
    {
        /// <summary>
        /// Why the server cannot be upgraded by hc-database, or null. MySQL 8.4 is the database the scripts are tested on;
        /// MariaDB is not supported: its information_schema returns column defaults as SQL text ('None' with its quotes, the string
        /// NULL for no default), so a script that restates them would write every default wrong.
        /// </summary>
        public static string UnsupportedReason(string version, string versionComment)
        {
            if (Mentions(version, "MariaDB") || Mentions(versionComment, "MariaDB"))
            {
                return "This server is MariaDB. MySQL 8.4 is the database the upgrade scripts are tested on; MariaDB is not supported, and the upgrade would " +
                    "write the default of every converted column wrong. Nothing was changed.";
            }

            return null;
        }

        /// <summary>Throws if the connected server is one the upgrade scripts do not support.</summary>
        public static void Require(MySqlConnection connection)
        {
            string version, comment;
            using (MySqlCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT VERSION(), @@version_comment";
                using (MySqlDataReader reader = command.ExecuteReader())
                {
                    reader.Read();
                    version = reader.IsDBNull(0) ? null : reader.GetString(0);
                    comment = reader.IsDBNull(1) ? null : reader.GetString(1);
                }
            }

            string reason = UnsupportedReason(version, comment);
            if (reason != null)
                throw new InvalidOperationException(reason);
        }

        private static bool Mentions(string text, string word)
        {
            return text != null && text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
