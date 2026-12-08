using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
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
    /// The review of A8 stage 4 (ADR 0048 points 5 and 6): a database read that failed is no answer and never <c>stale</c>; <c>agent_session_ended</c> writes one conditional statement and never a whole row that
    /// could overwrite a new login's session; <c>agent_held</c> of an account that is marked offline is <c>stale</c>; a login's drop reaches the holders before anything slower.
    /// </summary>
    [TestFixture]
    public class HeldSessionReviewTests
    {
        private static readonly IPEndPoint Remote = new IPEndPoint(IPAddress.Loopback, 1);

        private sealed class Accounts : UserProfileManager
        {
            public UserProfileData Stored;
            public bool ReadFails;                 // the agents query throws (the data layer swallows it and the profile comes back with no agent)
            public Action AfterRead;               // runs after a read returns its copy (another copy of the user server, or the login, writes in between)
            public readonly List<UserAgentData> Written = new List<UserAgentData>();   // whole-row writes (CommitAgent)
            public readonly List<(UUID Session, int LogoutTime)> Ended = new List<(UUID, int)>();   // conditional updates that matched

            public Accounts() : base(null) { }

            private static UserAgentData Copy(UserAgentData row)
            {
                return row == null ? null : new UserAgentData { ProfileID = row.ProfileID, SessionID = row.SessionID, SecureSessionID = row.SecureSessionID, AgentOnline = row.AgentOnline, Handle = row.Handle };
            }

            public override UserProfileData GetUserProfile(UUID uuid, bool forceRefresh)
            {
                if (Stored == null || Stored.ID != uuid)
                    return null;
                UserProfileData copy = new UserProfileData { ID = Stored.ID, FirstName = Stored.FirstName, SurName = Stored.SurName };
                if (!ReadFails)
                    copy.CurrentAgent = Copy(Stored.CurrentAgent);   // a failed read leaves the profile with no agent, as FetchUserProfile does
                return copy;
            }

            public override UserAgentData ReadAgentSession(UUID agent)
            {
                if (ReadFails)
                    throw new InvalidOperationException("the agents query failed");
                if (Stored == null || Stored.ID != agent)
                    return null;
                UserAgentData copy = Copy(Stored.CurrentAgent);
                Action after = AfterRead;
                AfterRead = null;
                after?.Invoke();
                return copy;
            }

            public override bool EndAgentSession(UUID agent, UUID session, int logoutTime)
            {
                if (ReadFails)
                    throw new InvalidOperationException("the agents statement failed");
                if (Stored == null || Stored.ID != agent || Stored.CurrentAgent == null || Stored.CurrentAgent.SessionID != session)
                    return false;
                Stored.CurrentAgent.AgentOnline = false;
                Ended.Add((session, logoutTime));
                return true;
            }

            public override bool CommitAgent(ref UserProfileData profile)
            {
                Written.Add(new UserAgentData { SessionID = profile.CurrentAgent.SessionID, AgentOnline = profile.CurrentAgent.AgentOnline });
                Stored.CurrentAgent = profile.CurrentAgent;   // AddUserAgent replaces the whole row
                return true;
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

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
            public readonly List<ulong> Sent = new List<ulong>();
            public Action<ulong> BeforeSend;
            public Service(Accounts users, UserConfig config, Regions regions) : base(users, null, null, null, config, "welcome", regions) { }
            protected override void SendLogOffUser(RegionProfileData region, List<object> sendParams)
            {
                BeforeSend?.Invoke(region.regionHandle);
                lock (Sent) Sent.Add(region.regionHandle);
            }
            public ulong[] Calls { get { lock (Sent) return Sent.ToArray(); } }
        }

        private Accounts m_accounts;
        private Service m_service;
        private MemoryHeldAgentStore m_held;
        private UUID m_agent, m_session;
        private readonly List<UUID> m_endedEvents = new List<UUID>();

        [SetUp]
        public void SetUp()
        {
            m_accounts = new Accounts();
            m_service = new Service(m_accounts, new UserConfig { GridSendKey = "k", GridRecvKey = "k", GridServerURL = new Uri("http://127.0.0.1:1/") }, new Regions());
            m_held = new MemoryHeldAgentStore();
            m_service.HeldAgents = m_held;
            m_endedEvents.Clear();
            m_service.OnHeldSessionEnded += m_endedEvents.Add;
            m_agent = UUID.Random();
            m_session = UUID.Random();
            m_accounts.Stored = new UserProfileData { ID = m_agent, FirstName = "T", SurName = "R" };
            m_accounts.Stored.CurrentAgent = new UserAgentData { ProfileID = m_agent, SessionID = m_session, SecureSessionID = UUID.Random(), AgentOnline = true, Handle = 100 };
        }

        private static XmlRpcRequest Request(string method, params (string Key, object Value)[] members)
        {
            Hashtable data = new Hashtable();
            foreach ((string key, object value) in members)
                data[key] = value;
            return new XmlRpcRequest(method, new ArrayList { data });
        }

        private static string Result(XmlRpcResponse response)
        {
            return response.IsFault ? "fault" : (string)((Hashtable)response.Value)["result"];
        }

        private XmlRpcResponse Held(UUID session, ulong handle)
        {
            return m_service.XmlRPCAgentHeld(Request("agent_held", ("agent_id", m_agent.ToString()), ("session_id", session.ToString()), ("region_handle", handle.ToString()), ("time_left_ms", "30000")), Remote);
        }

        private XmlRpcResponse Ended(UUID session, ulong handle)
        {
            return m_service.XmlRPCAgentSessionEnded(Request("agent_session_ended", ("agent_id", m_agent.ToString()), ("session_id", session.ToString()), ("region_handle", handle.ToString()), ("message", "m")), Remote);
        }

        // ---- S1: a read that failed is no answer ----

        // MySQLUserData.GetAgentByUUID swallows a database error and returns null; the profile manager then leaves the account with no agent. That read as "not the current session", and a region that
        // is told stale ends the held avatar and kicks the parked circuit, which a viewer takes from any region: the whole session is lost.
        [Test]
        public void AnAgentRowThatCouldNotBeReadIsNotStale()
        {
            m_accounts.ReadFails = true;

            Assert.That(Result(Held(m_session, 22)), Is.EqualTo("fault"), "a database error is no answer, not a newer login");
            Assert.That(m_held.List(m_agent), Is.Empty);
        }

        [Test]
        public async Task AnEndWhenTheAgentRowCouldNotBeReadIsAFaultAndChangesNothing()
        {
            m_held.Add(m_agent, m_session, 11, TimeSpan.FromSeconds(60));
            m_accounts.ReadFails = true;

            Assert.That(Result(Ended(m_session, 22)), Is.EqualTo("fault"));
            await m_service.WhenHeldDropsAreDone();

            Assert.That(m_service.Calls, Is.Empty, "no region is told the session is over");
            Assert.That(m_endedEvents, Is.Empty);
            Assert.That(m_accounts.Ended, Is.Empty);
            Assert.That(m_held.List(m_agent), Has.Count.EqualTo(1), "the list is kept: nothing was decided");
        }

        [Test]
        public async Task AnEndWhenTheConditionalUpdateCouldNotBeRunIsAFaultAndTellsNoRegion()
        {
            m_held.Add(m_agent, m_session, 11, TimeSpan.FromSeconds(60));
            m_accounts.AfterRead = () => m_accounts.ReadFails = true;   // the first read works, the statement fails

            Assert.That(Result(Ended(m_session, 22)), Is.EqualTo("fault"));
            await m_service.WhenHeldDropsAreDone();

            Assert.That(m_service.Calls, Is.Empty);
            Assert.That(m_endedEvents, Is.Empty);
        }

        [Test]
        public void AnAgentWithNoRowAtAllIsStillStale()
        {
            Assert.That(Result(Held(m_session, 22)), Is.EqualTo("ok"));
            m_accounts.Stored = null;

            Assert.That(Result(Held(m_session, 22)), Is.EqualTo("stale"), "a read that worked and found no one");
        }

        // ---- S2: the end is one conditional update ----

        // agent_session_ended checked the session and then wrote back the whole agent row it read (CommitAgent -> AddUserAgent replaces the row): a login that committed its new session in between was
        // overwritten with the old session id, marked offline.
        [Test]
        public void AnEndThatRacesALoginNeverWritesBackTheOldSession()
        {
            UUID newSession = UUID.Random();
            m_accounts.AfterRead = () =>
                m_accounts.Stored.CurrentAgent = new UserAgentData { ProfileID = m_agent, SessionID = newSession, SecureSessionID = UUID.Random(), AgentOnline = true, Handle = 200 };

            Ended(m_session, 22);

            Assert.That(m_accounts.Stored.CurrentAgent.SessionID, Is.EqualTo(newSession), "the new login's session row must survive");
            Assert.That(m_accounts.Stored.CurrentAgent.AgentOnline, Is.True);
            Assert.That(m_accounts.Written, Is.Empty, "no whole-row write");
        }

        [Test]
        public async Task AnEndThatLostTheRaceIsStaleAndTellsNoRegionAndNoMessagingServer()
        {
            m_held.Add(m_agent, m_session, 11, TimeSpan.FromSeconds(60));
            m_accounts.AfterRead = () =>
                m_accounts.Stored.CurrentAgent = new UserAgentData { ProfileID = m_agent, SessionID = UUID.Random(), SecureSessionID = UUID.Random(), AgentOnline = true, Handle = 200 };

            Assert.That(Result(Ended(m_session, 22)), Is.EqualTo("stale"));
            await m_service.WhenHeldDropsAreDone();

            Assert.That(m_service.Calls, Is.Empty);
            Assert.That(m_endedEvents, Is.Empty, "the messaging servers are not told a session that is not over");
        }

        [Test]
        public async Task AnEndThatWinsWritesTheOneConditionalUpdateAndNoWholeRow()
        {
            m_held.Add(m_agent, m_session, 11, TimeSpan.FromSeconds(60));

            Assert.That(Result(Ended(m_session, 22)), Is.EqualTo("ok"));
            await m_service.WhenHeldDropsAreDone();

            Assert.That(m_accounts.Ended.Select(e => e.Session).ToArray(), Is.EqualTo(new[] { m_session }));
            Assert.That(m_accounts.Ended.Single().LogoutTime, Is.GreaterThan(0));
            Assert.That(m_accounts.Written, Is.Empty);
            Assert.That(m_service.Calls, Is.EqualTo(new ulong[] { 11 }));
            Assert.That(m_endedEvents, Is.EqualTo(new[] { m_agent }));
        }

        // ---- N1: an account marked offline holds nothing ----

        // The login marks the old session offline, then reads the list and drops it, and only then commits the new session. An agent_held of the old session that lands between would list a region that nothing ever drops.
        [Test]
        public void AnAgentHeldAfterTheLoginsDropIsNotListedForTheOldSession()
        {
            m_accounts.Stored.CurrentAgent.AgentOnline = false;
            UserProfileData p = m_accounts.GetUserProfile(m_agent, true);
            m_service.LogOffUser(p, "relog");
            m_service.WhenHeldDropsAreDone().Wait();

            string answer = Result(Held(m_session, 22));   // before CreateAgent/CommitAgent of the new session

            Assert.That(answer, Is.EqualTo("stale"), "the account is marked offline: the old session is over");
            Assert.That(m_held.List(m_agent), Is.Empty);
        }

        [Test]
        public void TheFirstAgentHeldOfASessionThatIsOnlineIsStillOk()
        {
            Assert.That(Result(Held(m_session, 22)), Is.EqualTo("ok"));
            Assert.That(m_held.List(m_agent).Single().Handle, Is.EqualTo(22UL));
        }

        [Test]
        public async Task AnEndOfASessionThatIsMarkedOfflineAlreadyIsStillTakenAndDropsTheList()
        {
            // an operator logged the account off: the region's end still ends the session and tells the others
            m_held.Add(m_agent, m_session, 11, TimeSpan.FromSeconds(60));
            m_accounts.Stored.CurrentAgent.AgentOnline = false;

            Assert.That(Result(Ended(m_session, 22)), Is.EqualTo("ok"));
            await m_service.WhenHeldDropsAreDone();

            Assert.That(m_service.Calls, Is.EqualTo(new ulong[] { 11 }));
        }

        // ---- N5: the holders are told first ----

        // A new login's viewer can reach a holder before the background drop and have its circuit refused. The drops to the listed regions start before the two sends to the region the agent was last seen in
        // (which can wait for a time-out when that region is down).
        [Test]
        public async Task TheListedRegionsAreToldBeforeTheRegionTheAgentWasLastSeenIn()
        {
            m_held.Add(m_agent, m_session, 11, TimeSpan.FromSeconds(60));
            m_held.Add(m_agent, m_session, 12, TimeSpan.FromSeconds(60));
            m_service.BeforeSend = handle =>
            {
                if (handle != 100)
                    return;
                // the last-seen region is slow: it answers only when both holders have been told (or after two seconds)
                DateTime until = DateTime.UtcNow.AddSeconds(2);
                while (DateTime.UtcNow < until && m_service.Calls.Count(h => h == 11 || h == 12) < 2)
                    Thread.Sleep(5);
            };

            m_service.LogOffUser(m_accounts.GetUserProfile(m_agent, true), "relog");
            await m_service.WhenHeldDropsAreDone();

            ulong[] order = m_service.Calls;
            Assert.That(Array.IndexOf(order, 100UL), Is.GreaterThanOrEqualTo(2), "both holders were told before the last-seen region's first send: " + string.Join(",", order));
            Assert.That(order.Count(h => h == 100), Is.EqualTo(2), "the last-seen region is told its two sends, as ever");
        }
    }
}
