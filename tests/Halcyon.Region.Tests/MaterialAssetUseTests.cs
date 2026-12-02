using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Materials;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Which material assets an agent may name (handoff brief 17 stage d, ADR 0042 point 5): each rule allows what it should and nothing else, the asset must be a stored, checked material, an id is read
    /// once a request, and the race of the item that is still arriving in the object is waited out once, for two seconds at most, in all. The rule is Halcyon's own, written with lambdas for the
    /// things it asks (the inventory, the library, the asset store); the same rule wired to the real ones is tested in <see cref="MaterialAssetWiringTests"/>.
    /// </summary>
    [TestFixture]
    public class MaterialAssetUseTests
    {
        private const int MaterialInvType = 26;
        private const uint Full = (uint)(PermissionMask.Copy | PermissionMask.Modify | PermissionMask.Transfer);

        private Scene m_scene;
        private readonly UUID m_agent = UUID.Random();
        private readonly UUID m_other = UUID.Random();

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9371, 1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private SceneObjectGroup Rez(int children = 0)
        {
            SceneObjectPart root = new SceneObjectPart(m_agent, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "root" };
            SceneObjectGroup group = new SceneObjectGroup(root);
            for (int i = 0; i < children; i++)
                group.AddPart(new SceneObjectPart(m_agent, PrimitiveBaseShape.CreateBox(), new Vector3(11, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "child" + i });
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private static TaskInventoryItem Item(UUID asset, int type = (int)AssetType.Material, int invType = MaterialInvType)
        {
            return new TaskInventoryItem { ItemID = UUID.Random(), Name = "item", Type = type, InvType = invType, AssetID = asset, BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All };
        }

        private static InventoryItemBase AgentItem(UUID owner, uint current, int assetType = (int)AssetType.Material, int invType = MaterialInvType)
        {
            return new InventoryItemBase(UUID.Random(), owner) { AssetType = assetType, InvType = invType, AssetID = UUID.Random(), CurrentPermissions = current, CreatorId = owner.ToString() };
        }

        /// <summary>A rule whose three questions all answer no, unless told otherwise.</summary>
        private static MaterialAssetUse Rule(Func<ISet<UUID>> agent = null, Func<ISet<UUID>> library = null, Func<UUID, bool> stored = null, int grace = 0, Func<bool> mayReadInventory = null)
        {
            return new MaterialAssetUse(agent ?? Nobody, library ?? Nobody, stored ?? (_ => true), grace, mayReadInventory: mayReadInventory);
        }

        private static ISet<UUID> Nobody() { return new HashSet<UUID>(); }

        private static ISet<UUID> Set(params UUID[] ids) { return new HashSet<UUID>(ids); }

        // ---- rule 1: the null id and the blank material

        [Test]
        public void TheNullIdRemovesAMaterialAndNeedsNoAssetAndNoRight()
        {
            bool read = false;
            MaterialAssetUse rule = Rule(stored: _ => { read = true; return false; });

            Assert.That(rule.MayName(Rez(), UUID.Zero), Is.True);
            Assert.That(read, Is.False, "there is no asset to read");
        }

        [Test]
        public void TheBlankMaterialMayBeNamedByAnyoneOnAnyObjectWhenItIsStored()
        {
            Assert.That(Rule().MayName(Rez(), GltfMaterialDocument.BlankAssetId), Is.True);
        }

        [Test]
        public void TheBlankMaterialIsStillRefusedWhenTheStoreDoesNotHoldIt()
        {
            Assert.That(Rule(stored: _ => false).MayName(Rez(), GltfMaterialDocument.BlankAssetId), Is.False, "a grid that has not loaded its default assets has no blank material to apply");
        }

        // ---- rule 2: a face of the same linkset

        [Test]
        public void AnAssetAFaceOfTheSameLinksetAlreadyHasMayBeNamed()
        {
            SceneObjectGroup group = Rez(children: 2);
            UUID asset = UUID.Random();
            group.GetParts().First(p => p != group.RootPart).Shape.SetGltfMaterial(3, asset);

            Assert.That(Rule().MayName(group, asset), Is.True, "on a child prim: copying a face to a face");
        }

        [Test]
        public void AnAssetOnlyAFaceOfAnotherLinksetHasIsRefused()
        {
            SceneObjectGroup mine = Rez();
            SceneObjectGroup theirs = Rez();
            UUID asset = UUID.Random();
            theirs.RootPart.Shape.SetGltfMaterial(0, asset);

            Assert.That(Rule().MayName(mine, asset), Is.False, "an id seen in another object is not a right");
            Assert.That(Rule().MayName(theirs, asset), Is.True);
        }

        // ---- rule 3: a material item in the contents of a prim of the linkset

        [Test]
        public void AnAssetAMaterialItemInAnyPrimOfTheLinksetNamesMayBeNamed()
        {
            SceneObjectGroup group = Rez(children: 2);
            UUID asset = UUID.Random();
            group.GetParts().First(p => p != group.RootPart).Inventory.AddInventoryItem(Item(asset), false, false);

            Assert.That(Rule().MayName(group, asset), Is.True);
        }

        [Test]
        public void AnItemInAnotherObjectsContentsGivesNoRight()
        {
            SceneObjectGroup mine = Rez();
            SceneObjectGroup theirs = Rez();
            UUID asset = UUID.Random();
            theirs.RootPart.Inventory.AddInventoryItem(Item(asset), false, false);

            Assert.That(Rule().MayName(mine, asset), Is.False);
        }

        [TestCase((int)AssetType.Texture, (int)InventoryType.Texture, TestName = "ATextureItemInTheContentsGivesNoRight")]
        [TestCase((int)AssetType.Material, 57, TestName = "AnItemOfAssetType57ButInventoryType57IsNotAMaterialItem")]
        [TestCase((int)AssetType.Notecard, (int)InventoryType.Notecard, TestName = "ANotecardItemWhoseAssetIdIsTheSameGivesNoRight")]
        public void OnlyAMaterialItemInTheContentsCounts(int assetType, int invType)
        {
            SceneObjectGroup group = Rez();
            UUID asset = UUID.Random();
            group.RootPart.Inventory.AddInventoryItem(Item(asset, assetType, invType), false, false);

            Assert.That(Rule().MayName(group, asset), Is.False);
        }

        // ---- rule 4: the agent's own inventory, and the library

        [Test]
        public void AnItemOfTheAgentsOwnWithCopyModifyAndTransferLetsItsAssetBeNamed()
        {
            UUID asset = UUID.Random();

            Assert.That(Rule(agent: () => Set(asset)).MayName(Rez(), asset), Is.True);
            Assert.That(Rule().MayName(Rez(), asset), Is.False);
        }

        [Test]
        public void ALibraryItemLetsItsAssetBeNamed()
        {
            UUID asset = UUID.Random();

            Assert.That(Rule(library: () => Set(asset)).MayName(Rez(), asset), Is.True);
        }

        [Test]
        public void TheInventoryIsNotAskedWhenAnEarlierRuleHolds()
        {
            SceneObjectGroup group = Rez();
            UUID asset = UUID.Random();
            group.RootPart.Shape.SetGltfMaterial(1, asset);
            int asked = 0;

            Assert.That(Rule(agent: () => { asked++; return Nobody(); }, library: () => { asked++; return Nobody(); }).MayName(group, asset), Is.True);
            Assert.That(asked, Is.EqualTo(0), "a storage read only when the cheap rules do not settle it");
        }

        [Test]
        public void ThePermissionsOfAnAgentItemAreCopyModifyAndTransferAllThree()
        {
            Assert.That(MaterialAssetUse.AgentItemMayBeUsed(AgentItem(m_agent, Full), m_agent), Is.True);
            Assert.That(MaterialAssetUse.AgentItemMayBeUsed(AgentItem(m_agent, (uint)PermissionMask.All), m_agent), Is.True, "with the move right too");
            Assert.That(MaterialAssetUse.AgentItemMayBeUsed(AgentItem(m_agent, (uint)(PermissionMask.Copy | PermissionMask.Transfer)), m_agent), Is.False, "no modify: it must go into the object first");
            Assert.That(MaterialAssetUse.AgentItemMayBeUsed(AgentItem(m_agent, (uint)(PermissionMask.Copy | PermissionMask.Modify)), m_agent), Is.False, "no transfer");
            Assert.That(MaterialAssetUse.AgentItemMayBeUsed(AgentItem(m_agent, (uint)(PermissionMask.Modify | PermissionMask.Transfer)), m_agent), Is.False, "no copy");
            Assert.That(MaterialAssetUse.AgentItemMayBeUsed(AgentItem(m_agent, 0), m_agent), Is.False);
        }

        [Test]
        public void AnAgentItemMustBeTheAgentsOwnAndAMaterialItem()
        {
            Assert.That(MaterialAssetUse.AgentItemMayBeUsed(AgentItem(m_other, Full), m_agent), Is.False, "another resident's item");
            Assert.That(MaterialAssetUse.AgentItemMayBeUsed(null, m_agent), Is.False);
            Assert.That(MaterialAssetUse.AgentItemMayBeUsed(AgentItem(m_agent, Full, (int)AssetType.Texture, (int)InventoryType.Texture), m_agent), Is.False);
            Assert.That(MaterialAssetUse.AgentItemMayBeUsed(AgentItem(m_agent, Full, (int)AssetType.Material, 57), m_agent), Is.False, "inventory type 57 is not a material item");
            Assert.That(MaterialAssetUse.AgentItemMayBeUsed(AgentItem(m_agent, Full, (int)AssetType.Settings, (int)InventoryType.Settings), m_agent), Is.False);
        }

        [Test]
        public void ALibraryItemIsOneOwnedByTheLibraryOwnerThatIsAMaterialItemWhateverItsPermissions()
        {
            Assert.That(MaterialAssetUse.LibraryItemMayBeUsed(AgentItem(LibraryRootFolder.OwnerId, 0)), Is.True, "the library owner's: no permissions needed (the viewer's own from_library rule)");
            Assert.That(MaterialAssetUse.LibraryItemMayBeUsed(AgentItem(LibraryRootFolder.LegacyOwnerId, Full)), Is.True, "stored rows may still carry the old library owner (ADR inventory/0005)");
            Assert.That(MaterialAssetUse.LibraryItemMayBeUsed(AgentItem(m_other, Full)), Is.False, "an item of someone else's is not the library");
            Assert.That(MaterialAssetUse.LibraryItemMayBeUsed(AgentItem(LibraryRootFolder.OwnerId, Full, (int)AssetType.Texture, (int)InventoryType.Texture)), Is.False);
            Assert.That(MaterialAssetUse.LibraryItemMayBeUsed(AgentItem(LibraryRootFolder.OwnerId, Full, (int)AssetType.Material, 57)), Is.False);
            Assert.That(MaterialAssetUse.LibraryItemMayBeUsed(null), Is.False);
        }

        // ---- the asset must be a stored, checked material

        [Test]
        public void AnAssetThatIsNotAStoredCheckedMaterialIsRefusedWhateverRuleAllowsIt()
        {
            SceneObjectGroup group = Rez();
            UUID asset = UUID.Random();
            group.RootPart.Shape.SetGltfMaterial(0, asset);

            Assert.That(Rule(stored: _ => false).MayName(group, asset), Is.False, "a face names it, but it is not a stored material (an older face, a store that lost it, another type, a document that fails the checker)");
        }

        [Test]
        public void AnAssetThatIsNotStoredIsRefusedAtOnceAndDoesNotCostAWait()
        {
            MaterialAssetUse rule = new MaterialAssetUse(Nobody, Nobody, _ => false, graceMilliseconds: 1500);
            Stopwatch clock = Stopwatch.StartNew();

            Assert.That(rule.MayName(Rez(), UUID.Random()), Is.False);
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(500), "nothing the item could be naming: no wait for it");
        }

        [Test]
        public void EachDistinctIdIsReadOnceNoMatterHowManyEntriesNameIt()
        {
            SceneObjectGroup group = Rez();
            UUID one = UUID.Random(), two = UUID.Random();
            group.RootPart.Shape.SetGltfMaterial(0, one);
            group.RootPart.Shape.SetGltfMaterial(1, two);
            int reads = 0;
            MaterialAssetUse rule = Rule(stored: _ => { reads++; return true; });

            for (int i = 0; i < 5; i++)
                Assert.That(rule.MayName(group, one), Is.True);
            Assert.That(reads, Is.EqualTo(1));
            Assert.That(rule.MayName(group, two), Is.True);
            Assert.That(rule.MayName(group, two), Is.True);
            Assert.That(reads, Is.EqualTo(2), "one read for each distinct id");

            Assert.That(Rule(stored: _ => { reads++; return true; }).MayName(group, one), Is.True);
            Assert.That(reads, Is.EqualTo(3), "and a second request reads again: nothing is cached past a request (rule 7)");
        }

        [Test]
        public void TheInventoryIsAskedOnceForAnIdWhateverTheNumberOfEntries()
        {
            UUID asset = UUID.Random();
            int asked = 0;
            MaterialAssetUse rule = Rule(agent: () => { asked++; return Set(asset); });
            SceneObjectGroup group = Rez();

            for (int i = 0; i < 4; i++)
                Assert.That(rule.MayName(group, asset), Is.True);

            Assert.That(asked, Is.EqualTo(1));
        }

        // ---- the race: the item the viewer moved into the object may not have arrived

        [Test]
        public async Task AnItemThatArrivesInTheContentsHalfASecondAfterTheRequestIsAccepted()
        {
            SceneObjectGroup group = Rez();
            UUID asset = UUID.Random();
            Task arrival = Task.Run(async () => { await Task.Delay(500); group.RootPart.Inventory.AddInventoryItem(Item(asset), false, false); });
            MaterialAssetUse rule = new MaterialAssetUse(Nobody, Nobody, _ => true);
            Stopwatch clock = Stopwatch.StartNew();

            bool allowed = rule.MayName(group, asset);

            Assert.That(allowed, Is.True);
            Assert.That(clock.ElapsedMilliseconds, Is.InRange(400, 1500), "it waited for the item and no longer");
            await arrival;
        }

        [Test]
        public void AnItemThatNeverArrivesIsRefusedWithinAboutTwoSeconds()
        {
            MaterialAssetUse rule = new MaterialAssetUse(Nobody, Nobody, _ => true);
            Stopwatch clock = Stopwatch.StartNew();

            Assert.That(rule.MayName(Rez(), UUID.Random()), Is.False);

            Assert.That(clock.ElapsedMilliseconds, Is.InRange(1800, 3000));
        }

        [Test]
        public void TwoEntriesThatWaitCostOneWait()
        {
            SceneObjectGroup group = Rez();
            MaterialAssetUse rule = new MaterialAssetUse(Nobody, Nobody, _ => true);
            Stopwatch clock = Stopwatch.StartNew();

            Assert.That(rule.MayName(group, UUID.Random()), Is.False);
            Assert.That(rule.MayName(group, UUID.Random()), Is.False);
            Assert.That(rule.MayName(group, UUID.Random()), Is.False);

            Assert.That(clock.ElapsedMilliseconds, Is.InRange(1800, 3000), "two seconds in all for the request, not two for each entry");
        }

        // ---- the inventory is read once a request, and only for an id that is a stored material (brief 17 review, finding 3)

        [Test]
        public void ARequestOf255DistinctUnnamedIdsReadsTheInventoryOnceAndTheLibraryOnce()
        {
            SceneObjectGroup group = Rez();
            int agentReads = 0, libraryReads = 0;
            MaterialAssetUse rule = Rule(agent: () => { agentReads++; return Nobody(); }, library: () => { libraryReads++; return Nobody(); });

            for (int i = 0; i < 255; i++)
                Assert.That(rule.MayName(group, UUID.Random()), Is.False);

            Assert.That((agentReads, libraryReads), Is.EqualTo((1, 1)), "one read of the agent's inventory and one walk of the library, whatever the number of ids");
        }

        [Test]
        public void AnIdThatIsNotAStoredMaterialCostsNoInventoryRead()
        {
            int reads = 0;
            MaterialAssetUse rule = Rule(agent: () => { reads++; return Nobody(); }, library: () => { reads++; return Nobody(); }, stored: _ => false);

            for (int i = 0; i < 20; i++)
                Assert.That(rule.MayName(Rez(), UUID.Random()), Is.False);

            Assert.That(reads, Is.EqualTo(0), "asked after the asset read: an id that is nothing costs one asset read and no inventory read");
        }

        [Test]
        public void ARequestThatMayNotReadTheInventoryHasNoRuleFourAndEverythingElseStays()
        {
            SceneObjectGroup group = Rez();
            UUID own = UUID.Random(), onAFace = UUID.Random();
            group.RootPart.Shape.SetGltfMaterial(0, onAFace);
            int agentReads = 0, asked = 0;
            MaterialAssetUse rule = Rule(agent: () => { agentReads++; return Set(own); }, library: () => Set(own), mayReadInventory: () => { asked++; return false; });

            Assert.That(rule.MayName(group, own), Is.False, "the agent's own item no longer lets it name the asset");
            Assert.That(rule.MayName(group, UUID.Random()), Is.False);
            Assert.That(rule.MayName(group, onAFace), Is.True, "a face of the linkset still does");
            Assert.That(rule.MayName(group, UUID.Zero), Is.True);
            Assert.That(rule.MayName(group, GltfMaterialDocument.BlankAssetId), Is.True);
            Assert.That(agentReads, Is.EqualTo(0), "the inventory was not read");
            Assert.That(asked, Is.EqualTo(1), "and the gate was asked once for the request");
        }

        [Test]
        public void ARequestThatMayReadTheInventoryAsksTheGateOnceAndReadsOnce()
        {
            UUID own = UUID.Random();
            int agentReads = 0, asked = 0;
            MaterialAssetUse rule = Rule(agent: () => { agentReads++; return Set(own); }, mayReadInventory: () => { asked++; return true; });

            Assert.That(rule.MayName(Rez(), own), Is.True);
            Assert.That(rule.MayName(Rez(), UUID.Random()), Is.False);
            Assert.That(rule.MayName(Rez(), own), Is.True);

            Assert.That((asked, agentReads), Is.EqualTo((1, 1)));
        }

        // ---- the wait gate (brief 17 review, finding 2): the wait holds the HTTP thread, so a request waits only when the gate lets it, and leaves the gate however the wait ends

        /// <summary>A rule with a wait gate whose enter and leave are counted; an asset nothing names (so a request that waits) is stored.</summary>
        private static MaterialAssetUse Gated(Func<bool> enter, Action leave, int grace = 1500)
        {
            return new MaterialAssetUse(Nobody, Nobody, _ => true, graceMilliseconds: grace, enterWait: enter, leaveWait: leave);
        }

        [Test]
        public void ARequestThatTheGateRefusesIsRefusedAtOnceAndDoesNotWait()
        {
            int entered = 0, left = 0;
            MaterialAssetUse rule = Gated(() => { entered++; return false; }, () => left++);
            Stopwatch clock = Stopwatch.StartNew();

            Assert.That(rule.MayName(Rez(), UUID.Random()), Is.False);
            Assert.That(rule.MayName(Rez(), UUID.Random()), Is.False);

            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(300), "refused as if the item never came, not after the grace");
            Assert.That(left, Is.EqualTo(0), "a wait that was never entered is never left");
        }

        [Test]
        public void ARequestThatHoldsTheGateLeavesItWhenTheItemArrives()
        {
            SceneObjectGroup group = Rez();
            UUID asset = UUID.Random();
            int entered = 0, left = 0;
            Task arrival = Task.Run(async () => { await Task.Delay(300); group.RootPart.Inventory.AddInventoryItem(Item(asset), false, false); });

            Assert.That(Gated(() => { entered++; return true; }, () => left++).MayName(group, asset), Is.True);

            Assert.That((entered, left), Is.EqualTo((1, 1)));
            arrival.Wait();
        }

        [Test]
        public void ARequestThatHoldsTheGateLeavesItWhenTheTimeRunsOut()
        {
            int entered = 0, left = 0;

            Assert.That(Gated(() => { entered++; return true; }, () => left++, grace: 300).MayName(Rez(), UUID.Random()), Is.False);

            Assert.That((entered, left), Is.EqualTo((1, 1)));
        }

        [Test]
        public void ARequestThatHoldsTheGateLeavesItWhenTheWaitIsCutShortByAnException()
        {
            int entered = 0, left = 0;
            SceneObjectGroup group = Rez();
            MaterialAssetUse rule = Gated(() => { entered++; return true; }, () => left++, grace: 5000);
            Exception thrown = null;
            Thread waiter = new Thread(() =>
            {
                try { rule.MayName(group, UUID.Random()); }
                catch (Exception e) { thrown = e; }
            });
            waiter.Start();
            Assert.That(SpinWait.SpinUntil(() => Volatile.Read(ref entered) > 0, 5000), Is.True, "the request began to wait");

            waiter.Interrupt();   // a sleeping thread that is interrupted throws from the sleep, in the middle of the wait
            waiter.Join();

            Assert.That(thrown, Is.InstanceOf<ThreadInterruptedException>());
            Assert.That((entered, left), Is.EqualTo((1, 1)), "left in a finally");
        }

        [Test]
        public void ARuleWithNoGateWaitsAsItAlwaysDid()
        {
            Stopwatch clock = Stopwatch.StartNew();

            Assert.That(new MaterialAssetUse(Nobody, Nobody, _ => true, graceMilliseconds: 300).MayName(Rez(), UUID.Random()), Is.False);

            Assert.That(clock.ElapsedMilliseconds, Is.GreaterThanOrEqualTo(250));
        }

        // ---- stage 17f: the script's rule (rules 1 to 3 only: the null id, the blank material, what the linkset holds; never the agent's inventory, the library or a wait)

        [Test]
        public void ThePartOfTheRuleAScriptGetsNamesTheNullIdTheBlankMaterialAndWhatTheLinksetHoldsAndNothingElse()
        {
            SceneObjectGroup group = Rez(children: 1);
            SceneObjectPart child = group.GetParts().First(p => p != group.RootPart);
            UUID onAFace = UUID.Random();
            UUID inContents = UUID.Random();
            UUID agentsOwn = UUID.Random();
            child.Shape.SetGltfMaterial(2, onAFace);
            group.RootPart.Inventory.AddInventoryItem(Item(inContents), false, false);
            MaterialAssetUse rule = Rule(agent: () => Set(agentsOwn), library: () => Set(agentsOwn));

            Assert.That(rule.MayNameHeld(group, UUID.Zero), Is.True);
            Assert.That(rule.MayNameHeld(group, GltfMaterialDocument.BlankAssetId), Is.True);
            Assert.That(rule.MayNameHeld(group, onAFace), Is.True, "a face of the linkset, on a child");
            Assert.That(rule.MayNameHeld(group, inContents), Is.True, "a material item in the contents of a prim of the linkset");
            Assert.That(rule.MayNameHeld(group, agentsOwn), Is.False, "the agent's own inventory and the library are not a script's to name");
            Assert.That(rule.MayNameHeld(group, UUID.Random()), Is.False);
        }

        [Test]
        public void TheScriptsRuleNeverReadsAnAssetItHasNoRightToNorWaitsForOne()
        {
            SceneObjectGroup group = Rez();
            UUID held = UUID.Random();
            UUID notHeld = UUID.Random();
            group.RootPart.Shape.SetGltfMaterial(0, held);
            System.Collections.Generic.List<UUID> read = new System.Collections.Generic.List<UUID>();
            MaterialAssetUse rule = new MaterialAssetUse(Nobody, Nobody, id => { read.Add(id); return true; });
            Stopwatch clock = Stopwatch.StartNew();

            Assert.That(rule.MayNameHeld(group, notHeld), Is.False);
            Assert.That(rule.MayNameHeld(group, held), Is.True);
            Assert.That(rule.MayNameHeld(group, held), Is.True);

            Assert.That(read, Is.EqualTo(new[] { held }), "an asset nothing names is never read from the store (a script could otherwise make the region fetch any id), and one that is named is read once");
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(300), "no wait for an item that may be arriving: a script's item is in its object already");
        }

        [Test]
        public void TheScriptsRuleStillRefusesAHeldAssetThatIsNotAStoredCheckedMaterialAndTheNullIdReadsNothing()
        {
            SceneObjectGroup group = Rez();
            UUID held = UUID.Random();
            group.RootPart.Shape.SetGltfMaterial(0, held);
            bool readForNull = false;

            Assert.That(Rule(stored: _ => false).MayNameHeld(group, held), Is.False);
            Assert.That(Rule(stored: _ => false).MayNameHeld(group, GltfMaterialDocument.BlankAssetId), Is.False);
            Assert.That(Rule(stored: _ => { readForNull = true; return false; }).MayNameHeld(group, UUID.Zero), Is.True);
            Assert.That(readForNull, Is.False);
        }

        [Test]
        public void ARuleThatHoldsNeverWaits()
        {
            SceneObjectGroup group = Rez();
            UUID asset = UUID.Random();
            group.RootPart.Shape.SetGltfMaterial(0, asset);
            MaterialAssetUse rule = new MaterialAssetUse(Nobody, Nobody, _ => true);
            Stopwatch clock = Stopwatch.StartNew();

            Assert.That(rule.MayName(group, asset), Is.True);
            Assert.That(rule.MayName(group, GltfMaterialDocument.BlankAssetId), Is.True);
            Assert.That(rule.MayName(group, UUID.Zero), Is.True);

            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(300));
        }
    }
}
