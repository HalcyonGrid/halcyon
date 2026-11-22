using System;
using System.Collections.Generic;
using System.Diagnostics;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Materials;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Terrain
{
    /// <summary>
    /// Which material assets a terrain slot may name (handoff brief 61 stage T2, ADR 0043 point 4, <see cref="MaterialAssetUse.MayNameOnLand"/>): the blank material; what the region's set already
    /// has; a material item of the caller's own with <b>copy</b> (modify and transfer are not required: the owner's decision, question 3) or a library item; and the asset must be stored, type 57 and
    /// pass the checker. No wait, no gate, no contents rule. The rule is written with lambdas for what it asks, as <c>MaterialAssetUseTests</c> does.
    /// </summary>
    [TestFixture]
    public class MaterialAssetUseLandTests
    {
        private const int MaterialInvType = 26;
        private static readonly UUID Agent = UUID.Random();

        private static InventoryItemBase AgentItem(UUID owner, uint current, int assetType = (int)AssetType.Material, int invType = MaterialInvType)
        {
            return new InventoryItemBase(UUID.Random(), owner) { AssetType = assetType, InvType = invType, AssetID = UUID.Random(), CurrentPermissions = current, CreatorId = owner.ToString() };
        }

        private static ISet<UUID> Set(params UUID[] ids) { return new HashSet<UUID>(ids); }

        private static readonly IReadOnlyCollection<UUID> NoneHeld = new UUID[0];

        private sealed class Reads
        {
            public int Stored, Inventory, Library;
        }

        private static MaterialAssetUse Rule(Reads reads, ISet<UUID> agent = null, ISet<UUID> library = null, Func<UUID, bool> stored = null, Func<bool> mayReadInventory = null)
        {
            return new MaterialAssetUse(
                () => { reads.Inventory++; return agent ?? Set(); },
                () => { reads.Library++; return library ?? Set(); },
                id => { reads.Stored++; return stored == null || stored(id); },
                0,
                mayReadInventory: mayReadInventory);
        }

        // ---- the items that may be used

        [Test]
        public void AnOwnMaterialItemWithCopyMayBeUsedWhateverElseItLacks()
        {
            const uint copyOnly = (uint)PermissionMask.Copy;
            Assert.That(MaterialAssetUse.AgentItemMayBeUsedOnLand(AgentItem(Agent, copyOnly), Agent), Is.True, "no modify and no transfer: allowed (question 3)");
            Assert.That(MaterialAssetUse.AgentItemMayBeUsedOnLand(AgentItem(Agent, (uint)PermissionMask.All), Agent), Is.True);
        }

        [Test]
        public void AnItemWithoutCopyIsRefusedEvenWithModifyAndTransfer()
        {
            const uint noCopy = (uint)(PermissionMask.Modify | PermissionMask.Transfer);
            Assert.That(MaterialAssetUse.AgentItemMayBeUsedOnLand(AgentItem(Agent, noCopy), Agent), Is.False);
            Assert.That(MaterialAssetUse.AgentItemMayBeUsedOnLand(AgentItem(Agent, 0), Agent), Is.False);
        }

        [Test]
        public void AnotherResidentsItemOrAnItemThatIsNotAMaterialIsRefused()
        {
            const uint all = (uint)PermissionMask.All;
            Assert.That(MaterialAssetUse.AgentItemMayBeUsedOnLand(AgentItem(UUID.Random(), all), Agent), Is.False);
            Assert.That(MaterialAssetUse.AgentItemMayBeUsedOnLand(AgentItem(Agent, all, assetType: (int)AssetType.Texture), Agent), Is.False);
            Assert.That(MaterialAssetUse.AgentItemMayBeUsedOnLand(AgentItem(Agent, all, invType: 0), Agent), Is.False);
            Assert.That(MaterialAssetUse.AgentItemMayBeUsedOnLand(null, Agent), Is.False);
        }

        [Test]
        public void TheFaceRuleStillWantsCopyModifyAndTransfer()
        {
            // Land's relaxation does not leak into the face rule: a copy-only item is refused for a face.
            Assert.That(MaterialAssetUse.AgentItemMayBeUsed(AgentItem(Agent, (uint)PermissionMask.Copy), Agent), Is.False);
        }

        // ---- the rule

        [Test]
        public void TheNullIdIsNotAMaterialForASlot()
        {
            Reads reads = new Reads();
            Assert.That(Rule(reads).MayNameOnLand(UUID.Zero, NoneHeld), Is.False);
            Assert.That(reads.Stored + reads.Inventory + reads.Library, Is.EqualTo(0));
        }

        [Test]
        public void TheBlankMaterialIsAllowedAfterOneAssetReadAndNoInventoryRead()
        {
            Reads reads = new Reads();

            Assert.That(Rule(reads).MayNameOnLand(GltfMaterialDocument.BlankAssetId, NoneHeld), Is.True);

            Assert.That(reads.Stored, Is.EqualTo(1), "the blank material ships as a default asset and is checked like any other: one read");
            Assert.That(reads.Inventory + reads.Library, Is.EqualTo(0), "and no inventory read");
        }

        [Test]
        public void AMaterialTheRegionsSetAlreadyHasInAnySlotIsAllowedAfterOneAssetReadAndNoInventoryRead()
        {
            Reads reads = new Reads();
            UUID held = UUID.Random();

            Assert.That(Rule(reads).MayNameOnLand(held, new[] { UUID.Random(), UUID.Random(), held, UUID.Random() }), Is.True);

            Assert.That(reads.Stored, Is.EqualTo(1));
            Assert.That(reads.Inventory + reads.Library, Is.EqualTo(0));
        }

        [Test]
        public void ABlankOrHeldIdWhoseAssetIsNoLongerAStoredMaterialIsRefused()
        {
            // Held ids were checked when they were set, but a store that lost the asset or a hand-edited row can break that: the rule says every id is stored, type 57 and passes the checker.
            UUID held = UUID.Random();

            Assert.That(Rule(new Reads(), stored: _ => false).MayNameOnLand(held, new[] { held }), Is.False);
            Assert.That(Rule(new Reads(), stored: _ => false).MayNameOnLand(GltfMaterialDocument.BlankAssetId, NoneHeld), Is.False);
        }

        [Test]
        public void TheSameIdAskedTwiceInAMessageIsReadOnce()
        {
            Reads reads = new Reads();
            MaterialAssetUse rule = Rule(reads);

            rule.MayNameOnLand(GltfMaterialDocument.BlankAssetId, NoneHeld);
            rule.MayNameOnLand(GltfMaterialDocument.BlankAssetId, NoneHeld);

            Assert.That(reads.Stored, Is.EqualTo(1), "cached for the message");
        }

        [Test]
        public void AnOwnItemsAssetIsAllowedAfterOneAssetReadAndOneInventoryRead()
        {
            Reads reads = new Reads();
            UUID asset = UUID.Random();

            Assert.That(Rule(reads, agent: Set(asset)).MayNameOnLand(asset, NoneHeld), Is.True);

            Assert.That(reads.Stored, Is.EqualTo(1));
            Assert.That(reads.Inventory, Is.EqualTo(1));
        }

        [Test]
        public void ALibraryItemsAssetIsAllowed()
        {
            Reads reads = new Reads();
            UUID asset = UUID.Random();

            Assert.That(Rule(reads, library: Set(asset)).MayNameOnLand(asset, NoneHeld), Is.True);
        }

        [Test]
        public void AnIdOfAnotherResidentsObjectThatNothingNamesIsRefused()
        {
            Reads reads = new Reads();

            Assert.That(Rule(reads).MayNameOnLand(UUID.Random(), NoneHeld), Is.False, "a stored material nobody here holds an item for");
        }

        [Test]
        public void AnAssetThatIsNotAStoredCheckedMaterialIsRefusedWithoutReadingTheInventory()
        {
            Reads reads = new Reads();
            UUID asset = UUID.Random();

            // Even an asset the agent holds an item for: the checker is the last word.
            Assert.That(Rule(reads, agent: Set(asset), stored: _ => false).MayNameOnLand(asset, NoneHeld), Is.False);

            Assert.That(reads.Inventory, Is.EqualTo(0), "an id that is not a stored material costs one asset read and never an inventory read");
        }

        [Test]
        public void EachDistinctIdIsReadOnceAndTheInventoryOnceForTheWholeMessage()
        {
            Reads reads = new Reads();
            UUID a = UUID.Random(), b = UUID.Random(), c = UUID.Random(), d = UUID.Random();
            MaterialAssetUse rule = Rule(reads, agent: Set(a, b, c, d));

            foreach (UUID id in new[] { a, b, c, d, a, b })
                Assert.That(rule.MayNameOnLand(id, NoneHeld), Is.True);

            Assert.That(reads.Stored, Is.EqualTo(4), "four distinct ids, four reads");
            Assert.That(reads.Inventory, Is.EqualTo(1));
            Assert.That(reads.Library, Is.EqualTo(1));
        }

        [Test]
        public void WhenTheInventoryBudgetIsSpentTheOwnItemRuleDoesNotHoldAndNothingIsRead()
        {
            Reads reads = new Reads();
            UUID asset = UUID.Random();

            Assert.That(Rule(reads, agent: Set(asset), mayReadInventory: () => false).MayNameOnLand(asset, NoneHeld), Is.False);

            Assert.That(reads.Inventory + reads.Library, Is.EqualTo(0));
        }

        [Test]
        public void ThereIsNoWaitForAnItemThatArrivesLater()
        {
            // An item that "arrives" 500 ms later: the object path waits for such an item, the land path does not.
            Reads reads = new Reads();
            UUID asset = UUID.Random();
            Stopwatch clock = Stopwatch.StartNew();
            MaterialAssetUse rule = new MaterialAssetUse(
                () => clock.ElapsedMilliseconds >= 500 ? Set(asset) : Set(), () => Set(), id => { reads.Stored++; return true; }, graceMilliseconds: 2000);

            Stopwatch call = Stopwatch.StartNew();
            bool allowed = rule.MayNameOnLand(asset, NoneHeld);

            Assert.That(allowed, Is.False);
            Assert.That(call.ElapsedMilliseconds, Is.LessThan(300), "the call returns at once");
        }
    }
}
