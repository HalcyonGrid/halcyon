using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Data.Inventory.MySQL;
using Halcyon.Database;
using Halcyon.IntegrationTests.OperatorTooling;
using Halcyon.Security;
using LibreMetaverse;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using XmlRpcCore;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Argon2id password storage (ADR 0021, handoff brief 13) against MySQL: the real user data layer, the real user manager and the real
    /// login service's check, with accounts written the way a website toolkit writes them (WebsiteAccountTests' helpers). The canaries in
    /// WebsiteAccountTests still pass unchanged; these are the new behaviour.
    /// </summary>
    [TestFixture]
    public class PasswordStorageTests
    {
        private const string Password = "p4ss-wörd 密码";

        private static MySQLUserData s_users;

        /// <summary>The user manager of the user server: real storage, cheap Argon2id so the tests are quick.</summary>
        private sealed class TestUserManager : UserProfileManager
        {
            public TestUserManager(MySQLUserData users, Argon2Settings settings) : base(null)
            {
                AddPlugin(users);
                Passwords = new PasswordVerifier(new Argon2idHasher(settings));
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        /// <summary>The grid's login service, with a way to run its XML-RPC authentication step.</summary>
        private sealed class TestLoginService : LoginService
        {
            public TestLoginService(UserProfileManager manager) : base(manager, null, null, null, null) { }
            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }

            /// <summary>What the XML-RPC login does first: look the account up, check the password.</summary>
            public bool LogIn(string first, string last, string passwordAsSent, out PasswordOutcome outcome)
            {
                Hashtable data = new Hashtable { { "passwd", passwordAsSent } };
                XmlRpcRequest request = new XmlRpcRequest("login_to_simulator", new ArrayList { data });
                return TryAuthenticateXmlRpcLogin(request, first, last, out _, out outcome);
            }

            public bool LogIn(string first, string last, string passwordAsSent)
            {
                return LogIn(first, last, passwordAsSent, out _);
            }
        }

        private static Argon2Settings Cheap(int memoryKib = 256, int iterations = 1, bool allowLegacy = true)
        {
            return new Argon2Settings { MemoryKib = memoryKib, Iterations = iterations, Parallelism = 1, MaxConcurrent = 4, AllowLegacyHashes = allowLegacy };
        }

        private sealed class Account
        {
            public UUID Id;
            public string First = "Pw";
            public string Last;
        }

        [OneTimeSetUp]
        public void OpenUserData()
        {
            s_users = new MySQLUserData();
            s_users.Initialize(HalcyonDatabase.CoreConnectionString);
        }

        private static string Md5(string text)
        {
            return Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        }

        private static string AsViewerSends(string password)
        {
            return "$1$" + Md5(password);
        }

        /// <summary>An account as the website registers it.</summary>
        private static Account Register(string password = Password)
        {
            string last = WebsiteAccountTests.UniqueSurname();
            UUID id = WebsiteAccountTests.RegisterLikeTheWebsite("Pw", last, password, "pw-" + last + "@example.org");
            return new Account { Id = id, Last = last };
        }

        private sealed class Row
        {
            public string Hash, Salt, Hash2, Marker;
            public int? Scheme;
        }

        private static Row ReadRow(Account account)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(
                    "SELECT passwordHash, passwordSalt, passwordHash2, passwordScheme, passwordMarker FROM users WHERE UUID = @id", connection))
                {
                    command.Parameters.AddWithValue("@id", account.Id.ToString());
                    using (MySqlDataReader r = command.ExecuteReader())
                    {
                        Assert.That(r.Read(), Is.True);
                        return new Row
                        {
                            Hash = r.GetString(0),
                            Salt = r.GetString(1),
                            Hash2 = r.IsDBNull(2) ? null : r.GetString(2),
                            Scheme = r.IsDBNull(3) ? (int?)null : r.GetInt32(3),
                            Marker = r.IsDBNull(4) ? null : r.GetString(4),
                        };
                    }
                }
            }
        }

        private static void Sql(string sql, Account account, params (string Name, object Value)[] more)
        {
            var all = new List<(string, object)> { ("@id", account.Id.ToString()) };
            all.AddRange(more);
            WebsiteAccountTests.Execute(sql, all.ToArray());
        }

        /// <summary>What the website writes to reset a password (ConfirmReset.aspx.vb).</summary>
        private static void WebsiteResets(Account account, string newPassword, string salt = "")
        {
            Sql("UPDATE users SET passwordHash = @h, passwordSalt = @s WHERE UUID = @id", account,
                ("@h", WebsiteAccountTests.WebsiteHash(newPassword, salt)), ("@s", salt));
        }

        private static TestLoginService Login(Argon2Settings settings = null)
        {
            return new TestLoginService(new TestUserManager(s_users, settings ?? Cheap()));
        }

        private static void AssertUpgraded(Account account, string expectedLegacyHash)
        {
            Row row = ReadRow(account);
            Assert.That(row.Hash, Has.Length.EqualTo(32).And.Match("^[0-9a-f]{32}$"), "the placeholder keeps Length(passwordHash) > 31 true");
            Assert.That(row.Hash, Is.Not.EqualTo(expectedLegacyHash), "the legacy hash is gone from the old column");
            Assert.That(row.Marker, Is.EqualTo(row.Hash), "passwordMarker records the placeholder");
            Assert.That(row.Hash2, Does.StartWith("$argon2id$v=19$m="));
            Assert.That(row.Scheme, Is.EqualTo(1));
        }

        // ---- the upgrade ----

        [Test]
        public void ALegacyLoginUpgradesTheRowAndTheNextLoginUsesArgon2id()
        {
            Account account = Register();
            string legacyHash = ReadRow(account).Hash;
            Assert.That(ReadRow(account).Hash2, Is.Null, "a website registered it: no Argon2id yet");
            TestLoginService login = Login();

            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends(Password)), Is.True);

            AssertUpgraded(account, legacyHash);
            Assert.That(ReadRow(account).Salt, Is.EqualTo(""), "the salt is not touched");
            string stored = ReadRow(account).Hash2;

            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends(Password)), Is.True, "second login");
            Assert.That(login.LogIn(account.First, account.Last, Password), Is.True, "and in plain text");
            Assert.That(ReadRow(account).Hash2, Is.EqualTo(stored), "an Argon2id login writes nothing");
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends("wrong")), Is.False);
        }

        [Test]
        public void TheOldHashNoLongerLogsAnUpgradedAccountIn()
        {
            Account account = Register();
            string legacyHash = ReadRow(account).Hash;
            TestLoginService login = Login();
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends(Password)), Is.True);

            Assert.That(login.LogIn(account.First, account.Last, "$1$" + legacyHash), Is.False);
        }

        [Test]
        public void AFailedLoginChangesNothing()
        {
            Account account = Register();
            Row before = ReadRow(account);

            Assert.That(Login().LogIn(account.First, account.Last, AsViewerSends("wrong")), Is.False);

            Row after = ReadRow(account);
            Assert.That(after.Hash, Is.EqualTo(before.Hash));
            Assert.That(after.Hash2, Is.Null);
            Assert.That(after.Marker, Is.Null);
        }

        [Test]
        public void TheLoginThrottleCountsAnAccountWhateverAccentAndCaseTheNameIsWrittenIn()
        {
            // Review F3: the users table's collation reads "Eve" and "Éve" as one name, so the throttle must not count them apart.
            string last = WebsiteAccountTests.UniqueSurname();
            UUID id = WebsiteAccountTests.RegisterLikeTheWebsite("Eve", last, Password, "eve-" + last + "@example.org");
            TestLoginService login = Login();

            string[] firsts = { "Eve", "eve", "EVE", "Éve", "évè", "  Eve " };
            foreach (string first in firsts)
            {
                UserProfileData found = login.GetTheUser(first.Trim(), last.ToUpperInvariant());
                Assert.That(found?.ID, Is.EqualTo(id), "the database resolves " + first + " to the account");
                Assert.That(LoginSubject.For(found?.ID.Guid, first + " " + last), Is.EqualTo(LoginSubject.ForAccount(id.Guid)), first);
            }

            UserProfileData nobody = login.GetTheUser("Eve", last + "zz");
            Assert.That(nobody, Is.Null);
            Assert.That(LoginSubject.For(nobody?.ID.Guid, "Eve " + last + "zz"), Is.EqualTo(LoginSubject.ForName("  eve " + last + "ZZ")), "an unknown name is counted by its spelling");
        }

        [Test]
        public void ASaltedLegacyAccountUpgradesAndKeepsItsSalt()
        {
            Account account = Register();
            WebsiteResets(account, Password, "0123abcd0123abcd0123abcd0123abcd");
            string legacyHash = ReadRow(account).Hash;

            Assert.That(Login().LogIn(account.First, account.Last, AsViewerSends(Password)), Is.True);

            AssertUpgraded(account, legacyHash);
            Assert.That(ReadRow(account).Salt, Is.EqualTo("0123abcd0123abcd0123abcd0123abcd"));
        }

        // ---- external writers ----

        [Test]
        public void AWebsiteResetAfterTheUpgradeTakesEffectAtOnce()
        {
            Account account = Register();
            TestLoginService login = Login();
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends("original")), Is.False, "(sanity: not the password yet)");
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends(Password)), Is.True);
            string firstArgon = ReadRow(account).Hash2;

            WebsiteResets(account, "brand new password");

            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends("brand new password")), Is.True, "the new password works immediately");
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends(Password)), Is.False, "the old one is gone: never two valid");
            Row row = ReadRow(account);
            Assert.That(row.Hash2, Is.Not.EqualTo(firstArgon), "the stale Argon2id hash was replaced");
            Assert.That(row.Marker, Is.EqualTo(row.Hash), "upgraded again");
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends("brand new password")), Is.True);
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends(Password)), Is.False);
        }

        [Test]
        public void AResetBetweenReadingAndWritingIsNotOverwritten()
        {
            // The conditional UPDATE: the row was read, then a website reset the password, then the upgrade for the old one arrives.
            Account account = Register();
            string legacyHash = ReadRow(account).Hash;
            WebsiteResets(account, "the website's choice");

            bool stored = s_users.UpgradeLegacyPassword(account.Id, legacyHash, "$argon2id$v=19$m=256,t=1,p=1$c29tZXNhbHRzb21lc2FsdA$c29tZWhhc2hzb21laGFzaHNvbWVoYXNoc29tZWhhc2g", PasswordVerifier.NewPlaceholder());

            Assert.That(stored, Is.False, "no row matched");
            Row row = ReadRow(account);
            Assert.That(row.Hash2, Is.Null);
            Assert.That(row.Hash, Is.EqualTo(WebsiteAccountTests.WebsiteHash("the website's choice", "")));
            Assert.That(Login().LogIn(account.First, account.Last, AsViewerSends("the website's choice")), Is.True);
        }

        [Test]
        public void ABlockedAccountIsBlockedBeforeAndAfterTheUpgrade()
        {
            Account account = Register();
            TestLoginService login = Login();
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends(Password)), Is.True);

            Sql("UPDATE users SET passwordSalt = email WHERE UUID = @id", account);   // the website's "Block Account"
            PasswordOutcome outcome;
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends(Password), out outcome), Is.False, "even with the right password");
            Assert.That(outcome, Is.EqualTo(PasswordOutcome.Blocked));

            Sql("UPDATE users SET passwordSalt = '' WHERE UUID = @id", account);      // "Unblock"
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends(Password)), Is.True);

            Sql("UPDATE users SET passwordHash = 'NoPass' WHERE UUID = @id", account);
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends(Password), out outcome), Is.False);
            Assert.That(outcome, Is.EqualTo(PasswordOutcome.Blocked));
            Assert.That(login.LogIn(account.First, account.Last, "$1$NoPass"), Is.False);
        }

        [Test]
        public void ABlockedAccountCannotUseAWebLoginKeyEither()
        {
            Account account = Register();
            // The key is the stored one: the login checks the column, not the copy of the profile it was handed (brief 123 item C3 stage 0).
            UUID key = UUID.Random();
            Sql("UPDATE users SET webLoginKey = @key WHERE UUID = @id", account, ("@key", key.ToString()));
            UserProfileData profile = s_users.GetUserByUUID(account.Id);
            TestLoginService login = Login();

            Assert.That(login.AuthenticateUser(profile, key), Is.True);

            Sql("UPDATE users SET passwordSalt = email WHERE UUID = @id", account);
            profile = s_users.GetUserByUUID(account.Id);
            Assert.That(login.AuthenticateUser(profile, key), Is.False);
        }

        [Test]
        public void StatsDoNotCountADifferentlyCasedSaltAsBlocked()
        {
            PasswordStats before = s_users.GetPasswordStats();
            Account account = Register();
            Sql("UPDATE users SET passwordSalt = UPPER(email) WHERE UUID = @id", account);

            PasswordStats after = s_users.GetPasswordStats();

            Assert.That(after.Blocked - before.Blocked, Is.EqualTo(0), "the verifier compares exactly, so such an account is not blocked");
            Assert.That(after.LegacyOnly - before.LegacyOnly, Is.EqualTo(1));
        }

        // ---- pass the hash ----

        [Test]
        public void TheStoredHashIsNotACredential()
        {
            Account account = Register();
            WebsiteResets(account, Password, "feedface0feedface0feedface0feedf");   // a salted legacy account
            Row salted = ReadRow(account);
            TestLoginService login = Login();

            Assert.That(login.LogIn(account.First, account.Last, "$1$" + salted.Hash), Is.False, "the legacy hash of a salted account");
            Assert.That(login.LogIn(account.First, account.Last, salted.Hash), Is.False);

            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends(Password)), Is.True);   // upgrade it
            Row upgraded = ReadRow(account);

            Assert.That(login.LogIn(account.First, account.Last, "$1$" + upgraded.Hash), Is.False, "the placeholder");
            Assert.That(login.LogIn(account.First, account.Last, upgraded.Hash), Is.False);
            Assert.That(login.LogIn(account.First, account.Last, upgraded.Hash2), Is.False, "the Argon2id string");
            Assert.That(login.LogIn(account.First, account.Last, "$1$" + upgraded.Hash2), Is.False);
            Assert.That(login.LogIn(account.First, account.Last, "$1$" + salted.Hash), Is.False, "the old legacy hash, after the upgrade");
        }

        [Test]
        public void ASaltedRowDoesNotAcceptMd5OfThePasswordAsItsStoredValue()
        {
            Account account = Register();
            Sql("UPDATE users SET passwordHash = @h, passwordSalt = 'somesalt' WHERE UUID = @id", account, ("@h", Md5(Password)));
            TestLoginService login = Login();

            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends(Password)), Is.False);
            Assert.That(login.LogIn(account.First, account.Last, Password), Is.False);
            Assert.That(login.LogIn(account.First, account.Last, "$1$" + Md5(Password)), Is.False);
            Assert.That(ReadRow(account).Hash2, Is.Null);
        }

        [Test]
        public void AnUnsaltedLegacyRowVerifiesAndUpgrades()
        {
            Account account = Register();
            Sql("UPDATE users SET passwordHash = @h, passwordSalt = '' WHERE UUID = @id", account, ("@h", Md5(Password)));   // md5(password), no salt
            TestLoginService login = Login();

            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends("wrong")), Is.False);
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends(Password)), Is.True);

            AssertUpgraded(account, Md5(Password));
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends(Password)), Is.True);
            Assert.That(login.LogIn(account.First, account.Last, "$1$" + Md5(Password)), Is.True, "(the same thing: md5(password) is what the viewer sends)");
            Assert.That(login.LogIn(account.First, account.Last, Password), Is.True);
        }

        // ---- rehash, concurrency ----

        [Test]
        public void ParametersThatRiseAreAppliedAtTheNextLogin()
        {
            Account account = Register();
            Assert.That(Login(Cheap(256, 1)).LogIn(account.First, account.Last, AsViewerSends(Password)), Is.True);
            Assert.That(ReadRow(account).Hash2, Does.StartWith("$argon2id$v=19$m=256,t=1,p=1$"));
            Row before = ReadRow(account);

            Assert.That(Login(Cheap(512, 2)).LogIn(account.First, account.Last, AsViewerSends(Password)), Is.True);

            Row after = ReadRow(account);
            Assert.That(after.Hash2, Does.StartWith("$argon2id$v=19$m=512,t=2,p=1$"));
            Assert.That(after.Hash, Is.EqualTo(before.Hash), "the placeholder stays");
            Assert.That(after.Marker, Is.EqualTo(before.Marker));

            // Lowering the cost again does not rewrite it, and the account still logs in.
            Assert.That(Login(Cheap(256, 1)).LogIn(account.First, account.Last, AsViewerSends(Password)), Is.True);
            Assert.That(ReadRow(account).Hash2, Is.EqualTo(after.Hash2));
        }

        [Test]
        public void ConcurrentLoginsOfOneAccountDoNotCorruptTheRow()
        {
            Account account = Register();
            string legacyHash = ReadRow(account).Hash;
            TestLoginService login = Login();

            bool[] results = new bool[12];
            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = results.Length },
                i => results[i] = login.LogIn(account.First, account.Last, AsViewerSends(Password)));

            Assert.That(results, Is.All.True, "every login succeeds, whichever one upgraded the row");
            AssertUpgraded(account, legacyHash);
            Assert.That(Login().LogIn(account.First, account.Last, AsViewerSends(Password)), Is.True);
            Assert.That(Login().LogIn(account.First, account.Last, AsViewerSends("wrong")), Is.False);
        }

        // ---- unknown accounts ----

        [Test]
        public void ALoginForANameThatDoesNotExistRunsTheDummyHash()
        {
            TestUserManager manager = new TestUserManager(s_users, Cheap());
            TestLoginService login = new TestLoginService(manager);
            Argon2idHasher hasher = manager.Passwords.Hasher;
            login.LogIn("Nobody", "Home" + Guid.NewGuid().ToString("N"), AsViewerSends("x"));   // the first run makes the dummy hash
            long before = hasher.Computations;

            Assert.That(login.LogIn("Nobody", "Home" + Guid.NewGuid().ToString("N"), AsViewerSends("x")), Is.False);

            Assert.That(hasher.Computations - before, Is.EqualTo(1), "as much work as an Argon2id login, so the time does not say the name is unused");
        }

        // ---- legacy_password_hashes = deny ----

        [Test]
        public void DenyRefusesALegacyAccountWithAMessageAndLeavesTheRowAlone()
        {
            Account account = Register();
            Row before = ReadRow(account);
            TestLoginService login = Login(Cheap(allowLegacy: false));

            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends(Password), out PasswordOutcome outcome), Is.False);
            Assert.That(outcome, Is.EqualTo(PasswordOutcome.LegacyDenied));
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends("wrong"), out outcome), Is.False);
            Assert.That(outcome, Is.EqualTo(PasswordOutcome.Rejected), "a wrong password learns nothing");

            Row after = ReadRow(account);
            Assert.That(after.Hash, Is.EqualTo(before.Hash));
            Assert.That(after.Hash2, Is.Null);
        }

        [Test]
        public void DenyStillLogsInAnAccountThatAlreadyHasArgon2id()
        {
            Account account = Register();
            Assert.That(Login(Cheap()).LogIn(account.First, account.Last, AsViewerSends(Password)), Is.True);   // upgrade under "allow"

            Assert.That(Login(Cheap(allowLegacy: false)).LogIn(account.First, account.Last, AsViewerSends(Password)), Is.True);
        }

        [Test]
        public void DenyThenAWebsiteResetIsDeniedAgainButAnOperatorResetFixesIt()
        {
            Account account = Register();
            TestUserManager manager = new TestUserManager(s_users, Cheap(allowLegacy: false));
            TestLoginService login = new TestLoginService(manager);

            Assert.That(manager.ResetUserPassword(account.First, account.Last, "operator's choice"), Is.True);
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends("operator's choice")), Is.True, "Argon2id, so deny does not apply");

            WebsiteResets(account, "website's choice");
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends("website's choice"), out PasswordOutcome outcome), Is.False);
            Assert.That(outcome, Is.EqualTo(PasswordOutcome.LegacyDenied));
        }

        // ---- setting passwords ----

        [Test]
        public void ResetUserPasswordWritesArgon2idAndAPlaceholderNeverTheLegacyFormula()
        {
            Account account = Register();
            TestUserManager manager = new TestUserManager(s_users, Cheap());
            TestLoginService login = new TestLoginService(manager);
            string legacyHash = ReadRow(account).Hash;

            Assert.That(manager.ResetUserPassword(account.First, account.Last, "reset by an operator"), Is.True);

            AssertUpgraded(account, legacyHash);
            Row row = ReadRow(account);
            Assert.That(row.Salt, Is.EqualTo(""));
            Assert.That(row.Hash, Is.Not.EqualTo(Md5(Md5("reset by an operator") + ":")), "not the legacy formula with an empty salt");
            Assert.That(row.Hash, Is.Not.EqualTo(Md5(Md5("reset by an operator") + ":" + row.Salt)));
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends("reset by an operator")), Is.True);
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends(Password)), Is.False);
            Assert.That(manager.ResetUserPassword(account.First, "Nobody" + Guid.NewGuid().ToString("N"), "x"), Is.False);
        }

        [Test]
        public void AddUserWritesArgon2idAndAPlaceholderNeverTheLegacyFormula()
        {
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(new InventoryProviders(new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString)));
            TestUserManager manager = new TestUserManager(s_users, Cheap());
            TestLoginService login = new TestLoginService(manager);
            string last = WebsiteAccountTests.UniqueSurname();

            UUID id = manager.AddUser("Pw", last, "a brand new account", "added@example.org", 1000, 1000);

            Assert.That(id, Is.Not.EqualTo(UUID.Zero));
            Account account = new Account { Id = id, Last = last };
            Row row = ReadRow(account);
            Assert.That(row.Hash, Has.Length.EqualTo(32).And.Match("^[0-9a-f]{32}$"));
            Assert.That(row.Marker, Is.EqualTo(row.Hash));
            Assert.That(row.Hash2, Does.StartWith("$argon2id$v=19$"));
            Assert.That(row.Scheme, Is.EqualTo(1));
            Assert.That(row.Salt, Is.EqualTo(""));
            Assert.That(row.Hash, Is.Not.EqualTo(Md5(Md5("a brand new account") + ":")));
            Assert.That(login.LogIn("Pw", last, AsViewerSends("a brand new account")), Is.True);
            Assert.That(login.LogIn("Pw", last, "a brand new account"), Is.True);
            Assert.That(login.LogIn("Pw", last, AsViewerSends("another")), Is.False);
        }

        [Test]
        public void SavingAStaleProfileDoesNotWriteBackAnOldPassword()
        {
            // Profile updates used to write passwordHash and passwordSalt from the profile in memory, undoing a website's reset or the upgrade.
            Account account = Register();
            UserProfileData stale = s_users.GetUserByUUID(account.Id);
            TestLoginService login = Login();
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends(Password)), Is.True);   // upgrades the row; `stale` is from before
            Row upgraded = ReadRow(account);

            s_users.UpdateUserProfile(stale, UserProfileFields.All);

            Row after = ReadRow(account);
            Assert.That(after.Hash, Is.EqualTo(upgraded.Hash));
            Assert.That(after.Hash2, Is.EqualTo(upgraded.Hash2));
            WebsiteResets(account, "after the upgrade");
            s_users.UpdateUserProfile(stale, UserProfileFields.All);
            Assert.That(login.LogIn(account.First, account.Last, AsViewerSends("after the upgrade")), Is.True);
        }

        // ---- the permission-change hook (ADR 0019 point 3; review F5): its call sites must call it ----

        private sealed class Recorder : IPrincipalInvalidator
        {
            public System.Collections.Generic.List<(UUID User, string Reason)> Calls { get; } = new System.Collections.Generic.List<(UUID, string)>();

            public RevocationOutcome InvalidateUser(UUID userId, string reason)
            {
                Calls.Add((userId, reason));
                return RevocationOutcome.Applied;
            }
        }

        /// <summary>User storage whose writes can be made to fail, as a database that is away would.</summary>
        private sealed class FailingUserData : MySQLUserData
        {
            public bool FailProfile { get; set; }

            public bool FailPassword { get; set; }

            public override bool UpdateUserProfile(UserProfileData user, UserProfileFields fields)
            {
                if (FailProfile)
                    throw new InvalidOperationException("the database is away");
                return base.UpdateUserProfile(user, fields);
            }

            public override bool SetUserPassword(UUID user, string passwordHash, string passwordSalt, string passwordHash2, int passwordScheme, string passwordMarker)
            {
                return !FailPassword && base.SetUserPassword(user, passwordHash, passwordSalt, passwordHash2, passwordScheme, passwordMarker);
            }
        }

        private static Recorder Record(out IPrincipalInvalidator before)
        {
            before = PrincipalInvalidation.Current;
            Recorder recorder = new Recorder();
            PrincipalInvalidation.Current = recorder;
            return recorder;
        }

        [Test]
        public void AGodLevelChangeRevokesNothingBecauseAnAdminApiTokenDoesNotDependOnIt()
        {
            // ADR 0036: a token's scopes are the account's granted scopes, so a god-level change (an in-world power) changes nothing about a
            // token, and UpdateUserProfile no longer reads the stored level before every update.
            Account account = Register();
            TestUserManager manager = new TestUserManager(s_users, Cheap());
            Recorder recorder = Record(out IPrincipalInvalidator before);
            try
            {
                UserProfileData profile = s_users.GetUserByUUID(account.Id);

                profile.AboutText = "only the text changes";
                Assert.That(manager.UpdateUserProfile(profile, UserProfileFields.All), Is.True);

                profile.GodLevel = 250;
                Assert.That(manager.UpdateUserProfile(profile, UserProfileFields.All), Is.True);
                Assert.That(s_users.GetUserByUUID(account.Id).GodLevel, Is.EqualTo(250), "the change is stored");

                profile.GodLevel = 0;
                Assert.That(manager.UpdateUserProfile(profile, UserProfileFields.All), Is.True);

                Assert.That(recorder.Calls, Is.Empty, "no god level change revokes a token");
            }
            finally
            {
                PrincipalInvalidation.Current = before;
            }
        }

        [Test]
        public void ResettingAPasswordRevokesTheAccountsTokensOnlyWhenItWasStored()
        {
            Account account = Register();
            FailingUserData failing = new FailingUserData();
            failing.Initialize(HalcyonDatabase.CoreConnectionString);
            TestUserManager manager = new TestUserManager(failing, Cheap());
            Recorder recorder = Record(out IPrincipalInvalidator before);
            try
            {
                Assert.That(manager.ResetUserPassword(account.First, "Nobody" + Guid.NewGuid().ToString("N"), "x"), Is.False);
                failing.FailPassword = true;
                Assert.That(manager.ResetUserPassword(account.First, account.Last, "not stored"), Is.False);
                Assert.That(recorder.Calls, Is.Empty, "an unknown account, and a reset that was not stored, revoke nothing");

                failing.FailPassword = false;
                Assert.That(manager.ResetUserPassword(account.First, account.Last, "reset by an operator"), Is.True);

                Assert.That(recorder.Calls, Has.Count.EqualTo(1));
                Assert.That(recorder.Calls[0].User, Is.EqualTo(account.Id));
                Assert.That(recorder.Calls[0].Reason, Is.EqualTo("password reset"));
            }
            finally
            {
                PrincipalInvalidation.Current = before;
            }
        }

        // ---- the viewer login's throttle, as LoginService uses it (review F5) ----

        private sealed class SpyCounters : IThrottleCounters
        {
            private readonly MemoryThrottleCounters m_inner = new MemoryThrottleCounters();

            /// <summary>The counters are away: every call throws.</summary>
            public bool Throw { get; set; }

            /// <summary>The counters are reachable but do not answer: every call hangs (review F12).</summary>
            public bool Hang { get; set; }

            private void Check()
            {
                if (Throw)
                    throw new InvalidOperationException("the token store is away");
            }

            public System.Threading.Tasks.Task<(long Count, TimeSpan RetryAfter)> IncrementAsync(string key, TimeSpan window)
            {
                Check();
                return Hang ? new System.Threading.Tasks.TaskCompletionSource<(long, TimeSpan)>().Task : m_inner.IncrementAsync(key, window);
            }

            public System.Threading.Tasks.Task<long> GetAsync(string key)
            {
                Check();
                return Hang ? new System.Threading.Tasks.TaskCompletionSource<long>().Task : m_inner.GetAsync(key);
            }

            public System.Threading.Tasks.Task ResetAsync(string key)
            {
                Check();
                return Hang ? new System.Threading.Tasks.TaskCompletionSource().Task : m_inner.ResetAsync(key);
            }
        }

        private static readonly System.Net.IPEndPoint s_homeAddress = new System.Net.IPEndPoint(System.Net.IPAddress.Parse("192.0.2.1"), 40000);
        private static readonly System.Net.IPEndPoint s_otherAddress = new System.Net.IPEndPoint(System.Net.IPAddress.Parse("192.0.2.2"), 40000);

        /// <summary>Whether a login's answer is the throttle's refusal (the minutes it names depend on the window left).</summary>
        private static bool IsTooMany(string message)
        {
            return message != null && message.StartsWith("Too many login attempts. Please wait ");
        }

        private static string FailedMessage()
        {
            return (string)((Hashtable)new LoginResponse().CreateLoginFailedResponse().Value)["message"];
        }

        /// <summary>What a viewer's login request gets back. Past the password check the login needs a region, which this service has none of, so a success ends in whatever that gives; only the throttle's part is read.</summary>
        private static string TryLogin(TestLoginService login, Account account, string password, System.Net.IPEndPoint from)
        {
            Hashtable data = new Hashtable { { "first", account.First }, { "last", account.Last }, { "passwd", AsViewerSends(password) }, { "start", "last" } };
            XmlRpcRequest request = new XmlRpcRequest("login_to_simulator", new ArrayList { data, "unused", new Uri("http://localhost:8002/") });
            try
            {
                XmlRpcResponse response = login.XmlRpcLoginMethod(request, from);
                return (response.Value as Hashtable)?["message"] as string;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static LoginThrottle ViewerThrottle(IThrottleCounters counters, int perNameAndAddress)
        {
            return new LoginThrottle(counters, new ThrottleLimits(perNameAndAddress, 1000, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer");
        }

        [Test]
        public void AViewerLoginAtItsLimitIsRefusedBeforeItsPasswordWhateverItIsAndOnlyForThatAddress()
        {
            Account account = Register();
            TestLoginService login = Login();
            login.Throttle = ViewerThrottle(new SpyCounters(), 2);

            Assert.That(TryLogin(login, account, "wrong 1", s_homeAddress), Is.EqualTo(FailedMessage()));
            Assert.That(TryLogin(login, account, "wrong 2", s_homeAddress), Is.EqualTo(FailedMessage()));

            Assert.That(IsTooMany(TryLogin(login, account, Password, s_homeAddress)), Is.True, "the right password, from the address that has used up its tries");
            Assert.That(IsTooMany(TryLogin(login, account, Password, s_otherAddress)), Is.False, "the owner's own address is not touched (review F1)");
        }

        [Test]
        public void AnUnknownNamesAccentAndCaseVariantsShareACounterAsARealNamesDoAgainstTheRealTable()
        {
            // A visitor must not tell the accounts from the other names by how the throttle counts a spelling (a review of 2026-12-16). With the real user table the database gives the key of a name that is no account's.
            string last = WebsiteAccountTests.UniqueSurname();
            UUID id = WebsiteAccountTests.RegisterLikeTheWebsite("Eve", last, Password, "eve-" + last + "@example.org");
            Account real = new Account { Id = id, First = "Eve", Last = last };
            Account unknown = new Account { First = "Eve", Last = last + "zz" };

            bool[] Script(Account named)
            {
                TestLoginService login = Login();
                login.Throttle = ViewerThrottle(new SpyCounters(), 2);
                TryLogin(login, named, "wrong 1", s_homeAddress);
                TryLogin(login, named, "wrong 2", s_homeAddress);
                string[] firsts = { "\u00c9ve", "EVE", "\u00e9v\u00e8", "eve" };
                bool[] seen = firsts.Select(f => IsTooMany(TryLogin(login, new Account { Id = named.Id, First = f, Last = named.Last.ToUpperInvariant() }, "wrong", s_homeAddress))).ToArray();
                return seen.Append(IsTooMany(TryLogin(login, new Account { First = "Eve", Last = named.Last }, "wrong", s_otherAddress))).ToArray();
            }

            bool[] ofReal = Script(real);
            Assert.That(ofReal, Is.EqualTo(new[] { true, true, true, true, false }), "a real name: every spelling is refused from the address that used its tries, and none from another");
            Assert.That(Script(unknown), Is.EqualTo(ofReal), "an unknown name: the same");
        }

        /// <summary>The spellings a name cache keyed by upper-cased text equates with an account and the database's collation does not, or does: each is asked of a warm cache and of a cold one.</summary>
        private static (string First, string Last)[] OddSpellings(string first, string last)
        {
            return new[]
            {
                (first + " " + last, ""),                       // the whole name in the first name alone
                (" " + first, last),                            // a leading space (the collation ignores trailing spaces only)
                (first, " " + last),
                (first + "  ", last + " "),                     // trailing spaces: the table matches these
                (first.ToUpperInvariant(), last.ToLowerInvariant()),   // case: the table matches these
                (first.Replace("i", "\u0131"), last),           // a dotless i
                (first.Replace("s", "\u017F"), last),           // a long s
                (first.Replace("e", "\u00E9"), last),           // an accent: the table matches these
            };
        }

        [Test]
        public void AWarmNameCacheAnswersAnOddSpellingAsAColdOneDoesAndItsLoginIsCountedAsAColdOnesIsAgainstTheRealTable()
        {
            // A by-name lookup used the cache for spellings the database does not match (the whole name in the first name, a leading space, letters the invariant upper-casing joins), so such a login was counted by the account
            // while the cache was warm and as an unknown name while it was cold (a review of 2026-12-16). Storage decides now: every spelling gets the answer, and the count, a cold cache gives.
            string last = WebsiteAccountTests.UniqueSurname();
            UUID id = WebsiteAccountTests.RegisterLikeTheWebsite("Iris", last, Password, "iris-" + last + "@example.org");
            Account exact = new Account { Id = id, First = "Iris", Last = last };

            TestLoginService WarmLogin()
            {
                TestLoginService login = Login();
                Assert.That(login.LogIn("Iris", last, AsViewerSends(Password)), Is.True, "the exact spelling logs in, and warms the cache");
                return login;
            }

            foreach ((string first, string lastName) in OddSpellings("Iris", last))
            {
                string spelling = "[" + first + "] [" + lastName + "]";

                // the password check: the same answer warm and cold
                bool cold = Login().LogIn(first, lastName, AsViewerSends(Password));
                Assert.That(WarmLogin().LogIn(first, lastName, AsViewerSends(Password)), Is.EqualTo(cold), "a correct password: " + spelling);

                // the throttle: two failures at the spelling, then whether the account's own name is refused from that address
                bool Counted(TestLoginService login)
                {
                    login.Throttle = ViewerThrottle(new SpyCounters(), 2);
                    Account odd = new Account { Id = id, First = first, Last = lastName };
                    TryLogin(login, odd, "wrong 1", s_homeAddress);
                    TryLogin(login, odd, "wrong 2", s_homeAddress);
                    return IsTooMany(TryLogin(login, exact, "wrong 3", s_homeAddress));
                }

                Assert.That(Counted(WarmLogin()), Is.EqualTo(Counted(Login())), "the count: " + spelling);
            }

            Assert.That(Login().LogIn("Iris " + last, "", AsViewerSends(Password)), Is.False, "the whole name in the first name alone is no account's name");
            Assert.That(WarmLogin().LogIn("Iris " + last, "", AsViewerSends(Password)), Is.False, "and a warm cache does not make it one");
        }

        [Test]
        public void ASuccessfulViewerLoginForgetsItsAddressesCountForThatName()
        {
            Account account = Register();
            TestLoginService login = Login();
            login.Throttle = ViewerThrottle(new SpyCounters(), 2);

            TryLogin(login, account, "wrong", s_homeAddress);
            TryLogin(login, account, Password, s_homeAddress);   // a success: forgets the count
            Assert.That(TryLogin(login, account, "wrong", s_homeAddress), Is.EqualTo(FailedMessage()));
            Assert.That(TryLogin(login, account, "wrong", s_homeAddress), Is.EqualTo(FailedMessage()), "two more tries were allowed, so the success reset the count");
            Assert.That(IsTooMany(TryLogin(login, account, Password, s_homeAddress)), Is.True);
        }

        [Test]
        public void AViewerLoginGoesAheadWhenTheCountersAreAwayAndTheLogSaysSo()
        {
            Account account = Register();
            TestLoginService login = Login();
            SpyCounters counters = new SpyCounters { Throw = true };
            login.Throttle = ViewerThrottle(counters, 1);

            using (LogCapture log = new LogCapture())
            {
                Assert.That(TryLogin(login, account, "wrong", s_homeAddress), Is.EqualTo(FailedMessage()), "the password is still checked, and the login answers");
                Assert.That(TryLogin(login, account, "wrong again", s_homeAddress), Is.EqualTo(FailedMessage()), "never throttled while the counters are away");
                Assert.That(IsTooMany(TryLogin(login, account, Password, s_homeAddress)), Is.False);
                Assert.That(log.Text, Has.Some.Contains("The login throttle cannot count"));
                Assert.That(log.Text.Any(t => t.Contains("the token store is away")), Is.False, "only the exception's type is logged");
            }
        }

        [Test]
        public void AViewerLoginPastTheBoundOnLoginsBeingCheckedIsToldTheServerIsBusyAndIsNotCountedAsAFailure()
        {
            // Review F10: every slot taken; the login is refused at once, whatever its password, and costs its address nothing.
            Account account = Register();
            TestLoginService login = Login();
            login.Throttle = ViewerThrottle(new SpyCounters(), 1);
            login.Gate = new LoginGate(1);

            using (login.Gate.TryEnter())
            {
                Assert.That(IsBusy(TryLogin(login, account, "wrong", s_homeAddress)), Is.True);
                Assert.That(IsBusy(TryLogin(login, account, Password, s_homeAddress)), Is.True);
            }

            Assert.That(login.Gate.InUse, Is.EqualTo(0));
            Assert.That(IsBusy(TryLogin(login, account, "wrong", s_homeAddress)), Is.False, "and the refusals above used none of this address's one try");
            Assert.That(IsTooMany(TryLogin(login, account, Password, s_homeAddress)), Is.True, "(its one try is used now)");
            Assert.That(login.Gate.InUse, Is.EqualTo(0), "a login gives its slot back whether it was throttled, failed or ended some other way");
        }

        private static bool IsBusy(string message)
        {
            return message != null && message.StartsWith("The login server is busy");
        }

        [Test]
        public void AViewerLoginDoesNotWaitOnCountersThatAreReachableButDoNotAnswer()
        {
            // Review F12: "viewer logins never depend on the store" holds for a store that is down; for one that hangs, each throttle
            // call is now bounded, then the login goes ahead unthrottled.
            Account account = Register();
            TestLoginService login = Login();
            login.Throttle = ViewerThrottle(new SpyCounters { Hang = true }, 1);
            login.ThrottleTimeout = TimeSpan.FromMilliseconds(150);

            using (LogCapture log = new LogCapture())
            {
                System.Diagnostics.Stopwatch timer = System.Diagnostics.Stopwatch.StartNew();
                string message = TryLogin(login, account, "wrong", s_homeAddress);

                Assert.That(message, Is.EqualTo(FailedMessage()), "the password is checked and the login answers");
                Assert.That(timer.Elapsed, Is.LessThan(TimeSpan.FromSeconds(4)), "three bounded waits, not the client library's own timeouts");
                Assert.That(log.Text, Has.Some.Contains("The login throttle cannot count"));
            }
        }

        [Test]
        public void ANullThrottleMeansNoLimit()
        {
            Account account = Register();
            TestLoginService login = Login();
            login.Throttle = null;

            for (int i = 0; i < 30; i++)
                Assert.That(TryLogin(login, account, "wrong " + i, s_homeAddress), Is.EqualTo(FailedMessage()));
            Assert.That(IsTooMany(TryLogin(login, account, Password, s_homeAddress)), Is.False);
        }

        // ---- the numbers an operator watches ----

        [Test]
        public void PasswordStatsCountEachStateOfTheMigration()
        {
            // The database is shared with other tests, so this counts what it adds.
            PasswordStats before = s_users.GetPasswordStats();
            TestLoginService login = Login();

            Account unsalted = Register();                       // legacy, no salt: what a website registers
            Account salted = Register();
            WebsiteResets(salted, Password, "0123abcd0123abcd0123abcd0123abcd");   // legacy with a salt
            Account noPass = Register();
            Sql("UPDATE users SET passwordHash = 'NoPass' WHERE UUID = @id", noPass);                    // blocked
            Account blocked = Register();
            Sql("UPDATE users SET passwordSalt = email WHERE UUID = @id", blocked);                      // blocked too
            Account upgraded = Register();
            Assert.That(login.LogIn(upgraded.First, upgraded.Last, AsViewerSends(Password)), Is.True);   // Argon2id
            Account reset = Register();
            Assert.That(login.LogIn(reset.First, reset.Last, AsViewerSends(Password)), Is.True);
            WebsiteResets(reset, "reset after the upgrade");                                              // legacy again

            PasswordStats after = s_users.GetPasswordStats();

            Assert.That(after.Argon2id - before.Argon2id, Is.EqualTo(1), "Argon2id");
            Assert.That(after.LegacyOnly - before.LegacyOnly, Is.EqualTo(3), "legacy only: unsalted, salted, and the one a website reset");
            Assert.That(after.UnsaltedLegacy - before.UnsaltedLegacy, Is.EqualTo(2), "of which unsalted");
            Assert.That(after.Blocked - before.Blocked, Is.EqualTo(2), "blocked");
            Assert.That(after.Total - before.Total, Is.EqualTo(6));
            Assert.That(after.ToString(), Does.Contain("with Argon2id").And.Contain("unsalted").And.Contain("blocked"));
        }

        [Test]
        public void ANullEmailDoesNotHideAnAccountFromTheCounts()
        {
            PasswordStats before = s_users.GetPasswordStats();
            Account account = Register();
            Sql("UPDATE users SET email = NULL WHERE UUID = @id", account);

            PasswordStats after = s_users.GetPasswordStats();

            Assert.That(after.Total - before.Total, Is.EqualTo(1));
            Assert.That(after.LegacyOnly - before.LegacyOnly, Is.EqualTo(1));
        }

        [Test]
        public void ADatabaseWithoutTheColumnsIsRefusedWithTheCommandToRun()
        {
            string schema = "halcyon_old_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            using (MySqlConnection connection = SchemaInstaller.Connect(
                new MySqlConnectionStringBuilder(HalcyonDatabase.ServerConnectionString).Server,
                (int)new MySqlConnectionStringBuilder(HalcyonDatabase.ServerConnectionString).Port, "root", "halcyon-test"))
            {
                SchemaInstaller.CreateSchema(connection, schema);
                SchemaInstaller.Load(connection, schema, SchemaKind.Core);
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = "ALTER TABLE users DROP COLUMN passwordHash2, DROP COLUMN passwordScheme, DROP COLUMN passwordMarker";
                    command.ExecuteNonQuery();
                }

                try
                {
                    MySQLUserData data = new MySQLUserData();
                    InvalidOperationException e = Assert.Throws<InvalidOperationException>(
                        () => data.Initialize(HalcyonDatabase.ServerConnectionString + "Database=" + schema + ";"));
                    Assert.That(e.Message, Does.Contain("hc-database --upgrade"));
                }
                finally
                {
                    using (MySqlCommand command = connection.CreateCommand())
                    {
                        command.CommandText = "DROP DATABASE `" + schema + "`";
                        command.ExecuteNonQuery();
                    }
                }
            }
        }

        // ---- nothing secret is logged ----

        private sealed class LogCapture : IDisposable
        {
            private readonly Hierarchy m_repository;
            private readonly MemoryAppender m_appender = new MemoryAppender();
            private readonly Level m_previous;

            public LogCapture()
            {
                m_repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(UserProfileManager).Assembly);
                m_previous = m_repository.Root.Level;
                m_appender.ActivateOptions();
                m_repository.Root.AddAppender(m_appender);
                m_repository.Root.Level = Level.All;
                m_repository.Configured = true;
            }

            public IEnumerable<string> Text
            {
                get
                {
                    foreach (LoggingEvent e in m_appender.GetEvents())
                    {
                        yield return e.RenderedMessage;
                        string exception = e.GetExceptionString();
                        if (!string.IsNullOrEmpty(exception))
                            yield return exception;
                    }
                }
            }

            public void Dispose()
            {
                m_repository.Root.RemoveAppender(m_appender);
                m_repository.Root.Level = m_previous;
            }
        }

        [Test]
        public void NoPasswordSecretHashSaltOrPlaceholderIsLogged()
        {
            string password = "Sup3r-Secret-Pässword-" + Guid.NewGuid().ToString("N");
            string salt = "5a17" + Guid.NewGuid().ToString("N").Substring(0, 28);
            Account account = Register(password);
            WebsiteResets(account, password, salt);
            string legacyHash = ReadRow(account).Hash;

            var seen = new List<string>();
            using (LogCapture log = new LogCapture())
            {
                TestLoginService allow = Login(Cheap());
                TestLoginService deny = Login(Cheap(allowLegacy: false));

                deny.LogIn(account.First, account.Last, AsViewerSends(password));              // denied
                allow.LogIn(account.First, account.Last, AsViewerSends("a wrong password"));    // rejected
                allow.LogIn(account.First, account.Last, AsViewerSends(password));              // upgrade
                allow.LogIn(account.First, account.Last, password);                             // plain text
                allow.LogIn(account.First, account.Last, "$1$" + legacyHash);                   // pass the hash
                Login(Cheap(512, 2)).LogIn(account.First, account.Last, AsViewerSends(password)); // rehash
                allow.LogIn("Nobody", "Home" + Guid.NewGuid().ToString("N"), password);         // unknown
                allow.LogIn(account.First, account.Last, "$1$not-hex");                        // malformed
                Sql("UPDATE users SET passwordHash = 'NoPass' WHERE UUID = @id", account);
                allow.LogIn(account.First, account.Last, AsViewerSends(password));              // blocked
                new TestUserManager(s_users, Cheap()).ResetUserPassword(account.First, account.Last, password + "-again");

                seen.AddRange(log.Text);
            }

            Row row = ReadRow(account);
            string[] secrets =
            {
                password, password + "-again", Md5(password), Md5(password + "-again"), "$1$" + Md5(password), salt, legacyHash,
                row.Hash, row.Marker, row.Hash2, row.Hash2.Split('$')[4], row.Hash2.Split('$')[5], "a wrong password", Md5("a wrong password"),
            };

            Assert.That(seen, Is.Not.Empty, "the scenario does log (names and outcomes): the scan has something to scan");
            foreach (string line in seen)
            {
                foreach (string secret in secrets)
                    Assert.That(line, Does.Not.Contain(secret), "a log line contains a credential: " + line.Replace(secret, "<<CREDENTIAL>>"));
                Assert.That(line, Does.Not.Contain("$argon2id$"));
            }
        }
    }
}
