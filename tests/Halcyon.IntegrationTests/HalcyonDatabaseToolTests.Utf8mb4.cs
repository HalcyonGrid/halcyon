using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.Database;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Core upgrade 5 and region upgrade 1 (brief 42): resident text becomes utf8mb4. The databases they run on are the frozen
    /// dumps (Fixtures/*-before-utf8mb4.sql), loaded as they were, on the tool's own server with MySQL's default sql_mode.
    /// </summary>
    public partial class HalcyonDatabaseToolTests
    {
        private const string Sample = "café straße Ж";

        private string ConnectionString(string schema)
        {
            return string.Format("Server={0};Port={1};User ID=root;Password=halcyon-tool;Pooling=False;AllowUserVariables=true;Database={2};", m_container.Hostname, Port, schema);
        }

        /// <summary>Loads a frozen dump into a new database of this server, as hc-database --init does (sql_mode cleared for the session).</summary>
        private void LoadFrozen(SchemaKind kind, string schema)
        {
            string file = kind == SchemaKind.Core ? "core-base-before-utf8mb4.sql" : "rdb-base-before-utf8mb4.sql";
            string sql = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file));
            Execute("CREATE DATABASE `" + schema + "`");
            using (MySqlConnection connection = new MySqlConnection(ConnectionString(schema)))
            {
                connection.Open();
                new MySqlCommand("SET SESSION sql_mode = ''", connection).ExecuteNonQuery();
                foreach (string statement in SqlScript.Split(sql))
                    new MySqlCommand(statement, connection).ExecuteNonQuery();
            }
        }

        /// <summary>Runs a statement with the session's sql_mode cleared, as the dumps and the application do.</summary>
        private void ExecuteLoose(string sql, string schema)
        {
            using (MySqlConnection connection = new MySqlConnection(ConnectionString(schema)))
            {
                connection.Open();
                new MySqlCommand("SET SESSION sql_mode = ''", connection).ExecuteNonQuery();
                new MySqlCommand(sql, connection).ExecuteNonQuery();
            }
        }

        private static IEnumerable<IGrouping<string, TextColumn>> TextTables(string schema)
        {
            return TextColumnFile.Text(schema).GroupBy(c => c.Table, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>One row of sample text in every table that has resident text, in every one of its text columns.</summary>
        private void InsertSampleRows(string schema, string kind)
        {
            using (MySqlConnection connection = new MySqlConnection(ConnectionString(schema)))
            {
                connection.Open();
                new MySqlCommand("SET SESSION sql_mode = ''", connection).ExecuteNonQuery();
                foreach (var table in TextTables(kind))
                {
                    string columns = string.Join(", ", table.Select(c => "`" + c.Column + "`"));
                    string values = string.Join(", ", table.Select((c, i) => "@v" + i));
                    using (MySqlCommand command = new MySqlCommand("INSERT INTO `" + table.Key + "` (" + columns + ") VALUES (" + values + ")", connection))
                    {
                        for (int i = 0; i < table.Count(); i++)
                            command.Parameters.AddWithValue("@v" + i, Sample);
                        command.ExecuteNonQuery();
                    }
                }
            }
        }

        /// <summary>HEX of every resident-text column of every row, a line a row: the bytes a value is stored as.</summary>
        private List<string> Fingerprint(string schema, string kind)
        {
            List<string> lines = new List<string>();
            using (MySqlConnection connection = new MySqlConnection(ConnectionString(schema)))
            {
                connection.Open();
                foreach (var table in TextTables(kind).OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase))
                {
                    string hexes = string.Join(", '|', ", table.OrderBy(c => c.Column, StringComparer.Ordinal).Select(c => "HEX(`" + c.Column + "`)"));
                    using (MySqlCommand command = new MySqlCommand("SELECT CONCAT(" + hexes + ") FROM `" + table.Key + "` ORDER BY 1", connection))
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                            lines.Add(table.Key + ": " + reader.GetString(0));
                    }
                }
            }
            return lines;
        }

        /// <summary>The type, nullability, default and position of every resident-text column.</summary>
        private List<string> Shapes(string schema, string kind)
        {
            List<string> lines = new List<string>();
            using (MySqlConnection connection = new MySqlConnection(ConnectionString(schema)))
            {
                connection.Open();
                foreach (TextColumn column in TextColumnFile.Text(kind).OrderBy(c => c.Table, StringComparer.Ordinal).ThenBy(c => c.Column, StringComparer.Ordinal))
                {
                    using (MySqlCommand command = new MySqlCommand(
                        "SELECT CONCAT(column_type, ' ', is_nullable, ' ', IFNULL(column_default, '<none>'), ' #', ordinal_position, ' ', IFNULL(extra, ''), ' [', column_comment, ']') " +
                        "FROM information_schema.columns WHERE table_schema = @s AND table_name = @t AND column_name = @c", connection))
                    {
                        command.Parameters.AddWithValue("@s", schema);
                        command.Parameters.AddWithValue("@t", column.Table);
                        command.Parameters.AddWithValue("@c", column.Column);
                        lines.Add(column + " " + Convert.ToString(command.ExecuteScalar()));
                    }
                }
            }
            return lines;
        }

        private List<string> CharacterSets(string schema, string kind, Func<TextColumn, bool> which)
        {
            List<string> lines = new List<string>();
            // im_account_state and im_friend_presence are views the bridge's upgrades (core 10 and 12) make: it has no character set of its own and a database made before it has none. schema_version is the upgrader's own table: a region database made before region upgrade 1 has none until the tool makes it.
            foreach (TextColumn column in TextColumnFile.Load().Where(c => c.Schema == kind && c.Table != "schema_version" && c.Table != "im_account_state" && c.Table != "im_friend_presence" && which(c)).OrderBy(c => c.Table, StringComparer.Ordinal).ThenBy(c => c.Column, StringComparer.Ordinal))
            {
                lines.Add(column + " " + Query("SELECT CONCAT(character_set_name, '/', collation_name) FROM information_schema.columns WHERE table_schema = '" + schema +
                    "' AND table_name = '" + column.Table + "' AND column_name = '" + column.Column + "'").Single());
            }
            return lines;
        }

        private static readonly Func<TextColumn, bool> s_text = c => c.IsText;
        private static readonly Func<TextColumn, bool> s_identifiers = c => c.IsIdentifier;

        private void AssertAllTextIsUtf8mb4(string schema, string kind)
        {
            Assert.That(CharacterSets(schema, kind, s_text), Has.All.EndWith("utf8mb4/utf8mb4_unicode_520_ci"));
        }

        private string[] ServerShape(string schema)
        {
            return TablesAndTriggers(schema, string.Format("Server={0};Port={1};User ID=root;Password=halcyon-tool;", m_container.Hostname, Port));
        }

        [Test]
        public void TheCoreUpgradeConvertsThirtyNineColumnsAndChangesNoValueTypeDefaultOrIdentifier()
        {
            string schema = "tool_u8_core";
            LoadFrozen(SchemaKind.Core, schema);
            InsertSampleRows(schema, "core");
            Assert.That(CharacterSets(schema, "core", s_text), Has.All.EndWith("utf8mb3/utf8mb3_general_ci"), "the premise: the frozen dump is three-byte");
            List<string> bytesBefore = Fingerprint(schema, "core");
            List<string> shapesBefore = Shapes(schema, "core");
            // The tool applies every script the database has not had, so core upgrade 6 runs after 5 and widens offlines.fromAgentName from 36 to 64
            // characters: the one deliberate difference between the shapes before and after (brief 37). Everything else about the 39 is as before.
            int widened = TextColumnFile.Text("core").OrderBy(c => c.Table, StringComparer.Ordinal).ThenBy(c => c.Column, StringComparer.Ordinal)
                .Select(c => c.ToString()).ToList().IndexOf("core.offlines.fromAgentName");
            shapesBefore[widened] = shapesBefore[widened].Replace("varchar(36)", "varchar(64)");
            List<string> identifiersBefore = CharacterSets(schema, "core", s_identifiers);
            string[] tableDefaultsBefore = Query("SELECT CONCAT(table_name, ' ', table_collation) FROM information_schema.tables WHERE table_schema = '" + schema + "' AND table_type = 'BASE TABLE' ORDER BY 1").ToArray();
            Assert.That(bytesBefore, Has.Count.EqualTo(20), "a row in each of the 20 tables");

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied core upgrade 5: utf8mb4-resident-text"));
            AssertAllTextIsUtf8mb4(schema, "core");
            Assert.That(Fingerprint(schema, "core"), Is.EqualTo(bytesBefore), "every value has the same bytes");
            Assert.That(Shapes(schema, "core"), Is.EqualTo(shapesBefore), "type, nullability, default and position of all 39");
            Assert.That(CharacterSets(schema, "core", s_identifiers), Is.EqualTo(identifiersBefore), "no identifier column moved");
            // Core upgrades 6 (brief 37), 7 (brief 44) and 8 (brief 11) also run, and create offlinesenderrate, the three admin API access tables and region_definitions, which the frozen dump never had:
            // the tables that are not in the "before" list.
            Assert.That(Query("SELECT CONCAT(table_name, ' ', table_collation) FROM information_schema.tables WHERE table_schema = '" + schema + "' AND table_type = 'BASE TABLE' " +
                    "AND table_name NOT IN ('account_terms', 'account_two_factor', 'account_recovery_codes', 'account_remembered_computers', 'password_reset_codes', 'signup_applications', 'signup_invites', 'signup_invite_uses', 'offlinesenderrate', 'adminapi_account_scopes', 'adminapi_role_templates', 'adminapi_role_template_scopes', 'region_definitions', 'im_links', 'gridsettings', 'notecard_checked', 'notecard_embedded', 'display_names', 'friend_offers', 'group_bans', 'name_skeletons', 'reserved_name_patterns') ORDER BY 1"),
                Is.EqualTo(tableDefaultsBefore), "no table default moved");
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM " + schema + ".schema_version WHERE series <> 'major' ORDER BY version"), Is.EqualTo(s_bothUpgrades));

            var second = RunTool(UpgradeArguments("core", schema));
            Assert.That(second.Output, Does.Contain("up to date").And.Not.Contain("Applied"));
        }

        [Test]
        public void TheRegionUpgradeConvertsTenColumnsAndChangesNoValueTypeOrDefault()
        {
            string schema = "tool_u8_rdb";
            LoadFrozen(SchemaKind.Region, schema);
            InsertSampleRows(schema, "rdb");
            Assert.That(CharacterSets(schema, "rdb", s_text), Has.All.EndWith("utf8mb3/utf8mb3_general_ci"), "the premise");
            List<string> bytesBefore = Fingerprint(schema, "rdb");
            List<string> shapesBefore = Shapes(schema, "rdb");
            List<string> identifiersBefore = CharacterSets(schema, "rdb", s_identifiers);
            Assert.That(bytesBefore, Has.Count.EqualTo(4));

            var result = RunTool(UpgradeArguments("rdb", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied rdb upgrade 1: utf8mb4-resident-text"));
            AssertAllTextIsUtf8mb4(schema, "rdb");
            Assert.That(Fingerprint(schema, "rdb"), Is.EqualTo(bytesBefore));
            Assert.That(Shapes(schema, "rdb"), Is.EqualTo(shapesBefore));
            Assert.That(CharacterSets(schema, "rdb", s_identifiers), Is.EqualTo(identifiersBefore));
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM " + schema + ".schema_version WHERE series <> 'major' ORDER BY version"), Is.EqualTo(new[] { "rdb 1", "rdb 2", "rdb 3", "rdb 4", "rdb 5", "rdb 6", "rdb 7", "rdb 8" }));

            Assert.That(RunTool(UpgradeArguments("rdb", schema)).Output, Does.Contain("up to date"));
        }

        [Test]
        public void TheUpgradedDatabasesAreIdenticalToFreshOnesInColumnTypeCharacterSetCollationPositionNullabilityAndKey()
        {
            LoadFrozen(SchemaKind.Core, "tool_u8_core_same");
            Assert.That(RunTool(UpgradeArguments("core", "tool_u8_core_same")).ExitCode, Is.EqualTo(0));
            Assert.That(RunTool(InitArguments("core", "tool_u8_core_fresh")).ExitCode, Is.EqualTo(0));
            Assert.That(ServerShape("tool_u8_core_same"), Is.EqualTo(ServerShape("tool_u8_core_fresh")));

            LoadFrozen(SchemaKind.Region, "tool_u8_rdb_same");
            Assert.That(RunTool(UpgradeArguments("rdb", "tool_u8_rdb_same")).ExitCode, Is.EqualTo(0));
            Assert.That(RunTool(InitArguments("rdb", "tool_u8_rdb_fresh")).ExitCode, Is.EqualTo(0));
            Assert.That(ServerShape("tool_u8_rdb_same"), Is.EqualTo(ServerShape("tool_u8_rdb_fresh")));
        }

        [Test]
        public void InitThenUpgradeOfBothInOneSchemaRecordsTheCoreAndTheRegionSeries()
        {
            // H8: the region dump also creates schema_version, and both dumps may be loaded into one schema.
            var init = RunTool(InitArguments("both", "tool_u8_both"));
            Assert.That(init.ExitCode, Is.EqualTo(0), init.Output);
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM tool_u8_both.schema_version ORDER BY series, version"),
                Is.EqualTo(new[] { "core 1", "core 2", "core 3", "core 4", "core 5", "core 6", "core 7", "core 8", "core 9", "core 10", "core 11", "core 12", "core 13", "core 14", "core 15", "core 16", "core 17", "core 18", "core 19", "core 20", "core 21", "core 22", "core 23", "core 24", "core 25", "core 26", "core 27", "major " + Halcyon.VersionInfo.MajorInterfaceVersion, "rdb 1", "rdb 2", "rdb 3", "rdb 4", "rdb 5", "rdb 6", "rdb 7", "rdb 8" }));

            var upgrade = RunTool(UpgradeArguments("both", "tool_u8_both"));
            Assert.That(upgrade.ExitCode, Is.EqualTo(0), upgrade.Output);
            Assert.That(upgrade.Output, Does.Contain("The core schema").And.Contain("The rdb schema").And.Contain("up to date"));
            Assert.That(Query("SELECT CONCAT(character_set_name, '/', collation_name) FROM information_schema.columns WHERE table_schema = 'tool_u8_both' AND table_name = 'prims' AND column_name = 'Name'"),
                Is.EqualTo(new[] { "utf8mb4/utf8mb4_unicode_520_ci" }));
        }

        [Test]
        public void ADatabaseCreatedByInitIsUtf8mb4ByDefaultWithTheCollationWrittenOut()
        {
            Assert.That(RunTool(InitArguments("core", "tool_u8_default")).ExitCode, Is.EqualTo(0));

            Assert.That(Query("SELECT CONCAT(default_character_set_name, '/', default_collation_name) FROM information_schema.schemata WHERE schema_name = 'tool_u8_default'"),
                Is.EqualTo(new[] { "utf8mb4/utf8mb4_unicode_520_ci" }));
        }

        [Test]
        public void HalfTheTablesConvertedByHandThenTheToolFinishesTheRest()
        {
            string schema = "tool_u8_half";
            LoadFrozen(SchemaKind.Core, schema);
            Execute("ALTER TABLE inventoryitems MODIFY COLUMN inventoryName varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci DEFAULT NULL, " +
                    "MODIFY COLUMN inventoryDescription varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci DEFAULT NULL", schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            AssertAllTextIsUtf8mb4(schema, "core");
        }

        [Test]
        public void ACoreScriptRunByHandTwiceChangesNothingTheSecondTime()
        {
            string schema = "tool_u8_hand_core";
            LoadFrozen(SchemaKind.Core, schema);
            string script = File.ReadAllText(Path.Combine(HalcyonDatabase.RepositoryRoot, "database", "upgrades", "core", "0005-utf8mb4-resident-text.sql"));

            RunByHand(schema, script);
            AssertAllTextIsUtf8mb4(schema, "core");
            string[] afterFirst = ServerShape(schema);
            RunByHand(schema, script);

            Assert.That(ServerShape(schema), Is.EqualTo(afterFirst));
        }

        [Test]
        public void ARegionScriptRunByHandTwiceChangesNothingTheSecondTime()
        {
            string schema = "tool_u8_hand_rdb";
            LoadFrozen(SchemaKind.Region, schema);
            string script = File.ReadAllText(Path.Combine(HalcyonDatabase.RepositoryRoot, "database", "upgrades", "rdb", "0001-utf8mb4-resident-text.sql"));

            RunByHand(schema, script);
            AssertAllTextIsUtf8mb4(schema, "rdb");
            string[] afterFirst = ServerShape(schema);
            RunByHand(schema, script);

            Assert.That(ServerShape(schema), Is.EqualTo(afterFirst));
        }

        [Test]
        public void AMissingTableFailsTheUpgradeAndIsNotRecorded()
        {
            string schema = "tool_u8_missing";
            LoadFrozen(SchemaKind.Core, schema);
            Execute("DROP TABLE usernotes", schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.Not.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Upgrade core 5 failed").And.Contain("usernotes"));
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM " + schema + ".schema_version WHERE series <> 'major' ORDER BY version"), Is.EqualTo(new[] { "core 1", "core 2", "core 3", "core 4" }));
        }

        [Test]
        public void TwoBotOutfitsThatDifferOnlyByASharpSMakeTheUpgradeFailNamingTheKeyAndLeaveTheTableAsItWas()
        {
            string schema = "tool_u8_dup_outfit";
            LoadFrozen(SchemaKind.Core, schema);
            ExecuteLoose("INSERT INTO botappearance (Owner, OutfitName) VALUES ('11111111-1111-1111-1111-111111111111', 'Strasse'), ('11111111-1111-1111-1111-111111111111', 'Straße')", schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.Not.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Duplicate entry"));
            Assert.That(result.Output, Does.Contain("SELECT a.Owner").And.Contain("rename one"), "the tool says how to find the colliding rows and what to do");
            Assert.That(Query("SELECT character_set_name FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'botappearance' AND column_name = 'OutfitName'"),
                Is.EqualTo(new[] { "utf8mb3" }), "the failed ALTER left the column as it was");
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM " + schema + ".schema_version WHERE series <> 'major' ORDER BY version"), Is.EqualTo(new[] { "core 1", "core 2", "core 3", "core 4" }));

            // Rename one, run again: the rest is finished.
            Execute("UPDATE botappearance SET OutfitName = 'Strasse 2' WHERE OutfitName = 'Straße'", schema);
            Assert.That(RunTool(UpgradeArguments("core", schema)).ExitCode, Is.EqualTo(0));
            AssertAllTextIsUtf8mb4(schema, "core");
        }

        [Test]
        public void TwoGroupsOfOneIdThatDifferOnlyByASharpSMakeTheUpgradeFailNamingTheKey()
        {
            string schema = "tool_u8_dup_group";
            LoadFrozen(SchemaKind.Core, schema);
            ExecuteLoose("INSERT INTO osgroup (GroupID, Name, Charter) VALUES ('22222222-2222-2222-2222-222222222222', 'Strasse', 'c'), ('22222222-2222-2222-2222-222222222222', 'Straße', 'c')", schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.Not.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Duplicate entry"));
            Assert.That(Query("SELECT character_set_name FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'osgroup' AND column_name = 'Name'"),
                Is.EqualTo(new[] { "utf8mb3" }));
        }

        [Test]
        public void AColumnAnOperatorWidenedByHandKeepsItsWidthAndAStoredValueKeepsItsBytes()
        {
            // H9: the toolkit's own schema has other widths; the script restates whatever width the column has.
            string schema = "tool_u8_widened";
            LoadFrozen(SchemaKind.Core, schema);
            Execute("ALTER TABLE inventoryitems MODIFY COLUMN inventoryName varchar(100) DEFAULT NULL", schema);
            ExecuteLoose("INSERT INTO inventoryitems (inventoryID, inventoryName) VALUES ('33333333-3333-3333-3333-333333333333', '" + new string('x', 90) + "')", schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(ColumnType(schema, "inventoryitems", "inventoryName"), Is.EqualTo("varchar(100)"));
            Assert.That(Query("SELECT CONCAT(character_set_name, '/', collation_name) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'inventoryitems' AND column_name = 'inventoryName'"),
                Is.EqualTo(new[] { "utf8mb4/utf8mb4_unicode_520_ci" }));
            Assert.That(Query("SELECT CAST(LENGTH(inventoryName) AS CHAR) FROM " + schema + ".inventoryitems"), Is.EqualTo(new[] { "90" }));
        }

        private string[] SeriesUpTo(int core)
        {
            return Enumerable.Range(1, core).Select(n => "core " + n).ToArray();
        }

        [Test]
        public void TwoAccountsThatDifferOnlyByASharpSMakeCoreUpgrade19FailNamingTheKeyAndASecondRunFinishes()
        {
            // utf8mb3_general_ci tells "Strasse" and "Strasse with a sharp s" apart, utf8mb4_unicode_520_ci does not: the unique key usernames then has two equal rows.
            string schema = "tool_u19_dup_users";
            LoadFrozen(SchemaKind.Core, schema);
            ExecuteLoose("INSERT INTO users (UUID, username, lastname, passwordHash, passwordSalt, created, lastLogin) VALUES " +
                "('44444444-4444-4444-4444-444444444441', 'Strasse', 'Walker', 'h', '', 1, 1), ('44444444-4444-4444-4444-444444444442', 'Straße', 'Walker', 'h', '', 1, 1)", schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.Not.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Upgrade core 19 failed").And.Contain("Duplicate entry"));
            Assert.That(result.Output, Does.Contain("users.usernames").And.Contain("UPDATE users SET username").And.Contain("Run the upgrade again"), "the tool names the key and says what to do");
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM " + schema + ".schema_version WHERE series <> 'major' ORDER BY version"), Is.EqualTo(SeriesUpTo(18)), "core 19 is not recorded");
            Assert.That(Query("SELECT character_set_name FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'users' AND column_name = 'username'"),
                Is.EqualTo(new[] { "utf8mb3" }), "the failed ALTER left the table as it was");
            Assert.That(Query("SELECT character_set_name FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'classifieds' AND column_name = 'simname'"),
                Is.EqualTo(new[] { "utf8mb4" }), "the tables before it are already converted");

            // The documented query finds the pair, one is renamed, and the second run finishes.
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM " + schema + ".users a WHERE EXISTS (SELECT 1 FROM " + schema + ".users b WHERE b.UUID <> a.UUID " +
                "AND CONVERT(b.username USING utf8mb4) COLLATE utf8mb4_unicode_520_ci = CONVERT(a.username USING utf8mb4) COLLATE utf8mb4_unicode_520_ci " +
                "AND CONVERT(b.lastname USING utf8mb4) COLLATE utf8mb4_unicode_520_ci = CONVERT(a.lastname USING utf8mb4) COLLATE utf8mb4_unicode_520_ci)"), Is.EqualTo(new[] { "2" }));
            Execute("UPDATE users SET username = 'Strasse2' WHERE UUID = '44444444-4444-4444-4444-444444444442'", schema);
            var second = RunTool(UpgradeArguments("core", schema));
            Assert.That(second.ExitCode, Is.EqualTo(0), second.Output);
            AssertAllTextIsUtf8mb4(schema, "core");
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM " + schema + ".schema_version WHERE series <> 'major' ORDER BY version"), Is.EqualTo(SeriesUpTo(27)));
        }

        [Test]
        public void TwoRegionsThatDifferOnlyByASharpSUnderAHandMadeUniqueKeyMakeCoreUpgrade19FailNamingTheKey()
        {
            // A stock database has no unique key over regions.regionName; one an operator added has the same trouble as the accounts.
            string schema = "tool_u19_dup_regions";
            LoadFrozen(SchemaKind.Core, schema);
            Execute("ALTER TABLE regions ADD UNIQUE KEY regionName_unique (regionName)", schema);
            ExecuteLoose("INSERT INTO regions (uuid, regionHandle, regionName) VALUES ('55555555-5555-5555-5555-555555555551', 1, 'Strasse'), ('55555555-5555-5555-5555-555555555552', 2, 'Straße')", schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.Not.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Upgrade core 19 failed").And.Contain("Duplicate entry"));
            Assert.That(result.Output, Does.Contain("regions.regionName_unique").And.Contain("UPDATE regions SET regionName").And.Contain("Run the upgrade again"));
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM " + schema + ".schema_version WHERE series <> 'major' ORDER BY version"), Is.EqualTo(SeriesUpTo(18)));

            Execute("UPDATE regions SET regionName = 'Strasse 2' WHERE uuid = '55555555-5555-5555-5555-555555555552'", schema);
            var second = RunTool(UpgradeArguments("core", schema));
            Assert.That(second.ExitCode, Is.EqualTo(0), second.Output);
            AssertAllTextIsUtf8mb4(schema, "core");
        }

        [Test]
        public void CoreUpgrade19ReEncodesNamesInColumnsThatWereLatin1AndKeepsTheCharacters()
        {
            // A database that descends from the website toolkit's own schema: the name columns are latin1, an accented letter one byte (E9). The upgrade restates the character set, so MySQL re-encodes: the same characters, other bytes.
            string schema = "tool_u19_latin1";
            LoadFrozen(SchemaKind.Core, schema);
            Execute("ALTER TABLE users MODIFY COLUMN username varchar(32) CHARACTER SET latin1 COLLATE latin1_swedish_ci NOT NULL, MODIFY COLUMN lastname varchar(32) CHARACTER SET latin1 COLLATE latin1_swedish_ci NOT NULL", schema);
            Execute("ALTER TABLE regions MODIFY COLUMN regionName varchar(32) CHARACTER SET latin1 COLLATE latin1_swedish_ci DEFAULT NULL", schema);
            Execute("ALTER TABLE userpicks MODIFY COLUMN simname varchar(255) CHARACTER SET latin1 COLLATE latin1_swedish_ci NOT NULL", schema);
            ExecuteLoose("INSERT INTO users (UUID, username, lastname, passwordHash, passwordSalt, created, lastLogin) VALUES ('66666666-6666-6666-6666-666666666661', 'José', 'Müller', 'h', '', 1, 1)", schema);
            ExecuteLoose("INSERT INTO regions (uuid, regionHandle, regionName) VALUES ('66666666-6666-6666-6666-666666666662', 1, 'Zürich')", schema);
            Assert.That(Query("SELECT HEX(username) FROM " + schema + ".users"), Is.EqualTo(new[] { "4A6F73E9" }), "the premise: one byte for the accent");

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            AssertAllTextIsUtf8mb4(schema, "core");
            Assert.That(Query("SELECT HEX(username) FROM " + schema + ".users"), Is.EqualTo(new[] { "4A6F73C3A9" }), "the accent is two bytes of UTF-8 now");
            Assert.That(Query("SELECT HEX(lastname) FROM " + schema + ".users"), Is.EqualTo(new[] { "4DC3BC6C6C6572" }));
            Assert.That(Query("SELECT HEX(regionName) FROM " + schema + ".regions"), Is.EqualTo(new[] { "5AC3BC72696368" }));
            Assert.That(Query("SELECT UUID FROM " + schema + ".users WHERE username = 'José' AND lastname = 'Müller'"), Is.EqualTo(new[] { "66666666-6666-6666-6666-666666666661" }), "the account is found by its name as a viewer sends it");
        }

        [Test]
        public void ABareModifyOfAConvertedColumnPutsItBackToThreeBytesWhichIsWhyAnAlterMustRestateTheCharacterSet()
        {
            // V5: documents the trap TextColumnTests exists to catch.
            string schema = "tool_u8_bare";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            Assert.That(CharacterSets(schema, "core", s_text), Has.All.EndWith("utf8mb4/utf8mb4_unicode_520_ci"));

            Execute("ALTER TABLE offlines MODIFY COLUMN fromAgentName varchar(64) NOT NULL", schema);

            Assert.That(Query("SELECT CONCAT(character_set_name, '/', collation_name) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'offlines' AND column_name = 'fromAgentName'"),
                Is.EqualTo(new[] { "utf8mb3/utf8mb3_general_ci" }));
        }
    }
}
