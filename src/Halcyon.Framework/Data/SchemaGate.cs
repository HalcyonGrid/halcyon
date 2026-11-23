using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using log4net;
using MySqlConnector;

namespace Halcyon.Data
{
    /// <summary>
    /// The lowest upgrade of each series a process of this build needs (ADR 0047 point 8). In 10.0 every process needs the highest script of each series in
    /// its own build, so these are the highest numbers in <c>database/upgrades/core</c> and <c>rdb</c>, and a test (<c>SchemaRequirementsTests</c>) fails the build
    /// when a script is added without moving the constant. A process that needs less may declare less, beside the code that needs it; none does in 10.0.
    /// Neither is ever below the line of the newest major in <c>database/upgrades/majors.toml</c>: a 10.x process never runs on less than 10.0's schema.
    /// </summary>
    public static class SchemaRequirements
    {
        /// <summary>The <c>series</c> of the core upgrades in <c>schema_version</c>.</summary>
        public const string CoreSeries = "core";

        /// <summary>The <c>series</c> of the region database's upgrades in <c>schema_version</c>.</summary>
        public const string RdbSeries = "rdb";

        /// <summary>The highest core upgrade a process of this build needs.</summary>
        public const int Core = 21;

        /// <summary>The highest rdb upgrade a process of this build needs.</summary>
        public const int Rdb = 4;
    }

    /// <summary>
    /// One database a process opens and the series it reads there: the connection string, the series (<c>core</c> or <c>rdb</c>) and the level it needs.
    /// </summary>
    public sealed class SchemaTarget
    {
        public SchemaTarget(string connectionString, string series, int needed)
        {
            ConnectionString = connectionString ?? throw new ArgumentNullException(nameof(connectionString));
            Series = series ?? throw new ArgumentNullException(nameof(series));
            Needed = needed;
        }

        public string ConnectionString { get; }
        public string Series { get; }
        public int Needed { get; }

        /// <summary>The core series, at the level this build needs, in the database <paramref name="connectionString"/> names.</summary>
        public static SchemaTarget Core(string connectionString)
        {
            return new SchemaTarget(connectionString, SchemaRequirements.CoreSeries, SchemaRequirements.Core);
        }

        /// <summary>The rdb series, at the level this build needs, in the database <paramref name="connectionString"/> names.</summary>
        public static SchemaTarget Rdb(string connectionString)
        {
            return new SchemaTarget(connectionString, SchemaRequirements.RdbSeries, SchemaRequirements.Rdb);
        }
    }

    /// <summary>What <c>schema_version</c> held: whether the table is there, and its rows (<c>series</c> and <c>version</c>).</summary>
    public sealed class SchemaState
    {
        private readonly List<KeyValuePair<string, int>> m_rows;

        public SchemaState(bool tableExists, IEnumerable<KeyValuePair<string, int>> rows)
        {
            TableExists = tableExists;
            m_rows = (rows ?? Enumerable.Empty<KeyValuePair<string, int>>()).ToList();
        }

        /// <summary>A database with no <c>schema_version</c> table: one made before the table, or never upgraded.</summary>
        public static SchemaState NoTable { get { return new SchemaState(false, null); } }

        public bool TableExists { get; }

        /// <summary>
        /// The level of a series: the highest version below the first missing one, so a hole counts as not applied (the scripts of a series are
        /// numbered from 1 without gaps, and a script that was never run is not made up for by a higher one that was).
        /// </summary>
        public int Level(string series)
        {
            return SchemaGate.LevelOf(m_rows.Where(r => string.Equals(r.Key, series, StringComparison.Ordinal)).Select(r => r.Value));
        }

        /// <summary>
        /// The major of the newest program that upgraded this database: the highest <c>major</c> row, or <see cref="SchemaGate.AssumedMajor"/> for a database with
        /// the table and no such row (made before the row was recorded: 10's).
        /// </summary>
        public int DatabaseMajor
        {
            get
            {
                int highest = 0;
                foreach (KeyValuePair<string, int> row in m_rows)
                {
                    if (string.Equals(row.Key, SchemaGate.MajorSeries, StringComparison.Ordinal) && row.Value > highest)
                        highest = row.Value;
                }

                return highest == 0 ? SchemaGate.AssumedMajor : highest;
            }
        }
    }

    /// <summary>
    /// The schema gate (ADR 0047 point 8, handoff brief 65 R3): at start-up, before a process listens and before a region loads, it reads <c>schema_version</c> once
    /// per database it opens and refuses to start on a schema older than it needs, or made by a newer major. It never refuses a newer schema of its own major (that is
    /// a rollback), and it is <b>not a health probe</b>: AGENTS.md rule 10 keeps every probe off the database, and a region brought online later is not checked again.
    /// <para>
    /// A refusal is one log line that names the series, the level found and the level needed, and the <c>hc-database</c> command to run: never the connection
    /// string, the host, the schema's name or SQL. The exit code is 1, the configuration code of every Halcyon process. A database that cannot be reached is not
    /// refused here: the check says so once (the exception's type) and the process goes on as it would have without the gate, so an unreachable database is handled
    /// exactly as it was before it.
    /// </para>
    /// </summary>
    public static class SchemaGate
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The <c>series</c> of the row that records the major of the program that upgraded the database (written by <c>hc-database --init</c> and <c>--upgrade</c>).</summary>
        public const string MajorSeries = "major";

        /// <summary>The major of a database that has <c>schema_version</c> and no <c>major</c> row: everything before the row existed is 10's.</summary>
        public const int AssumedMajor = 10;

        /// <summary>The exit code of a process that refuses to start: the configuration code (a restart does not help, the operator has to act).</summary>
        public const int ExitCode = 1;

        /// <summary>Seconds the check waits to connect and to read: a start-up step, not a request, and an unreachable database must not hold the process long.</summary>
        public const int TimeoutSeconds = 10;

        /// <summary>The highest version below the first missing one, counting from 1; 0 when version 1 is missing.</summary>
        public static int LevelOf(IEnumerable<int> versions)
        {
            HashSet<int> had = new HashSet<int>(versions);
            int level = 0;
            while (had.Contains(level + 1))
                level++;
            return level;
        }

        /// <summary>
        /// The refusal for one series of one database, or null when the process may start on it. <paramref name="productMajor"/> is the process's own major
        /// (<see cref="Halcyon.VersionInfo.MajorInterfaceVersion"/>).
        /// </summary>
        public static string Refusal(SchemaState state, string series, int needed, int productMajor)
        {
            if (state == null)
                throw new ArgumentNullException(nameof(state));

            // A database of a newer major comes first: whatever its levels, nothing of this major reads it.
            if (state.TableExists && state.DatabaseMajor > productMajor)
            {
                return "The database was last upgraded by Halcyon " + state.DatabaseMajor + " and this is Halcyon " + productMajor
                    + ": a program never runs on a database of a newer major. Run the programs of Halcyon " + state.DatabaseMajor + " on it.";
            }

            int found = state.TableExists ? state.Level(series) : 0;
            if (found >= needed)
                return null;

            return "The " + series + " database schema is at upgrade " + found + " and this program needs upgrade " + needed
                + ". Run: hc-database --upgrade --type " + series + " (with an account that may change tables; docs/upgrading.md), then start this program again.";
        }

        /// <summary>
        /// Reads <c>schema_version</c> of the database <paramref name="connectionString"/> names, once. A missing table is <see cref="SchemaState.NoTable"/>;
        /// any other failure (the server cannot be reached, the account may not read it) is the exception.
        /// </summary>
        public static SchemaState Read(string connectionString)
        {
            MySqlConnectionStringBuilder builder = new MySqlConnectionStringBuilder(connectionString)
            {
                // One short read and no connection left in a pool for the process's life.
                Pooling = false,
                ConnectionTimeout = (uint)TimeoutSeconds,
                DefaultCommandTimeout = (uint)TimeoutSeconds,
            };

            using (MySqlConnection connection = new MySqlConnection(builder.ConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT `series`, `version` FROM `schema_version`";
                    List<KeyValuePair<string, int>> rows = new List<KeyValuePair<string, int>>();
                    try
                    {
                        using (MySqlDataReader reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                                rows.Add(new KeyValuePair<string, int>(reader.GetString(0), reader.GetInt32(1)));
                        }
                    }
                    catch (MySqlException e) when ((int)e.ErrorCode == 1146)
                    {
                        // ER_NO_SUCH_TABLE.
                        return SchemaState.NoTable;
                    }

                    return new SchemaState(true, rows);
                }
            }
        }

        /// <summary>
        /// The first refusal over the targets, or null when the process may start. Each database is read once, however many series are read in it. A database that cannot be
        /// read is reported to <paramref name="unchecked"/> (what failed, never its message) and skipped, so the process then fails or goes on as it did before the gate.
        /// </summary>
        /// <param name="read">How a database is read: <see cref="Read"/>; a test replaces it.</param>
        public static string Refusal(IEnumerable<SchemaTarget> targets, int productMajor, Func<string, SchemaState> read, Action<string> @unchecked)
        {
            // Grouped by the connection string as the driver normalizes it, so a core string spelled twice is one database, in the order the process names them.
            List<KeyValuePair<string, List<SchemaTarget>>> databases = new List<KeyValuePair<string, List<SchemaTarget>>>();
            foreach (SchemaTarget target in targets.Where(t => !string.IsNullOrWhiteSpace(t.ConnectionString)))
            {
                string key;
                try
                {
                    key = new MySqlConnectionStringBuilder(target.ConnectionString).ConnectionString;
                }
                catch (Exception e)
                {
                    // Not a connection string: the process's own settings check says so (or the data layer fails as it always did).
                    @unchecked(e.GetType().Name);
                    continue;
                }

                KeyValuePair<string, List<SchemaTarget>> existing = databases.FirstOrDefault(d => d.Key == key);
                if (existing.Value == null)
                {
                    existing = new KeyValuePair<string, List<SchemaTarget>>(key, new List<SchemaTarget>());
                    databases.Add(existing);
                }

                existing.Value.Add(target);
            }

            foreach (KeyValuePair<string, List<SchemaTarget>> database in databases)
            {
                SchemaState state;
                try
                {
                    state = read(database.Value[0].ConnectionString);
                }
                catch (Exception e)
                {
                    @unchecked(e.GetType().Name);
                    continue;
                }

                // One need per series: the highest asked for.
                foreach (IGrouping<string, SchemaTarget> series in database.Value.GroupBy(t => t.Series))
                {
                    string refusal = Refusal(state, series.Key, series.Max(t => t.Needed), productMajor);
                    if (refusal != null)
                        return refusal;
                }
            }

            return null;
        }

        /// <summary>
        /// The start-up check of a process: reads each database once and returns false, after one <c>Fatal</c> log line, when the process must not start (it then exits
        /// with <see cref="ExitCode"/>). A database that cannot be read is one warning and not a refusal (see the class). <paramref name="tag"/> is the log tag of the process.
        /// </summary>
        public static bool Passes(string tag, IEnumerable<SchemaTarget> targets)
        {
            return Passes(tag, targets, Halcyon.VersionInfo.MajorInterfaceVersion, Read);
        }

        /// <param name="productMajor">The process's own major.</param>
        /// <param name="read">How a database is read: <see cref="Read"/>, or a test's stand-in.</param>
        public static bool Passes(string tag, IEnumerable<SchemaTarget> targets, int productMajor, Func<string, SchemaState> read)
        {
            string refusal = Refusal(targets, productMajor, read,
                type => m_log.WarnFormat("[{0}]: The database schema could not be checked ({1}); starting as it would without the check.", tag, type));
            if (refusal == null)
                return true;

            m_log.Fatal("[" + tag + "]: " + refusal);
            return false;
        }
    }
}
