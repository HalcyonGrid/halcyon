using System;
using System.Linq;
using System.Text;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Agent.AssetTransaction;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The paths that store a notecard asset call the check before they store it and before an item points at it (handoff brief 48 stage 2 item 4, ADR
    /// inventory/0004 decisions 3 and 8), over the record in memory. The UDP upload and the UDP task item update are here; the capability, the UDP inventory
    /// item update and the AISv3 update need a user service and are tested through a real region in <c>NotecardRecordTests</c>.
    /// </summary>
    [TestFixture]
    public class NotecardSavePathTests
    {
        private const uint All3 = (uint)(PermissionMask.Modify | PermissionMask.Copy | PermissionMask.Transfer);

        private Scene m_scene;
        private AssetTransactionModule m_module;
        private MemoryNotecardRecords m_records;
        private UUID m_agent;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9162, 1000, 1000);
            m_records = new MemoryNotecardRecords();
            m_scene.NotecardRecords = new NotecardRecordKeeper(m_records, new NotecardLimits());
            m_module = new AssetTransactionModule();
            m_module.Initialize(m_scene, new global::Halcyon.Configuration.ConfigSource());
            m_agent = UUID.Random();
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private static byte[] Notecard(UUID item, UUID asset)
        {
            return Encoding.UTF8.GetBytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 1\n{\next char index 0\n\tinv_item\t0\n\t{\n\t\titem_id\t" + item + "\n\t\tasset_id\t" + asset
                + "\n\t\ttype\ttexture\n\t\tinv_type\ttexture\n\t}\n}\n}\nText length 0\n}\n");
        }

        private InventoryItemBase Hold(UUID item, UUID asset)
        {
            InventoryItemBase held = new InventoryItemBase(item, m_agent)
            {
                AssetID = asset, AssetType = (int)AssetType.Texture, InvType = (int)InventoryType.Texture, BasePermissions = All3, CurrentPermissions = All3, NextPermissions = All3, CreatorId = m_agent.ToString(),
            };
            m_records.Held.Add(held);
            return held;
        }

        private AssetBase StoredAsset(UUID id)
        {
            return m_scene.CommsManager.AssetCache.GetAsset(id, AssetRequestInfo.InternalRequest());
        }

        private AssetXferUploader Upload(MockClientAPI client, UUID assetId, sbyte type, byte[] data)
        {
            UUID transaction = UUID.Random();
            AgentAssetTransactions transactions = new AgentAssetTransactions(m_agent, m_module);
            AssetXferUploader uploader = transactions.RequestXferUploader(transaction);
            uploader.Initialize(client, assetId, transaction, type, data, false, false);
            return uploader;
        }

        [Test]
        public void AnUploadedNotecardIsCheckedAndRecordedBeforeItIsStored()
        {
            UUID item = UUID.Random(), texture = UUID.Random(), asset = UUID.Random();
            Hold(item, texture);
            MockClientAPI client = new MockClientAPI { AgentId = m_agent };

            Upload(client, asset, (sbyte)AssetType.Notecard, Notecard(item, texture));

            Assert.That(client.UploadsCompleted.Single().Success, Is.True);
            Assert.That(StoredAsset(asset), Is.Not.Null);
            Assert.That(m_records.Checked.ContainsKey(asset), "recorded as checked under the stored asset's ID");
            Assert.That(m_records.Rows[(asset, item)].SaverId, Is.EqualTo(m_agent), "the saver is the uploading agent");
        }

        [Test]
        public void AnUploadedNotecardWhoseRecordCannotBeWrittenIsReportedFailedAndNotStored()
        {
            UUID asset = UUID.Random();
            m_records.FailWrites = true;
            MockClientAPI client = new MockClientAPI { AgentId = m_agent };

            Upload(client, asset, (sbyte)AssetType.Notecard, Notecard(UUID.Random(), UUID.Random()));

            Assert.That(client.UploadsCompleted.Single().Success, Is.False, "the viewer is told the upload failed, so it never names it to the inventory service");
            Assert.That(StoredAsset(asset), Is.Null, "nothing is stored");
            Assert.That(client.Alerts, Is.Not.Empty);
        }

        [Test]
        public void AnUploadedNotecardOverTheSizeLimitIsReportedFailedAndNotStored()
        {
            m_scene.NotecardRecords = new NotecardRecordKeeper(m_records, new NotecardLimits(NotecardLimits.MinMaxBytes, 256));
            UUID asset = UUID.Random();
            MockClientAPI client = new MockClientAPI { AgentId = m_agent };

            Upload(client, asset, (sbyte)AssetType.Notecard, new byte[NotecardLimits.MinMaxBytes + 1]);

            Assert.That(client.UploadsCompleted.Single().Success, Is.False);
            Assert.That(StoredAsset(asset), Is.Null);
            Assert.That(client.Alerts, Does.Contain(Scene.NotecardTooLargeAlert));
        }

        [Test]
        public void AnUploadAskedToCreateAnItemWhoseNotecardRecordCannotBeWrittenIsReportedFailedAndNotStored()
        {
            // The create arrives while the Xfer packets are still coming (a new notecard saved the old way): the asset is stored when the upload completes,
            // so the failure has to be reported on that path too.
            UUID asset = UUID.Random(), transaction = UUID.Random();
            m_records.FailWrites = true;
            MockClientAPI client = new MockClientAPI { AgentId = m_agent };
            AgentAssetTransactions transactions = new AgentAssetTransactions(m_agent, m_module);
            AssetXferUploader uploader = transactions.RequestXferUploader(transaction);
            uploader.Initialize(client, asset, transaction, (sbyte)AssetType.Notecard, new byte[0], false, false);
            uploader.RequestCreateInventoryItem(client, transaction, UUID.Zero, 1, "", "a new notecard", (sbyte)InventoryType.Notecard, (sbyte)AssetType.Notecard, 0, (uint)PermissionMask.All);

            byte[] data = Notecard(UUID.Random(), UUID.Random());
            byte[] chunk = BitConverter.GetBytes(data.Length).Concat(data).ToArray();
            transactions.HandleXfer(uploader.XferID, 0x80000000u, chunk);

            Assert.That(client.UploadsCompleted.Single().Success, Is.False, "not 'complete' for an asset that was not stored");
            Assert.That(StoredAsset(asset), Is.Null);
        }

        [Test]
        public void AnUploadThatIsNotANotecardIsNotCheckedAndAnItemCannotDodgeTheCheckByNamingAnotherTypeLater()
        {
            UUID asset = UUID.Random();
            MockClientAPI client = new MockClientAPI { AgentId = m_agent };

            Upload(client, asset, (sbyte)AssetType.Texture, Encoding.UTF8.GetBytes("not a notecard, but text anyway"));

            Assert.That(client.UploadsCompleted.Single().Success, Is.True);
            Assert.That(m_records.Checked, Is.Empty, "a texture is not a notecard");
            Assert.That(StoredAsset(asset).Type, Is.EqualTo((sbyte)AssetType.Texture), "stored as the type the upload named: an item that calls it a notecard has no record for it, and the copy refuses an asset that is not a notecard");
        }

        [Test]
        public void ATaskNotecardUpdatedFromAnUploadCarriesTheItemsItReplacedAndIsRecordedBeforeTheItemPointsAtIt()
        {
            UUID item = UUID.Random(), texture = UUID.Random(), earlier = UUID.Random();
            Hold(item, texture);
            m_scene.NotecardRecords.RecordSave(m_agent, earlier, Notecard(item, texture), UUID.Zero);
            m_records.Held.Clear();   // the saver no longer holds the original

            SceneObjectPart part = new SceneObjectPart(m_agent, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "box" };
            m_scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            TaskInventoryItem note = new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "note", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, OwnerID = m_agent, CreatorID = m_agent,
                AssetID = earlier, BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
            };
            part.Inventory.AddInventoryItem(note, false, false);

            MockClientAPI client = new MockClientAPI { AgentId = m_agent };
            UUID transaction = UUID.Random();
            UUID asset = UUID.Random();
            AgentAssetTransactions transactions = new AgentAssetTransactions(m_agent, m_module);
            transactions.RequestXferUploader(transaction).Initialize(client, asset, transaction, (sbyte)AssetType.Notecard, Notecard(item, texture), false, false);
            Assert.That(m_records.Rows.ContainsKey((asset, item)), Is.False, "at the upload's completion the saver holds nothing");

            transactions.RequestUpdateTaskInventoryItem(client, part, transaction, part.Inventory.GetInventoryItem(note.ItemID));

            Assert.That(part.Inventory.GetInventoryItem(note.ItemID).AssetID, Is.EqualTo(asset), "the task item points at the upload");
            Assert.That(m_records.Rows.ContainsKey((asset, item)), "rule (b): the item the replaced notecard accepted is accepted in this one");
        }

        /// <summary>
        /// The reviewer's bypass: the upload names a type the store refuses from the network (Object), so nothing is stored; the UDP task item update then
        /// names the transaction for a notecard item, and the update's own store used to be the first real store, as a notecard, with no check and no record.
        /// </summary>
        [Test]
        public void ForgedNotecardBytesUploadedAsAnObjectCannotBeRetypedIntoAnUnrecordedNotecardByATaskUpdate()
        {
            UUID earlier = UUID.Random(), asset = UUID.Random(), transaction = UUID.Random();
            SceneObjectPart part = new SceneObjectPart(m_agent, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "box" };
            m_scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            TaskInventoryItem note = new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "note", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, OwnerID = m_agent, CreatorID = m_agent,
                AssetID = earlier, BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
            };
            part.Inventory.AddInventoryItem(note, false, false);
            MockClientAPI client = new MockClientAPI { AgentId = m_agent };
            AgentAssetTransactions transactions = new AgentAssetTransactions(m_agent, m_module);

            try
            {
                // The UDP packet handler catches what the store throws; the exception is not the point, what is left behind is.
                transactions.RequestXferUploader(transaction).Initialize(client, asset, transaction, (sbyte)AssetType.Object, Notecard(UUID.Random(), UUID.Random()), false, false);
            }
            catch (NotSupportedException)
            {
            }
            transactions.RequestUpdateTaskInventoryItem(client, part, transaction, part.Inventory.GetInventoryItem(note.ItemID));

            AssetBase stored = StoredAsset(asset);
            Assert.That(stored == null || m_records.Checked.ContainsKey(asset), Is.True, "a notecard is never stored with no check and no record");
            Assert.That(part.Inventory.GetInventoryItem(note.ItemID).AssetID, Is.EqualTo(earlier), "the item keeps its old asset");
            Assert.That(client.UploadsCompleted.Single().Success, Is.False, "the upload that could not be stored is not reported complete");
        }

        /// <summary>
        /// An upload stored as a texture (so never checked) is not made a task notecard's asset by the update (brief 48 review fix 2: the stored type must match the item's),
        /// so nothing is checked, nothing is recorded and the item keeps its asset.
        /// </summary>
        [Test]
        public void AnUploadStoredAsATextureIsNotMadeATaskNotecardsAssetByTheUpdate()
        {
            UUID item = UUID.Random(), texture = UUID.Random(), earlier = UUID.Random(), asset = UUID.Random(), transaction = UUID.Random();
            Hold(item, texture);
            SceneObjectPart part = new SceneObjectPart(m_agent, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "box" };
            m_scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            TaskInventoryItem note = new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "note", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, OwnerID = m_agent, CreatorID = m_agent,
                AssetID = earlier, BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
            };
            part.Inventory.AddInventoryItem(note, false, false);
            MockClientAPI client = new MockClientAPI { AgentId = m_agent };
            AgentAssetTransactions transactions = new AgentAssetTransactions(m_agent, m_module);

            transactions.RequestXferUploader(transaction).Initialize(client, asset, transaction, (sbyte)AssetType.Texture, Notecard(item, texture), false, false);
            Assert.That(m_records.Checked, Is.Empty, "uploaded as a texture: not checked at completion");
            transactions.RequestUpdateTaskInventoryItem(client, part, transaction, part.Inventory.GetInventoryItem(note.ItemID));

            Assert.That(m_records.Checked, Is.Empty, "not made a notecard's, so not checked or recorded");
            Assert.That(part.Inventory.GetInventoryItem(note.ItemID).AssetID, Is.EqualTo(earlier), "the item keeps its asset");
        }

        [Test]
        public void ATaskNotecardWhoseRecordCannotBeWrittenKeepsItsOldAsset()
        {
            UUID earlier = UUID.Random(), asset = UUID.Random();
            SceneObjectPart part = new SceneObjectPart(m_agent, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "box" };
            m_scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            TaskInventoryItem note = new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "note", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, OwnerID = m_agent, CreatorID = m_agent,
                AssetID = earlier, BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
            };
            part.Inventory.AddInventoryItem(note, false, false);
            MockClientAPI client = new MockClientAPI { AgentId = m_agent };
            UUID transaction = UUID.Random();
            AgentAssetTransactions transactions = new AgentAssetTransactions(m_agent, m_module);

            // The upload is checked at completion (nothing embedded and nothing to write for a carry); the write that fails is the later one.
            UUID item = UUID.Random(), texture = UUID.Random();
            Hold(item, texture);
            m_scene.NotecardRecords.RecordSave(m_agent, earlier, Notecard(item, texture), UUID.Zero);
            transactions.RequestXferUploader(transaction).Initialize(client, asset, transaction, (sbyte)AssetType.Notecard, Notecard(item, texture), false, false);
            m_records.Held.Clear();
            m_records.Rows.Remove((asset, item));   // as if the completion-time record had not kept it
            m_records.FailWrites = true;

            transactions.RequestUpdateTaskInventoryItem(client, part, transaction, part.Inventory.GetInventoryItem(note.ItemID));

            Assert.That(part.Inventory.GetInventoryItem(note.ItemID).AssetID, Is.EqualTo(earlier), "the item keeps its old asset: nothing is half made");
            Assert.That(client.Alerts, Is.Not.Empty, "the viewer is told");
        }
    }
}
