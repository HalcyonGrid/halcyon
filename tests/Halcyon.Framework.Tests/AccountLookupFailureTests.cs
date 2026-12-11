using System;
using System.Collections;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using Halcyon.Data;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Framework.Names;
using Halcyon.Security;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// An account lookup that fails is not "no such account" (handoff brief 123 item L3). Each test here runs a caller of the lookups against a user store that fails the way the database does when it is away
    /// (<see cref="FailableUserStore"/>: the nullable reads say null, the strict reads throw) and holds the caller to what it must do with a failure: tell the resident to try again, count nothing against the account,
    /// refuse, and never create or forget on the strength of it.
    /// </summary>
    [TestFixture]
    public class AccountLookupFailureTests
    {
        private static readonly IPEndPoint Home = new IPEndPoint(IPAddress.Parse("192.0.2.10"), 40000);

        private string m_directory;
        private string m_savedDirectory;
        private FailableUserStore m_store;
        private Users m_users;

        private sealed class Users : UserProfileManager
        {
            public Users(IUserDataPlugin plugin) : base(null) { AddPlugin(plugin); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        /// <summary>The login on a real user data layer; the password check is its own (accepts "$1$secret") so that the account's password columns do not matter, and no region is ever reached.</summary>
        private sealed class StoreLogin : LoginService
        {
            public int PasswordChecks;

            public StoreLogin(UserProfileManager users) : base(users, null, null, null, null) { }

            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }
        }

        [SetUp]
        public void SetUp()
        {
            // The login reads bans.txt and badviewers.txt from the working directory: a directory of the test's own.
            m_savedDirectory = Directory.GetCurrentDirectory();
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-lookup-failure-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
            Directory.SetCurrentDirectory(m_directory);

            (IUserDataPlugin plugin, FailableUserStore store) = FailableUserStore.Make();
            m_store = store;
            m_users = new Users(plugin);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.SetCurrentDirectory(m_savedDirectory);
            try { Directory.Delete(m_directory, true); } catch (IOException) { }
        }

        private UserProfileData Account(string first = "Ada", string last = "Resident")
        {
            UserProfileData account = new UserProfileData { ID = UUID.Random(), FirstName = first, SurName = last, GodLevel = 0 };
            m_store.Accounts[account.ID] = account;
            return account;
        }

        private static XmlRpcRequest Request(string first = "Ada", string last = "Resident")
        {
            Hashtable data = new Hashtable { { "first", first }, { "last", last }, { "start", "last" }, { "version", "Test Viewer 1.0" }, { "passwd", "$1$secret" } };
            return new XmlRpcRequest("login_to_simulator", new ArrayList { data, "unused", new Uri("http://localhost:8002/") });
        }

        private static string Message(XmlRpcResponse response)
        {
            return (string)((Hashtable)response.Value)["message"];
        }

        private static (LoginThrottle Throttle, MemoryThrottleCounters Counters) Throttle()
        {
            MemoryThrottleCounters counters = new MemoryThrottleCounters();
            return (new LoginThrottle(counters, new ThrottleLimits(5, 5, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer"), counters);
        }

        // ---- the viewer's login ----

        [Test]
        public void ALoginWhoseLookupFailedIsToldToTryAgainAndCountsNothing()
        {
            Account();
            m_store.Fail = true;
            (LoginThrottle throttle, MemoryThrottleCounters counters) = Throttle();
            StoreLogin login = new StoreLogin(m_users) { Throttle = throttle, Gate = new LoginGate(4, 2) };

            XmlRpcResponse answer = login.XmlRpcLoginMethod(Request(), Home);

            Assert.That(Message(answer), Does.Not.Contain("Could not authenticate"), "the name or password is not said to be wrong");
            Assert.That(Message(answer), Does.Contain("try again"));
            Assert.That(counters.GetAsync(throttle.AddressKey(Home.Address)).Result, Is.EqualTo(0), "no failure counted against the address");
            Assert.That(counters.GetAsync(throttle.NameKey(LoginSubject.For(null, "Ada Resident"))).Result, Is.EqualTo(0), "none against the name");
            Assert.That(login.Gate.InUse, Is.EqualTo(0), "and the slot is given back");
        }

        [Test]
        public void ALoginWhoseLookupFailedAfterTheNameWasFoundIsToldToTryAgainAndCountsNoFailure()
        {
            UserProfileData account = Account();
            m_store.FailById = true;   // the name is found; the read of the password columns by id is not
            (LoginThrottle throttle, MemoryThrottleCounters counters) = Throttle();
            StoreLogin login = new StoreLogin(m_users) { Throttle = throttle, Gate = new LoginGate(4, 2) };

            XmlRpcResponse answer = login.XmlRpcLoginMethod(Request(), Home);

            Assert.That(Message(answer), Does.Not.Contain("Could not authenticate"));
            Assert.That(Message(answer), Does.Contain("try again"));
            Assert.That(counters.GetAsync(throttle.AddressKey(Home.Address)).Result, Is.EqualTo(0), "a failed lookup is no failed password");
            Assert.That(counters.GetAsync(throttle.NameKey(LoginSubject.ForAccount(account.ID.Guid))).Result, Is.EqualTo(0));
            Assert.That(login.Gate.InUse, Is.EqualTo(0));
        }

        [Test]
        public void ALoginOfAnUnknownNameIsStillAWrongNameAndCountsAsOne()
        {
            (LoginThrottle throttle, MemoryThrottleCounters counters) = Throttle();
            StoreLogin login = new StoreLogin(m_users) { Throttle = throttle, Gate = new LoginGate(4, 2) };

            XmlRpcResponse answer = login.XmlRpcLoginMethod(Request("Nobody", "Here"), Home);

            Assert.That(Message(answer), Does.Contain("Could not authenticate"), "an answer of the store that there is no such account is a refusal, as before");
            Assert.That(counters.GetAsync(throttle.AddressKey(Home.Address)).Result, Is.EqualTo(1));
        }

        [Test]
        public void TheWebLoginPageTellsTheResidentToTryAgainWhenTheLookupFailedAndGivesNoKey()
        {
            Account();
            m_store.Fail = true;
            StoreLogin login = new StoreLogin(m_users) { Throttle = null };
            Hashtable query = new Hashtable { ["show_login_form"] = "TRUE", ["username"] = "Ada", ["lastname"] = "Resident", ["password"] = "secret" };

            Hashtable page = login.ProcessHTMLLogin(query);

            string body = (string)page["str_response_string"];
            Assert.That(body, Does.Not.Contain("did not match our records"));
            Assert.That(body, Does.Contain("try again"));
            Assert.That(UUID.TryParse(body, out _), Is.False);
        }

        // ---- the user data layer's lookups ----

        [Test]
        public void ThePasswordCheckThrowsWhenTheAccountCannotBeReadAndRejectsWhenItIsGone()
        {
            UserProfileData account = Account();
            m_store.Fail = true;

            Assert.That(() => m_users.AuthenticatePassword(account, "secret", out _), Throws.TypeOf<AccountLookupFailedException>(), "a read that failed is no wrong password");

            m_store.Fail = false;
            m_store.Accounts.Remove(account.ID);
            Assert.That(m_users.AuthenticatePassword(account, "secret", out PasswordOutcome outcome), Is.False, "an account that is gone is rejected");
            Assert.That(outcome, Is.EqualTo(PasswordOutcome.Rejected));
        }

        [Test]
        public void TheAccountReadPastTheCachesThrowsWhenItCannotBeReadAndIsNullWhenItIsGone()
        {
            UserProfileData account = Account();

            Assert.That(m_users.GetUserProfileFromStorage(account.ID), Is.Not.Null);
            Assert.That(m_users.GetUserProfileFromStorage(UUID.Random()), Is.Null, "no such account is an answer");

            m_store.Fail = true;
            Assert.That(() => m_users.GetUserProfileFromStorage(account.ID), Throws.TypeOf<AccountLookupFailedException>());
        }

        [Test]
        public void ALogOffWhoseAccountCannotBeReadFailsAndOneWhoseAccountIsGoneHasNoAgent()
        {
            UserProfileData account = Account();
            m_store.Fail = true;

            Assert.That(m_users.LogOffSession(account.ID, UUID.Random(), UUID.Random(), 1, new LibreMetaverse.Vector3(), new LibreMetaverse.Vector3()), Is.EqualTo(UserProfileManager.LogoffOutcome.Failed),
                "the session is not known to be over, and nothing says it is");

            m_store.Fail = false;
            Assert.That(m_users.LogOffSession(UUID.Random(), UUID.Random(), UUID.Random(), 1, new LibreMetaverse.Vector3(), new LibreMetaverse.Vector3()), Is.EqualTo(UserProfileManager.LogoffOutcome.NoAgent));
        }

        // ---- the lookups themselves ----

        private sealed class UserServerUsers : UserProfileManager
        {
            public UserServerUsers(IUserDataPlugin plugin, int profileSeconds) : base(null, UserDataCaching.UserServer(profileSeconds)) { AddPlugin(plugin); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        [Test]
        public void AnAccountIsFoundByNameAnAbsentOneIsAnAnsweredNullAndAFailureIsNoAnswer()
        {
            UserProfileData account = Account();

            UserProfileData found = m_users.LookUpUserProfile("Ada", "Resident", false, out bool answered);
            Assert.That(found?.ID, Is.EqualTo(account.ID));
            Assert.That(answered, Is.True);

            Assert.That(m_users.LookUpUserProfile("Nobody", "Here", false, out answered), Is.Null);
            Assert.That(answered, Is.True, "no such account is an answer");

            m_store.Fail = true;
            Assert.That(m_users.LookUpUserProfile("Someone", "Else", false, out answered), Is.Null);
            Assert.That(answered, Is.False, "a failed read is not an answer");
        }

        [Test]
        public void AFailedForcedLookupOfACachedAccountLeavesWhatWasCachedAndIsNoAnswer()
        {
            UserProfileData account = Account();
            Assert.That(m_users.LookUpUserProfile(account.ID, false, out _), Is.Not.Null, "the first read caches the account");
            m_store.Fail = true;

            Assert.That(m_users.LookUpUserProfile(account.ID, true, out bool answered), Is.Null, "past the cache, the read fails");
            Assert.That(answered, Is.False);

            Assert.That(m_users.LookUpUserProfile(account.ID, false, out answered)?.ID, Is.EqualTo(account.ID), "the cached copy is still there, and it is the answer of an unforced lookup");
            Assert.That(answered, Is.True);
        }

        [Test]
        public void TheUserServersLookupAlsoReadsTheAgentStrictlyAndAFailureOfThatIsNoAnswerEither()
        {
            (IUserDataPlugin plugin, FailableUserStore store) = FailableUserStore.Make();
            UserServerUsers users = new UserServerUsers(plugin, 0);
            UserProfileData account = new UserProfileData { ID = UUID.Random(), FirstName = "Ada", SurName = "Resident" };
            store.Accounts[account.ID] = account;
            store.Agents[account.ID] = new UserAgentData { ProfileID = account.ID, SessionID = UUID.Random(), AgentOnline = true };

            UserProfileData found = users.LookUpUserProfile(account.ID, true, out bool answered);
            Assert.That(found?.CurrentAgent?.AgentOnline, Is.True);
            Assert.That(answered, Is.True);

            Assert.That(users.LookUpUserAgent(UUID.Random(), true, out answered), Is.Null, "an agent with no row");
            Assert.That(answered, Is.True);

            store.Fail = true;
            Assert.That(users.LookUpUserAgent(account.ID, true, out answered), Is.Null);
            Assert.That(answered, Is.False, "an agent row that could not be read is not 'no session'");

            store.Fail = false;
            store.FailById = true;   // the account's row reads, its agent's does not: the profile is not complete, so the lookup is not an answer
            Assert.That(users.LookUpUserProfile("Ada", "Resident", true, out answered), Is.Null);
            Assert.That(answered, Is.False);
        }

        [Test]
        public void ASearchThatCouldNotBeMadeIsNotOneThatFoundNoOne()
        {
            (IUserDataPlugin plugin, FailableUserStore store) = FailableUserStore.Make();
            UserServerUsers users = new UserServerUsers(plugin, 0);
            store.Pickers.Add(new AvatarPickerAvatar { AvatarID = UUID.Random(), firstName = "Ada", lastName = "Resident" });

            Assert.That(users.LookUpAgentPicker(UUID.Random(), "Ada", out bool answered), Has.Count.EqualTo(1));
            Assert.That(answered, Is.True);

            store.Fail = true;
            Assert.That(users.LookUpAgentPicker(UUID.Random(), "Ada", out answered), Is.Empty);
            Assert.That(answered, Is.False);
        }

        // ---- making an account ----

        [Test]
        public void AnAccountIsNotMadeWhenTheLookupOfItsNameFailed()
        {
            m_store.Fail = true;

            Assert.That(() => m_users.AddUser("Ada", "Resident", "a-good-password", "", 1000, 1000, UUID.Random(), false, out _, out _), Throws.TypeOf<AccountLookupFailedException>(),
                "a name that could not be looked up is never free");
            Assert.That(m_store.Calls, Does.Not.Contain("AddNewUserProfile"));
        }

        [Test]
        public void AnAccountWhoseRowCannotBeReadBackKeepsItsNameClaimAndIsNotSaidToBeNotStored()
        {
            // The database goes away right after the insert: the row may exist, so the claim of the name's skeleton is not given back, and the caller is told the creation failed rather than that nothing was stored.
            MemoryNameStore names = new MemoryNameStore();
            m_users.Names = new NameGuard(names, new NamePolicySettings { Mode = ConfusablesMode.Refuse });
            m_users.Passwords = new PasswordVerifier(new Argon2idHasher());
            m_store.FailAfterAddingAnAccount = true;
            UUID id = UUID.Random();

            Assert.That(() => m_users.AddUser("Ada", "Resident", "a-good-password", "", 1000, 1000, id, false, out _, out _), Throws.TypeOf<AccountLookupFailedException>());

            Assert.That(m_store.Accounts.ContainsKey(id), Is.True, "the row was stored");
            NameVerdict again = m_users.Names.Check(NameSet.Account, AccountRules.CanonicalUserName("Ada", "Resident"), UUID.Random().ToString());
            Assert.That(m_users.Names.Refuses(again), Is.True, "the name's claim is still held");
        }

        // ---- the one function that makes an account ----

        private sealed class CreationFixture
        {
            public readonly FakeAccountUsers Users = new FakeAccountUsers();

            public CreationFixture()
            {
                Users.Names = new NameGuard(new MemoryNameStore(), new NamePolicySettings { Mode = ConfusablesMode.Refuse });
                Users.Passwords = new PasswordVerifier(new Argon2idHasher());
            }
        }

        [Test]
        public void ANameThatCouldNotBeLookedUpIsNotFreeForSignUpsQuestion()
        {
            CreationFixture f = new CreationFixture();
            f.Users.LookupsFail = true;

            AccountCreationResult result = AccountCreation.CheckNameForSignUp(f.Users, "Alice", "Jones");

            Assert.That(result.Outcome, Is.EqualTo(AccountCreationOutcome.Failed), "a failure is a refusal to try again, never 'free'");
        }

        [Test]
        public void NoAccountIsMadeWhenTheNameCouldNotBeLookedUp()
        {
            CreationFixture f = new CreationFixture();
            f.Users.LookupsFail = true;

            AccountCreationResult result = AccountCreation.Create(f.Users, new AccountCreationRequest { FirstName = "Alice", LastName = "Jones", Password = "a-good-password" });

            Assert.That(result.Outcome, Is.EqualTo(AccountCreationOutcome.Failed));
            Assert.That(f.Users.Calls, Is.Empty, "nothing was made, and no hash was paid for");
        }

        [Test]
        public void ACreationThatThrewMayHaveMadeTheAccountWhenTheStoreCannotBeAskedWhetherItIsThere()
        {
            CreationFixture f = new CreationFixture();
            f.Users.Throw = true;
            f.Users.LookupsFailAfterTheCreationIsAsked = true;

            AccountCreationResult result = AccountCreation.Create(f.Users, new AccountCreationRequest { FirstName = "Alice", LastName = "Jones", Password = "a-good-password" });

            Assert.That(result.Outcome, Is.EqualTo(AccountCreationOutcome.Failed));
            Assert.That(result.AccountMayExist, Is.True, "not knowing is not 'no': a single-use code spent on it is not given back");
        }
    }
}
