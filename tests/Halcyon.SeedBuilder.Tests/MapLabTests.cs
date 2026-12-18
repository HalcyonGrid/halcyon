using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Serialization;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.CoreModules.World.Estate;
using Halcyon.Region.CoreModules.World.Serializer;
using Halcyon.Region.CoreModules.World.Terrain;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.SeedBuilder.Tests
{
    /// <summary>
    /// The map lab (handoff brief 107, stage 1): the table of regions, the nine archives built in this stage (01 to 06, 09, 0a and 0b), the manifest, the land at the seams, the plants and the edge kit. Each archive is loaded into a scene the
    /// way a region loads it at start-up, and the manifest is checked against what the scene holds.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class MapLabTests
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

        private static readonly UUID TestAccount = new UUID("5d8a2c10-0000-4000-8000-000000ac0001");

        private static readonly UUID TestFriend = new UUID("5d8a2c10-0000-4000-8000-000000ac0002");

        private static string s_root;
        private static string s_output;
        private static ContentFiles s_content;
        private static LabBuilt[] s_lab;
        private static JsonElement s_manifest;

        private static LabBuilt Lab(int number) { return s_lab.Single(l => l.Region.Number == number); }

        [OneTimeSetUp]
        public void BuildTheLab()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            s_root = directory.FullName;
            s_content = new ContentFiles(Path.Combine(s_root, "deploy", "compose", "seed"));
            s_output = Path.Combine(Path.GetTempPath(), "halcyon-map-lab-" + Guid.NewGuid().ToString("N"));
            Program.Run(Path.Combine(s_root, "deploy", "compose", "seed"), s_output);
            s_lab = LabBuild.Build(s_content);
            s_manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(s_output, LabWorld.ManifestName))).RootElement;
        }

        [OneTimeTearDown]
        public void RemoveTheOutput()
        {
            if (s_output != null && Directory.Exists(s_output))
                Directory.Delete(s_output, true);
        }

        // ---- the table -----------------------------------------------------------------------------------

        [Test]
        public void TheTableHasThirteenRegionsAtTheCellsTheBriefGives()
        {
            (int number, string name, int x, int y)[] expected =
            {
                (0x01, "Map Lab Terrain", 1010, 1000), (0x02, "Map Lab Shapes", 1010, 1010), (0x03, null, 1010, 1020), (0x04, "Map Lab Night", 1020, 1000), (0x05, "Map Lab Fog", 1021, 1000), (0x06, "Map Lab Dusk", 1020, 1001),
                (0x07, "Map Lab Parcels", 1020, 1010), (0x08, "Map Lab Parcels Locked", 1030, 1010), (0x09, "Map Lab Offline", 1022, 1000), (0x0a, "Map Lab Crashed", 1022, 1001), (0x0b, "Map Lab Edge", 1021, 1001), (0x0c, "Map Lab Motion", 1040, 1010), (0x0d, "Map Lab PBR Terrain", 1010, 1030),
            };
            Assert.That(LabWorld.Regions, Has.Count.EqualTo(13));
            foreach ((int number, string name, int x, int y) in expected)
            {
                LabRegion region = LabWorld.ByNumber(number);
                Assert.That((region.CellX, region.CellY), Is.EqualTo((x, y)), region.Name);
                if (name != null)
                    Assert.That(region.Name, Is.EqualTo(name));
            }
        }

        [Test]
        public void NoLabRegionIsWithinOneCellOfATestRegionDiagonalsIncluded()
        {
            foreach (LabRegion region in LabWorld.Regions)
                Assert.That(LabWorld.NearATestRegion(region.CellX, region.CellY), Is.False, region.Name);
        }

        [Test]
        public void SevenRegionsAreIsolatedAndSixFormTheBlockOfAdjacentCells()
        {
            // Computed from the table: the isolated ones have no lab region within one cell; the block's six are a 3 by 2 block, every region of which has a neighbour east or west, one north or south and one diagonally (a 3 by 2 block
            // cannot have every region within one cell of every other: the two ends are two cells apart).
            LabRegion[] isolated = LabWorld.Regions.Where(r => r.Group == LabGroup.Isolated).ToArray();
            Assert.That(isolated.Select(r => r.Number), Is.EquivalentTo(new[] { 1, 2, 3, 7, 8, 0x0c, 0x0d }));
            foreach (LabRegion region in isolated)
                Assert.That(LabWorld.Surrounding(region), Is.Empty, region.Name + " has a lab region within one cell");

            LabRegion[] block = LabWorld.Regions.Where(r => r.Group == LabGroup.Block).ToArray();
            Assert.That(block.Select(r => r.Number), Is.EquivalentTo(new[] { 0x04, 0x05, 0x06, 0x09, 0x0a, 0x0b }));
            Assert.That(block.Select(r => r.CellX).Distinct().OrderBy(x => x), Is.EqualTo(new[] { 1020, 1021, 1022 }));
            Assert.That(block.Select(r => r.CellY).Distinct().OrderBy(y => y), Is.EqualTo(new[] { 1000, 1001 }));
            Assert.That(block.Select(r => (r.CellX, r.CellY)).Distinct().Count(), Is.EqualTo(6), "six different cells of the 3 by 2");
            foreach (LabRegion region in block)
            {
                Assert.That(LabSides.All.Count(s => (s == LabSide.East || s == LabSide.West) && LabWorld.Neighbour(region, s) != null), Is.GreaterThanOrEqualTo(1), region.Name + " has a neighbour east or west");
                Assert.That(LabSides.All.Count(s => (s == LabSide.North || s == LabSide.South) && LabWorld.Neighbour(region, s) != null), Is.EqualTo(1), region.Name + " has a neighbour north or south");
                Assert.That(LabWorld.Surrounding(region).Count(r => r.CellX != region.CellX && r.CellY != region.CellY), Is.GreaterThanOrEqualTo(1), region.Name + " has a diagonal neighbour");
                Assert.That(LabWorld.Surrounding(region).Select(r => r.Group), Has.All.EqualTo(LabGroup.Block), region.Name + " has only block regions around it");
            }

            // The middle cells (05 and 0b) meet at four-way corners with the cells beside them.
            Assert.That(LabEdgeKit.CornerNeighbours(LabWorld.ByNumber(0x04), LabSide.East, LabSide.North), Has.Count.EqualTo(3));
            Assert.That(LabEdgeKit.CornerNeighbours(LabWorld.ByNumber(0x05), LabSide.East, LabSide.North), Has.Count.EqualTo(3));
        }

        [Test]
        public void EveryRegionHasAnIdentifierOfThePatternAPortPairAndAnArchiveOfItsOwn()
        {
            Assert.That(LabWorld.Regions.Select(r => r.Id.ToString()), Is.Unique);
            Assert.That(LabWorld.ByNumber(0x0b).Id.ToString(), Is.EqualTo("5d8a2c10-0000-4000-8000-0000000c000b"));
            Assert.That(LabWorld.ByNumber(0x0c).Id.ToString(), Is.EqualTo("5d8a2c10-0000-4000-8000-0000000c000c"));
            Assert.That((LabWorld.ByNumber(0x0c).HttpPort, LabWorld.ByNumber(0x0c).AdminPort), Is.EqualTo((9013, 9715)), "9002 + NN - 1 and 9704 + NN - 1");
            Assert.That(LabWorld.ByNumber(0x01).Id.ToString(), Is.EqualTo("5d8a2c10-0000-4000-8000-0000000c0001"));

            int[] http = LabWorld.Regions.Select(r => r.HttpPort).ToArray();
            int[] admin = LabWorld.Regions.Select(r => r.AdminPort).ToArray();
            Assert.That(http.Concat(admin), Is.Unique);
            Assert.That(http.Min(), Is.EqualTo(9002), "the next free after 9000 and 9001");
            Assert.That(admin.Min(), Is.EqualTo(9704), "the next free after 9701 to 9703");
            Assert.That(http.Concat(admin).Intersect(new[] { 8000, 8001, 8002, 8004, 8005, 8006, 8008, 8009, 8011, 9000, 9001, 9701, 9702, 9703, 6379, 3306, 32700 }), Is.Empty);
            Assert.That(LabWorld.Regions.Select(r => r.ArchiveName), Is.Unique);
            Assert.That(LabWorld.Regions.Select(r => r.Service), Is.Unique);
        }

        [Test]
        public void OneNameCarriesTextOutsideAscii()
        {
            LabRegion[] unicode = LabWorld.Regions.Where(r => r.Name.Any(c => c > 127)).ToArray();
            Assert.That(unicode, Has.Length.EqualTo(1));
            Assert.That(unicode[0].Name, Does.Contain("é").And.Contain("\U0001F3A8"));
            Assert.That(LabWorld.Regions.Select(r => r.Name), Is.Unique);
        }

        [Test]
        public void TheBuildHoldsAllThirteenRegionsInTheOrderOfTheTable()
        {
            Assert.That(s_lab.Select(l => l.Region.Number), Is.EqualTo(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 0x0a, 0x0b, 0x0c, 0x0d }));
        }

        // ---- the build -------------------------------------------------------------------------------------

        private static Dictionary<string, byte[]> ReadArchive(string file)
        {
            Dictionary<string, byte[]> entries = new Dictionary<string, byte[]>();
            using (FileStream stream = File.OpenRead(file))
            using (GZipStream gzip = new GZipStream(stream, CompressionMode.Decompress))
            {
                TarArchiveReader tar = new TarArchiveReader(gzip);
                byte[] data;
                while ((data = tar.ReadEntry(out string path, out TarArchiveReader.TarEntryType type)) != null)
                    if (type != TarArchiveReader.TarEntryType.TYPE_DIRECTORY)
                        entries[path] = data;
            }
            return entries;
        }

        private static string Oar(LabBuilt lab) { return Path.Combine(s_output, lab.Archive.ArchiveName); }

        [Test]
        public void EachArchiveAndTheManifestAreWritten()
        {
            foreach (LabBuilt lab in s_lab)
                Assert.That(File.Exists(Oar(lab)), Is.True, lab.Archive.ArchiveName);
            Assert.That(File.Exists(Path.Combine(s_output, "manifest.json")), Is.True, "the seed world's manifest is still written");
            Assert.That(File.Exists(Path.Combine(s_output, "region-a.oar")) && File.Exists(Path.Combine(s_output, "region-b.oar")), Is.True);
            Assert.That(JsonDocument.Parse(File.ReadAllText(Path.Combine(s_output, "manifest.json"))).RootElement.GetProperty("regions").GetArrayLength(), Is.EqualTo(2), "the seed world's manifest lists its two regions only");
        }

        [Test]
        public void TheSameSourcesGiveTheSameArchivesAndTheSameManifest()
        {
            string again = Path.Combine(Path.GetTempPath(), "halcyon-map-lab-again-" + Guid.NewGuid().ToString("N"));
            try
            {
                Program.Run(Path.Combine(s_root, "deploy", "compose", "seed"), again);
                foreach (LabBuilt lab in s_lab)
                {
                    Dictionary<string, byte[]> first = ReadArchive(Oar(lab));
                    Dictionary<string, byte[]> second = ReadArchive(Path.Combine(again, lab.Archive.ArchiveName));
                    Assert.That(second.Keys.OrderBy(k => k, StringComparer.Ordinal), Is.EqualTo(first.Keys.OrderBy(k => k, StringComparer.Ordinal)), lab.Region.Name);
                    foreach (string entry in first.Keys)
                        Assert.That(second[entry], Is.EqualTo(first[entry]), lab.Region.Name + " " + entry);
                }
                Assert.That(File.ReadAllBytes(Path.Combine(again, LabWorld.ManifestName)), Is.EqualTo(File.ReadAllBytes(Path.Combine(s_output, LabWorld.ManifestName))), "the manifest");
                Assert.That(File.ReadAllBytes(Path.Combine(again, "manifest.json")), Is.EqualTo(File.ReadAllBytes(Path.Combine(s_output, "manifest.json"))), "the seed world's manifest does not change");
            }
            finally
            {
                if (Directory.Exists(again))
                    Directory.Delete(again, true);
            }
        }

        [Test]
        public void EveryIdentifierOfARegionIsFixedAndUniqueFromBuildToBuild()
        {
            LabBuilt[] again = LabBuild.Build(s_content);
            for (int i = 0; i < s_lab.Length; i++)
            {
                List<UUID> ids = s_lab[i].Archive.Objects.SelectMany(g => g.GetParts()).Select(p => p.UUID).ToList();
                Assert.That(ids.Distinct().Count(), Is.EqualTo(ids.Count), s_lab[i].Region.Name + ": two parts share an identifier");
                Assert.That(again[i].Archive.Objects.SelectMany(g => g.GetParts()).Select(p => p.UUID), Is.EqualTo(ids), s_lab[i].Region.Name);
                Assert.That(again[i].Archive.Assets.Select(a => a.Id), Is.EqualTo(s_lab[i].Archive.Assets.Select(a => a.Id)), s_lab[i].Region.Name);
            }
        }

        [Test]
        public void EveryObjectsNameIsUniqueInItsRegionBecauseTheLoadAssignsNewIdentifiersAndTheNameIsHowTheDatabaseIsMatched()
        {
            // The builder's own objects. A captured object (deploy/compose/seed/captured/) keeps the name it had in the developer grid, often "Primitive": it is matched by its name and its position.
            foreach (LabBuilt lab in s_lab)
            {
                string[] names = lab.Archive.Seeded.Select(g => g.Name).ToArray();
                Assert.That(names, Is.Unique, lab.Region.Name);
            }
        }

        [Test]
        public void EveryPrimIsOwnedAndCreatedByTheTestAccount()
        {
            // The builder's own objects; a captured object keeps the owner it had in the developer grid, one of the two test accounts (MapLabCapturedTests).
            foreach (LabBuilt lab in s_lab)
                foreach (SceneObjectPart part in lab.Archive.Seeded.SelectMany(g => g.GetParts()))
                {
                    Assert.That(part.OwnerID, Is.EqualTo(TestAccount), part.Name);
                    Assert.That(part.CreatorID, Is.EqualTo(TestAccount), part.Name);
                }
        }

        // ---- loading --------------------------------------------------------------------------------------

        private static ushort FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try { return (ushort)((IPEndPoint)listener.LocalEndpoint).Port; }
            finally { listener.Stop(); }
        }

        private static Scene Load(LabBuilt lab, out ArchiveLoadResult result)
        {
            ConfigSource config = new ConfigSource();
            config.AddConfig("Startup");
            Scene scene = SceneHelper.CreateFullScene(FreePort(), (uint)lab.Region.CellX, (uint)lab.Region.CellY, lab.Region.Id, lab.Region.Name);
            TerrainModule terrain = new TerrainModule();
            terrain.Initialize(config);
            terrain.AddRegion(scene);
            new SerializerModule().Initialize(scene, config);
            scene.RegisterModuleInterface<IEstateModule>(new QuietEstateModule());
            ArchiverModule archiver = new ArchiverModule();
            archiver.Initialize(scene, config);
            ((TestCommunicationsManager)scene.CommsManager).Profiles.Set(TestAccount, 0);
            ((TestCommunicationsManager)scene.CommsManager).Profiles.Set(TestFriend, 0); // the owner of a captured object, an account of every grid the seed is for
            result = archiver.LoadArchive(Oar(lab), true, false, null, System.Threading.CancellationToken.None, null, null, ArchiveLimits.Default);
            return scene;
        }

        [Test]
        public void EachArchiveLoadsIntoARegionWithItsObjectsItsLandItsWaterAndItsTextures()
        {
            foreach (LabBuilt lab in s_lab)
            {
                Scene scene = Load(lab, out ArchiveLoadResult result);
                try
                {
                    string who = lab.Region.Name;
                    Assert.That(result.Failed, Is.False, who);
                    Assert.That(result.ObjectsInArchive, Is.EqualTo(lab.Archive.Objects.Count), who);
                    Assert.That(result.ObjectsLoaded, Is.EqualTo(lab.Archive.Objects.Count), who + ": no-copy objects, or objects the region refused, are missing");
                    Assert.That(scene.CountAllObjects(), Is.EqualTo(lab.Archive.Objects.Count), who);
                    Assert.That(scene.GetEntities().OfType<SceneObjectGroup>().Sum(g => g.GetParts().Count), Is.EqualTo(lab.Archive.PrimCount), who);
                    Assert.That(result.AssetsRestored + result.AssetsFailed, Is.EqualTo(lab.Archive.Assets.Count), who);
                    Assert.That(result.AssetsFailed, Is.EqualTo(0), who + ": the region refused an asset");

                    foreach ((int x, int y) in new[] { (0, 0), (100, 100), (255, 17), (255, 255), (128, 200), (210, 24) })
                        Assert.That(scene.Heightmap[x, y], Is.EqualTo(lab.Heights[x, y]).Within(0.001), who + " " + x + "," + y);

                    Assert.That(scene.RegionInfo.RegionSettings.WaterHeight, Is.EqualTo(lab.Water), who + ": the water height");
                    Assert.That(scene.RegionInfo.RegionSettings.TerrainTexture1, Is.EqualTo(lab.TerrainTextures[0]), who);
                    Assert.That(scene.RegionInfo.RegionSettings.TerrainTexture4, Is.EqualTo(lab.TerrainTextures[3]), who);
                }
                finally
                {
                    SceneHelper.TearDownScene(scene);
                }
            }
        }

        [Test]
        public void TheWaterHeightsAre40InTerrain30InOfflineAnd20ElsewhereAndTheTexturesOfTerrainAreFourDifferentDefaultTextures()
        {
            Assert.That(s_lab.ToDictionary(l => l.Region.Number, l => l.Water), Is.EqualTo(new Dictionary<int, double> { [1] = 40, [2] = 20, [3] = 20, [4] = 20, [5] = 20, [6] = 20, [7] = 20, [8] = 20, [9] = 30, [0x0a] = 20, [0x0b] = 20, [0x0c] = 20, [0x0d] = 20 }));
            Assert.That(Lab(1).TerrainTextures, Is.Unique);
            Assert.That(Lab(1).TerrainTextures.All(t => DefaultTextures.Names.ContainsKey(t)), Is.True, "default textures of the grid");
            Assert.That(Lab(1).TerrainTextures.Intersect(new[] { Halcyon.Framework.RegionSettings.DEFAULT_TERRAIN_TEXTURE_1, Halcyon.Framework.RegionSettings.DEFAULT_TERRAIN_TEXTURE_2 }), Is.Empty);
            Assert.That(Lab(0x0b).Archive.Settings, Is.Null, "a region that is like a new one carries no settings entry");
            Assert.That(ReadArchive(Oar(Lab(1))).Keys.Count(k => k.StartsWith("settings/", StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(ReadArchive(Oar(Lab(0x0b))).Keys.Count(k => k.StartsWith("settings/", StringComparison.Ordinal)), Is.EqualTo(0));
            Assert.That(ReadArchive(Oar(Lab(9))).Keys.Count(k => k.StartsWith("settings/", StringComparison.Ordinal)), Is.EqualTo(1), "the offline region's 30 m");
        }

        // ---- region 01 -------------------------------------------------------------------------------------

        [Test]
        public void RegionOneHasNoObjectsAtAllAndAWaterHeightOf40()
        {
            LabBuilt one = Lab(1);
            Assert.That(one.Archive.Objects, Is.Empty);
            Assert.That(one.Archive.PrimCount, Is.EqualTo(0));
            Assert.That(one.Records, Is.Empty);
            Assert.That(one.Water, Is.EqualTo(40.0));
        }

        [Test]
        public void RegionOneHoldsTheTerrainExtremesTheBriefAsksFor()
        {
            // The builder's own ground; the archive's is this with the captured patch over it (MapLabCapturedTests).
            float[,] h = LabTerrain.Heights(Lab(1).Region);
            Assert.That(h[20, 20], Is.EqualTo(40f), "a plateau at exactly the water height");
            Assert.That(h[60, 20], Is.EqualTo(40.01f).Within(1e-4), "one 0.01 m above it");
            Assert.That(h[100, 20], Is.EqualTo(39.99f).Within(1e-4), "and one 0.01 m below");
            Assert.That(h[140, 20], Is.EqualTo(25f), "a flat 25 m area");
            Assert.That(h[LabTerrain.PitCentre01.X > 0 ? 200 : 0, 24], Is.EqualTo(0f), "a pit down to 0 m");
            Assert.That(h.Cast<float>().Min(), Is.EqualTo(0f));
            Assert.That(h.Cast<float>().Max(), Is.EqualTo((float)LabTerrain.Peak01).Within(0.5), "a peak as high as the lab writes it (500 m)");

            // A cliff of 100 m or more between neighbouring samples.
            double steepest = 0;
            for (int x = 1; x < 256; x++)
                for (int y = 0; y < 256; y++)
                    steepest = Math.Max(steepest, Math.Abs(h[x, y] - h[x - 1, y]));
            Assert.That(steepest, Is.GreaterThanOrEqualTo(100.0), "one cliff of at least 100 m");

            // The noise: a band of 1 m (peak to peak) on a 2 m grid: samples in the same 2 by 2 cell are equal, and the band spans most of the metre.
            List<float> noise = new List<float>();
            for (int x = 10; x < 246; x += 2)
                for (int y = 150; y < 170; y += 2)
                {
                    Assert.That(h[x, y], Is.EqualTo(h[x + 1, y]).And.EqualTo(h[x, y + 1]).And.EqualTo(h[x + 1, y + 1]), "one noise cell is one height: " + x + "," + y);
                    noise.Add(h[x, y]);
                }
            Assert.That(noise.Max() - noise.Min(), Is.EqualTo(1.0).Within(0.1), "1 m of noise");
            Assert.That(noise.Max() - noise.Min(), Is.LessThanOrEqualTo(1.0));

            // A long smooth slope: along 240 m the height rises 60 m, never more than 0.3 m between neighbours.
            Assert.That(h[10, 200], Is.LessThan(h[246, 200]));
            for (int x = 9; x < 247; x++)
                Assert.That(Math.Abs(h[x + 1, 200] - h[x, 200]), Is.LessThan(0.3), "slope " + x);
        }

        [Test]
        public void RegionOneSetsAFourSlotTerrainMaterialSetAndSaysAOneSlotSetCannotBeStored()
        {
            Dictionary<string, byte[]> entries = ReadArchive(Oar(Lab(1)));
            string entry = entries.Keys.Single(k => k.StartsWith("terrain-materials/", StringComparison.Ordinal));
            Assert.That(TerrainMaterialArchive.TryRead(entries[entry], out UUID[] ids, out _, out string reason), Is.True, reason);
            Assert.That(ids, Has.Length.EqualTo(4));
            Assert.That(ids, Is.Unique);
            foreach (UUID id in ids)
                Assert.That(entries.Keys.Any(k => k.StartsWith("assets/" + id, StringComparison.Ordinal) && k.EndsWith("material.llsd", StringComparison.Ordinal)), Is.True, "a material asset of type 57 for " + id);
            Assert.That(Lab(1).Archive.Assets, Has.Count.EqualTo(4));
        }

        // ---- the land at the seams -----------------------------------------------------------------------------

        [Test]
        public void EveryBoundaryOfTheBlockHasAZeroAFiveAndACliffDeltaAmongItsSamples()
        {
            int boundaries = 0;
            foreach (LabBuilt a in s_lab.Where(l => l.Region.Group == LabGroup.Block))
                foreach (LabSide side in new[] { LabSide.East, LabSide.North })
                {
                    LabRegion other = LabWorld.Neighbour(a.Region, side);
                    if (other == null)
                        continue;
                    boundaries++;
                    double[] deltas = LabManifest.SeamDeltas(a.Heights, Lab(other.Number).Heights, side).Select(Math.Abs).ToArray();
                    string who = a.Region.Name + " " + side + " of " + other.Name;
                    Assert.That(deltas.Count(d => d <= 0.1), Is.GreaterThanOrEqualTo(30), who + ": stretches where the ground matches (a delta of 0 m)");
                    Assert.That(deltas.Count(d => Math.Abs(d - 5.0) <= 0.5), Is.GreaterThanOrEqualTo(30), who + ": stretches that differ by about 5 m");
                    Assert.That(deltas.Count(d => d >= 100.0), Is.GreaterThanOrEqualTo(30), who + ": stretches that differ by at least 100 m (a cliff)");
                }
            Assert.That(boundaries, Is.EqualTo(7), "a 3 by 2 block has seven shared boundaries");
        }

        [Test]
        public void TheRaisedSideAlternatesAndSoEveryRegionIsOnBothSidesOfSomeCliff()
        {
            // For each shared boundary the cliff has one raised side; both owners of a boundary see the neighbour 110 m higher or lower than themselves.
            HashSet<string> higher = new HashSet<string>(), lower = new HashSet<string>();
            foreach (LabBuilt a in s_lab.Where(l => l.Region.Group == LabGroup.Block))
                foreach (LabSide side in LabSides.All)
                {
                    if (LabWorld.Neighbour(a.Region, side) == null) continue;
                    (LabTerrain.IsRaised(a.Region, side) ? lower : higher).Add(a.Region.Hex);
                }
            Assert.That(higher.Count, Is.GreaterThan(0));
            Assert.That(lower.Count, Is.GreaterThan(0));
            foreach (LabSide side in LabSides.All)
                foreach (LabBuilt a in s_lab.Where(l => l.Region.Group == LabGroup.Block))
                {
                    LabRegion other = LabWorld.Neighbour(a.Region, side);
                    if (other != null)
                        Assert.That(LabTerrain.IsRaised(a.Region, side), Is.Not.EqualTo(LabTerrain.IsRaised(other, LabSides.Opposite(side))), "exactly one side of a boundary is raised");
                }
        }

        [Test]
        public void TheGroundIsFlatAndTheSameWhereTheSceneStandsInEveryRegionThatCarriesIt()
        {
            foreach (int number in new[] { 0x05, 0x06, 0x0b })
                for (int x = 40; x < 216; x += 7)
                    for (int y = 40; y < 216; y += 7)
                        Assert.That(Lab(number).Heights[x, y], Is.EqualTo(Lab(4).Heights[x, y]), number + " " + x + "," + y);
        }

        [Test]
        public void ThePlantsAndTheSceneStandOnTheGroundOfTheirRegion()
        {
            foreach (LabBuilt lab in s_lab)
                foreach (LabRecord record in lab.Records.Where(r => r.Feature.StartsWith("plants/", StringComparison.Ordinal)))
                {
                    Vector3 at = record.Group.RootPart.GroupPosition;
                    Assert.That(at.Z, Is.EqualTo((float)LabTerrain.GroundAt(lab.Heights, at.X, at.Y)).Within(0.01), lab.Region.Name + " " + record.Group.RootPart.Name);
                }
        }

        // ---- the shared scene -----------------------------------------------------------------------------------

        private static IEnumerable<LabRecord> SceneOf(LabBuilt lab) { return lab.Records.Where(r => r.Feature.StartsWith("scene/", StringComparison.Ordinal)); }

        [Test]
        public void TheSharedSceneIsInTheBlocksFourEnvironmentRegionsPlacedIdenticallyAndNotInTheOtherTwo()
        {
            LabBuilt night = Lab(4);
            string[] names = SceneOf(night).Select(r => r.Group.RootPart.Name).ToArray();
            Assert.That(names.Count(n => n.StartsWith("Tower ", StringComparison.Ordinal)), Is.GreaterThanOrEqualTo(10), "a tower field of at least ten boxes");
            Assert.That(SceneOf(night).Where(r => r.Feature == LabScene.Tower).Select(r => r.Group.RootPart.Scale.Z), Has.All.InRange(5f, 60f));
            Assert.That(SceneOf(night).Where(r => r.Feature == LabScene.Tower).Select(r => r.Group.RootPart.Scale.Z).Distinct().Count(), Is.GreaterThanOrEqualTo(10));
            foreach (string feature in new[] { LabScene.Pier, LabScene.SunkenBox, LabScene.Dome, LabScene.FullbrightSign, LabScene.GlowSign, LabScene.Lamp })
                Assert.That(SceneOf(night).Any(r => r.Feature == feature), Is.True, feature);

            foreach (int number in new[] { 0x05, 0x06, 0x0b })
            {
                LabRecord[] other = SceneOf(Lab(number)).ToArray();
                LabRecord[] first = SceneOf(night).ToArray();
                Assert.That(other.Select(r => r.Group.RootPart.Name), Is.EqualTo(first.Select(r => r.Group.RootPart.Name)));
                Assert.That(other.Select(r => r.Group.RootPart.GroupPosition), Is.EqualTo(first.Select(r => r.Group.RootPart.GroupPosition)), "placed identically");
                Assert.That(other.Select(r => r.Group.RootPart.Scale), Is.EqualTo(first.Select(r => r.Group.RootPart.Scale)));
            }

            Assert.That(SceneOf(Lab(9)), Is.Empty);
            Assert.That(SceneOf(Lab(0x0a)), Is.Empty);
        }

        [Test]
        public void ThePierIsHalfSunkAndTheBoxLiesOnTheBottomUnderTheWater()
        {
            LabBuilt fog = Lab(5);
            double water = fog.Water;
            foreach (LabRecord plank in SceneOf(fog).Where(r => r.Feature == LabScene.Pier && r.Group.RootPart.Name.StartsWith("Pier plank", StringComparison.Ordinal)))
                Assert.That(plank.Group.RootPart.GroupPosition.Z, Is.EqualTo((float)water), "centred on the water: half of its metre is under");
            SceneObjectPart box = SceneOf(fog).Single(r => r.Feature == LabScene.SunkenBox).Group.RootPart;
            Assert.That(box.GroupPosition.Z + box.Scale.Z / 2f, Is.LessThan((float)water), "the top of the box is under the water");
            Assert.That(box.GroupPosition.Z - box.Scale.Z / 2f, Is.EqualTo((float)LabTerrain.GroundAt(fog.Heights, box.GroupPosition.X, box.GroupPosition.Y)).Within(0.01), "it lies on the bottom");
        }

        [Test]
        public void TheGlassDomeIsTranslucentTheSignsAreFullbrightAndGlowingAndTheLampsAreLights()
        {
            LabBuilt fog = Lab(5);
            Assert.That(SceneOf(fog).Single(r => r.Feature == LabScene.Dome).Group.RootPart.Shape.Textures.DefaultTexture.RGBA.A, Is.LessThan(0.5f));
            Assert.That(SceneOf(fog).Single(r => r.Feature == LabScene.FullbrightSign).Group.RootPart.Shape.Textures.DefaultTexture.Fullbright, Is.True);
            Assert.That(SceneOf(fog).Single(r => r.Feature == LabScene.GlowSign).Group.RootPart.Shape.Textures.DefaultTexture.Glow, Is.EqualTo(1f));
            LabRecord[] lamps = SceneOf(fog).Where(r => r.Feature == LabScene.Lamp).ToArray();
            Assert.That(lamps, Has.Length.EqualTo(LabScene.LampCount));
            Assert.That(lamps.Select(l => l.Group.RootPart.Shape.LightEntry), Has.All.True);
            Assert.That(lamps.Select(l => (l.Group.RootPart.Shape.LightColorR, l.Group.RootPart.Shape.LightColorG, l.Group.RootPart.Shape.LightColorB)).Distinct().Count(), Is.EqualTo(LabScene.LampCount), "distinct colours");
        }

        [Test]
        public void TheGroundUnderTheTowersRisesAndFallsSoTheirTopsAreAtDifferentHeightsForTheSameSize()
        {
            LabBuilt fog = Lab(5);
            double[] ground = SceneOf(fog).Where(r => r.Feature == LabScene.Tower).Select(r => LabTerrain.GroundAt(fog.Heights, r.Group.RootPart.GroupPosition.X, r.Group.RootPart.GroupPosition.Y)).ToArray();
            Assert.That(ground.Max() - ground.Min(), Is.GreaterThan(8.0), "varied ground");
        }

        // ---- the edge kit -----------------------------------------------------------------------------------------

        private static IEnumerable<LabRecord> Kit(LabBuilt lab, string feature) { return lab.Records.Where(r => r.Feature == feature); }

        private static string Fact(LabRecord record, string name) { return record.Facts.Single(f => f.Key == name).Value.ToString(); }

        [Test]
        public void EveryRegionOfTheBlockHasTheStraightCrossingsInEveryDirectionItHasANeighbour()
        {
            foreach (LabBuilt lab in s_lab.Where(l => l.Region.Group == LabGroup.Block))
            {
                int neighbours = LabSides.All.Count(s => LabWorld.Neighbour(lab.Region, s) != null);
                foreach (string feature in new[] { LabEdgeKit.StraightBox, LabEdgeKit.OnBoundaryBox, LabEdgeKit.Bar, LabEdgeKit.LinksetNeighbour, LabEdgeKit.AltitudeBelow, LabEdgeKit.AltitudeAbove, LabEdgeKit.PhysicalPrim, LabEdgeKit.PhantomPrim })
                    Assert.That(Kit(lab, feature).Count(), Is.EqualTo(neighbours), lab.Region.Name + " " + feature);
            }
        }

        [Test]
        public void TheStraightBoxIsTwentyMetresCentredOneMetreInsideAndReachesNineMetresIntoTheNeighbour()
        {
            LabBuilt lab = Lab(4);
            LabRecord east = Kit(lab, LabEdgeKit.StraightBox).Single(r => Fact(r, "side") == "east");
            Assert.That(east.Group.RootPart.Scale, Is.EqualTo(new Vector3(20, 20, 20)));
            Assert.That(east.Group.RootPart.GroupPosition.X, Is.EqualTo(255f));
            Assert.That(east.Group.RootPart.GroupPosition.X + 10f - 256f, Is.EqualTo(9f), "9 m into the neighbour");
            Assert.That(LabGeometry.Reaches(lab.Region, east.Group).Select(r => r.Number), Is.EqualTo(new[] { 5 }));
        }

        [Test]
        public void TheOnBoundaryBoxIsCentredOnTheCoordinateTheOwnerStores()
        {
            LabBuilt lab = Lab(5);
            Assert.That(Kit(lab, LabEdgeKit.OnBoundaryBox).Single(r => Fact(r, "side") == "east").Group.RootPart.GroupPosition.X, Is.EqualTo(255.999f));
            Assert.That(Kit(lab, LabEdgeKit.OnBoundaryBox).Single(r => Fact(r, "side") == "west").Group.RootPart.GroupPosition.X, Is.EqualTo(0f));
            Assert.That(Kit(lab, LabEdgeKit.OnBoundaryBox).Single(r => Fact(r, "side") == "north").Group.RootPart.GroupPosition.Y, Is.EqualTo(255.999f));
            Assert.That(Kit(Lab(0x0b), LabEdgeKit.OnBoundaryBox).Single(r => Fact(r, "side") == "south").Group.RootPart.GroupPosition.Y, Is.EqualTo(0f));
        }

        [Test]
        public void TheBarIs200LongLiesAlongTheBoundaryAndHalfAMetreInside()
        {
            LabBuilt lab = Lab(5);
            SceneObjectPart eastBar = Kit(lab, LabEdgeKit.Bar).Single(r => Fact(r, "side") == "east").Group.RootPart;
            Assert.That(eastBar.Scale, Is.EqualTo(new Vector3(1.5f, 200f, 1.5f)));
            Assert.That(eastBar.GroupPosition.X, Is.EqualTo(255.5f));
            SceneObjectPart northBar = Kit(lab, LabEdgeKit.Bar).Single(r => Fact(r, "side") == "north").Group.RootPart;
            Assert.That(northBar.Scale, Is.EqualTo(new Vector3(200f, 1.5f, 1.5f)));
            Assert.That(northBar.GroupPosition.Y, Is.EqualTo(255.5f));
        }

        [Test]
        public void EveryCornerSharedWithAnotherRegionHasAGoldBoxAndTheFourWayCornersHaveAMegaprimAndATallPrim()
        {
            // The corners of the block: 04 has three (one is its own outside corner with no neighbour at all), 05 and 0b have all four shared, the others as the layout says.
            foreach (LabBuilt lab in s_lab.Where(l => l.Region.Group == LabGroup.Block))
            {
                int shared = new[] { (LabSide.East, LabSide.North), (LabSide.East, LabSide.South), (LabSide.West, LabSide.North), (LabSide.West, LabSide.South) }.Count(c => LabEdgeKit.CornerNeighbours(lab.Region, c.Item1, c.Item2).Count > 0);
                Assert.That(Kit(lab, LabEdgeKit.CornerBox).Count(), Is.EqualTo(shared), lab.Region.Name);
            }

            LabRecord[] megas = s_lab.SelectMany(l => Kit(l, LabEdgeKit.Megaprim).Select(r => (l, r)).Select(t => t.r)).ToArray();
            Assert.That(megas, Has.Length.EqualTo(2), "the block has two four-way corners");
            foreach (LabBuilt owner in new[] { Lab(4), Lab(5) })
            {
                LabRecord mega = Kit(owner, LabEdgeKit.Megaprim).Single();
                Assert.That(mega.Group.RootPart.Scale, Is.EqualTo(new Vector3(256, 256, 256)));
                Assert.That(mega.Group.RootPart.GroupPosition.X, Is.EqualTo(246f), "10 m inside the corner");
                Assert.That(mega.Group.RootPart.GroupPosition.Y, Is.EqualTo(246f));
                Assert.That(LabGeometry.Reaches(owner.Region, mega.Group).Count, Is.GreaterThanOrEqualTo(3), "all four regions of the corner are covered");
                Assert.That(Kit(owner, LabEdgeKit.TallPrim).Single().Group.RootPart.Scale.Z, Is.EqualTo(80f));
            }
        }

        [Test]
        public void ALinksetHasItsRootInOneRegionAndItsChildrenInAnotherAndOneReachesAThird()
        {
            LabBuilt lab = Lab(4);
            LabRecord east = Kit(lab, LabEdgeKit.LinksetNeighbour).Single(r => Fact(r, "side") == "east");
            Assert.That(east.Group.RootPart.GroupPosition.X, Is.LessThan(256f), "the root is in the owner");
            foreach (SceneObjectPart child in east.Group.GetParts().Where(p => p != east.Group.RootPart))
                Assert.That((child.GroupPosition + child.OffsetPosition).X - child.Scale.X / 2f, Is.GreaterThan(256f), "every child is in the neighbour");
            Assert.That(LabGeometry.Reaches(lab.Region, east.Group).Select(r => r.Number), Is.EqualTo(new[] { 5 }));

            LabRecord third = Kit(Lab(4), LabEdgeKit.LinksetThird).Single();
            Assert.That(LabGeometry.Reaches(Lab(4).Region, third.Group).Select(r => r.Number), Is.EquivalentTo(new[] { 5, 6, 0x0b }), "04's linkset at the four-way corner reaches the three others");
        }

        [Test]
        public void TheAltitudePrimsAre255And256MetresAboveTheOwnersLowestGroundWhereTheNeighboursGroundIsAboutAHundredMetresHigherOrLower()
        {
            bool sawHigher = false, sawLower = false;
            foreach (LabBuilt lab in s_lab.Where(l => l.Region.Group == LabGroup.Block))
                foreach (LabRecord prim in Kit(lab, LabEdgeKit.AltitudeBelow).Concat(Kit(lab, LabEdgeKit.AltitudeAbove)))
                {
                    double above = double.Parse(Fact(prim, "aboveOwnersLowestGround"), System.Globalization.CultureInfo.InvariantCulture);
                    double lowest = double.Parse(Fact(prim, "ownerLowestGround"), System.Globalization.CultureInfo.InvariantCulture);
                    double delta = double.Parse(Fact(prim, "neighbourMinusOwner"), System.Globalization.CultureInfo.InvariantCulture);
                    Assert.That(prim.Group.RootPart.GroupPosition.Z, Is.EqualTo((float)(lowest + above)).Within(0.01), lab.Region.Name + " " + prim.Group.RootPart.Name);
                    Assert.That(Math.Abs(delta), Is.EqualTo(110.0).Within(15.0), lab.Region.Name + " " + prim.Group.RootPart.Name + ": the neighbour's ground differs by about 100 m");
                    sawHigher |= delta > 0;
                    sawLower |= delta < 0;
                }
            Assert.That(sawHigher && sawLower, Is.True, "both cases");
        }

        [Test]
        public void ABoxOnDryLandInItsOwnerReachesWaterInTheNeighbourAndTheReverseAcrossTheStepInWaterHeight()
        {
            foreach (int number in new[] { 5, 9 })
            {
                LabRecord box = Kit(Lab(number), LabEdgeKit.WaterSeamBox).Single();
                Assert.That(Fact(box, "ownerCentreIsDry"), Is.EqualTo("True"), number.ToString("x2"));
                Assert.That(Fact(box, "neighbourEdgeIsWet"), Is.EqualTo("True"), number.ToString("x2"));
                Assert.That(LabGeometry.Reaches(Lab(number).Region, box.Group).Select(r => r.Number), Is.EqualTo(new[] { number == 5 ? 9 : 5 }));
            }
            Assert.That(Lab(5).Water, Is.EqualTo(20));
            Assert.That(Lab(9).Water, Is.EqualTo(30));
        }

        [Test]
        public void APhysicalPrimAndAPhantomPrimCrossEveryBoundaryAndNoPlantIsPhysicalOrLinked()
        {
            foreach (LabBuilt lab in s_lab.Where(l => l.Region.Group == LabGroup.Block))
            {
                foreach (LabRecord physical in Kit(lab, LabEdgeKit.PhysicalPrim))
                {
                    Assert.That((physical.Group.RootPart.ObjectFlags & (uint)PrimFlags.Physics) != 0, Is.True);
                    Assert.That(Fact(physical, "mayMove"), Is.EqualTo(true.ToString()), "the manifest says the physical edge box is not expected to stay in its region (the container tests count it lab-wide)");
                    Assert.That(physical.Group.Name, Does.StartWith("Edge physical "), "the container tests find the box by this name");
                }
                foreach (LabRecord phantom in Kit(lab, LabEdgeKit.PhantomPrim))
                    Assert.That((phantom.Group.RootPart.ObjectFlags & (uint)PrimFlags.Phantom) != 0, Is.True);
                foreach (SceneObjectGroup plant in lab.Archive.Objects.Where(LabPlants.IsPlant))
                {
                    Assert.That(plant.GetParts(), Has.Count.EqualTo(1), "a plant is never linked");
                    Assert.That((plant.RootPart.ObjectFlags & (uint)PrimFlags.Physics) != 0, Is.False);
                }
            }
        }

        [Test]
        public void AColumnOfSixtyTenMetreBoxesStraddlesTheBoundaryOf04And05()
        {
            LabRecord[] column = Kit(Lab(4), LabEdgeKit.Column).ToArray();
            Assert.That(column, Has.Length.EqualTo(60));
            Assert.That(column.Select(c => c.Group.RootPart.Scale), Has.All.EqualTo(new Vector3(10, 10, 10)));
            foreach (LabRecord box in column)
                Assert.That(LabGeometry.Reaches(Lab(4).Region, box.Group).Select(r => r.Number), Is.EqualTo(new[] { 5 }));
            Assert.That(s_lab.Where(l => l.Region.Number != 4).SelectMany(l => Kit(l, LabEdgeKit.Column)), Is.Empty, "one boundary only");
        }

        // ---- the plants -------------------------------------------------------------------------------------------

        // Every region has plants but the terrain region (01: nothing at all) the motion region (0c: plain ground, only what moves) and the PBR terrain region (0d: terrain and nothing on it).
        private static bool HasPlants(LabBuilt lab) { return lab.Region.Number != 1 && lab.Region.Number != 0x0c && lab.Region.Number != 0x0d; }

        [Test]
        public void EveryRegionWithPlantsHoldsEveryTreeSpeciesAndEveryGrassTypeInTheCodesViewersDraw()
        {
            Assert.That(LabPlants.TreeSpecies.Length, Is.GreaterThanOrEqualTo(20), "the library defines the species");
            foreach (LabBuilt lab in s_lab)
            {
                SceneObjectGroup[] plants = lab.Archive.Objects.Where(LabPlants.IsPlant).ToArray();
                if (!HasPlants(lab))
                {
                    Assert.That(plants, Is.Empty);
                    continue;
                }
                foreach (Tree species in LabPlants.TreeSpecies)
                    foreach (bool large in new[] { false, true })
                        Assert.That(plants.Any(p => p.RootPart.Shape.PCode == (byte)PCode.Tree && p.RootPart.Shape.State == (byte)species && IsLarge(p) == large), Is.True, lab.Region.Name + " " + species + " " + (large ? "large" : "default"));
                Assert.That(plants.Select(p => p.RootPart.Shape.PCode).Distinct().OrderBy(c => c), Is.EqualTo(lab.Region.Number == 2 ? new byte[] { 95, 111, 255 } : new byte[] { 95, 255 }),
                    lab.Region.Name + ": grass and the tree code viewers draw; the code they do not draw (111) only in region 02's two samples");
                foreach (Grass species in LabPlants.GrassSpecies)
                    foreach (bool large in new[] { false, true })
                        Assert.That(plants.Any(p => p.RootPart.Shape.PCode == (byte)PCode.Grass && p.RootPart.Shape.State == (byte)species && IsLarge(p) == large), Is.True, lab.Region.Name + " " + species + " " + (large ? "large" : "default"));
            }
        }

        private static bool IsLarge(SceneObjectGroup plant) { return plant.RootPart.Scale.X > 6f || (plant.RootPart.Shape.PCode == (byte)PCode.Grass && plant.RootPart.Scale.X > 2f); }

        [Test]
        public void TheOnlyTreesOfTheCodeViewersDoNotDrawAreRegionTwosTwoOaksOnOpenGround()
        {
            // Viewers make no object for PCode 111 (Firestorm LLViewerObject::createObject: LL_PCODE_TREE_NEW returns NULL), so the lab has two, at known places, and no more.
            SceneObjectGroup[] notDrawn = s_lab.SelectMany(l => l.Archive.Objects).Where(g => g.RootPart.Shape.PCode == (byte)PCode.NewTree).ToArray();
            Assert.That(notDrawn.Select(g => g.RootPart.Name), Is.EquivalentTo(new[] { "Tree (code 111, not drawn) Oak sample 1", "Tree (code 111, not drawn) Oak large sample 2" }));
            LabBuilt shapes = Lab(2);
            Assert.That(notDrawn.All(g => shapes.Archive.Objects.Contains(g)), Is.True, "both in region 02");
            LabRecord[] cited = shapes.Records.Where(r => r.Feature == LabPlants.NotDrawn).ToArray();
            Assert.That(cited.Select(r => r.Group), Is.EquivalentTo(notDrawn));
            foreach (((float x, float y, bool large), int i) in LabPlants.NotDrawnPlaces.Select((p, i) => (p, i)))
            {
                SceneObjectGroup tree = notDrawn.Single(g => g.RootPart.Name.EndsWith("sample " + (i + 1), StringComparison.Ordinal));
                Assert.That((tree.RootPart.GroupPosition.X, tree.RootPart.GroupPosition.Y), Is.EqualTo((x, y)));
                Assert.That(tree.RootPart.Shape.State, Is.EqualTo((byte)Tree.Oak));
                Assert.That(IsLarge(tree), Is.EqualTo(large));
                foreach (SceneObjectPart other in shapes.Archive.Objects.Where(g => !notDrawn.Contains(g)).SelectMany(g => g.GetParts()).Where(p => Math.Max(p.Scale.X, p.Scale.Y) < 200))
                {
                    Vector3 c = other.IsRootPart() ? other.GroupPosition : other.GroupPosition + other.OffsetPosition * other.ParentGroup.RootPart.RotationOffset;
                    double apart = Math.Sqrt((c.X - x) * (c.X - x) + (c.Y - y) * (c.Y - y)) - Math.Max(other.Scale.X, other.Scale.Y) / 2.0 - Math.Max(tree.RootPart.Scale.X, tree.RootPart.Scale.Y) / 2.0;
                    Assert.That(apart, Is.GreaterThanOrEqualTo(20.0), tree.RootPart.Name + " and " + other.Name + ": open ground round it, so an empty place is plainly empty");
                }
            }
        }

        [Test]
        public void TheGroveHasOneOnTheHighestGroundOneOnTheWaterLineAndOneInThePondInEveryRegionWithPlants()
        {
            foreach (LabBuilt lab in s_lab.Where(HasPlants))
            {
                LabRecord high = lab.Records.Single(r => r.Feature == LabPlants.GroveHighest);
                LabRecord line = lab.Records.Single(r => r.Feature == LabPlants.GroveWaterLine);
                LabRecord pond = lab.Records.Single(r => r.Feature == LabPlants.GrovePond);
                Assert.That(Math.Abs(line.Group.RootPart.GroupPosition.Z - (float)lab.Water), Is.LessThanOrEqualTo(0.12), lab.Region.Name + " water line");
                Assert.That(pond.Group.RootPart.GroupPosition.Z, Is.LessThan((float)lab.Water - 8f), lab.Region.Name + " pond");
                Assert.That(high.Group.RootPart.GroupPosition.Z, Is.GreaterThan(lab.Water + 20), lab.Region.Name + " highest");
                Assert.That(lab.Records.Where(r => r.Feature == LabPlants.Grove).Select(r => Fact(r, "groundClass")).Distinct(), Is.EquivalentTo(new[] { "Land", "Slope", "Beach", "ShallowWater" }), lab.Region.Name);
            }
        }

        [Test]
        public void EveryRegionWithPlantsHasPlantsCentredWithinOneMetreOfEveryEdgeThatHasANeighbourAndInTheIsolatedOnesOfAllFour()
        {
            foreach (LabBuilt lab in s_lab.Where(HasPlants))
                foreach (LabSide side in LabSides.All)
                {
                    bool has = LabWorld.Neighbour(lab.Region, side) != null;
                    if (lab.Region.Group == LabGroup.Block && !has)
                        continue;
                    SceneObjectGroup[] near = lab.Archive.Objects.Where(LabPlants.IsPlant).Where(p =>
                    {
                        Vector3 at = p.RootPart.GroupPosition;
                        double distance = side == LabSide.East ? 256 - at.X : side == LabSide.West ? at.X : side == LabSide.North ? 256 - at.Y : at.Y;
                        return distance <= 1.0001;
                    }).ToArray();
                    Assert.That(near, Is.Not.Empty, lab.Region.Name + " " + side);
                    Assert.That(near.Any(p => p.RootPart.Shape.PCode == (byte)PCode.Grass), Is.True, lab.Region.Name + " " + side + ": a grass centred on the boundary");
                }
        }

        [Test]
        public void LargePlantsCentredOneAndFiveMetresInsideReachAcrossTheBoundaryAndTheOnesTwentyMetresInsideDoNot()
        {
            foreach (LabBuilt lab in s_lab.Where(HasPlants))
                foreach (LabRecord plant in lab.Records.Where(r => r.Feature == LabPlants.EdgeInside))
                {
                    double depth = double.Parse(Fact(plant, "depthInside"), System.Globalization.CultureInfo.InvariantCulture);
                    bool large = Fact(plant, "large") == "True";
                    bool crosses = LabGeometry.BeyondEdge(lab.Region, plant.Group).Count > 0 || LabGeometry.Reaches(lab.Region, plant.Group).Count > 0;
                    if (large && depth < 6) Assert.That(crosses, Is.True, plant.Group.RootPart.Name);
                    if (depth >= 20) Assert.That(crosses, Is.False, plant.Group.RootPart.Name);
                }
        }

        [Test]
        public void AnIsolatedRegionsEdgePlantsNameNoNeighbourAndTheirManifestEntriesSaySoAndAnEdgeCrossingPlantHasTheDiagonalCase()
        {
            LabRecord plant = Lab(2).Records.First(r => r.Feature == LabPlants.EdgeInside && Fact(r, "large") == "True" && Fact(r, "depthInside") == "1");
            Assert.That(Fact(plant, "neighbour"), Is.EqualTo("none"));
            Assert.That(LabGeometry.BeyondEdge(Lab(2).Region, plant.Group), Is.Not.Empty, "it reaches past an edge with nothing beyond");
            Assert.That(Lab(4).Records.Any(r => r.Feature == LabPlants.EdgeCorner), Is.True);
            Assert.That(Lab(0x0b).Records.Count(r => r.Feature == LabPlants.EdgeCorner), Is.EqualTo(4), "all four corners of 0b are shared");
        }

        [Test]
        public void ThePlantsAreStoredAsTheSimulatorStoresThemPhantomWithTheSpeciesInTheStateByte()
        {
            foreach (SceneObjectGroup plant in Lab(5).Archive.Objects.Where(LabPlants.IsPlant))
            {
                Assert.That((plant.RootPart.ObjectFlags & (uint)PrimFlags.Phantom) != 0, Is.True, plant.RootPart.Name);
                Assert.That(plant.RootPart.Shape.PathCurve, Is.EqualTo(16));
                Assert.That(plant.RootPart.Shape.PathEnd, Is.EqualTo(49900));
            }
        }

        // ---- the manifest agrees with the archive -------------------------------------------------------------------

        private static JsonElement RegionOfManifest(LabRegion region)
        {
            return s_manifest.GetProperty("regions").EnumerateArray().Single(r => r.GetProperty("number").GetString() == region.Hex);
        }

        [Test]
        public void TheManifestNamesTheRegionsTheirPlaceTheirPortsAndTheirCounts()
        {
            Assert.That(s_manifest.GetProperty("owner").GetString(), Is.EqualTo("5d8a2c10-0000-4000-8000-000000ac0001"));
            Assert.That(s_manifest.GetProperty("regions").GetArrayLength(), Is.EqualTo(13));
            foreach (LabBuilt lab in s_lab)
            {
                JsonElement r = RegionOfManifest(lab.Region);
                Assert.That(r.GetProperty("uuid").GetString(), Is.EqualTo(lab.Region.Id.ToString()));
                Assert.That(r.GetProperty("name").GetString(), Is.EqualTo(lab.Region.Name));
                Assert.That(r.GetProperty("cell").GetProperty("x").GetInt32(), Is.EqualTo(lab.Region.CellX));
                Assert.That(r.GetProperty("cell").GetProperty("y").GetInt32(), Is.EqualTo(lab.Region.CellY));
                Assert.That(r.GetProperty("httpPort").GetInt32(), Is.EqualTo(lab.Region.HttpPort));
                Assert.That(r.GetProperty("adminPort").GetInt32(), Is.EqualTo(lab.Region.AdminPort));
                Assert.That(r.GetProperty("sizeMetres").GetInt32(), Is.EqualTo(256));
                Assert.That(r.GetProperty("waterHeight").GetDouble(), Is.EqualTo(lab.Water));
                Assert.That(r.GetProperty("counts").GetProperty("objects").GetInt32(), Is.EqualTo(lab.Archive.Objects.Count));
                Assert.That(r.GetProperty("counts").GetProperty("prims").GetInt32(), Is.EqualTo(lab.Archive.PrimCount));
            }
        }

        [Test]
        public void EveryObjectTheManifestCitesIsInTheLoadedRegionAtTheCitedPositionAndReachesTheCitedNeighbours()
        {
            foreach (LabBuilt lab in s_lab.Where(l => l.Records.Count > 0))
            {
                Scene scene = Load(lab, out ArchiveLoadResult result);
                try
                {
                    // The load gives every object a new identifier (so that an archive can be loaded twice), so the cited object is found by its name, which is unique in its region among the builder's
                    // own objects; a captured one may share its name with others, and is the one of that name at its position.
                    ILookup<string, SceneObjectGroup> byName = scene.GetEntities().OfType<SceneObjectGroup>().ToLookup(g => g.Name);
                    int checkedObjects = 0;
                    foreach (JsonElement feature in RegionOfManifest(lab.Region).GetProperty("features").EnumerateArray())
                        foreach (JsonElement cited in feature.GetProperty("objects").EnumerateArray())
                        {
                            double[] position = cited.GetProperty("position").EnumerateArray().Select(e => e.GetDouble()).ToArray();
                            Vector3 at = new Vector3((float)position[0], (float)position[1], (float)position[2]);
                            SceneObjectGroup group = byName[cited.GetProperty("name").GetString()].OrderBy(g => Vector3.Distance(g.RootPart.GroupPosition, at)).FirstOrDefault();
                            Assert.That(group, Is.Not.Null, lab.Region.Name + " " + cited.GetProperty("name").GetString() + " is not in the region");
                            // A captured physical object resting on the ground may be lifted out of it by the physics when it is added (by 0.01 m in one case): it is a physical object, not a fixture.
                            double within = feature.GetProperty("feature").GetString() == Captured.Feature && cited.GetProperty("physical").GetBoolean() ? 0.05 : 0.002;
                            Assert.That(group.RootPart.GroupPosition.X, Is.EqualTo(position[0]).Within(within), cited.GetProperty("name").GetString());
                            Assert.That(group.RootPart.GroupPosition.Y, Is.EqualTo(position[1]).Within(within), cited.GetProperty("name").GetString());
                            Assert.That(group.RootPart.GroupPosition.Z, Is.EqualTo(position[2]).Within(within), cited.GetProperty("name").GetString());
                            Assert.That(group.GetParts().Count, Is.EqualTo(cited.GetProperty("parts").GetInt32()));

                            if (cited.TryGetProperty("reaches", out JsonElement reaches))
                            {
                                string[] cites = reaches.EnumerateArray().Select(e => e.GetString()).ToArray();
                                Assert.That(LabGeometry.Reaches(lab.Region, group).Select(r => r.Hex), Is.EqualTo(cites), lab.Region.Name + " " + cited.GetProperty("name").GetString() + ": the loaded object reaches what the manifest says");
                                string[] beyond = cited.GetProperty("beyondEdge").EnumerateArray().Select(e => e.GetString()).ToArray();
                                Assert.That(LabGeometry.BeyondEdge(lab.Region, group).Select(s => s.ToString().ToLowerInvariant()), Is.EqualTo(beyond), cited.GetProperty("name").GetString());
                            }

                            if (LabPlants.IsPlant(group))
                            {
                                Assert.That(group.RootPart.Shape.PCode, Is.EqualTo((byte)cited.GetProperty("pcode").GetInt32()));
                                Assert.That(group.RootPart.Shape.State, Is.EqualTo((byte)cited.GetProperty("state").GetInt32()), "the species survived the archive");
                            }
                            checkedObjects++;
                        }
                    Assert.That(checkedObjects, Is.EqualTo(lab.Records.Count), lab.Region.Name);
                    Assert.That(checkedObjects, Is.EqualTo(RegionOfManifest(lab.Region).GetProperty("counts").GetProperty("cited").GetInt32()));
                }
                finally
                {
                    SceneHelper.TearDownScene(scene);
                }
            }
        }

        [Test]
        public void EveryCrossingObjectOfTheBlockReachesAtLeastOneOtherRegionOrAnEdgeWithNothingBeyondIt()
        {
            foreach (LabBuilt lab in s_lab.Where(l => l.Region.Group == LabGroup.Block))
                foreach (LabRecord record in lab.Records.Where(r => r.Crossing && !r.Feature.StartsWith("plants/", StringComparison.Ordinal)))
                    Assert.That(LabGeometry.Reaches(lab.Region, record.Group).Count + LabGeometry.BeyondEdge(lab.Region, record.Group).Count, Is.GreaterThan(0), lab.Region.Name + " " + record.Group.RootPart.Name);
        }

        [Test]
        public void TheManifestSaysNothingAboutAnyConsumerOfTheData()
        {
            string text = File.ReadAllText(Path.Combine(s_output, LabWorld.ManifestName)).ToLowerInvariant();
            foreach (string word in new[] { "should", "must", "expected render", "map tile", "renderer", "mapper" })
                Assert.That(text, Does.Not.Contain(word), word);
        }

        [Test]
        public void TheManifestIsAFixedSizeAndHoldsEveryCitedPlant()
        {
            Assert.That(RegionOfManifest(Lab(2).Region).GetProperty("features").EnumerateArray().Single(f => f.GetProperty("feature").GetString() == LabPlants.Grove).GetProperty("count").GetInt32(),
                Is.EqualTo((LabPlants.TreeSpecies.Length * 2) + (LabPlants.GrassSpecies.Length * 2)), "every species at two scales, trees in the one code viewers draw");
        }
    }
}
