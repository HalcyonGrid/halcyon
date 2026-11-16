using System.Collections.Generic;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A viewer may set the group of an object (the ObjectGroup packet) or of an item in a prim's inventory (UpdateTaskInventory)
    /// only to a group the agent is in, as for an item in the agent's inventory (<c>InventoryItemRules</c>): the group picker lists
    /// only the agent's groups, so a request naming another is not from a viewer. Clearing the group is always allowed, and sending
    /// the stored group back is no change. Neither path carries a group-owned flag (the packets have one that the region ignores).
    /// </summary>
    [TestFixture]
    public class ObjectGroupRulesTests
    {
        private Scene m_scene;
        private UUID m_agent;
        private UUID m_mine;
        private UUID m_other;
        private UUID m_notMine;
        private MockClientAPI m_client;
        private SceneObjectGroup m_object;
        private TaskInventoryItem m_item;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9162, 1000, 1000);
            m_agent = UUID.Random();
            m_mine = UUID.Random();
            m_other = UUID.Random();
            m_notMine = UUID.Random();
            m_client = new MockClientAPI { AgentId = m_agent, MemberOfGroups = new HashSet<UUID> { m_mine, m_other } };

            SceneObjectPart part = new SceneObjectPart(m_agent, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "box" };
            m_object = new SceneObjectGroup(part);
            m_scene.AddNewSceneObject(m_object, false);
            m_object.GroupID = m_mine;

            m_item = new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "note", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard,
                OwnerID = m_agent, CreatorID = m_agent, AssetID = UUID.Random(), GroupID = m_mine,
                BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
            };
            part.Inventory.AddInventoryItem(m_item, false, false);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private void SetObjectGroup(UUID group)
        {
            m_scene.SceneGraph.HandleObjectGroupUpdate(m_client, group, m_object.RootPart.LocalId, UUID.Zero);
        }

        private TaskInventoryItem StoredItem()
        {
            return m_object.RootPart.Inventory.GetInventoryItem(m_item.ItemID);
        }

        private void UpdateItem(UUID group, string name)
        {
            TaskInventoryItem update = (TaskInventoryItem)m_item.Clone();
            update.Name = name;
            update.GroupID = group;
            m_scene.UpdateTaskInventory(m_client, UUID.Zero, update, m_object.RootPart.LocalId);
        }

        [Test]
        public void ANonMemberCannotSetAnObjectsGroup()
        {
            SetObjectGroup(m_notMine);
            Assert.That(m_object.GroupID, Is.EqualTo(m_mine));
        }

        [Test]
        public void AMemberSetsAnObjectsGroup()
        {
            SetObjectGroup(m_other);
            Assert.That(m_object.GroupID, Is.EqualTo(m_other));
        }

        [Test]
        public void AnObjectsGroupCanBeCleared()
        {
            // Even by an agent who is no longer in the group.
            m_client.MemberOfGroups = new HashSet<UUID>();
            SetObjectGroup(UUID.Zero);
            Assert.That(m_object.GroupID, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void SendingAnObjectsStoredGroupBackIsNotAChange()
        {
            m_client.MemberOfGroups = new HashSet<UUID>();
            SetObjectGroup(m_mine);
            Assert.That(m_object.GroupID, Is.EqualTo(m_mine));
        }

        [Test]
        public void ANonMemberCannotSetATaskItemsGroupButTheRestOfTheUpdateApplies()
        {
            UpdateItem(m_notMine, "renamed");
            Assert.That(StoredItem().GroupID, Is.EqualTo(m_mine));
            Assert.That(StoredItem().Name, Is.EqualTo("renamed"));
        }

        [Test]
        public void AMemberSetsATaskItemsGroup()
        {
            UpdateItem(m_other, "note");
            Assert.That(StoredItem().GroupID, Is.EqualTo(m_other));
        }

        [Test]
        public void ATaskItemsGroupCanBeCleared()
        {
            m_client.MemberOfGroups = new HashSet<UUID>();
            UpdateItem(UUID.Zero, "note");
            Assert.That(StoredItem().GroupID, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void SendingATaskItemsStoredGroupBackIsNotAChange()
        {
            m_client.MemberOfGroups = new HashSet<UUID>();
            UpdateItem(m_mine, "renamed");
            Assert.That(StoredItem().GroupID, Is.EqualTo(m_mine));
            Assert.That(StoredItem().Name, Is.EqualTo("renamed"));
        }
    }
}
