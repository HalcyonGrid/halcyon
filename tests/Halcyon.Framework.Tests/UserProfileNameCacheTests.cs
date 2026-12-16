using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Framework.Communications;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The by-name lookups of <see cref="UserProfileManager"/> use the name cache only for a spelling the user table would match to the cached account for certain (a review of 2026-12-16): the requested first and last name,
    /// composed and with the trailing spaces cut, are ordinally equal to the cached account's own. Every other spelling asks storage, which decides, so a login's answer, and the account the throttle counts it by, does not depend
    /// on what the cache holds. The stand-in storage here compares names as the user table does for the characters these tests use: ASCII letters without regard to case, trailing spaces ignored, everything else exactly.
    /// </summary>
    [TestFixture]
    public class UserProfileNameCacheTests
    {
        public class Store : DispatchProxy
        {
            public readonly List<UserProfileData> Accounts = new List<UserProfileData>();
            public int NameReads;

            /// <summary>The user table's comparison of two name parts, for the characters the tests use.</summary>
            public static bool Same(string a, string b)
            {
                a = (a ?? String.Empty).TrimEnd(' ');
                b = (b ?? String.Empty).TrimEnd(' ');
                if (a.Length != b.Length)
                    return false;
                for (int i = 0; i < a.Length; i++)
                {
                    bool letters = a[i] < 128 && b[i] < 128 && Char.IsLetter(a[i]) && Char.IsLetter(b[i]);
                    if (letters ? Char.ToLowerInvariant(a[i]) != Char.ToLowerInvariant(b[i]) : a[i] != b[i])
                        return false;
                }
                return true;
            }

            protected override object Invoke(MethodInfo method, object[] args)
            {
                switch (method.Name)
                {
                    case "ReadUserByName":
                    case "GetUserByName":
                        NameReads++;
                        return Accounts.FirstOrDefault(a => Same(a.FirstName, (string)args[0]) && Same(a.SurName, (string)args[1]));
                    case "ReadUserByUUID":
                    case "GetUserByUUID":
                        return Accounts.FirstOrDefault(a => a.ID == (UUID)args[0]);
                    default:
                        return method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
                }
            }
        }

        private sealed class Users : UserProfileManager
        {
            public Users(IUserDataPlugin plugin, UserDataCaching caching) : base(null, caching) { AddPlugin(plugin); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        private static UserDataCaching[] Cachings()
        {
            return new[] { UserDataCaching.Region, UserDataCaching.UserServer(60) };
        }

        /// <summary>The two by-name lookups a login and the user server's name queries make.</summary>
        private static readonly (string Name, Func<UserProfileManager, string, string, UserProfileData> Look)[] Lookups =
        {
            ("LookUpUserProfile", (users, first, last) => users.LookUpUserProfile(first, last, false, out _)),
            ("GetUserProfile", (users, first, last) => users.GetUserProfile(first, last, false)),
        };

        private static (Users Users, Store Store, UserProfileData Account) Make(UserDataCaching caching, string first = "Grid", string last = "Owner")
        {
            IUserDataPlugin plugin = DispatchProxy.Create<IUserDataPlugin, Store>();
            Store store = (Store)(object)plugin;
            UserProfileData account = new UserProfileData { ID = UUID.Random(), FirstName = first, SurName = last };
            store.Accounts.Add(account);
            return (new Users(plugin, caching), store, account);
        }

        /// <summary>A manager over the same storage that has never seen the account: what the answer is with a cold cache.</summary>
        private static Users Cold(Store store, UserDataCaching caching)
        {
            return new Users((IUserDataPlugin)(object)store, caching);
        }

        private static void Warm(Users users, Store store, string first = "Grid", string last = "Owner")
        {
            Assert.That(users.LookUpUserProfile(first, last, false, out _), Is.Not.Null, "the cache is warmed by an exact lookup");
            store.NameReads = 0;
        }

        // The spellings the database does not match to the account "Grid Owner" (and "Sam Owner") and the cache used to.
        private static IEnumerable<TestCaseData> OddSpellings()
        {
            foreach (UserDataCaching caching in Cachings())
                foreach (var lookup in Lookups)
                {
                    string kind = (caching.IsUserServer ? "user server " : "region ") + lookup.Name;
                    yield return new TestCaseData(caching, lookup.Look, "Grid", "Owner", "Grid Owner", "").SetName("TheFullNameInTheFirstNameAlone_" + kind);
                    yield return new TestCaseData(caching, lookup.Look, "Grid", "Owner", " Grid", "Owner").SetName("ALeadingSpace_" + kind);
                    yield return new TestCaseData(caching, lookup.Look, "Grid", "Owner", "Grid", " Owner").SetName("ALeadingSpaceInTheLastName_" + kind);
                    yield return new TestCaseData(caching, lookup.Look, "Grid", "Owner", "Grıd", "Owner").SetName("ADotlessIForAnI_" + kind);
                    yield return new TestCaseData(caching, lookup.Look, "Sam", "Owner", "ſam", "Owner").SetName("ALongSForAnS_" + kind);
                }
        }

        [TestCaseSource(nameof(OddSpellings))]
        public void ASpellingTheDatabaseDoesNotMatchGetsTheAnswerOfAColdCacheWhateverTheCacheHolds(UserDataCaching caching, Func<UserProfileManager, string, string, UserProfileData> look,
            string accountFirst, string accountLast, string first, string last)
        {
            (Users users, Store store, UserProfileData account) = Make(caching, accountFirst, accountLast);
            Warm(users, store, accountFirst, accountLast);

            UserProfileData warm = look(users, first, last);
            int asked = store.NameReads;
            UserProfileData cold = look(Cold(store, caching), first, last);

            Assert.That(asked, Is.GreaterThan(0), "storage was asked, not the cache");
            Assert.That(warm?.ID, Is.EqualTo(cold?.ID), "the same answer as with a cold cache");
            Assert.That(warm, Is.Null, "the database does not match this spelling to the account");
        }

        [Test]
        public void AnExactSpellingIsAnsweredByTheCacheAndStorageIsNotAsked([ValueSource(nameof(Cachings))] UserDataCaching caching)
        {
            foreach (var lookup in Lookups)
            {
                (Users users, Store store, UserProfileData account) = Make(caching);
                Warm(users, store);

                Assert.That(lookup.Look(users, "Grid", "Owner")?.ID, Is.EqualTo(account.ID), lookup.Name);
                Assert.That(lookup.Look(users, "Grid ", "Owner  ")?.ID, Is.EqualTo(account.ID), lookup.Name + ": trailing spaces are ignored by the table, so the cache may answer");
                Assert.That(store.NameReads, Is.EqualTo(0), lookup.Name + ": storage was not asked");
            }
        }

        [Test]
        public void ADecomposedSpellingOfAComposedNameIsAnsweredByTheCache([ValueSource(nameof(Cachings))] UserDataCaching caching)
        {
            (Users users, Store store, UserProfileData account) = Make(caching, "René", "Owner");   // composed e with acute
            Warm(users, store, "René", "Owner");

            Assert.That(users.LookUpUserProfile("René", "Owner", false, out _)?.ID, Is.EqualTo(account.ID), "the same name once composed");
            Assert.That(store.NameReads, Is.EqualTo(0));
        }

        [Test]
        public void ACaseVariantAsksStorageAndGetsTheAccountWhenStorageSaysSo([ValueSource(nameof(Cachings))] UserDataCaching caching)
        {
            foreach (var lookup in Lookups)
            {
                (Users users, Store store, UserProfileData account) = Make(caching);
                Warm(users, store);

                UserProfileData found = lookup.Look(users, "GRID", "owner");

                Assert.That(found?.ID, Is.EqualTo(account.ID), lookup.Name);
                Assert.That(store.NameReads, Is.EqualTo(1), lookup.Name + ": one question to storage");
            }
        }

        [Test]
        public void ACaseVariantOfAnAccountStorageDoesNotHaveIsNotTheCachedAccount([ValueSource(nameof(Cachings))] UserDataCaching caching)
        {
            (Users users, Store store, UserProfileData account) = Make(caching);
            Warm(users, store);
            store.Accounts.Clear();   // the account is gone from storage, the cache does not know yet

            Assert.That(users.LookUpUserProfile("GRID", "OWNER", false, out bool answered), Is.Null, "storage decides");
            Assert.That(answered, Is.True);
            Assert.That(users.LookUpUserProfile("Grid", "Owner", false, out _)?.ID, Is.EqualTo(account.ID), "the exact spelling is still the cache's until it expires, as before");
        }

        [Test]
        public void ATemporaryProfileIsStillFoundByNameFromTheCacheInAnySpellingItHadBefore()
        {
            UserDataCaching caching = UserDataCaching.Region;   // bots and local users exist in a region only; the user server's name index answers for stored profiles alone
            foreach (var lookup in Lookups)
            {
                (Users users, Store store, _) = Make(caching);
                UUID bot = UUID.Random();
                users.AddTemporaryUserProfile(new UserProfileData { ID = bot, FirstName = "Botty", SurName = "Resident" });

                Assert.That(lookup.Look(users, "Botty", "Resident")?.ID, Is.EqualTo(bot), lookup.Name);
                Assert.That(lookup.Look(users, "BOTTY", "resident")?.ID, Is.EqualTo(bot), lookup.Name + ": a bot is in no storage, so the cache is the only answer, as before");
                Assert.That(store.NameReads, Is.EqualTo(0), lookup.Name);
            }
        }

        [Test]
        public void ALocalProfileIsStillFoundByNameFromTheCacheInAnySpellingItHadBefore()
        {
            foreach (var lookup in Lookups)
            {
                (Users users, Store store, UserProfileData account) = Make(UserDataCaching.Region);
                Warm(users, store);
                users.MakeLocalUser(account.ID);
                store.NameReads = 0;

                Assert.That(lookup.Look(users, "Grid", "Owner")?.ID, Is.EqualTo(account.ID), lookup.Name);
                Assert.That(lookup.Look(users, "GRID", "OWNER")?.ID, Is.EqualTo(account.ID), lookup.Name + ": a region's local user is answered from the cache, as before");
                Assert.That(store.NameReads, Is.EqualTo(0), lookup.Name);
            }
        }
    }
}
