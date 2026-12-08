using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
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
    /// The two writes of where an agent is, <c>agent_location</c> (from the messaging servers) and <c>update_user_current_region</c>, change the columns they change in one statement that matches the session
    /// and never write the whole agent row back (the owner's bug class: a login that commits a new session between the read and the write was overwritten by the old row, and a late call for an old session rewrote
    /// the new session's row). A 10.1 region names its session (<c>SessionID</c> of <c>agent_location</c>, <c>session_id</c> of <c>update_user_current_region</c>, both optional); with none (a 10.0.x sender) the session the
    /// server read is used.
    /// </summary>
    [TestFixture]
    public class LocationSessionTests
    {
        private static readonly IPEndPoint Remote = new IPEndPoint(IPAddress.Loopback, 1);

        private sealed class Accounts : UserDataBaseService
        {
            public UserProfileData Stored;
            public Action AfterRead;
            public bool WriteFails;
            public readonly List<UserAgentData> Written = new List<UserAgentData>();
            public readonly List<(UUID Session, UUID Region, ulong Handle, bool Online)> Attempts = new List<(UUID, UUID, ulong, bool)>();
            public int Reads;

            public Accounts() : base(null, UserDataCaching.UserServer(0)) { }

            private static UserAgentData Copy(UserAgentData row)
            {
                return row == null ? null : new UserAgentData { ProfileID = row.ProfileID, SessionID = row.SessionID, SecureSessionID = row.SecureSessionID, AgentOnline = row.AgentOnline, Handle = row.Handle, Region = row.Region };
            }

            public override UserProfileData GetUserProfile(UUID uuid, bool forceRefresh)
            {
                Reads++;
                if (Stored == null || Stored.ID != uuid)
                    return null;
                UserProfileData copy = new UserProfileData { ID = Stored.ID, FirstName = Stored.FirstName, SurName = Stored.SurName, CurrentAgent = Copy(Stored.CurrentAgent) };
                Action after = AfterRead;
                AfterRead = null;
                after?.Invoke();
                return copy;
            }

            public override bool UpdateAgentLocation(UUID agent, UUID session, UUID region, ulong regionHandle, bool markOnline)
            {
                if (WriteFails)
                    throw new InvalidOperationException("the statement failed");
                Attempts.Add((session, region, regionHandle, markOnline));
                if (Stored == null || Stored.ID != agent || Stored.CurrentAgent == null || Stored.CurrentAgent.SessionID != session)
                    return false;
                Stored.CurrentAgent.Region = region;
                Stored.CurrentAgent.Handle = regionHandle;
                if (markOnline)
                    Stored.CurrentAgent.AgentOnline = true;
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
        private UUID m_agent, m_session, m_region;

        [SetUp]
        public void SetUp()
        {
            m_accounts = new Accounts();
            m_manager = new UserManager(m_accounts);
            m_agent = UUID.Random();
            m_session = UUID.Random();
            m_region = UUID.Random();
            m_accounts.Stored = new UserProfileData { ID = m_agent, FirstName = "T", SurName = "R" };
            m_accounts.Stored.CurrentAgent = new UserAgentData { ProfileID = m_agent, SessionID = m_session, SecureSessionID = UUID.Random(), AgentOnline = false, Handle = 5, Region = UUID.Random() };
        }

        private void LoginCommits(UUID newSession)
        {
            m_accounts.Stored.CurrentAgent = new UserAgentData { ProfileID = m_agent, SessionID = newSession, SecureSessionID = UUID.Random(), AgentOnline = true, Handle = 9, Region = UUID.Random() };
        }

        // ---- agent_location: UserManager.HandleAgentLocation ----

        [Test]
        public void ALocationThatNamesTheCurrentSessionWritesTheLocationAndTheOnlineMarkAndNoWholeRow()
        {
            m_manager.HandleAgentLocation(m_agent, m_region, 1099511628032000UL, m_session);

            Assert.That(m_accounts.Attempts, Is.EqualTo(new[] { (m_session, m_region, 1099511628032000UL, true) }));
            Assert.That(m_accounts.Stored.CurrentAgent.Region, Is.EqualTo(m_region));
            Assert.That(m_accounts.Stored.CurrentAgent.Handle, Is.EqualTo(1099511628032000UL));
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.True);
            Assert.That(m_accounts.Written, Is.Empty, "no whole row is written back");
            Assert.That(m_accounts.Reads, Is.EqualTo(0), "the caller named its session: there is nothing to read");
        }

        [Test]
        public void ALocationOfAnOldSessionAfterANewLoginTouchesNothingOfTheNewRow()
        {
            UUID newSession = UUID.Random();
            LoginCommits(newSession);
            UUID newRegion = m_accounts.Stored.CurrentAgent.Region;

            m_manager.HandleAgentLocation(m_agent, m_region, 1099511628032000UL, m_session);

            Assert.That(m_accounts.Stored.CurrentAgent.SessionID, Is.EqualTo(newSession));
            Assert.That(m_accounts.Stored.CurrentAgent.Region, Is.EqualTo(newRegion));
            Assert.That(m_accounts.Stored.CurrentAgent.Handle, Is.EqualTo(9UL));
            Assert.That(m_accounts.Written, Is.Empty);
        }

        [Test]
        public void ALocationFromARegionOfTheEarlierReleaseWithNoSessionWritesTheSessionItRead()
        {
            m_manager.HandleAgentLocation(m_agent, m_region, 1099511628032000UL);

            Assert.That(m_accounts.Attempts, Is.EqualTo(new[] { (m_session, m_region, 1099511628032000UL, true) }));
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.True);
            Assert.That(m_accounts.Written, Is.Empty);
        }

        [Test]
        public void ALocationWithNoSessionDoesNotOverwriteALoginThatCommittedAfterTheRead()
        {
            UUID newSession = UUID.Random();
            m_accounts.AfterRead = () => LoginCommits(newSession);
            UUID newRegion = m_accounts.Stored.CurrentAgent.Region;

            m_manager.HandleAgentLocation(m_agent, m_region, 1099511628032000UL);

            Assert.That(m_accounts.Stored.CurrentAgent.SessionID, Is.EqualTo(newSession), "the new session is still the row's");
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.True);
            Assert.That(m_accounts.Stored.CurrentAgent.Handle, Is.EqualTo(9UL));
            Assert.That(m_accounts.Written, Is.Empty);
        }

        [Test]
        public void ALocationForAnAgentWithNoAgentRowMakesNoRow()
        {
            m_accounts.Stored.CurrentAgent = null;

            m_manager.HandleAgentLocation(m_agent, m_region, 5);
            m_manager.HandleAgentLocation(UUID.Random(), m_region, 5);

            Assert.That(m_accounts.Attempts, Is.Empty);
            Assert.That(m_accounts.Written, Is.Empty);
        }

        [Test]
        public void ALocationWhoseStatementFailsIsLoggedAndNeverThrowsToTheCaller()
        {
            m_accounts.WriteFails = true;

            Assert.That(() => m_manager.HandleAgentLocation(m_agent, m_region, 5, m_session), Throws.Nothing);
            Assert.That(m_accounts.Written, Is.Empty);
        }

        // ---- agent_location: the messaging servers' call arriving at the user server ----

        private sealed class Spy
        {
            public readonly List<(UUID Agent, UUID Region, ulong Handle, UUID Session)> Calls = new List<(UUID, UUID, ulong, UUID)>();
        }

        private (MessageServersConnector Connector, Spy Spy) Connector()
        {
            MessageServersConnector connector = new MessageServersConnector(new MessageServerRegistry(new MemoryMessageServerStore(), TimeSpan.FromMinutes(3), TimeSpan.Zero));
            Spy spy = new Spy();
            connector.OnAgentLocation += (agent, region, handle, session) => spy.Calls.Add((agent, region, handle, session));
            return (connector, spy);
        }

        private Hashtable Location(string session = null)
        {
            Hashtable data = new Hashtable { ["AgentID"] = m_agent.ToString(), ["RegionUUID"] = m_region.ToString(), ["RegionHandle"] = "1099511628032000" };
            if (session != null)
                data["SessionID"] = session;
            return data;
        }

        [Test]
        public void TheConnectorHandsOnTheSessionTheLocationNames()
        {
            var (connector, spy) = Connector();

            XmlRpcResponse response = connector.AgentLocation(new XmlRpcRequest("agent_location", new ArrayList { Location(m_session.ToString()) }), Remote);

            Assert.That(spy.Calls, Is.EqualTo(new[] { (m_agent, m_region, 1099511628032000UL, m_session) }));
            Assert.That(((Hashtable)response.Value)["responsestring"], Is.EqualTo("TRUE"));
        }

        [Test]
        public void TheConnectorHandsOnNoSessionForARegionOfTheEarlierRelease()
        {
            var (connector, spy) = Connector();

            XmlRpcResponse response = connector.AgentLocation(new XmlRpcRequest("agent_location", new ArrayList { Location() }), Remote);

            Assert.That(spy.Calls, Is.EqualTo(new[] { (m_agent, m_region, 1099511628032000UL, UUID.Zero) }));
            Assert.That(((Hashtable)response.Value)["responsestring"], Is.EqualTo("TRUE"));
        }

        [Test]
        public void ASessionThatIsNotAnIdIsNotTakenForNoSessionAndNothingIsHandedOn()
        {
            var (connector, spy) = Connector();

            XmlRpcResponse response = connector.AgentLocation(new XmlRpcRequest("agent_location", new ArrayList { Location("not-a-uuid") }), Remote);

            Assert.That(response.IsFault, Is.False);
            Assert.That(spy.Calls, Is.Empty, "taking it for 'none' would write whatever session the row has now, which is what naming a session is there to prevent");
            Assert.That(((Hashtable)response.Value).ContainsKey("responsestring"), Is.False, "the caller is told it was not done");
        }

        // ---- update_user_current_region ----

        private XmlRpcResponse AtRegion(string session = null, string region = null, string handle = "1099511628032000")
        {
            Hashtable data = new Hashtable { ["avatar_id"] = m_agent.ToString(), ["region_uuid"] = region ?? m_region.ToString(), ["region_handle"] = handle };
            if (session != null)
                data["session_id"] = session;
            return m_manager.XmlRPCAtRegion(new XmlRpcRequest("update_user_current_region", new ArrayList { data }), Remote);
        }

        private static string Answer(XmlRpcResponse response)
        {
            return (string)((Hashtable)response.Value)["returnString"];
        }

        [Test]
        public void ARegionUpdateThatNamesTheCurrentSessionWritesTheRegionAndTheHandleOnly()
        {
            XmlRpcResponse response = AtRegion(m_session.ToString());

            Assert.That(Answer(response), Is.EqualTo("TRUE"));
            Assert.That(m_accounts.Attempts, Is.EqualTo(new[] { (m_session, m_region, 1099511628032000UL, false) }), "it never marks the agent online: that is the login's and agent_location's");
            Assert.That(m_accounts.Stored.CurrentAgent.Region, Is.EqualTo(m_region));
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.False);
            Assert.That(m_accounts.Written, Is.Empty);
        }

        [Test]
        public void ARegionUpdateOfAnOldSessionAfterANewLoginTouchesNothingAndSaysSo()
        {
            UUID newSession = UUID.Random();
            LoginCommits(newSession);

            XmlRpcResponse response = AtRegion(m_session.ToString());

            Assert.That(Answer(response), Is.EqualTo("FALSE"));
            Assert.That(m_accounts.Stored.CurrentAgent.SessionID, Is.EqualTo(newSession));
            Assert.That(m_accounts.Stored.CurrentAgent.Handle, Is.EqualTo(9UL));
            Assert.That(m_accounts.Written, Is.Empty);
        }

        [Test]
        public void ARegionUpdateWithNoSessionWritesTheSessionItRead()
        {
            XmlRpcResponse response = AtRegion();

            Assert.That(Answer(response), Is.EqualTo("TRUE"));
            Assert.That(m_accounts.Attempts, Is.EqualTo(new[] { (m_session, m_region, 1099511628032000UL, false) }));
            Assert.That(m_accounts.Written, Is.Empty);
        }

        [Test]
        public void ARegionUpdateWithNoSessionDoesNotOverwriteALoginThatCommittedAfterTheRead()
        {
            UUID newSession = UUID.Random();
            m_accounts.AfterRead = () => LoginCommits(newSession);

            XmlRpcResponse response = AtRegion();

            Assert.That(Answer(response), Is.EqualTo("FALSE"));
            Assert.That(m_accounts.Stored.CurrentAgent.SessionID, Is.EqualTo(newSession));
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.True);
            Assert.That(m_accounts.Stored.CurrentAgent.Handle, Is.EqualTo(9UL));
            Assert.That(m_accounts.Written, Is.Empty);
        }

        [Test]
        public void ARegionUpdateWithAMalformedSessionWritesNothingAndIsNotTakenForNoSession()
        {
            XmlRpcResponse response = AtRegion("not-a-uuid");

            Assert.That(response.IsFault, Is.False);
            Assert.That(Answer(response), Is.EqualTo("FALSE"));
            Assert.That(m_accounts.Attempts, Is.Empty);
            Assert.That(m_accounts.Written, Is.Empty);
        }

        [Test]
        public void ARegionUpdateWithAMalformedRegionOrHandleWritesNothing()
        {
            Assert.That(Answer(AtRegion(region: "not-a-uuid")), Is.EqualTo("FALSE"), "a zero region is no region: it is not written over the stored one");
            Assert.That(Answer(AtRegion(handle: "twelve")), Is.EqualTo("FALSE"));

            Assert.That(m_accounts.Attempts, Is.Empty);
            Assert.That(m_accounts.Written, Is.Empty);
        }

        [Test]
        public void ARegionUpdateForAnAgentWithNoAgentRowMakesNoRow()
        {
            m_accounts.Stored.CurrentAgent = null;

            Assert.That(Answer(AtRegion()), Is.EqualTo("FALSE"));
            Assert.That(m_accounts.Attempts, Is.Empty);
            Assert.That(m_accounts.Written, Is.Empty);
        }
    }
}
