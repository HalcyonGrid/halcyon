using System;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Materials;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Terrain
{
    /// <summary>
    /// Which material assets a terrain slot may name (handoff brief 61 stage T2, ADR 0043 point 4 as amended by brief 98, <see cref="MaterialAssetUse.MayNameOnLand"/>): any asset that is stored, of type 57
    /// and passes the checker (the blank material and what the region's set already has included, since they are checked too). <b>No inventory read, no library read, no permission test</b>: the legacy terrain texture path
    /// has none, and a material is shown to every viewer whatever its permissions (the owner's decision of 2026-11-27, "for now"). No wait, no gate, no contents rule.
    /// </summary>
    [TestFixture]
    public class MaterialAssetUseLandTests
    {
        private static readonly UUID Agent = UUID.Random();

        private static InventoryItemBase AgentItem(UUID owner, uint current)
        {
            return new InventoryItemBase(UUID.Random(), owner) { AssetType = (int)AssetType.Material, InvType = 26, AssetID = UUID.Random(), CurrentPermissions = current, CreatorId = owner.ToString() };
        }

        private sealed class Reads
        {
            public int Stored;
        }

        private static MaterialAssetUse Rule(Reads reads, Func<UUID, bool> stored = null)
        {
            return new MaterialAssetUse(id => { reads.Stored++; return stored == null || stored(id); });
        }

        [Test]
        public void TheFaceRuleStillWantsCopyModifyAndTransfer()
        {
            // Land's relaxation never reached the face rule, and the withdrawal of the land rule does not touch it: a copy-only item is refused for a face.
            Assert.That(MaterialAssetUse.AgentItemMayBeUsed(AgentItem(Agent, (uint)PermissionMask.Copy), Agent), Is.False);
            Assert.That(MaterialAssetUse.AgentItemMayBeUsed(AgentItem(Agent, (uint)(PermissionMask.Copy | PermissionMask.Modify | PermissionMask.Transfer)), Agent), Is.True);
        }

        [Test]
        public void TheNullIdIsNotAMaterialForASlot()
        {
            Reads reads = new Reads();
            Assert.That(Rule(reads).MayNameOnLand(UUID.Zero), Is.False);
            Assert.That(reads.Stored, Is.EqualTo(0));
        }

        [Test]
        public void TheBlankMaterialIsAllowedAfterOneAssetRead()
        {
            Reads reads = new Reads();

            Assert.That(Rule(reads).MayNameOnLand(GltfMaterialDocument.BlankAssetId), Is.True);

            Assert.That(reads.Stored, Is.EqualTo(1), "the blank material ships as a default asset and is checked like any other: one read");
        }

        [Test]
        public void AnyStoredMaterialIsAllowedWhoseItemNobodyHolds()
        {
            Reads reads = new Reads();

            Assert.That(Rule(reads).MayNameOnLand(UUID.Random()), Is.True, "no inventory, no library, no permission test");
            Assert.That(reads.Stored, Is.EqualTo(1));
        }

        [Test]
        public void AnAssetThatIsNotAStoredCheckedMaterialIsRefused()
        {
            UUID asset = UUID.Random();

            Assert.That(Rule(new Reads(), stored: _ => false).MayNameOnLand(asset), Is.False);
            Assert.That(Rule(new Reads(), stored: _ => false).MayNameOnLand(GltfMaterialDocument.BlankAssetId), Is.False, "the blank material too: a store that lost it must not pass");
        }

        [Test]
        public void EachDistinctIdIsReadOnceForTheWholeMessage()
        {
            Reads reads = new Reads();
            UUID a = UUID.Random(), b = UUID.Random(), c = UUID.Random(), d = UUID.Random();
            MaterialAssetUse rule = Rule(reads);

            foreach (UUID id in new[] { a, b, c, d, a, b })
                Assert.That(rule.MayNameOnLand(id), Is.True);

            Assert.That(reads.Stored, Is.EqualTo(4), "four distinct ids, four reads");
        }
    }
}
