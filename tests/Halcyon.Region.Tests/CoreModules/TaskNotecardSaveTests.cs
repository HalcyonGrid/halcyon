using System;
using System.Text;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// <c>Scene.CapsUpdateTaskInventoryNotecardAsset</c> (handoff brief 48 stage 3), the save <c>UpdateNotecardTaskInventory</c> ends in, on a scene with an in-memory
    /// record. The permission tests are the viewer fixtures' (this scene has no permissions module); what is here is the order of the steps and what the response says
    /// when a step fails.
    /// </summary>
    [TestFixture]
    public class TaskNotecardSaveTests
    {
        private Scene m_scene;
        private MemoryNotecardRecords m_records;
        private UUID m_agent;
        private SceneObjectPart m_part;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9361, 1000, 1000);
            m_records = new MemoryNotecardRecords();
            m_scene.NotecardRecords = new Halcyon.Region.Framework.NotecardRecordKeeper(m_records, null);
            m_agent = UUID.Random();
            m_part = new SceneObjectPart(m_agent, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "box" };
            m_scene.AddNewSceneObject(new SceneObjectGroup(m_part), false);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private TaskInventoryItem AddItem(AssetType type, InventoryType invType)
        {
            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "item", Type = (int)type, InvType = (int)invType, OwnerID = m_agent, CreatorID = m_agent, AssetID = UUID.Random(),
                BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
            };
            m_part.Inventory.AddInventoryItem(item, false, false);
            return item;
        }

        private static byte[] Notecard(string text)
        {
            return Encoding.UTF8.GetBytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length " + Encoding.UTF8.GetByteCount(text) + "\n" + text + "}\n");
        }

        [Test]
        public void ASaveRecordsStoresAndPointsTheItemAtANotecardAsset()
        {
            TaskInventoryItem item = AddItem(AssetType.Notecard, InventoryType.Notecard);
            MockClientAPI client = new MockClientAPI { AgentId = m_agent };

            UpdateItemResponse response = m_scene.CapsUpdateTaskInventoryNotecardAsset(client, item.ItemID, m_part.UUID, Notecard("hello"));

            Assert.That(response.AssetId, Is.Not.EqualTo(UUID.Zero));
            Assert.That(response.AssetKind, Is.EqualTo(AssetType.Notecard));
            Assert.That(m_part.Inventory.GetInventoryItem(item.ItemID).AssetID, Is.EqualTo(response.AssetId), "the item names it");
            Assert.That(m_scene.CommsManager.AssetCache.GetAsset(response.AssetId, AssetRequestInfo.InternalRequest()).Type, Is.EqualTo((sbyte)AssetType.Notecard), "a notecard, not LSL");
            Assert.That(m_records.Checked.ContainsKey(response.AssetId), Is.True, "recorded");
        }

        /// <summary>
        /// The item leaves the object after the check and before the item is pointed at the asset (the record is written between them): the response is the empty one,
        /// which the uploader answers as an error and never as <c>complete</c>, and nothing names the asset.
        /// </summary>
        [Test]
        public void AnItemThatLeavesTheObjectAfterTheCheckIsNotAnsweredAsASavedNotecard()
        {
            TaskInventoryItem item = AddItem(AssetType.Notecard, InventoryType.Notecard);
            m_records.OnRecord = () => m_part.Inventory.RemoveInventoryItem(item.ItemID);

            UpdateItemResponse response = m_scene.CapsUpdateTaskInventoryNotecardAsset(new MockClientAPI { AgentId = m_agent }, item.ItemID, m_part.UUID, Notecard("hello"));

            Assert.That(response.AssetId, Is.EqualTo(UUID.Zero), "no asset is reported as saved");
            Assert.That(m_part.Inventory.GetInventoryItem(item.ItemID), Is.Null);
        }

        [Test]
        public void AScriptItemIsNotSavedAndNothingIsRecordedOrStored()
        {
            TaskInventoryItem script = AddItem(AssetType.LSLText, InventoryType.LSL);
            UUID before = script.AssetID;

            UpdateItemResponse response = m_scene.CapsUpdateTaskInventoryNotecardAsset(new MockClientAPI { AgentId = m_agent }, script.ItemID, m_part.UUID, Notecard("hello"));

            Assert.That(response.AssetId, Is.EqualTo(UUID.Zero));
            Assert.That(m_part.Inventory.GetInventoryItem(script.ItemID).AssetID, Is.EqualTo(before));
            Assert.That(m_records.Checked, Is.Empty, "nothing was recorded");
        }

        [Test]
        public void ARecordThatCannotBeWrittenLeavesTheItemOnItsAssetAndStoresNothing()
        {
            TaskInventoryItem item = AddItem(AssetType.Notecard, InventoryType.Notecard);
            UUID before = item.AssetID;
            m_records.FailWrites = true;

            UpdateItemResponse response = m_scene.CapsUpdateTaskInventoryNotecardAsset(new MockClientAPI { AgentId = m_agent }, item.ItemID, m_part.UUID, Notecard("hello"));

            Assert.That(response.AssetId, Is.EqualTo(UUID.Zero));
            Assert.That(m_part.Inventory.GetInventoryItem(item.ItemID).AssetID, Is.EqualTo(before));
        }
    }
}
