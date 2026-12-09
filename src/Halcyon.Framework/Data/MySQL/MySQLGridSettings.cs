using System;
using System.Collections.Generic;
using System.Linq;
using MySqlConnector;
using Halcyon.Data.SimpleDB;

namespace Halcyon.Data.MySQL
{
    /// <summary>The names of the rows of <c>gridsettings</c> (core upgrade 13).</summary>
    public static class GridSettingNames
    {
        /// <summary>The minimum god level an account needs to log in to a viewer: a whole number from 0.</summary>
        public const string LoginLevel = "login_level";

        /// <summary>The message of the day.</summary>
        public const string LoginMotd = "login_motd";

        /// <summary><c>true</c> or <c>false</c>: whether regions may register with the grid server (the grid server's, shared by every copy; brief 43 stage 2).</summary>
        public const string RegistrationEnabled = "registration_enabled";

        /// <summary>Where a returning user goes when the region they asked for is down: one <c>Region/x/y/z</c> per line (the user server's, shared by every copy; brief 43 stage 2).</summary>
        public const string DefaultRegions = "default_regions";

        /// <summary>Where a new account first logs in: one <c>Region/x/y/z</c> per line (the user server's, shared by every copy; brief 43 stage 2).</summary>
        public const string DefaultLogins = "default_logins";

        /// <summary>The sign-up modes in force, comma separated (<c>invite,approval</c>; an empty row is "off"): the user server's, shared by every copy (ADR 0051 decision 2, brief 123 item C1).</summary>
        public const string SignUpModes = "signup_modes";

        /// <summary>The version of the terms in force, a label of up to 32 letters, digits, dots, dashes and underscores: the user server's, shared by every copy (ADR 0051 decision 8.1, brief 123 item C2).</summary>
        public const string TermsVersion = "terms_version";

        public static bool IsKnown(string name)
        {
            return name == LoginLevel || name == LoginMotd || name == RegistrationEnabled || name == DefaultRegions || name == DefaultLogins || name == SignUpModes || name == TermsVersion;
        }
    }

    /// <summary>The <c>gridsettings</c> table does not exist: the database has not had core upgrade 13 (<c>hc-database --upgrade --type core</c>).</summary>
    public sealed class GridSettingsTableMissingException : Exception
    {
        public GridSettingsTableMissingException()
            : base("The gridsettings table does not exist; run hc-database --upgrade --type core.")
        {
        }
    }

    /// <summary>
    /// The user server's reads and writes of the <c>gridsettings</c> rows (handoff brief 35 stage 4). One row per setting, in the core database: every copy of the user server reads
    /// and writes the same rows, so what an operator sets through one is what every other copy reads. A write is one statement (<c>INSERT ... ON DUPLICATE KEY UPDATE</c>) so
    /// two writers cannot make a second row, and <c>updated</c> is the database's clock. Nothing here logs a value. The methods are virtual only so that a test can stand in for
    /// the database.
    /// </summary>
    public class MySQLGridSettings
    {
        private const int TableMissingError = 1146;

        private readonly ConnectionFactory m_connections;

        /// <summary>For a test double.</summary>
        protected MySQLGridSettings()
        {
        }

        /// <param name="connect">The core database's connection string (the schema that holds <c>gridsettings</c>).</param>
        public MySQLGridSettings(string connect)
        {
            m_connections = new ConnectionFactory("MySQL", connect);
        }

        /// <summary>The rows with these names, as a name and its text; a setting with no row is not in the answer.</summary>
        /// <exception cref="ArgumentException">A name is not one of <see cref="GridSettingNames"/>.</exception>
        /// <exception cref="GridSettingsTableMissingException">The table does not exist.</exception>
        public virtual IReadOnlyDictionary<string, string> Get(params string[] names)
        {
            if (names == null || names.Length == 0 || names.Any(n => !GridSettingNames.IsKnown(n)))
                throw new ArgumentException("A setting is one of the known names.", nameof(names));

            Dictionary<string, object> parms = new Dictionary<string, object>();
            List<string> markers = new List<string>();
            for (int i = 0; i < names.Length; i++)
            {
                parms["?n" + i] = names[i];
                markers.Add("?n" + i);
            }

            try
            {
                using (ISimpleDB conn = m_connections.GetConnection())
                {
                    // The column's collation is case-insensitive and ignores trailing spaces (utf8mb4_unicode_520_ci, PAD SPACE), so the query matches a row written by hand as
                    // LOGIN_LEVEL or "login_level ": the answer is keyed by the name that was asked for, or that row would be found by MySQL and lost here.
                    Dictionary<string, string> answer = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (Dictionary<string, string> row in conn.QueryWithResults("SELECT name, value FROM gridsettings WHERE name IN (" + string.Join(", ", markers) + ")", parms))
                    {
                        string stored = row["name"].TrimEnd(' ');
                        string asked = names.FirstOrDefault(n => string.Equals(n, stored, StringComparison.OrdinalIgnoreCase));
                        if (asked != null)
                            answer[asked] = row["value"];
                    }
                    return answer;
                }
            }
            catch (MySqlException e) when (e.Number == TableMissingError)
            {
                throw new GridSettingsTableMissingException();
            }
        }

        /// <summary>Writes the given rows in one statement, each replacing the row of its name (or making it); <c>updated</c> is the database's time.</summary>
        /// <exception cref="ArgumentException">There is nothing to write, a name is not known, or a value is null.</exception>
        /// <exception cref="GridSettingsTableMissingException">The table does not exist.</exception>
        public virtual void Set(IReadOnlyDictionary<string, string> values)
        {
            if (values == null || values.Count == 0 || values.Any(v => !GridSettingNames.IsKnown(v.Key) || v.Value == null))
                throw new ArgumentException("Write known settings with a value each.", nameof(values));

            Dictionary<string, object> parms = new Dictionary<string, object>();
            List<string> tuples = new List<string>();
            int i = 0;
            foreach (KeyValuePair<string, string> value in values)
            {
                parms["?n" + i] = value.Key;
                parms["?v" + i] = value.Value;
                tuples.Add("(?n" + i + ", ?v" + i + ", UNIX_TIMESTAMP())");
                i++;
            }

            try
            {
                using (ISimpleDB conn = m_connections.GetConnection())
                {
                    conn.QueryNoResults("INSERT INTO gridsettings (name, value, updated) VALUES " + string.Join(", ", tuples)
                        + " ON DUPLICATE KEY UPDATE value = VALUES(value), updated = VALUES(updated)", parms);
                }
            }
            catch (MySqlException e) when (e.Number == TableMissingError)
            {
                throw new GridSettingsTableMissingException();
            }
        }
    }
}
