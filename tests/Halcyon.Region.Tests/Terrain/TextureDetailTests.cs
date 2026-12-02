using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Materials;
using Halcyon.Region.CoreModules.World.Estate;
using Halcyon.Region.CoreModules.World.Permissions;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Terrain
{
    /// <summary>
    /// The estate tools' <c>texturedetail</c> message as the region decides it (handoff brief 61 stage T2, ADR 0043 point 3), through the real permissions module with
    /// <c>serverside_object_permissions</c> set: the permission, one rate-limit unit before anything is read, each id classified (material, texture, or read once), and the three outcomes
    /// (all textures as today, all four materials through the asset rule for land, anything else refused whole). The viewer's own sequence is checked by the harness.
    /// </summary>
    [TestFixture]
    public class TextureDetailTests
    {
        private const int MaterialInvType = 26;
        private const uint CopyOnly = (uint)PermissionMask.Copy;
        private const string CouldNotBeSet = "The terrain materials could not be set.";
        private const string WereCleared = "The terrain materials were cleared.";
        private const string TooMany = "Too many terrain changes.";

        private sealed class NoEstateStore : IEstateDataStore
        {
            public void Initialize(string connectstring) { }
            public EstateSettings LoadEstateSettings(UUID regionID, string regionName, UUID masterAvatarID, bool writable) { return null; }
            public EstateSettings LoadEstateSettings(UUID regionID) { return null; }
            public void StoreEstateSettings(EstateSettings es, uint listsToSave) { }
            public List<UUID> GetEstateRegions(uint estateID) { return new List<UUID>(); }
            public Telehub FindTelehub(UUID regionID) { return null; }
            public void AddTelehub(Telehub telehub) { }
            public void RemoveTelehub(UUID regionID) { }
        }

        private readonly UUID m_regionId = UUID.Random();
        private readonly UUID m_estateOwner = UUID.Random();
        private readonly UUID m_manager = UUID.Random();
        private readonly UUID m_god = UUID.Random();
        private readonly UUID m_stranger = UUID.Random();
        private readonly UUID m_parcelOwner = UUID.Random();

        private RecordingDataStore m_store;
        private Scene m_scene;
        private EstateManagementModule m_estate;
        private IInventoryStorage m_inventory;
        private InventoryProvidersSwap m_swap;
        private InventoryFolderBase m_folder;
        private readonly List<InventoryItemBase> m_items = new List<InventoryItemBase>();
        private readonly Dictionary<UUID, MockClientAPI> m_clients = new Dictionary<UUID, MockClientAPI>();

        [SetUp]
        public void SetUp()
        {
            m_items.Clear();
            m_clients.Clear();
            m_store = new RecordingDataStore();
            m_scene = SceneHelper.CreateFullScene(9411, 1000, 1000, m_regionId, "Terrain Detail Region", null, m_store);
            typeof(StorageManager).GetField("m_estateDataStore", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_scene.StorageManager, new NoEstateStore());
            // The MySQL store wires a region's settings to itself when it loads them; the null store does not, so do what it does.
            m_scene.RegionInfo.RegionSettings.OnSave += rs => m_store.StoreRegionSettings(rs);

            global::Halcyon.Configuration.ConfigSource startup = new global::Halcyon.Configuration.ConfigSource();
            global::Halcyon.Configuration.IConfig config = startup.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            config.Set("allow_grid_gods", true);
            new PermissionsModule().Initialize(m_scene, startup);

            TestCommunicationsManager comms = (TestCommunicationsManager)m_scene.CommsManager;
            comms.Profiles.Set(m_god, 200);
            comms.Profiles.Set(m_manager, 0);
            comms.Profiles.Set(m_stranger, 0);
            comms.Profiles.Set(m_parcelOwner, 0);
            comms.Profiles.SetFriendRights(m_manager, UUID.Random(), 0);   // gives the account a cached user info, whose items are the stubbed storage's
            m_scene.RegionInfo.EstateSettings.AddEstateManager(m_manager);
            m_scene.RegionInfo.EstateSettings.EstateOwner = m_estateOwner;

            LandData land = new LandData { GlobalID = UUID.Random(), OwnerID = m_parcelOwner };
            ILandObject parcel = Substitute.For<ILandObject>();
            parcel.landData.Returns(land);
            ILandChannel channel = Substitute.For<ILandChannel>();
            channel.GetLandObject(Arg.Any<int>()).Returns((ILandObject)null);
            channel.GetLandObject(1).Returns(parcel);
            m_scene.LandChannel = channel;

            m_inventory = Substitute.For<IInventoryStorage>();
            m_swap = new InventoryProvidersSwap(new InventoryProviders(m_inventory));
            m_folder = new InventoryFolderBase(UUID.Random(), "Stuff", m_manager, (short)AssetType.Unknown, UUID.Random(), 1);
            m_inventory.GetAllFolders(m_manager).Returns(new List<InventoryFolderBase> { m_folder });
            m_inventory.GetItemsInFolders(Arg.Any<IEnumerable<UUID>>()).Returns(call => m_items.ToList());

            StoreBlankMaterial();

            m_estate = new EstateManagementModule();
            m_estate.Initialize(m_scene, new global::Halcyon.Configuration.ConfigSource());
            m_scene.RegisterModuleInterface<IEstateModule>(m_estate);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
            m_swap.Dispose();
        }

        private MockClientAPI Client(UUID agent)
        {
            if (!m_clients.TryGetValue(agent, out MockClientAPI client))
            {
                client = TerrainTestViewers.Arrive(m_scene, agent);
                m_clients[agent] = client;
            }
            return client;
        }

        private static List<KeyValuePair<int, UUID>> Message(params UUID[] ids)
        {
            return ids.Select((id, slot) => new KeyValuePair<int, UUID>(slot, id)).ToList();
        }

        /// <summary>What the viewer's Terrain tab sends, as the client stack hands it to the region (the event carries the whole message).</summary>
        private void Send(UUID agent, params UUID[] ids)
        {
            Client(agent).RaiseTerrainDetailTextures(Message(ids));
        }

        /// <summary>The blank material, which a grid ships as a default asset: the rule for land reads and checks it like any other id.</summary>
        private void StoreBlankMaterial()
        {
            Assert.That(GltfMaterialDocument.TryReadJson("{\"asset\":{\"version\":\"2.0\"},\"materials\":[{}]}", out GltfMaterialValues values, out string reason), Is.True, reason);
            m_scene.CommsManager.AssetCache.AddAsset(new AssetBase { FullID = GltfMaterialDocument.BlankAssetId, Name = "blank", Type = (sbyte)AssetType.Material, Data = GltfMaterialDocument.ToAssetBytes(values) }, AssetRequestInfo.GenericNetRequest());
        }

        private UUID StoreMaterial()
        {
            Assert.That(GltfMaterialDocument.TryReadJson("{\"asset\":{\"version\":\"2.0\"},\"materials\":[{\"pbrMetallicRoughness\":{\"metallicFactor\":0.5}}]}", out GltfMaterialValues values, out string reason), Is.True, reason);
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Name = "material", Type = (sbyte)AssetType.Material, Data = GltfMaterialDocument.ToAssetBytes(values) };
            m_scene.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.GenericNetRequest());
            return asset.FullID;
        }

        /// <summary>
        /// An id the store answers with a type 57 asset whose bytes the checker refuses (the store itself refuses to write one, so it is what an asset from before the store checked, or one written outside
        /// a region, would be): the terrain read is made to answer it. Replaces the read for every id, so a test that also sets <c>TerrainAssetRead</c> sets it after.
        /// </summary>
        private UUID StoreInvalidMaterial()
        {
            AssetBase bad = new AssetBase { FullID = UUID.Random(), Name = "bad material", Type = (sbyte)AssetType.Material, Data = new byte[] { 1, 2, 3, 4, 5 } };
            m_scene.TerrainAssetRead = id =>
            {
                if (id == bad.FullID)
                    return bad;
                m_scene.CommsManager.AssetCache.TryGetAsset(id, AssetRequestInfo.InternalRequest(), out AssetBase asset);
                return asset;
            };
            return bad.FullID;
        }

        private UUID StoreTexture()
        {
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Name = "texture", Type = (sbyte)AssetType.Texture, Data = new byte[] { 1, 2, 3, 4 } };
            m_scene.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.GenericNetRequest());
            return asset.FullID;
        }

        /// <summary>A material the manager has an item for, with these permissions.</summary>
        private UUID OwnMaterial(uint permissions = CopyOnly)
        {
            UUID asset = StoreMaterial();
            m_items.Add(new InventoryItemBase(UUID.Random(), m_manager)
            {
                Name = "a material", AssetType = (int)AssetType.Material, InvType = MaterialInvType, AssetID = asset, CurrentPermissions = permissions, CreatorId = m_manager.ToString(), Folder = m_folder.ID,
            });
            return asset;
        }

        private UUID[] OwnMaterials(uint permissions = CopyOnly)
        {
            return new[] { OwnMaterial(permissions), OwnMaterial(permissions), OwnMaterial(permissions), OwnMaterial(permissions) };
        }

        private RegionSettings Settings { get { return m_scene.RegionInfo.RegionSettings; } }

        private UUID[] Legacy { get { return new[] { Settings.TerrainTexture1, Settings.TerrainTexture2, Settings.TerrainTexture3, Settings.TerrainTexture4 }; } }

        private void SetLegacy(params UUID[] ids)
        {
            Settings.TerrainTexture1 = ids[0];
            Settings.TerrainTexture2 = ids[1];
            Settings.TerrainTexture3 = ids[2];
            Settings.TerrainTexture4 = ids[3];
        }

        // ---- who may

        [Test]
        public void TheEstateOwnerAManagerAndAGodMaySetTheMaterials()
        {
            foreach (UUID who in new[] { m_manager, m_estateOwner, m_god })
            {
                m_scene.TerrainMaterials.Clear();
                UUID[] ids = new[] { GltfMaterialDocument.BlankAssetId, GltfMaterialDocument.BlankAssetId, GltfMaterialDocument.BlankAssetId, GltfMaterialDocument.BlankAssetId };

                Send(who, ids);

                Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(ids), who + " may");
            }
        }

        [Test]
        public void AStrangerAndAParcelOwnerChangeNothingAndAreNotTold()
        {
            UUID[] before = Legacy;
            UUID[] ids = OwnMaterials();

            foreach (UUID who in new[] { m_stranger, m_parcelOwner })
            {
                Send(who, ids);
                Send(who, StoreTexture(), StoreTexture(), StoreTexture(), StoreTexture());
            }

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(Legacy, Is.EqualTo(before));
            Assert.That(m_store.TerrainMaterialStores + m_store.RegionSettingsStores, Is.EqualTo(0));
            Assert.That(Client(m_stranger).Alerts, Is.Empty, "a refusal for lack of permission says nothing");
            Assert.That(m_scene.StoredMaterialReads, Is.EqualTo(0), "and reads nothing");
        }

        // ---- the limit

        [Test]
        public void TheEleventhMessageInAMinuteIsIgnoredAndTheManagerIsAlerted()
        {
            UUID blank = GltfMaterialDocument.BlankAssetId;
            for (int i = 0; i < 10; i++)
                Send(m_manager, blank, blank, blank, blank);
            Assert.That(Client(m_manager).Alerts, Is.Empty);

            UUID[] other = OwnMaterials();
            long reads = m_scene.StoredMaterialReads;
            Send(m_manager, other);

            Assert.That(Client(m_manager).Alerts, Is.EqualTo(new[] { TooMany }));
            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(new[] { blank, blank, blank, blank }), "ignored");
            Assert.That(m_scene.StoredMaterialReads, Is.EqualTo(reads), "nothing was read for it");
        }

        [Test]
        public void AMessageOfIdsThatCannotBeReadStillCostsTheUnit()
        {
            // The unit is taken before anything is read: a flood of messages that fail while reading is a flood all the same.
            m_scene.TerrainAssetRead = id => throw new InvalidOperationException("the store is away");
            for (int i = 0; i < 10; i++)
                Send(m_manager, UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random());
            Client(m_manager).Alerts.Clear();
            m_scene.TerrainAssetRead = null;
            long reads = m_scene.StoredMaterialReads;

            Send(m_manager, UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random());

            Assert.That(Client(m_manager).Alerts, Is.EqualTo(new[] { TooMany }));
            Assert.That(m_scene.StoredMaterialReads, Is.EqualTo(reads), "the eleventh read nothing");
        }

        [Test]
        public void TheLimitIsPerAgent()
        {
            UUID blank = GltfMaterialDocument.BlankAssetId;
            for (int i = 0; i < 10; i++)
                Send(m_manager, blank, blank, blank, blank);

            Send(m_estateOwner, blank, blank, blank, blank);

            Assert.That(Client(m_estateOwner).Alerts, Is.Empty);
        }

        // ---- all materials

        [Test]
        public void FourStoredMaterialsBecomeTheSetWithFourAssetReadsAndNoInventoryRead()
        {
            UUID[] ids = OwnMaterials(CopyOnly);

            Send(m_manager, ids);

            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(ids));
            Assert.That(m_scene.StoredMaterialReads, Is.EqualTo(4));
            m_inventory.DidNotReceive().GetAllFolders(Arg.Any<UUID>());   // brief 98: the manager's inventory is not asked about a terrain material
            m_inventory.DidNotReceive().GetItemsInFolders(Arg.Any<IEnumerable<UUID>>());
            Assert.That(Client(m_manager).Alerts, Is.Empty);
            Assert.That(m_store.LoadTerrainMaterials(m_regionId).Materials, Is.EqualTo(ids));
        }

        [Test]
        public void ASetTheRegionAlreadyHasIsOneCheckingReadAnIdAndNoWriteAndNoTileTaint()
        {
            UUID[] ids = OwnMaterials();
            Send(m_manager, ids);
            int stores = m_store.TerrainMaterialStores;
            long reads = m_scene.StoredMaterialReads;
            int taints = TaintCount();

            Send(m_manager, ids);
            Send(m_manager, ids[1], ids[0], GltfMaterialDocument.BlankAssetId, ids[3]);   // moving a material from slot to slot

            // Every id is checked, held ones too (a store that lost an asset must not pass): one read for each distinct id of a message, four and four here, and no inventory read.
            Assert.That(m_scene.StoredMaterialReads, Is.EqualTo(reads + 8));
            Assert.That(TaintCount(), Is.EqualTo(taints));
            Assert.That(m_store.TerrainMaterialStores, Is.EqualTo(stores + 1), "the identical set wrote nothing; the changed one wrote once");
            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(new[] { ids[1], ids[0], GltfMaterialDocument.BlankAssetId, ids[3] }));
        }

        [Test]
        public void AHeldIdWhoseAssetHasGoneIsRefusedLikeAnyOther()
        {
            UUID[] ids = OwnMaterials();
            Send(m_manager, ids);
            Client(m_manager).Alerts.Clear();
            m_scene.TerrainAssetRead = id =>
            {
                if (id == ids[2])
                    return null;   // the store lost it
                m_scene.CommsManager.AssetCache.TryGetAsset(id, AssetRequestInfo.InternalRequest(), out AssetBase asset);
                return asset;
            };

            Send(m_manager, ids);

            Assert.That(Client(m_manager).Alerts, Is.EqualTo(new[] { CouldNotBeSet }));
            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(ids), "refused whole: nothing changed");
        }

        [Test]
        public void AnIdenticalSetAgainWritesNothing()
        {
            UUID[] ids = OwnMaterials();
            Send(m_manager, ids);
            int stores = m_store.TerrainMaterialStores;

            Send(m_manager, ids);

            Assert.That(m_store.TerrainMaterialStores, Is.EqualTo(stores));
        }

        [Test]
        public void AChangedSetKeepsTheOverridesAndTaintsNoTileAndWritesNoRegionSettings()
        {
            Send(m_manager, OwnMaterials());
            m_scene.TerrainMaterials.SetOverrides(new List<GltfOverride> { new GltfOverride { Face = 1, Roughness = 0.5f } });
            int taints = TaintCount();
            int settings = m_store.RegionSettingsStores;

            Send(m_manager, OwnMaterials());

            Assert.That(m_scene.TerrainMaterials.Overrides().Select(o => o.Face), Is.EqualTo(new uint[] { 1 }));
            Assert.That(TaintCount(), Is.EqualTo(taints), "the tile is made from the legacy textures");
            Assert.That(m_store.RegionSettingsStores, Is.EqualTo(settings));
        }

        // Brief 98 (owner decision 2026-11-27, "for now"): no inventory or copy check on a terrain material, as the legacy texture path has none. These replace three tests that pinned the old refusal:
        // AMaterialTheManagerHasNoCopyOfIsRefusedWholeWithTheFixedAlertAndNoId and AStoredMaterialThatIsNotInTheManagersInventoryIsRefused (now these two), and Brief95ANoCopyMaterialThatIsNotAlreadyShownIsRefused...
        [Test]
        public void ANoCopyMaterialAppliesToTheTerrain()
        {
            UUID[] good = OwnMaterials();
            UUID noCopy = OwnMaterial((uint)(PermissionMask.Modify | PermissionMask.Transfer));
            UUID noPermissions = OwnMaterial(0);

            Send(m_manager, good[0], good[1], noCopy, noPermissions);

            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(new[] { good[0], good[1], noCopy, noPermissions }));
            Assert.That(Client(m_manager).Alerts, Is.Empty);
        }

        [Test]
        public void AStoredMaterialThatIsNotInTheManagersInventoryAppliesToTheTerrainAsAnyTextureIdWould()
        {
            UUID[] ids = OwnMaterials();
            UUID foreign = StoreMaterial();

            Send(m_manager, ids[0], ids[1], ids[2], foreign);

            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(new[] { ids[0], ids[1], ids[2], foreign }));
            Assert.That(Client(m_manager).Alerts, Is.Empty);
        }

        [Test]
        public void AMaterialThatFailsTheCheckerIsStillRefusedWholeWithTheFixedAlertAndNoId()
        {
            UUID[] good = OwnMaterials();
            UUID invalid = StoreInvalidMaterial();

            Send(m_manager, good[0], good[1], good[2], invalid);

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(Client(m_manager).Alerts, Is.EqualTo(new[] { CouldNotBeSet }));
            Assert.That(Client(m_manager).Alerts.Single(), Does.Not.Contain(invalid.ToString()));
        }

        [Test]
        public void ALibraryMaterialMayBeSet()
        {
            UUID libraryAsset = StoreMaterial();
            InventoryFolderImpl root = m_scene.CommsManager.LibraryRoot;
            root.Items.Add(new InventoryItemBase(UUID.Random(), LibraryRootFolder.OwnerId) { Name = "library material", AssetType = (int)AssetType.Material, InvType = MaterialInvType, AssetID = libraryAsset, Folder = root.ID });
            UUID[] own = OwnMaterials();

            Send(m_manager, own[0], own[1], own[2], libraryAsset);

            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(new[] { own[0], own[1], own[2], libraryAsset }));
        }

        [Test]
        public void EveryRefusalIsTheOneFixedAlertWhateverTheReason()
        {
            // The alert carries no id and no reason: an id that is not stored, a material that fails the checker, a texture among materials, too few slots, a slot out of range and an
            // asset read that failed are told apart by nothing the manager is shown. (What a mixed message does with a probe id is the next test, and is the one thing that does tell.)
            UUID[] own = OwnMaterials();
            List<string> alerts = new List<string>();
            void Refused(Action send)
            {
                Client(m_manager).Alerts.Clear();
                send();
                alerts.Add(Client(m_manager).Alerts.Single());
            }

            Refused(() => Send(m_manager, own[0], own[1], own[2], UUID.Random()));
            Refused(() => Send(m_manager, own[0], own[1], own[2], StoreInvalidMaterial()));
            Refused(() => Send(m_manager, own[0], own[1], own[2], StoreTexture()));
            Refused(() => Send(m_manager, own[0], own[1], own[2]));
            Refused(() => Client(m_manager).RaiseTerrainDetailTextures(new List<KeyValuePair<int, UUID>> { new KeyValuePair<int, UUID>(7, own[0]) }));
            m_scene.TerrainAssetRead = id => throw new InvalidOperationException("the store is away");
            try
            {
                Refused(() => Send(m_manager, own[0], own[1], own[2], UUID.Random()));
            }
            finally
            {
                m_scene.TerrainAssetRead = null;
            }

            Assert.That(alerts, Has.Count.EqualTo(6));
            Assert.That(alerts.Distinct().ToList(), Is.EqualTo(new[] { CouldNotBeSet }));
        }

        // ---- what a message loads (review: classifying an id loads the whole asset; Chattel and WHIP have no metadata-only call, so the loads are held to what the decision needs)

        /// <summary>A store of big textures that counts the bytes a message loads from it.</summary>
        private long m_bytesLoaded;
        private int m_loads;

        private UUID BigTexture()
        {
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Name = "big texture", Type = (sbyte)AssetType.Texture, Data = new byte[1024 * 1024] };
            m_scene.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.GenericNetRequest());
            return asset.FullID;
        }

        private void CountLoads()
        {
            m_bytesLoaded = 0;
            m_loads = 0;
            m_scene.TerrainAssetRead = id =>
            {
                m_loads++;
                m_scene.CommsManager.AssetCache.TryGetAsset(id, AssetRequestInfo.InternalRequest(), out AssetBase asset);
                m_bytesLoaded += asset?.Data?.Length ?? 0;
                return asset;
            };
        }

        [Test]
        public void AMessageThatAlreadyMixesKnownKindsLoadsNothing()
        {
            SetLegacy(UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random());
            CountLoads();

            // The blank material is a material and a current legacy id is a texture, neither needs a read: the message is refused whole before any asset is touched.
            Send(m_manager, GltfMaterialDocument.BlankAssetId, Legacy[1], BigTexture(), BigTexture());

            Assert.That(m_loads, Is.EqualTo(0));
            Assert.That(m_bytesLoaded, Is.EqualTo(0));
            Assert.That(Client(m_manager).Alerts, Is.EqualTo(new[] { CouldNotBeSet }));
        }

        [Test]
        public void AMixtureStopsLoadingAtTheFirstIdThatConflicts()
        {
            CountLoads();

            // A known material, then a texture that must be loaded to be known: it conflicts, so the other two are never loaded.
            Send(m_manager, GltfMaterialDocument.BlankAssetId, BigTexture(), BigTexture(), BigTexture());

            Assert.That(m_loads, Is.EqualTo(1));
            Assert.That(m_bytesLoaded, Is.EqualTo(1024 * 1024));
            Assert.That(Client(m_manager).Alerts, Is.EqualTo(new[] { CouldNotBeSet }));
        }

        [Test]
        public void FourTexturesNotHeldStillLoadEachOnceBecauseNothingElseTellsTheirKind()
        {
            CountLoads();
            UUID[] ids = { BigTexture(), BigTexture(), BigTexture(), BigTexture() };

            Send(m_manager, ids);

            Assert.That(m_loads, Is.EqualTo(4), "the inherent cost: no metadata-only lookup exists");
            Assert.That(Legacy, Is.EqualTo(ids), "and they are saved as textures");
        }

        [Test]
        public void AMixedMessageRevealsOnlyWhetherTheProbeIsAStoredMaterial()
        {
            // Review finding: three textures and a probe id are saved when the probe is a texture or not stored, and refused with the alert when it is a stored material. That is the
            // whole of what it tells the manager: that the id is a stored asset of type 57, which ViewerAsset (material_id) already tells any viewer that asks, with no permission check.
            UUID[] textures = { StoreTexture(), StoreTexture(), StoreTexture() };
            SetLegacy(textures[0], textures[1], textures[2], UUID.Random());

            Send(m_manager, textures[0], textures[1], textures[2], UUID.Random());           // not stored
            Assert.That(Client(m_manager).Alerts, Is.Empty, "an id that is not stored: saved, silently");
            Send(m_manager, textures[0], textures[1], textures[2], StoreTexture());          // a texture
            Assert.That(Client(m_manager).Alerts, Is.Empty, "a texture: saved, silently");
            Send(m_manager, textures[0], textures[1], textures[2], StoreMaterial());         // a stored material
            Assert.That(Client(m_manager).Alerts, Is.EqualTo(new[] { CouldNotBeSet }), "a stored material: the one fixed alert");
        }

        [Test]
        public void AMixtureOfTexturesAndMaterialsIsRefusedWholeAndChangesNothing()
        {
            UUID[] mats = OwnMaterials();
            UUID[] legacyBefore = Legacy;

            Send(m_manager, mats[0], mats[1], StoreTexture(), mats[3]);

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(Legacy, Is.EqualTo(legacyBefore));
            Assert.That(Client(m_manager).Alerts, Is.EqualTo(new[] { CouldNotBeSet }));
            Assert.That(m_store.RegionSettingsStores, Is.EqualTo(0));
        }

        [Test]
        public void MaterialsForFewerThanFourSlotsAreRefusedWhole()
        {
            UUID[] mats = OwnMaterials();

            Send(m_manager, mats[0], mats[1], mats[2]);

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(Client(m_manager).Alerts, Is.EqualTo(new[] { CouldNotBeSet }));
        }

        [Test]
        public void TwoEntriesForOneSlotAreNotFourSlots()
        {
            UUID[] mats = OwnMaterials();

            Client(m_manager).RaiseTerrainDetailTextures(new List<KeyValuePair<int, UUID>>
            {
                new KeyValuePair<int, UUID>(0, mats[0]), new KeyValuePair<int, UUID>(0, mats[1]), new KeyValuePair<int, UUID>(2, mats[2]), new KeyValuePair<int, UUID>(3, mats[3]),
            });

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(Client(m_manager).Alerts, Is.EqualTo(new[] { CouldNotBeSet }));
        }

        [Test]
        public void ASlotOutsideZeroToThreeIsRefusedWholeAndNothingIsRead()
        {
            UUID[] mats = OwnMaterials();
            long reads = m_scene.StoredMaterialReads;

            Client(m_manager).RaiseTerrainDetailTextures(new List<KeyValuePair<int, UUID>>
            {
                new KeyValuePair<int, UUID>(0, mats[0]), new KeyValuePair<int, UUID>(1, mats[1]), new KeyValuePair<int, UUID>(2, mats[2]), new KeyValuePair<int, UUID>(7, mats[3]),
            });

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(Legacy.Contains(mats[3]), Is.False, "never written over the legacy slots");
            Assert.That(m_scene.StoredMaterialReads, Is.EqualTo(reads));
        }

        [Test]
        public void MoreThanFourEntriesAreRefusedByTheHandlerToo()
        {
            UUID[] mats = OwnMaterials();
            List<KeyValuePair<int, UUID>> five = Message(mats[0], mats[1], mats[2], mats[3], mats[0]);

            Client(m_manager).RaiseTerrainDetailTextures(five);

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(m_store.RegionSettingsStores, Is.EqualTo(0));
        }

        // ---- a read that fails

        [Test]
        public void AStoreReadThatThrowsRefusesTheWholeMessageAndNeverWritesMaterialIdsOverTheLegacySlots()
        {
            // The outage case: four material ids must never be taken for four textures because the store could not answer.
            UUID[] mats = OwnMaterials();
            UUID[] legacyBefore = Legacy;
            m_scene.TerrainAssetRead = id => throw new InvalidOperationException("the asset servers could not be reached");

            Send(m_manager, mats);

            Assert.That(Legacy, Is.EqualTo(legacyBefore));
            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(m_store.RegionSettingsStores + m_store.TerrainMaterialStores + m_store.TerrainMaterialClears, Is.EqualTo(0));
            Assert.That(Client(m_manager).Alerts, Is.EqualTo(new[] { CouldNotBeSet }));
        }

        [Test]
        public void AnIdTheStoreAnswersIsNotStoredIsATextureAsToday()
        {
            UUID[] fresh = { UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random() };

            Send(m_manager, fresh);

            Assert.That(Legacy, Is.EqualTo(fresh), "any id is accepted into the legacy slots, as today");
            Assert.That(Client(m_manager).Alerts, Is.Empty);
        }

        // ---- all textures (a characterisation of today's behaviour, with the two additions)

        [Test]
        public void CharacterisationAllTexturesSetTheLegacySlotsOneSavePerEntryAndTaintTheTileOnceEach()
        {
            UUID[] textures = { StoreTexture(), StoreTexture(), StoreTexture(), StoreTexture() };
            int taints = TaintCount();

            Send(m_manager, textures);

            Assert.That(Legacy, Is.EqualTo(textures));
            Assert.That(m_store.RegionSettingsStores, Is.EqualTo(4), "today's handler saves once per entry");
            Assert.That(TaintCount(), Is.EqualTo(taints + 4), "and taints the map tile once per entry");
            Assert.That(Client(m_manager).Alerts, Is.Empty, "no set to clear: no alert");
            Assert.That(m_store.TerrainMaterialStores + m_store.TerrainMaterialClears, Is.EqualTo(0), "a region with no set never touches its table");
        }

        [Test]
        public void CharacterisationATextureMessageForASingleSlotChangesOnlyThatSlot()
        {
            UUID[] before = Legacy;
            UUID texture = StoreTexture();

            Client(m_manager).RaiseTerrainDetailTextures(new List<KeyValuePair<int, UUID>> { new KeyValuePair<int, UUID>(2, texture) });

            Assert.That(Legacy, Is.EqualTo(new[] { before[0], before[1], texture, before[3] }));
        }

        [Test]
        public void ATextureMessageThatChangesAnIdClearsTheSetAndItsOverridesAndTellsTheManager()
        {
            Send(m_manager, OwnMaterials());
            m_scene.TerrainMaterials.SetOverrides(new List<GltfOverride> { new GltfOverride { Face = 0, Roughness = 0.5f } });
            UUID[] textures = { StoreTexture(), StoreTexture(), StoreTexture(), StoreTexture() };

            Send(m_manager, textures);

            Assert.That(Legacy, Is.EqualTo(textures));
            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(m_scene.TerrainMaterials.Overrides(), Is.Empty);
            Assert.That(m_store.LoadTerrainMaterials(m_regionId), Is.Null);
            Assert.That(Client(m_manager).Alerts, Is.EqualTo(new[] { WereCleared }));
        }

        [Test]
        public void ATextureMessageThatChangesNoIdStillClearsTheSet()
        {
            // Brief 95: this was "does not clear" (a manager editing the heights "sends the ids it was given"). A region with a set tells the materials, never the legacy ids, so no viewer holds
            // these ids to send back: a message of textures is the manager's choice of textures.
            UUID[] textures = { StoreTexture(), StoreTexture(), StoreTexture(), StoreTexture() };
            SetLegacy(textures);
            Send(m_manager, OwnMaterials());

            Send(m_manager, textures);

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(Client(m_manager).Alerts, Is.EqualTo(new[] { WereCleared }));
        }

        [Test]
        public void ATextureIdEqualToACurrentLegacyIdIsClassifiedWithNoRead()
        {
            UUID[] textures = { UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random() };
            SetLegacy(textures);
            long reads = m_scene.StoredMaterialReads;

            Send(m_manager, textures);

            Assert.That(m_scene.StoredMaterialReads, Is.EqualTo(reads), "a current legacy id is a texture; nothing is read");
        }

        [Test]
        public void AtMostFourAssetsAreReadForAMessageAndTheClassificationAndTheRuleShareTheRead()
        {
            UUID[] mats = OwnMaterials();
            long reads = m_scene.StoredMaterialReads;

            Send(m_manager, mats);

            Assert.That(m_scene.StoredMaterialReads - reads, Is.LessThanOrEqualTo(4));
        }

        // ---- brief 95: what stock Firestorm 7.2.5 sends when the material box is unticked and Apply is pressed

        // LLPanelRegionTerrainInfo::sendUpdate sends, in this order: an EstateOwnerMessage "texturedetail" whose four parameters are "%d %s" (slot, the picker's asset id as lower-case text), each
        // null-terminated by the message system; "textureheights" (four "%d %f %f"); "texturecommit" (no parameters). With the box unticked the ids are those of the four TEXTURE pickers, which
        // after a refresh from a region that told materials hold the viewer's own default terrain textures until the manager picks others; a picker left empty sends the null id, which the region's parse drops.
        private static readonly UUID[] ViewerDefaultTextures =
        {
            new UUID("0bc58228-74a0-7e83-89bc-5c23464bcec5"), new UUID("63338ede-0037-c4fd-855b-015d77112fc8"), new UUID("303cd381-8560-7579-23f1-f0a880799740"), new UUID("53a2f406-4895-1d13-d541-d2e3b86bc19c"),
        };

        /// <summary>The bytes of the viewer's parameters for these four picker ids, through the region's own parse, then the event the client stack raises.</summary>
        private void ViewerAppliesTextures(UUID agent, params UUID[] pickerIds)
        {
            List<byte[]> parameters = pickerIds.Select((id, slot) => System.Text.Encoding.UTF8.GetBytes(slot + " " + id.ToString() + "\0")).ToList();
            Assert.That(global::Halcyon.Region.ClientStack.LindenUDP.TerrainDetailMessage.TryParse(parameters, out List<KeyValuePair<int, UUID>> entries), Is.True);
            if (entries.Count > 0)
                Client(agent).RaiseTerrainDetailTextures(entries);
            m_estate.sendRegionHandshakeToAll();   // "texturecommit"
        }

        private UUID[] LastHandshakeIds(UUID agent)
        {
            RegionHandshakeArgs args = Client(agent).RegionHandshakes.Last();
            return new[] { args.terrainDetail0, args.terrainDetail1, args.terrainDetail2, args.terrainDetail3 };
        }

        [Test]
        public void Brief95BackToTexturesWithFourNewTexturesClearsTheSetAndEveryViewerIsToldTheTextures()
        {
            UUID[] mats = OwnMaterials();
            Send(m_manager, mats);
            m_scene.TerrainMaterials.SetOverrides(new List<GltfOverride> { new GltfOverride { Face = 2, Roughness = 0.5f } });
            UUID[] textures = { StoreTexture(), StoreTexture(), StoreTexture(), StoreTexture() };
            Client(m_estateOwner);   // a second viewer in the region
            Client(m_manager).Alerts.Clear();

            ViewerAppliesTextures(m_manager, textures);

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(m_scene.TerrainMaterials.Overrides(), Is.Empty);
            Assert.That(Client(m_manager).Alerts, Is.EqualTo(new[] { WereCleared }));
            Assert.That(LastHandshakeIds(m_manager), Is.EqualTo(textures));
            Assert.That(LastHandshakeIds(m_estateOwner), Is.EqualTo(textures));
        }

        [Test]
        public void Brief95BackToTexturesWithTheViewersDefaultTexturesTheRegionHasNeverStoredClearsTheSet()
        {
            Send(m_manager, OwnMaterials());
            Client(m_manager).Alerts.Clear();

            ViewerAppliesTextures(m_manager, ViewerDefaultTextures);

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(Client(m_manager).Alerts, Is.EqualTo(new[] { WereCleared }));
            Assert.That(LastHandshakeIds(m_manager), Is.EqualTo(ViewerDefaultTextures));
        }

        [Test]
        public void Brief95BackToTexturesWithOnePickerChosenAndThreeEmptyClearsTheSet()
        {
            Send(m_manager, OwnMaterials());
            Client(m_manager).Alerts.Clear();

            ViewerAppliesTextures(m_manager, StoreTexture(), UUID.Zero, UUID.Zero, UUID.Zero);

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(Client(m_manager).Alerts, Is.EqualTo(new[] { WereCleared }));
        }

        [Test]
        public void Brief95BackToTexturesWithTheTexturesTheRegionKeptAsItsLegacyOnesStillClearsTheSet()
        {
            // The region never tells the legacy ids while it has a set, so a viewer in texture mode was not "given" them: choosing them is the manager's choice of textures, and the PBR set must go.
           
            UUID[] textures = { StoreTexture(), StoreTexture(), StoreTexture(), StoreTexture() };
            SetLegacy(textures);
            Send(m_manager, OwnMaterials());
            Client(m_manager).Alerts.Clear();

            ViewerAppliesTextures(m_manager, textures);

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False, "the set is gone");
            Assert.That(Client(m_manager).Alerts, Is.EqualTo(new[] { WereCleared }));
            Assert.That(LastHandshakeIds(m_manager), Is.EqualTo(textures), "and every viewer is told the textures");
        }

        [Test]
        public void ARegionWithNoSetStaysSilentWhenTheTexturesAreTheOnesItHas()
        {
            UUID[] textures = { StoreTexture(), StoreTexture(), StoreTexture(), StoreTexture() };
            SetLegacy(textures);

            ViewerAppliesTextures(m_manager, textures);

            Assert.That(Client(m_manager).Alerts, Is.Empty, "nothing was cleared, so nothing is said");
        }

        // The no-copy rule of ADR 0043 point 4 is withdrawn for land (brief 98): a material the region already shows is reapplied whatever its item has since lost, and so is any other stored material.
        [Test]
        public void Brief95AMaterialTheRegionAlreadyShowsIsReappliedEvenWhenItsItemHasSinceLostCopy()
        {
            UUID[] mats = OwnMaterials();
            Send(m_manager, mats);
            foreach (InventoryItemBase item in m_items)
                item.CurrentPermissions &= ~(uint)PermissionMask.Copy;   // the manager unticks Copy in the item's properties
            Client(m_manager).Alerts.Clear();

            Send(m_manager, mats[0], mats[1], mats[2], mats[3]);

            Assert.That(Client(m_manager).Alerts, Is.Empty);
            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(mats));
        }

        [Test]
        public void ARegionWhoseTableIsUnavailableBehavesAsBeforeForEveryMessage()
        {
            SceneHelper.TearDownScene(m_scene);
            SetUp2Unavailable();
            UUID[] mats = { StoreMaterial(), StoreMaterial(), StoreMaterial(), StoreMaterial() };
            long reads = m_scene.StoredMaterialReads;

            Send(m_manager, mats);

            Assert.That(Legacy, Is.EqualTo(mats), "no classification: the legacy path, as before the feature");
            Assert.That(m_scene.StoredMaterialReads, Is.EqualTo(reads));
        }

        private void SetUp2Unavailable()
        {
            m_clients.Clear();
            m_store = new RecordingDataStore { TerrainMaterialsFailing = true };
            m_scene = SceneHelper.CreateFullScene(9412, 1000, 1000, m_regionId, "Terrain Detail Region", null, m_store);
            typeof(StorageManager).GetField("m_estateDataStore", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_scene.StorageManager, new NoEstateStore());
            global::Halcyon.Configuration.ConfigSource startup = new global::Halcyon.Configuration.ConfigSource();
            startup.AddConfig("Startup").Set("serverside_object_permissions", true);
            new PermissionsModule().Initialize(m_scene, startup);
            ((TestCommunicationsManager)m_scene.CommsManager).Profiles.Set(m_manager, 0);
            m_scene.RegionInfo.EstateSettings.AddEstateManager(m_manager);
            m_estate = new EstateManagementModule();
            m_estate.Initialize(m_scene, new global::Halcyon.Configuration.ConfigSource());
        }

        private int TaintCount()
        {
            return m_scene.MapTileTaintCount;
        }
    }
}
