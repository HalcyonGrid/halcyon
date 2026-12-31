using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using Halcyon.AdminApi.Grid;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Grid.UserServer.Modules;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// The log-offs the user server does end one session by one conditional statement and never write the whole agent row back (the owner's bug: a login that commits between the read and the write was
    /// overwritten, and a log-off of an old session marked the new session offline). The region's <c>logout_of_simulator</c> names its session (<c>session_id</c>, optional: a 10.0.x region sends none and the
    /// session the log-off read is used), the admin log-off names the session whose region it told, and the messaging servers' <c>agent_leaving</c> ends the session it read.
    /// </summary>
    [TestFixture]
    public class LogOffSessionTests
    {
        private static readonly IPEndPoint Remote = new IPEndPoint(IPAddress.Loopback, 1);

        private sealed class Accounts : UserDataBaseService
        {
            public UserProfileData Stored;
            public Action AfterRead;
            public readonly List<UserAgentData> Written = new List<UserAgentData>();
            public readonly List<(UUID Session, AgentLogoffPlace Place)> Attempts = new List<(UUID, AgentLogoffPlace)>();
            public readonly List<UserProfileFields> ProfileWrites = new List<UserProfileFields>();

            public Accounts() : base(null, UserDataCaching.UserServer(0)) { }

            private static UserAgentData Copy(UserAgentData row)
            {
                return row == null ? null : new UserAgentData { ProfileID = row.ProfileID, SessionID = row.SessionID, SecureSessionID = row.SecureSessionID, AgentOnline = row.AgentOnline, Handle = row.Handle, Region = row.Region };
            }

            public override UserProfileData GetUserProfile(UUID uuid, bool forceRefresh)
            {
                if (Stored == null || Stored.ID != uuid)
                    return null;
                UserProfileData copy = new UserProfileData { ID = Stored.ID, FirstName = Stored.FirstName, SurName = Stored.SurName, CurrentAgent = Copy(Stored.CurrentAgent) };
                Action after = AfterRead;
                AfterRead = null;
                after?.Invoke();
                return copy;
            }

            public override bool EndAgentSession(UUID agent, UUID session, int logoutTime)
            {
                return EndAgentSession(agent, session, logoutTime, null);
            }

            public override bool EndAgentSession(UUID agent, UUID session, int logoutTime, AgentLogoffPlace place)
            {
                Attempts.Add((session, place));
                if (Stored == null || Stored.ID != agent || Stored.CurrentAgent == null || Stored.CurrentAgent.SessionID != session)
                    return false;
                Stored.CurrentAgent.AgentOnline = false;
                return true;
            }

            public override bool UpdateUserProfile(UserProfileData profile, UserProfileFields fields)
            {
                ProfileWrites.Add(fields);
                return true;
            }

            public override bool CommitAgent(ref UserProfileData profile)
            {
                Written.Add(new UserAgentData { SessionID = profile.CurrentAgent.SessionID, AgentOnline = profile.CurrentAgent.AgentOnline });
                Stored.CurrentAgent = profile.CurrentAgent;
                return true;
            }
        }

        private Accounts m_accounts;
        private UserManager m_manager;
        private readonly List<UUID> m_notified = new List<UUID>();
        private UUID m_agent, m_session;

        [SetUp]
        public void SetUp()
        {
            m_accounts = new Accounts();
            m_manager = new UserManager(m_accounts);
            m_notified.Clear();
            m_manager.OnLogOffUser += m_notified.Add;
            m_agent = UUID.Random();
            m_session = UUID.Random();
            m_accounts.Stored = new UserProfileData { ID = m_agent, FirstName = "T", SurName = "R" };
            m_accounts.Stored.CurrentAgent = new UserAgentData { ProfileID = m_agent, SessionID = m_session, SecureSessionID = UUID.Random(), AgentOnline = true, Handle = 5 };
        }

        private XmlRpcResponse LogOut(string session = null)
        {
            Hashtable data = new Hashtable
            {
                ["avatar_uuid"] = m_agent.ToString(),
                ["region_uuid"] = UUID.Random().ToString(),
                ["region_handle"] = "1099511628032000",
                ["region_pos_x"] = "1", ["region_pos_y"] = "2", ["region_pos_z"] = "3",
                ["lookat_x"] = "0", ["lookat_y"] = "1", ["lookat_z"] = "0",
            };
            if (session != null)
                data["session_id"] = session;
            return m_manager.XmlRPCLogOffUserMethodUUID(new XmlRpcRequest("logout_of_simulator", new ArrayList { data }), Remote);
        }

        private void LoginCommits(UUID newSession)
        {
            m_accounts.Stored.CurrentAgent = new UserAgentData { ProfileID = m_agent, SessionID = newSession, SecureSessionID = UUID.Random(), AgentOnline = true, Handle = 9 };
        }

        // ---- logout_of_simulator ----

        [Test]
        public void ALogOutThatNamesTheCurrentSessionEndsItAndTellsTheMessagingServers()
        {
            LogOut(m_session.ToString());

            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.False);
            Assert.That(m_accounts.Attempts, Has.Count.EqualTo(1));
            Assert.That(m_accounts.Attempts[0].Session, Is.EqualTo(m_session));
            Assert.That(m_accounts.Attempts[0].Place.Handle, Is.EqualTo(1099511628032000UL));
            Assert.That(m_accounts.Attempts[0].Place.Position, Is.EqualTo(new Vector3(1f, 2f, 3f)));
            Assert.That(m_accounts.Written, Is.Empty);
            Assert.That(m_notified, Is.EqualTo(new[] { m_agent }));
        }

        [Test]
        public void ALogOutOfAnOldSessionAfterANewLoginTouchesNothingAndTellsNobodyTheResidentLeft()
        {
            UUID newSession = UUID.Random();
            LoginCommits(newSession);

            LogOut(m_session.ToString());

            Assert.That(m_accounts.Stored.CurrentAgent.SessionID, Is.EqualTo(newSession));
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.True);
            Assert.That(m_accounts.Written, Is.Empty);
            Assert.That(m_notified, Is.Empty, "the resident is online in the new session: the messaging servers are not told otherwise");
        }

        [Test]
        public void ALogOutFromARegionOfTheEarlierReleaseWithNoSessionEndsTheSessionItRead()
        {
            LogOut();

            Assert.That(m_accounts.Attempts, Has.Count.EqualTo(1));
            Assert.That(m_accounts.Attempts[0].Session, Is.EqualTo(m_session));
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.False);
            Assert.That(m_notified, Is.EqualTo(new[] { m_agent }));
        }

        [Test]
        public void ALogOutWithNoSessionDoesNotOverwriteALoginThatCommittedAfterTheRead()
        {
            UUID newSession = UUID.Random();
            m_accounts.AfterRead = () => LoginCommits(newSession);

            LogOut();

            Assert.That(m_accounts.Stored.CurrentAgent.SessionID, Is.EqualTo(newSession));
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.True);
            Assert.That(m_accounts.Written, Is.Empty);
        }

        [Test]
        public void ASessionIdThatIsNotAnIdWritesNothingAndIsNotTakenForNoSession()
        {
            XmlRpcResponse response = LogOut("not-a-uuid");

            Assert.That(response.IsFault, Is.False);
            Assert.That(m_accounts.Attempts, Is.Empty);
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.True);
            Assert.That(m_notified, Is.Empty);
        }

        [Test]
        public void TheEarlierRegionsRequestIsStillAnsweredWithAnEmptyResponse()
        {
            XmlRpcResponse response = LogOut();

            Assert.That(response.IsFault, Is.False);
            Assert.That(response.Value, Is.Null.Or.InstanceOf<Hashtable>());
        }

        // ---- the admin log-off (console logoff-user, POST /v1/users/{id}/logoff) ----

        private sealed class Regions : IRegionProfileRouter
        {
            public RegionProfileData RequestSimProfileData(UUID regionId, Uri gridserverUrl, string gridserverSendkey, string gridserverRecvkey) { return null; }
            public RegionProfileData RequestSimProfileData(ulong regionHandle, Uri gridserverUrl, string gridserverSendkey, string gridserverRecvkey)
            {
                return new RegionProfileData { regionHandle = regionHandle, regionName = "r" + regionHandle, regionSecret = "s" + regionHandle };
            }
            public RegionProfileData RequestSimProfileData(string regionName, Uri gridserverUrl, string gridserverSendkey, string gridserverRecvkey) { return null; }
        }

        private sealed class Service : UserLoginService
        {
            public Action BeforeSend;
            public Service(Accounts users) : base(users, null, null, null, new UserConfig { GridSendKey = "k", GridRecvKey = "k", GridServerURL = new Uri("http://127.0.0.1:1/") }, "welcome", new Regions()) { }
            protected override void SendLogOffUser(RegionProfileData region, List<object> sendParams)
            {
                Action before = BeforeSend;
                BeforeSend = null;
                before?.Invoke();
            }
        }

        [Test]
        public void TheAdminLogOffEndsTheSessionItToldTheRegionAboutAndWritesNoWholeRow()
        {
            Service service = new Service(m_accounts);

            LogoffResult result = service.LogOffAccount(m_accounts.GetUserProfile(m_agent, true), "bye");

            Assert.That(result, Is.EqualTo(LogoffResult.Done));
            Assert.That(m_accounts.Attempts, Has.Count.EqualTo(1));
            Assert.That(m_accounts.Attempts[0].Session, Is.EqualTo(m_session));
            Assert.That(m_accounts.Attempts[0].Place, Is.Null);
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.False);
            Assert.That(m_accounts.Written, Is.Empty);
        }

        [Test]
        public void TheAdminLogOffDoesNotOverwriteALoginThatCommitsWhileTheRegionIsBeingTold()
        {
            Service service = new Service(m_accounts);
            UUID newSession = UUID.Random();
            service.BeforeSend = () => LoginCommits(newSession);

            LogoffResult result = service.LogOffAccount(m_accounts.GetUserProfile(m_agent, true), "bye");

            Assert.That(result, Is.EqualTo(LogoffResult.Done));
            Assert.That(m_accounts.Stored.CurrentAgent.SessionID, Is.EqualTo(newSession));
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.True);
            Assert.That(m_accounts.Written, Is.Empty);
        }

        [Test]
        public void TheAdminLogOffOfAnAccountMarkedOfflineWritesNothing()
        {
            m_accounts.Stored.CurrentAgent.AgentOnline = false;
            Service service = new Service(m_accounts);

            LogoffResult result = service.LogOffAccount(m_accounts.GetUserProfile(m_agent, true), "bye");

            Assert.That(result, Is.EqualTo(LogoffResult.Done), "the region is still told: it may hold the agent");
            Assert.That(m_accounts.Attempts, Is.Empty);
            Assert.That(m_accounts.Written, Is.Empty);
        }

        // ---- agent_leaving ----

        [Test]
        public void AgentLeavingDoesNotOverwriteALoginThatCommittedAfterTheRead()
        {
            UUID newSession = UUID.Random();
            UUID region = m_accounts.Stored.CurrentAgent.Region = UUID.Random();
            m_accounts.AfterRead = () => LoginCommits(newSession);

            m_manager.HandleAgentLeaving(m_agent, region, 5);

            Assert.That(m_accounts.Stored.CurrentAgent.SessionID, Is.EqualTo(newSession));
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.True);
            Assert.That(m_accounts.Written, Is.Empty);
            Assert.That(m_notified, Is.Empty);
        }

        [Test]
        public void AgentLeavingEndsTheSessionItReadWhenItIsStillTheCurrentOne()
        {
            UUID region = m_accounts.Stored.CurrentAgent.Region = UUID.Random();

            m_manager.HandleAgentLeaving(m_agent, region, 5);

            Assert.That(m_accounts.Attempts, Has.Count.EqualTo(1));
            Assert.That(m_accounts.Attempts[0].Session, Is.EqualTo(m_session));
            Assert.That(m_accounts.Attempts[0].Place.Position, Is.Null, "an agent_leaving carries no position: the stored one stays");
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.False);
            Assert.That(m_accounts.Written, Is.Empty);
            Assert.That(m_notified, Is.EqualTo(new[] { m_agent }));
        }
    }
}
