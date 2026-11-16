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
            MockClientAPI client = new MockClientAPI { AgentId = agent, SessionId = UUID.Random(), Scene = m_scene };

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
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), m_sender.AgentId)
            {
                AssetID = UUID.Random(), AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, Folder = m_senderNotecards.ID,
                Name = name, Description = "", CreatorId = m_sender.AgentId.ToString(),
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
            var cache = (Dictionary<Guid, UUID>)typeof(FlexiGroupsModule).GetField("GroupAttachmentCache", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(m_module);
            lock (cache) { cache[session] = notice.NoticeID; }

            HandleAsRecipient(m_member, new GridInstantMessage { fromAgentID = m_member.AgentId.Guid, toAgentID = m_group.Guid, dialog = (byte)InstantMessageDialog.GroupNoticeInventoryAccepted, imSessionID = session });

            Assert.That(m_member.Alerts, Has.Count.EqualTo(1));
            Assert.That(m_member.Alerts[0], Does.Contain("saved to inventory"), m_member.Alerts.FirstOrDefault());
            InventoryItemBase delivered = m_member.InventoryItemUpdates.Single();
            InventoryItemBase stored = m_storage.GetItem(delivered.ID, UUID.Zero);
            Assert.That(stored.Owner, Is.EqualTo(m_member.AgentId));
            Assert.That(stored.Name, Is.EqualTo("Wedding photo"));
            Assert.That(stored.AssetID, Is.EqualTo(notecard.AssetID));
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
            var cache = (Dictionary<Guid, UUID>)typeof(FlexiGroupsModule).GetField("GroupAttachmentCache", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(m_module);
            lock (cache) { cache[session] = notice.NoticeID; }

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
                "the replayed notice is rebuilt from osgroupnotice, so what the toolkit's page stored of the message does not matter");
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
