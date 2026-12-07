using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A take hides the object at once and stores it half a second later (<see cref="AsyncSceneObjectGroupDeleter"/>); its scripts keep running in between. The take claims the object when it hides it
    /// (<see cref="SceneObjectGroup.IsBeingDerezzed"/>), and what would change the object after that is refused: a no-copy object that was worn while it was taken was stored in the inventory twice, once
    /// as the worn item and once as the take, and the take then deleted the worn copy. The tests hold the take in that window by switching the deleter's timer off and running it by hand.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class TakeClaimsTheObjectTests
    {
        private Scene m_scene;
        private MockClientAPI m_client;
        private UUID m_owner;
        private object m_deleter;
        private RecordingDataStore m_store;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(0, 1000, 1000, null, null, null, (m_store = new RecordingDataStore()));   // a take backs the object up first
            m_owner = UUID.Random();
            m_client = new MockClientAPI { AgentId = m_owner, Scene = m_scene };

            // The deleter's timer stays off: the take is queued and the object hidden, and the test decides when the store runs.
            m_deleter = typeof(Scene).GetField("m_asyncSceneObjectDeleter", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(m_scene);
            m_deleter.GetType().GetField("Enabled").SetValue(m_deleter, false);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private SceneObjectGroup Group(string name)
        {
            SceneObjectPart root = new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f + 3 * m_scene.GetEntities().Count, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = name, OwnerID = m_owner, CreatorID = m_owner };
            SceneObjectGroup group = new SceneObjectGroup(root);
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        /// <summary>What a viewer's take does: the object is claimed, queued for the store and hidden.</summary>
        private int Take(SceneObjectGroup group)
        {
            return m_scene.DeRezObjects(m_client, new List<uint> { group.LocalId }, UUID.Zero, DeRezAction.Take, UUID.Zero);
        }

        /// <summary>Runs what the deleter's timer runs. Nothing here has an inventory to store into, so the take fails and puts the object back.</summary>
        private void RunTheDeleter()
        {
            MethodInfo run = m_deleter.GetType().GetMethod("InventoryDeQueueAndDelete");
            while ((bool)run.Invoke(m_deleter, null))
            {
            }
        }

        private void Attach(SceneObjectGroup group, AttachFlags flags)
        {
            m_scene.SceneGraph.AttachObject(m_client, group.LocalId, (uint)AttachmentPoint.Chest, true, true, flags);
        }

        [Test]
        public void ATakeHidesAndClaimsTheObject()
        {
            SceneObjectGroup group = Group("taken");

            Assert.That(Take(group), Is.EqualTo(1));

            Assert.That(group.IsDeleted, Is.True, "hidden from the viewers");
            Assert.That(group.IsBeingDerezzed, Is.True, "and claimed");
        }

        [Test]
        public void AnAttachAfterTheTakeHidTheObjectIsRefused()
        {
            SceneObjectGroup group = Group("taken");
            Take(group);

            Attach(group, AttachFlags.FromInWorld);

            Assert.That(group.IsAttachment, Is.False, "the object is not worn: it is on its way into the inventory");
            Assert.That(group.GetFromItemID(), Is.EqualTo(UUID.Zero), "no inventory item was made for the worn copy");
        }

        [Test]
        public void ATakeThatFailsLeavesTheObjectFreeToBeWornAgain()
        {
            SceneObjectGroup group = Group("taken");
            Take(group);
            RunTheDeleter();

            Assert.That(group.IsDeleted, Is.False, "put back: there is nowhere to store it");
            Assert.That(group.IsBeingDerezzed, Is.False);

            Attach(group, AttachFlags.FromInWorld);

            Assert.That(group.IsAttachment, Is.True);
            Assert.That(group.IsBeingDerezzed, Is.False, "wearing it leaves no claim behind");
        }

        [Test]
        public void AnObjectNobodyTakesIsWornAsBefore()
        {
            SceneObjectGroup group = Group("worn");

            Attach(group, AttachFlags.FromInWorld);

            Assert.That(group.IsAttachment, Is.True);
            Assert.That(group.AttachmentPoint, Is.EqualTo((byte)AttachmentPoint.Chest));
            Assert.That(group.IsBeingDerezzed, Is.False);
            Assert.That(group.IsDeleted, Is.False);
        }

        [Test]
        public void ASecondTakeOfTheSameObjectIsRefused()
        {
            SceneObjectGroup group = Group("taken");
            Assert.That(Take(group), Is.EqualTo(1));

            Assert.That(m_scene.DeRezObjects(m_client, new List<uint> { group.LocalId }, UUID.Zero, DeRezAction.Take, UUID.Zero), Is.EqualTo(0));
        }

        private static TaskInventoryItem Note(SceneObjectGroup holder, UUID owner, string name)
        {
            uint all = (uint)PermissionMask.All;
            return new TaskInventoryItem
            {
                ItemID = UUID.Random(), AssetID = UUID.Random(), Name = name, OwnerID = owner, CreatorID = owner, ParentID = holder.UUID, ParentPartID = holder.UUID,
                Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, BasePermissions = all, CurrentPermissions = all, NextPermissions = all, EveryonePermissions = 0,
            };
        }

        [Test]
        public void NothingCanBeAddedToATakenObjectsContents()
        {
            SceneObjectGroup group = Group("taken");
            Take(group);
            TaskInventoryItem item = Note(group, m_owner, "late");

            group.RootPart.Inventory.AddInventoryItem(item, false, true);

            Assert.That(group.RootPart.Inventory.GetInventoryItem(item.ItemID), Is.Null, "what is added now would not be in the stored copy");
        }

        [Test]
        public void NothingCanBeRemovedFromATakenObjectsContents()
        {
            SceneObjectGroup group = Group("taken");
            TaskInventoryItem item = Note(group, m_owner, "kept");
            group.RootPart.Inventory.AddInventoryItem(item, false, false);
            Take(group);

            int removed = group.RootPart.Inventory.RemoveInventoryItem(item.ItemID);

            Assert.That(removed, Is.EqualTo(-1), "refused, as for an item that is not there");
            Assert.That(group.RootPart.Inventory.GetInventoryItem(item.ItemID), Is.Not.Null);
        }

        [Test]
        public void ContentsOfAnObjectNobodyTakesChangeAsBefore()
        {
            SceneObjectGroup group = Group("plain");
            TaskInventoryItem item = Note(group, m_owner, "note");

            group.RootPart.Inventory.AddInventoryItem(item, false, true);
            Assert.That(group.RootPart.Inventory.GetInventoryItem(item.ItemID), Is.Not.Null);

            Assert.That(group.RootPart.Inventory.RemoveInventoryItem(item.ItemID), Is.EqualTo((int)InventoryType.Notecard));
            Assert.That(group.RootPart.Inventory.GetInventoryItem(item.ItemID), Is.Null);
        }

        [Test]
        public void AnObjectCannotBeLinkedIntoATakenOne()
        {
            SceneObjectGroup taken = Group("taken");
            SceneObjectGroup other = Group("other");
            Take(taken);

            m_scene.SceneGraph.LinkObjects(m_client, taken.RootPart.LocalId, new List<uint> { other.RootPart.LocalId });

            Assert.That(taken.PartCount, Is.EqualTo(1), "the stored copy would not hold it");
            Assert.That(other.IsDeleted, Is.False, "and it is not swallowed");
            Assert.That(m_scene.GetSceneObjectPart(other.RootPart.LocalId), Is.Not.Null);
        }

        [Test]
        public void ATakenObjectCannotBeLinkedIntoAnother()
        {
            SceneObjectGroup taken = Group("taken");
            SceneObjectGroup other = Group("other");
            Take(taken);

            m_scene.SceneGraph.LinkObjects(m_client, other.RootPart.LocalId, new List<uint> { taken.RootPart.LocalId });

            Assert.That(other.PartCount, Is.EqualTo(1));
        }

        [Test]
        public void APartCannotBeDelinkedFromATakenObject()
        {
            SceneObjectGroup taken = Group("taken");
            SceneObjectGroup other = Group("other");
            m_scene.SceneGraph.LinkObjects(m_client, taken.RootPart.LocalId, new List<uint> { other.RootPart.LocalId });
            SceneObjectPart child = taken.GetParts().Single(p => p != taken.RootPart);
            Assert.That(taken.PartCount, Is.EqualTo(2));
            Take(taken);

            m_scene.SceneGraph.DelinkObjects(m_client, new List<uint> { child.LocalId });

            Assert.That(taken.PartCount, Is.EqualTo(2), "a part delinked now would be in the stored copy and in the scene");
        }

        [Test]
        public void ObjectsNobodyTakesLinkAndDelinkAsBefore()
        {
            SceneObjectGroup first = Group("first");
            SceneObjectGroup second = Group("second");

            m_scene.SceneGraph.LinkObjects(m_client, first.RootPart.LocalId, new List<uint> { second.RootPart.LocalId });
            Assert.That(first.PartCount, Is.EqualTo(2));

            m_scene.SceneGraph.DelinkObjects(m_client, new List<uint> { first.GetParts().Single(p => p != first.RootPart).LocalId });
            Assert.That(first.PartCount, Is.EqualTo(1));
        }

        [Test]
        public void ATakenObjectDoesNotCrossIntoAnotherRegion()
        {
            SceneObjectGroup group = Group("taken");
            Take(group);

            bool crossed = m_scene.CrossPrimGroupIntoNewRegion(Util.RegionHandleFromLocation(1001, 1000), group, true, new Vector3(1f, 100f, 40f), false);

            Assert.That(crossed, Is.False);
            Assert.That(m_scene.GetSceneObjectPart(group.RootPart.LocalId), Is.Not.Null, "it is still in this region's scene for the store to find");
        }

        [Test]
        public void ATakeOfAnObjectThatIsCrossingARegionBorderIsRefusedAndOneAfterTheCrossingFailsIsNot()
        {
            SceneObjectGroup group = Group("crossing");
            Assert.That(group.StartTransit(), Is.True);

            Assert.That(Take(group), Is.EqualTo(0));
            Assert.That(group.IsDeleted, Is.False);
            Assert.That(group.IsBeingDerezzed, Is.False, "a refused take leaves no claim");

            group.EndTransit(false);
            Assert.That(Take(group), Is.EqualTo(1));
        }

        [Test]
        public void ATakeRefusedForOneOfSeveralObjectsLeavesNoClaimOnTheOthers()
        {
            SceneObjectGroup mine = Group("mine");

            int taken = m_scene.DeRezObjects(m_client, new List<uint> { mine.LocalId, 999999u }, UUID.Zero, DeRezAction.Take, UUID.Zero);   // the second is not in the scene

            Assert.That(taken, Is.EqualTo(0), "all or nothing");
            Assert.That(mine.IsBeingDerezzed, Is.False, "the claim on the first is given back");
            Assert.That(mine.IsDeleted, Is.False);
        }

        [Test]
        public void AClaimIsHeldByOneAtATimeAndNotWhileANoCopyItemIsMovingOut()
        {
            SceneObjectGroup group = Group("claimed");

            Assert.That(group.TryClaim(), Is.True);
            Assert.That(group.TryClaim(), Is.False);
            Assert.That(group.TryBeginNoCopyMoveOut(), Is.False, "nothing moves out of a claimed object");
            group.ReleaseClaim();

            Assert.That(group.TryBeginNoCopyMoveOut(), Is.True);
            Assert.That(group.NoCopyMovesInFlight, Is.EqualTo(1));
            Assert.That(group.TryClaim(), Is.False, "no claim while an item is moving out");
            group.EndNoCopyMoveOut();

            Assert.That(group.TryClaim(), Is.True);
        }
    }
}
