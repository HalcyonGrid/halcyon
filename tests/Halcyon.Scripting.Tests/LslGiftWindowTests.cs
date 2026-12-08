using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The window of a script's transfer of an object (brief 123 item B3, SECURITY; the review of the batch): between the script's first look at the object and the item being stored, the reads of the
    /// recipient's folders and the serialising are slow and the world goes on. A take hides the object and refuses everything that would move it, or its contents, elsewhere; a copy checks again, around the
    /// serialising, that what it copied was what it was allowed to copy. Each test acts inside the window through <c>Scene.GiftStageHook</c> and asserts that an object is never in two places and a no-copy
    /// or no-transfer item never goes where its permissions say it may not.
    /// </summary>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]   // each test has an owner of its own: the shared store keeps an avatar's folders for the life of the process
    public class LslGiftWindowTests : LslGivingFixture
    {
        [SetUp]
        public void WindowSetUp()
        {
            // the serialiser a running region uses: it is the one that asks the script engine to stop the scripts of an object that is taken
            ProviderRegistry.Instance.RegisterInterface<Halcyon.Region.Framework.Scenes.Serialization.ISerializationEngine>(new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine());
        }

        private MockClientAPI OwnersViewer()
        {
            return (MockClientAPI)World.GetScenePresence(Owner).ControllingClient;
        }

        private IEnumerable<InventoryItemBase> ObjectItems(UUID avatar)
        {
            return Store.ItemsIn(SystemFolder(avatar, FolderType.Object).ID);
        }

        private static bool Holds(SceneObjectGroup group, string name)
        {
            return group.RootPart.TaskInventory.Values.Any(i => i.Name == name);
        }

        private void Attach(SceneObjectGroup group)
        {
            World.SceneGraph.AttachObject(OwnersViewer(), group.LocalId, (uint)ScriptBaseClass.ATTACH_CHEST, true, false, AttachFlags.FromInWorld);
        }

        /// <summary>Another object of the same owner gives one of its items to the object, as <c>llGiveInventory</c> does.</summary>
        private void GiveInto(SceneObjectGroup target, string name, uint current)
        {
            SceneObjectGroup other = Thing(name: "intruder");
            Add(other, name, current: current, next: All);
            ApiFor(other.RootPart).llGiveInventory(target.RootPart.UUID.ToString(), name);
            Engine.SysReturns.Clear();
        }

        // ---------------------------------------------------------------- the take: the object is out of reach

        [Test]
        public void AnAttachDuringTheReadsOfATakeIsCaughtBeforeTheItemIsWritten()
        {
            Avatar(who: Owner);
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing(objectPerms: NoCopy);
            World.GiftStageHook = (stage, group) => { if (stage == "reads") Attach(group); };

            bool ok = World.GiveObjectToAgent(giver, taker, true);

            Assert.That(giver.IsAttachment, Is.True, "the setup: the owner's attach went through before the take claimed the object");
            Assert.That(ok, Is.False, "the object is an attachment now: the take does not go on");
            Assert.That(ObjectItems(taker), Is.Empty, "a no-copy object is not in two inventories");
            Assert.That(ObjectItems(Owner), Has.Count.EqualTo(1), "it is in its owner's, where the attach put it");
        }

        [Test]
        public void ATakenObjectCannotBeAttachedByItsOwner()
        {
            Avatar(who: Owner);
            SceneObjectGroup giver = Thing(objectPerms: NoCopy);
            Assert.That(giver.TryClaim(), Is.True);

            Attach(giver);

            Assert.That(giver.IsAttachment, Is.False, "an object being taken is not attached");
            Assert.That(ObjectItems(Owner), Is.Empty, "and no item is written for the attach");
            Assert.That(giver.IsBeingDerezzed, Is.True, "the claim is the taker's, not the attach's");
        }

        [Test]
        public void AnAttachDuringTheSerialisingOfATakeIsRefusedAndTheObjectIsInOnePlace()
        {
            Avatar(who: Owner);
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing(objectPerms: NoCopy);
            World.GiftStageHook = (stage, group) => { if (stage == "claimed" || stage == "serialised") Attach(group); };

            bool ok = World.GiveObjectToAgent(giver, taker, true);

            Assert.That(ok, Is.True);
            Assert.That(ObjectItems(taker), Has.Count.EqualTo(1));
            Assert.That(ObjectItems(Owner), Is.Empty, "the owner got no item from the attach");
            Assert.That(World.GetSceneObjectPart(giver.RootPart.LocalId), Is.Null, "and the object is gone from the world");
        }

        [Test]
        public void ADeletedObjectCannotBeAttached()
        {
            Avatar(who: Owner);
            SceneObjectGroup thing = Thing(objectPerms: NoCopy);
            thing.DeleteGroup(false);   // what the ordinary take does first: the group stays in the scene graph until its copy is stored

            Attach(thing);

            Assert.That(thing.IsAttachment, Is.False);
            Assert.That(ObjectItems(Owner), Is.Empty);
        }

        [Test]
        public void ATakenObjectIsHiddenFromTheWorldWhileItIsStored()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing(objectPerms: NoCopy);
            bool hidden = false;
            World.GiftStageHook = (stage, group) => { if (stage == "claimed") hidden = group.IsDeleted; };

            Assert.That(World.GiveObjectToAgent(giver, taker, true), Is.True);

            Assert.That(hidden, Is.True, "as the ordinary take hides an object before it stores it");
        }

        [Test]
        public void ACopyIsNotHiddenAndNotClaimed()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            bool hidden = true, claimed = true;
            World.GiftStageHook = (stage, group) => { if (stage == "serialised") { hidden = group.IsDeleted; claimed = group.IsBeingDerezzed; } };

            Assert.That(World.GiveObjectToAgent(giver, taker, false), Is.True);

            Assert.That(hidden, Is.False);
            Assert.That(claimed, Is.False, "an object being copied stays an object of the world");
        }

        [Test]
        public void ALinkDuringTheClaimIsRefused()
        {
            Avatar(who: Owner);
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing(objectPerms: NoCopy);
            SceneObjectGroup other = Thing(name: "other");
            World.GiftStageHook = (stage, group) =>
            {
                if (stage == "claimed")
                    World.SceneGraph.LinkObjects(OwnersViewer(), group.RootPart.LocalId, new List<uint> { other.RootPart.LocalId });
            };

            World.GiveObjectToAgent(giver, taker, true);

            Assert.That(giver.PartCount, Is.EqualTo(1), "nothing was linked into the object being taken");
            Assert.That(other.PartCount, Is.EqualTo(1));
            Assert.That(World.GetSceneObjectPart(other.RootPart.LocalId), Is.Not.Null, "and the other object was not swallowed");
        }

        [Test]
        public void ADelinkDuringTheClaimIsRefused()
        {
            Avatar(who: Owner);
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing(objectPerms: NoCopy);
            SceneObjectGroup child = Thing(name: "child");
            World.SceneGraph.LinkObjects(OwnersViewer(), giver.RootPart.LocalId, new List<uint> { child.RootPart.LocalId });
            Assert.That(giver.PartCount, Is.EqualTo(2), "the setup");
            giver.HasGroupChanged = false;   // the test scene's region store cannot save an object (a take saves one that changed, as the ordinary take does first)
            uint childId = giver.GetParts().Single(p => p != giver.RootPart).LocalId;
            World.GiftStageHook = (stage, group) =>
            {
                if (stage == "claimed")
                    World.SceneGraph.DelinkObjects(OwnersViewer(), new List<uint> { childId });
            };

            Assert.That(World.GiveObjectToAgent(giver, taker, true), Is.True);

            Assert.That(giver.PartCount, Is.EqualTo(2), "a prim of the object being taken was not unlinked into the world");
        }

        [Test]
        public void ACrossingDuringTheClaimIsRefused()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing(objectPerms: NoCopy);
            bool crossed = true;
            World.GiftStageHook = (stage, group) =>
            {
                if (stage == "claimed")
                    crossed = World.CrossPrimGroupIntoNewRegion(World.RegionInfo.RegionHandle + 256, group, true, new Vector3(1f, 100f, 40f), false);
            };

            Assert.That(World.GiveObjectToAgent(giver, taker, true), Is.True);

            Assert.That(crossed, Is.False, "an object being taken does not cross into another region");
        }

        [Test]
        public void AnItemRemovedFromTheObjectDuringTheClaimStays()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing(objectPerms: NoCopy);
            Add(giver, "card");
            bool stillThere = false;
            World.GiftStageHook = (stage, group) =>
            {
                if (stage == "claimed")
                {
                    ApiFor(group.RootPart).llRemoveInventory("card");
                    stillThere = Holds(group, "card");
                }
            };

            Assert.That(World.GiveObjectToAgent(giver, taker, true), Is.True);

            Assert.That(stillThere, Is.True, "the contents of the object being taken do not change under the take");
        }

        [Test]
        public void AnItemTheObjectGivesAwayDuringTheClaimIsNotMoved()
        {
            Avatar(who: Owner);
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing(objectPerms: NoCopy);
            Add(giver, "no-copy card", current: NoCopy);
            bool stillThere = false;
            World.GiftStageHook = (stage, group) =>
            {
                if (stage == "claimed")
                {
                    ApiFor(group.RootPart).llGiveInventory(Owner.ToString(), "no-copy card");
                    Engine.SysReturns.Clear();
                    stillThere = Holds(group, "no-copy card");
                }
            };

            Assert.That(World.GiveObjectToAgent(giver, taker, true), Is.True);

            Assert.That(stillThere, Is.True, "a no-copy item is not given away from an object that is being taken: it would be in the object and with the avatar");
            Assert.That(AllItems(Owner).Any(i => i.Name == "no-copy card"), Is.False);
        }

        [Test]
        public void AnItemGivenIntoTheObjectDuringTheClaimIsRefusedAndStaysWhereItWas()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing(objectPerms: NoCopy);
            SceneObjectGroup source = Thing(name: "source");
            Add(source, "no-transfer card", current: NoTransfer);
            bool arrived = true;
            World.GiftStageHook = (stage, group) =>
            {
                if (stage == "claimed")
                {
                    ApiFor(source.RootPart).llGiveInventory(group.RootPart.UUID.ToString(), "no-transfer card");
                    Engine.SysReturns.Clear();
                    arrived = Holds(group, "no-transfer card");
                }
            };

            Assert.That(World.GiveObjectToAgent(giver, taker, true), Is.True);

            Assert.That(arrived, Is.False, "nothing is put into an object that is being taken");
            Assert.That(Holds(source, "no-transfer card"), Is.True, "and the source kept its item: a refusal is not a loss");
        }

        [Test]
        public void ATaskItemCannotBeAddedToAPartOfAnObjectBeingTaken()
        {
            SceneObjectGroup giver = Thing();
            Assert.That(giver.TryClaim(), Is.True);

            Add(giver, "late card");

            Assert.That(Holds(giver, "late card"), Is.False);
        }

        // ---------------------------------------------------------------- the take and the copy: permissions are looked at again

        [Test]
        public void ANoTransferItemGivenIntoTheObjectDuringTheReadsStopsTheTake()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            World.GiftStageHook = (stage, group) => { if (stage == "reads") GiveInto(group, "no-transfer card", NoTransfer); };

            bool ok = World.GiveObjectToAgent(giver, taker, true);

            Assert.That(Holds(giver, "no-transfer card"), Is.True, "the setup: the item arrived before the claim");
            Assert.That(ok, Is.False, "the object can no longer be transferred");
            Assert.That(ObjectItems(taker), Is.Empty);
            Assert.That(World.GetSceneObjectPart(giver.RootPart.LocalId), Is.Not.Null, "and it stays where it is");
            Assert.That(giver.IsBeingDerezzed, Is.False, "free to be taken again");
        }

        [TestCase("reads", "no-copy")]
        [TestCase("reads", "no-transfer")]
        [TestCase("serialised", "no-copy")]
        [TestCase("serialised", "no-transfer")]
        public void AnItemGivenIntoTheObjectInTheWindowOfACopyStopsTheCopy(string stage, string kind)
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            World.GiftStageHook = (at, group) => { if (at == stage) GiveInto(group, "late card", kind == "no-copy" ? NoCopy : NoTransfer); };

            bool ok = World.GiveObjectToAgent(giver, taker, false);

            Assert.That(Holds(giver, "late card"), Is.True, "the setup: the item arrived in the window");
            Assert.That(ok, Is.False, "an object that now holds a " + kind + " item is not copied");
            Assert.That(ObjectItems(taker), Is.Empty, "and the recipient got no item");
            Assert.That(World.GetSceneObjectPart(giver.RootPart.LocalId), Is.Not.Null);
        }

        [Test]
        public void AnItemRemovedAndPutBackDuringTheSerialisingOfACopyStopsTheCopy()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            TaskInventoryItem card = Add(giver, "card");
            World.GiftStageHook = (stage, group) =>
            {
                if (stage == "serialised")
                {
                    // the contents changed and changed back: what was serialised may have been the middle state, so the copy is not trusted
                    group.RootPart.Inventory.RemoveInventoryItem(card.ItemID);
                    Add(group, "card");
                }
            };

            Assert.That(World.GiveObjectToAgent(giver, taker, false), Is.False);
            Assert.That(ObjectItems(taker), Is.Empty);
        }

        [Test]
        public void TheOwnerChangingDuringTheReadsStopsTheGift([Values(true, false)] bool take)
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            UUID newOwner = UUID.Random();
            World.GiftStageHook = (stage, group) => { if (stage == "reads") group.RootPart.OwnerID = newOwner; };

            Assert.That(World.GiveObjectToAgent(giver, taker, take), Is.False, "it is not the object the script's owner checked");
            Assert.That(ObjectItems(taker), Is.Empty);
            Assert.That(giver.IsBeingDerezzed, Is.False);
        }

        [Test]
        public void AnObjectAttachedAfterTheScriptCheckedItIsNotCopiedEither()
        {
            Avatar(who: Owner);
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            World.GiftStageHook = (stage, group) => { if (stage == "reads") Attach(group); };

            Assert.That(World.GiveObjectToAgent(giver, taker, false), Is.False);
            Assert.That(ObjectItems(taker), Is.Empty);
        }

        [Test]
        public void ACopyOfAnObjectThatDidNotChangeStillWorks()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");

            Assert.That(World.GiveObjectToAgent(giver, taker, false), Is.True);
            Assert.That(ObjectItems(taker), Has.Count.EqualTo(1));
            Assert.That(giver.IsDeleted, Is.False);
        }

        // ---------------------------------------------------------------- a take that is undone starts the scripts it stopped

        /// <summary>The script engine as the region sees it: a state snapshot for a derez stops the script, and the restart starts it.</summary>
        private sealed class StoppingEngine : Halcyon.Region.Framework.Interfaces.IScriptModule
        {
            public readonly HashSet<UUID> Stopped = new HashSet<UUID>();
            public readonly List<UUID> Restarted = new List<UUID>();

            public string ScriptEngineName { get { return "stopping"; } }
            public string Name { get { return "StoppingEngine"; } }
            public Type ReplaceableInterface { get { return null; } }
            public string GetAssemblyName(UUID itemID) { throw new NotImplementedException(); }
            public string GetXMLState(UUID itemID, Halcyon.Region.Framework.Interfaces.StopScriptReason reason)
            {
                if (reason == Halcyon.Region.Framework.Interfaces.StopScriptReason.Derez)
                    Stopped.Add(itemID);
                return Convert.ToBase64String(new byte[] { 1, 2, 3 });
            }
            public Halcyon.Region.Framework.ScriptRuntimeInformation GetScriptInformation(UUID itemId) { throw new NotImplementedException(); }
            public IDictionary<UUID, bool> GetScriptsRunning(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
            public IDictionary<UUID, bool> GetScriptsEnabled(IEnumerable<UUID> itemIds) { return null; }
            public bool PostScriptEvent(UUID itemID, string name, object[] args) { return true; }
            public bool PostForwardedScriptEvent(UUID itemID, byte[] serializedEvent) { return true; }
            public bool PostObjectEvent(uint localId, string name, object[] args) { return true; }
            public void DisableScriptTraces() { }
            public byte[] GetBinaryStateSnapshot(UUID itemId, Halcyon.Region.Framework.Interfaces.StopScriptReason reason)
            {
                if (reason == Halcyon.Region.Framework.Interfaces.StopScriptReason.Derez)
                    Stopped.Add(itemId);
                return new byte[] { 1, 2, 3 };
            }
            public Dictionary<UUID, byte[]> GetBytecodeForAssets(IEnumerable<UUID> assetIds) { return new Dictionary<UUID, byte[]>(); }
            public void ResumeAfterDerezStop(IEnumerable<UUID> itemIds)
            {
                foreach (UUID id in itemIds)
                {
                    Restarted.Add(id);
                    Stopped.Remove(id);
                }
            }
            public void Initialize(Halcyon.Configuration.IConfigSource source) { }
            public void AddRegion(Scene scene) { }
            public void RegionLoaded(Scene scene) { }
            public void RemoveRegion(Scene scene) { }
            public void PostInitialize() { }
            public void Close() { }
        }

        [Test]
        public void ATakeThatCouldNotBeStoredStartsTheScriptsItStoppedAndAnswersNoTarget()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            ScriptIn(giver.RootPart, Owner, 0);
            TaskInventoryItem script = giver.RootPart.TaskInventory.Values.Single(i => i.InvType == (int)InventoryType.LSL);
            StoppingEngine engine = new StoppingEngine();
            World.RegisterModuleInterface<Halcyon.Region.Framework.Interfaces.IScriptModule>(engine);
            Store.FailWrites = true;

            bool ok = World.GiveObjectToAgent(giver, taker, true);

            Store.FailWrites = false;
            Assert.That(ok, Is.False);
            Assert.That(engine.Restarted, Is.EqualTo(new[] { script.ItemID }), "the script the take stopped runs again");
            Assert.That(engine.Stopped, Is.Empty);
            Assert.That(giver.IsDeleted, Is.False);
            Assert.That(giver.IsBeingDerezzed, Is.False);
        }

        [Test]
        public void ATakeThatWasStoredLeavesTheScriptsStoppedAndNothingIsRestarted()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            ScriptIn(giver.RootPart, Owner, 0);
            StoppingEngine engine = new StoppingEngine();
            World.RegisterModuleInterface<Halcyon.Region.Framework.Interfaces.IScriptModule>(engine);

            Assert.That(World.GiveObjectToAgent(giver, taker, true), Is.True);

            Assert.That(engine.Restarted, Is.Empty, "the object is gone: there is nothing to run");
            Assert.That(engine.Stopped, Has.Count.EqualTo(1));
        }

        [Test]
        public void ACopyStopsNoScriptAndRestartsNone()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            ScriptIn(giver.RootPart, Owner, 0);
            StoppingEngine engine = new StoppingEngine();
            World.RegisterModuleInterface<Halcyon.Region.Framework.Interfaces.IScriptModule>(engine);

            Assert.That(World.GiveObjectToAgent(giver, taker, false), Is.True);

            Assert.That(engine.Stopped, Is.Empty);
            Assert.That(engine.Restarted, Is.Empty);
        }
    }
}
