using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// <c>DEREZ_TO_INVENTORY</c> stores the object an item was rezzed from and folds the object's permissions into the item. The permissions must be those of the object that was stored: a script in the
    /// object that removes a no-transfer item from its own contents while the object is being written leaves a stored asset that still holds the item and an item that no longer says so. The object is claimed as a
    /// take claims it for the whole of the store, and the permissions are folded before the write and after it, so that neither a change in between nor a take of the same object at the same time can
    /// make the two differ. The write is interrupted here by a serializer that does what a script would do in the middle of it.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class DerezToInventoryFoldTests
    {
        private Scene m_scene;
        private MockClientAPI m_client;
        private UUID m_owner;
        private object m_deleter;
        private object m_engines;
        private Dictionary<Type, object> m_modules;
        private object m_realEngine;

        [SetUp]
        public void SetUp()
        {
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new SerializationEngine());   // the first registration of a process stays
            FieldInfo core = typeof(ProviderRegistry).GetField("_workerCore", BindingFlags.Instance | BindingFlags.NonPublic);
            m_engines = core.GetValue(ProviderRegistry.Instance);
            m_modules = (Dictionary<Type, object>)typeof(RegistryCore).GetField("m_moduleInterfaces", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(m_engines);
            m_realEngine = m_modules[typeof(ISerializationEngine)];
            m_scene = SceneHelper.CreateFullScene(0, 1000, 1000, null, null, null, new RecordingDataStore());
            m_owner = UUID.Random();
            m_client = new MockClientAPI { AgentId = m_owner, Scene = m_scene };
            m_deleter = typeof(Scene).GetField("m_asyncSceneObjectDeleter", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(m_scene);
            m_deleter.GetType().GetField("Enabled").SetValue(m_deleter, false);
        }

        [TearDown]
        public void TearDown()
        {
            lock (m_modules)
                m_modules[typeof(ISerializationEngine)] = m_realEngine;
            SceneHelper.TearDownScene(m_scene);
        }

        private SceneObjectGroup Group(string name)
        {
            SceneObjectPart root = new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f + 3 * m_scene.GetEntities().Count, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = name, OwnerID = m_owner, CreatorID = m_owner };
            SceneObjectGroup group = new SceneObjectGroup(root);
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private int Take(SceneObjectGroup group)
        {
            return m_scene.DeRezObjects(m_client, new List<uint> { group.LocalId }, UUID.Zero, DeRezAction.Take, UUID.Zero);
        }

        /// <summary>A copyable, no-transfer notecard in <paramref name="group"/>: what makes the object's folded permissions lack Transfer.</summary>
        private TaskInventoryItem NoTransferNote(SceneObjectGroup group)
        {
            uint all = (uint)PermissionMask.All;
            TaskInventoryItem note = new TaskInventoryItem
            {
                ItemID = UUID.Random(), AssetID = UUID.Random(), Name = "note", OwnerID = m_owner, CreatorID = m_owner, ParentID = group.UUID, ParentPartID = group.UUID,
                Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, BasePermissions = all, CurrentPermissions = all & ~(uint)PermissionMask.Transfer, NextPermissions = all, EveryonePermissions = 0,
            };
            group.RootPart.Inventory.AddInventoryItem(note, false, false);
            return note;
        }

        private TaskInventoryItem ItemInHolder(SceneObjectGroup holder)
        {
            uint all = (uint)PermissionMask.All;
            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = UUID.Random(), AssetID = UUID.Random(), Name = "thing", OwnerID = m_owner, CreatorID = m_owner, ParentID = holder.UUID, ParentPartID = holder.UUID,
                Type = (int)AssetType.Object, InvType = (int)InventoryType.Object, BasePermissions = all, CurrentPermissions = all, NextPermissions = all, EveryonePermissions = 0,
            };
            holder.RootPart.Inventory.AddInventoryItem(item, false, false);
            return item;
        }

        /// <summary>From now on every write of an object calls <paramref name="inTheMiddle"/> after the bytes are made and before they are stored.</summary>
        private void InterruptTheWrite(Action inTheMiddle)
        {
            IInventoryObjectSerializer inner = ((ISerializationEngine)m_realEngine).InventoryObjectSerializer;
            IInventoryObjectSerializer wrapped = Substitute.For<IInventoryObjectSerializer>();
            wrapped.SerializeGroupToInventoryBytes(Arg.Any<SceneObjectGroup>(), Arg.Any<SerializationFlags>()).Returns(call =>
            {
                byte[] bytes = inner.SerializeGroupToInventoryBytes(call.Arg<SceneObjectGroup>(), call.Arg<SerializationFlags>());
                inTheMiddle();
                return bytes;
            });
            ISerializationEngine engine = Substitute.For<ISerializationEngine>();
            engine.InventoryObjectSerializer.Returns(wrapped);
            lock (m_modules)
                m_modules[typeof(ISerializationEngine)] = engine;   // RegisterInterface keeps the first one, so the entry is replaced (and put back in TearDown)
        }

        private static bool CanTransfer(TaskInventoryItem item)
        {
            return (item.CurrentPermissions & (uint)PermissionMask.Transfer) != 0;
        }

        [Test]
        public void ADerezOfAnObjectWithANoTransferItemLeavesTheItemNoTransfer()
        {
            SceneObjectGroup holder = Group("rezzer");
            SceneObjectGroup target = Group("target");
            NoTransferNote(target);
            TaskInventoryItem item = ItemInHolder(holder);

            Assert.That(m_scene.ReplaceTaskObjectItemWithRezzed(holder.RootPart, item.ItemID, target), Is.True);

            Assert.That(CanTransfer(item), Is.False);
            Assert.That(target.IsDeleted, Is.True, "the object is gone");
        }

        [Test]
        public void ANoTransferItemRemovedDuringTheWriteStillLeavesTheItemNoTransfer()
        {
            SceneObjectGroup holder = Group("rezzer");
            SceneObjectGroup target = Group("target");
            TaskInventoryItem note = NoTransferNote(target);
            TaskInventoryItem item = ItemInHolder(holder);
            InterruptTheWrite(() => target.RootPart.Inventory.RemoveInventoryItem(note.ItemID));   // the script of the object removes it once the bytes are made

            bool replaced = m_scene.ReplaceTaskObjectItemWithRezzed(holder.RootPart, item.ItemID, target);

            // The stored asset was written with the note in it. Either the removal was refused and the note is still in the object, or it was not and the item must still say no-transfer: never an
            // item with Transfer over an asset that holds a no-transfer item.
            Assert.That(replaced, Is.True);
            Assert.That(CanTransfer(item), Is.False, "the stored object holds a no-transfer item");
        }

        [Test]
        public void ATakeThatComesDuringTheWriteIsRefused()
        {
            SceneObjectGroup holder = Group("rezzer");
            SceneObjectGroup target = Group("target");
            TaskInventoryItem item = ItemInHolder(holder);
            int takeDuringTheWrite = -1;
            InterruptTheWrite(() => takeDuringTheWrite = Take(target));

            Assert.That(m_scene.ReplaceTaskObjectItemWithRezzed(holder.RootPart, item.ItemID, target), Is.True);

            Assert.That(takeDuringTheWrite, Is.EqualTo(0), "the object is stored once: in the item, not also by the take");
        }

        [Test]
        public void ADerezOfAnObjectThatHasBeenTakenIsRefusedAndTheItemIsAsItWas()
        {
            SceneObjectGroup holder = Group("rezzer");
            SceneObjectGroup target = Group("target");
            TaskInventoryItem item = ItemInHolder(holder);
            UUID asset = item.AssetID;
            Assert.That(Take(target), Is.EqualTo(1));

            Assert.That(m_scene.ReplaceTaskObjectItemWithRezzed(holder.RootPart, item.ItemID, target), Is.False);

            Assert.That(item.AssetID, Is.EqualTo(asset), "the take stores the object: the item is not also pointed at it");
        }

        [Test]
        public void ADerezIntoAnObjectThatHasBeenTakenIsRefused()
        {
            SceneObjectGroup holder = Group("rezzer");
            SceneObjectGroup target = Group("target");
            TaskInventoryItem item = ItemInHolder(holder);
            UUID asset = item.AssetID;
            Assert.That(Take(holder), Is.EqualTo(1));

            Assert.That(m_scene.ReplaceTaskObjectItemWithRezzed(holder.RootPart, item.ItemID, target), Is.False);

            Assert.That(item.AssetID, Is.EqualTo(asset));
            Assert.That(target.IsDeleted, Is.False, "and the object that was to be stored stays");
        }

        [Test]
        public void ADerezThatFailsLeavesTheObjectFreeToBeTaken()
        {
            SceneObjectGroup holder = Group("rezzer");
            SceneObjectGroup target = Group("target");
            TaskInventoryItem item = ItemInHolder(holder);
            InterruptTheWrite(() => throw new InvalidOperationException("the serializer failed"));

            Assert.That(m_scene.ReplaceTaskObjectItemWithRezzed(holder.RootPart, item.ItemID, target), Is.False);
            lock (m_modules)
                m_modules[typeof(ISerializationEngine)] = m_realEngine;

            Assert.That(Take(target), Is.EqualTo(1), "no claim was left on it");
        }
    }
}
