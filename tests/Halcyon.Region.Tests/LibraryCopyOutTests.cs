using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Data;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What the region hands an agent out of the library, through the handlers a viewer reaches (ADR inventory/0005 point 7): a library file may list a next-owner
    /// mask beyond an item's base, and the copy is never stronger than the item. The library here has restricted items added to it, as a grid's own library file may.
    /// </summary>
    [TestFixture]
    public class LibraryCopyOutTests
    {
        private const uint C = (uint)PermissionMask.Copy;
        private const uint M = (uint)PermissionMask.Modify;
        private const uint T = (uint)PermissionMask.Transfer;
        private const uint Full = (uint)(PermissionMask.All | PermissionMask.Export);

        private Scene m_scene;
        private UUID m_agent;
        private MockClientAPI m_client;
        private List<InventoryItemBase> m_created;
        private InventoryProvidersSwap m_providers;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9231, 1000, 1000);
            m_created = new List<InventoryItemBase>();
            IInventoryStorage storage = Substitute.For<IInventoryStorage>();
            storage.When(s => s.CreateItem(Arg.Any<InventoryItemBase>())).Do(call => m_created.Add(call.Arg<InventoryItemBase>()));
            // The registry keeps the first storage registered in the process; this fixture's is put in its place for its tests.
            m_providers = new InventoryProvidersSwap(new InventoryProviders(storage));

            m_agent = UUID.Random();
            m_client = new MockClientAPI { AgentId = m_agent };
            ((Halcyon.Framework.Communications.UserProfileManager)m_scene.CommsManager.UserService).PreloadUserCache(
                new UserProfileData { ID = m_agent, FirstName = "Library", SurName = "Tester" });
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
            m_providers.Dispose();
        }

        /// <summary>An item in the library (a root item of it) with the given masks.</summary>
        private InventoryItemBase LibraryItem(uint baseMask, uint current, uint next, uint everyone = Full, uint group = Full, int invType = (int)InventoryType.Notecard)
        {
            InventoryItemBase item = new InventoryItemBase
            {
                ID = UUID.Random(), AssetID = UUID.Random(), Name = "restricted", Description = "", Owner = LibraryRootFolder.OwnerId,
                CreatorId = LibraryRootFolder.OwnerId.ToString(), AssetType = (int)AssetType.Notecard, InvType = invType,
                Folder = m_scene.CommsManager.LibraryRoot.ID,
                BasePermissions = baseMask, CurrentPermissions = current, NextPermissions = next, EveryOnePermissions = everyone, GroupPermissions = group,
            };
            m_scene.CommsManager.LibraryRoot.Items.Add(item);
            return item;
        }

        private InventoryItemBase CopyOut(InventoryItemBase source)
        {
            m_created.Clear();
            m_scene.CopyInventoryItem(m_client, 0, LibraryRootFolder.OwnerId, source.ID, UUID.Random(), "copy");
            return m_created.SingleOrDefault();
        }

        private static void AssertNoRightBeyond(uint limit, uint baseMask, uint current, uint next, uint group, uint everyone)
        {
            Assert.That(new[] { baseMask, current, next, group, everyone }.Select(m => m & ~limit), Has.All.EqualTo(0u),
                "base " + baseMask.ToString("X") + " current " + current.ToString("X") + " next " + next.ToString("X") + " group " + group.ToString("X") + " everyone " + everyone.ToString("X"));
        }

        [Test]
        public void ACopyOfALibraryItemWhoseNextOwnerMaskExceedsItsBaseIsLimitedByTheBase()
        {
            InventoryItemBase source = LibraryItem(baseMask: C | T, current: Full, next: Full);

            InventoryItemBase copy = CopyOut(source);

            Assert.That(copy, Is.Not.Null, "the copy was made");
            Assert.That(copy.Owner, Is.EqualTo(m_agent));
            AssertNoRightBeyond(C | T, copy.BasePermissions, copy.CurrentPermissions, copy.NextPermissions, copy.GroupPermissions, copy.EveryOnePermissions);
            Assert.That(copy.CurrentPermissions, Is.EqualTo(C | T));
        }

        [Test]
        public void ACopyOfALibraryItemWhoseBaseLacksCopyHasNoCopyRight()
        {
            // The item's current mask says it can be copied (so the region goes on to copy it) but its base does not hold copy.
            InventoryItemBase source = LibraryItem(baseMask: M | T, current: Full, next: Full);

            InventoryItemBase copy = CopyOut(source);

            Assert.That(copy, Is.Not.Null);
            AssertNoRightBeyond(M | T, copy.BasePermissions, copy.CurrentPermissions, copy.NextPermissions, copy.GroupPermissions, copy.EveryOnePermissions);
            Assert.That(copy.CurrentPermissions & C, Is.EqualTo(0u));
        }

        [Test]
        public void ALibraryItemThatIsNotCopyableIsNotCopied()
        {
            InventoryItemBase source = LibraryItem(baseMask: M | T, current: M | T, next: Full);

            Assert.That(CopyOut(source), Is.Null);
        }

        /// <summary>A prim the agent owns, in the scene.</summary>
        private SceneObjectPart OwnPrim()
        {
            SceneObjectPart part = new SceneObjectPart(m_agent, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "box" };
            m_scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            return part;
        }

        [Test]
        public void ALibraryItemDroppedIntoThePrimOfTheAgentIsLimitedByTheItemsBase()
        {
            InventoryItemBase source = LibraryItem(baseMask: C | T, current: Full, next: Full);
            SceneObjectPart part = OwnPrim();

            m_scene.UpdateTaskInventory(m_client, UUID.Zero, new TaskInventoryItem { ItemID = source.ID }, part.LocalId);

            TaskInventoryItem dropped = part.TaskInventory.Values.SingleOrDefault();
            Assert.That(dropped, Is.Not.Null, "the item is in the prim");
            Assert.That(dropped.OwnerID, Is.EqualTo(m_agent));
            AssertNoRightBeyond(C | T, dropped.BasePermissions, dropped.CurrentPermissions, dropped.NextPermissions, dropped.GroupPermissions, dropped.EveryonePermissions);
        }

        [Test]
        public void ALibraryItemWithARestrictedNextOwnerMaskButFullCurrentDroppedIntoThePrimOfTheAgentGivesTheNextOwnerMask()
        {
            // As the copy into the agent's inventory: the library's next-owner mask is what the agent receives.
            InventoryItemBase source = LibraryItem(baseMask: Full, current: Full, next: C | T);
            SceneObjectPart part = OwnPrim();

            m_scene.UpdateTaskInventory(m_client, UUID.Zero, new TaskInventoryItem { ItemID = source.ID }, part.LocalId);

            TaskInventoryItem dropped = part.TaskInventory.Values.SingleOrDefault();
            Assert.That(dropped, Is.Not.Null);
            AssertNoRightBeyond(C | T, dropped.BasePermissions, dropped.CurrentPermissions, dropped.NextPermissions, dropped.GroupPermissions, dropped.EveryonePermissions);
        }

        [Test]
        public void AShippedStyleFullRightsLibraryItemDroppedIntoThePrimOfTheAgentKeepsFullRights()
        {
            InventoryItemBase source = LibraryItem(baseMask: Full, current: Full, next: Full, everyone: Full, group: 0);
            SceneObjectPart part = OwnPrim();

            m_scene.UpdateTaskInventory(m_client, UUID.Zero, new TaskInventoryItem { ItemID = source.ID }, part.LocalId);

            TaskInventoryItem dropped = part.TaskInventory.Values.SingleOrDefault();
            Assert.That(dropped, Is.Not.Null);
            Assert.That(new[] { dropped.BasePermissions, dropped.CurrentPermissions, dropped.NextPermissions, dropped.EveryonePermissions }, Has.All.EqualTo(Full));
            Assert.That(dropped.GroupPermissions, Is.EqualTo(0u));
        }

        [Test]
        public void ALibraryScriptRezzedIntoThePrimOfTheAgentIsLimitedByTheItemsBase()
        {
            InventoryItemBase source = LibraryItem(baseMask: C | T, current: Full, next: Full, invType: (int)InventoryType.LSL);
            SceneObjectPart part = OwnPrim();

            m_scene.RezScript(m_client, new InventoryItemBase { ID = source.ID }, UUID.Zero, part.LocalId);

            TaskInventoryItem rezzed = part.TaskInventory.Values.SingleOrDefault();
            Assert.That(rezzed, Is.Not.Null, "the script is in the prim");
            AssertNoRightBeyond(C | T, rezzed.BasePermissions, rezzed.CurrentPermissions, rezzed.NextPermissions, rezzed.GroupPermissions, rezzed.EveryonePermissions);
        }
    }
}
