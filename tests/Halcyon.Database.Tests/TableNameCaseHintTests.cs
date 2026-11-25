using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>The "table doesn't exist" hint says so when the missing table has a letter-case twin in the schema.</summary>
    [TestFixture]
    public class TableNameCaseHintTests
    {
        [Test]
        public void TheMissingTableIsReadFromTheServersMessage()
        {
            Assert.That(TableNameCase.MissingTable("Table 'dsdata.LoginHistory' doesn't exist"), Is.EqualTo("LoginHistory"));
            Assert.That(TableNameCase.MissingTable("Table 'LoginHistory' doesn't exist"), Is.EqualTo("LoginHistory"));
            Assert.That(TableNameCase.MissingTable("Unknown column 'x' in 'usernotes'"), Is.Null);
            Assert.That(TableNameCase.MissingTable(null), Is.Null);
        }

        [Test]
        public void TheHintSentenceNamesTheTwinAndPointsAtTheGuide()
        {
            string sentence = TableNameCase.HintSentence("LoginHistory", new[] { "users", "loginhistory" });

            Assert.That(sentence, Does.Contain("'loginhistory'").And.Contain("'LoginHistory'").And.Contain("only in letter case").And.Contain("lower_case_table_names").And.Contain("RENAME TABLE").And.Contain("docs/database.md"));
        }

        [Test]
        public void TheHintSentenceIsAbsentWithoutATwin()
        {
            Assert.That(TableNameCase.HintSentence("LoginHistory", new[] { "users" }), Is.Null);
            Assert.That(TableNameCase.HintSentence("LoginHistory", null), Is.Null);
            Assert.That(TableNameCase.HintSentence(null, new[] { "loginhistory" }), Is.Null);
            Assert.That(TableNameCase.HintSentence("LoginHistory", new[] { "LoginHistory" }), Is.Null, "the exact name is present: it is not this problem");
        }

        [Test]
        public void TheExistingHintGainsTheSentenceOnlyWhenATwinExists()
        {
            var missing = new System.InvalidOperationException("Upgrade core 11 failed", UpgradeGuidanceTests.ServerError((MySqlConnector.MySqlErrorCode)1146, "Table 'dsdata.LoginHistory' doesn't exist"));

            string withTwin = Program.UpgradeHint(missing, new[] { "loginhistory", "users" });
            string withoutTwin = Program.UpgradeHint(missing, new[] { "users" });
            string withoutList = Program.UpgradeHint(missing);

            Assert.That(withTwin, Does.StartWith(withoutTwin));
            Assert.That(withTwin, Does.Contain("not made from").And.Contain("'loginhistory'"));
            Assert.That(withoutTwin, Does.Not.Contain("letter case"));
            Assert.That(withoutList, Is.EqualTo(withoutTwin));
        }
    }
}
