using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The character sets of the two schemas are pinned, column by column, by TextColumns.tsv (brief 42): a resident's
    /// text is utf8mb4 with utf8mb4_unicode_520_ci; an identifier is utf8mb3 and stays so. A bare MODIFY of a converted column puts
    /// it back to the table's default (utf8mb3), a new column or table takes the server's default, and each of those fails here by
    /// name. The website toolkit reads and writes both kinds, so the schema it sees may only change on purpose.
    /// </summary>
    [TestFixture]
    public class TextColumnTests
    {
        private sealed class Actual
        {
            public string Schema, Table, Column, CharacterSet, Collation;
            public override string ToString() { return Schema + "." + Table + "." + Column; }
        }

        private static List<Actual> ActualColumns()
        {
            List<Actual> columns = new List<Actual>();
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.ServerConnectionString))
            {
                connection.Open();
                foreach (string schema in new[] { "core", "rdb" })
                {
                    using (MySqlCommand command = new MySqlCommand(
                        "SELECT table_name, column_name, character_set_name, collation_name FROM information_schema.columns " +
                        "WHERE table_schema = @db AND character_set_name IS NOT NULL ORDER BY table_name, ordinal_position", connection))
                    {
                        command.Parameters.AddWithValue("@db", schema == "core" ? HalcyonDatabase.CoreDatabase : HalcyonDatabase.RegionDatabase);
                        using (MySqlDataReader reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                                columns.Add(new Actual { Schema = schema, Table = reader.GetString(0), Column = reader.GetString(1), CharacterSet = reader.GetString(2), Collation = reader.GetString(3) });
                        }
                    }
                }
            }
            return columns;
        }

        [Test]
        public void EveryCharacterColumnIsInTheFileAndEveryRowOfTheFileIsAColumn()
        {
            HashSet<string> listed = new HashSet<string>(TextColumnFile.Load().Select(c => c.ToString()), StringComparer.OrdinalIgnoreCase);
            HashSet<string> real = new HashSet<string>(ActualColumns().Select(c => c.ToString()), StringComparer.OrdinalIgnoreCase);

            Assert.That(real.Where(c => !listed.Contains(c)), Is.Empty,
                "a character column that TextColumns.tsv does not classify: add its row (text or id) in the same commit that adds the column");
            Assert.That(listed.Where(c => !real.Contains(c)), Is.Empty, "a row of TextColumns.tsv that is not a character column of either schema");
            Assert.That(TextColumnFile.Load().Count, Is.EqualTo(listed.Count), "a column is listed twice");
        }

        [Test]
        public void TheFileHoldsThirtyNineCoreAndTenRegionTextColumns()
        {
            Assert.That(TextColumnFile.Text("core").Count(), Is.EqualTo(39));
            Assert.That(TextColumnFile.Text("rdb").Count(), Is.EqualTo(10));
        }

        [Test]
        public void ResidentTextIsUtf8mb4WithTheUnicode520Collation()
        {
            Dictionary<string, Actual> real = ActualColumns().ToDictionary(c => c.ToString(), StringComparer.OrdinalIgnoreCase);

            List<string> wrong = TextColumnFile.Text()
                .Where(c => !real.ContainsKey(c.ToString()) || real[c.ToString()].CharacterSet != "utf8mb4" || real[c.ToString()].Collation != "utf8mb4_unicode_520_ci")
                .Select(c => c + " is " + (real.ContainsKey(c.ToString()) ? real[c.ToString()].CharacterSet + "/" + real[c.ToString()].Collation : "missing"))
                .ToList();

            Assert.That(wrong, Is.Empty, "a resident's text column that is not utf8mb4/utf8mb4_unicode_520_ci (an ALTER of one must restate both: a bare MODIFY puts it back to the table's utf8mb3)");
        }

        [Test]
        public void IdentifiersAreUtf8mb3AsTheyAlwaysWere()
        {
            Dictionary<string, Actual> real = ActualColumns().ToDictionary(c => c.ToString(), StringComparer.OrdinalIgnoreCase);

            List<string> wrong = TextColumnFile.Load().Where(c => c.IsIdentifier && real.ContainsKey(c.ToString()))
                .Where(c => real[c.ToString()].CharacterSet != "utf8mb3"
                    || real[c.ToString()].Collation != (c.Class == "id-unicode" ? "utf8mb3_unicode_ci" : "utf8mb3_general_ci"))
                .Select(c => c + " is " + real[c.ToString()].CharacterSet + "/" + real[c.ToString()].Collation + ", the file says " + c.Class)
                .ToList();

            Assert.That(wrong, Is.Empty, "an identifier column moved: names, UUIDs, hashes and keys keep their character set (decision 1)");
        }

        [Test]
        public void TheColumnsOfLaterUpgradesAreUtf8mb4FromTheStart()
        {
            // Core upgrade 6 (brief 37) and core upgrade 7 (brief 44, the admin API's access tables): the columns and tables they added take the
            // resident-text character set and collation explicitly, so a bare ADD COLUMN or CREATE TABLE (the server's default, three bytes in a utf8
            // table) cannot slip in. They hold ids, names of scopes and templates, and an operator's description: not a resident's text.
            Dictionary<string, Actual> real = ActualColumns().ToDictionary(c => c.ToString(), StringComparer.OrdinalIgnoreCase);
            List<TextColumn> mine = TextColumnFile.Load().Where(c => c.IsFourByteIdentifier).ToList();

            Assert.That(mine.Select(c => c.ToString()), Is.EquivalentTo(new[]
            {
                "core.offlines.claimId", "core.offlinesenderrate.fromAgentId",
                "core.adminapi_account_scopes.userId", "core.adminapi_account_scopes.scope", "core.adminapi_account_scopes.grantedBy", "core.adminapi_account_scopes.via",
                "core.adminapi_role_templates.name", "core.adminapi_role_templates.description",
                "core.adminapi_role_template_scopes.template", "core.adminapi_role_template_scopes.scope",
                "core.region_definitions.id", "core.region_definitions.name", "core.region_definitions.internalAddress", "core.region_definitions.externalHost", "core.region_definitions.ownerId", "core.region_definitions.outsideIp",
                "core.im_links.avatarId", "core.im_links.account",
                "core.gridsettings.name", "core.gridsettings.value",
                "core.notecard_checked.notecard_asset", "core.notecard_checked.saver_id",
                "core.notecard_embedded.notecard_asset", "core.notecard_embedded.item_id", "core.notecard_embedded.asset_id", "core.notecard_embedded.name", "core.notecard_embedded.description", "core.notecard_embedded.creator_id", "core.notecard_embedded.saver_id",
                "core.display_names.agent_id", "core.display_names.display_name",
                "core.friend_offers.to_agent_id", "core.friend_offers.from_agent_id",
                "core.group_bans.group_id", "core.group_bans.agent_id", "core.group_bans.banned_by",
                // Core upgrade 20 (brief 62 part B): the look-alike name tables.
                "core.name_skeletons.skeleton_hash", "core.name_skeletons.owner_id", "core.reserved_name_patterns.pattern", "core.reserved_name_patterns.created_by",
                // Core upgrade 22 (brief 123 item C1 stage 3): the invitation codes, ids, the hash of a code, an operator's label and the names a code is bound to.
                "core.signup_invites.id", "core.signup_invites.code_hash", "core.signup_invites.created_by", "core.signup_invites.label", "core.signup_invites.for_first", "core.signup_invites.for_last",
                "core.signup_invite_uses.invite_id", "core.signup_invite_uses.user_id",
                // Core upgrade 23 (brief 123 item C1 stage 4): the approval queue, an application's id, the hash of its code, the two names, the two skeleton keys, the note and who decided.
                "core.signup_applications.id", "core.signup_applications.code_hash", "core.signup_applications.first_name", "core.signup_applications.last_name", "core.signup_applications.key_a", "core.signup_applications.key_b",
                "core.signup_applications.note", "core.signup_applications.decided_by",
                // Core upgrade 24 (brief 123 item C2): the terms accepted, the account and the version (an operator's label).
                "core.account_terms.user_id", "core.account_terms.version",
                // Core upgrade 25 (brief 123 item C5 stage 1): two-factor login, the account and the id of the key that sealed its secret; a recovery code's account and keyed hash; a remembered computer's id, account, the two hashes and the viewer's name.
                "core.account_two_factor.user_id", "core.account_two_factor.key_id", "core.account_recovery_codes.user_id", "core.account_recovery_codes.code_hash",
                "core.account_remembered_computers.id", "core.account_remembered_computers.user_id", "core.account_remembered_computers.token_hash", "core.account_remembered_computers.machine_hash", "core.account_remembered_computers.viewer",
                // Core upgrade 26 (the C5 review): the id of the key a recovery code was hashed with.
                "core.account_recovery_codes.key_id",
                // Core upgrade 27 (brief 123 item C3 stage 1): a password reset code, the account, the SHA-256 of the code (never the code), the account that made it and the scopes it held.
                "core.password_reset_codes.user_id", "core.password_reset_codes.code_hash", "core.password_reset_codes.created_by", "core.password_reset_codes.issuer_scopes",
                // Region upgrade 2 (brief 16): the extended environments, ids and a day cycle's name and LLSD.
                "rdb.region_environment.region_id", "rdb.region_environment.day_asset_id", "rdb.region_environment.day_name", "rdb.region_environment.day_cycle",
                "rdb.parcel_environment.parcel_id", "rdb.parcel_environment.region_id", "rdb.parcel_environment.day_asset_id", "rdb.parcel_environment.day_name", "rdb.parcel_environment.day_cycle",
                // Region upgrade 3 (brief 16, llSetEnvironment): what scripts set, LLSD of keys and numbers and ids.
                "rdb.region_environment.script_overrides", "rdb.parcel_environment.script_overrides",
                // Region upgrade 4 (brief 61): the terrain's materials, the region id and four material ids.
                "rdb.region_terrain_materials.region_id", "rdb.region_terrain_materials.material_1", "rdb.region_terrain_materials.material_2", "rdb.region_terrain_materials.material_3", "rdb.region_terrain_materials.material_4",
                // Region upgrade 6 (brief 123 item P1): the parcel id and the region id of a parcel's privacy settings.
                "rdb.parcel_privacy.parcel_id", "rdb.parcel_privacy.region_id",
                // Region upgrade 8 (brief 123 item B6 stage 2): the region id of the region's combat settings.
                "rdb.regioncombat.region_id",
            }));
            foreach (TextColumn column in mine)
            {
                Assert.That(real[column.ToString()].CharacterSet, Is.EqualTo("utf8mb4"), column.ToString());
                Assert.That(real[column.ToString()].Collation, Is.EqualTo("utf8mb4_unicode_520_ci"), column.ToString());
            }
        }

        [Test]
        public void AccountAndRegionNamesAreFourByteNamesSinceCoreUpgrade19()
        {
            // Brief 62: the account's first and last name and the region names are utf8mb4 with the unicode 520 collation, like the rest of a person's text. The login lookup, the unique key
            // on (username, lastname) and the trailing-spaces rule go on working: that collation ignores case and trailing spaces, as the old one did.
            Dictionary<string, TextColumn> rows = TextColumnFile.Load().ToDictionary(c => c.ToString(), StringComparer.OrdinalIgnoreCase);
            Dictionary<string, Actual> real = ActualColumns().ToDictionary(c => c.ToString(), StringComparer.OrdinalIgnoreCase);

            Assert.That(rows["core.users.username"].Class, Is.EqualTo("name-mb4"));
            Assert.That(rows["core.users.lastname"].Class, Is.EqualTo("name-mb4"));
            Assert.That(rows["core.regions.regionName"].Class, Is.EqualTo("name-mb4"));
            Assert.That(rows["core.users.customType"].Class, Is.EqualTo("id"));
            Assert.That(rows["core.users.email"].Class, Is.EqualTo("id"), "an email address is ASCII and stays an identifier");

            Assert.That(TextColumnFile.Names().Select(c => c.ToString()), Is.EquivalentTo(new[]
            {
                "core.users.username", "core.users.lastname", "core.regions.regionName",
                "core.classifieds.simname", "core.events.simname", "core.userpicks.simname",
                "core.im_account_state.username", "core.im_account_state.lastname", "core.im_friend_presence.username", "core.im_friend_presence.lastname",
            }));

            List<string> wrong = TextColumnFile.Names()
                .Where(c => !real.ContainsKey(c.ToString()) || real[c.ToString()].CharacterSet != "utf8mb4" || real[c.ToString()].Collation != "utf8mb4_unicode_520_ci")
                .Select(c => c + " is " + (real.ContainsKey(c.ToString()) ? real[c.ToString()].CharacterSet + "/" + real[c.ToString()].Collation : "missing"))
                .ToList();
            Assert.That(wrong, Is.Empty, "a name column that is not utf8mb4/utf8mb4_unicode_520_ci");
        }

        [Test]
        public void TheToolkitColumnIsExactlyTheColumnsOfTheSchemaContract()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "OperatorTooling", "SchemaContract.tsv");
            HashSet<string> contract = new HashSet<string>(File.ReadAllLines(path)
                .Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('\t')).Select(f => f[0] + "." + f[1] + "." + f[2]), StringComparer.OrdinalIgnoreCase);
            List<TextColumn> rows = TextColumnFile.Load();

            Assert.That(rows.Where(c => c.Toolkit != contract.Contains(c.ToString())).Select(c => c.ToString()), Is.Empty,
                "toolkit = yes means the column is in SchemaContract.tsv, and only then");
            foreach (TextColumn text in rows.Where(c => c.IsText && contract.Contains(c.ToString())))
                Assert.That(text.Toolkit, Is.True, text.ToString());
        }

        [Test]
        public void NoIndexKeyIsOverTheInnoDbLimitAndEveryTableIsDynamic()
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.ServerConnectionString))
            {
                connection.Open();
                foreach (string database in new[] { HalcyonDatabase.CoreDatabase, HalcyonDatabase.RegionDatabase })
                {
                    List<string> keys = new List<string>();
                    using (MySqlCommand command = new MySqlCommand(
                        "SELECT s.table_name, s.index_name, SUM(IFNULL(s.sub_part, c.character_maximum_length) * cs.maxlen) AS bytes " +
                        "FROM information_schema.statistics s " +
                        "JOIN information_schema.columns c ON c.table_schema = s.table_schema AND c.table_name = s.table_name AND c.column_name = s.column_name " +
                        "JOIN information_schema.character_sets cs ON cs.character_set_name = c.character_set_name " +
                        "WHERE s.table_schema = @db GROUP BY s.table_name, s.index_name HAVING bytes > 3072", connection))
                    {
                        command.Parameters.AddWithValue("@db", database);
                        using (MySqlDataReader reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                                keys.Add(reader.GetString(0) + "." + reader.GetString(1) + " " + reader.GetValue(2));
                        }
                    }
                    Assert.That(keys, Is.Empty, "an index key over 3072 bytes");

                    List<string> formats = new List<string>();
                    using (MySqlCommand command = new MySqlCommand(
                        "SELECT table_name, row_format FROM information_schema.tables WHERE table_schema = @db AND table_type = 'BASE TABLE' AND row_format <> 'Dynamic'", connection))
                    {
                        command.Parameters.AddWithValue("@db", database);
                        using (MySqlDataReader reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                                formats.Add(reader.GetString(0) + " " + reader.GetString(1));
                        }
                    }
                    Assert.That(formats, Is.Empty, "a table that is not DYNAMIC: its keys are limited to 767 bytes");
                }
            }
        }

        [Test]
        public void ALoginNameWithAnAccentResolvesTheAccountStoredWithoutIt()
        {
            // users.username is utf8mb4_unicode_520_ci (core upgrade 19; it was utf8mb3_general_ci): 'Eve' and 'Eve with an acute accent' are one account and
            // trailing spaces do not count, as before.
            string last = "Accent" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string id = Guid.NewGuid().ToString();
            Sql("INSERT INTO users (UUID, username, lastname, passwordHash, passwordSalt, created, lastLogin) VALUES ('" + id + "', 'Eve', '" + last + "', 'h', '', 1, 1)");
            try
            {
                Assert.That(Scalar("SELECT UUID FROM users WHERE username = 'Éve' AND lastname = '" + last + "'"), Is.EqualTo(id));
                Assert.That(Scalar("SELECT UUID FROM users WHERE username = 'eve  ' AND lastname = '" + last + "'"), Is.EqualTo(id), "trailing spaces are ignored (PAD SPACE)");
            }
            finally
            {
                Sql("DELETE FROM users WHERE UUID = '" + id + "'");
            }
        }

        private static void Sql(string statement)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(statement, connection))
                    command.ExecuteNonQuery();
            }
        }

        private static string Scalar(string query)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(query, connection))
                    return Convert.ToString(command.ExecuteScalar());
            }
        }
    }
}
