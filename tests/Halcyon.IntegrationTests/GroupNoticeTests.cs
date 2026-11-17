using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml.Serialization;
using Halcyon.Data.Inventory.MySQL;
using InWorldz.Testing;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;
using OpenSim.Data;
using OpenSim.Framework;
using OpenSim.Framework.Communications;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.OptionalModules.Avatar.FlexiGroups;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// A group notice, end to end against MySQL (brief 33, stages 3 and 4; issues #77 and #143): the viewer's notice IM
    /// reaches <c>FlexiGroupsModule</c>, which copies the sender's item into the group's inventory, stores the notice in
    /// <c>osgroupnotice</c> and hands each member's IM to the message transfer module (a recording stand-in here); an
    /// offline member's bucket is stored in <c>offlines.binaryBucket</c> as the website toolkit's page does, read back,
    /// and the notice is rebuilt from the notice id; a member accepts the attachment into their own inventory. Groups are
    /// not enabled in the test grid, so no viewer is involved: the module is driven through its own handlers.
    /// </summary>
    [TestFixture]
    public class GroupNoticeTests
    {
        private const ushort ScenePort = 9327;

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

        private MySqlInventoryStorage m_storage;
        private Scene m_scene;
        private FlexiGroupsModule m_module;
        private IGroupDataProvider m_groups;
        private RecordingTransfer m_transfer;

        private MockClientAPI m_sender;
        private MockClientAPI m_member;
        private UUID m_group;
        private InventoryFolderBase m_senderNotecards;

        [OneTimeSetUp]
        public void StartScene()
        {
            m_storage = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(new InventoryProviders(m_storage));
            m_scene = SceneHelper.CreateFullScene(ScenePort, 1000, 1000);
            m_transfer = new RecordingTransfer();
            m_scene.RegisterModuleInterface<IMessageTransferModule>(m_transfer);
            m_scene.Permissions.OnIsGod += (user, scene) => false;   // a scene with no permissions module says every agent is a god

            var config = new global::Halcyon.Configuration.ConfigSource();
            var groups = config.AddConfig("Groups");
            groups.Set("Enabled", "true");
            groups.Set("Module", "FlexiGroups");
            groups.Set("Provider", "Native");
            groups.Set("NativeProviderDBType", "MySQL");
            groups.Set("NativeProviderConnString", HalcyonDatabase.CoreConnectionString);
            groups.Set("XmlRpcDebugEnabled", "false");
            m_module = new FlexiGroupsModule();
            m_module.Initialize(config);
            m_module.AddRegion(m_scene);
            m_module.RegionLoaded(m_scene);
            m_groups = (IGroupDataProvider)typeof(FlexiGroupsModule).GetField("m_groupData", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(m_module);
            Assert.That(m_groups, Is.Not.Null, "the module built its Native provider");
        }

        [OneTimeTearDown]
        public void StopScene()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [SetUp]
        public void NewGroup()
        {
            m_transfer.Sent.Clear();
            m_sender = NewAccount("Sender", out m_senderNotecards);
            m_member = NewAccount("Member", out _);

            GroupRequestID request = new GroupRequestID { AgentID = m_sender.AgentId, SessionID = m_sender.SessionId };
            m_group = m_groups.CreateGroup(request, "Notices " + Guid.NewGuid().ToString("N").Substring(0, 12), "charter", true, UUID.Zero, 0, true, false, false, m_sender.AgentId);
            Assert.That(m_group, Is.Not.EqualTo(UUID.Zero), "the group was created");
            Assert.That(m_groups.AddAgentToGroup(request, m_member.AgentId, m_group, UUID.Zero, true), Is.True);
        }

        private MockClientAPI NewAccount(string name, out InventoryFolderBase notecards)
        {
            UUID agent = UUID.Random();
            foreach (InventoryFolderBase folder in InventorySkeleton.Create(agent))
                m_storage.CreateFolder(folder);
            UserProfileData profile = new UserProfileData { ID = agent, FirstName = name, SurName = "Tester" + agent.ToString().Substring(0, 8) };
            ((UserProfileManager)m_scene.CommsManager.UserService).PreloadUserCache(profile);
            InventoryFolderBase root = m_storage.GetAllFolders(agent).Single(f => f.ParentID == UUID.Zero);
            notecards = m_storage.GetAllFolders(agent).Single(f => f.ParentID == root.ID && f.Type == 7);
            MockClientAPI client = new MockClientAPI { AgentId = agent, SessionId = UUID.Random(), Scene = m_scene, NameOverride = name + " Tester" };

            // The member list joins the agents table, so an account without a row would get no notice.
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                new MySqlCommand("INSERT INTO agents (UUID, sessionID, secureSessionID, agentIP, agentPort, agentOnline, loginTime, logoutTime, currentRegion, currentHandle, currentPos) VALUES ('" +
                    agent + "', '" + client.SessionId + "', '" + UUID.Random() + "', '127.0.0.1', 9000, 0, 0, 0, '" + UUID.Zero + "', 0, '<1,1,1>')", connection).ExecuteNonQuery();
            }
            return client;
        }

        private InventoryItemBase SendersNotecard(string name, uint permissions = (uint)(PermissionMask.All | PermissionMask.Export))
        {
            return SendersNotecardOf(m_sender, name, permissions);
        }

        private InventoryItemBase SendersNotecardOf(MockClientAPI owner, string name, uint permissions = (uint)(PermissionMask.All | PermissionMask.Export))
        {
            InventoryFolderBase root = m_storage.GetAllFolders(owner.AgentId).Single(f => f.ParentID == UUID.Zero);
            InventoryFolderBase notecards = m_storage.GetAllFolders(owner.AgentId).Single(f => f.ParentID == root.ID && f.Type == 7);
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), owner.AgentId)
            {
                AssetID = UUID.Random(), AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, Folder = notecards.ID,
                Name = name, Description = "", CreatorId = owner.AgentId.ToString(),
                BasePermissions = permissions, CurrentPermissions = permissions, NextPermissions = permissions, EveryOnePermissions = 0,
            };
            m_storage.CreateItem(item);
            return item;
        }

        private GridInstantMessage NoticeIM(string subject, string message, byte[] bucket)
        {
            return new GridInstantMessage(m_scene, m_sender.AgentId, "Sender Tester", m_group, (byte)InstantMessageDialog.GroupNotice, true,
                subject + "|" + message, UUID.Random(), false, Vector3.Zero, bucket);
        }

        private static byte[] AttachmentBucket(UUID owner, UUID item)
        {
            return new GroupNotice { Subject = "s", Message = "m", OwnerID = owner, AttachmentID = item }.SerializeAttachment();
        }

        private void SendNotice(GridInstantMessage im)
        {
            typeof(FlexiGroupsModule).GetMethod("OnInstantMessage", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(m_module, new object[] { m_sender, im });
        }

        private void HandleAsRecipient(MockClientAPI recipient, GridInstantMessage im)
        {
            typeof(FlexiGroupsModule).GetMethod("OnInstantMessage", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(m_module, new object[] { recipient, im });
        }

        private List<GroupNoticeData> Notices() { return m_groups.GetGroupNotices(new GroupRequestID { AgentID = m_sender.AgentId }, m_group); }

        private GridInstantMessage SentTo(MockClientAPI member)
        {
            return m_transfer.Sent.Single(m => new UUID(m.toAgentID) == member.AgentId);
        }

        // ---- the notice with an attachment ----

        [Test]
        public void ANoticeWithAnAttachmentIsStoredAndTheItemIsCopiedIntoTheGroupsInventory()
        {
            InventoryItemBase notecard = SendersNotecard("Wedding photo");

            SendNotice(NoticeIM("Hello", "World", AttachmentBucket(m_sender.AgentId, notecard.ID)));

            Assert.That(m_sender.Alerts, Is.Empty);
            GroupNoticeData notice = Notices().Single();
            Assert.That(notice.HasAttachment, Is.True);
            Assert.That(notice.Attachment, Is.EqualTo("Wedding photo"), "the list shows the name, not bytes of the bucket's header, and no NUL");
            Assert.That(notice.AssetType, Is.EqualTo((byte)AssetType.Notecard));

            // The item the bucket points at is in the group's inventory, owned by the group, with the sender kept in the group field.
            InventoryItemBase groupItem = m_storage.GetItem(notice.ItemID, UUID.Zero);
            Assert.That(groupItem, Is.Not.Null);
            Assert.That(groupItem.Owner, Is.EqualTo(m_group));
            Assert.That(groupItem.GroupID, Is.EqualTo(m_sender.AgentId));
            Assert.That(groupItem.Name, Is.EqualTo("Wedding photo"));
            Assert.That(groupItem.AssetID, Is.EqualTo(notecard.AssetID));
        }

        [Test]
        public void TheNoticeListAndTheNoticeDetailAgreeOnTheAttachmentName()
        {
            InventoryItemBase notecard = SendersNotecard("A name of moderate length");
            SendNotice(NoticeIM("Hello", "World", AttachmentBucket(m_sender.AgentId, notecard.ID)));
            GroupNoticeData listed = Notices().Single();

            GridInstantMessage rebuilt = m_module.CreateGroupNoticeIM(UUID.Zero, listed.NoticeID, (byte)InstantMessageDialog.GroupNotice);

            Assert.That(rebuilt.binaryBucket[0], Is.EqualTo((byte)1));
            Assert.That(Encoding.UTF8.GetString(rebuilt.binaryBucket, 18, rebuilt.binaryBucket.Length - 18), Is.EqualTo(" " + listed.Attachment + "\0"),
                "the IM bucket has a space, the name and one NUL, the name the list shows");
        }

        [Test]
        public void AnOfflineMemberGetsTheNoticeIdInABucketThatFitsTheColumnAndTheNoticeIsRebuiltFromTheTable()
        {
            InventoryItemBase notecard = SendersNotecard("Wedding photo");
            SendNotice(NoticeIM("Hello", "World", AttachmentBucket(m_sender.AgentId, notecard.ID)));
            GroupNoticeData notice = Notices().Single();

            GridInstantMessage offline = SentTo(m_member);
            Assert.That(offline.binaryBucket[0], Is.EqualTo((byte)0xFF));
            Assert.That(offline.binaryBucket.Length, Is.GreaterThan(33), "longer than 45 base64 characters can hold (brief 33)");

            // What OfflineMessageModule posts, what the toolkit's page inserts, and what it returns on the next login.
            string xml = Serialize(offline);
            string bucketText = System.Text.RegularExpressions.Regex.Match(xml, "<binaryBucket>(.*?)</binaryBucket>").Groups[1].Value;
            Assert.That(bucketText.Length, Is.GreaterThan(45));
            string readBack = StoreAndReadBack(bucketText);
            Assert.That(readBack, Is.EqualTo(bucketText), "nothing was cut");

            GridInstantMessage replayed = Deserialize(xml.Replace(bucketText, readBack));
            Assert.That(GroupNoticeBuckets.TryUnwrapOffline(replayed.binaryBucket, out UUID noticeId, out byte[] imBucket), Is.True);
            Assert.That(noticeId, Is.EqualTo(notice.NoticeID));
            GridInstantMessage rebuilt = m_module.CreateGroupNoticeIM(UUID.Zero, noticeId, (byte)InstantMessageDialog.GroupNotice);
            Assert.That(rebuilt.binaryBucket, Is.EqualTo(imBucket), "the rebuilt IM bucket is the one that was wrapped");
        }

        [Test]
        public void ARecipientWhoAcceptsTheAttachmentGetsItInTheirInventory()
        {
            InventoryItemBase notecard = SendersNotecard("Wedding photo");
            SendNotice(NoticeIM("Hello", "World", AttachmentBucket(m_sender.AgentId, notecard.ID)));
            GroupNoticeData notice = Notices().Single();

            // The recipient is online: the module remembers the IM's session id against the notice until they accept it.
            Guid session = Guid.NewGuid();
            m_module.PendingAttachments.Add(session, notice.NoticeID, m_member.AgentId);

            HandleAsRecipient(m_member, new GridInstantMessage { fromAgentID = m_member.AgentId.Guid, toAgentID = m_group.Guid, dialog = (byte)InstantMessageDialog.GroupNoticeInventoryAccepted, imSessionID = session });

            Assert.That(m_member.Alerts, Has.Count.EqualTo(1));
            Assert.That(m_member.Alerts[0], Does.Contain("saved to inventory"), m_member.Alerts.FirstOrDefault());
            InventoryItemBase delivered = m_member.InventoryItemUpdates.Single();
            InventoryItemBase stored = m_storage.GetItem(delivered.ID, UUID.Zero);
            Assert.That(stored.Owner, Is.EqualTo(m_member.AgentId));
            Assert.That(stored.Name, Is.EqualTo("Wedding photo"));
            Assert.That(stored.AssetID, Is.EqualTo(notecard.AssetID));
        }

        private string StoredFromName()
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                return Convert.ToString(new MySqlCommand("SELECT FromName FROM osgroupnotice WHERE GroupID = '" + m_group + "'", connection).ExecuteScalar());
            }
        }

        [Test]
        public void ANoticeIsStoredUnderTheSendersAuthenticatedNameNotTheOneInTheMessage()
        {
            GridInstantMessage im = new GridInstantMessage(m_scene, m_sender.AgentId, "Governor Linden", m_group, (byte)InstantMessageDialog.GroupNotice, true,
                "Official|Send money to me", UUID.Random(), false, Vector3.Zero, new byte[] { 0 });

            SendNotice(im);

            Assert.That(StoredFromName(), Is.EqualTo("Sender Tester"), "the name the region knows the sender by");
            Assert.That(Notices().Single().FromName, Is.EqualTo("Sender Tester"));
        }

        [Test]
        public void ANoticeSubjectAndBodyAreStoredWithoutControlOrBidiCharactersAndTheBodyKeepsItsNewlines()
        {
            SendNotice(NoticeIM("Sale\u202E!\u0007", "line one\nline two\u0000\u200B\r\nline three", new byte[] { 0 }));

            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                Assert.That(Convert.ToString(new MySqlCommand("SELECT CONCAT(Subject, '|', Message) FROM osgroupnotice WHERE GroupID = '" + m_group + "'", connection).ExecuteScalar()),
                    Is.EqualTo("Sale!|line one\nline two\r\nline three"));
            }
        }

        [Test]
        public void AGroupKeepsItsNewest200NoticesAndTheOldestArePurged()
        {
            GroupRequestID owner = new GroupRequestID { AgentID = m_sender.AgentId, SessionID = m_sender.SessionId };
            for (int i = 0; i < 200; i++)
                Assert.That(m_groups.AddGroupNotice(owner, m_group, UUID.Random(), "Sender Tester", "notice " + i, "text", new byte[] { 0 }), Is.True);
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                new MySqlCommand("UPDATE osgroupnotice SET Timestamp = UNIX_TIMESTAMP() - 5000 WHERE GroupID = '" + m_group + "' AND Subject = 'notice 0'", connection).ExecuteNonQuery();
                new MySqlCommand("UPDATE osgroupnotice SET Timestamp = UNIX_TIMESTAMP() - 4000 WHERE GroupID = '" + m_group + "' AND Subject = 'notice 1'", connection).ExecuteNonQuery();
            }

            Assert.That(m_groups.AddGroupNotice(owner, m_group, UUID.Random(), "Sender Tester", "the 201st", "text", new byte[] { 0 }), Is.True);

            List<GroupNoticeData> kept = Notices();
            Assert.That(kept, Has.Count.EqualTo(200));
            Assert.That(kept.Select(n => n.Subject), Does.Contain("the 201st"), "the new one is kept");
            Assert.That(kept.Select(n => n.Subject), Does.Not.Contain("notice 0"), "the oldest went");
            Assert.That(kept.Select(n => n.Subject), Does.Contain("notice 1"), "the next oldest stays: one went for one added");
        }

        [Test]
        public void AnAcceptForANoticeThatIsNotPendingTellsTheRecipientHowToGetItAgain()
        {
            // The IM's session id is not known to this process: the recipient moved to it, the notice was answered, or it is older than the cache keeps (brief 38, H7).
            HandleAsRecipient(m_member, new GridInstantMessage { fromAgentID = m_member.AgentId.Guid, toAgentID = m_group.Guid, dialog = (byte)InstantMessageDialog.GroupNoticeInventoryAccepted, imSessionID = Guid.NewGuid() });

            Assert.That(m_member.Alerts, Is.EqualTo(new[] { "The notice is no longer pending; open it again from the group's notice list." }));
        }

        [Test]
        public void AMemberCannotAcceptTheAttachmentOfANoticeSentToSomeoneElseWhateverTheyKnowOfItsSession()
        {
            InventoryItemBase notecard = SendersNotecard("Private to the member");
            SendNotice(NoticeIM("Hello", "World", AttachmentBucket(m_sender.AgentId, notecard.ID)));
            GroupNoticeData notice = Notices().Single();
            Guid session = Guid.NewGuid();
            m_module.PendingAttachments.Add(session, notice.NoticeID, m_member.AgentId);   // the IM was sent to the member

            // The sender is a member of the group too, and holds the session id: the notice IM was not sent to them.
            HandleAsRecipient(m_sender, new GridInstantMessage { fromAgentID = m_sender.AgentId.Guid, toAgentID = m_group.Guid, dialog = (byte)InstantMessageDialog.GroupNoticeInventoryAccepted, imSessionID = session });
            Assert.That(m_sender.Alerts, Is.EqualTo(new[] { "The notice is no longer pending; open it again from the group's notice list." }));
            Assert.That(m_sender.InventoryItemUpdates, Is.Empty);

            // And the member's own accept still works.
            HandleAsRecipient(m_member, new GridInstantMessage { fromAgentID = m_member.AgentId.Guid, toAgentID = m_group.Guid, dialog = (byte)InstantMessageDialog.GroupNoticeInventoryAccepted, imSessionID = session });
            Assert.That(m_member.Alerts.Single(), Does.Contain("saved to inventory"));
        }

        private GridInstantMessage AcceptFor(MockClientAPI who, Guid session)
        {
            return new GridInstantMessage { fromAgentID = who.AgentId.Guid, toAgentID = m_group.Guid, dialog = (byte)InstantMessageDialog.GroupNoticeInventoryAccepted, imSessionID = session };
        }

        private GroupNoticeData NoticeWithAnAttachment(string name)
        {
            InventoryItemBase notecard = SendersNotecard(name);
            SendNotice(NoticeIM("Hello", "World", AttachmentBucket(m_sender.AgentId, notecard.ID)));
            return Notices().Single();
        }

        [Test]
        public void AMemberWhoLeftTheGroupAfterTheNoticeWasSentCannotTakeItsAttachment()
        {
            GroupNoticeData notice = NoticeWithAnAttachment("Members only");
            Guid session = Guid.NewGuid();
            m_module.PendingAttachments.Add(session, notice.NoticeID, m_member.AgentId);
            Assert.That(m_groups.RemoveAgentFromGroup(new GroupRequestID { AgentID = m_member.AgentId, SessionID = m_member.SessionId }, m_member.AgentId, m_member.AgentId, m_group), Is.EqualTo((int)Constants.GenericReturnCodes.SUCCESS));

            HandleAsRecipient(m_member, AcceptFor(m_member, session));

            Assert.That(m_member.Alerts, Is.EqualTo(new[] { "You can no longer take this notice's attachment." }));
            Assert.That(m_member.InventoryItemUpdates, Is.Empty);
        }

        [Test]
        public void AMemberWhoseRolesLoseReceiveNoticesCannotTakeTheAttachmentEither()
        {
            GroupNoticeData notice = NoticeWithAnAttachment("Needs the power");
            Guid session = Guid.NewGuid();
            m_module.PendingAttachments.Add(session, notice.NoticeID, m_member.AgentId);
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                new MySqlCommand("UPDATE osrole SET Powers = Powers & ~" + (ulong)GroupPowers.ReceiveNotices + " WHERE GroupID = '" + m_group + "' AND RoleID = '" + UUID.Zero + "'", connection).ExecuteNonQuery();
            }

            HandleAsRecipient(m_member, AcceptFor(m_member, session));

            Assert.That(m_member.Alerts, Is.EqualTo(new[] { "You can no longer take this notice's attachment." }));
            Assert.That(m_member.InventoryItemUpdates, Is.Empty);
        }

        [Test]
        public void AMemberTakesANoticesAttachmentOnceEvenWhenTheyOpenTheNoticeAgain()
        {
            GroupNoticeData notice = NoticeWithAnAttachment("Once");
            Guid first = Guid.NewGuid(), again = Guid.NewGuid();
            m_module.PendingAttachments.Add(first, notice.NoticeID, m_member.AgentId);
            m_module.PendingAttachments.Add(again, notice.NoticeID, m_member.AgentId);   // the notice opened a second time: a new IM, a new session id

            HandleAsRecipient(m_member, AcceptFor(m_member, first));
            HandleAsRecipient(m_member, AcceptFor(m_member, again));

            Assert.That(m_member.InventoryItemUpdates, Has.Count.EqualTo(1), "one copy");
            Assert.That(m_member.Alerts.Last(), Is.EqualTo("You have already taken this attachment."));
        }

        [Test]
        public void AnAttachmentThatIsGoneFromTheGroupsInventoryIsReportedToTheRecipientNotThrown()
        {
            // The storage returns null for an item that is not there; FetchGroupItem dereferenced it (a NullReferenceException
            // on the IM path) instead of letting the module say "item not found".
            InventoryItemBase notecard = SendersNotecard("Wedding photo");
            SendNotice(NoticeIM("Hello", "World", AttachmentBucket(m_sender.AgentId, notecard.ID)));
            GroupNoticeData notice = Notices().Single();
            Execute("DELETE FROM inventoryitems WHERE inventoryID = '" + notice.ItemID + "'");
            Guid session = Guid.NewGuid();
            m_module.PendingAttachments.Add(session, notice.NoticeID, m_member.AgentId);

            Assert.That(() => HandleAsRecipient(m_member, new GridInstantMessage { fromAgentID = m_member.AgentId.Guid, toAgentID = m_group.Guid, dialog = (byte)InstantMessageDialog.GroupNoticeInventoryAccepted, imSessionID = session }), Throws.Nothing);

            Assert.That(m_member.Alerts, Is.EqualTo(new[] { "Attachment not saved - item not found." }));
            Assert.That(m_member.InventoryItemUpdates, Is.Empty);
        }

        [Test]
        public void ANoticeWhoseAttachmentCannotBeStoredInTheGroupIsNotCreatedAndTheSenderIsTold()
        {
            // The group's inventory refuses the item (a trigger raises an error for the group's rows only, the way a
            // full disk or a lock timeout would): StoreGroupItem logged it and swallowed it, and the notice was created
            // with a bucket that pointed at an item that was not there; the recipient later got "item not found".
            InventoryItemBase notecard = SendersNotecard("Wedding photo");
            string trigger = "fail_group_items_" + Guid.NewGuid().ToString("N").Substring(0, 12);
            Execute("CREATE TRIGGER " + trigger + " BEFORE INSERT ON inventoryitems FOR EACH ROW " +
                    "BEGIN IF NEW.avatarID = '" + m_group + "' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'refused for the test'; END IF; END");
            try
            {
                SendNotice(NoticeIM("Hello", "World", AttachmentBucket(m_sender.AgentId, notecard.ID)));
            }
            finally
            {
                Execute("DROP TRIGGER " + trigger);
            }

            Assert.That(Notices(), Is.Empty, "no notice that points at nothing");
            Assert.That(m_sender.Alerts, Is.EqualTo(new[] { "Attachment could not be saved to the group's inventory." }));
            Assert.That(m_transfer.Sent, Is.Empty);
        }

        [Test]
        public void AMemberWhoMayNotSendNoticesCannotPutAnItemInTheGroupsInventory()
        {
            // Review of brief 33, finding 3: the permission was checked when the notice was stored, after the item was
            // copied, so any avatar able to send the IM left a copy of a copyable item in the group's inventory.
            m_sender = m_member;                       // an ordinary member: the Everyone role has no SendNotices
            InventoryItemBase notecard = SendersNotecardOf(m_member, "Planted");
            Assert.That(GroupInventoryItems(), Is.Zero);

            SendNotice(NoticeIM("Hello", "World", AttachmentBucket(m_member.AgentId, notecard.ID)));

            Assert.That(GroupInventoryItems(), Is.Zero, "nothing was copied into the group's inventory");
            Assert.That(m_transfer.Sent, Is.Empty);
            Assert.That(m_member.Alerts, Is.EqualTo(new[] { "You do not have permission to send notices to this group." }));
        }

        [Test]
        public void ANoticeThatCannotBeStoredAfterItsItemWasCopiedRemovesTheItemAndTheSenderIsTold()
        {
            // The group's inventory took the item, then the notice's row was refused (a trigger raises an error, the way a
            // value too long for its column or a lock timeout would): the item must not stay without a notice.
            InventoryItemBase notecard = SendersNotecard("Wedding photo");
            string trigger = "fail_notices_" + Guid.NewGuid().ToString("N").Substring(0, 12);
            Execute("CREATE TRIGGER " + trigger + " BEFORE INSERT ON osgroupnotice FOR EACH ROW " +
                    "BEGIN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'refused for the test'; END");
            try
            {
                Assert.That(() => SendNotice(NoticeIM("Hello", "World", AttachmentBucket(m_sender.AgentId, notecard.ID))), Throws.Nothing,
                    "a failed write is an alert to the sender, not an exception in the IM pipeline");
            }
            finally
            {
                Execute("DROP TRIGGER " + trigger);
            }

            Assert.That(Notices(), Is.Empty);
            Assert.That(GroupInventoryItems(), Is.Zero, "the item copied for the notice was removed again");
            Assert.That(m_sender.Alerts, Is.EqualTo(new[] { "Notice could not be saved." }));
            Assert.That(m_transfer.Sent, Is.Empty);
        }

        /// <summary>The real storage with the read-back of an item made to fail the first N times, as a dropped connection would.</summary>
        private sealed class FlakyReads : MySqlInventoryStorage, IInventoryStorage
        {
            public int FailuresLeft;
            public FlakyReads(string connectionString) : base(connectionString) { }
            public new InventoryItemBase FindItem(UUID itemId)
            {
                if (FailuresLeft > 0)
                {
                    FailuresLeft--;
                    throw new InventoryStorageException("The database dropped the connection (test).");
                }
                return base.FindItem(itemId);
            }
        }

        /// <summary>
        /// Sends the notice with the group's storage reading through <paramref name="storage"/>. The registry keeps the first
        /// InventoryProviders registered in the process (another fixture's, perhaps), so the groups' storage is swapped in
        /// that one for the call and put back.
        /// </summary>
        private void SendNoticeWithGroupStorage(IInventoryStorage storage, GridInstantMessage im)
        {
            InventoryProviders providers = ProviderRegistry.Instance.Get<InventoryProviders>();
            FieldInfo field = typeof(InventoryProviders).GetField("_groupsStorage", BindingFlags.NonPublic | BindingFlags.Instance);
            object original = field.GetValue(providers);
            field.SetValue(providers, new CheckedInventoryStorage(storage, false));
            try
            {
                SendNotice(im);
            }
            finally
            {
                field.SetValue(providers, original);
            }
        }

        [Test]
        public void FindItemAnswersNullForAnItemThatIsNotThereAndThrowsWhenTheDatabaseCannotBeRead()
        {
            Assert.That(m_storage.FindItem(UUID.Random()), Is.Null, "not found is null");

            var unreachable = new MySqlInventoryStorage("Server=127.0.0.1;Port=1;Database=none;User ID=none;Password=none;Connection Timeout=2");
            Assert.That(() => unreachable.FindItem(UUID.Random()), Throws.TypeOf<InventoryStorageException>(), "a read that failed is not 'not found'");
            Assert.That(unreachable.GetItem(UUID.Random(), UUID.Zero), Is.Null, "GetItem cannot tell the two apart");
        }

        [Test]
        public void AReadErrorRightAfterAGoodWriteIsNeverMetBecauseTheStoreIsNotReadBack()
        {
            InventoryItemBase notecard = SendersNotecard("Wedding photo");
            var flaky = new FlakyReads(HalcyonDatabase.CoreConnectionString) { FailuresLeft = 1 };
            SendNoticeWithGroupStorage(flaky, NoticeIM("Hello", "World", AttachmentBucket(m_sender.AgentId, notecard.ID)));

            // Brief 36: a write that did not complete throws, so there is no read-back to fail; the read errors are never met.
            Assert.That(flaky.FailuresLeft, Is.EqualTo(1), "the store is not read after the write");
            Assert.That(m_sender.Alerts, Is.Empty);
            Assert.That(Notices().Single().Attachment, Is.EqualTo("Wedding photo"));
            Assert.That(GroupInventoryItems(), Is.EqualTo(1));
        }

        [Test]
        public void ReadsThatKeepFailingAfterTheWriteDoNotRefuseANoticeWhoseWriteCompleted()
        {
            // Before brief 36 a read-back stood in for the store's failure, and a notice was refused when it failed twice.
            InventoryItemBase notecard = SendersNotecard("Wedding photo");
            var flaky = new FlakyReads(HalcyonDatabase.CoreConnectionString) { FailuresLeft = 100 };
            SendNoticeWithGroupStorage(flaky, NoticeIM("Hello", "World", AttachmentBucket(m_sender.AgentId, notecard.ID)));

            Assert.That(Notices().Single().Attachment, Is.EqualTo("Wedding photo"));
            Assert.That(m_sender.Alerts, Is.Empty);
            Assert.That(GroupInventoryItems(), Is.EqualTo(1));
        }

        private static void Execute(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                new MySqlCommand(sql, connection).ExecuteNonQuery();
            }
        }

        [Test]
        public void ANoticeWhoseAttachmentOwnerIsNotTheSenderIsRefused()
        {
            InventoryItemBase notecard = SendersNotecard("Not mine");

            SendNotice(NoticeIM("Hello", "World", AttachmentBucket(m_member.AgentId, notecard.ID)));

            Assert.That(Notices(), Is.Empty);
            Assert.That(m_transfer.Sent, Is.Empty);
        }

        [Test]
        public void ANoticeWhoseMessageHasNoBarIsRefusedWithAnAlertAndNothingIsThrownOrStored([Values("no bar here", "", null)] string text)
        {
            // Review of brief 33, finding 4: Substring(0, IndexOf('|')) threw ArgumentOutOfRangeException into the IM
            // pipeline for a message without the bar between the subject and the text (and NullReferenceException for none).
            InventoryItemBase notecard = SendersNotecard("Never copied");
            GridInstantMessage im = NoticeIM("x", "y", AttachmentBucket(m_sender.AgentId, notecard.ID));
            im.message = text;

            Assert.That(() => SendNotice(im), Throws.Nothing);

            Assert.That(m_sender.Alerts, Is.EqualTo(new[] { "Notice could not be read." }));
            Assert.That(Notices(), Is.Empty);
            Assert.That(m_transfer.Sent, Is.Empty);
            Assert.That(GroupInventoryItems(), Is.Zero, "nothing was copied into the group's inventory either");
        }

        [Test]
        public void ANoticeThatBeginsWithTheBarHasAnEmptySubjectAndIsStoredWithNoAlert()
        {
            // Brief 36, stage 2 item 7(b): the bar guard refuses a message with no bar, and a message that begins with one is valid.
            GridInstantMessage im = NoticeIM("", "A text with no subject", new byte[0]);
            Assert.That(im.message, Does.StartWith("|"));

            Assert.That(() => SendNotice(im), Throws.Nothing);

            Assert.That(m_sender.Alerts, Is.Empty);
            Assert.That(Notices().Single().Subject, Is.Empty);
        }

        /// <summary>How many items the group's inventory holds (its items are stored under the group's id).</summary>
        private int GroupInventoryItems()
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                return Convert.ToInt32(new MySqlCommand("SELECT COUNT(*) FROM inventoryitems WHERE avatarID = '" + m_group + "'", connection).ExecuteScalar());
            }
        }

        // ---- the notice without one, and buckets nobody can read ----

        [Test]
        public void ANoticeWithTheBucketsViewersAndLibrariesSendForNoAttachmentIsStoredWithout([Values("00", "0000", "")] string hex)
        {
            byte[] bucket = hex.Length == 0 ? new byte[0] : Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();

            SendNotice(NoticeIM("Hello", "World", bucket));

            Assert.That(m_sender.Alerts, Is.Empty);
            GroupNoticeData notice = Notices().Single();
            Assert.That(notice.HasAttachment, Is.False);
            Assert.That(notice.Attachment, Is.EqualTo(string.Empty));
            Assert.That(SentTo(m_member).binaryBucket[0], Is.EqualTo((byte)0xFF));
            Assert.That(m_transfer.Sent.Count, Is.EqualTo(2), "both members get the notice");
        }

        [Test]
        public void ABucketThatCannotBeReadRefusesTheNoticeWithAnAlertAndStoresNothing([Values("not llsd", "<llsd><map><key>item_id</key>", "<llsd><map/></llsd>")] string text)
        {
            SendNotice(NoticeIM("Hello", "World", Encoding.UTF8.GetBytes(text)));

            Assert.That(m_sender.Alerts, Is.EqualTo(new[] { "Notice attachment could not be read." }));
            Assert.That(Notices(), Is.Empty);
            Assert.That(m_transfer.Sent, Is.Empty);
        }

        [TestCase("")]
        [TestCase("<? LLSD/XML ?>\n")]
        public void TheAttachmentIsFoundWhateverHeaderLineTheViewerPutsBeforeTheXml(string header)
        {
            InventoryItemBase notecard = SendersNotecard("Viewer made");
            byte[] bucket = Encoding.UTF8.GetBytes(header + Encoding.UTF8.GetString(AttachmentBucket(m_sender.AgentId, notecard.ID)) + "\0");

            SendNotice(NoticeIM("Hello", "World", bucket));

            Assert.That(m_sender.Alerts, Is.Empty);
            Assert.That(Notices().Single().Attachment, Is.EqualTo("Viewer made"));
        }

        // ---- #143: the message text ----

        private const string Subject = "Open house";
        private const string Message = "Come to https://example.com/open?house=1&day=2 on Saturday <b>at noon</b>.\nBring: café, 中文, 100% & more.\r\nSecond paragraph.";

        [Test]
        public void TheMessageOfANoticeIsSubjectBarMessageForAnOnlineRecipientAndForTheOfflineRoundTrip()
        {
            SendNotice(NoticeIM(Subject, Message, new byte[] { 0 }));
            GroupNoticeData notice = Notices().Single();

            // Online: the IM the module builds for the stored notice.
            GridInstantMessage online = m_module.CreateGroupNoticeIM(UUID.Zero, notice.NoticeID, (byte)InstantMessageDialog.GroupNotice);
            Assert.That(online.message, Is.EqualTo(Subject + "|" + Message));
            Assert.That(online.fromAgentName, Is.EqualTo("Sender Tester"));

            // Offline: the IM the module hands the transfer module, through the XML the offline module posts and back, then
            // rebuilt from the notice id as OnGridInstantMessage does. Halcyon's side keeps the text intact.
            GridInstantMessage offline = SentTo(m_member);
            Assert.That(offline.message, Is.EqualTo(Subject + "|" + Message));
            GridInstantMessage viaXml = Deserialize(Serialize(offline));
            Assert.That(viaXml.message, Is.EqualTo((Subject + "|" + Message).Replace("\r\n", "\n")),
                "XmlSerializer escapes and restores & and <; an XML reader turns CR LF into LF, as for every XML message of Halcyon's");
            Assert.That(GroupNoticeBuckets.TryUnwrapOffline(viaXml.binaryBucket, out UUID noticeId, out _), Is.True);
            Assert.That(m_module.CreateGroupNoticeIM(UUID.Zero, noticeId, (byte)InstantMessageDialog.GroupNotice).message, Is.EqualTo(Subject + "|" + Message),
                "the replayed notice is rebuilt from osgroupnotice; but only after the toolkit's reply was read, and that page returns a stored bare '&' unescaped, which breaks the reply for the whole agent (docs/compatibility.md)");
        }

        // ---- helpers for the offline table ----

        private static string Serialize(GridInstantMessage im)
        {
            using (var writer = new StringWriter())
            {
                new XmlSerializer(typeof(GridInstantMessage)).Serialize(writer, im);
                return writer.ToString();
            }
        }

        private static GridInstantMessage Deserialize(string xml)
        {
            return (GridInstantMessage)new XmlSerializer(typeof(GridInstantMessage)).Deserialize(new StringReader(xml));
        }

        /// <summary>The toolkit's page inserts the text as it is and reads it back as text.</summary>
        private static string StoreAndReadBack(string bucketText)
        {
            string id = Guid.NewGuid().ToString();
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand insert = new MySqlCommand(
                    "INSERT INTO offlines (fromAgentId, fromAgentName, toAgentId, dialogVal, fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket, parentEstateId, regionId, messageTimestamp, offlineVal) " +
                    "VALUES (@id, 'Group', @id, 32, 'true', 'x', @id, '0', '0', '0', @bucket, 0, @id, 1700000000, 1)", connection))
                {
                    insert.Parameters.AddWithValue("@id", id);
                    insert.Parameters.AddWithValue("@bucket", bucketText);
                    insert.ExecuteNonQuery();
                }
                try
                {
                    using (MySqlCommand select = new MySqlCommand("SELECT binaryBucket FROM offlines WHERE fromAgentId = @id", connection))
                    {
                        select.Parameters.AddWithValue("@id", id);
                        return (string)select.ExecuteScalar();
                    }
                }
                finally
                {
                    new MySqlCommand("DELETE FROM offlines WHERE fromAgentId = '" + id + "'", connection).ExecuteNonQuery();
                }
            }
        }
    }
}
