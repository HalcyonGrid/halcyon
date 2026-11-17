using System;
using System.Collections.Generic;
using System.Linq;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using MySqlConnector;
using NUnit.Framework;
using OpenSim.Data;
using OpenSim.Data.MySQL;
using OpenSim.Data.SimpleDB;
using OpenSim.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Review of brief 42, finding 2: account and region names are still three-byte utf8 columns, and a session that says utf8mb4
    /// compared with a string that holds an emoji is refused by the server (error 1267), which the data layer logged with a
    /// stack trace on every attempt. Such a name cannot be stored, so a lookup for one answers "not found" without a query.
    /// </summary>
    [TestFixture]
    public class NonBmpLookupTests
    {
        private const string Grin = "\U0001F600";

        private sealed class LogCapture : IDisposable
        {
            private readonly Hierarchy m_repository;
            private readonly MemoryAppender m_appender = new MemoryAppender();
            private readonly Level m_previous;

            public LogCapture()
            {
                m_repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(MySQLUserData).Assembly);
                m_previous = m_repository.Root.Level;
                m_appender.ActivateOptions();
                m_repository.Root.AddAppender(m_appender);
                m_repository.Root.Level = Level.All;
                m_repository.Configured = true;
            }

            public List<LoggingEvent> Errors { get { return m_appender.GetEvents().Where(e => e.Level >= Level.Error).ToList(); } }

            public void Dispose()
            {
                m_repository.Root.RemoveAppender(m_appender);
                m_repository.Root.Level = m_previous;
            }
        }

        [Test]
        public void TheServerRefusesAFourByteStringAgainstAThreeByteIdentifierColumnWhichIsWhyTheLookupsAskFirst()
        {
            // The premise, at the ISimpleDB level: error 1267, for = and for LIKE; a string that fits three bytes is fine.
            using (ISimpleDB db = new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString).GetConnection())
            {
                MySqlException equals = Assert.Throws<MySqlException>(() =>
                    db.QueryWithResults("SELECT UUID FROM users WHERE username = ?n", new Dictionary<string, object> { { "?n", "a" + Grin + "b" } }));
                Assert.That(equals.Number, Is.EqualTo(1267));
                MySqlException like = Assert.Throws<MySqlException>(() =>
                    db.QueryWithResults("SELECT regionName FROM regions WHERE regionName LIKE ?n", new Dictionary<string, object> { { "?n", Grin + "%" } }));
                Assert.That(like.Number, Is.EqualTo(1267));
                Assert.That(db.QueryWithResults("SELECT UUID FROM users WHERE username = ?n", new Dictionary<string, object> { { "?n", "café" } }), Is.Empty);
            }
        }

        [TestCase("a\U0001F600b", true)]
        [TestCase("\U0001F600", true)]
        [TestCase("café straße Ж", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void TheHelperSeesAnyCharacterOutsideTheBasicMultilingualPlane(string text, bool cannotMatch)
        {
            Assert.That(IdentifierText.CannotMatchAnIdentifier(text), Is.EqualTo(cannotMatch));
        }

        [Test]
        public void TheHelperSeesALoneSurrogateToo()
        {
            // Built at run time: a lone surrogate in an attribute argument is turned into U+FFFD by the compiler.
            string lone = "a" + new string(new[] { (char)0xD83D }) + "b";

            Assert.That(IdentifierText.CannotMatchAnIdentifier(lone), Is.True);
        }

        [Test]
        public void AnAccountLookupWithAnEmojiIsNotFoundAndLogsNoError()
        {
            MySQLUserData users = new MySQLUserData();
            users.Initialize(HalcyonDatabase.CoreConnectionString);

            using (LogCapture log = new LogCapture())
            {
                Assert.That(users.GetUserByName("a" + Grin + "b", "Doe"), Is.Null);
                Assert.That(users.GetUserByName("Jane", Grin), Is.Null);
                Assert.That(log.Errors, Is.Empty, "no stack trace for a name that cannot exist");
            }
        }

        [Test]
        public void AnAccountLookupWithAnAccentStillFindsTheAccount()
        {
            MySQLUserData users = new MySQLUserData();
            users.Initialize(HalcyonDatabase.CoreConnectionString);
            UserProfileData profile = new UserProfileData
            {
                ID = LibreMetaverse.UUID.Random(),
                FirstName = "Eve",
                PasswordHash = "hash",
                PasswordSalt = "salt",
                HomeLocation = new LibreMetaverse.Vector3(128f, 128f, 30f),
                HomeLookAt = new LibreMetaverse.Vector3(1f, 0f, 0f),
                Created = 1700000000,
            };
            profile.SurName = "Lookup" + profile.ID.ToString().Substring(0, 8);
            users.AddNewUserProfile(profile);

            UserProfileData found = users.GetUserByName("Éve", profile.SurName);

            Assert.That(found, Is.Not.Null);
            Assert.That(found.ID, Is.EqualTo(profile.ID));
        }

        [Test]
        public void ARegionSearchWithAnEmojiFindsNothingAndLogsNoError()
        {
            MySQLGridData grid = new MySQLGridData();
            grid.Initialize(HalcyonDatabase.CoreConnectionString);

            using (LogCapture log = new LogCapture())
            {
                List<RegionProfileData> found = grid.GetRegionsByName(Grin + "abc", 10);
                Assert.That(found, Is.Not.Null, "an empty list, as before the connection said utf8mb4");
                Assert.That(found, Is.Empty);
                Assert.That(grid.GetProfileByString("abc" + Grin), Is.Null);
                Assert.That(log.Errors, Is.Empty);
            }
        }
    }
}
