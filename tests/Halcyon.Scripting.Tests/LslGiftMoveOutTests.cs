using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// A no-copy item that leaves an object's contents (rezzed from them, given to another object, given to an avatar) is removed from the contents only once it has gone, and the removal runs after the
    /// transfer fence of a script's transfer of the object has had its last look (brief 123 item B3, SECURITY, second review round). A transfer that stores the object in between stores the item with it, and the
    /// move out then puts it somewhere else too: it is in two places. The one claim mechanism of the object closes it from both sides: a transfer's claim is refused while a no-copy move out is under way, and a
    /// no-copy move out is refused once the object is claimed. Each test holds a move out open at the point where the item has gone and has not yet been removed (the rez's own hook for what it does to the
    /// new object, the change event the receiving object is sent, the notice the receiving avatar's viewer is sent) and transfers the object in that window.
    /// </summary>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]   // each test has an owner of its own: the shared store keeps an avatar's folders for the life of the process
    [NonParallelizable]
    public class LslGiftMoveOutTests : LslGivingFixture
    {
        private ILandObject m_parcel;
        private ILandChannel m_land;
        private readonly BypassPermissionsHandler m_noBypass = () => false;
        private int m_savedWait;
        private int m_savedPending;

        [SetUp]
        public void MoveOutSetUp()
        {
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new SerializationEngine());
            m_parcel = Substitute.For<ILandObject>();
            m_parcel.landData.Returns(new LandData { SimwidePrims = 0 });
            m_parcel.getSimulatorMaxPrimCount(Arg.Any<ILandObject>()).Returns(100000);
            m_land = Substitute.For<ILandChannel>();
            m_land.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns(m_parcel);
            m_land.GetLandObject(Arg.Any<int>(), Arg.Any<int>()).Returns(m_parcel);
            World.LandChannel = m_land;

            // The test scene bypasses permissions, and then a rez keeps its no-copy item (a god's copy); a grid does not bypass them.
            World.Permissions.OnBypassPermissions += m_noBypass;

            // A claim that finds a move out under way waits for it; the move out here is the test's own thread, so the wait only ends by running out, and is kept short.
            m_savedWait = SceneObjectGroup.ClaimWaitMilliseconds;
            m_savedPending = SceneObjectGroup.ClaimPendingMilliseconds;
            SceneObjectGroup.ClaimWaitMilliseconds = 30;
            SceneObjectGroup.ClaimPendingMilliseconds = 60;
        }

        [TearDown]
        public void MoveOutTearDown()
        {
            World.Permissions.OnBypassPermissions -= m_noBypass;
            SceneObjectGroup.ClaimWaitMilliseconds = m_savedWait;
            SceneObjectGroup.ClaimPendingMilliseconds = m_savedPending;
        }

        private IEnumerable<InventoryItemBase> ObjectItems(UUID avatar)
        {
            return Store.ItemsIn(SystemFolder(avatar, FolderType.Object).ID);
        }

        private static bool Holds(SceneObjectGroup group, string name)
        {
            return group.RootPart.TaskInventory.Values.Any(i => i.Name == name);
        }

        /// <summary>An item in <paramref name="holder"/> that holds an object (a box made here), no-copy when asked.</summary>
        private TaskInventoryItem ObjectItemIn(SceneObjectGroup holder, string name, bool noCopy)
        {
            SceneObjectGroup template = Thing(name: "template");
            byte[] bytes = (byte[])typeof(Scene).GetMethod("DoSerializeSingleGroup", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(World, new object[] { template, SerializationFlags.None });
            World.DeleteSceneObject(template, false);
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Name = name, Description = "", Type = (sbyte)AssetType.Object, Data = bytes };
            World.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.InternalRequest());
            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = UUID.Random(), AssetID = asset.FullID, Name = name, OwnerID = holder.OwnerID, CreatorID = holder.OwnerID, ParentID = holder.UUID, ParentPartID = holder.RootPart.UUID,
                Type = (int)AssetType.Object, InvType = (int)InventoryType.Object, BasePermissions = All, CurrentPermissions = noCopy ? NoCopy : All, NextPermissions = All, EveryonePermissions = 0,
            };
            holder.RootPart.Inventory.AddInventoryItem(item, false, false);
            return item;
        }

        private IEnumerable<SceneObjectGroup> Rez(SceneObjectGroup holder, TaskInventoryItem item, out string reason, RezExtras extras = null)
        {
            return World.RezObject(holder.RootPart, item, false, new Vector3(120f, 120f, 40f), Quaternion.Identity, Vector3.Zero, null, out reason, extras);
        }

        private int ObjectsNamed(string name)
        {
            return World.GetEntities().OfType<SceneObjectGroup>().Count(g => g.Name == name && !g.IsDeleted);
        }

        // ---------------------------------------------------------------- a rez from the contents

        [Test]
        public void ATransferInTheMiddleOfARezOfANoCopyItemIsRefusedAndTheItemIsInOnePlace()
        {
            UUID taker = Avatar();
            SceneObjectGroup rezzer = Thing(name: "rezzer");
            TaskInventoryItem item = ObjectItemIn(rezzer, "gem", noCopy: true);
            bool? transferred = null;
            RezExtras extras = new RezExtras { AfterAdd = _ => transferred = World.GiveObjectToAgent(rezzer, taker, true) };   // the gem is in the world, and not yet out of the contents

            IEnumerable<SceneObjectGroup> rezzed = Rez(rezzer, item, out string reason, extras);

            Assert.That(reason, Is.EqualTo("success"));
            Assert.That(rezzed, Is.Not.Null);
            Assert.That(transferred, Is.False, "the setup ran in the window, and a take in the middle would store the item and the rez would then take it out of the contents");
            Assert.That(rezzer.IsDeleted, Is.False, "the refused transfer left the object where it was");
            Assert.That(Holds(rezzer, "gem"), Is.False, "the gem went out into the world");
            Assert.That(ObjectsNamed("gem"), Is.EqualTo(1), "and is there once");
            Assert.That(ObjectItems(taker), Is.Empty, "and not also inside the object in the recipient's inventory");
        }

        [Test]
        public void ACopyTransferInTheMiddleOfARezOfANoCopyItemIsRefused()
        {
            UUID taker = Avatar();
            SceneObjectGroup rezzer = Thing(name: "rezzer");
            TaskInventoryItem item = ObjectItemIn(rezzer, "gem", noCopy: true);
            bool? transferred = null;
            RezExtras extras = new RezExtras { AfterAdd = _ => transferred = World.GiveObjectToAgent(rezzer, taker, false) };

            Rez(rezzer, item, out string reason, extras);

            Assert.That(reason, Is.EqualTo("success"));
            Assert.That(transferred, Is.False, "an object that holds a no-copy item is not copyable, and the item is in it until the rez has taken it out");
            Assert.That(ObjectItems(taker), Is.Empty);
            Assert.That(ObjectsNamed("gem"), Is.EqualTo(1));
        }

        [Test]
        public void ATransferInTheMiddleOfARezOfACopyableItemIsNotAffected()
        {
            UUID taker = Avatar();
            SceneObjectGroup rezzer = Thing(name: "rezzer");
            TaskInventoryItem item = ObjectItemIn(rezzer, "gem", noCopy: false);
            bool? transferred = null;
            RezExtras extras = new RezExtras { AfterAdd = _ => transferred = World.GiveObjectToAgent(rezzer, taker, true) };

            Rez(rezzer, item, out string reason, extras);

            Assert.That(reason, Is.EqualTo("success"));
            Assert.That(transferred, Is.True, "a copy in the world and the item in the stored object are two copies of a copyable item");
            Assert.That(ObjectsNamed("gem"), Is.EqualTo(1));
        }

        [Test]
        public void ARezOfANoCopyItemFromAnObjectTheTransferHasClaimedIsRefusedAndTheItemStays()
        {
            UUID taker = Avatar();
            SceneObjectGroup rezzer = Thing(name: "rezzer");
            TaskInventoryItem item = ObjectItemIn(rezzer, "gem", noCopy: true);
            IEnumerable<SceneObjectGroup> rezzed = null;
            string reason = null;
            bool held = false;
            World.GiftStageHook = (stage, group) =>
            {
                if (stage != "claimed")
                    return;
                rezzed = Rez(group, item, out reason);
                held = Holds(group, "gem");
            };

            Assert.That(World.GiveObjectToAgent(rezzer, taker, true), Is.True);

            Assert.That(rezzed, Is.Null, "an object being taken gives nothing away: the stored copy holds the item");
            Assert.That(reason, Is.EqualTo("item"));
            Assert.That(held, Is.True);
            Assert.That(ObjectsNamed("gem"), Is.Zero, "nothing was rezzed");
            Assert.That(ObjectItems(taker), Has.Count.EqualTo(1));
        }

        // ---------------------------------------------------------------- a give to another object

        [Test]
        public void ATransferInTheMiddleOfAGiveOfANoCopyItemToAnotherObjectIsRefused()
        {
            UUID taker = Avatar();
            SceneObjectGroup source = Thing(name: "source");
            SceneObjectGroup destination = Thing(name: "destination");
            TaskInventoryItem item = Add(source, "no-copy card", current: NoCopy);
            bool? transferred = null;
            EventManager.ScriptChangedEvent hook = (localId, change) =>
            {
                // the receiving object is told its contents changed when the item is in it; the giver still holds the item
                if (localId == destination.RootPart.LocalId && transferred == null)
                    transferred = World.GiveObjectToAgent(source, taker, true);
            };
            World.EventManager.OnScriptChangedEvent += hook;

            World.MoveTaskInventoryItem(destination.RootPart.UUID, source.RootPart, item.ItemID);

            Assert.That(transferred, Is.False, "the hook ran in the window, and the transfer was refused");
            Assert.That(source.IsDeleted, Is.False);
            Assert.That(Holds(source, "no-copy card"), Is.False, "given");
            Assert.That(Holds(destination, "no-copy card"), Is.True, "and held by the receiver only");
            Assert.That(ObjectItems(taker), Is.Empty);
        }

        [Test]
        public void AGiveOfANoCopyItemToAnotherObjectFromAnObjectTheTransferHasClaimedIsRefusedAndTheItemStays()
        {
            UUID taker = Avatar();
            SceneObjectGroup source = Thing(name: "source");
            SceneObjectGroup destination = Thing(name: "destination");
            TaskInventoryItem item = Add(source, "no-copy card", current: NoCopy);
            World.GiftStageHook = (stage, group) =>
            {
                if (stage == "serialised")   // the stored copy holds the card
                    World.MoveTaskInventoryItem(destination.RootPart.UUID, source.RootPart, item.ItemID);
            };

            Assert.That(World.GiveObjectToAgent(source, taker, true), Is.True);

            Assert.That(Holds(destination, "no-copy card"), Is.False, "not given: it is in the stored copy");
            Assert.That(ObjectItems(taker), Has.Count.EqualTo(1));
        }

        // ---------------------------------------------------------------- a give to an avatar

        [Test]
        public void ATransferInTheMiddleOfAGiveOfANoCopyItemToAnAvatarIsRefused()
        {
            UUID receiver = Avatar();
            UUID taker = Avatar();
            SceneObjectGroup source = Thing(name: "source");
            TaskInventoryItem item = Add(source, "no-copy card", current: NoCopy);
            bool? transferred = null;
            ((MockClientAPI)World.GetScenePresence(receiver).ControllingClient).SendInventoryItemCreateUpdateHook = _ =>
            {
                // the card is in the receiver's inventory, and not yet out of the giver's contents
                if (transferred == null)
                    transferred = World.GiveObjectToAgent(source, taker, true);
            };

            InventoryItemBase given = World.MoveTaskInventoryItem(receiver, SystemFolder(receiver, FolderType.Notecard).ID, source.RootPart, item.ItemID);

            Assert.That(given, Is.Not.Null);
            Assert.That(transferred, Is.False, "the hook ran in the window, and the transfer was refused");
            Assert.That(source.IsDeleted, Is.False);
            Assert.That(Holds(source, "no-copy card"), Is.False);
            Assert.That(AllItems(receiver).Count(i => i.Name == "no-copy card"), Is.EqualTo(1));
            Assert.That(ObjectItems(taker), Is.Empty);
        }

        // ---------------------------------------------------------------- the viewer's take

        private void SwitchTheDeleterOff()
        {
            object deleter = typeof(Scene).GetField("m_asyncSceneObjectDeleter", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(World);
            deleter.GetType().GetField("Enabled").SetValue(deleter, false);
        }

        [Test]
        public void AViewersTakeInTheMiddleOfARezOfANoCopyItemIsRefused()
        {
            Avatar(who: Owner);
            SwitchTheDeleterOff();
            MockClientAPI viewer = (MockClientAPI)World.GetScenePresence(Owner).ControllingClient;
            SceneObjectGroup rezzer = Thing(name: "rezzer");
            TaskInventoryItem item = ObjectItemIn(rezzer, "gem", noCopy: true);
            int taken = -1;
            RezExtras extras = new RezExtras { AfterAdd = _ => taken = World.DeRezObjects(viewer, new List<uint> { rezzer.LocalId }, UUID.Zero, DeRezAction.Take, UUID.Zero) };

            Rez(rezzer, item, out string reason, extras);

            Assert.That(reason, Is.EqualTo("success"));
            Assert.That(taken, Is.Zero, "a take in the middle would store the item and the rez would then take it out of the contents");
            Assert.That(rezzer.IsDeleted, Is.False);
            Assert.That(rezzer.IsBeingDerezzed, Is.False, "and the refused take left no claim behind");
        }

        // ---------------------------------------------------------------- DEREZ_TO_INVENTORY

        [Test]
        public void ATransferInTheMiddleOfADerezToInventoryIntoItsItemIsRefused()
        {
            UUID taker = Avatar();
            SceneObjectGroup holder = Thing(name: "holder");
            TaskInventoryItem item = ObjectItemIn(holder, "gem", noCopy: false);
            SceneObjectGroup rezzed = Thing(name: "gem");
            bool? transferred = null;
            World.DerezStageHook = (stage, group) => transferred = World.GiveObjectToAgent(holder, taker, true);   // the new asset is written, the item does not hold it yet

            Assert.That(World.ReplaceTaskObjectItemWithRezzed(holder.RootPart, item.ItemID, rezzed), Is.True);

            Assert.That(transferred, Is.False, "the stored holder would hold the item's old asset, and the object that went into the new one would be lost");
            Assert.That(holder.IsDeleted, Is.False);
            Assert.That(ObjectItems(taker), Is.Empty);
        }

        [Test]
        public void ADerezToInventoryIntoAnItemOfAnObjectTheTransferHasClaimedIsRefused()
        {
            UUID taker = Avatar();
            SceneObjectGroup holder = Thing(name: "holder");
            TaskInventoryItem item = ObjectItemIn(holder, "gem", noCopy: false);
            SceneObjectGroup rezzed = Thing(name: "gem");
            bool? replaced = null;
            World.GiftStageHook = (stage, group) =>
            {
                if (stage == "serialised")
                    replaced = World.ReplaceTaskObjectItemWithRezzed(holder.RootPart, item.ItemID, rezzed);
            };

            Assert.That(World.GiveObjectToAgent(holder, taker, true), Is.True);

            Assert.That(replaced, Is.False, "the stored holder holds the old asset in that item: the derez would lose the object it takes");
            Assert.That(rezzed.IsDeleted, Is.False);
        }

        // ---------------------------------------------------------------- the reviewer's smaller findings

        [Test]
        public void AnAttachmentIsNotHiddenOnItsWayToBeingRefused()
        {
            Avatar(who: Owner);
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing(objectPerms: NoCopy);
            MockClientAPI viewer = (MockClientAPI)World.GetScenePresence(Owner).ControllingClient;
            bool hiddenAtAnyPoint = false;
            World.GiftStageHook = (stage, group) =>
            {
                if (stage == "reads")
                    World.SceneGraph.AttachObject(viewer, group.LocalId, (uint)Halcyon.Scripting.Shared.ScriptBase.ScriptBaseClass.ATTACH_CHEST, true, false, AttachFlags.FromInWorld);
                else if (stage == "claimed" || stage == "serialised")
                    hiddenAtAnyPoint = true;   // "claimed" is the stage after the object was hidden ("begin" comes before anything is looked at)
            };

            bool ok = World.GiveObjectToAgent(giver, taker, true);

            Assert.That(giver.IsAttachment, Is.True, "the setup: the attach went through before the claim");
            Assert.That(ok, Is.False);
            Assert.That(hiddenAtAnyPoint, Is.False, "an object that may not be given is looked at before it is hidden, not after");
            Assert.That(giver.IsDeleted, Is.False);
            Assert.That(giver.IsBeingDerezzed, Is.False);
        }

        [Test]
        public void ACopyThatIsRefusedLeavesTheClaimOfAnotherTakerAlone()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            World.GiftStageHook = (stage, group) =>
            {
                if (stage == "reads")
                {
                    Assert.That(group.TryClaim(), Is.True, "the setup: a return has the object");
                    group.RootPart.OwnerMask &= ~(uint)PermissionMask.Copy;   // and the object is no longer copyable: the copy is refused
                }
            };

            bool ok = World.GiveObjectToAgent(giver, taker, false);

            Assert.That(ok, Is.False);
            Assert.That(giver.IsBeingDerezzed, Is.True, "a copy claimed nothing, so it gives nothing back: the return still holds the object");
        }

        [Test]
        public void AViewerNoticeThatFailsAfterTheItemWasStoredDoesNotPutTheObjectBack()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing(objectPerms: NoCopy);
            ((MockClientAPI)World.GetScenePresence(taker).ControllingClient).SendInventoryItemCreateUpdateFailure = new InvalidOperationException("the viewer went away");

            bool ok = World.GiveObjectToAgent(giver, taker, true);

            Assert.That(ObjectItems(taker), Has.Count.EqualTo(1), "the setup: the item is stored");
            Assert.That(ok, Is.True, "a viewer that could not be told sees the item at its next fetch");
            Assert.That(World.GetSceneObjectPart(giver.RootPart.LocalId), Is.Null, "and the object is gone from the world: it is not in the inventory and in the world too");
        }

        [Test]
        public void AViewerNoticeThatFailsAfterTheItemWasStoredDoesNotPutATakenObjectBack()
        {
            Avatar(who: Owner);
            SwitchTheDeleterOff();
            MockClientAPI viewer = (MockClientAPI)World.GetScenePresence(Owner).ControllingClient;
            viewer.SendInventoryItemCreateUpdateFailure = new InvalidOperationException("the viewer went away");
            SceneObjectGroup thing = Thing(name: "taken");

            int count = World.DeRezObjects(viewer, new List<uint> { thing.LocalId }, UUID.Zero, DeRezAction.Take, UUID.Zero);
            object deleter = typeof(Scene).GetField("m_asyncSceneObjectDeleter", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(World);
            deleter.GetType().GetMethod("InventoryDeQueueAndDelete").Invoke(deleter, null);

            Assert.That(count, Is.EqualTo(1), "the setup");
            Assert.That(ObjectItems(Owner).Count(i => i.Name == "taken"), Is.EqualTo(1), "the setup: the item is stored");
            Assert.That(World.GetSceneObjectPart(thing.RootPart.LocalId), Is.Null, "the object is not restored as well: it would be in the inventory and in the world");
        }
    }
}
