using System.Linq;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>
    /// A dump made on a Windows server can carry lower-case table names, which a Linux server (lower_case_table_names 0) treats as other tables
    /// than the ones the base schema names. The check finds them before any script runs; it is a function of two lists of names.
    /// </summary>
    [TestFixture]
    public class TableNameCaseTests
    {
        private static readonly string[] Expected = { "LoginHistory", "RdbHosts", "users", "schema_version" };

        [Test]
        public void ExactNamesAreNotTwins()
        {
            Assert.That(TableNameCase.Find(Expected, new[] { "LoginHistory", "RdbHosts", "users", "schema_version", "extra" }), Is.Empty);
        }

        [Test]
        public void ALetterCaseTwinIsFoundWithWhatWasFoundAndWhatIsExpected()
        {
            var twins = TableNameCase.Find(Expected, new[] { "loginhistory", "RdbHosts", "users", "schema_version" });

            Assert.That(twins.Select(t => (t.Found, t.Expected)), Is.EqualTo(new[] { ("loginhistory", "LoginHistory") }));
        }

        [Test]
        public void ATableThatIsPresentUnderBothSpellingsIsNotReported()
        {
            // The exact name exists, so the scripts find it; the other is somebody's own table.
            Assert.That(TableNameCase.Find(Expected, new[] { "LoginHistory", "loginhistory", "RdbHosts", "users", "schema_version" }), Is.Empty);
        }

        [Test]
        public void ATableThatIsAbsentUnderEverySpellingIsNotReported()
        {
            // That is the "not made from the dump" case, which the upgrade's own hint covers.
            Assert.That(TableNameCase.Find(Expected, new[] { "RdbHosts", "users", "schema_version" }), Is.Empty);
        }

        [Test]
        public void MixedSchemasReportOnlyTheTablesThatAreOnlyTwinned()
        {
            string[] actual = { "loginhistory", "RDBHOSTS", "users", "Schema_Version", "unrelated", "USERS_OLD" };

            var twins = TableNameCase.Find(Expected, actual).OrderBy(t => t.Expected, System.StringComparer.Ordinal).ToList();

            Assert.That(twins.Select(t => (t.Found, t.Expected)), Is.EqualTo(new[]
            {
                ("loginhistory", "LoginHistory"),
                ("RDBHOSTS", "RdbHosts"),
                ("Schema_Version", "schema_version"),
            }));
        }

        [Test]
        public void ALetterCaseIsDecidedByTheLettersAndNotTheCulture()
        {
            // 'I' lower-cases to a dotless i under the Turkish culture; the comparison must not.
            var previous = System.Threading.Thread.CurrentThread.CurrentCulture;
            try
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");
                Assert.That(TableNameCase.Find(new[] { "LoginHistory" }, new[] { "loginhistory" }).Count, Is.EqualTo(1));
                Assert.That(TableNameCase.Find(new[] { "Idx" }, new[] { "ıdx" }), Is.Empty, "a dotless i is another letter");
            }
            finally
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = previous;
            }
        }

        [Test]
        public void NoNamesGiveNoTwins()
        {
            Assert.That(TableNameCase.Find(new string[0], new[] { "x" }), Is.Empty);
            Assert.That(TableNameCase.Find(Expected, new string[0]), Is.Empty);
        }

        [Test]
        public void TheBaseSchemaNamesAreTheDumpsCreateTableStatements()
        {
            var core = TableNameCase.BaseSchemaTables(SchemaKind.Core);
            var rdb = TableNameCase.BaseSchemaTables(SchemaKind.Region);

            Assert.That(core, Does.Contain("LoginHistory").And.Contain("InventoryMigrationStatus").And.Contain("RdbHosts").And.Contain("RegionRdbMapping").And.Contain("ValidInboundMoneySources").And.Contain("users").And.Contain("schema_version"));
            Assert.That(rdb, Does.Contain("prims").And.Contain("primitems").And.Contain("schema_version"), "a CREATE TABLE IF NOT EXISTS counts");
            Assert.That(core, Is.Unique);
            Assert.That(core.Count, Is.EqualTo(Schemas.Read(SchemaKind.Core).Split('\n').Count(l => l.StartsWith("CREATE TABLE "))));
            Assert.That(rdb.Count, Is.EqualTo(Schemas.Read(SchemaKind.Region).Split('\n').Count(l => l.StartsWith("CREATE TABLE "))));
        }

        private static readonly TableNameCase.CaseTwin[] Two =
        {
            new TableNameCase.CaseTwin("loginhistory", "LoginHistory"),
            new TableNameCase.CaseTwin("rdbhosts", "RdbHosts"),
        };

        [Test]
        public void TheRenameStatementIsOneValidStatementQualifiedBySchema()
        {
            string sql = TableNameCase.RenameStatement("dsdata", Two);

            Assert.That(sql, Is.EqualTo("RENAME TABLE `dsdata`.`loginhistory` TO `dsdata`.`LoginHistory`, `dsdata`.`rdbhosts` TO `dsdata`.`RdbHosts`;"));
        }

        [Test]
        public void ABacktickInASchemaNameIsDoubledInTheStatement()
        {
            string sql = TableNameCase.RenameStatement("we`ird", Two.Take(1));

            Assert.That(sql, Is.EqualTo("RENAME TABLE `we``ird`.`loginhistory` TO `we``ird`.`LoginHistory`;"));
        }

        [Test]
        public void TheMessageNamesEachTableSaysWhyShowsTheServerSettingAndTheStatementAndChangesNothing()
        {
            string message = TableNameCase.Message("dsdata", Two, 0);

            Assert.That(message, Does.Contain("found 'loginhistory', expected 'LoginHistory'"));
            Assert.That(message, Does.Contain("found 'rdbhosts', expected 'RdbHosts'"));
            Assert.That(message, Does.Contain("lower_case_table_names").And.Contain("case-sensitively").And.Contain("is 0"));
            Assert.That(message, Does.Contain("RENAME TABLE `dsdata`.`loginhistory` TO `dsdata`.`LoginHistory`, `dsdata`.`rdbhosts` TO `dsdata`.`RdbHosts`;"));
            Assert.That(message, Does.Contain("does not rename").And.Contain("Nothing was changed"));
            Assert.That(message, Does.Contain("lower_case_table_names=1").And.Contain("cannot be changed"));
            Assert.That(message, Does.Contain("docs/database.md"));
        }

        [Test]
        public void TheMessageSaysTheValueTheServerReports()
        {
            Assert.That(TableNameCase.Message("s", Two, 2), Does.Contain("is 2"));
        }

        [Test]
        public void TheStatementRenamesOneTwinPerExpectedName()
        {
            // Two spellings of one table, neither the exact one: one statement cannot rename both to the same name.
            var twins = new[]
            {
                new TableNameCase.CaseTwin("loginhistory", "LoginHistory"),
                new TableNameCase.CaseTwin("LOGINHISTORY", "LoginHistory"),
            };

            string sql = TableNameCase.RenameStatement("s", twins);

            Assert.That(sql, Is.EqualTo("RENAME TABLE `s`.`LOGINHISTORY` TO `s`.`LoginHistory`;"));
            Assert.That(TableNameCase.Message("s", twins, 0), Does.Contain("found 'loginhistory', expected 'LoginHistory'").And.Contain("found 'LOGINHISTORY', expected 'LoginHistory'"));
        }
    }
}
