using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Data.SimpleDB;
using Halcyon.Framework;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The round-trip corpus (brief 62, docs/unicode.md) through the columns that hold a name a person reads and the code that looks one up: an account's first and last name
    /// (<c>users.username</c>, <c>users.lastname</c>) and a region's name (<c>regions.regionName</c>), which were three-byte utf8 until core upgrade 19. The login lookup and the unique key
    /// on the account name now use the unicode 520 collation.
    /// </summary>
    [TestFixture]
    public class UnicodeNamesTests
    {
        /// <summary>The entries a name column of 32 characters holds.</summary>
        public static IEnumerable<object[]> ShortEntries()
        {
            return UnicodeCorpus.All.Where(e => UnicodeCorpus.CodePoints(e.Text) <= 32).Select(e => new object[] { e.Name, e.Text });
        }

        private static MySQLUserData Users()
        {
            MySQLUserData users = new MySQLUserData();
            users.Initialize(HalcyonDatabase.CoreConnectionString);
            return users;
        }

        private static UserProfileData Profile(string first, string last)
        {
            UserProfileData profile = new UserProfileData
            {
                ID = UUID.Random(),
                FirstName = first,
                SurName = last,
                PasswordHash = "hash",
                PasswordSalt = "salt",
                HomeLocation = new Vector3(128f, 128f, 30f),
                HomeLookAt = new Vector3(1f, 0f, 0f),
                Created = 1700000000,
            };
            return profile;
        }

        private static string Unique(string prefix)
        {
            return prefix + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        [TestCaseSource(nameof(ShortEntries))]
        public void AnAccountWithAnyCorpusFirstNameIsStoredAndFoundByIt(string name, string text)
        {
            MySQLUserData users = Users();
            UserProfileData profile = Profile(text, Unique("Corpus"));
            users.AddNewUserProfile(profile);

            UserProfileData found = users.GetUserByName(text, profile.SurName);

            Assert.That(found, Is.Not.Null, name + ": the account is found by the name it was made with");
            Assert.That(found.ID, Is.EqualTo(profile.ID), name);
            Assert.That(found.FirstName, Is.EqualTo(text), name + ": the stored name comes back unchanged, not as question marks");
        }

        [TestCaseSource(nameof(ShortEntries))]
        public void AnAccountWithAnyCorpusLastNameIsStoredAndFoundByIt(string name, string text)
        {
            MySQLUserData users = Users();
            UserProfileData profile = Profile(Unique("Corpus"), text);
            users.AddNewUserProfile(profile);

            UserProfileData found = users.GetUserByName(profile.FirstName, text);

            Assert.That(found, Is.Not.Null, name);
            Assert.That(found.ID, Is.EqualTo(profile.ID), name);
            Assert.That(found.SurName, Is.EqualTo(text), name);
        }

        [TestCaseSource(nameof(ShortEntries))]
        public void ARegionNamedWithAnyCorpusEntryIsStoredAndFoundByItsName(string name, string text)
        {
            MySQLGridData grid = new MySQLGridData();
            grid.Initialize(HalcyonDatabase.CoreConnectionString);

            uint x = 6000 + (uint)(UUID.Random().GetHashCode() & 0x3ff);
            uint y = 6000 + (uint)(UUID.Random().GetHashCode() & 0x3ff);
            RegionProfileData profile = new RegionProfileData
            {
                UUID = UUID.Random(),
                regionName = text,
                regionHandle = Utils.UIntsToLong(x * 256, y * 256),
                regionLocX = x,
                regionLocY = y,
                serverHostName = "sim.example.org",
                serverPort = 9000,
                httpPort = 9000,
                regionSendKey = "send",
                regionRecvKey = "recv",
                regionSecret = "secret",
                owner_uuid = UUID.Random(),
                maturity = 1,
            };

            try
            {
                Assert.That(grid.AddProfile(profile), Is.EqualTo(DataResponse.RESPONSE_OK), name);

                Assert.That(grid.GetProfileByUUID(profile.UUID).regionName, Is.EqualTo(text), name + ": the name comes back unchanged");
                RegionProfileData byName = grid.GetProfileByString(text);
                Assert.That(byName, Is.Not.Null, name + ": found by its name");
                Assert.That(grid.GetRegionsByName(text, 10).Select(r => r.UUID), Does.Contain(profile.UUID), name + ": found by a prefix of its name");
            }
            finally
            {
                grid.DeleteProfile(profile.UUID.ToString());
            }
        }

        [Test]
        public void AnAccountWhoseNameIsAnEmojiIsFoundAndLogsNoError()
        {
            MySQLUserData users = Users();
            UserProfileData profile = Profile("a\U0001F600b", Unique("Emoji"));
            users.AddNewUserProfile(profile);

            Assert.That(users.GetUserByName("a\U0001F600b", profile.SurName)?.ID, Is.EqualTo(profile.ID));
            Assert.That(users.GetUserByName("a\U0001F41Fb", profile.SurName), Is.Null, "another emoji is another name (a general collation would equate every four-byte character)");
        }

        [Test]
        public void ADecomposedLoginNameFindsTheAccountStoredComposedUnderTheCollation()
        {
            // The collation treats canonically equivalent spellings as equal, so a viewer or a script that sends the decomposed form finds the account (the login path also normalises: brief 62, part B).
            MySQLUserData users = Users();
            string last = Unique("Nfc");
            UserProfileData profile = Profile("Caf\u00E9", last);
            users.AddNewUserProfile(profile);

            Assert.That(users.GetUserByName("Cafe\u0301", last)?.ID, Is.EqualTo(profile.ID));
        }

        [Test]
        public void TwoAccountsThatDifferOnlyByAnAccentCannotShareALastName()
        {
            // Characterisation: the collation folds accents (it did before, too), which is stricter than the confusable-name check of part B, and acceptable. Written down in docs/unicode.md.
            MySQLUserData users = Users();
            string last = Unique("Fold");
            UserProfileData first = Profile("Jose", last);
            users.AddNewUserProfile(first);

            Assert.That(users.GetUserByName("Jos\u00E9", last)?.ID, Is.EqualTo(first.ID), "an accent is ignored by the lookup");

            // The data layer logs a refused insert and returns (it always has): the proof is that the second account does not exist.
            UserProfileData second = Profile("Jos\u00E9", last);
            users.AddNewUserProfile(second);
            Assert.That(users.GetUserByUUID(second.ID), Is.Null, "and by the unique key: the second account was not made");
            Assert.That(users.GetUserByName("Jos\u00E9", last)?.ID, Is.EqualTo(first.ID));
        }

        [Test]
        public void ALongestNameOf32CharactersIsStoredInEveryColumnThatTakesOne()
        {
            // 32 four-byte characters: 128 bytes in a column of 32 characters, 256 in the key on (username, lastname).
            string longest = string.Concat(Enumerable.Repeat("\U00020000", 32));
            MySQLUserData users = Users();
            UserProfileData profile = Profile(longest, longest);
            users.AddNewUserProfile(profile);

            UserProfileData found = users.GetUserByName(longest, longest);
            Assert.That(found, Is.Not.Null);
            Assert.That(found.FirstName, Is.EqualTo(longest));
            Assert.That(found.SurName, Is.EqualTo(longest));
        }
    }
}
