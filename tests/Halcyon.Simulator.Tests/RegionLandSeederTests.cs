using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Halcyon.ApplicationPlugins.SeedRegion;
using Halcyon.Configuration;
using Halcyon.Data.Null;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// <c>[Startup] seed_land</c> (handoff brief 107, stage 2b): a region's parcels, their environments, the region's script override and the switch "parcels may override", read from one JSON file, once, into a region whose land is still the
    /// one a new region has. Off when the key is unset; the marker <c>seed/&lt;region UUID&gt;.land.done</c> only after everything is applied; a file that is not acceptable is refused whole before anything changes; a failure leaves the
    /// region running with the land it had and writes no marker.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class RegionLandSeederTests
    {
        private sealed class QuietEstateModule : IEstateModule
        {
            public string Name { get { return "Quiet estate module"; } }
            public bool IsSharedModule { get { return false; } }
            public void Initialize(Scene scene, IConfigSource source) { }
            public void PostInitialize() { }
            public void Close() { }
            public uint GetRegionFlags() { return 0; }
            public bool IsManager(UUID avatarID) { return false; }
            public void sendRegionHandshakeToAll() { }
            public void sendRegionInfoPacketToAll() { }
            public EstateResult EstateBanUser(UUID user, bool isBanned) { return EstateResult.Success; }
            public EstateResult EstateAllowUser(UUID user, bool isAllowed) { return EstateResult.Success; }
            public EstateResult EstateAllowGroup(UUID group, bool isAllowed) { return EstateResult.Success; }
            public EstateResult EstateQueryBannedUser(UUID user) { return EstateResult.Success; }
            public EstateResult EstateQueryAllowedUser(UUID user) { return EstateResult.Success; }
            public EstateResult EstateQueryAllowedGroup(UUID group) { return EstateResult.Success; }
        }

        // An environment that takes nothing: the live apply fails after the land has been replaced.
        private sealed class RefusingEnvironment : IExtEnvironment
        {
            public int ParcelEnvironmentVersion(UUID parcelId) { return -1; }
            public bool AllowParcelEnvironment { get { return true; } }
            public bool SetAllowParcelEnvironment(bool allow) { return true; }
            public EnvironmentReadStatus ReadEnvironment(Vector3 position, IReadOnlyList<int> rules, double epochSeconds, out List<object> values, out int badRule) { values = new List<object>(); badRule = 0; return EnvironmentReadStatus.NoParcel; }
            public int SetEnvironment(UUID ownerId, UUID scriptId, Vector3 position, IReadOnlyList<object> rules, Func<string, UUID?> resolveTexture, out string reason) { reason = null; return -3; }
            public string ExportRegionEnvironment() { return null; }
            public bool ImportRegionEnvironment(string llsdXml) { return false; }
            public bool ImportParcelEnvironment(UUID parcelId, int parcelLocalId, string llsdXml) { return false; }
            public bool ImportScriptOverrides(UUID parcelId, int parcelLocalId, IReadOnlyList<object> rules) { return false; }
            public int ReplaceEnvironment(UUID ownerId, UUID scriptId, Vector3 position, string environment, int trackNo, int dayLength, int dayOffset, System.Func<string, UUID?> findInObject, out string reason, out bool say) { reason = null; say = false; return -3; }
        }

        private static readonly UUID Owner = new UUID("5d8a2c10-0000-4000-8000-000000ac0001");
        private static readonly UUID Group = new UUID("5d8a2c10-0000-4000-8000-0000000d0001");

        private string m_dir, m_dataDir;
        private Scene m_scene;
        private LandManagementModule m_land;
        private ExtEnvironmentModule m_environment;
        private NullDataStore m_store;

        [SetUp]
        public void SetUp()
        {
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-seed-land-" + Guid.NewGuid().ToString("N"));
            m_dataDir = Path.Combine(m_dir, "data");
            Directory.CreateDirectory(m_dataDir);
            m_scene = SceneHelper.CreateFullScene(9272, 1000, 1000, UUID.Random(), "Land seeded");
            m_scene.RegisterModuleInterface<IEstateModule>(new QuietEstateModule());
            m_land = new LandManagementModule();
            typeof(LandManagementModule).GetField("m_scene", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(m_land, m_scene);
            m_scene.LandChannel = new LandChannel(m_scene, m_land);
            m_environment = new ExtEnvironmentModule();
            m_environment.Initialize(new ConfigSource());
            m_environment.AddRegion(m_scene);
            m_store = (NullDataStore)m_scene.StorageManager.DataStore;
            m_land.ResetSimLandObjects();
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
            if (Directory.Exists(m_dir))
                Directory.Delete(m_dir, true);
        }

        // ---- the file -------------------------------------------------------------------------------------------------

        private static string Day(string name)
        {
            OSDMap day = DefaultEnvironments.DefaultDayCycle();
            day["name"] = OSD.FromString(name);
            return OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = new OSDMap { ["day_cycle"] = day } });
        }

        // Four quadrants of the 64 by 64 cells: 0 to 31 and 32 to 63 each way.
        private static JsonObject Quadrants()
        {
            JsonObject Parcel(string id, string name, int x0, int y0, int x1, int y1, string env, bool group = false) => new JsonObject
            {
                ["id"] = id, ["name"] = name, ["description"] = "d", ["ownerId"] = (group ? Group : Owner).ToString(), ["groupOwned"] = group,
                ["cells"] = new JsonArray(new JsonArray(x0, y0, x1, y1)), ["environment"] = env,
            };
            return new JsonObject
            {
                ["version"] = 1,
                ["allowParcelEnvironment"] = false,
                ["parcels"] = new JsonArray(
                    Parcel("11111111-0000-4000-8000-000000000001", "North-west", 0, 32, 31, 63, Day("Night")),
                    Parcel("11111111-0000-4000-8000-000000000002", "North-east", 32, 32, 63, 63, Day("Fog"), group: true),
                    Parcel("11111111-0000-4000-8000-000000000003", "South-west", 0, 0, 31, 31, Day("Dusk")),
                    Parcel("11111111-0000-4000-8000-000000000004", "South-east", 32, 0, 63, 31, null)),
            };
        }

        private string Write(JsonNode node)
        {
            string path = Path.Combine(m_dir, "land.json");
            File.WriteAllText(path, node.ToJsonString());
            return path;
        }

        private string Marker { get { return RegionLandSeeder.MarkerPath(m_dataDir, m_scene.RegionInfo.RegionID); } }

        private void AssertLandUntouched()
        {
            ILandObject only = m_land.AllParcels().Single();
            Assert.That(only.getLandBitmap().Cast<bool>().Count(b => b), Is.EqualTo(4096), "still the one whole-region parcel");
            Assert.That(File.Exists(Marker), Is.False);
            Assert.That(m_store.LoadParcelExtEnvironments(m_scene.RegionInfo.RegionID), Is.Empty);
        }

        // ---- off, and the key ------------------------------------------------------------------------------------------

        private static IConfigSource ConfigWith(string value)
        {
            ConfigSource config = new ConfigSource();
            IConfig startup = config.AddConfig("Startup");
            if (value != null)
                startup.Set("seed_land", value);
            return config;
        }

        [Test]
        public void ItIsOffWhenTheKeyIsNotSetAndARelativePathIsReadFromTheConfigurationDirectory()
        {
            Assert.That(RegionLandSeeder.FilePath(ConfigWith(null)), Is.Null);
            Assert.That(RegionLandSeeder.FilePath(ConfigWith("  ")), Is.Null);
            Assert.That(RegionLandSeeder.FilePath(new ConfigSource()), Is.Null);
            Assert.That(RegionLandSeeder.FilePath(ConfigWith("/config/seed/x.land.json")), Is.EqualTo("/config/seed/x.land.json"));
        }

        [Test]
        public void OneFileCannotSeedTwoRegionsAndTheErrorNamesTheKey()
        {
            Assert.That(RegionLandSeeder.Problem(ConfigWith("/x.json"), 2), Does.Contain("seed_land"));
            Assert.That(RegionLandSeeder.Problem(ConfigWith("/x.json"), 1), Is.Null);
            Assert.That(RegionLandSeeder.Problem(ConfigWith(null), 2), Is.Null);
        }

        // ---- seeding ----------------------------------------------------------------------------------------------------

        [Test]
        public void TheParcelsAreMadeWithTheirIdsOwnersGroupsAndCellsCoveringEveryCellOnceAndTheMarkerIsWrittenLast()
        {
            string path = Write(Quadrants());

            Assert.That(RegionLandSeeder.Seed(m_scene, path, m_dataDir), Is.EqualTo(LandSeedOutcome.Seeded));

            List<ILandObject> parcels = m_land.AllParcels().OrderBy(p => p.landData.Name).ToList();
            Assert.That(parcels.Select(p => p.landData.Name), Is.EqualTo(new[] { "North-east", "North-west", "South-east", "South-west" }));
            Assert.That(parcels.Select(p => p.landData.GlobalID.ToString()), Is.EquivalentTo(new[] { "11111111-0000-4000-8000-000000000001", "11111111-0000-4000-8000-000000000002", "11111111-0000-4000-8000-000000000003", "11111111-0000-4000-8000-000000000004" }), "fixed identifiers");

            int[,] owners = new int[64, 64];
            foreach (ILandObject parcel in parcels)
            {
                bool[,] bitmap = parcel.getLandBitmap();
                for (int x = 0; x < 64; x++)
                    for (int y = 0; y < 64; y++)
                        if (bitmap[x, y])
                            owners[x, y]++;
                Assert.That(parcel.landData.Area, Is.EqualTo(32 * 32 * 16), parcel.landData.Name);
            }
            foreach (int count in owners)
                Assert.That(count, Is.EqualTo(1), "every cell in exactly one parcel");

            ILandObject northEast = parcels.Single(p => p.landData.Name == "North-east");
            Assert.That(northEast.landData.IsGroupOwned, Is.True);
            Assert.That(northEast.landData.OwnerID, Is.EqualTo(Group));
            Assert.That(northEast.landData.GroupID, Is.EqualTo(Group), "deeded to the group");
            Assert.That(parcels.Single(p => p.landData.Name == "North-west").landData.OwnerID, Is.EqualTo(Owner));
            Assert.That(m_land.GetLandObject(10f, 200f).landData.Name, Is.EqualTo("North-west"));

            Assert.That(File.Exists(Marker), Is.True);
        }

        [Test]
        public void TheParcelEnvironmentsAreStoredAsAViewerSetsThemAndTheParcelWithNoneHasNoRow()
        {
            RegionLandSeeder.Seed(m_scene, Write(Quadrants()), m_dataDir);

            List<StoredEnvironment> rows = m_store.LoadParcelExtEnvironments(m_scene.RegionInfo.RegionID);
            Assert.That(rows, Has.Count.EqualTo(3));
            Assert.That(rows.Select(r => r.Source), Has.All.EqualTo(StoredEnvironment.SourceViewer));
            Assert.That(rows.Select(r => r.ParcelId.ToString()), Is.EquivalentTo(new[] { "11111111-0000-4000-8000-000000000001", "11111111-0000-4000-8000-000000000002", "11111111-0000-4000-8000-000000000003" }));
            Assert.That(rows.Select(r => r.DayCycle).Any(d => d.Contains("Night")), Is.True);
        }

        [Test]
        public void TheSwitchIsSetThroughTheEnvironmentModuleAndLeftAloneWhenTheFileSaysNothing()
        {
            Assert.That(m_environment.AllowParcelEnvironment, Is.True);
            RegionLandSeeder.Seed(m_scene, Write(Quadrants()), m_dataDir);
            Assert.That(m_environment.AllowParcelEnvironment, Is.False, "the file said so");

            File.Delete(Marker);
            m_land.ResetSimLandObjects();
            JsonObject file = Quadrants();
            file.Remove("allowParcelEnvironment");
            m_environment.SetAllowParcelEnvironment(true);
            RegionLandSeeder.Seed(m_scene, Write(file), m_dataDir);
            Assert.That(m_environment.AllowParcelEnvironment, Is.True, "no key: not touched");
        }

        [Test]
        public void ARegionScriptOverrideAndAParcelsAreApplied()
        {
            JsonObject file = Quadrants();
            JsonArray red = new JsonArray(new JsonObject { ["rule"] = "WATER_FOG", ["args"] = new JsonArray(new JsonArray(0.9, 0.1, 0.1), 3.0, 1.0) });
            file["regionScriptOverrides"] = red.DeepClone();
            ((JsonObject)((JsonArray)file["parcels"])[0])["scriptOverrides"] = red.DeepClone();

            Assert.That(RegionLandSeeder.Seed(m_scene, Write(file), m_dataDir), Is.EqualTo(LandSeedOutcome.Seeded));

            Assert.That(m_store.LoadRegionExtEnvironment(m_scene.RegionInfo.RegionID).ScriptOverrides, Does.Contain("water_fog_color"));
            Assert.That(m_store.LoadParcelExtEnvironments(m_scene.RegionInfo.RegionID).Single(r => r.ParcelId.ToString().EndsWith("1")).ScriptOverrides, Does.Contain("water_fog_color"));
        }

        [Test]
        public void ASecondRunIsNotSeededAgainBecauseOfTheMarkerWhateverTheLandIs()
        {
            string path = Write(Quadrants());
            Assert.That(RegionLandSeeder.Seed(m_scene, path, m_dataDir), Is.EqualTo(LandSeedOutcome.Seeded));
            m_land.ResetSimLandObjects();   // the land is the default again, only the marker says it was used

            Assert.That(RegionLandSeeder.Seed(m_scene, path, m_dataDir), Is.EqualTo(LandSeedOutcome.AlreadySeeded));
            Assert.That(m_land.AllParcels(), Has.Count.EqualTo(1));
        }

        [Test]
        public void LandThatIsNotTheNewRegionsOneIsContentAndIsNeverSeededOver()
        {
            m_land.AddLandObject(WholeParcelAsTwo());
            int parcels = m_land.AllParcels().Count;

            Assert.That(RegionLandSeeder.Seed(m_scene, Write(Quadrants()), m_dataDir), Is.EqualTo(LandSeedOutcome.RegionHasContent));

            Assert.That(m_land.AllParcels(), Has.Count.EqualTo(parcels));
            Assert.That(m_land.AllParcels().Select(p => p.landData.Name), Does.Not.Contain("North-west"));
            Assert.That(File.Exists(Marker), Is.False, "a skipped region is not marked");
        }

        private ILandObject WholeParcelAsTwo()
        {
            ILandObject half = new LandObject(Owner, false, m_scene);
            bool[,] bitmap = new bool[64, 64];
            for (int x = 0; x < 32; x++)
                for (int y = 0; y < 64; y++)
                    bitmap[x, y] = true;
            half.setLandBitmap(bitmap);
            half.landData.Name = "A half";
            return half;
        }

        // ---- a file that is not acceptable -----------------------------------------------------------------------------

        private static IEnumerable<TestCaseData> BadFiles()
        {
            JsonObject Mutate(Action<JsonObject> change) { JsonObject f = Quadrants(); change(f); return f; }
            JsonObject First(JsonObject f) => (JsonObject)((JsonArray)f["parcels"])[0];

            yield return new TestCaseData(Mutate(f => f["version"] = 2)).SetName("AnUnknownVersion");
            yield return new TestCaseData(Mutate(f => f.Remove("parcels"))).SetName("NoParcels");
            yield return new TestCaseData(Mutate(f => ((JsonArray)f["parcels"]).RemoveAt(3))).SetName("ACellThatNoParcelHas");
            yield return new TestCaseData(Mutate(f => First(f)["cells"] = new JsonArray(new JsonArray(0, 32, 40, 63)))).SetName("CellsInTwoParcels");
            yield return new TestCaseData(Mutate(f => First(f)["cells"] = new JsonArray(new JsonArray(0, 32, 31, 64)))).SetName("ACellOutsideTheRegion");
            yield return new TestCaseData(Mutate(f => First(f)["cells"] = new JsonArray(new JsonArray(5, 32, 4, 63)))).SetName("ARectangleBackwards");
            yield return new TestCaseData(Mutate(f => First(f)["id"] = "not a uuid")).SetName("AnIdThatIsNoUuid");
            yield return new TestCaseData(Mutate(f => First(f)["name"] = new string('x', 500))).SetName("ANameThatIsTooLong");
            yield return new TestCaseData(Mutate(f => First(f)["environment"] = "this is not an environment")).SetName("AnEnvironmentTheStoreRefuses");
            yield return new TestCaseData(Mutate(f => First(f)["environment"] = Day("x").Replace("daycycle", "water"))).SetName("AnEnvironmentThatIsNotADayCycle");
            yield return new TestCaseData(Mutate(f => { First(f)["environment"] = null; First(f)["scriptOverrides"] = new JsonArray(new JsonObject { ["rule"] = "WATER_FOG", ["args"] = new JsonArray(new JsonArray(0.9, 0.1, 0.1), 3.0, 1.0) }); }))
                .SetName("AScriptOverrideOnAParcelWithNoEnvironmentOfItsOwn");
            yield return new TestCaseData(Mutate(f => f["regionScriptOverrides"] = new JsonArray(new JsonObject { ["rule"] = "NO_SUCH_RULE", ["args"] = new JsonArray(1) }))).SetName("ARuleThatIsNotOne");
            yield return new TestCaseData(Mutate(f => f["regionScriptOverrides"] = new JsonArray(new JsonObject { ["rule"] = "WATER_FOG", ["args"] = new JsonArray(new JsonArray(7, 0, 0), 3.0, 1.0) }))).SetName("AnOverrideValueOutOfRange");
            yield return new TestCaseData(Mutate(f => { JsonNode deep = new JsonArray(1); for (int i = 0; i < 40; i++) deep = new JsonArray(deep); f["extra"] = deep; })).SetName("NestingDeeperThanTheBound");
        }

        [TestCaseSource(nameof(BadFiles))]
        public void AFileThatIsNotAcceptableIsRefusedWholeBeforeAnythingChangesAndWritesNoMarker(JsonObject file)
        {
            Assert.That(RegionLandSeeder.Seed(m_scene, Write(file), m_dataDir), Is.EqualTo(LandSeedOutcome.Failed));
            AssertLandUntouched();
        }

        [Test]
        public void AFileThatIsNotJsonAFileThatIsNotThereAndAFileOverTheSizeBoundAreFailuresNotCrashes()
        {
            string path = Path.Combine(m_dir, "land.json");
            File.WriteAllText(path, "{ this is not json");
            Assert.That(RegionLandSeeder.Seed(m_scene, path, m_dataDir), Is.EqualTo(LandSeedOutcome.Failed));

            Assert.That(RegionLandSeeder.Seed(m_scene, Path.Combine(m_dir, "absent.json"), m_dataDir), Is.EqualTo(LandSeedOutcome.Failed));

            using (FileStream big = File.Create(path))
                big.SetLength(RegionLandSeeder.MaxFileBytes + 1);
            Assert.That(RegionLandSeeder.Seed(m_scene, path, m_dataDir), Is.EqualTo(LandSeedOutcome.Failed));
            AssertLandUntouched();
        }

        [Test]
        public void MoreParcelsThanTheBoundIsRefusedAndTheBoundIsTheNumberOfCells()
        {
            Assert.That(RegionLandSeeder.MaxParcels, Is.EqualTo(4096), "a parcel is at least one of the 64 by 64 cells");
            JsonObject file = Quadrants();
            JsonArray parcels = (JsonArray)file["parcels"];
            for (int i = 0; i < RegionLandSeeder.MaxParcels + 1; i++)
                parcels.Add(new JsonObject { ["id"] = UUID.Random().ToString(), ["name"] = "n", ["ownerId"] = Owner.ToString(), ["cells"] = new JsonArray(new JsonArray(0, 0, 0, 0)) });

            Assert.That(RegionLandSeeder.Seed(m_scene, Write(file), m_dataDir), Is.EqualTo(LandSeedOutcome.Failed));
            AssertLandUntouched();
        }

        [Test]
        public void ARegionWithNoEnvironmentModuleRefusesAFileThatNeedsOneBeforeChangingAnything()
        {
            m_scene.UnregisterModuleInterface<IExtEnvironment>(m_environment);

            Assert.That(RegionLandSeeder.Seed(m_scene, Write(Quadrants()), m_dataDir), Is.EqualTo(LandSeedOutcome.Failed));
            AssertLandUntouched();
        }

        [Test]
        public void AFailureAfterTheLandWasReplacedPutsTheNewRegionsLandBackAndWritesNoMarker()
        {
            m_scene.UnregisterModuleInterface<IExtEnvironment>(m_environment);
            m_scene.RegisterModuleInterface<IExtEnvironment>(new RefusingEnvironment());

            Assert.That(RegionLandSeeder.Seed(m_scene, Write(Quadrants()), m_dataDir), Is.EqualTo(LandSeedOutcome.Failed));

            Assert.That(m_land.AllParcels(), Has.Count.EqualTo(1), "the region keeps running with the land of a new region");
            Assert.That(m_land.AllParcels().Single().getLandBitmap().Cast<bool>().Count(b => b), Is.EqualTo(4096));
            Assert.That(File.Exists(Marker), Is.False);
        }

        [Test]
        public void AParcelsLandIsAFewOneCellParcelsAndAStripOfThemWhenTheFileSaysSo()
        {
            // A strip of one-cell parcels along the south edge, each with an environment: many parcel rows.
            JsonObject file = new JsonObject { ["version"] = 1, ["parcels"] = new JsonArray() };
            JsonArray parcels = (JsonArray)file["parcels"];
            for (int x = 0; x < 64; x++)
                parcels.Add(new JsonObject { ["id"] = new UUID("22222222-0000-4000-8000-" + x.ToString("x12")).ToString(), ["name"] = "Strip " + x, ["ownerId"] = Owner.ToString(), ["cells"] = new JsonArray(new JsonArray(x, 0, x, 0)), ["environment"] = Day("Strip " + x) });
            parcels.Add(new JsonObject { ["id"] = "22222222-0000-4000-8000-ffffffffffff", ["name"] = "The rest", ["ownerId"] = Owner.ToString(), ["cells"] = new JsonArray(new JsonArray(0, 1, 63, 63)) });

            Assert.That(RegionLandSeeder.Seed(m_scene, Write(file), m_dataDir), Is.EqualTo(LandSeedOutcome.Seeded));
            Assert.That(m_land.AllParcels(), Has.Count.EqualTo(65));
            Assert.That(m_store.LoadParcelExtEnvironments(m_scene.RegionInfo.RegionID), Has.Count.EqualTo(64));
        }
    }
}
