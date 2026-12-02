using System;
using System.IO;
using System.Linq;
using MySqlConnector;

namespace Halcyon.Database
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            Halcyon.Framework.ConsoleText.UseUtf8();
            return Run(args, Console.Out, Console.Error);
        }

        /// <summary>
        /// Runs the tool. Returns 0 on success and 1 for anything that went wrong, as hc-database.exe did.
        /// </summary>
        public static int Run(string[] args, TextWriter output, TextWriter error)
        {
            CommandLineOptions options = CommandLineOptions.Parse(args);

            if (options.Help)
            {
                CommandLineOptions.WriteUsage(output);
                return 0;
            }

            if (options.Errors.Count > 0)
            {
                foreach (string problem in options.Errors)
                    error.WriteLine(problem);
                CommandLineOptions.WriteUsage(output);
                return 1;
            }

            if (options.Operation == DatabaseOperation.None)
            {
                CommandLineOptions.WriteUsage(output);
                return 1;
            }

            if (options.Operation == DatabaseOperation.Upgrade)
                return Upgrade(options, output, error);

            if (options.Operation == DatabaseOperation.Access)
                return AccessCommands.Run(options, output, error);

            return Init(options, output, error);
        }

        /// <summary>
        /// With binary logging on (MySQL 8's default) only SUPER may create the core schema's trigger, so a limited
        /// account that owns the database cannot initialize it; the usual way is an administrator for this step.
        /// </summary>
        private static string Hint(Exception e)
        {
            MySqlException mysql = e as MySqlException ?? e.InnerException as MySqlException;
            if (mysql != null && mysql.ErrorCode == MySqlErrorCode.BinLogCreateRoutineNeedSuper)
                return "\nInitialize the database with an administrative account such as root; the limited account is for running Halcyon (see docs/database.md).";
            return string.Empty;
        }

        private static int Init(CommandLineOptions options, TextWriter output, TextWriter error)
        {
            if (string.IsNullOrEmpty(options.Type))
            {
                CommandLineOptions.WriteUsage(output);
                return 1;
            }

            if (options.Type != "core" && options.Type != "rdb" && options.Type != "both")
            {
                error.WriteLine("Unknown database type: " + options.Type);
                return 1;
            }

            bool core = options.Type == "core" || options.Type == "both";
            bool region = options.Type == "rdb" || options.Type == "both";

            // Both in one schema is what "both" has always meant; its default name is the core one.
            string schema = options.Schema;
            if (string.IsNullOrEmpty(schema))
                schema = core ? Schemas.CoreDefaultName : Schemas.RegionDefaultName;

            if (string.IsNullOrEmpty(options.Host) || string.IsNullOrEmpty(options.User))
            {
                CommandLineOptions.WriteUsage(output);
                return 1;
            }

            MySqlConnection connection;
            try
            {
                connection = SchemaInstaller.Connect(options.Host, options.Port, options.User, options.Password, options.SslMode);
            }
            catch (MySqlException e)
            {
                error.WriteLine("Unable to connect to the database: {0}", e.Message);
                return 1;
            }

            using (connection)
            {
                // MariaDB is not supported, for --init as for --upgrade (a grid started on it could never be upgraded): nothing is created.
                try
                {
                    ServerSupport.Require(connection);
                }
                catch (InvalidOperationException e)
                {
                    error.WriteLine("Unable to initialize the database: {0}", e.Message);
                    return 1;
                }

                // The dumps drop some tables before creating them and fail on others that exist, so loading them into
                // a database that is in use would destroy part of it and then stop. hc-database.exe did exactly that.
                // Only an empty schema is initialized; drop the database first to start again.
                long existing;
                try
                {
                    existing = SchemaInstaller.CountTables(connection, schema);
                }
                catch (MySqlException e)
                {
                    error.WriteLine("Unable to inspect the database: {0}", e.Message);
                    return 1;
                }

                if (existing > 0 && options.IfEmpty && options.UpgradeExisting)
                {
                    output.WriteLine("The database '{0}' already has {1} tables: upgrading it.", schema, existing);
                    return Upgrade(options, output, error);
                }

                if (existing > 0 && options.IfEmpty)
                {
                    output.WriteLine("The database '{0}' already has {1} tables: left as it is.", schema, existing);
                    return 0;
                }

                if (existing > 0)
                {
                    error.WriteLine(
                        "The database '{0}' already has {1} tables. Initializing it would drop and recreate some of them " +
                        "and lose what they hold. Only an empty database is initialized: drop it first if you mean to start again.",
                        schema, existing);
                    return 1;
                }

                try
                {
                    SchemaInstaller.CreateSchema(connection, schema);
                }
                catch (MySqlException e)
                {
                    error.WriteLine("Unable to create database schema: {0}", e.Message);
                    return 1;
                }

                if (core)
                {
                    try
                    {
                        SchemaInstaller.Load(connection, schema, SchemaKind.Core);
                        output.WriteLine("Loaded the core schema into '{0}'.", schema);
                    }
                    catch (Exception e)
                    {
                        error.WriteLine("Unable to load CORE schema: {0}{1}", e.Message, Hint(e));
                        return 1;
                    }
                }

                if (region)
                {
                    try
                    {
                        SchemaInstaller.Load(connection, schema, SchemaKind.Region);
                        output.WriteLine("Loaded the region schema into '{0}'.", schema);
                    }
                    catch (Exception e)
                    {
                        error.WriteLine("Unable to load RDB schema: {0}{1}", e.Message, Hint(e));
                        return 1;
                    }
                }

                // Whose database this is, for a process of a newer major and for a tool of an older one (ADR 0047 point 8). The dumps create schema_version.
                try
                {
                    SchemaUpgrader.RecordMajor(connection);
                }
                catch (MySqlException e)
                {
                    error.WriteLine("Unable to record the version of the database: {0}", e.Message);
                    return 1;
                }
            }

            return 0;
        }

        private static int Upgrade(CommandLineOptions options, TextWriter output, TextWriter error)
        {
            if (string.IsNullOrEmpty(options.Type))
            {
                CommandLineOptions.WriteUsage(output);
                return 1;
            }

            if (options.Type != "core" && options.Type != "rdb" && options.Type != "both")
            {
                error.WriteLine("Unknown database type: " + options.Type);
                return 1;
            }

            bool core = options.Type == "core" || options.Type == "both";
            bool region = options.Type == "rdb" || options.Type == "both";

            string schema = options.Schema;
            if (string.IsNullOrEmpty(schema))
                schema = core ? Schemas.CoreDefaultName : Schemas.RegionDefaultName;

            if (string.IsNullOrEmpty(options.Host) || string.IsNullOrEmpty(options.User))
            {
                CommandLineOptions.WriteUsage(output);
                return 1;
            }

            MySqlConnection connection;
            try
            {
                connection = SchemaInstaller.Connect(options.Host, options.Port, options.User, options.Password, options.SslMode);
            }
            catch (MySqlException e)
            {
                error.WriteLine("Unable to connect to the database: {0}", e.Message);
                return 1;
            }

            using (connection)
            {
                // Only a database that exists is upgraded: an empty one is for --init, which loads the current dump.
                try
                {
                    if (SchemaInstaller.CountTables(connection, schema) == 0)
                    {
                        error.WriteLine("The database '{0}' has no tables. Create it with --init; --upgrade is for a database made by an older version.", schema);
                        return 1;
                    }
                }
                catch (MySqlException e)
                {
                    error.WriteLine("Unable to inspect the database: {0}", e.Message);
                    return 1;
                }

                // Before any script runs: tables that are there under another letter case are named and nothing is applied (a Windows dump on a case-sensitive server).
                try
                {
                    string caseProblem = TableNameCase.Check(connection, schema, new[] { SchemaKind.Core, SchemaKind.Region }.Where(k => k == SchemaKind.Core ? core : region));
                    if (caseProblem != null)
                    {
                        error.WriteLine(caseProblem);
                        return 1;
                    }
                }
                catch (MySqlException e)
                {
                    error.WriteLine("Unable to inspect the database: {0}", e.Message);
                    return 1;
                }

                foreach (SchemaKind kind in new[] { SchemaKind.Core, SchemaKind.Region })
                {
                    if ((kind == SchemaKind.Core && !core) || (kind == SchemaKind.Region && !region))
                        continue;

                    try
                    {
                        System.Collections.Generic.List<UpgradeScript> applied = SchemaUpgrader.Apply(connection, schema, kind);
                        foreach (UpgradeScript script in applied)
                            output.WriteLine("Applied {0} upgrade {1}: {2}.", script.Series, script.Version, script.Name);
                        // After the economy part of core 21 (it back-fills the balance rows): say which cached totals disagree with their transactions. Changes nothing.
                        if (kind == SchemaKind.Core && applied.Any(s => s.Version == EconomyAudit.AfterCoreUpgrade))
                            EconomyAudit.Run(connection, output);
                        if (applied.Count == 0)
                            output.WriteLine("The {0} schema in '{1}' is up to date.", Schemas.SeriesName(kind), schema);
                    }
                    catch (Exception e)
                    {
                        error.WriteLine("Unable to upgrade the {0} schema: {1}{2}", Schemas.SeriesName(kind), e.Message, UpgradeHint(e, TryTableNames(connection, schema)));
                        return 1;
                    }
                }
            }

            return 0;
        }

        /// <summary>The schema's table names for the hint, or null when they cannot be read (the failure that is being explained may have taken the connection with it).</summary>
        private static System.Collections.Generic.IReadOnlyList<string> TryTableNames(MySqlConnection connection, string schema)
        {
            try
            {
                return TableNameCase.TableNames(connection, schema);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private const string DuplicateIntro =
            "\nTwo stored names are equal under the new collation (utf8mb4_unicode_520_ci ignores case, accents, the sharp s against ss, kana type, full-width forms and more) " +
            "and share a key, so MySQL refused to rebuild that table; the table is unchanged and the upgrade is not recorded (the tables before it are already converted). ";

        private const string OutfitDuplicateHint = DuplicateIntro +
            "Find the colliding outfits (the query also shows how many attachments each has):\n" +
            "    SELECT a.Owner, a.OutfitName,\n" +
            "           (SELECT COUNT(*) FROM botattachments t WHERE t.UUID = a.Owner AND t.outfitName = a.OutfitName) AS attachments\n" +
            "      FROM botappearance a\n" +
            "     WHERE EXISTS (SELECT 1 FROM botappearance b WHERE b.Owner = a.Owner AND b.OutfitName <> a.OutfitName\n" +
            "                    AND CONVERT(b.OutfitName USING utf8mb4) COLLATE utf8mb4_unicode_520_ci = CONVERT(a.OutfitName USING utf8mb4) COLLATE utf8mb4_unicode_520_ci)\n" +
            "     ORDER BY a.Owner, a.OutfitName;\n" +
            "Then rename one outfit of each pair in BOTH tables, in one transaction (an outfit's attachments are found by owner and outfit name, so renaming only botappearance would " +
            "leave the renamed outfit without them and give them to the other), and do it before running the upgrade again: afterwards the two names can no longer be told apart:\n" +
            "    START TRANSACTION;\n" +
            "    UPDATE botattachments SET outfitName = 'a new name' WHERE UUID = 'the owner' AND outfitName = 'the old name';\n" +
            "    UPDATE botappearance SET OutfitName = 'a new name' WHERE Owner = 'the owner' AND OutfitName = 'the old name';\n" +
            "    COMMIT;\n" +
            "Run the upgrade again (docs/database.md, Character sets).";

        private const string GroupDuplicateHint = DuplicateIntro +
            "Find the colliding rows (only a hand-made database can have two groups of one id):\n" +
            "    SELECT GroupID, GROUP_CONCAT(Name SEPARATOR ' | ') AS names FROM osgroup\n" +
            "     GROUP BY GroupID, CONVERT(Name USING utf8mb4) COLLATE utf8mb4_unicode_520_ci HAVING COUNT(*) > 1;\n" +
            "Then rename one of each pair, before running the upgrade again:\n" +
            "    UPDATE osgroup SET Name = 'a new name' WHERE GroupID = 'the group id' AND Name = 'the old name';\n" +
            "Run the upgrade again (docs/database.md, Character sets).";

        private const string AccountDuplicateHint = DuplicateIntro +
            "The key is users.usernames, the account's first and last name together: two accounts whose names differ only by what the collation ignores cannot both keep them (a database that was latin1, " +
            "made by the website toolkit, can hold such a pair). Find them:\n" +
            "    SELECT a.UUID, a.username, a.lastname FROM users a\n" +
            "     WHERE EXISTS (SELECT 1 FROM users b WHERE b.UUID <> a.UUID\n" +
            "                    AND CONVERT(b.username USING utf8mb4) COLLATE utf8mb4_unicode_520_ci = CONVERT(a.username USING utf8mb4) COLLATE utf8mb4_unicode_520_ci\n" +
            "                    AND CONVERT(b.lastname USING utf8mb4) COLLATE utf8mb4_unicode_520_ci = CONVERT(a.lastname USING utf8mb4) COLLATE utf8mb4_unicode_520_ci)\n" +
            "     ORDER BY a.username, a.lastname;\n" +
            "Then give one account of each pair another name (an account is identified by its UUID everywhere, the name is only what the person logs in with: tell them), " +
            "before running the upgrade again:\n" +
            "    UPDATE users SET username = 'a new first name' WHERE UUID = 'the account id';\n" +
            "Run the upgrade again: it finishes the tables that remain (docs/database.md, Character sets).";

        private static string RegionDuplicateHint(string key)
        {
            return DuplicateIntro +
                "The key is " + key + " on the grid server's copy of the regions: two region names are equal under the new collation (a stock database has no unique key over the name, so this is a hand-made one). Find them:\n" +
                "    SELECT GROUP_CONCAT(uuid SEPARATOR ' | ') AS regions, GROUP_CONCAT(regionName SEPARATOR ' | ') AS names FROM regions\n" +
                "     GROUP BY CONVERT(regionName USING utf8mb4) COLLATE utf8mb4_unicode_520_ci HAVING COUNT(*) > 1;\n" +
                "Then rename one row of each pair (or delete the row of a region that no longer exists), before running the upgrade again:\n" +
                "    UPDATE regions SET regionName = 'a new name' WHERE uuid = 'the region id';\n" +
                "Run the upgrade again: it finishes the tables that remain (docs/database.md, Character sets).";
        }

        private const string KeyTooLongHint =
            "\nA table has a legacy row format (COMPACT or REDUNDANT, from a database made by MySQL 5.5 or 5.6 and carried forward in place), whose keys are limited to 767 bytes; the " +
            "keys over the converted name columns need more. The table is unchanged and the upgrade is not recorded. Change the three tables' row format, then run the upgrade again:\n" +
            "    ALTER TABLE botappearance ROW_FORMAT=DYNAMIC;\n" +
            "    ALTER TABLE botattachments ROW_FORMAT=DYNAMIC;\n" +
            "    ALTER TABLE osgroup ROW_FORMAT=DYNAMIC;\n" +
            "(docs/database.md, Character sets)";

        private const string NotMadeFromTheDumpHint =
            "\nThis database was not made from the current dump or an upgrade of it: a table or column the upgrade expects is missing (the message names it). " +
            "Nothing was recorded for this script. Restore what is missing, or if this is not a Halcyon database use hc-database --init on an empty one.";

        private static readonly string LockWaitHint =
            "\nThe upgrade waited " + SchemaUpgrader.LockWaitTimeoutSeconds + " seconds for a lock on a table the script changes and gave up, so that it does not hold every other statement of a running grid behind it: " +
            "another session has the table open (a long transaction, a running query, or a process of the grid that is still working on it). The script is not recorded, and every script is safe to run again: " +
            "wait for that session to end, or end it, and run the upgrade again.";

        private static string Key(MySqlException e)
        {
            int start = e.Message.LastIndexOf("for key '", StringComparison.Ordinal);
            if (start < 0)
                return null;
            start += "for key '".Length;
            int end = e.Message.IndexOf('\'', start);
            return end < 0 ? null : e.Message.Substring(start, end - start);
        }

        /// <summary>The account that runs Halcyon has no right to change tables, by design (docs/database.md); an upgrade needs one that has.</summary>
        public static string UpgradeHint(Exception e)
        {
            return UpgradeHint(e, null);
        }

        /// <summary>
        /// The hint for a failed upgrade. <paramref name="schemaTables"/> are the names of the tables the schema holds when they could be read (null when not): a missing
        /// table that the schema holds under another letter case then says so.
        /// </summary>
        public static string UpgradeHint(Exception e, System.Collections.Generic.IEnumerable<string> schemaTables)
        {
            MySqlException mysql = e as MySqlException ?? e.InnerException as MySqlException;
            if (mysql == null)
                return string.Empty;

            if (mysql.ErrorCode == MySqlErrorCode.TableAccessDenied || mysql.ErrorCode == MySqlErrorCode.DatabaseAccessDenied)
                return "\nUpgrade the database with an administrative account such as root; the limited account is for running Halcyon (see docs/database.md).";

            if (mysql.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
            {
                // Only the unique keys over converted columns (core upgrades 5 and 19); any other duplicate (a later script's) is not this advice.
                string key = Key(mysql);
                if (string.Equals(key, "botappearance.PRIMARY", StringComparison.OrdinalIgnoreCase))
                    return OutfitDuplicateHint;
                if (string.Equals(key, "osgroup.PRIMARY", StringComparison.OrdinalIgnoreCase))
                    return GroupDuplicateHint;
                if (string.Equals(key, "users.usernames", StringComparison.OrdinalIgnoreCase))
                    return AccountDuplicateHint;
                if (key != null && key.StartsWith("regions.", StringComparison.OrdinalIgnoreCase) && !key.EndsWith(".PRIMARY", StringComparison.OrdinalIgnoreCase))
                    return RegionDuplicateHint(key);
                return string.Empty;
            }

            if ((int)mysql.ErrorCode == 1071)
                return KeyTooLongHint;

            if ((int)mysql.ErrorCode == 1146)
            {
                string twin = TableNameCase.HintSentence(TableNameCase.MissingTable(mysql.Message), schemaTables);
                return twin == null ? NotMadeFromTheDumpHint : NotMadeFromTheDumpHint + "\n" + twin;
            }

            if ((int)mysql.ErrorCode == 1054)
                return NotMadeFromTheDumpHint;

            if (mysql.ErrorCode == MySqlErrorCode.LockWaitTimeout)
                return LockWaitHint;

            return string.Empty;
        }
    }
}
