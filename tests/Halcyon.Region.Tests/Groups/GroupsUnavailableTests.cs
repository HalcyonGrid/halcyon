using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Testing;
using LibreMetaverse;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using Logger = log4net.Repository.Hierarchy.Logger;
using NUnit.Framework;
using Halcyon.Data.SimpleDB;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.OptionalModules.Avatar.FlexiGroups;

namespace Halcyon.Region.Tests.Groups
{
    /// <summary>
    /// After start-up a group database that goes away is an error line, once a minute per cause and never carrying the
    /// connection string, and the actions that can answer the resident say so (brief 38, decision 4). The data calls return
    /// what they always returned (nothing), so a read still shows an empty list.
    /// </summary>
    [TestFixture]
    public class GroupsUnavailableTests
    {
        private const ushort ScenePort = 9382;
        private const string Alert = "Groups are temporarily unavailable. Please try again later.";

        private sealed class RecordingTransfer : IMessageTransferModule
        {
            public readonly List<GridInstantMessage> Sent = new List<GridInstantMessage>();
#pragma warning disable CS0067 // part of the interface
            public event UndeliveredMessage OnUndeliveredMessage;
#pragma warning restore CS0067
            public void SendInstantMessage(GridInstantMessage im, MessageResultNotification result)
            {
                Sent.Add(im);
                result?.Invoke(true);
            }
        }

        /// <summary>Money that never refuses, so that creating a group reaches the data store.</summary>
        private sealed class FreeMoney : IMoneyModule
        {
#pragma warning disable CS0067
            public event ObjectPaid OnObjectPaid;
#pragma warning restore CS0067
            public string GetCurrencySymbol() { return "$"; }
            public bool UploadChargeApplies(AssetType type) { return false; }
            public bool UploadCovered(UUID agentID) { return true; }
            public bool ApplyUploadCharge(UUID agentID) { return true; }
            public int MeshUploadCharge(int meshCount, int textureCount) { return 0; }
            public bool MeshUploadCovered(UUID agentID, int meshCount, int textureCount) { return true; }
            public bool ApplyMeshUploadCharge(UUID agentID, int meshCount, int textureCount) { return true; }
            public bool GroupCreationCovered(UUID agentID) { return true; }
            public int Charges;
            public readonly List<int> Refunds = new List<int>();
            public bool ApplyGroupCreationCharge(UUID agentID) { Charges++; return true; }
            public bool AmountCovered(UUID agentID, int amount) { return true; }
            public UUID ApplyCharge(UUID agentID, int transCode, int transAmount, string transDesc) { return UUID.Zero; }
            public bool RefundCharge(UUID agentID, int amount, string transDesc) { Refunds.Add(amount); return true; }
            public string ObjectGiveMoney(UUID objectID, UUID fromID, UUID toID, int amount, out string reason) { reason = null; return null; }
            public EconomyData GetEconomyData() { EconomyData data = default; data.PriceGroupCreate = 25; return data; }
        }

        private Scene m_scene;
        private FreeMoney m_money;
        private MemoryAppender m_log;
        private Logger m_logger;
        private NativeGroupDataProvider m_provider;
        private FlexiGroupsModule m_module;
        private MockClientAPI m_client;
        private DateTime m_now;

        [OneTimeSetUp]
        public void StartScene()
        {
            m_scene = SceneHelper.CreateFullScene(ScenePort, 1000, 1000);
            m_scene.RegisterModuleInterface<IMessageTransferModule>(new RecordingTransfer());
            m_money = new FreeMoney();
            m_scene.RegisterModuleInterface<IMoneyModule>(m_money);
        }

        [OneTimeTearDown]
        public void StopScene()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [SetUp]
        public void ModuleOverAnUnreachableDatabase()
        {
            m_now = new DateTime(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);
            m_log = new MemoryAppender();
            Hierarchy repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(NativeGroupDataProvider).Assembly);
            m_logger = (Logger)repository.GetLogger(typeof(NativeGroupDataProvider).FullName);
            m_logger.AddAppender(m_log);
            m_logger.Level = Level.All;
            repository.Configured = true;

            // A provider that was built against a database that is down: start-up is the module's check, so building one cannot refuse.
            m_provider = new NativeGroupDataProvider(new ConnectionFactory("MySQL", GroupsSettingsTests.Unreachable));
            m_provider.Clock = () => m_now;

            m_module = new FlexiGroupsModule();
            typeof(FlexiGroupsModule).GetField("m_groupsEnabled", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(m_module, true);
            typeof(FlexiGroupsModule).GetField("m_groupData", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(m_module, m_provider);
            typeof(FlexiGroupsModule).GetField("m_debugEnabled", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(m_module, false);
            m_module.AddRegion(m_scene);
            m_module.RegionLoaded(m_scene);

            m_client = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = m_scene };
        }

        [TearDown]
        public void RemoveAppender()
        {
            m_module.RemoveRegion(m_scene);
            m_logger.RemoveAppender(m_log);
        }

        private GroupRequestID Request()
        {
            return new GroupRequestID { AgentID = m_client.AgentId, SessionID = m_client.SessionId };
        }

        private List<LoggingEvent> Errors()
        {
            return m_log.GetEvents().Where(e => e.Level >= Level.Error).ToList();
        }

        [Test]
        public void AnUnreachableDatabaseIsNotAnEmptyBanListOrAFailedRemovalItIsAnException()
        {
            // The viewer must not be shown an empty "Banned Residents" list, or a ban that "was not there to lift", because the database is away.
            Assert.Throws<GroupBansUnavailableException>(() => m_provider.GetGroupBans(UUID.Random()));
            Assert.Throws<GroupBansUnavailableException>(() => m_provider.RemoveGroupBan(UUID.Random(), UUID.Random()));
            Assert.That(m_provider.AddGroupBan(UUID.Random(), UUID.Random(), UUID.Random(), 500), Is.EqualTo(GroupBanResult.Unavailable), "as it always was");
        }

        // ---- the error line ----

        [Test]
        public void TheDataCallsStillReturnNothingButTheFailureIsAnErrorLine()
        {
            Assert.That(m_provider.GetGroupRecord(Request(), UUID.Random(), null), Is.Null);
            Assert.That(m_provider.GetAgentGroupMemberships(Request(), m_client.AgentId), Is.Empty);
            Assert.That(m_provider.CreateGroup(Request(), "x", "c", true, UUID.Zero, 0, true, false, false, m_client.AgentId), Is.EqualTo(UUID.Zero));

            Assert.That(Errors(), Is.Not.Empty, "an unreachable database is logged at Error, not Info");
            string text = string.Join("\n", m_log.GetEvents().Select(e => e.RenderedMessage + e.GetExceptionString()));
            Assert.That(text, Does.Contain("MySqlException"), "the cause is named");
            Assert.That(text, Does.Not.Contain("hunter2secret"));
            Assert.That(text, Does.Not.Contain("groupsecretuser"));
            Assert.That(text, Does.Not.Contain("halcyon_secret_db"));
            Assert.That(text, Does.Not.Contain("127.0.0.1"));
        }

        [Test]
        public void TheSameCauseIsLoggedOnceAMinute()
        {
            for (int i = 0; i < 20; i++)
                m_provider.GetGroupRecord(Request(), UUID.Random(), null);
            Assert.That(Errors().Count, Is.EqualTo(1), "twenty failures inside a minute are one line");

            m_now = m_now.AddSeconds(30);
            m_provider.GetGroupRecord(Request(), UUID.Random(), null);
            Assert.That(Errors().Count, Is.EqualTo(1), "still inside the minute");

            m_now = m_now.AddSeconds(31);
            m_provider.GetGroupRecord(Request(), UUID.Random(), null);
            Assert.That(Errors().Count, Is.EqualTo(2), "a minute later the cause is logged again");
        }

        // ---- the five actions that can tell the resident ----

        [Test]
        public void CreatingAGroupAlerts()
        {
            m_module.CreateGroup(m_client, "A group " + Guid.NewGuid().ToString("N"), "charter", true, UUID.Zero, 0, true, false, false);

            Assert.That(m_client.Alerts, Does.Contain(Alert));
        }

        /// <summary>A group data provider (a dynamic proxy: the interface is large) whose creation throws and which answers nothing else.</summary>
        public class ThrowingGroups : DispatchProxy
        {
            protected override object Invoke(MethodInfo targetMethod, object[] args)
            {
                if (targetMethod.Name == "CreateGroup")
                    throw new InvalidOperationException("the store failed in the middle of creating the group");
                return targetMethod.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void) ? Activator.CreateInstance(targetMethod.ReturnType) : null;
            }
        }

        [Test]
        public void ACreationThatThrowsAfterTheFeeWasTakenGivesTheFeeBack()
        {
            // Review F5(c): the data layer throws after the charge. The fee goes back, the group is not made, and the viewer is not left with an exception.
            typeof(FlexiGroupsModule).GetField("m_groupData", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(m_module, DispatchProxy.Create<IGroupDataProvider, ThrowingGroups>());
            int refundsBefore = m_money.Refunds.Count;
            int chargesBefore = m_money.Charges;
            UUID created = UUID.Random();

            Assert.DoesNotThrow(() => created = m_module.CreateGroup(m_client, "A group " + Guid.NewGuid().ToString("N"), "charter", true, UUID.Zero, 0, true, false, false));

            Assert.That(created, Is.EqualTo(UUID.Zero));
            Assert.That(m_money.Charges, Is.EqualTo(chargesBefore + 1), "the fee was asked for first");
            Assert.That(m_money.Refunds.Skip(refundsBefore), Is.EqualTo(new[] { 25 }), "and given back in full");
        }

        [Test]
        public void InvitingAlerts()
        {
            m_module.InviteGroupRequest(m_client, m_client.AgentId, "Inviter", UUID.Random(), UUID.Random(), UUID.Zero);

            Assert.That(m_client.Alerts, Does.Contain(Alert));
        }

        [Test]
        public void JoiningAlerts()
        {
            m_module.JoinGroupRequest(m_client, UUID.Random());

            Assert.That(m_client.Alerts, Does.Contain(Alert));
        }

        [Test]
        public void AcceptingAnInvitationAlertsAndDoesNotThrow()
        {
            GridInstantMessage accept = new GridInstantMessage(m_scene, m_client.AgentId, "Invitee Tester", UUID.Random(),
                (byte)InstantMessageDialog.GroupInvitationAccept, true, "", UUID.Random(), false, Vector3.Zero, new byte[0]);

            Assert.DoesNotThrow(() => Handle(accept));
            Assert.That(m_client.Alerts, Does.Contain(Alert));
        }

        [Test]
        public void SendingANoticeAlerts()
        {
            GridInstantMessage notice = new GridInstantMessage(m_scene, m_client.AgentId, "Sender Tester", UUID.Random(),
                (byte)InstantMessageDialog.GroupNotice, true, "Subject|Message", UUID.Random(), false, Vector3.Zero, new byte[0]);

            Handle(notice);

            Assert.That(m_client.Alerts, Does.Contain(Alert));
            Assert.That(m_client.Alerts, Does.Not.Contain("You do not have permission to send notices to this group."), "the database being down is not a missing permission");
        }

        [Test]
        public void AConnectionFailureIsReportedOnceToTheCallerThatHadIt()
        {
            m_provider.TakeConnectionFailure();
            Assert.That(m_provider.TakeConnectionFailure(), Is.False, "nothing has failed on this thread yet");

            m_provider.GetGroupRecord(Request(), UUID.Random(), null);

            Assert.That(m_provider.TakeConnectionFailure(), Is.True, "the call failed to connect");
            Assert.That(m_provider.TakeConnectionFailure(), Is.False, "and it is said once");
        }

        // ---- the group data update ----

        /// <summary>
        /// Found by the viewer harness (brief 38): the update sent an empty AgentGroupDataUpdate over UDP just before the real one over the
        /// event queue. The two are not ordered, so a viewer that handled the empty one last showed no groups for ever. The empty one
        /// was there to clear what a core stub groups module had put in the list; the stub is gone, and what it also did, refresh the
        /// client's cache of its group powers, is asked for on its own.
        /// </summary>
        [Test]
        public void TheGroupDataUpdateSendsNoEmptyMembershipListAndStillRefreshesTheClientsPowers()
        {
            m_module.SendAgentGroupDataUpdate(m_client);

            Assert.That(m_client.GroupMembershipSent, Is.Empty, "no UDP list that can arrive after the real one");
            Assert.That(m_client.GroupMembershipRefreshes, Is.GreaterThan(0), "the powers the client keeps for the groups it is in are re-read");
        }

        private void Handle(GridInstantMessage im)
        {
            typeof(FlexiGroupsModule).GetMethod("OnInstantMessage", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(m_module, new object[] { m_client, im });
        }
    }
}
