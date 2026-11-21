using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Materials;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// <see cref="MaterialAssetUse"/> wired to what a region really has (handoff brief 17 stage d): the asset store (an asset that is not stored, is another type or fails the checker is refused, each the
    /// same way, and one stored before the store checked is never applied), the agent's own inventory (an item of the agent's with copy, modify and transfer; not one without, not another resident's)
    /// and the library. The inventory is a stubbed storage; the store is Chattel's local storage.
    /// </summary>
    [TestFixture]
    public class MaterialAssetWiringTests
    {
        private const int MaterialInvType = 26;
        private const uint Full = (uint)(PermissionMask.Copy | PermissionMask.Modify | PermissionMask.Transfer);

        private Scene m_scene;
        private IInventoryStorage m_storage;
        private InventoryProvidersSwap m_swap;
        private SceneObjectGroup m_group;
        private readonly UUID m_agent = UUID.Random();
        private readonly UUID m_other = UUID.Random();
        private InventoryFolderBase m_folder;
        private readonly List<InventoryItemBase> m_items = new List<InventoryItemBase>();

        [SetUp]
        public void SetUp()
        {
            m_items.Clear();
            m_scene = SceneHelper.CreateFullScene(9373, 1000, 1000);
            m_storage = Substitute.For<IInventoryStorage>();
            m_swap = new InventoryProvidersSwap(new InventoryProviders(m_storage));
            TestCommunicationsManager comms = (TestCommunicationsManager)m_scene.CommsManager;
            comms.Profiles.Set(m_agent, 0);
            comms.Profiles.SetFriendRights(m_agent, UUID.Random(), 0);   // gives the account a cached user info, whose items are the stubbed storage's

            m_folder = new InventoryFolderBase(UUID.Random(), "Stuff", m_agent, (short)AssetType.Unknown, UUID.Random(), 1);
            m_storage.GetAllFolders(m_agent).Returns(new List<InventoryFolderBase> { m_folder });
            m_storage.GetItemsInFolders(Arg.Any<IEnumerable<UUID>>()).Returns(call => m_items.ToList());

            SceneObjectPart root = new SceneObjectPart(m_agent, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "box" };
            m_group = new SceneObjectGroup(root);
            m_scene.AddNewSceneObject(m_group, false);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
            m_swap.Dispose();
        }

        private MaterialAssetUse Rule() { return m_scene.NewMaterialAssetUse(m_agent, 0); }

        private static byte[] MaterialBytes()
        {
            Assert.That(GltfMaterialDocument.TryReadJson("{\"asset\":{\"version\":\"2.0\"},\"materials\":[{\"pbrMetallicRoughness\":{\"metallicFactor\":0.5}}]}", out GltfMaterialValues values, out string reason), Is.True, reason);
            return GltfMaterialDocument.ToAssetBytes(values);
        }

        private UUID StoreMaterial(sbyte type = (sbyte)AssetType.Material, byte[] data = null)
        {
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Name = "material", Type = type, Data = data ?? MaterialBytes() };
            m_scene.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.GenericNetRequest());
            return asset.FullID;
        }

        /// <summary>Stores through the store's own private write, which is what a path outside a region (or a store from before the check) did: no checker.</summary>
        private UUID StoreUnchecked(sbyte type, byte[] data)
        {
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Name = "material", Type = type, Data = data };
            typeof(AssetStore).GetMethod("Store", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(m_scene.CommsManager.AssetCache, new object[] { asset });
            return asset.FullID;
        }

        private void FaceNames(UUID asset)
        {
            m_group.RootPart.Shape.SetGltfMaterial(0, asset);
        }

        // ---- the asset must be stored, of type 57, and pass the checker: the same refusal for each

        [Test]
        public void AStoredCheckedMaterialMayBeNamed()
        {
            UUID asset = StoreMaterial();
            FaceNames(asset);

            Assert.That(Rule().MayName(m_group, asset), Is.True);
        }

        [Test]
        public void AnAssetThatIsNotStoredIsRefused()
        {
            UUID asset = UUID.Random();
            FaceNames(asset);

            Assert.That(Rule().MayName(m_group, asset), Is.False);
        }

        [Test]
        public void AnAssetOfAnotherTypeIsRefusedWhateverItHolds()
        {
            UUID asset = StoreMaterial((sbyte)AssetType.Notecard);
            FaceNames(asset);

            Assert.That(Rule().MayName(m_group, asset), Is.False, "the bytes are a material's but the asset is a notecard");
        }

        [Test]
        public void AMaterialThatWasStoredWithoutTheCheckAndFailsItIsNeverApplied()
        {
            UUID asset = StoreUnchecked((sbyte)AssetType.Material, System.Text.Encoding.ASCII.GetBytes("not a material"));
            FaceNames(asset);
            Assert.That(m_scene.CommsManager.AssetCache.GetAsset(asset, AssetRequestInfo.InternalRequest()), Is.Not.Null, "it is in the store: a viewer could fetch it");

            Assert.That(Rule().MayName(m_group, asset), Is.False);
        }

        [Test]
        public void AMaterialStoredWithoutTheCheckThatPassesItIsAppliedLikeAnyOther()
        {
            UUID asset = StoreUnchecked((sbyte)AssetType.Material, MaterialBytes());
            FaceNames(asset);

            Assert.That(Rule().MayName(m_group, asset), Is.True, "the rule reads and checks: what was stored with no check is held to it now");
        }

        [Test]
        public void TheBlankMaterialIsNamedOnlyOnceTheStoreHasIt()
        {
            Assert.That(Rule().MayName(m_group, GltfMaterialDocument.BlankAssetId), Is.False, "the test scene has not loaded the default assets");

            // The shipped file is the default material as the code writes it (BlankMaterialAssetSetTests holds that), which is what the default asset sets store.
            m_scene.CommsManager.AssetCache.AddAsset(new AssetBase { FullID = GltfMaterialDocument.BlankAssetId, Name = "blank", Type = (sbyte)AssetType.Material, Data = GltfMaterialDocument.ToAssetBytes(GltfMaterialValues.Default()) }, AssetRequestInfo.GenericNetRequest());

            Assert.That(Rule().MayName(m_group, GltfMaterialDocument.BlankAssetId), Is.True);
        }

        // ---- the agent's own inventory

        private InventoryItemBase AgentItem(UUID asset, UUID owner, uint current)
        {
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), owner)
            {
                Name = "a material", AssetType = (int)AssetType.Material, InvType = MaterialInvType, AssetID = asset, CurrentPermissions = current, CreatorId = owner.ToString(), Folder = m_folder.ID,
            };
            m_items.Add(item);
            return item;
        }

        [Test]
        public void AnItemOfTheAgentsOwnWithCopyModifyAndTransferLetsItsAssetBeNamedOnAnObjectThatHoldsNothingOfIt()
        {
            UUID asset = StoreMaterial();
            AgentItem(asset, m_agent, Full);

            Assert.That(Rule().MayName(m_group, asset), Is.True);
        }

        [Test]
        public void AnAgentItemWithCopyAndTransferButNotModifyIsRefusedItMustGoIntoTheObjectFirst()
        {
            UUID asset = StoreMaterial();
            AgentItem(asset, m_agent, (uint)(PermissionMask.Copy | PermissionMask.Transfer));

            Assert.That(Rule().MayName(m_group, asset), Is.False);
        }

        [Test]
        public void ANoTransferAgentItemIsRefused()
        {
            UUID asset = StoreMaterial();
            AgentItem(asset, m_agent, (uint)(PermissionMask.Copy | PermissionMask.Modify));

            Assert.That(Rule().MayName(m_group, asset), Is.False);
        }

        [Test]
        public void AnItemInAnotherResidentsInventoryNamingTheAssetGivesTheAgentNothing()
        {
            UUID asset = StoreMaterial();
            AgentItem(asset, m_other, Full);

            Assert.That(Rule().MayName(m_group, asset), Is.False, "an asset id alone is not a right");
        }

        [Test]
        public void AnAgentItemWhoseAssetIsNotTheOneAskedForGivesNoRight()
        {
            UUID asset = StoreMaterial();
            AgentItem(StoreMaterial(), m_agent, Full);

            Assert.That(Rule().MayName(m_group, asset), Is.False);
        }

        // ---- the inventory is read once a request, and an agent reads it thirty times a minute (brief 17 review, finding 3)

        [Test]
        public void TheRealInventoryMethodReturnsTheAssetIdsOfTheUsableMaterialItemsAndNotANoTransferOneOrATexture()
        {
            UUID usable = UUID.Random(), noTransfer = UUID.Random(), texture = UUID.Random(), others = UUID.Random(), inMaterialFolder = UUID.Random();
            AgentItem(usable, m_agent, Full);
            AgentItem(noTransfer, m_agent, (uint)(PermissionMask.Copy | PermissionMask.Modify));
            AgentItem(others, m_other, Full);
            m_items.Add(new InventoryItemBase(UUID.Random(), m_agent) { Name = "a texture", AssetType = (int)AssetType.Texture, InvType = (int)InventoryType.Texture, AssetID = texture, CurrentPermissions = Full, Folder = m_folder.ID });
            InventoryFolderBase materials = new InventoryFolderBase(UUID.Random(), "Materials", m_agent, (short)AssetType.Material, UUID.Random(), 1);
            m_storage.GetAllFolders(m_agent).Returns(new List<InventoryFolderBase> { m_folder, materials });
            m_storage.GetItemsInFolders(Arg.Is<IEnumerable<UUID>>(ids => ids.Contains(materials.ID))).Returns(call =>
                new List<InventoryItemBase> { new InventoryItemBase(UUID.Random(), m_agent) { Name = "in the folder", AssetType = (int)AssetType.Material, InvType = MaterialInvType, AssetID = inMaterialFolder, CurrentPermissions = Full, Folder = materials.ID } });
            m_storage.GetItemsInFolders(Arg.Is<IEnumerable<UUID>>(ids => !ids.Contains(materials.ID))).Returns(call => m_items.ToList());

            ICheckedInventoryStorage checkedStorage = ProviderRegistry.Instance.Get<InventoryProviders>().GetCheckedProvider();
            HashSet<UUID> found = m_scene.CommsManager.UserService.GetUserDetails(m_agent).AssetIdsOfItems(checkedStorage, (int)AssetType.Material, item => MaterialAssetUse.AgentItemMayBeUsed(item, m_agent));

            Assert.That(found, Is.EquivalentTo(new[] { usable, inMaterialFolder }), "the items of the agent's own with copy, modify and transfer, in the material folder and out of it");
        }

        [Test]
        public void ARequestReadsTheInventoryOnceForAnyNumberOfIdsAndTheThirtyFirstRequestOfAnAgentInAMinuteDoesNotReadItAtAll()
        {
            UUID own = StoreMaterial();
            AgentItem(own, m_agent, Full);
            UUID otherOwn = StoreMaterial();
            TestCommunicationsManager comms = (TestCommunicationsManager)m_scene.CommsManager;
            comms.Profiles.Set(m_other, 0);
            comms.Profiles.SetFriendRights(m_other, UUID.Random(), 0);
            m_items.Add(new InventoryItemBase(UUID.Random(), m_other) { Name = "mine", AssetType = (int)AssetType.Material, InvType = MaterialInvType, AssetID = otherOwn, CurrentPermissions = Full, Folder = m_folder.ID });
            m_storage.GetAllFolders(m_other).Returns(new List<InventoryFolderBase> { m_folder });

            MaterialAssetUse first = Rule();
            Assert.That(first.MayName(m_group, own), Is.True);
            for (int i = 0; i < 10; i++)
                Assert.That(first.MayName(m_group, StoreMaterial()), Is.False);
            m_storage.Received(1).GetAllFolders(m_agent);   // one read for the eleven ids

            for (int request = 2; request <= 30; request++)
                Assert.That(Rule().MayName(m_group, own), Is.True, "request " + request);
            Assert.That(Rule().MayName(m_group, own), Is.False, "the 31st in the minute: rule 4 does not hold, the asset is not named");
            m_storage.Received(30).GetAllFolders(m_agent);

            MaterialAssetUse another = m_scene.NewMaterialAssetUse(m_other, 0);
            Assert.That(another.MayName(m_group, otherOwn), Is.True, "another agent's request is not counted against the first");
        }

        // ---- a viewer's own UDP packets give it no item that names an asset (brief 17 review, finding 1)

        [Test]
        public void AnItemForgedByAUdpLinkInventoryItemOfTypeMaterialGivesTheAgentNoRightToNameTheAsset()
        {
            UUID asset = StoreMaterial();   // another resident's no-transfer material, say: its id is in every object update that shows it
            m_storage.CreateItem(Arg.Any<InventoryItemBase>()).Returns(call => { m_items.Add(call.Arg<InventoryItemBase>()); return new Dictionary<UUID, int>(); });
            MockClientAPI client = new MockClientAPI { AgentId = m_agent, Scene = m_scene };
            m_scene.SceneContents.AddScenePresence(new ScenePresence(m_scene, 256f, client) { UUID = m_agent, LocalId = 901, IsChildAgent = false });
            MethodInfo handler = typeof(Scene).GetMethod("HandleLinkInventoryItem", BindingFlags.NonPublic | BindingFlags.Instance);
            client.OnLinkInventoryItem += (LinkInventoryItem)Delegate.CreateDelegate(typeof(LinkInventoryItem), m_scene, handler);

            client.RaiseLinkInventoryItem(m_folder.ID, "forged", "", MaterialInvType, (sbyte)AssetType.Material, asset);

            Assert.That(m_items.Any(i => i.AssetID == asset), Is.False, "no item naming the asset was made");
            Assert.That(Rule().MayName(m_group, asset), Is.False, "and so nothing lets the agent name an asset it does not hold");
        }

        // ---- the library

        [Test]
        public void ALibraryMaterialItemLetsItsAssetBeNamedByAnyAgentAndALibraryTextureDoesNot()
        {
            UUID asset = StoreMaterial();
            InventoryFolderImpl library = m_scene.CommsManager.LibraryRoot;
            InventoryFolderImpl sub = library.CreateChildFolder(UUID.Random(), "Materials", 0);
            sub.Items.Add(new InventoryItemBase(UUID.Random(), LibraryRootFolder.OwnerId) { Name = "lib material", AssetType = (int)AssetType.Material, InvType = MaterialInvType, AssetID = asset, CurrentPermissions = 0 });
            UUID texture = StoreMaterial();
            sub.Items.Add(new InventoryItemBase(UUID.Random(), LibraryRootFolder.OwnerId) { Name = "lib texture", AssetType = (int)AssetType.Texture, InvType = (int)InventoryType.Texture, AssetID = texture });

            Assert.That(Rule().MayName(m_group, asset), Is.True, "one folder down in the library: its permissions play no part");
            Assert.That(Rule().MayName(m_group, texture), Is.False, "a library item that is not a material gives nothing");
        }

        [Test]
        public void AStorageFailureIsNoAndNeverAnException()
        {
            UUID asset = StoreMaterial();
            m_storage.GetAllFolders(m_agent).Returns(call => throw new InvalidOperationException("the database is down"));

            Assert.That(Rule().MayName(m_group, asset), Is.False);
        }
    }
}
