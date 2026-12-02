using System;
using System.Linq;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>What the upgrade tool tells the operator when it refuses or fails (review of brief 42, findings 1 and 5).</summary>
    [TestFixture]
    public class UpgradeGuidanceTests
    {
        /// <summary>MySqlConnector makes its server errors itself; the constructor is not public.</summary>
        internal static MySqlException ServerError(MySqlErrorCode code, string message)
        {
            foreach (System.Reflection.ConstructorInfo constructor in typeof(MySqlException).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
            {
                System.Reflection.ParameterInfo[] parameters = constructor.GetParameters();
                if (parameters.Length >= 2 && parameters[0].ParameterType == typeof(MySqlErrorCode) && parameters[1].ParameterType == typeof(string))
                {
                    object[] arguments = parameters.Select(p => p.ParameterType == typeof(MySqlErrorCode) ? (object)code : p.ParameterType == typeof(string) ? message : null).ToArray();
                    return (MySqlException)constructor.Invoke(arguments);
                }
            }
            throw new InvalidOperationException("MySqlException has no constructor taking an error code and a message.");
        }

        [TestCase("11.4.2-MariaDB", "mariadb.org binary distribution")]
        [TestCase("10.11.6-MariaDB-1:10.11.6+maria~ubu2204", "mariadb.org binary distribution")]
        [TestCase("5.5.5-10.6.12-MariaDB-0ubuntu0.22.04.1", "Ubuntu 22.04")]
        [TestCase("11.4.2", "MariaDB Server")]
        public void MariaDbIsRefusedWhicheverFieldNamesIt(string version, string comment)
        {
            string reason = ServerSupport.UnsupportedReason(version, comment);

            Assert.That(reason, Is.Not.Null);
            Assert.That(reason, Does.Contain("MariaDB").And.Contain("MySQL 8.4").And.Contain("not supported"));
        }

        [TestCase("8.4.13", "MySQL Community Server - GPL")]
        [TestCase("8.0.36", "MySQL Community Server - GPL")]
        [TestCase("9.1.0", "MySQL Community Server - GPL")]
        public void MySqlIsNotRefused(string version, string comment)
        {
            Assert.That(ServerSupport.UnsupportedReason(version, comment), Is.Null);
        }

        [Test]
        public void AMissingVersionIsNotMistakenForMariaDb()
        {
            Assert.That(ServerSupport.UnsupportedReason(null, null), Is.Null);
        }

        private static string DuplicateHint(string key)
        {
            return Program.UpgradeHint(new InvalidOperationException("Upgrade core 5 failed",
                ServerError(MySqlErrorCode.DuplicateKeyEntry, "Duplicate entry 'o1-Strasse' for key '" + key + "'")));
        }

        [Test]
        public void ADuplicateOutfitNameTellsTheOperatorHowToFindTheRowsAndToRenameThemInBothTables()
        {
            string hint = DuplicateHint("botappearance.PRIMARY");

            Assert.That(hint, Does.Contain("equal under the new collation"));
            Assert.That(hint, Does.Contain("SELECT").And.Contain("utf8mb4_unicode_520_ci").And.Contain("botappearance").And.Contain("botattachments"));
            Assert.That(hint, Does.Contain("attachments"), "the query shows how many attachments each name has");
            // An outfit's attachments are found by (UUID, outfitName), so a rename has to change both tables, together.
            Assert.That(hint, Does.Contain("START TRANSACTION").And.Contain("UPDATE botattachments SET outfitName").And.Contain("UPDATE botappearance SET OutfitName").And.Contain("COMMIT"));
            Assert.That(hint, Does.Contain("before").And.Contain("again"), "rename before the upgrade runs again: afterwards the two names cannot be told apart");
            Assert.That(hint, Does.Not.Contain("osgroup"), "only the table that failed");
        }

        [Test]
        public void ADuplicateGroupNameTellsTheOperatorToRenameTheGroupRow()
        {
            string hint = DuplicateHint("osgroup.PRIMARY");

            Assert.That(hint, Does.Contain("UPDATE osgroup SET Name").And.Contain("SELECT").And.Contain("utf8mb4_unicode_520_ci").And.Contain("again"));
            Assert.That(hint, Does.Not.Contain("botattachments"));
        }

        [Test]
        public void ADuplicateAccountNameTellsTheOperatorHowToFindTheAccountsAndToRenameOne()
        {
            // Core upgrade 19 moved users.username and lastname to utf8mb4_unicode_520_ci; a latin1 database can hold two accounts it now treats as one (the unique key usernames).
            string hint = DuplicateHint("users.usernames");

            Assert.That(hint, Does.Contain("equal under the new collation").And.Contain("users.usernames"));
            Assert.That(hint, Does.Contain("SELECT").And.Contain("utf8mb4_unicode_520_ci").And.Contain("FROM users"));
            Assert.That(hint, Does.Contain("UPDATE users SET username").And.Contain("WHERE UUID"), "a rename names the account by its id");
            Assert.That(hint, Does.Contain("before running the upgrade again").And.Contain("Run the upgrade again"));
            Assert.That(hint, Does.Not.Contain("osgroup").And.Not.Contain("botappearance"));
        }

        [Test]
        public void ADuplicateRegionNameTellsTheOperatorHowToFindTheRowsAndNamesTheKey()
        {
            string hint = DuplicateHint("regions.regionName_unique");

            Assert.That(hint, Does.Contain("regions.regionName_unique"), "the key is named");
            Assert.That(hint, Does.Contain("SELECT").And.Contain("utf8mb4_unicode_520_ci").And.Contain("FROM regions").And.Contain("HAVING COUNT(*) > 1"));
            Assert.That(hint, Does.Contain("UPDATE regions SET regionName").And.Contain("WHERE uuid"));
            Assert.That(hint, Does.Contain("Run the upgrade again"));
        }

        [TestCase("regions.PRIMARY")]
        [TestCase("offlines.PRIMARY")]
        [TestCase("botappearance.IDX_OTHER")]
        public void ADuplicateEntryOfAnotherKeyGetsNoCollationAdvice(string key)
        {
            // Later scripts (other briefs) have their own duplicates, and a region's id is not a converted column; this advice is for the unique keys over converted columns.
            Assert.That(DuplicateHint(key), Is.Empty);
        }

        [Test]
        public void AKeyTooLongNamesTheLegacyRowFormatAndTheThreeTables()
        {
            string hint = Program.UpgradeHint(new InvalidOperationException("Upgrade core 5 failed",
                ServerError((MySqlErrorCode)1071, "Specified key was too long; max key length is 767 bytes")));

            Assert.That(hint, Does.Contain("ROW_FORMAT=DYNAMIC"));
            Assert.That(hint, Does.Contain("ALTER TABLE botappearance ROW_FORMAT=DYNAMIC").And.Contain("ALTER TABLE botattachments ROW_FORMAT=DYNAMIC").And.Contain("ALTER TABLE osgroup ROW_FORMAT=DYNAMIC"));
            Assert.That(hint, Does.Contain("again"));
        }

        [TestCase(1146, "Table 'x.usernotes' doesn't exist")]
        [TestCase(1054, "Unknown column 'notes' in 'usernotes'")]
        public void AMissingTableOrColumnSaysTheDatabaseIsNotMadeFromTheDump(int number, string message)
        {
            string hint = Program.UpgradeHint(new InvalidOperationException("Upgrade core 5 failed", ServerError((MySqlErrorCode)number, message)));

            Assert.That(hint, Does.Contain("not made from").And.Contain("hc-database --init").And.Contain("message names it"));
        }

        [Test]
        public void ARefusedPrivilegeStillGetsItsHint()
        {
            Exception failure = new InvalidOperationException("x", ServerError(MySqlErrorCode.TableAccessDenied, "ALTER command denied"));

            Assert.That(Program.UpgradeHint(failure), Does.Contain("administrative account"));
        }

        [Test]
        public void AnotherFailureHasNoHint()
        {
            Assert.That(Program.UpgradeHint(new InvalidOperationException("x")), Is.Empty);
        }
    }
}
