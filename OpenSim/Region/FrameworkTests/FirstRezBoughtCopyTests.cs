using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;

namespace OpenSim.Region.FrameworkTests
{
    /// <summary>
    /// Brief 28 review finding 2: a copy bought or taken from someone else's object (<c>SceneObjectGroup.GetNewItemPermissions</c>)
    /// folds the contents' next-owner restrictions into the item's current mask but not into its base. The first rez must not
    /// give the recipient's parts a base the owner mask lacks (a client's owner-mask edit is capped by the base).
    /// </summary>
    [TestFixture]
    public class FirstRezBoughtCopyTests
    {
        private const uint C = (uint)PermissionMask.Copy;
        private const uint M = (uint)PermissionMask.Modify;
        private const uint T = (uint)PermissionMask.Transfer;
        private const uint Move = (uint)PermissionMask.Move;
        private const uint Full = (uint)PermissionMask.All;
        private const uint Mct = M | C | T;

        private Scene m_scene;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9158, 1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [Test]
        public void ACopyBoughtOfAnObjectWithANoCopyForNextOwnerNotecardHasNoCopyInItsBaseAfterTheFirstRez()
        {
            UUID seller = UUID.Random();
            UUID buyer = UUID.Random();
            SceneObjectPart sold = new SceneObjectPart(seller, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "for sale" };
            sold.BaseMask = Full;
            sold.OwnerMask = Full;
            sold.NextOwnerMask = Full;
            SceneObjectGroup group = new SceneObjectGroup(sold);
            m_scene.AddNewSceneObject(group, false);
            sold.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "no-copy note", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard,
                OwnerID = seller, CreatorID = seller,
                BasePermissions = Full, CurrentPermissions = Full, EveryonePermissions = 0, NextPermissions = M | T | Move,
            }, false, false);

            // What buying a copy or taking a copy of the seller's object puts in the buyer's item.
            ItemPermissionBlock item = group.GetNewItemPermissions(buyer);
            Assert.That(item.CurrentPermissions & C, Is.EqualTo(0u), "the notecard's restriction is in the item's current mask: " + item.CurrentPermissions.ToString("X"));

            // The first rez, as the region calls it for the root part (the asset still names the seller).
            SceneObjectPart rezzed = new SceneObjectPart(seller, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false);
            rezzed.BaseMask = Full;
            rezzed.OwnerMask = Full;
            rezzed.NextOwnerMask = Full;
            new SceneObjectGroup(rezzed);
            rezzed.ApplyItemPermissionsAfterTransfer(item.BasePermissions, item.CurrentPermissions, false, 0, Full);

            Assert.That(rezzed.OwnerMask & C, Is.EqualTo(0u), "no copy for the owner");
            Assert.That(rezzed.BaseMask & C, Is.EqualTo(0u), "and none in the base either (an owner-mask edit is capped by it)");
            Assert.That(rezzed.BaseMask & ~rezzed.OwnerMask & Mct, Is.EqualTo(0u), "base never above the owner mask after a transfer");
        }
    }
}
