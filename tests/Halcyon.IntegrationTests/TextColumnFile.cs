using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.Database;
using MySqlConnector;

namespace Halcyon.IntegrationTests
{
    /// <summary>One row of TextColumns.tsv: a character column of one of the two schemas and what it holds.</summary>
    public sealed class TextColumn
    {
        public string Schema, Table, Column, Class;
        public bool Toolkit;

        public bool IsText { get { return Class == "text"; } }

        /// <summary>An identifier kept as utf8mb3 (the original ones, never converted).</summary>
        public bool IsIdentifier { get { return Class == "id" || Class == "id-unicode"; } }

        /// <summary>An identifier in a column the offline message service added (core upgrade 6): utf8mb4 with the unicode 520 collation from the start.</summary>
        public bool IsFourByteIdentifier { get { return Class == "id-mb4"; } }

        /// <summary>A name a person reads that is also looked up and kept unique like an identifier (core upgrade 19, brief 62): utf8mb4 with the unicode 520 collation.</summary>
        public bool IsName { get { return Class == "name-mb4"; } }

        public override string ToString()
        {
            return Schema + "." + Table + "." + Column;
        }

        /// <summary>The database the shared fixture made for this column's schema.</summary>
        public string Database { get { return Schema == "core" ? HalcyonDatabase.CoreDatabase : HalcyonDatabase.RegionDatabase; } }
    }

    /// <summary>
    /// TextColumns.tsv (brief 42): every character column of both schemas, classified as a resident's text (utf8mb4 with
    /// utf8mb4_unicode_520_ci) or an identifier (utf8mb3, never converted). A later brief that adds a character column adds its
    /// row there in the same commit.
    /// </summary>
    public static class TextColumnFile
    {
        public static List<TextColumn> Load()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "TextColumns.tsv");

            return File.ReadAllLines(path)
                .Where(l => l.Length > 0 && l[0] != '#')
                .Select(l => l.Split('\t'))
                .Select(f => new TextColumn { Schema = f[0], Table = f[1], Column = f[2], Class = f[3], Toolkit = f[4] == "yes" })
                .ToList();
        }

        /// <summary>The name columns (account names, region names): utf8mb4 since core upgrade 19.</summary>
        public static IEnumerable<TextColumn> Names()
        {
            return Load().Where(c => c.IsName);
        }

        public static IEnumerable<TextColumn> Text(string schema = null)
        {
            return Load().Where(c => c.IsText && (schema == null || c.Schema == schema));
        }
    }

    /// <summary>
    /// The two schema dumps as they were before resident text became utf8mb4 (Fixtures/*-before-utf8mb4.sql, copies of the
    /// dumps at the commit before brief 42). The existing MakeAnOldDatabase builds an "old" database from the current dump less
    /// a few columns, which cannot stand for 49 columns going back, so these are loaded as they were: the core one records
    /// core upgrades 1 to 4 in schema_version (so it is "a database before core upgrade 5"), the region one has no version
    /// table (so it is "before rdb upgrade 1").
    /// </summary>
    public static class FrozenSchemas
    {
        /// <summary>Creates a new database on the shared server from the frozen dump and returns its name; drop it with <see cref="Drop"/>.</summary>
        public static string Create(SchemaKind kind)
        {
            string name = (kind == SchemaKind.Core ? "frozen_core_" : "frozen_rdb_") + Guid.NewGuid().ToString("N").Substring(0, 8);
            string file = kind == SchemaKind.Core ? "core-base-before-utf8mb4.sql" : "rdb-base-before-utf8mb4.sql";
            string sql = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file));

            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.ServerConnectionString + "AllowUserVariables=true;"))
            {
                connection.Open();
                Run(connection, "SET SESSION sql_mode = ''");
                Run(connection, "CREATE DATABASE `" + name + "`");
                connection.ChangeDatabase(name);
                foreach (string statement in SqlScript.Split(sql))
                    Run(connection, statement);
            }
            return name;
        }

        public static void Drop(string database)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.ServerConnectionString))
            {
                connection.Open();
                Run(connection, "DROP DATABASE IF EXISTS `" + database + "`");
            }
        }

        /// <summary>Runs one upgrade script of <paramref name="kind"/> on <paramref name="database"/>, as <c>hc-database --upgrade</c> runs it, without recording it in schema_version.</summary>
        public static void RunUpgrade(string database, SchemaKind kind, int version)
        {
            string sql = Halcyon.Database.SchemaUpgrader.Scripts(kind).Single(s => s.Version == version).Read();
            using (MySqlConnection connection = new MySqlConnection(ConnectionString(database)))
            {
                connection.Open();
                foreach (string statement in SqlScript.Split(sql))
                    Run(connection, statement);
            }
        }

        public static string ConnectionString(string database)
        {
            return HalcyonDatabase.ServerConnectionString + "Database=" + database + ";";
        }

        private static void Run(MySqlConnection connection, string sql)
        {
            using (MySqlCommand command = new MySqlCommand(sql, connection))
                command.ExecuteNonQuery();
        }
    }
}
