using System;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Data.SimpleDB;
using Halcyon.Framework;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The user table's lookups against the real MySQL (handoff brief 123 item L3): a lookup of an account that is not there answers null, a lookup that could not be made is not taken for it, and a name can be in the
    /// table once whatever the code above it does, because the table's unique key is on the same collation as the lookup.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class UserLookupFailureDataTests
    {
        private MySQLUserData m_users;

        [OneTimeSetUp]
        public void SetUp()
        {
            m_users = new MySQLUserData();
            m_users.Initialize(HalcyonDatabase.CoreConnectionString);
        }

        /// <summary>A data layer whose database goes away after it started: its connection factory now points at a port nobody listens on.</summary>
        private static MySQLUserData Broken()
        {
            MySQLUserData broken = new MySQLUserData();
            broken.Initialize(HalcyonDatabase.CoreConnectionString);
            typeof(MySQLUserData).GetField("_connFactory", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(broken, new ConnectionFactory("MySQL", "Server=127.0.0.1;Port=1;Database=none;User ID=none;Password=none;Connection Timeout=2;"));
            return broken;
        }

        private UserProfileData NewAccount(string first, string last)
        {
            UserProfileData profile = new UserProfileData
            {
                ID = UUID.Random(),
                FirstName = first,
                SurName = last,
                PasswordHash = "hash",
                PasswordSalt = "salt",
                HomeRegionX = 1000,
                HomeRegionY = 1000,
                HomeLocation = new Vector3(128f, 128f, 30f),
                HomeLookAt = new Vector3(1f, 0f, 0f),
                Created = 1700000000,
            };
            m_users.AddNewUserProfile(profile);
            return profile;
        }

        [Test]
        public void AnAgentLookedUpByAnUnknownNameIsNullAndNotAnError()
        {
            Assert.That(m_users.GetAgentByName("Nobody" + UUID.Random().ToString().Substring(0, 8), "Here"), Is.Null, "an unknown name has no agent: an answer, not a null reference");
        }

        [Test]
        public void AnAgentLookedUpByNameWhoseDatabaseDoesNotAnswerIsNullForTheNullableCall()
        {
            Assert.That(Broken().GetAgentByName("Ada", "Resident"), Is.Null);
        }

        [Test]
        public void TheNullableLookupsAreAsTheyWereWhenTheDatabaseDoesNotAnswer()
        {
            MySQLUserData broken = Broken();

            Assert.That(broken.GetUserByName("Ada", "Resident"), Is.Null);
            Assert.That(broken.GetUserByUUID(UUID.Random()), Is.Null);
        }

        [Test]
        public void TheStrictLookupsSayNullForAnAccountThatIsNotThereAndThrowWhenTheDatabaseDoesNotAnswer()
        {
            UserProfileData account = NewAccount("Strict" + UUID.Random().ToString().Substring(0, 8), "Resident");

            Assert.That(m_users.ReadUserByName(account.FirstName, "Resident")?.ID, Is.EqualTo(account.ID));
            Assert.That(m_users.ReadUserByName("Nobody" + UUID.Random().ToString().Substring(0, 8), "Here"), Is.Null, "no such account is an answer");
            Assert.That(m_users.ReadUserByName("Half\ud83d", "Resident"), Is.Null, "half of a surrogate pair is no name");
            Assert.That(m_users.ReadUserByUUID(UUID.Random()), Is.Null);
            Assert.That(m_users.ReadPickerResults(UUID.Random(), "Strict"), Is.Not.Empty);
            Assert.That(m_users.ReadPickerResults(UUID.Random(), "  "), Is.Empty, "nothing to search for finds nothing");
            Assert.That(m_users.GetAgentByName(account.FirstName, "Resident"), Is.Null, "an account with no agent row has no agent");

            MySQLUserData broken = Broken();
            Assert.That(() => broken.ReadUserByName("Ada", "Resident"), Throws.Exception);
            Assert.That(() => broken.ReadUserByUUID(UUID.Random()), Throws.Exception);
            Assert.That(() => broken.ReadPickerResults(UUID.Random(), "Ada"), Throws.Exception);
            Assert.That(broken.GeneratePickerResults(UUID.Random(), "Ada"), Is.Empty, "the nullable search says an empty list, as it did");
        }

        [Test]
        public void TheUniqueKeyOfTheUserTableAloneRefusesASecondAccountOfTheSameName()
        {
            // What decides whether a failed name lookup that read as "free" could have made a duplicate: the key is on the columns' own collation, so a name that differs only in case or in the accents' composition is the same
            // name to the key as it is to the lookup, and the second insert is refused by the database whatever the code above it believed.
            string first = "Dup" + UUID.Random().ToString().Substring(0, 8);
            UserProfileData one = NewAccount(first, "Resident");

            UserProfileData two = NewAccount(first.ToUpperInvariant(), "RESIDENT");

            Assert.That(m_users.GetUserByUUID(one.ID), Is.Not.Null);
            Assert.That(m_users.GetUserByUUID(two.ID), Is.Null, "the second account was not stored");
            Assert.That(m_users.GetUserByName(first, "Resident").ID, Is.EqualTo(one.ID));
        }
    }
}
