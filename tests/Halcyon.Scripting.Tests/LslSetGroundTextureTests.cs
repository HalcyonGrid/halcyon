using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Materials;
using Halcyon.Region.CoreModules.World.Permissions;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llSetGroundTexture</c> and <c>TERRAIN_*</c> (handoff brief 123 item B2, batch S1-5, function table 628), on the region's terrain materials (brief 61, ADR 0043). The wiki's rules: the object belongs to
    /// the estate owner or an estate manager; four calls in two minutes; always 0. Halcyon's: the change is what the Terrain tab's messages make (the legacy textures and heights of the region's settings, the
    /// material set, the overrides of the four slots), decided as a whole: textures or materials, never a mixture (the grey the wiki warns of), and a call that cannot be applied entirely changes nothing;
    /// a refusal is one fixed line on the debug channel that names no id.
    /// </summary>
    [TestFixture]
    public class LslSetGroundTextureTests : LslGapFixture
    {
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

        private readonly UUID m_estateOwner = UUID.Random();
        private readonly UUID m_manager = UUID.Random();
        private readonly UUID m_god = UUID.Random();
        private readonly UUID m_stranger = UUID.Random();
        private RecordingDataStore m_store;
        private IEstateModule m_estate;
        private long m_ms;

        [SetUp]
        public void GroundSetUp()
        {
            // The base fixture's region has no store: make one with a recording store, as the terrain tests do, and the real permissions module.
            SceneHelper.TearDownScene(World);
            m_store = new RecordingDataStore();
            World = SceneHelper.CreateFullScene(9437, 1000, 1000, UUID.Random(), "Ground Texture Region", null, m_store);
            typeof(StorageManager).GetField("m_estateDataStore", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(World.StorageManager, new NoEstateStore());
            World.RegionInfo.RegionSettings.OnSave += rs => m_store.StoreRegionSettings(rs);
            World.RegisterModuleInterface<IWorldComm>(Say);
            ConfigSource engineConfig = new ConfigSource();
            engineConfig.AddConfig("Phlox");
            Engine = new MockScriptEngine(World, engineConfig);

            ConfigSource startup = new ConfigSource();
            IConfig config = startup.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            config.Set("allow_grid_gods", true);
            new PermissionsModule().Initialize(World, startup);
            TestCommunicationsManager comms = (TestCommunicationsManager)World.CommsManager;
            comms.Profiles.Set(m_god, 200);
            comms.Profiles.Set(m_manager, 0);
            comms.Profiles.Set(m_stranger, 0);
            World.RegionInfo.EstateSettings.AddEstateManager(m_manager);
            World.RegionInfo.EstateSettings.EstateOwner = m_estateOwner;

            m_estate = Substitute.For<IEstateModule>();
            World.RegisterModuleInterface<IEstateModule>(m_estate);

            m_ms = 10_000_000;
            World.ScriptTerrainClock = () => m_ms;
            StoreBlankMaterial();
        }

        private RegionSettings Settings { get { return World.RegionInfo.RegionSettings; } }

        private UUID[] Legacy { get { return new[] { Settings.TerrainTexture1, Settings.TerrainTexture2, Settings.TerrainTexture3, Settings.TerrainTexture4 }; } }

        private void StoreBlankMaterial()
        {
            Assert.That(GltfMaterialDocument.TryReadJson("{\"asset\":{\"version\":\"2.0\"},\"materials\":[{}]}", out GltfMaterialValues values, out string reason), Is.True, reason);
            World.CommsManager.AssetCache.AddAsset(new AssetBase { FullID = GltfMaterialDocument.BlankAssetId, Name = "blank", Type = (sbyte)AssetType.Material, Data = GltfMaterialDocument.ToAssetBytes(values) }, AssetRequestInfo.GenericNetRequest());
        }

        private UUID StoreMaterial()
        {
            Assert.That(GltfMaterialDocument.TryReadJson("{\"asset\":{\"version\":\"2.0\"},\"materials\":[{\"pbrMetallicRoughness\":{\"metallicFactor\":0.5}}]}", out GltfMaterialValues values, out string reason), Is.True, reason);
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Name = "material", Type = (sbyte)AssetType.Material, Data = GltfMaterialDocument.ToAssetBytes(values) };
            World.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.GenericNetRequest());
            return asset.FullID;
        }

        private UUID StoreTexture()
        {
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Name = "texture", Type = (sbyte)AssetType.Texture, Data = new byte[] { 1, 2, 3, 4 } };
            World.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.GenericNetRequest());
            return asset.FullID;
        }

        private static string Quote(UUID id) { return "\"" + id + "\""; }

        /// <summary>Runs <c>llSetGroundTexture(changes)</c> from an object of <paramref name="owner"/> (the manager by default) and answers what it returned.</summary>
        private int Call(string changes, UUID? owner = null, SceneObjectPart host = null)
        {
            host = host ?? Host(owner ?? m_manager);
            return (int)Run(host, "integer r = -1; default { state_entry() { r = llSetGroundTexture(" + changes + "); } }").ScriptState.Globals[0];
        }

        // ---------------------------------------------------------------- the call and the numbers

        [Test]
        public void TheCallCompilesWithItsSignatureAndTheNumbersAreSecondLifes()
        {
            Assert.That(Compiles("default { state_entry() { integer r = llSetGroundTexture([TERRAIN_DETAIL_1, NULL_KEY]); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { integer r = llSetGroundTexture(); } }"), Is.False, "one argument");
            Assert.That(Compiles("default { state_entry() { integer r = llSetGroundTexture(5); } }"), Is.False, "a list");
            Assert.That(new[] { ScriptBaseClass.TERRAIN_DETAIL_1, ScriptBaseClass.TERRAIN_DETAIL_4, ScriptBaseClass.TERRAIN_HEIGHT_RANGE_SW, ScriptBaseClass.TERRAIN_HEIGHT_RANGE_NE,
                ScriptBaseClass.TERRAIN_PBR_SCALE_1, ScriptBaseClass.TERRAIN_PBR_ROTATION_1, ScriptBaseClass.TERRAIN_PBR_OFFSET_1, ScriptBaseClass.TERRAIN_PBR_OFFSET_4 }, Is.EqualTo(new[] { 0, 3, 4, 7, 8, 12, 16, 19 }));
        }

        // ---------------------------------------------------------------- who may

        [Test]
        public void TheEstateOwnerAManagerAndAGodMaySetTexturesAndAStrangerChangesNothingAndHasNoTurnTaken()
        {
            foreach (UUID who in new[] { m_estateOwner, m_manager, m_god })
            {
                UUID texture = StoreTexture();
                Assert.That(Call("[TERRAIN_DETAIL_2, " + Quote(texture) + "]", who), Is.EqualTo(0));
                Assert.That(Settings.TerrainTexture2, Is.EqualTo(texture), who + " may");
            }

            UUID[] before = Legacy;
            m_ms += 1_000_000;                   // a clean window
            for (int i = 0; i < 6; i++)          // a stranger's calls never use the four turns
                Assert.That(Call("[TERRAIN_DETAIL_1, " + Quote(StoreTexture()) + "]", m_stranger), Is.EqualTo(0));
            Assert.That(Legacy, Is.EqualTo(before));
            Assert.That(Say.Debug, Has.Some.Contains("estate"));
            Say.Debug.Clear();
            UUID again = StoreTexture();
            Assert.That(Call("[TERRAIN_DETAIL_1, " + Quote(again) + "]"), Is.EqualTo(0));
            Assert.That(Settings.TerrainTexture1, Is.EqualTo(again), "the manager still had every turn");
        }

        [Test]
        public void AnObjectADeededToAGroupIsNotAnEstateManagers()
        {
            SceneObjectPart host = Host(m_manager);
            host.GroupID = m_manager;
            UUID[] before = Legacy;

            Call("[TERRAIN_DETAIL_1, " + Quote(StoreTexture()) + "]", host: host);

            Assert.That(Legacy, Is.EqualTo(before), "no more than llManageEstateAccess's rule, which reads the owner of the object");
        }

        // ---------------------------------------------------------------- the legacy textures

        [Test]
        public void ATextureIdSetsTheSlotAndSavesTheRegionsSettingsAndNothingElseChanges()
        {
            UUID[] before = Legacy;
            UUID texture = StoreTexture();
            int saves = m_store.RegionSettingsStores;

            Assert.That(Call("[TERRAIN_DETAIL_3, " + Quote(texture) + "]"), Is.EqualTo(0));

            Assert.That(Legacy, Is.EqualTo(new[] { before[0], before[1], texture, before[3] }));
            Assert.That(m_store.RegionSettingsStores, Is.GreaterThan(saves));
            Assert.That(World.TerrainMaterials.HasMaterials, Is.False);
            m_estate.Received().sendRegionHandshakeToAll();
        }

        [Test]
        public void NullKeyAndTheEmptyStringPutTheDefaultBack()
        {
            Settings.TerrainTexture1 = StoreTexture();
            Settings.TerrainTexture4 = StoreTexture();

            Call("[TERRAIN_DETAIL_1, NULL_KEY, TERRAIN_DETAIL_4, \"\"]");

            Assert.That(Settings.TerrainTexture1, Is.EqualTo(RegionSettings.DEFAULT_TERRAIN_TEXTURE_1));
            Assert.That(Settings.TerrainTexture4, Is.EqualTo(RegionSettings.DEFAULT_TERRAIN_TEXTURE_4));
        }

        [Test]
        public void ANameIsTheTextureOrMaterialOfThatNameInTheObjectsInventory()
        {
            UUID texture = StoreTexture();
            SceneObjectPart host = Host(m_manager);
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "rocks", Type = (int)AssetType.Texture, InvType = (int)InventoryType.Texture, AssetID = texture, OwnerID = m_manager }, false, false);

            Call("[TERRAIN_DETAIL_2, \"rocks\"]", host: host);

            Assert.That(Settings.TerrainTexture2, Is.EqualTo(texture));
        }

        [Test]
        public void ANameThatIsNotThereChangesNothingAndTheWholeCallWithIt()
        {
            UUID[] before = Legacy;

            Call("[TERRAIN_DETAIL_1, " + Quote(StoreTexture()) + ", TERRAIN_DETAIL_2, \"no such item\"]");

            Assert.That(Legacy, Is.EqualTo(before), "all or nothing");
            Assert.That(Say.Debug, Has.Some.Contains("llSetGroundTexture"));
            Assert.That(Say.Debug.Any(s => s.Contains("no such item")), Is.False, "a name a script gave is not echoed");
        }

        // ---------------------------------------------------------------- materials

        [Test]
        public void FourMaterialsAreTheRegionsMaterialSet()
        {
            UUID[] ids = { StoreMaterial(), StoreMaterial(), StoreMaterial(), StoreMaterial() };

            Call("[TERRAIN_DETAIL_1, " + Quote(ids[0]) + ", TERRAIN_DETAIL_2, " + Quote(ids[1]) + ", TERRAIN_DETAIL_3, " + Quote(ids[2]) + ", TERRAIN_DETAIL_4, " + Quote(ids[3]) + "]");

            Assert.That(World.TerrainMaterials.Ids(), Is.EqualTo(ids));
            m_estate.Received().sendRegionHandshakeToAll();
        }

        [Test]
        public void OneMaterialAmongTexturesIsRefusedWholeBecauseAMixtureDrawsGrey()
        {
            UUID[] before = Legacy;

            Call("[TERRAIN_DETAIL_1, " + Quote(StoreMaterial()) + "]");

            Assert.That(World.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(Legacy, Is.EqualTo(before));
            Assert.That(Say.Debug, Has.Some.Contains("mix"));
            m_estate.DidNotReceive().sendRegionHandshakeToAll();
        }

        [Test]
        public void WhenTheRegionHasAMaterialSetOneMaterialReplacesOneSlotAndATextureForOneIsAMixtureAndRefused()
        {
            UUID[] set = { StoreMaterial(), StoreMaterial(), StoreMaterial(), StoreMaterial() };
            World.TerrainMaterials.SetMaterials(set);
            UUID changed = StoreMaterial();

            Call("[TERRAIN_DETAIL_2, " + Quote(changed) + "]");
            Assert.That(World.TerrainMaterials.Ids(), Is.EqualTo(new[] { set[0], changed, set[2], set[3] }));

            Say.Debug.Clear();
            Call("[TERRAIN_DETAIL_3, " + Quote(StoreTexture()) + "]");
            Assert.That(World.TerrainMaterials.Ids(), Is.EqualTo(new[] { set[0], changed, set[2], set[3] }), "unchanged");
            Assert.That(Say.Debug, Has.Some.Contains("mix"));
        }

        [Test]
        public void ResettingOneSlotOfAMaterialSetIsTheBlankMaterialAndResettingAllFourIsTheDefaultTexturesAndClearsTheSet()
        {
            UUID[] set = { StoreMaterial(), StoreMaterial(), StoreMaterial(), StoreMaterial() };
            World.TerrainMaterials.SetMaterials(set);

            Call("[TERRAIN_DETAIL_4, NULL_KEY]");
            Assert.That(World.TerrainMaterials.Ids(), Is.EqualTo(new[] { set[0], set[1], set[2], GltfMaterialDocument.BlankAssetId }));

            Call("[TERRAIN_DETAIL_1, NULL_KEY, TERRAIN_DETAIL_2, NULL_KEY, TERRAIN_DETAIL_3, NULL_KEY, TERRAIN_DETAIL_4, NULL_KEY]");
            Assert.That(World.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(Legacy, Is.EqualTo(new[] { RegionSettings.DEFAULT_TERRAIN_TEXTURE_1, RegionSettings.DEFAULT_TERRAIN_TEXTURE_2, RegionSettings.DEFAULT_TERRAIN_TEXTURE_3, RegionSettings.DEFAULT_TERRAIN_TEXTURE_4 }));
        }

        [Test]
        public void FourTexturesOverAMaterialSetClearTheSetAsTheTerrainTabDoes()
        {
            World.TerrainMaterials.SetMaterials(new[] { StoreMaterial(), StoreMaterial(), StoreMaterial(), StoreMaterial() });
            UUID[] textures = { StoreTexture(), StoreTexture(), StoreTexture(), StoreTexture() };

            Call("[TERRAIN_DETAIL_1, " + Quote(textures[0]) + ", TERRAIN_DETAIL_2, " + Quote(textures[1]) + ", TERRAIN_DETAIL_3, " + Quote(textures[2]) + ", TERRAIN_DETAIL_4, " + Quote(textures[3]) + "]");

            Assert.That(World.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(Legacy, Is.EqualTo(textures));
        }

        [Test]
        public void AMaterialThatFailsTheCheckerIsRefusedWholeAndNoIdIsInTheLine()
        {
            AssetBase bad = new AssetBase { FullID = UUID.Random(), Name = "bad", Type = (sbyte)AssetType.Material, Data = new byte[] { 1, 2, 3, 4, 5 } };
            World.TerrainAssetRead = id => id == bad.FullID ? bad : (World.CommsManager.AssetCache.TryGetAsset(id, AssetRequestInfo.InternalRequest(), out AssetBase found) ? found : null);
            UUID[] set = { StoreMaterial(), StoreMaterial(), StoreMaterial(), StoreMaterial() };
            World.TerrainMaterials.SetMaterials(set);

            Call("[TERRAIN_DETAIL_1, " + Quote(bad.FullID) + "]");

            Assert.That(World.TerrainMaterials.Ids(), Is.EqualTo(set));
            Assert.That(Say.Debug, Is.Not.Empty);
            Assert.That(Say.Debug.Any(s => s.Contains(bad.FullID.ToString())), Is.False);
        }

        [Test]
        public void AFailedAssetReadIsRefusedAndNeverTurnsMaterialsIntoTextures()
        {
            UUID[] before = Legacy;
            World.TerrainAssetRead = id => throw new InvalidOperationException("the asset servers could not be read");

            Call("[TERRAIN_DETAIL_1, " + Quote(StoreMaterial()) + ", TERRAIN_DETAIL_2, " + Quote(StoreMaterial()) + ", TERRAIN_DETAIL_3, " + Quote(StoreMaterial()) + ", TERRAIN_DETAIL_4, " + Quote(StoreMaterial()) + "]");

            Assert.That(Legacy, Is.EqualTo(before));
            Assert.That(World.TerrainMaterials.HasMaterials, Is.False);
        }

        // ---------------------------------------------------------------- heights

        [Test]
        public void EachCornerSetsItsLowAndHighHeights()
        {
            Call("[TERRAIN_HEIGHT_RANGE_SW, 1.5, 21.5, TERRAIN_HEIGHT_RANGE_NW, 2, 22, TERRAIN_HEIGHT_RANGE_SE, 3, 23, TERRAIN_HEIGHT_RANGE_NE, 4, 24]");

            Assert.That(new[] { Settings.Elevation1SW, Settings.Elevation2SW }, Is.EqualTo(new[] { 1.5, 21.5 }));
            Assert.That(new[] { Settings.Elevation1NW, Settings.Elevation2NW }, Is.EqualTo(new[] { 2.0, 22.0 }));
            Assert.That(new[] { Settings.Elevation1SE, Settings.Elevation2SE }, Is.EqualTo(new[] { 3.0, 23.0 }));
            Assert.That(new[] { Settings.Elevation1NE, Settings.Elevation2NE }, Is.EqualTo(new[] { 4.0, 24.0 }));
            m_estate.Received().sendRegionHandshakeToAll();
        }

        [Test]
        public void AHeightThatIsNotANumberRefusesTheWholeCall()
        {
            double before = Settings.Elevation1SW;
            UUID[] textures = Legacy;

            Call("[TERRAIN_DETAIL_1, " + Quote(StoreTexture()) + ", TERRAIN_HEIGHT_RANGE_SW, 5.0, (float)\"nan\"]");
            Call("[TERRAIN_DETAIL_1, " + Quote(StoreTexture()) + ", TERRAIN_HEIGHT_RANGE_SW, 5.0]");
            Call("[TERRAIN_DETAIL_1, " + Quote(StoreTexture()) + ", TERRAIN_HEIGHT_RANGE_SW, \"low\", \"high\"]");

            Assert.That(Settings.Elevation1SW, Is.EqualTo(before));
            Assert.That(Legacy, Is.EqualTo(textures));
        }

        // ---------------------------------------------------------------- the slot's transform

        [Test]
        public void TheScaleRotationAndOffsetOfASlotAreItsOverrideOnEveryTextureOfTheMaterial()
        {
            Call("[TERRAIN_PBR_SCALE_2, <4.0, 5.0, 9.0>, TERRAIN_PBR_ROTATION_2, 0.5, TERRAIN_PBR_OFFSET_2, <0.25, 0.75, 9.0>]");

            GltfOverride slot = World.TerrainMaterials.Overrides().Single(o => o.Face == 1);
            foreach (GltfTextureTransform transform in new[] { slot.BaseColorTransform, slot.NormalTransform, slot.MetallicRoughnessTransform, slot.EmissiveTransform })
            {
                Assert.That(transform.Scale, Is.EqualTo(new[] { 4f, 5f }), "z is ignored");
                Assert.That(transform.Rotation, Is.EqualTo(0.5f));
                Assert.That(transform.Offset, Is.EqualTo(new[] { 0.25f, 0.75f }));
            }
            Assert.That(World.TerrainMaterials.Overrides().Count, Is.EqualTo(1), "only the slot that was named");
            m_estate.Received().sendRegionHandshakeToAll();
        }

        [Test]
        public void ATransformChangesOnlyWhatTheCallNamesAndKeepsTheRestOfTheOverride()
        {
            Call("[TERRAIN_PBR_SCALE_1, <2, 2, 0>, TERRAIN_PBR_ROTATION_1, 1.0]");
            Call("[TERRAIN_PBR_OFFSET_1, <0.5, 0.5, 0>]");

            GltfTextureTransform t = World.TerrainMaterials.Overrides().Single(o => o.Face == 0).BaseColorTransform;
            Assert.That(t.Scale, Is.EqualTo(new[] { 2f, 2f }));
            Assert.That(t.Rotation, Is.EqualTo(1.0f));
            Assert.That(t.Offset, Is.EqualTo(new[] { 0.5f, 0.5f }));
        }

        [Test]
        public void ATransformWithAWrongTypeOrAnInfiniteNumberIsRefusedWholeAndTheOneThatWasFineIsNotApplied()
        {
            Call("[TERRAIN_PBR_ROTATION_1, 0.5, TERRAIN_PBR_SCALE_2, \"big\"]");
            Call("[TERRAIN_PBR_ROTATION_1, 0.5, TERRAIN_PBR_OFFSET_2, <1.0, (float)\"inf\", 0>]");

            Assert.That(World.TerrainMaterials.Overrides(), Is.Empty);
        }

        [Test]
        public void AFourthTexturesWorthOfChangesInTheSameCallAreAppliedInOneHandshake()
        {
            UUID texture = StoreTexture();

            Call("[TERRAIN_DETAIL_1, " + Quote(texture) + ", TERRAIN_HEIGHT_RANGE_SE, 1, 2, TERRAIN_PBR_ROTATION_3, 0.1]");

            Assert.That(Settings.TerrainTexture1, Is.EqualTo(texture));
            Assert.That(Settings.Elevation2SE, Is.EqualTo(2.0));
            Assert.That(World.TerrainMaterials.Overrides().Single().Face, Is.EqualTo(2));
            m_estate.Received(1).sendRegionHandshakeToAll();
        }

        // ---------------------------------------------------------------- the list

        [Test]
        public void AnEntryNoOneCanReadRefusesTheWholeCallAndAnEmptyListIsNothing()
        {
            UUID[] before = Legacy;
            UUID good = StoreTexture();

            foreach (string changes in new[]
            {
                "[TERRAIN_DETAIL_1, " + Quote(good) + ", 99, 1]",                   // a constant that is none
                "[TERRAIN_DETAIL_1, " + Quote(good) + ", \"TERRAIN_DETAIL_2\", 1]", // a string where a constant is
                "[TERRAIN_DETAIL_1]",                                                // the value is missing
                "[TERRAIN_DETAIL_1, 5]",                                             // a number is no texture
                "[TERRAIN_DETAIL_1, " + Quote(good) + ", TERRAIN_DETAIL_1, " + Quote(StoreTexture()) + ", 77]",
            })
            {
                Call(changes);
                Assert.That(Legacy, Is.EqualTo(before), changes);
            }

            Say.Debug.Clear();
            Assert.That(Call("[]"), Is.EqualTo(0));
            m_estate.DidNotReceive().sendRegionHandshakeToAll();
        }

        [Test]
        public void ARepeatedSlotIsTheLastOneGiven()
        {
            UUID first = StoreTexture();
            UUID second = StoreTexture();

            Call("[TERRAIN_DETAIL_1, " + Quote(first) + ", TERRAIN_DETAIL_1, " + Quote(second) + "]");

            Assert.That(Settings.TerrainTexture1, Is.EqualTo(second));
        }

        [Test]
        public void ACallThatChangesNothingTellsNoOne()
        {
            UUID texture = StoreTexture();
            Call("[TERRAIN_DETAIL_1, " + Quote(texture) + "]");
            m_estate.ClearReceivedCalls();

            Call("[TERRAIN_DETAIL_1, " + Quote(texture) + "]");

            m_estate.DidNotReceive().sendRegionHandshakeToAll();
        }

        // ---------------------------------------------------------------- four calls in two minutes, no delay, always 0

        [Test]
        public void TheFifthCallInTwoMinutesIsIgnoredAndTheWindowSlides()
        {
            UUID[] before = Legacy;
            for (int i = 0; i < 4; i++)
            {
                Assert.That(Call("[TERRAIN_DETAIL_1, " + Quote(StoreTexture()) + "]"), Is.EqualTo(0));
                m_ms += 10_000;
            }
            UUID fourth = Settings.TerrainTexture1;

            Assert.That(Call("[TERRAIN_DETAIL_1, " + Quote(StoreTexture()) + "]"), Is.EqualTo(0));

            Assert.That(Settings.TerrainTexture1, Is.EqualTo(fourth), "the fifth did nothing");
            Assert.That(Say.Debug, Has.Some.Contains("four"));

            m_ms += 100_000;                          // the first call is now more than two minutes old
            UUID later = StoreTexture();
            Call("[TERRAIN_DETAIL_1, " + Quote(later) + "]");
            Assert.That(Settings.TerrainTexture1, Is.EqualTo(later));
            Assert.That(before, Is.Not.Null);
        }

        [Test]
        public void ARefusedCallStillCostsATurnSoAScriptCannotProbeForFree()
        {
            for (int i = 0; i < 4; i++)
                Call("[TERRAIN_DETAIL_1, 5]");           // four refusals
            UUID texture = StoreTexture();

            Call("[TERRAIN_DETAIL_1, " + Quote(texture) + "]");

            Assert.That(Settings.TerrainTexture1, Is.Not.EqualTo(texture));
        }

        [Test]
        public void ThereIsNoDelay()
        {
            Call("[TERRAIN_DETAIL_1, " + Quote(StoreTexture()) + "]");

            Assert.That(Delays, Is.Empty);
        }
    }
}
