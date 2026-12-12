using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Data;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>
    /// Region upgrade 6, <c>parcel-privacy</c> (handoff brief 123 item P1): one new table, <c>parcel_privacy</c>, keyed by the parcel's id, which keeps the settings a parcel's holder chooses for who may see,
    /// hear and chat with the avatars on it. <c>land</c> is written a whole row at a time (<c>replace into land</c>), so it gains no column (ADR 0047). The script is above the line of 10 in
    /// <c>majors.toml</c> (4), so the rules of what a minor's script may do apply to it (<see cref="AdditiveScriptRules"/>); the base dump says the same table and records the step. The upgrade
    /// against a real MySQL is <c>HalcyonDatabaseToolTests</c>.
    /// </summary>
    [TestFixture]
    public class ParcelPrivacyUpgradeTests
    {
        private static UpgradeScript Script()
        {
            return SchemaUpgrader.Scripts(SchemaKind.Region).Single(s => s.Version == 6);
        }

        [Test]
        public void TheScriptIsTheSixthRegionStepAndCreatesTheOneTable()
        {
            UpgradeScript script = Script();
            string text = script.Read();
            string[] statements = SqlScript.Split(text).ToArray();

            Assert.That(script.Name, Is.EqualTo("parcel-privacy"));
            Assert.That(statements, Has.Length.EqualTo(1));
            Assert.That(statements[0], Does.StartWith("CREATE TABLE IF NOT EXISTS `parcel_privacy`"));
            Assert.That(statements[0], Does.Contain("`parcel_id` char(36)").And.Contain("`region_id` char(36)")
                .And.Contain("`see_avs` tinyint(1) NOT NULL DEFAULT 1").And.Contain("`any_av_sounds` tinyint(1) NOT NULL DEFAULT 1").And.Contain("`group_av_sounds` tinyint(1) NOT NULL DEFAULT 1")
                .And.Contain("`updated` int unsigned NOT NULL DEFAULT 0")
                .And.Contain("PRIMARY KEY (`parcel_id`)").And.Contain("KEY `parcel_privacy_region` (`region_id`)").And.Contain("COLLATE=utf8mb4_unicode_520_ci"));
            Assert.That(text.Split('\n').Where(l => !l.StartsWith("--")).Any(l => l.Contains("ALTER") || l.Contains("DROP") || l.Contains("DELETE") || l.Contains("UPDATE") || l.Contains("INSERT")), Is.False,
                "no ALTER (land gains no column: it is written a whole row at a time), no drop, no row written");
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");
        }

        [Test]
        public void TheTableKeepsAParcelsPrivacyInTheTableOfItsOwnAndLeavesLandAlone()
        {
            string statement = SqlScript.Split(Script().Read()).Single();

            Assert.That(statement, Does.Not.Contain("`land`"), "land has a whole-row writer: the settings are not columns of it");
            Assert.That(statement, Does.Contain("CREATE TABLE IF NOT EXISTS `parcel_privacy`"));
        }

        [Test]
        public void TheScriptIsAboveTheLineOfTenSoTheRulesOfAMinorApplyAndItPassesThem()
        {
            Assert.That(Script().Version, Is.GreaterThan(UpgradeCatalog.Newest().Rdb), "a minor's script: above the line of the newest major");

            ScriptContext context = UpgradeCatalog.ContextFor(SchemaKind.Region, 6, Halcyon.VersionInfo.MajorInterfaceVersion, 10);

            Assert.That(AdditiveScriptRules.Check(Script().Read(), context), Is.Empty);
        }

        [Test]
        public void TheBaseDumpHasTheSameTableAndRecordsTheStepAndLandIsUnchanged()
        {
            string dump = Schemas.Read(SchemaKind.Region);
            string table = Regex.Match(dump, @"CREATE TABLE `parcel_privacy` \(.*?\n\) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;", RegexOptions.Singleline).Value;
            string created = Regex.Match(Script().Read(), @"CREATE TABLE IF NOT EXISTS `parcel_privacy` \(.*?\n\) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;", RegexOptions.Singleline).Value;

            Assert.That(table, Is.Not.Empty);
            Assert.That(table.Replace("CREATE TABLE `", "CREATE TABLE IF NOT EXISTS `"), Is.EqualTo(created), "the dump and the script say the same table");
            Assert.That(dump, Does.Contain("VALUES ('rdb', 6, 'parcel-privacy', UTC_TIMESTAMP());"));
            string land = Regex.Match(dump, @"CREATE TABLE `land` \(.*?\n\) ENGINE", RegexOptions.Singleline).Value;
            Assert.That(land, Does.Not.Contain("SeeAVs").And.Not.Contain("see_avs").And.Not.Contain("AVSounds"), "land gains no column");
        }

        [Test]
        public void TheNewestRegionStepIsEightAndTheLineOfTenStaysAtFour()
        {
            Assert.That(SchemaUpgrader.Scripts(SchemaKind.Region).Max(s => s.Version), Is.EqualTo(8));
            Assert.That(UpgradeCatalog.Newest().Rdb, Is.EqualTo(4));
            Assert.That(SchemaRequirements.Rdb, Is.EqualTo(8), "a 10.1 process needs the minor's scripts");
        }
    }
}
