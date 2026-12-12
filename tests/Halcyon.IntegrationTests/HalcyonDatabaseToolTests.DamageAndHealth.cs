using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>Region upgrade 8 (handoff brief 123 item B6 stages 1 and 2): the prim's damage, its type and its health, three nullable columns last in <c>prims</c>, and the table of the region's combat settings, from the dump and from the script, a minor's script that only adds.</summary>
    public partial class HalcyonDatabaseToolTests
    {
        private static readonly string[] s_damageColumns = { "Health double YES -", "DamageType int YES -", "Damage double YES -" };

        private string DamageColumnsQuery(string schema)
        {
            return "SELECT CONCAT(column_name, ' ', column_type, ' ', is_nullable, ' ', IFNULL(column_default, '-')) FROM information_schema.columns WHERE table_schema = '" + schema
                + "' AND table_name = 'prims' AND column_name IN ('Damage', 'DamageType', 'Health') ORDER BY ordinal_position DESC";
        }

        private void AssertTheRegionCombatTable(string schema)
        {
            Assert.That(Query("SELECT CONCAT(column_name, ' ', column_type, ' ', IFNULL(character_set_name, '-'), ' ', IFNULL(collation_name, '-'), ' ', is_nullable, ' ', column_key, ' ', IFNULL(column_default, '-')) FROM information_schema.columns "
                    + "WHERE table_schema = '" + schema + "' AND table_name = 'regioncombat' ORDER BY ordinal_position"),
                Is.EqualTo(new[]
                {
                    "region_id char(36) utf8mb4 utf8mb4_unicode_520_ci NO PRI -",
                    "entire_region_damage tinyint(1) - - NO  0",
                    "allow_damage_adjust tinyint(1) - - NO  1",
                    "restrict_combat_log tinyint(1) - - NO  0",
                    "restore_health tinyint(1) - - NO  1",
                    "invulnerability_time double - - NO  0",
                    "damage_throttle double - - NO  0",
                    "health_regen_rate double - - NO  0.1666666666666667",
                    "death_action int - - NO  0",
                    "damage_limit double - - NO  0",
                    "hal_damage_adjust_floor double - - YES  -",
                    "hal_damage_adjust_ceiling double - - YES  -",
                    "hal_heal_throttle double - - YES  -",
                    "hal_impact_damage tinyint(1) - - NO  1",
                    "updated int unsigned - - NO  0",
                }), "one row per region that has a setting changed: the region's id, Second Life's nine settings with the switch, the four of Halcyon's own (three of them unset by default) and the time of the last change");
            Assert.That(Query("SELECT table_collation FROM information_schema.tables WHERE table_schema = '" + schema + "' AND table_name = 'regioncombat'"), Is.EqualTo(new[] { "utf8mb4_unicode_520_ci" }));
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM " + schema + ".regioncombat"), Is.EqualTo(new[] { "0" }), "no row: no row means the defaults and the switch off");
        }

        [Test]
        public void AFreshRegionDatabaseHasTheDamageColumnsLastInPrimsAndRecordsRegionUpgradeEight()
        {
            Assert.That(RunTool(InitArguments("rdb", "tool_fresh_damage")).ExitCode, Is.EqualTo(0));

            Assert.That(Query(DamageColumnsQuery("tool_fresh_damage")), Is.EqualTo(s_damageColumns), "nullable, no default (NULL means 0), last in the table");
            Assert.That(Query("SELECT column_name FROM information_schema.columns WHERE table_schema = 'tool_fresh_damage' AND table_name = 'prims' ORDER BY ordinal_position DESC LIMIT 3"), Is.EqualTo(new[] { "Health", "DamageType", "Damage" }));
            Assert.That(Query("SELECT CONCAT(version, ' ', name) FROM tool_fresh_damage.schema_version WHERE series = 'rdb' AND version = 8"), Is.EqualTo(new[] { "8 damage-and-health" }));
            AssertTheRegionCombatTable("tool_fresh_damage");
            Assert.That(RunTool(UpgradeArguments("rdb", "tool_fresh_damage")).Output, Does.Contain("up to date"), "a database made from the dump is not upgraded again");
        }

        [Test]
        public void TheEighthRegionUpgradeOfAGridInUseAddsTheColumnsTouchesNothingElseWritesNoValueAndIsSafeTwice()
        {
            string schema = "tool_damage_upgrade";
            Assert.That(RunTool(InitArguments("rdb", schema)).ExitCode, Is.EqualTo(0));
            // A database as 10.0 left it: no columns, and a prim
            Execute("ALTER TABLE prims DROP COLUMN Damage, DROP COLUMN DamageType, DROP COLUMN Health", schema);
            Execute("DROP TABLE regioncombat", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 8", schema);
            Execute("INSERT INTO prims (UUID, Name) VALUES ('88888888-8888-8888-8888-888888888888', 'before')", schema);

            var result = RunTool(UpgradeArguments("rdb", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied rdb upgrade 8: damage-and-health"));
            Assert.That(Query(DamageColumnsQuery(schema)), Is.EqualTo(s_damageColumns));
            AssertTheRegionCombatTable(schema);
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM " + schema + ".prims WHERE Damage IS NOT NULL OR DamageType IS NOT NULL OR Health IS NOT NULL"), Is.EqualTo(new[] { "0" }), "no value is written: NULL means 0");
            Assert.That(Query("SELECT Name FROM " + schema + ".prims WHERE UUID = '88888888-8888-8888-8888-888888888888'"), Is.EqualTo(new[] { "before" }), "the row is as it was");

            Execute("UPDATE prims SET Damage = 25.5, DamageType = 5, Health = 300", schema);
            Execute("INSERT INTO regioncombat (region_id, death_action) VALUES ('55555555-5555-5555-5555-555555555555', 2)", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 8", schema);
            var again = RunTool(UpgradeArguments("rdb", schema));
            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            Assert.That(Query("SELECT CONCAT(Damage, ' ', DamageType, ' ', Health) FROM " + schema + ".prims"), Is.EqualTo(new[] { "25.5 5 300" }), "a value is not lost by running the script again");
            Assert.That(Query("SELECT CAST(death_action AS CHAR) FROM " + schema + ".regioncombat"), Is.EqualTo(new[] { "2" }), "a row is not lost by running the script again");
        }
    }
}
