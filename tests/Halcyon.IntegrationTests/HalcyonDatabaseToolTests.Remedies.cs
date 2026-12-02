using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Database;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// What the upgrade tool tells the operator when it stops, and that following it does no harm (final review of brief 42, findings 1, 2, 6).
    /// </summary>
    public partial class HalcyonDatabaseToolTests
    {
        private List<string> BotAttachmentNames(string schema, string owner, string outfit)
        {
            return Query("SELECT name FROM " + schema + ".botattachments WHERE UUID = '" + owner + "' AND outfitName = '" + outfit + "' ORDER BY name");
        }

        [Test]
        public void FollowingTheDuplicateOutfitAdviceKeepsEachOutfitsOwnAttachments()
        {
            // The advice used to rename the outfit in botappearance only: the renamed outfit then had no attachments, and the surviving one
            // loaded both (an outfit's attachments are found by owner and outfit name, which the new collation no longer tells apart).
            string schema = "tool_u8_outfit_advice";
            LoadFrozen(SchemaKind.Core, schema);
            ExecuteLoose("INSERT INTO botappearance (Owner, OutfitName) VALUES ('o1', 'Strasse'), ('o1', 'Stra\u00dfe')", schema);
            ExecuteLoose("INSERT INTO botattachments (UUID, outfitName, attachpoint, item, asset, name) VALUES " +
                "('o1', 'Strasse', 1, 'i1', 'a1', 'hat-of-ss'), ('o1', 'Stra\u00dfe', 1, 'i2', 'a2', 'hat-of-sharp-s')", schema);

            var stopped = RunTool(UpgradeArguments("core", schema));

            Assert.That(stopped.ExitCode, Is.Not.EqualTo(0), stopped.Output);
            Assert.That(stopped.Output, Does.Contain("Duplicate entry").And.Contain("botappearance.PRIMARY"));
            Assert.That(stopped.Output, Does.Contain("START TRANSACTION").And.Contain("UPDATE botattachments SET outfitName").And.Contain("UPDATE botappearance SET OutfitName").And.Contain("COMMIT"));

            // What the advice says, with the names filled in: both tables, one transaction, before the upgrade runs again.
            using (MySqlConnection connection = new MySqlConnection(ConnectionString(schema)))
            {
                connection.Open();
                new MySqlCommand("SET SESSION sql_mode = ''", connection).ExecuteNonQuery();
                using (MySqlTransaction transaction = connection.BeginTransaction())
                {
                    foreach (string sql in new[]
                    {
                        "UPDATE botattachments SET outfitName = 'Strasse sharp' WHERE UUID = 'o1' AND outfitName = 'Stra\u00dfe'",
                        "UPDATE botappearance SET OutfitName = 'Strasse sharp' WHERE Owner = 'o1' AND OutfitName = 'Stra\u00dfe'",
                    })
                    {
                        using (MySqlCommand command = new MySqlCommand(sql, connection, transaction))
                            Assert.That(command.ExecuteNonQuery(), Is.EqualTo(1));
                    }
                    transaction.Commit();
                }
            }

            var done = RunTool(UpgradeArguments("core", schema));

            Assert.That(done.ExitCode, Is.EqualTo(0), done.Output);
            AssertAllTextIsUtf8mb4(schema, "core");
            Assert.That(BotAttachmentNames(schema, "o1", "Strasse"), Is.EqualTo(new[] { "hat-of-ss" }), "the surviving outfit does not gain the other's attachments");
            Assert.That(BotAttachmentNames(schema, "o1", "Strasse sharp"), Is.EqualTo(new[] { "hat-of-sharp-s" }), "the renamed outfit keeps its own");
        }

        [Test]
        public void TheDuplicateAdviceShowsHowManyAttachmentsEachCollidingNameHasAndItsQueryRuns()
        {
            string schema = "tool_u8_outfit_query";
            LoadFrozen(SchemaKind.Core, schema);
            ExecuteLoose("INSERT INTO botappearance (Owner, OutfitName) VALUES ('o1', 'Strasse'), ('o1', 'Stra\u00dfe'), ('o2', 'Other')", schema);
            ExecuteLoose("INSERT INTO botattachments (UUID, outfitName, attachpoint, item, asset, name) VALUES ('o1', 'Strasse', 1, 'i1', 'a1', 'hat-of-ss')", schema);

            // The query the tool prints, run as printed.
            var result = RunTool(UpgradeArguments("core", schema));
            string output = result.Output;
            int start = output.IndexOf("SELECT a.Owner", StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0), output);
            int end = output.IndexOf(';', start);
            string query = output.Substring(start, end - start).Replace("\r", " ").Replace("\n", " ");

            List<string> rows = new List<string>();
            using (MySqlConnection connection = new MySqlConnection(ConnectionString(schema) + "GuidFormat=None;"))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(query, connection))
                using (MySqlDataReader reader = command.ExecuteReader())
                {
                    while (reader.Read())
                        rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => Convert.ToString(reader.GetValue(i)))));
                }
            }

            Assert.That(rows, Is.EquivalentTo(new[] { "o1|Strasse|1", "o1|Stra\u00dfe|0" }), "only the colliding pair, each with its attachment count");
        }

        [Test]
        public void ALegacyCompactTableFailsWithAHintThatWorks()
        {
            // A database made by MySQL 5.5 or 5.6 and carried forward keeps COMPACT tables, whose keys are limited to 767 bytes.
            string schema = "tool_u8_compact";
            LoadFrozen(SchemaKind.Core, schema);
            foreach (string table in new[] { "botappearance", "botattachments", "osgroup" })
                Execute("ALTER TABLE " + table + " ROW_FORMAT=COMPACT", schema);

            var stopped = RunTool(UpgradeArguments("core", schema));

            Assert.That(stopped.ExitCode, Is.Not.EqualTo(0), stopped.Output);
            Assert.That(stopped.Output, Does.Contain("key was too long"));
            Assert.That(stopped.Output, Does.Contain("ALTER TABLE botappearance ROW_FORMAT=DYNAMIC").And.Contain("ALTER TABLE botattachments ROW_FORMAT=DYNAMIC").And.Contain("ALTER TABLE osgroup ROW_FORMAT=DYNAMIC"));
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM " + schema + ".schema_version WHERE series <> 'major' ORDER BY version"), Is.EqualTo(new[] { "core 1", "core 2", "core 3", "core 4" }));

            foreach (string table in new[] { "botappearance", "botattachments", "osgroup" })
                Execute("ALTER TABLE " + table + " ROW_FORMAT=DYNAMIC", schema);
            var done = RunTool(UpgradeArguments("core", schema));

            Assert.That(done.ExitCode, Is.EqualTo(0), done.Output);
            AssertAllTextIsUtf8mb4(schema, "core");
        }

        [Test]
        public void AMissingTableGetsAHintThatTheDatabaseIsNotMadeFromTheDump()
        {
            string schema = "tool_u8_hint_missing";
            LoadFrozen(SchemaKind.Core, schema);
            Execute("DROP TABLE usernotes", schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.Output, Does.Contain("not made from").And.Contain("hc-database --init"));
        }

        [Test]
        public void ARunByHandUnderNoBackslashEscapesStopsAtTheGuardAndChangesNothing()
        {
            // QUOTE() restates a default with backslash escapes, so under NO_BACKSLASH_ESCAPES a default that holds a backslash would be doubled.
            string schema = "tool_u8_nobackslash";
            LoadFrozen(SchemaKind.Core, schema);
            string script = System.IO.File.ReadAllText(System.IO.Path.Combine(HalcyonDatabase.RepositoryRoot, "database", "upgrades", "core", "0005-utf8mb4-resident-text.sql"));
            string[] before = ServerShape(schema);

            using (MySqlConnection connection = new MySqlConnection(ConnectionString(schema)))
            {
                connection.Open();
                new MySqlCommand("SET SESSION sql_mode = 'NO_BACKSLASH_ESCAPES'", connection).ExecuteNonQuery();
                MySqlException refused = Assert.Throws<MySqlException>(() =>
                {
                    foreach (string statement in SqlScript.Split(script))
                        new MySqlCommand(statement, connection).ExecuteNonQuery();
                });
                Assert.That(refused.Number, Is.EqualTo(1146));
                Assert.That(refused.Message, Does.Contain("NO_BACKSLASH_ESCAPES"));
            }

            Assert.That(ServerShape(schema), Is.EqualTo(before));
        }
    }
}
