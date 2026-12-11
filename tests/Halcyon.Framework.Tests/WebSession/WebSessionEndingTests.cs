using System;
using System.Collections.Generic;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Security;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.WebSession
{
    /// <summary>
    /// The hooks that end a browser's sessions when the account's login does (ADR 0051 decision 10.5, brief 123 item C4 stage 1): every write that marks an agent session offline goes through
    /// <see cref="UserProfileManager.EndAgentSession(UUID, UUID, int, AgentLogoffPlace)"/> and tells <see cref="WebSessionEnding"/>; a password reset ends them all. The hook never throws and never runs when the write did not
    /// match the agent's current session (a late call for an old session ends nothing).
    /// </summary>
    [TestFixture]
    public class WebSessionEndingTests
    {
        private sealed class RecordingEnder : IWebSessionEnder
        {
            public readonly List<(UUID Account, UUID Session)> LoginSessions = new List<(UUID, UUID)>();
            public readonly List<UUID> Accounts = new List<UUID>();
            public bool Throw;

            public void EndLoginSession(UUID account, UUID loginSession)
            {
                if (Throw)
                    throw new InvalidOperationException("the shared store is away");
                LoginSessions.Add((account, loginSession));
            }

            public int EndAccount(UUID account)
            {
                if (Throw)
                    throw new InvalidOperationException("the shared store is away");
                Accounts.Add(account);
                return 2;
            }
        }

        /// <summary>The data layer's plugin: a session matches while <see cref="Matches"/> is set; an account is found by name.</summary>
        public class Plugin : DispatchProxy
        {
            public Users Owner;

            protected override object Invoke(MethodInfo method, object[] args)
            {
                switch (method.Name)
                {
                    case "EndAgentSession":
                        return Owner.Matches;
                    case "GetUserByName":
                        return Owner.Account;
                    case "SetUserPassword":
                        return true;
                }
                return method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
            }
        }

        public sealed class Users : UserProfileManager
        {
            public bool Matches = true;
            public UserProfileData Account;

            public Users()
                : base(null)
            {
                IUserDataPlugin plugin = DispatchProxy.Create<IUserDataPlugin, Plugin>();
                ((Plugin)(object)plugin).Owner = this;
                AddPlugin(plugin);
            }

            public override UserProfileData GetUserProfile(UUID uuid, bool forceRefresh) { return Account != null && Account.ID == uuid ? Account : null; }
            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        private static readonly UUID Agent = new UUID("11111111-2222-3333-4444-555555555555");
        private static readonly UUID Session = new UUID("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

        private RecordingEnder m_ender;
        private Users m_users;

        [SetUp]
        public void SetUp()
        {
            m_ender = new RecordingEnder();
            WebSessionEnding.Current = m_ender;
            m_users = new Users { Account = new UserProfileData { ID = Agent, FirstName = "Test", SurName = "User", CurrentAgent = new UserAgentData { ProfileID = Agent, SessionID = Session, AgentOnline = true } } };
        }

        [TearDown]
        public void TearDown()
        {
            WebSessionEnding.Current = null;
        }

        [Test]
        public void ASessionThatEndsEndsTheBrowsersOfThatLoginSession()
        {
            Assert.That(m_users.EndAgentSession(Agent, Session, 100), Is.True);

            Assert.That(m_ender.LoginSessions, Is.EqualTo(new[] { (Agent, Session) }));
        }

        [Test]
        public void ASessionThatEndsWithAPlaceEndsThemToo()
        {
            m_users.EndAgentSession(Agent, Session, 100, new AgentLogoffPlace());

            Assert.That(m_ender.LoginSessions, Is.EqualTo(new[] { (Agent, Session) }));
        }

        [Test]
        public void ALateCallForAnOldSessionEndsNothing()
        {
            m_users.Matches = false;

            Assert.That(m_users.EndAgentSession(Agent, Session, 100), Is.False);

            Assert.That(m_ender.LoginSessions, Is.Empty, "the agent's current session was not that one: its browsers stay");
        }

        [Test]
        public void ALogOffThroughTheRegionPathEndsThem()
        {
            m_users.LogOffSession(Agent, Session, UUID.Zero, 0, Vector3.Zero, Vector3.Zero);

            Assert.That(m_ender.LoginSessions, Does.Contain((Agent, Session)));
        }

        private sealed class LoginOver : Halcyon.Framework.Communications.Services.LoginService
        {
            public LoginOver(UserProfileManager users) : base(users, null, null, null, null) { }

            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, Halcyon.Framework.Communications.Services.LoginResponse response, string clientVersion) { return false; }

            public void EndFormer(UserProfileData profile) { EndFormerSession(profile); }
        }

        [Test]
        public void ANewLoginThatEndsTheFormerSessionEndsItsBrowsersToo()
        {
            UserProfileData profile = new UserProfileData { ID = Agent, CurrentAgent = new UserAgentData { ProfileID = Agent, SessionID = Session, AgentOnline = true } };

            new LoginOver(m_users).EndFormer(profile);

            Assert.That(m_ender.LoginSessions, Is.EqualTo(new[] { (Agent, Session) }));
        }

        [Test]
        public void ThePasswordAnOperatorSetsEndsEveryBrowserOfTheAccount()
        {
            Assert.That(m_users.ResetUserPassword("Test", "User", "a new password 12345"), Is.True);

            Assert.That(m_ender.Accounts, Is.EqualTo(new[] { Agent }));
        }

        [Test]
        public void AResetThatDidNotStoreEndsNothing()
        {
            m_users.Account = null;

            Assert.That(m_users.ResetUserPassword("No", "Body", "a new password 12345"), Is.False);

            Assert.That(m_ender.Accounts, Is.Empty);
        }

        [Test]
        public void AnEnderThatThrowsNeverBreaksTheLogOff()
        {
            m_ender.Throw = true;

            Assert.That(() => m_users.EndAgentSession(Agent, Session, 100), Throws.Nothing);
            Assert.That(() => m_users.ResetUserPassword("Test", "User", "a new password 12345"), Throws.Nothing);
        }

        [Test]
        public void WithNoEnderTheHooksDoNothing()
        {
            WebSessionEnding.Current = null;

            Assert.That(WebSessionEnding.LoginSession(Agent, Session), Is.False);
            Assert.That(WebSessionEnding.Account(Agent, "block"), Is.EqualTo(0));
            Assert.That(m_users.EndAgentSession(Agent, Session, 100), Is.True);
        }

        [Test]
        public void TheAccountHookSaysHowManyEnded()
        {
            Assert.That(WebSessionEnding.Account(Agent, "delete"), Is.EqualTo(2));
            Assert.That(WebSessionEnding.Account(UUID.Zero, "delete"), Is.EqualTo(0), "no account, nothing asked of the store");
            Assert.That(m_ender.Accounts, Is.EqualTo(new[] { Agent }));
        }

        [Test]
        public void TheAccountHookSaysZeroWhenTheEnderThrows()
        {
            m_ender.Throw = true;

            Assert.That(WebSessionEnding.Account(Agent, "delete"), Is.EqualTo(0));
        }
    }
}
