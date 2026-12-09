using System;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.Data.MySQL;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The table <c>account_terms</c> (core upgrade 24, ADR 0051 decisions 8.2 and 15, brief 123 item C2) against the real MySQL the integration tests share: one row per account and version, the time the database's own
    /// clock gave and how it was accepted; accepting twice keeps the first time and the first way, however many callers race; an earlier version's row stays as the account's history, newest first.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class AccountTermsStoreTests
    {
        private AccountTermsStore m_store;
        private Guid m_alice;
        private Guid m_bob;

        [SetUp]
        public void SetUp()
        {
            m_store = new AccountTermsStore(HalcyonDatabase.CoreConnectionString);
            m_alice = Guid.NewGuid();
            m_bob = Guid.NewGuid();
        }

        [TearDown]
        public void TearDown()
        {
            Sql("DELETE FROM account_terms WHERE user_id IN ('" + m_alice + "', '" + m_bob + "')");
        }

        private static void Sql(string sql)
        {
            using MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString);
            connection.Open();
            using MySqlCommand command = new MySqlCommand(sql, connection);
            command.ExecuteNonQuery();
        }

        private static string Scalar(string sql)
        {
            using MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString);
            connection.Open();
            using MySqlCommand command = new MySqlCommand(sql, connection);
            return Convert.ToString(command.ExecuteScalar());
        }

        [Test]
        public void AnAccountHasNotAcceptedUntilARowSaysSoAndOnlyForThatVersion()
        {
            Assert.That(m_store.Has(m_alice, "v1"), Is.False);

            Assert.That(m_store.Record(m_alice, "v1", 2), Is.True);

            Assert.That(m_store.Has(m_alice, "v1"), Is.True);
            Assert.That(m_store.Has(m_alice, "v2"), Is.False, "another version is another question");
            Assert.That(m_store.Has(m_bob, "v1"), Is.False, "and another account");
        }

        [Test]
        public void TheRowHasTheVersionTheWayAndTheDatabasesOwnClock()
        {
            long before = long.Parse(Scalar("SELECT UNIX_TIMESTAMP()"));

            m_store.Record(m_alice, "2026-12-09", 1);

            long after = long.Parse(Scalar("SELECT UNIX_TIMESTAMP()"));
            TermsAcceptance row = m_store.List(m_alice).Single();
            Assert.That((row.Version, row.Via), Is.EqualTo(("2026-12-09", 1)));
            Assert.That(row.Accepted, Is.InRange(before, after));
        }

        [Test]
        public void AcceptingTwiceKeepsTheFirstTimeAndTheFirstWayAndMakesNoSecondRow()
        {
            Assert.That(m_store.Record(m_alice, "v1", 1), Is.True);
            Sql("UPDATE account_terms SET accepted = accepted - 1000 WHERE user_id = '" + m_alice + "'");
            long first = m_store.List(m_alice).Single().Accepted;

            Assert.That(m_store.Record(m_alice, "v1", 3), Is.False, "no new row");

            TermsAcceptance only = m_store.List(m_alice).Single();
            Assert.That((only.Accepted, only.Via), Is.EqualTo((first, 1)));
        }

        [Test]
        public async Task ManyCallersAtOnceMakeExactlyOneRow()
        {
            bool[] results = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => Task.Run(() => m_store.Record(m_alice, "v1", 2))));

            Assert.That(results.Count(r => r), Is.EqualTo(1));
            Assert.That(Scalar("SELECT COUNT(*) FROM account_terms WHERE user_id = '" + m_alice + "'"), Is.EqualTo("1"));
        }

        [Test]
        public void AnEarlierVersionsRowStaysAndTheHistoryIsNewestFirst()
        {
            m_store.Record(m_alice, "v1", 1);
            Sql("UPDATE account_terms SET accepted = accepted - 500 WHERE user_id = '" + m_alice + "' AND version = 'v1'");
            m_store.Record(m_alice, "v2", 3);
            m_store.Record(m_bob, "v1", 2);

            Assert.That(m_store.List(m_alice).Select(a => (a.Version, a.Via)), Is.EqualTo(new[] { ("v2", 3), ("v1", 1) }));
            Assert.That(m_store.List(m_bob).Select(a => a.Version), Is.EqualTo(new[] { "v1" }), "another account's rows are not in it");
            Assert.That(m_store.List(Guid.NewGuid()), Is.Empty);
        }

        [Test]
        public void AVersionOfThirtyTwoCharactersFitsTheColumn()
        {
            string version = new string('v', 32);

            Assert.That(m_store.Record(m_alice, version, 2), Is.True);
            Assert.That(m_store.List(m_alice).Single().Version, Is.EqualTo(version));
        }

        [Test]
        public void TheIdIsStoredInTheFormTheOtherTablesUse()
        {
            m_store.Record(m_alice, "v1", 2);

            Assert.That(Scalar("SELECT user_id FROM account_terms WHERE user_id = '" + m_alice + "'"), Is.EqualTo(m_alice.ToString()), "lower-case with dashes, as users.UUID is");
        }
    }
}
