using System;
using Halcyon.Data.SimpleDB;
using Halcyon.Region.CoreModules.Avatar.Profiles;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>The note table's per-owner row limit (brief 20 session A review, item 3), against the real MySQL the integration tests share.</summary>
    [TestFixture]
    [Category("Integration")]
    public class ProfileNotesStoreTests
    {
        private ProfileStore m_store;
        private readonly UUID m_owner = UUID.Random();

        [SetUp]
        public void SetUp()
        {
            m_store = new ProfileStore(new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString));
        }

        [TearDown]
        public void TearDown()
        {
            Sql("DELETE FROM usernotes WHERE useruuid = '" + m_owner + "'");
        }

        private static void Sql(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                    command.ExecuteNonQuery();
            }
        }

        private long Rows(UUID owner)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT COUNT(*) FROM usernotes WHERE useruuid = '" + owner + "'", connection))
                    return Convert.ToInt64(command.ExecuteScalar());
            }
        }

        [Test]
        public void ANoteForANewTargetOverTheLimitIsRefusedAndNothingIsWritten()
        {
            UUID a = UUID.Random(), b = UUID.Random(), c = UUID.Random(), d = UUID.Random();
            Assert.That(m_store.SetNotes(m_owner, a, "about a", 3), Is.True);
            Assert.That(m_store.SetNotes(m_owner, b, "about b", 3), Is.True);
            Assert.That(m_store.SetNotes(m_owner, c, "about c", 3), Is.True);
            Assert.That(m_store.WouldExceedNoteLimit(m_owner, d, 3), Is.True);

            Assert.That(m_store.SetNotes(m_owner, d, "about d", 3), Is.False, "a fourth");
            Assert.That(Rows(m_owner), Is.EqualTo(3));
            Assert.That(m_store.GetNotes(m_owner, d), Is.Empty);
        }

        [Test]
        public void ChangingAnExistingNoteAndDeletingOneAreAlwaysAllowedAndDeletingMakesRoom()
        {
            UUID a = UUID.Random(), b = UUID.Random(), c = UUID.Random();
            m_store.SetNotes(m_owner, a, "one", 2);
            m_store.SetNotes(m_owner, b, "two", 2);
            Assert.That(m_store.WouldExceedNoteLimit(m_owner, a, 2), Is.False, "a note that exists is not a new row");

            Assert.That(m_store.SetNotes(m_owner, a, "one, changed", 2), Is.True, "at the limit, an update goes through");
            Assert.That(m_store.GetNotes(m_owner, a), Is.EqualTo("one, changed"));
            Assert.That(m_store.SetNotes(m_owner, a, "one, changed", 2), Is.True, "the same text again is not a refusal");

            Assert.That(m_store.SetNotes(m_owner, c, "three", 2), Is.False);
            Assert.That(m_store.SetNotes(m_owner, b, "   ", 2), Is.True, "an empty note deletes, at the limit too");
            Assert.That(Rows(m_owner), Is.EqualTo(1));
            Assert.That(m_store.SetNotes(m_owner, c, "three", 2), Is.True, "room again");
        }

        [Test]
        public void TheLimitIsPerOwner()
        {
            UUID other = UUID.Random();
            try
            {
                m_store.SetNotes(m_owner, UUID.Random(), "x", 1);
                Assert.That(m_store.SetNotes(m_owner, UUID.Random(), "y", 1), Is.False);
                Assert.That(m_store.SetNotes(other, UUID.Random(), "z", 1), Is.True, "another owner has a limit of its own");
            }
            finally
            {
                Sql("DELETE FROM usernotes WHERE useruuid = '" + other + "'");
            }
        }
    }
}
