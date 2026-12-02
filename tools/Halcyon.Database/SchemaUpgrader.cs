using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using MySqlConnector;

namespace Halcyon.Database
{
    /// <summary>
    /// One upgrade script: <c>database/upgrades/&lt;series&gt;/NNNN-name.sql</c>, embedded in the tool. A series is the
    /// schema kind it belongs to (<c>core</c> or <c>rdb</c>); versions run 1, 2, 3 without gaps within a series.
    /// </summary>
    public sealed class UpgradeScript
    {
        public SchemaKind Kind { get; }
        public int Version { get; }
        public string Name { get; }
        public string ResourceName { get; }

        public UpgradeScript(SchemaKind kind, int version, string name, string resourceName)
        {
            Kind = kind;
            Version = version;
            Name = name;
            ResourceName = resourceName;
        }

        public string Series { get { return Schemas.SeriesName(Kind); } }

        public string Read()
        {
            using (Stream stream = typeof(UpgradeScript).Assembly.GetManifestResourceStream(ResourceName))
            {
                if (stream == null)
                    throw new InvalidOperationException("The upgrade script " + ResourceName + " is not embedded in this build.");

                using (StreamReader reader = new StreamReader(stream))
                    return reader.ReadToEnd();
            }
        }
    }

    /// <summary>
    /// Brings a database made by an older version up to date by running the upgrade scripts it has not had, in order,
    /// each once. The scripts that a database has had are rows of its <c>schema_version</c> table, which the schema
    /// dumps create already filled in for everything they include (ADR 0021 introduced the mechanism). Every script is
    /// written to be safe to run again, so a run that stopped half way, or a database whose table is missing, is repaired
    /// by running the tool again.
    /// </summary>
    public static class SchemaUpgrader
    {
        public const string VersionTable = "schema_version";

        /// <summary>The <c>series</c> of the row that records the major of the tool that made or upgraded the database (ADR 0047 point 8; the processes read it as <c>Halcyon.Data.SchemaGate.MajorSeries</c>).</summary>
        public const string MajorSeries = "major";

        /// <summary>The major of this tool: the product major, which is the interface version (it changes with the major and nothing else).</summary>
        public static int ToolMajor { get { return Halcyon.VersionInfo.MajorInterfaceVersion; } }

        /// <summary>
        /// How long a statement of an upgrade waits for a metadata lock before it fails (<c>lock_wait_timeout</c>, for this session only). A minor's script runs on a live grid (ADR 0047
        /// point 2): an <c>ALTER</c> that cannot take its lock because a long transaction has the table makes every later statement on that table queue behind it, and the grid stalls
        /// for as long as the transaction lasts. After this long the <c>ALTER</c> fails instead, nothing is recorded for the script, and the operator runs the upgrade again. Ten seconds
        /// outlasts every ordinary transaction of Halcyon's (milliseconds) and ends the queue before a viewer's request gives up; MySQL's own default is a year.
        /// </summary>
        public const int LockWaitTimeoutSeconds = 10;

        /// <summary>The statement that sets <see cref="LockWaitTimeoutSeconds"/> for the session.</summary>
        public static string LockWaitTimeoutStatement
        {
            get { return "SET SESSION lock_wait_timeout = " + LockWaitTimeoutSeconds.ToString(CultureInfo.InvariantCulture); }
        }

        /// <summary>
        /// Why a database whose recorded major is <paramref name="databaseMajor"/> is not upgraded by a tool of <paramref name="toolMajor"/>, or null when it is: a tool never upgrades
        /// a database of a newer major (the 11 scripts are not its to run, and what 10's code did not know it would break).
        /// </summary>
        public static string NewerMajorProblem(int databaseMajor, int toolMajor)
        {
            if (databaseMajor <= toolMajor)
                return null;

            return "The database was last upgraded by Halcyon " + databaseMajor + " and this hc-database is Halcyon " + toolMajor
                + ": it does not upgrade a database of a newer major. Use the hc-database of Halcyon " + databaseMajor + ".";
        }

        /// <summary>The scripts of a series, lowest version first.</summary>
        public static IReadOnlyList<UpgradeScript> Scripts(SchemaKind kind)
        {
            string prefix = "upgrades/" + Schemas.SeriesName(kind) + "/";
            List<UpgradeScript> scripts = new List<UpgradeScript>();

            foreach (string resource in typeof(SchemaUpgrader).Assembly.GetManifestResourceNames())
            {
                // MSBuild writes %(RecursiveDir) with the build machine's separator.
                string path = resource.Replace('\\', '/');
                if (!path.StartsWith(prefix, StringComparison.Ordinal) || !path.EndsWith(".sql", StringComparison.Ordinal))
                    continue;

                string file = path.Substring(prefix.Length, path.Length - prefix.Length - ".sql".Length);
                int dash = file.IndexOf('-');
                if (dash != 4 || !int.TryParse(file.Substring(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out int version) || version < 1)
                    throw new InvalidOperationException("The upgrade script " + resource + " is not named NNNN-name.sql.");

                scripts.Add(new UpgradeScript(kind, version, file.Substring(dash + 1), resource));
            }

            scripts.Sort((a, b) => a.Version.CompareTo(b.Version));
            return scripts;
        }

        /// <summary>
        /// Runs the scripts of the series that the schema has not had, in order, and returns them. The schema must exist
        /// and hold the tables of that kind already.
        /// </summary>
        public static List<UpgradeScript> Apply(MySqlConnection connection, string schema, SchemaKind kind)
        {
            // Before anything is created: a server the scripts do not support is left exactly as it was.
            ServerSupport.Require(connection);
            connection.ChangeDatabase(schema);
            EnsureVersionTable(connection);

            // A database of a newer major is left exactly as it was; one with the table and no major row is 10's.
            string newer = NewerMajorProblem(DatabaseMajor(connection), ToolMajor);
            if (newer != null)
                throw new InvalidOperationException(newer);

            // A script runs on a live grid: it must not queue every other statement behind a lock it cannot take.
            using (MySqlCommand command = connection.CreateCommand())
            {
                command.CommandText = LockWaitTimeoutStatement;
                command.ExecuteNonQuery();
            }

            HashSet<int> had = Applied(connection, Schemas.SeriesName(kind));
            List<UpgradeScript> applied = new List<UpgradeScript>();

            foreach (UpgradeScript script in Scripts(kind))
            {
                if (had.Contains(script.Version))
                    continue;

                foreach (string statement in SqlScript.Split(script.Read()))
                {
                    using (MySqlCommand command = connection.CreateCommand())
                    {
                        command.CommandText = statement;
                        try
                        {
                            command.ExecuteNonQuery();
                        }
                        catch (MySqlException e)
                        {
                            string shown = statement.Length > 400 ? statement.Substring(0, 400) + "..." : statement;
                            throw new InvalidOperationException(
                                string.Format("Upgrade {0} {1} failed: {2}\nWhile executing query:\n{3}", script.Series, script.Version, e.Message, shown), e);
                        }
                    }
                }

                Record(connection, script);
                applied.Add(script);
            }

            RecordMajor(connection);
            return applied;
        }

        /// <summary>
        /// The highest major recorded in <c>schema_version</c>, or 10 for a database with the table and no <c>major</c> row (every database made before the row existed is 10's).
        /// The table must exist (<see cref="EnsureVersionTable"/>).
        /// </summary>
        public static int DatabaseMajor(MySqlConnection connection)
        {
            using (MySqlCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT MAX(`version`) FROM `" + VersionTable + "` WHERE `series` = @series";
                command.Parameters.AddWithValue("@series", MajorSeries);
                object highest = command.ExecuteScalar();
                return highest == null || highest == DBNull.Value ? Halcyon.Data.SchemaGate.AssumedMajor : Convert.ToInt32(highest, CultureInfo.InvariantCulture);
            }
        }

        /// <summary>
        /// Records this tool's major as a row of <c>schema_version</c> (series <c>major</c>, version the major, name the tool's version). <c>--init</c> and <c>--upgrade</c> both do, so that
        /// a process of a newer major, and a tool of an older one, can tell whose database this is. A major already recorded keeps its first row.
        /// </summary>
        public static void RecordMajor(MySqlConnection connection)
        {
            using (MySqlCommand command = connection.CreateCommand())
            {
                command.CommandText =
                    "INSERT IGNORE INTO `" + VersionTable + "` (`series`, `version`, `name`, `applied`) VALUES (@series, @version, @name, UTC_TIMESTAMP())";
                command.Parameters.AddWithValue("@series", MajorSeries);
                command.Parameters.AddWithValue("@version", ToolMajor);
                command.Parameters.AddWithValue("@name", Halcyon.VersionInfo.ShortVersion);
                command.ExecuteNonQuery();
            }
        }

        public static void EnsureVersionTable(MySqlConnection connection)
        {
            using (MySqlCommand command = connection.CreateCommand())
            {
                command.CommandText =
                    "CREATE TABLE IF NOT EXISTS `" + VersionTable + "` (" +
                    "`series` varchar(16) NOT NULL, `version` int(11) NOT NULL, `name` varchar(100) NOT NULL, `applied` datetime NOT NULL, " +
                    "PRIMARY KEY (`series`,`version`)) ENGINE=InnoDB DEFAULT CHARSET=utf8";
                command.ExecuteNonQuery();
            }
        }

        private static HashSet<int> Applied(MySqlConnection connection, string series)
        {
            HashSet<int> versions = new HashSet<int>();
            using (MySqlCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT `version` FROM `" + VersionTable + "` WHERE `series` = @series";
                command.Parameters.AddWithValue("@series", series);
                using (MySqlDataReader reader = command.ExecuteReader())
                {
                    while (reader.Read())
                        versions.Add(reader.GetInt32(0));
                }
            }
            return versions;
        }

        private static void Record(MySqlConnection connection, UpgradeScript script)
        {
            using (MySqlCommand command = connection.CreateCommand())
            {
                command.CommandText =
                    "INSERT IGNORE INTO `" + VersionTable + "` (`series`, `version`, `name`, `applied`) VALUES (@series, @version, @name, UTC_TIMESTAMP())";
                command.Parameters.AddWithValue("@series", script.Series);
                command.Parameters.AddWithValue("@version", script.Version);
                command.Parameters.AddWithValue("@name", script.Name);
                command.ExecuteNonQuery();
            }
        }
    }
}
