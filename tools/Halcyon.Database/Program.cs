using System;
using System.IO;
using MySqlConnector;

namespace Halcyon.Database
{
    public static class Program
    {
        public static int Main(string[] args)
        {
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
                connection = SchemaInstaller.Connect(options.Host, options.Port, options.User, options.Password);
            }
            catch (MySqlException e)
            {
                error.WriteLine("Unable to connect to the database: {0}", e.Message);
                return 1;
            }

            using (connection)
            {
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
                connection = SchemaInstaller.Connect(options.Host, options.Port, options.User, options.Password);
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

                foreach (SchemaKind kind in new[] { SchemaKind.Core, SchemaKind.Region })
                {
                    if ((kind == SchemaKind.Core && !core) || (kind == SchemaKind.Region && !region))
                        continue;

                    try
                    {
                        System.Collections.Generic.List<UpgradeScript> applied = SchemaUpgrader.Apply(connection, schema, kind);
                        foreach (UpgradeScript script in applied)
                            output.WriteLine("Applied {0} upgrade {1}: {2}.", script.Series, script.Version, script.Name);
                        if (applied.Count == 0)
                            output.WriteLine("The {0} schema in '{1}' is up to date.", Schemas.SeriesName(kind), schema);
                    }
                    catch (Exception e)
                    {
                        error.WriteLine("Unable to upgrade the {0} schema: {1}{2}", Schemas.SeriesName(kind), e.Message, UpgradeHint(e));
                        return 1;
                    }
                }
            }

            return 0;
        }

        private const string DuplicateEntryHint =
            "\nTwo stored names are equal under the new collation (utf8mb4_unicode_520_ci ignores case, accents, the sharp s against ss, kana type, full-width forms and more) " +
            "and share a key, so MySQL refused to rebuild that table; the table is unchanged and the upgrade is not recorded. The key in the message names the table. " +
            "Only two keys can collide. List the colliding rows with the query for the table named, then rename one of each pair and run the upgrade again; the tables before it are already converted:\n" +
            "  botappearance (a bot outfit name, per owner):\n" +
            "    SELECT Owner, GROUP_CONCAT(OutfitName SEPARATOR ' | ') AS names FROM botappearance\n" +
            "      GROUP BY Owner, CONVERT(OutfitName USING utf8mb4) COLLATE utf8mb4_unicode_520_ci HAVING COUNT(*) > 1;\n" +
            "  osgroup (a group name, which is unique with its id only in a hand-made database):\n" +
            "    SELECT GroupID, GROUP_CONCAT(Name SEPARATOR ' | ') AS names FROM osgroup\n" +
            "      GROUP BY GroupID, CONVERT(Name USING utf8mb4) COLLATE utf8mb4_unicode_520_ci HAVING COUNT(*) > 1;\n" +
            "  Then rename one: UPDATE botappearance SET OutfitName = 'a new name' WHERE Owner = '...' AND OutfitName = '...'; (docs/database.md, Character sets)";

        /// <summary>The account that runs Halcyon has no right to change tables, by design (docs/database.md); an upgrade needs one that has.</summary>
        public static string UpgradeHint(Exception e)
        {
            MySqlException mysql = e as MySqlException ?? e.InnerException as MySqlException;
            if (mysql != null && (mysql.ErrorCode == MySqlErrorCode.TableAccessDenied || mysql.ErrorCode == MySqlErrorCode.DatabaseAccessDenied))
                return "\nUpgrade the database with an administrative account such as root; the limited account is for running Halcyon (see docs/database.md).";
            if (mysql != null && mysql.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
                return DuplicateEntryHint;
            return string.Empty;
        }
    }
}
