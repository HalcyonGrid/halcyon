using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Security;
using Halcyon.IntegrationTests.OperatorTooling;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The key the login throttle counts a name that is no account's by (<see cref="MySQLUserData.ReadNameKey"/>), against a real database: the weight string of each name column's text under the column's own collation is
    /// equal for exactly the spellings <c>username = ? AND lastname = ?</c> matches to one row, and different for different names. The in-process fold (<see cref="NameFold"/>) that stands in where a store has none is held
    /// to the database over the scripts it covers, and its shortfall is measured here, not guessed.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class UserNameKeyTests
    {
        private static MySQLUserData s_users;

        private sealed class TestUserManager : UserProfileManager
        {
            public TestUserManager(MySQLUserData users) : base(null)
            {
                AddPlugin(users);
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        [OneTimeSetUp]
        public void OpenUserData()
        {
            s_users = new MySQLUserData();
            s_users.Initialize(HalcyonDatabase.CoreConnectionString);
        }

        private static string Key(string first, string last)
        {
            return s_users.ReadNameKey(first, last);
        }

        [Test]
        public void TheNameColumnsHaveTheCollationTheKeyIsComputedUnder()
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT column_name, collation_name FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'users' AND column_name IN ('username', 'lastname')", connection))
                using (MySqlDataReader reader = command.ExecuteReader())
                {
                    int seen = 0;
                    while (reader.Read())
                    {
                        Assert.That(reader.GetString(1), Is.EqualTo("utf8mb4_unicode_520_ci"), reader.GetString(0));
                        seen++;
                    }
                    Assert.That(seen, Is.EqualTo(2));
                }
            }
        }

        [Test]
        public void SpellingsTheTableReadsAsOneNameHaveOneKey()
        {
            string key = Key("Grid", "Owner");
            string[] firsts = { "Grid", "grid", "GRID", "Gríd", "grìD", "Gríd", "Grïd  " };
            string[] lasts = { "Owner", "owner", "OWNER", "Öwner", "owñer", "Owner   " };
            foreach (string first in firsts)
                foreach (string last in lasts)
                    Assert.That(Key(first, last), Is.EqualTo(key), first + " " + last);

            Assert.That(Key("Straße", "Test"), Is.EqualTo(Key("STRASSE", "test")), "the sharp s");
            Assert.That(Key("テスト", "x"), Is.EqualTo(Key("てすと", "x")), "katakana and hiragana");
            Assert.That(Key("Ｇrid", "x"), Is.EqualTo(Key("Grid", "x")), "a full-width letter");
        }

        [Test]
        public void DifferentNamesHaveDifferentKeys()
        {
            string key = Key("Grid", "Owner");
            Assert.That(Key("Grid", "Owners"), Is.Not.EqualTo(key));
            Assert.That(Key("Gridd", "Owner"), Is.Not.EqualTo(key));
            Assert.That(Key("Owner", "Grid"), Is.Not.EqualTo(key));
            Assert.That(Key(" Grid", "Owner"), Is.Not.EqualTo(key), "leading space is part of the name");
            Assert.That(Key("GridOwner", ""), Is.Not.EqualTo(key), "the two columns are kept apart");
            Assert.That(Key("Grid", "Owner"), Is.Not.EqualTo(Key("Gri", "dOwner")), "the split between the columns matters");
            Assert.That(Key("\U0001F600", "x"), Is.Not.EqualTo(Key("\U0001F601", "x")), "two emoji");
        }

        [Test]
        public void AKeyIsEqualExactlyWhenTheTableMatchesTheTwoNamesToOneRow()
        {
            // The key against the table's own comparison, for a set of spellings: two names have one key if and only if MySQL calls them equal in the two columns.
            string[] names = { "Grid", "grid", "Gríd", "Grìd", "Gröd", "Grid ", " Grid", "Straße", "Strasse", "Øle", "Ole", "łukasz", "lukasz", "カナ", "かな", "ＡＢ", "AB", "\U0001F600", "\U0001F601", "", "a b", "a  b", "ae", "æ", "þ", "th" };
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                foreach (string a in names)
                    foreach (string b in names)
                    {
                        bool tableEqual = TableEqual(connection, a, b);
                        Assert.That(Key(a, "x") == Key(b, "x"), Is.EqualTo(tableEqual), "[" + a + "] and [" + b + "]");
                    }
            }
        }

        private static bool TableEqual(MySqlConnection connection, string a, string b)
        {
            using (MySqlCommand command = new MySqlCommand("SELECT CONVERT(@a USING utf8mb4) COLLATE utf8mb4_unicode_520_ci = CONVERT(@b USING utf8mb4)", connection))
            {
                command.Parameters.AddWithValue("@a", a);
                command.Parameters.AddWithValue("@b", b);
                return Convert.ToInt32(command.ExecuteScalar()) == 1;
            }
        }

        [Test]
        public void AUserWhoHasTheNameIsFoundByTheSpellingsTheKeyJoins()
        {
            string last = WebsiteAccountTests.UniqueSurname();
            UUID id = WebsiteAccountTests.RegisterLikeTheWebsite("Eve", last, "a password 1", "eve-" + last + "@example.org");
            string key = Key("Eve", last);

            foreach (string first in new[] { "eve", "Éve", "évè", "Eve  " })
            {
                Assert.That(s_users.ReadUserByName(first, last.ToUpperInvariant())?.ID, Is.EqualTo(id), "the table finds " + first);
                Assert.That(Key(first, last.ToUpperInvariant()), Is.EqualTo(key), "and the key is the same");
            }
        }

        [Test]
        public void ABadNameHasNoKeyAndTheManagerFoldsItAndNeverThrows()
        {
            Assert.That(Key("a\ud800", "b"), Is.Null, "half of a surrogate pair: no database key");

            UserProfileManager manager = new TestUserManager(s_users);
            Assert.That(manager.UnknownNameKey("Grid", "Owner"), Does.StartWith("db:"));
            Assert.That(manager.UnknownNameKey("a\ud800", "b"), Does.StartWith("fold:"));
        }

        private sealed class StoreWithoutAKey : MySQLUserData
        {
            public bool Fail;

            public override string ReadNameKey(string user, string last)
            {
                if (Fail)
                    throw new InvalidOperationException("the weight string could not be asked for");
                return null;
            }
        }

        [Test]
        public void TheManagerFallsBackToTheFoldWhenTheStoreHasNoKeyOrTheCallFailsAndNeverThrows()
        {
            foreach (bool fail in new[] { false, true })
            {
                UserProfileManager manager = new TestUserManager(new StoreWithoutAKey { Fail = fail });
                Assert.That(manager.UnknownNameKey("Grid", "Owner"), Is.EqualTo(NameFold.Key("Grid", "Owner")), "fail " + fail);
                Assert.That(manager.UnknownNameKey("gr\u00edd", "OWNER"), Is.EqualTo(NameFold.Key("Grid", "Owner")), "fail " + fail);
            }
        }

        [Test]
        public void TheInProcessFoldJoinsTheSameCharactersTheDatabaseDoes()
        {
            // Every character of the ranges, between a and b, with the letters and digits as company: the characters the database puts under one key and the ones the fold does are the same sets.
            List<string> differences = Differences(new List<(int Start, int End)> { (0x21, 0x7E), (0xA0, 0x24F), (0x370, 0x3FF), (0x400, 0x52F), (0x3041, 0x30FF), (0xFF01, 0xFF9F) });
            TestContext.Out.WriteLine(differences.Count + " characters are grouped differently: " + String.Join(" ", differences));

            // What the fold does not match, measured (NameFold's summary says it): the spacing diacritics of Latin-1 and Greek, and the letters Unicode added after 5.2 (the collation does not fold their case).
            string[] known = { "U+00A8", "U+00B4", "U+0384", "U+0385", "U+037F", "U+03F3", "U+0526", "U+0527", "U+0528", "U+0529", "U+052A", "U+052B", "U+052C", "U+052D", "U+052E", "U+052F" };
            Assert.That(differences.Select(d => d.Substring(0, 6)), Is.SubsetOf(known), "a character the fold had right is now grouped differently");
        }

        private static List<string> Differences(List<(int Start, int End)> ranges)
        {
            List<int> points = new List<int>();
            foreach ((int start, int end) in ranges)
                for (int cp = start; cp <= end; cp++)
                    if (!(cp >= 0xD800 && cp <= 0xDFFF))
                        points.Add(cp);

            Dictionary<int, string> db = new Dictionary<int, string>();
            Dictionary<int, string> fold = new Dictionary<int, string>();
            foreach (int cp in points)
            {
                string text = "a" + char.ConvertFromUtf32(cp) + "b";
                db[cp] = Key(text, "x");
                fold[cp] = NameFold.Key(text, "x");
            }

            ILookup<string, int> byDb = points.ToLookup(cp => db[cp]);
            ILookup<string, int> byFold = points.ToLookup(cp => fold[cp]);
            List<string> bad = new List<string>();
            foreach (int cp in points)
            {
                HashSet<int> same = new HashSet<int>(byDb[db[cp]]);
                if (!same.SetEquals(byFold[fold[cp]]))
                    bad.Add("U+" + cp.ToString("X4") + "(" + (same.Count - 1) + "/" + (byFold[fold[cp]].Count() - 1) + ")");
            }
            return bad;
        }
    }
}
