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
    /// A no-copy item that leaves an object's contents (rezzed from them, or given to an avatar or another object) is removed from the contents after it has gone. A take stores the object half a second after it
    /// hid it, and the object's scripts run in between: an item rezzed or given in that window was in the stored copy and out in the world. A take claims the object, a move out is refused while the object is claimed,
    /// and a take is refused while a move out is under way. The window is held open here by switching the deleter's timer off, and the move out is interrupted at the point where it has gone and not yet been removed
    /// from the contents: by the hook a rez has for what it does to the new object (<see cref="RezExtras.AfterAdd"/>), and by the change event the receiving object is sent when the item arrives.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class NoCopyItemsLeavingATakenObjectTests
    {
        private Scene m_scene;
        private MockClientAPI m_client;
        private UUID m_owner;
        private object m_deleter;
        private ILandObject m_parcel;
        private ILandChannel m_land;

        [SetUp]
        public void SetUp()
        {
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new SerializationEngine());
            m_scene = SceneHelper.CreateFullScene(0, 1000, 1000, null, null, null, new RecordingDataStore());
            m_owner = UUID.Random();
            m_client = new MockClientAPI { AgentId = m_owner, Scene = m_scene };

            m_deleter = typeof(Scene).GetField("m_asyncSceneObjectDeleter", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(m_scene);
            m_deleter.GetType().GetField("Enabled").SetValue(m_deleter, false);

            m_parcel = Substitute.For<ILandObject>();
            m_parcel.landData.Returns(new LandData { SimwidePrims = 0 });
            m_parcel.getSimulatorMaxPrimCount(Arg.Any<ILandObject>()).Returns(100000);
            m_land = Substitute.For<ILandChannel>();
            m_land.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns(m_parcel);
            m_land.GetLandObject(Arg.Any<int>(), Arg.Any<int>()).Returns(m_parcel);
            m_scene.LandChannel = m_land;

            // The test scene bypasses permissions, and then a rez keeps its no-copy item (a god's copy); a grid does not bypass them.
            m_scene.Permissions.OnBypassPermissions += m_noBypass;
        }

        private readonly BypassPermissionsHandler m_noBypass = () => false;

        [TearDown]
        public void TearDown()
        {
            m_scene.Permissions.OnBypassPermissions -= m_noBypass;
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

        private T CallScene<T>(string method, params object[] args)
        {
            MethodInfo m = typeof(Scene).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            Assert.That(m, Is.Not.Null, method);
            return (T)m.Invoke(m_scene, args);
        }

        /// <summary>An item in <paramref name="holder"/> that holds a copy of <paramref name="object_"/>; no-copy when asked.</summary>
        private TaskInventoryItem ItemHolding(SceneObjectGroup holder, SceneObjectGroup object_, bool noCopy)
        {
            byte[] bytes = CallScene<byte[]>("DoSerializeSingleGroup", object_, SerializationFlags.None);
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Name = "item", Description = "", Type = (sbyte)AssetType.Object, Data = bytes };
            m_scene.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.InternalRequest());
            uint all = (uint)PermissionMask.All;
            uint current = noCopy ? all & ~(uint)PermissionMask.Copy : all;
            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = UUID.Random(), AssetID = asset.FullID, Name = "item", OwnerID = m_owner, CreatorID = m_owner, ParentID = holder.UUID, ParentPartID = holder.UUID,
                Type = (int)AssetType.Object, InvType = (int)InventoryType.Object, BasePermissions = all, CurrentPermissions = current, NextPermissions = all, EveryonePermissions = 0,
            };
            holder.RootPart.Inventory.AddInventoryItem(item, false, false);
            return item;
        }

        private IEnumerable<SceneObjectGroup> Rez(SceneObjectGroup holder, TaskInventoryItem item, out string reason, RezExtras extras = null)
        {
            return m_scene.RezObject(holder.RootPart, item, false, new Vector3(120f, 120f, 40f), Quaternion.Identity, Vector3.Zero, null, out reason, extras);
        }

        private bool InContents(SceneObjectGroup holder, TaskInventoryItem item)
        {
            return holder.RootPart.Inventory.GetInventoryItem(item.ItemID) != null;
        }

        // ---- a rez from the contents ----

        [Test]
        public void ANoCopyItemIsNotRezzedFromAnObjectThatHasBeenTaken()
        {
            SceneObjectGroup holder = Group("rezzer");
            TaskInventoryItem item = ItemHolding(holder, Group("template"), noCopy: true);
            int before = m_scene.GetEntities().Count;
            Take(holder);

            IEnumerable<SceneObjectGroup> rezzed = Rez(holder, item, out string reason);

            Assert.That(rezzed, Is.Null, "the stored copy of the rezzer holds the item");
            Assert.That(reason, Is.EqualTo("item"));
            Assert.That(InContents(holder, item), Is.True);
            Assert.That(m_scene.GetEntities().Count, Is.EqualTo(before), "nothing was rezzed");
        }

        [Test]
        public void ATakeThatComesWhileANoCopyItemIsBeingRezzedIsRefused()
        {
            SceneObjectGroup holder = Group("rezzer");
            TaskInventoryItem item = ItemHolding(holder, Group("template"), noCopy: true);
            int takeDuringTheRez = -1;
            RezExtras extras = new RezExtras { AfterAdd = _ => takeDuringTheRez = Take(holder) };   // the object is in the scene, the item is not yet out of the contents

            IEnumerable<SceneObjectGroup> rezzed = Rez(holder, item, out string reason, extras);

            Assert.That(reason, Is.EqualTo("success"));
            Assert.That(rezzed, Is.Not.Null);
            Assert.That(takeDuringTheRez, Is.EqualTo(0), "a take in the middle would store the item and the rez would then take it out of the contents");
            Assert.That(holder.IsDeleted, Is.False);
            Assert.That(InContents(holder, item), Is.False, "the item went out into the world, and only there");
        }

        [Test]
        public void ATakeThatComesWhileACopyableItemIsBeingRezzedIsNotAffected()
        {
            SceneObjectGroup holder = Group("rezzer");
            TaskInventoryItem item = ItemHolding(holder, Group("template"), noCopy: false);
            int takeDuringTheRez = -1;
            RezExtras extras = new RezExtras { AfterAdd = _ => takeDuringTheRez = Take(holder) };

            Rez(holder, item, out string reason, extras);

            Assert.That(reason, Is.EqualTo("success"));
            Assert.That(takeDuringTheRez, Is.EqualTo(1), "a copy in the world and the item in the take are two copies of a copyable item");
            Assert.That(InContents(holder, item), Is.True);
        }

        [Test]
        public void ACopyableItemIsStillRezzedFromAnObjectThatHasBeenTaken()
        {
            SceneObjectGroup holder = Group("rezzer");
            TaskInventoryItem item = ItemHolding(holder, Group("template"), noCopy: false);
            Take(holder);

            Assert.That(Rez(holder, item, out string reason), Is.Not.Null);
            Assert.That(reason, Is.EqualTo("success"));
        }

        [Test]
        public void ANoCopyItemRezzedWithNoTakeGoesOutOfTheContentsAndLeavesTheObjectFreeToBeTaken()
        {
            SceneObjectGroup holder = Group("rezzer");
            TaskInventoryItem item = ItemHolding(holder, Group("template"), noCopy: true);

            IEnumerable<SceneObjectGroup> rezzed = Rez(holder, item, out string reason);

            Assert.That(reason, Is.EqualTo("success"));
            Assert.That(rezzed.Count(), Is.EqualTo(1));
            Assert.That(InContents(holder, item), Is.False);
            Assert.That(Take(holder), Is.EqualTo(1), "nothing is still under way");
        }

        [Test]
        public void ARezThatFailsLeavesTheObjectFreeToBeTaken()
        {
            SceneObjectGroup holder = Group("rezzer");
            TaskInventoryItem item = ItemHolding(holder, Group("template"), noCopy: true);
            m_land.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns((ILandObject)null);   // "land": the rez is refused after it began

            Assert.That(Rez(holder, item, out string reason), Is.Null);
            Assert.That(reason, Is.EqualTo("land"));
            Assert.That(InContents(holder, item), Is.True, "the item stays");

            Assert.That(Take(holder), Is.EqualTo(1), "and the failed rez left nothing under way");
        }

        // ---- a give to another object ----

        private (SceneObjectGroup source, SceneObjectGroup destination, TaskInventoryItem item) NoCopyNoteInOneObjectAndAnotherToGiveItTo()
        {
            SceneObjectGroup source = Group("source");
            SceneObjectGroup destination = Group("destination");
            uint all = (uint)PermissionMask.All;
            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = UUID.Random(), AssetID = UUID.Random(), Name = "note", OwnerID = m_owner, CreatorID = m_owner, ParentID = source.UUID, ParentPartID = source.UUID,
                Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, BasePermissions = all, CurrentPermissions = all & ~(uint)PermissionMask.Copy, NextPermissions = all, EveryonePermissions = 0,
            };
            source.RootPart.Inventory.AddInventoryItem(item, false, false);
            return (source, destination, item);
        }

        private bool Holds(SceneObjectGroup group, string name)
        {
            return group.RootPart.TaskInventory.Values.Any(i => i.Name == name);
        }

        [Test]
        public void ANoCopyItemIsNotGivenToAnotherObjectFromAnObjectThatHasBeenTaken()
        {
            var (source, destination, item) = NoCopyNoteInOneObjectAndAnotherToGiveItTo();
            Take(source);

            m_scene.MoveTaskInventoryItem(destination.RootPart.UUID, source.RootPart, item.ItemID);

            Assert.That(InContents(source, item), Is.True, "the stored copy of the source holds the item");
            Assert.That(Holds(destination, "note"), Is.False);
        }

        [Test]
        public void ANoCopyItemIsNotGivenToAnObjectThatHasBeenTakenAndStaysWhereItWas()
        {
            var (source, destination, item) = NoCopyNoteInOneObjectAndAnotherToGiveItTo();
            Take(destination);

            m_scene.MoveTaskInventoryItem(destination.RootPart.UUID, source.RootPart, item.ItemID);

            Assert.That(InContents(source, item), Is.True, "the receiver refused it: the giver must not lose it");
            Assert.That(Holds(destination, "note"), Is.False);
        }

        [Test]
        public void ATakeThatComesWhileANoCopyItemIsBeingGivenToAnotherObjectIsRefused()
        {
            var (source, destination, item) = NoCopyNoteInOneObjectAndAnotherToGiveItTo();
            int takeDuringTheGive = -1;
            EventManager.ScriptChangedEvent hook = (localId, change) =>
            {
                // the receiving object is told its contents changed when the item is in it; the giver still holds the item
                if (localId == destination.RootPart.LocalId && takeDuringTheGive < 0)
                    takeDuringTheGive = Take(source);
            };
            m_scene.EventManager.OnScriptChangedEvent += hook;

            m_scene.MoveTaskInventoryItem(destination.RootPart.UUID, source.RootPart, item.ItemID);

            Assert.That(takeDuringTheGive, Is.EqualTo(0), "the hook ran in the window");
            Assert.That(source.IsDeleted, Is.False);
            Assert.That(InContents(source, item), Is.False, "given");
            Assert.That(Holds(destination, "note"), Is.True, "and held by the receiver only");
        }

        [Test]
        public void ANoCopyItemGivenToAnotherObjectWithNoTakeMovesAsBeforeAndLeavesTheGiverFreeToBeTaken()
        {
            var (source, destination, item) = NoCopyNoteInOneObjectAndAnotherToGiveItTo();

            m_scene.MoveTaskInventoryItem(destination.RootPart.UUID, source.RootPart, item.ItemID);

            Assert.That(InContents(source, item), Is.False);
            Assert.That(Holds(destination, "note"), Is.True);
            Assert.That(Take(source), Is.EqualTo(1));
        }

        // ---- a give to an avatar ----

        [Test]
        public void ANoCopyItemIsNotGivenToAnAvatarFromAnObjectThatHasBeenTaken()
        {
            var (source, _, item) = NoCopyNoteInOneObjectAndAnotherToGiveItTo();
            Take(source);

            InventoryItemBase given = m_scene.MoveTaskInventoryItem(UUID.Random(), null, UUID.Zero, source.RootPart, item.ItemID, true, out string reason);

            Assert.That(given, Is.Null);
            Assert.That(reason, Is.EqualTo("item"), "refused before the avatar is looked up");
            Assert.That(InContents(source, item), Is.True);
        }

        [Test]
        public void AGiveToAnAvatarThatFailsLeavesTheObjectFreeToBeTaken()
        {
            var (source, _, item) = NoCopyNoteInOneObjectAndAnotherToGiveItTo();

            InventoryItemBase given = m_scene.MoveTaskInventoryItem(UUID.Random(), null, UUID.Zero, source.RootPart, item.ItemID, true, out string reason);   // there is no such avatar

            Assert.That(given, Is.Null);
            Assert.That(reason, Is.EqualTo("user"));
            Assert.That(InContents(source, item), Is.True);
            Assert.That(Take(source), Is.EqualTo(1), "the failed give left nothing under way");
        }
    }
}
