using System;
using System.Collections;
using System.Net;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Data.MySQL;
using Halcyon.Database;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.IntegrationTests.OperatorTooling;
using Halcyon.Security;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The old web login page and its key against MySQL (brief 123 item C3 stage 0, ADR 0051 "Found in passing"): the page is throttled, and a web login key does not outlive a password change.
    /// Every path that sets a password clears <c>users.webLoginKey</c> in the same statement as the password: the admin route's store, the console's reset, and the storage call
    /// the reset by the resident (C3 stage 1) will use. A profile saved whole from a copy read before the change does not bring the key back.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class WebLoginKeyTests
    {
        private const string Password = "pagepass1";
        private const string NilId = "00000000-0000-0000-0000-000000000000";

        private static MySQLUserData s_users;

        private sealed class TestUserManager : UserProfileManager
        {
            public TestUserManager(MySQLUserData users) : base(null)
            {
                AddPlugin(users);
                Passwords = new PasswordVerifier(new Argon2idHasher(new Argon2Settings { MemoryKib = 256, Iterations = 1, Parallelism = 1, MaxConcurrent = 4, AllowLegacyHashes = true }));
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        private sealed class PageLogin : LoginService
        {
            public readonly UserProfileManager Manager;

            public PageLogin(UserProfileManager manager) : base(manager, null, null, null, null) { Manager = manager; }
            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }
        }

        private sealed class Account
        {
            public UUID Id;
            public string First = "Wk";
            public string Last;
        }

        [OneTimeSetUp]
        public void OpenUserData()
        {
            s_users = new MySQLUserData();
            s_users.Initialize(HalcyonDatabase.CoreConnectionString);
        }

        private static Account Register(string password = Password)
        {
            string last = WebsiteAccountTests.UniqueSurname();
            UUID id = WebsiteAccountTests.RegisterLikeTheWebsite("Wk", last, password, "wk-" + last + "@example.org");
            return new Account { Id = id, Last = last };
        }

        private static string StoredKey(Account account)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT webLoginKey FROM users WHERE UUID = @id", connection))
                {
                    command.Parameters.AddWithValue("@id", account.Id.ToString());
                    object value = command.ExecuteScalar();
                    return value == null || value is DBNull ? null : (string)value;
                }
            }
        }

        private static void SetStoredKey(Account account, UUID key)
        {
            WebsiteAccountTests.Execute("UPDATE users SET webLoginKey = @k WHERE UUID = @id", ("@k", key.ToString()), ("@id", account.Id.ToString()));
        }

        private static Hashtable Page(Account account, string password, string remote = "192.0.2.10:40000")
        {
            return new Hashtable
            {
                ["show_login_form"] = "TRUE", ["username"] = account.First, ["lastname"] = account.Last, ["password"] = password,
                ["headers"] = new Hashtable { ["remote_addr"] = remote },
            };
        }

        /// <summary>The page's answer: the key when the password was right.</summary>
        private static string PageAnswer(PageLogin login, Account account, string password, string remote = "192.0.2.10:40000")
        {
            Hashtable answer = login.ProcessHTMLLogin(Page(account, password, remote));
            Assert.That(answer["int_response_code"], Is.EqualTo(200));
            return (string)answer["str_response_string"];
        }

        private static UUID KeyFromPage(PageLogin login, Account account)
        {
            string answer = PageAnswer(login, account, Password);
            Assert.That(UUID.TryParse(answer, out UUID key), Is.True, "the page answered a key");
            return key;
        }

        /// <summary>
        /// Whether the key logs in, as login_to_simulator's web_login_key does: against the profile the user manager hands the login service, which is a cached copy that lives for
        /// minutes (a forced refresh renews the session only), so the check must read the stored key, never the copy's.
        /// </summary>
        private static bool KeyLogsIn(PageLogin login, Account account, UUID key)
        {
            return login.AuthenticateUser(login.Manager.GetUserProfile(account.Id, true), key);
        }

        private static void ChangeThePassword(string path, Account account, TestUserManager manager, string newPassword)
        {
            switch (path)
            {
                case "console":
                    Assert.That(manager.ResetUserPassword(account.First, account.Last, newPassword), Is.True);
                    break;
                case "admin":
                    manager.Passwords.HashNewPassword(newPassword, out string phc, out string placeholder);
                    Assert.That(new MySQLAdminAccounts(HalcyonDatabase.CoreConnectionString).SetPassword(account.Id.Guid, new string[0], phc, placeholder).Outcome, Is.EqualTo(AccountOutcome.Done));
                    break;
                case "storage":
                    manager.Passwords.HashNewPassword(newPassword, out string phc2, out string placeholder2);
                    Assert.That(s_users.SetUserPassword(account.Id, placeholder2, string.Empty, phc2, 1, placeholder2), Is.True);
                    break;
                default:
                    throw new ArgumentException(path);
            }
        }

        [Test]
        public void AKeyTheWebPageIssuesLogsInAndIsStored()
        {
            Account account = Register();
            PageLogin login = new PageLogin(new TestUserManager(s_users));

            UUID key = KeyFromPage(login, account);

            Assert.That(StoredKey(account), Is.EqualTo(key.ToString()));
            Assert.That(KeyLogsIn(login, account, key), Is.True);
        }

        [TestCase("console")]
        [TestCase("admin")]
        [TestCase("storage")]
        public void AKeyMadeBeforeAPasswordChangeNoLongerLogsInAndTheColumnIsTheNilId(string path)
        {
            Account account = Register();
            TestUserManager manager = new TestUserManager(s_users);
            PageLogin login = new PageLogin(manager);
            UUID key = KeyFromPage(login, account);
            Assert.That(KeyLogsIn(login, account, key), Is.True);

            ChangeThePassword(path, account, manager, "a new password");

            Assert.That(StoredKey(account), Is.EqualTo(NilId));
            Assert.That(KeyLogsIn(login, account, key), Is.False, "the old key is no password any more");
            Assert.That(KeyLogsIn(login, account, UUID.Zero), Is.False, "and the nil id is never one");
        }

        [TestCase("console")]
        [TestCase("admin")]
        [TestCase("storage")]
        public void AfterAPasswordChangeThePageMakesANewKeyThatWorks(string path)
        {
            Account account = Register();
            TestUserManager manager = new TestUserManager(s_users);
            PageLogin login = new PageLogin(manager);
            UUID before = KeyFromPage(login, account);

            ChangeThePassword(path, account, manager, "a newer password");

            Assert.That(UUID.TryParse(PageAnswer(login, account, Password), out _), Is.False, "the old password does not log in");
            Assert.That(UUID.TryParse(PageAnswer(login, account, "a newer password"), out UUID after), Is.True);
            Assert.That(after, Is.Not.EqualTo(before));
            Assert.That(KeyLogsIn(login, account, after), Is.True);
            Assert.That(KeyLogsIn(login, account, before), Is.False);
        }

        [TestCase("console")]
        [TestCase("admin")]
        [TestCase("storage")]
        public void AProfileSavedWholeFromACopyReadBeforeTheChangeDoesNotBringTheKeyBack(string path)
        {
            Account account = Register();
            TestUserManager manager = new TestUserManager(s_users);
            PageLogin login = new PageLogin(manager);
            UUID key = KeyFromPage(login, account);
            UserProfileData stale = s_users.GetUserByUUID(account.Id);
            Assert.That(stale.WebLoginKey, Is.EqualTo(key));

            ChangeThePassword(path, account, manager, "another password");
            s_users.UpdateUserProfile(stale, UserProfileFields.All);   // what a region's whole-profile save, or a login's, does with the copy it read earlier

            Assert.That(StoredKey(account), Is.EqualTo(NilId));
            Assert.That(KeyLogsIn(login, account, key), Is.False);
        }

        [Test]
        public void APasswordChangeLeavesAnotherAccountsKeyAlone()
        {
            Account changed = Register();
            Account other = Register();
            TestUserManager manager = new TestUserManager(s_users);
            PageLogin login = new PageLogin(manager);
            UUID otherKey = KeyFromPage(login, other);

            manager.ResetUserPassword(changed.First, changed.Last, "somebody else's");

            Assert.That(StoredKey(other), Is.EqualTo(otherKey.ToString()));
            Assert.That(KeyLogsIn(login, other, otherKey), Is.True);
        }

        [Test]
        public void AFailedPasswordChangeLeavesTheKey()
        {
            Account account = Register();
            TestUserManager manager = new TestUserManager(s_users);
            PageLogin login = new PageLogin(manager);
            UUID key = KeyFromPage(login, account);

            Assert.That(manager.ResetUserPassword(account.First, "Nobody" + Guid.NewGuid().ToString("N"), "x"), Is.False);

            Assert.That(StoredKey(account), Is.EqualTo(key.ToString()));
        }

        [Test]
        public void TheLoginsOwnRehashOfTheSamePasswordLeavesTheKey()
        {
            // The first viewer login of a website account stores the Argon2id form of the same password: not a change of password.
            Account account = Register();
            PageLogin login = new PageLogin(new TestUserManager(s_users));
            UUID key = KeyFromPage(login, account);
            WebsiteAccountTests.Execute("UPDATE users SET passwordHash2 = NULL, passwordScheme = NULL, passwordMarker = NULL, passwordHash = @h WHERE UUID = @id",
                ("@h", WebsiteAccountTests.WebsiteHash(Password, "")), ("@id", account.Id.ToString()));

            Assert.That(login.AuthenticateUser(s_users.GetUserByUUID(account.Id), Password), Is.True, "the login upgrades the stored hash");

            Assert.That(StoredKey(account), Is.EqualTo(key.ToString()));
        }

        // ---- the throttle against the real store ----

        private static LoginThrottle PageThrottle(int perPair)
        {
            return new LoginThrottle(new MemoryThrottleCounters(), new ThrottleLimits(perPair, 1000, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer");
        }

        [Test]
        public void TheWebPageRefusesATryPastTheLimitBeforeItsPasswordAndOnlyForThatAddress()
        {
            Account account = Register();
            PageLogin login = new PageLogin(new TestUserManager(s_users)) { Throttle = PageThrottle(2) };

            string wrong = PageAnswer(login, account, "wrong 1");
            PageAnswer(login, account, "wrong 2");

            string throttled = PageAnswer(login, account, Password);
            Assert.That(UUID.TryParse(throttled, out _), Is.False, "the right password, from the address that has used up its tries");
            Assert.That(StoredKey(account), Is.EqualTo(NilId), "no key was made");
            Assert.That(wrong, Does.Contain("did not match"));
            Assert.That(throttled, Does.Contain("did not match"));

            Assert.That(UUID.TryParse(PageAnswer(login, account, Password, "192.0.2.99:40000"), out _), Is.True, "the owner's own address is not touched");
        }

        [Test]
        public void AFailureOnThePageCountsAgainstTheViewersLoginOfTheSameAddress()
        {
            Account account = Register();
            PageLogin login = new PageLogin(new TestUserManager(s_users)) { Throttle = PageThrottle(1) };
            PageAnswer(login, account, "wrong");

            Hashtable data = new Hashtable { { "first", account.First }, { "last", account.Last }, { "passwd", "$1$" + Convert.ToHexString(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(Password))).ToLowerInvariant() }, { "start", "last" } };
            XmlRpcCore.XmlRpcRequest request = new XmlRpcCore.XmlRpcRequest("login_to_simulator", new ArrayList { data, "unused", new Uri("http://localhost:8002/") });
            string message = null;
            try
            {
                // Past the password this service has no region to send the avatar to, so a login that was not refused ends in an exception: only the throttle's refusal has a message.
                message = ((Hashtable)login.XmlRpcLoginMethod(request, new IPEndPoint(IPAddress.Parse("192.0.2.10"), 40001)).Value)["message"] as string;
            }
            catch (Exception)
            {
            }

            Assert.That(message, Does.StartWith("Too many login attempts"));
        }
    }
}
