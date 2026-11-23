using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Halcyon.Database;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Databases that are not what the stock dump makes: a column that is gone, a column with a comment, and a database that
    /// descends from the website toolkit's own schema, whose tables are latin1 (review of brief 42, findings 4 and 7).
    /// </summary>
    public partial class HalcyonDatabaseToolTests
    {
        [Test]
        public void AListedColumnMissingFromAnExistingTableFailsTheUpgradeNamingItAndIsNotRecorded()
        {
            // The script used to skip a missing column and the upgrade was recorded as done.
            string schema = "tool_u8_nocolumn";
            LoadFrozen(SchemaKind.Core, schema);
            Execute("ALTER TABLE usernotes DROP COLUMN notes", schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.Not.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Upgrade core 5 failed").And.Contain("notes"));
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM " + schema + ".schema_version WHERE series <> 'major' ORDER BY version"), Is.EqualTo(new[] { "core 1", "core 2", "core 3", "core 4" }));
        }

        [Test]
        public void AHandMadeColumnCommentIsKept()
        {
            // MODIFY restates no comment, so the generated statement has to.
            string schema = "tool_u8_comment";
            LoadFrozen(SchemaKind.Core, schema);
            Execute("ALTER TABLE usernotes MODIFY COLUMN notes text NOT NULL COMMENT 'it''s the operator''s note'", schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(Query("SELECT CONCAT(character_set_name, '|', column_comment) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'usernotes' AND column_name = 'notes'"),
                Is.EqualTo(new[] { "utf8mb4|it's the operator's note" }));
        }

        // The tables the website toolkit's own schema makes latin1 (from a read of it): their stored bytes are latin1 (cp1252) bytes.
        private static readonly string[] s_latin1CoreTables =
        {
            "classifieds", "economy_transaction", "estate_settings", "events", "mutelist", "objects", "offlines", "osgroupnotice", "osrole", "parcelsales", "userpicks", "usernotes",
        };
        private static readonly string[] s_latin1RegionTables = { "prims", "primitems" };

        /// <summary>A frozen dump with some tables latin1, as a database that descends from the toolkit's own schema has them.</summary>
        private void LoadFrozenLatin1Origin(SchemaKind kind, string schema, string[] latin1Tables)
        {
            string file = kind == SchemaKind.Core ? "core-base-before-utf8mb4.sql" : "rdb-base-before-utf8mb4.sql";
            string sql = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file));
            StringBuilder changed = new StringBuilder();
            string table = null;
            foreach (string line in sql.Split('\n'))
            {
                Match m = Regex.Match(line, @"^CREATE TABLE `([^`]+)` \($");
                if (m.Success)
                    table = m.Groups[1].Value;
                string output = line;
                if (line.StartsWith(") ENGINE"))
                {
                    if (table != null && latin1Tables.Contains(table))
                        output = line.Replace("DEFAULT CHARSET=utf8", "DEFAULT CHARSET=latin1");
                    table = null;
                }
                changed.Append(output).Append('\n');
            }

            Execute("CREATE DATABASE `" + schema + "`");
            using (MySqlConnection connection = new MySqlConnection(ConnectionString(schema)))
            {
                connection.Open();
                new MySqlCommand("SET SESSION sql_mode = ''", connection).ExecuteNonQuery();
                foreach (string statement in SqlScript.Split(changed.ToString()))
                    new MySqlCommand(statement, connection).ExecuteNonQuery();
            }
        }

        /// <summary>Runs a statement in a session that says latin1, so that UNHEX(...) values are stored as the bytes they are.</summary>
        private void ExecuteInLatin1Session(string sql, string schema)
        {
            using (MySqlConnection connection = new MySqlConnection(ConnectionString(schema)))
            {
                connection.Open();
                new MySqlCommand("SET SESSION sql_mode = ''", connection).ExecuteNonQuery();
                new MySqlCommand("SET NAMES latin1", connection).ExecuteNonQuery();
                new MySqlCommand(sql, connection).ExecuteNonQuery();
            }
        }

        [Test]
        public void ALatin1OriginDatabaseHasItsTextRecodedAndNotKeptByteForByte()
        {
            // latin1 to utf8mb4 is a copy that re-encodes. Real latin1 bytes (0xE9 is e with an acute accent, 0x80 the euro sign in
            // MySQL's latin1) go in; the same characters come out, as different bytes.
            string schema = "tool_u8_latin1_core";
            LoadFrozenLatin1Origin(SchemaKind.Core, schema, s_latin1CoreTables);
            Assert.That(Query("SELECT table_collation FROM information_schema.tables WHERE table_schema = '" + schema + "' AND table_name = 'usernotes'"), Is.EqualTo(new[] { "latin1_swedish_ci" }));
            ExecuteInLatin1Session("INSERT INTO usernotes (useruuid, targetuuid, notes) VALUES ('u1', 't1', UNHEX('636166E92080'))", schema);
            Assert.That(Query("SELECT HEX(notes) FROM " + schema + ".usernotes"), Is.EqualTo(new[] { "636166E92080" }), "the premise: one byte per accented character");

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            AssertAllTextIsUtf8mb4(schema, "core");
            Assert.That(Query("SELECT HEX(notes) FROM " + schema + ".usernotes"), Is.EqualTo(new[] { "636166C3A920E282AC" }), "re-encoded, not byte for byte");
            Assert.That(Query("SELECT notes FROM " + schema + ".usernotes"), Is.EqualTo(new[] { "café €" }), "the same characters");
            Assert.That(Query("SELECT table_collation FROM information_schema.tables WHERE table_schema = '" + schema + "' AND table_name = 'usernotes'"), Is.EqualTo(new[] { "latin1_swedish_ci" }), "the table default is not changed");
            Assert.That(Query("SELECT CONCAT(character_set_name, '/', collation_name) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'usernotes' AND column_name = 'useruuid'"),
                Is.EqualTo(new[] { "latin1/latin1_swedish_ci" }), "an identifier column of a latin1 table stays latin1");
        }

        [Test]
        public void ALatin1OriginRegionDatabaseHasItsTextRecodedToo()
        {
            string schema = "tool_u8_latin1_rdb";
            LoadFrozenLatin1Origin(SchemaKind.Region, schema, s_latin1RegionTables);
            ExecuteInLatin1Session("INSERT INTO primitems (itemID, name, description) VALUES ('i1', UNHEX('4361E9'), UNHEX('E9'))", schema);

            var result = RunTool(UpgradeArguments("rdb", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(Query("SELECT HEX(name) FROM " + schema + ".primitems"), Is.EqualTo(new[] { "4361C3A9" }));
            Assert.That(Query("SELECT CONCAT(name, '|', description) FROM " + schema + ".primitems"), Is.EqualTo(new[] { "Caé|é" }));
        }
    }
}
