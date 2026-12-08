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
    /// The user server's part of ADR 0048 points 5 and 6 (A8 stage 4): <c>agent_held</c> lists a region for a session (or says <c>stale</c>), <c>agent_session_ended</c> drops the session everywhere and marks the
    /// agent offline only when it is the current session, and a login that finds the account online tells every region listed for the old session, not only the one the agent was last seen in.
    /// </summary>
    [TestFixture]
    public class HeldSessionTests
    {
        private static readonly IPEndPoint Remote = new IPEndPoint(IPAddress.Loopback, 1);

        private sealed class Accounts : UserProfileManager
        {
            public readonly Dictionary<UUID, UserProfileData> Profiles = new Dictionary<UUID, UserProfileData>();
            public readonly List<UUID> Committed = new List<UUID>();

            public Accounts() : base(null) { }

            public override UserProfileData GetUserProfile(UUID uuid, bool forceRefresh)
            {
                return Profiles.TryGetValue(uuid, out UserProfileData profile) ? profile : null;
            }

            public override bool VerifySession(UUID userID, UUID sessionID)
            {
                return Profiles.TryGetValue(userID, out UserProfileData profile) && profile.CurrentAgent != null && profile.CurrentAgent.SessionID == sessionID;
            }

            public override bool CommitAgent(ref UserProfileData profile)
            {
                Committed.Add(profile.ID);
                return true;
            }

            // the strict read and the conditional update the held-session calls use (the database's two statements)
            public override UserAgentData ReadAgentSession(UUID agent)
            {
                if (!Profiles.TryGetValue(agent, out UserProfileData profile) || profile.CurrentAgent == null)
                    return null;
                UserAgentData row = profile.CurrentAgent;
                return new UserAgentData { ProfileID = row.ProfileID, SessionID = row.SessionID, SecureSessionID = row.SecureSessionID, AgentOnline = row.AgentOnline, Handle = row.Handle, LogoutTime = row.LogoutTime };
            }

            public override bool EndAgentSession(UUID agent, UUID session, int logoutTime)
            {
                if (!Profiles.TryGetValue(agent, out UserProfileData profile) || profile.CurrentAgent == null || profile.CurrentAgent.SessionID != session)
                    return false;
                profile.CurrentAgent.AgentOnline = false;
                profile.CurrentAgent.LogoutTime = logoutTime;
                Committed.Add(agent);
                return true;
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        private sealed class Regions : IRegionProfileRouter
        {
            public readonly HashSet<ulong> Unknown = new HashSet<ulong>();

            public RegionProfileData RequestSimProfileData(UUID regionId, Uri gridserverUrl, string gridserverSendkey, string gridserverRecvkey) { return null; }

            public RegionProfileData RequestSimProfileData(ulong regionHandle, Uri gridserverUrl, string gridserverSendkey, string gridserverRecvkey)
            {
                return Unknown.Contains(regionHandle) ? null : new RegionProfileData { regionHandle = regionHandle, regionName = "r" + regionHandle, regionSecret = "region-secret-" + regionHandle };
            }

            public RegionProfileData RequestSimProfileData(string regionName, Uri gridserverUrl, string gridserverSendkey, string gridserverRecvkey) { return null; }
        }

        private sealed class Service : UserLoginService
        {
            public readonly List<(ulong Handle, Hashtable Params)> Sent = new List<(ulong, Hashtable)>();
            public Func<ulong, bool> Hold;   // blocks a send until it returns true

            public Service(Accounts users, UserConfig config, Regions regions)
                : base(users, null, null, null, config, "welcome", regions) { }

            protected override void SendLogOffUser(RegionProfileData region, List<object> sendParams)
            {
                while (Hold != null && !Hold(region.regionHandle))
                    Thread.Sleep(5);
                lock (Sent)
                    Sent.Add((region.regionHandle, (Hashtable)sendParams[0]));
            }

            public (ulong Handle, Hashtable Params)[] Calls { get { lock (Sent) return Sent.ToArray(); } }
        }

        private Accounts m_accounts;
        private Regions m_regions;
        private Service m_service;
        private ManualTimeProvider m_time;
        private MemoryHeldAgentStore m_held;
        private UserProfileData m_user;
        private UUID m_session, m_secure;
        private readonly List<UUID> m_endedEvents = new List<UUID>();

        private const ulong Current = 100, A = 11, B = 22, C = 33;

        [SetUp]
        public void SetUp()
        {
            m_accounts = new Accounts();
            m_regions = new Regions();
            m_service = new Service(m_accounts, new UserConfig { GridSendKey = "send-key", GridRecvKey = "recv-key", GridServerURL = new Uri("http://127.0.0.1:1/") }, m_regions);
            m_time = new ManualTimeProvider();
            m_held = new MemoryHeldAgentStore(m_time);
            m_service.HeldAgents = m_held;
            m_endedEvents.Clear();
            m_service.OnHeldSessionEnded += m_endedEvents.Add;

            m_session = UUID.Random();
            m_secure = UUID.Random();
            m_user = new UserProfileData { ID = UUID.Random(), FirstName = "Test", SurName = "Rider" };
            m_user.CurrentAgent = new UserAgentData { ProfileID = m_user.ID, SessionID = m_session, SecureSessionID = m_secure, AgentOnline = true, Handle = Current };
            m_accounts.Profiles[m_user.ID] = m_user;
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
            return response.IsFault ? "fault" : ((Hashtable)response.Value).ContainsKey("result") ? (string)((Hashtable)response.Value)["result"] : "none";
        }

        private XmlRpcResponse Held(UUID agent, UUID session, ulong handle, long timeLeftMilliseconds = 30000)
        {
            return m_service.XmlRPCAgentHeld(Request("agent_held", ("agent_id", agent.ToString()), ("session_id", session.ToString()), ("region_handle", handle.ToString()), ("time_left_ms", timeLeftMilliseconds.ToString())), Remote);
        }

        private XmlRpcResponse Ended(UUID agent, UUID session, ulong handle, string message = "gone")
        {
            return m_service.XmlRPCAgentSessionEnded(Request("agent_session_ended", ("agent_id", agent.ToString()), ("session_id", session.ToString()), ("region_handle", handle.ToString()), ("message", message)), Remote);
        }

        // ---- agent_held ----

        [Test]
        public void ARegionHoldingTheCurrentSessionIsListedAndToldOk()
        {
            Assert.That(Result(Held(m_user.ID, m_session, A)), Is.EqualTo("ok"));

            HeldRegion listed = m_held.List(m_user.ID).Single();
            Assert.That(listed.Handle, Is.EqualTo(A));
            Assert.That(listed.Session, Is.EqualTo(m_session));
        }

        [Test]
        public void ASessionThatIsNotTheCurrentOneIsToldStaleAndNothingIsListed()
        {
            Assert.That(Result(Held(m_user.ID, UUID.Random(), A)), Is.EqualTo("stale"), "a new login came first");
            Assert.That(m_held.List(m_user.ID), Is.Empty);
        }

        [Test]
        public void AnAgentTheUserServerDoesNotKnowIsStale()
        {
            Assert.That(Result(Held(UUID.Random(), m_session, A)), Is.EqualTo("stale"));
        }

        [Test]
        public void AnEntryLivesForTheTimeLeftPlusThirtySeconds()
        {
            Held(m_user.ID, m_session, A, 10_000);

            m_time.Advance(TimeSpan.FromSeconds(39));
            Assert.That(m_held.List(m_user.ID), Has.Count.EqualTo(1));
            m_time.Advance(TimeSpan.FromSeconds(2));
            Assert.That(m_held.List(m_user.ID), Is.Empty);
        }

        [Test]
        public void ATimeLeftOverThirtySecondsIsTakenToBeThirty()
        {
            Held(m_user.ID, m_session, A, 3_600_000);

            m_time.Advance(TimeSpan.FromSeconds(61));
            Assert.That(m_held.List(m_user.ID), Is.Empty);
        }

        [TestCase("agent_id")]
        [TestCase("session_id")]
        [TestCase("region_handle")]
        public void ARequestMissingAMemberOrWithAnIdThatIsNotOneListsNothingAndSaysNothingOk(string missing)
        {
            var members = new List<(string, object)> { ("agent_id", m_user.ID.ToString()), ("session_id", m_session.ToString()), ("region_handle", "11"), ("time_left_ms", "1000") };
            members.RemoveAll(m => m.Item1 == missing);

            XmlRpcResponse answer = m_service.XmlRPCAgentHeld(Request("agent_held", members.ToArray()), Remote);

            Assert.That(Result(answer), Is.Not.EqualTo("ok"));
            Assert.That(m_held.List(m_user.ID), Is.Empty);
            Assert.That(Result(m_service.XmlRPCAgentHeld(Request("agent_held", ("agent_id", "nope"), ("session_id", "nope"), ("region_handle", "x")), Remote)), Is.Not.EqualTo("ok"));
        }

        // ---- a new login ----

        [Test]
        public async Task ALoginThatFindsTheAccountOnlineTellsTheRegionItWasInAndEveryRegionListedForTheSession()
        {
            Held(m_user.ID, m_session, A);
            Held(m_user.ID, m_session, B);
            Held(m_user.ID, m_session, C);

            m_service.LogOffUser(m_user, "You logged in from another location");
            await m_service.WhenHeldDropsAreDone();

            ulong[] told = m_service.Calls.Select(c => c.Handle).ToArray();
            Assert.That(told.Where(h => h == Current), Is.Not.Empty, "the region the agent was last seen in, as today");
            Assert.That(told.Where(h => h != Current).OrderBy(h => h), Is.EqualTo(new[] { A, B, C }), "each listed region once");
            foreach ((ulong handle, Hashtable p) in m_service.Calls.Where(c => c.Handle != Current))
            {
                Assert.That(p["agent_id"], Is.EqualTo(m_user.ID.ToString()));
                Assert.That(p["region_secret"], Is.EqualTo(m_secure.ToString()), "the old session's secure session id: a region matches it, so a newer session is never dropped");
                Assert.That(p["regionhandle"], Is.EqualTo(handle.ToString()));
                Assert.That(p["message"], Is.EqualTo("You logged in from another location"));
            }
            Assert.That(m_held.List(m_user.ID), Is.Empty, "the session's list is cleared");
        }

        [Test]
        public async Task AListedRegionThatIsTheOneTheAgentWasLastSeenInIsToldOnceMore()
        {
            Held(m_user.ID, m_session, Current);

            m_service.LogOffUser(m_user, "again");
            await m_service.WhenHeldDropsAreDone();

            Assert.That(m_service.Calls.Count(c => c.Handle == Current), Is.EqualTo(2), "the two sends the login always made, and no third");
        }

        [Test]
        public async Task AnEntryOfAnotherSessionIsNotDroppedByThisSessionsLogin()
        {
            m_held.Add(m_user.ID, UUID.Random(), B, TimeSpan.FromSeconds(60));
            Held(m_user.ID, m_session, A);

            m_service.LogOffUser(m_user, "x");
            await m_service.WhenHeldDropsAreDone();

            Assert.That(m_service.Calls.Select(c => c.Handle), Does.Contain(A));
            Assert.That(m_service.Calls.Select(c => c.Handle), Does.Not.Contain(B));
        }

        [Test]
        public async Task ARegionTheGridCannotFindIsSkippedAndTheOthersAreStillTold()
        {
            m_regions.Unknown.Add(A);
            Held(m_user.ID, m_session, A);
            Held(m_user.ID, m_session, B);

            m_service.LogOffUser(m_user, "x");
            await m_service.WhenHeldDropsAreDone();

            Assert.That(m_service.Calls.Select(c => c.Handle), Does.Contain(B));
            Assert.That(m_service.Calls.Select(c => c.Handle), Does.Not.Contain(A));
        }

        [Test]
        public async Task TheLoginDoesNotWaitForTheRegionsItDrops()
        {
            Held(m_user.ID, m_session, A);
            bool release = false;
            m_service.Hold = handle => handle == Current || release;

            m_service.LogOffUser(m_user, "x");   // returns although region A has not answered

            Assert.That(m_service.Calls.Select(c => c.Handle), Does.Not.Contain(A));
            release = true;
            await m_service.WhenHeldDropsAreDone();
            Assert.That(m_service.Calls.Select(c => c.Handle), Does.Contain(A));
        }

        [Test]
        public void AUserServerWithNoListKeepsDoingWhatItDid()
        {
            m_service.HeldAgents = null;

            Assert.DoesNotThrow(() => m_service.LogOffUser(m_user, "x"));
            Assert.That(m_service.Calls.Select(c => c.Handle).Distinct(), Is.EqualTo(new[] { Current }));
            Assert.That(Result(Held(m_user.ID, m_session, A)), Is.Not.EqualTo("ok"), "nothing is listed where there is no list");
        }

        // ---- agent_session_ended ----

        [Test]
        public async Task TheEndOfTheCurrentSessionTellsEveryListedRegionButTheCallerAndMarksTheAgentOffline()
        {
            Held(m_user.ID, m_session, A);
            Held(m_user.ID, m_session, B);
            Held(m_user.ID, m_session, C);

            Assert.That(Result(Ended(m_user.ID, m_session, C, "Your viewer did not reach the region")), Is.EqualTo("ok"));
            await m_service.WhenHeldDropsAreDone();

            Assert.That(m_service.Calls.Select(c => c.Handle).OrderBy(h => h), Is.EqualTo(new[] { A, B }), "the caller removed its own avatar; the region the agent was last seen in is a listed one here");
            Assert.That(m_service.Calls.All(c => (string)c.Params["region_secret"] == m_secure.ToString()), Is.True);
            Assert.That(m_service.Calls.All(c => (string)c.Params["message"] == "Your viewer did not reach the region"), Is.True);
            Assert.That(m_user.CurrentAgent.AgentOnline, Is.False);
            Assert.That(m_user.CurrentAgent.LogoutTime, Is.GreaterThan(0));
            Assert.That(m_accounts.Committed, Does.Contain(m_user.ID));
            Assert.That(m_endedEvents, Is.EqualTo(new[] { m_user.ID }), "the messaging servers are told, as for a logout");
            Assert.That(m_held.List(m_user.ID), Is.Empty);
        }

        [Test]
        public async Task TheEndOfASessionThatIsNotTheCurrentOneDoesNothingAndIsToldStale()
        {
            Held(m_user.ID, m_session, A);
            UUID newer = UUID.Random();
            m_user.CurrentAgent.SessionID = newer;

            Assert.That(Result(Ended(m_user.ID, m_session, C)), Is.EqualTo("stale"));
            await m_service.WhenHeldDropsAreDone();

            Assert.That(m_service.Calls, Is.Empty);
            Assert.That(m_user.CurrentAgent.AgentOnline, Is.True, "a newer session is never marked offline by an older one's end");
            Assert.That(m_accounts.Committed, Is.Empty);
            Assert.That(m_endedEvents, Is.Empty);
        }

        [Test]
        public void AMessageOverTheLimitIsCut()
        {
            Held(m_user.ID, m_session, A);

            Ended(m_user.ID, m_session, C, new string('x', 5000));
            m_service.WhenHeldDropsAreDone().GetAwaiter().GetResult();

            Assert.That(((string)m_service.Calls.Single().Params["message"]).Length, Is.EqualTo(HeldAgentRules.MaxMessageCharacters));
        }

        [Test]
        public async Task TheEndOfASessionWithNothingListedStillMarksTheAgentOffline()
        {
            Ended(m_user.ID, m_session, C);
            await m_service.WhenHeldDropsAreDone();

            Assert.That(m_service.Calls, Is.Empty);
            Assert.That(m_user.CurrentAgent.AgentOnline, Is.False);
        }
    }
}
