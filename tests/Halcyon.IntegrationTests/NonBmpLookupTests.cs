using System;
using System.Collections.Generic;
using System.Linq;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Data.SimpleDB;
using Halcyon.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Review of brief 42, finding 2: account and region names were three-byte utf8 columns, and a session that says utf8mb4 compared with a string that holds an emoji was refused by
    /// the server (error 1267), which the data layer logged with a stack trace on every attempt, so a lookup for one answered "not found" without a query. Core upgrade 19 (brief 62)
    /// made the name columns utf8mb4 (the corpus of names is in <see cref="UnicodeNamesTests"/>); the helper stays for the columns that are still three-byte identifiers, the email address.
    /// </summary>
    [TestFixture]
    public class NonBmpLookupTests
    {
        private const string Grin = "\U0001F600";

        [Test]
        public void TheServerTakesAFourByteStringAgainstTheNameColumnsSinceCoreUpgrade19()
        {
            // Account names and region names are utf8mb4 now (core upgrade 19, brief 62): the session's utf8mb4 string is compared with them as with any resident text, where it was
            // error 1267 (illegal mix of collations) against the three-byte columns, for = and for LIKE.
            using (ISimpleDB db = new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString).GetConnection())
            {
                Assert.That(db.QueryWithResults("SELECT UUID FROM users WHERE username = ?n", new Dictionary<string, object> { { "?n", "a" + Grin + "b" } }), Is.Empty);
                Assert.That(db.QueryWithResults("SELECT regionName FROM regions WHERE regionName LIKE ?n", new Dictionary<string, object> { { "?n", Grin + "%" } }), Is.Empty);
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
    }
}
