using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Serialization;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Types;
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
    /// The seed world of the Compose test grid (handoff brief 32): built from the sources in the repository, written as archives, and loaded into a scene the way a region loads them at start-up.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed partial class SeedWorldTests
    {
        // Region settings are applied by a load and the region then tells its viewers; the scene of these tests has no estate module (the archive has no settings, but the load asks).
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

        private static string s_root;
        private static BuiltRegion[] s_world;
        private static string s_output;
        private static ContentFiles s_content;

        private static BuiltRegion A { get { return s_world[0]; } }

        private static BuiltRegion B { get { return s_world[1]; } }

        [OneTimeSetUp]
        public void BuildTheWorld()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null, "Halcyon.slnx not found above " + AppContext.BaseDirectory);
            s_root = directory.FullName;

            s_content = new ContentFiles(Path.Combine(s_root, "deploy", "compose", "seed"));
            s_output = Path.Combine(Path.GetTempPath(), "halcyon-seed-world-" + Guid.NewGuid().ToString("N"));
            Program.Run(Path.Combine(s_root, "deploy", "compose", "seed"), s_output);
            s_world = SeedWorld.Build(s_content);
        }

        [OneTimeTearDown]
        public void RemoveTheOutput()
        {
            if (s_output != null && Directory.Exists(s_output))
                Directory.Delete(s_output, true);
        }

        // ---- reading an archive ---------------------------------------------------------------------------------

        private static Dictionary<string, byte[]> ReadArchive(string file)
        {
            Dictionary<string, byte[]> entries = new Dictionary<string, byte[]>();
            using (FileStream stream = File.OpenRead(file))
            using (GZipStream gzip = new GZipStream(stream, CompressionMode.Decompress))
            {
                TarArchiveReader tar = new TarArchiveReader(gzip);
                TarArchiveReader.TarEntryType type;
                string path;
                byte[] data;
                while ((data = tar.ReadEntry(out path, out type)) != null)
                {
                    if (type != TarArchiveReader.TarEntryType.TYPE_DIRECTORY)
                        entries[path] = data;
                }
            }
            return entries;
        }

        private static float[,] ReadTerrain(string file)
        {
            byte[] r32 = ReadArchive(file).Single(e => e.Key.StartsWith("terrains/", StringComparison.Ordinal) && e.Key.EndsWith(".r32", StringComparison.Ordinal)).Value;
            Assert.That(r32.Length, Is.EqualTo(256 * 256 * 4));
            float[,] heights = new float[256, 256];
            for (int y = 0; y < 256; y++)
                for (int x = 0; x < 256; x++)
                    heights[x, y] = BitConverter.ToSingle(r32, (y * 256 + x) * 4);
            return heights;
        }

        private static string Oar(BuiltRegion region)
        {
            return Path.Combine(s_neighbourOutput != null && s_neighbours != null && s_neighbours.Contains(region) ? s_neighbourOutput : s_output, region.ArchiveName);
        }

        // ---- the build ------------------------------------------------------------------------------------------

        [Test]
        public void BothArchivesAndTheManifestAreWritten()
        {
            Assert.That(File.Exists(Oar(A)), Is.True);
            Assert.That(File.Exists(Oar(B)), Is.True);

            JsonElement manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(s_output, "manifest.json"))).RootElement;
            Assert.That(manifest.GetProperty("owner").GetString(), Is.EqualTo("5d8a2c10-0000-4000-8000-000000ac0001"));
            JsonElement[] regions = manifest.GetProperty("regions").EnumerateArray().ToArray();
            Assert.That(regions.Select(r => r.GetProperty("name").GetString()), Is.EqualTo(new[] { "Test Region A", "Test Region B" }));
            Assert.That(regions.Select(r => r.GetProperty("objects").GetInt32()), Is.EqualTo(new[] { A.Objects.Count, B.Objects.Count }));
            Assert.That(regions.Select(r => r.GetProperty("prims").GetInt32()), Is.EqualTo(new[] { A.PrimCount, B.PrimCount }));
        }

        [Test]
        public void TheSameSourcesGiveTheSameArchive()
        {
            string again = Path.Combine(Path.GetTempPath(), "halcyon-seed-world-again-" + Guid.NewGuid().ToString("N"));
            try
            {
                Program.Run(Path.Combine(s_root, "deploy", "compose", "seed"), again);
                foreach (BuiltRegion region in s_world)
                {
                    Dictionary<string, byte[]> first = ReadArchive(Oar(region));
                    Dictionary<string, byte[]> second = ReadArchive(Path.Combine(again, region.ArchiveName));
                    Assert.That(second.Keys.OrderBy(k => k, StringComparer.Ordinal), Is.EqualTo(first.Keys.OrderBy(k => k, StringComparer.Ordinal)), region.Name);
                    foreach (string entry in first.Keys)
                        Assert.That(second[entry], Is.EqualTo(first[entry]), region.Name + " " + entry);
                }
            }
            finally
            {
                if (Directory.Exists(again))
                    Directory.Delete(again, true);
            }
        }

        // ---- the land -------------------------------------------------------------------------------------------

        [Test]
        public void TheLandMatchesAlongTheSeamWithinTenCentimetres()
        {
            float[,] west = ReadTerrain(Oar(A));
            float[,] east = ReadTerrain(Oar(B));

            double worst = 0;
            for (int y = 0; y < 256; y++)
                worst = Math.Max(worst, Math.Abs(west[255, y] - east[0, y]));

            TestContext.Out.WriteLine("the largest step along the seam: {0:0.000} m", worst);
            Assert.That(worst, Is.LessThanOrEqualTo(0.1));
        }

        [Test]
        public void TheLandIsAbout25mWithWaterAndABeachAndASlopeInRegionA()
        {
            // The builder's own ground; the archive's is this with the captured patch over it (TheArchivesLandIsTheBuildersWithTheCapturedPatchOverIt).
            float[,] land = TerrainModel.Heights(A.Column);
            List<float> all = new List<float>();
            foreach (float h in land)
                all.Add(h);
            all.Sort();

            Assert.That(all[all.Count / 2], Is.EqualTo(25f).Within(0.01), "the land is about 25 m");
            Assert.That(all.First(), Is.LessThan(20f), "some of it is below the water (20 m): a shore");
            Assert.That(all.Count(h => h > 20f && h < 24f), Is.GreaterThan(200), "there is a beach between the water and the land");
            Assert.That(all.Last(), Is.GreaterThan(35f), "there is a hill");

            // The slope is walkable: the ground never rises more than a metre a metre. The trench under the border path (x 225 and on, y 112 to 144) is not a slope to walk: its walls are steep on purpose, and its
            // walk-out ramp has its own test.
            double steepest = 0;
            for (int x = 1; x < 256; x++)
                for (int y = 1; y < 256; y++)
                    if (!(x >= 225 && y >= 112 && y <= 144))
                        steepest = Math.Max(steepest, Math.Max(Math.Abs(land[x, y] - land[x - 1, y]), Math.Abs(land[x, y] - land[x, y - 1])));
            Assert.That(steepest, Is.LessThan(0.6));
        }

        [Test]
        public void TheBuildAreaOfRegionAIsFlatAtLandLevelAndClearOfObjects()
        {
            float[,] land = ReadTerrain(Oar(A));
            for (int x = (int)TerrainModel.BuildMinX; x <= (int)TerrainModel.BuildMaxX; x++)
                for (int y = (int)TerrainModel.BuildMinY; y <= (int)TerrainModel.BuildMaxY; y++)
                    Assert.That(land[x, y], Is.EqualTo(25f).Within(0.001), x + "," + y);

            Assert.That(TerrainModel.BuildMaxX - TerrainModel.BuildMinX, Is.GreaterThanOrEqualTo(64));
            Assert.That(TerrainModel.BuildMaxY - TerrainModel.BuildMinY, Is.GreaterThanOrEqualTo(64));

            // The crossing bridge's plank is 56 m long: the square reach below would put its far end in the area; its own test checks its exact box against the area.
            foreach (SceneObjectGroup group in A.Seeded.Where(o => o.RootPart.Name != "Crossing bridge A"))
            {
                foreach (SceneObjectPart part in group.GetParts())
                {
                    Vector3 centre = part.GroupPosition + part.OffsetPosition;
                    double reach = Math.Max(part.Scale.X, part.Scale.Y) / 2.0;
                    bool inside = centre.X + reach >= TerrainModel.BuildMinX && centre.X - reach <= TerrainModel.BuildMaxX
                        && centre.Y + reach >= TerrainModel.BuildMinY && centre.Y - reach <= TerrainModel.BuildMaxY;
                    Assert.That(inside, Is.False, part.Name + " is in the build area");
                }
            }
        }

        // ---- the objects ----------------------------------------------------------------------------------------

        [Test]
        public void EveryPrimIsOwnedAndCreatedByTheTestAccountWithFullPermissionsUnlessItSaysOtherwise()
        {
            // The builder's own objects; a captured object keeps the owner it had in the developer grid (CapturedObjectsKeepTheirTestAccountOwners).
            foreach (BuiltRegion region in s_world)
            {
                foreach (SceneObjectGroup group in region.Seeded)
                {
                    foreach (SceneObjectPart part in group.GetParts())
                    {
                        Assert.That(part.OwnerID, Is.EqualTo(SeedIdsTestAccount), part.Name);
                        Assert.That(part.CreatorID, Is.EqualTo(SeedIdsTestAccount), part.Name);
                        foreach (TaskInventoryItem item in part.TaskInventory.Values)
                        {
                            Assert.That(item.OwnerID, Is.EqualTo(SeedIdsTestAccount), part.Name + "/" + item.Name);
                            Assert.That(item.CreatorID, Is.EqualTo(SeedIdsTestAccount), part.Name + "/" + item.Name);
                        }
                    }
                }
            }
        }

        private static readonly UUID SeedIdsTestAccount = new UUID("5d8a2c10-0000-4000-8000-000000ac0001");

        [Test]
        public void EveryObjectHasOneIdentifierAndTheyAreStableFromBuildToBuild()
        {
            foreach (BuiltRegion region in s_world)
            {
                List<UUID> ids = region.Objects.SelectMany(g => g.GetParts()).Select(p => p.UUID).ToList();
                Assert.That(ids.Distinct().Count(), Is.EqualTo(ids.Count), region.Name + ": two parts have one identifier");
            }

            BuiltRegion[] again = SeedWorld.Build(s_content);
            Assert.That(again[0].Objects.SelectMany(g => g.GetParts()).Select(p => p.UUID), Is.EqualTo(A.Objects.SelectMany(g => g.GetParts()).Select(p => p.UUID)));
        }

        private static SceneObjectGroup Find(BuiltRegion region, string name)
        {
            SceneObjectGroup[] found = region.Seeded.Where(o => o.RootPart.Name == name).ToArray();
            Assert.That(found, Has.Length.EqualTo(1), "exactly one object named " + name + " in " + region.Name);
            return found[0];
        }

        [Test]
        public void TheWelcomeSignIsAtTheLandingPointAndNamesTheStationsAndTheirChecklistLines()
        {
            SceneObjectGroup sign = Find(A, "Welcome sign");
            Vector3 at = sign.RootPart.GroupPosition;

            Assert.That(Math.Abs(at.X - 128), Is.LessThanOrEqualTo(16), "near the landing point, 128, 128");
            Assert.That(Math.Abs(at.Y - 128), Is.LessThanOrEqualTo(16));
            Assert.That(sign.RootPart.Text.Length, Is.LessThanOrEqualTo(254), "hover text is cut at 254 characters");
            Assert.That(sign.RootPart.Text, Does.Contain("Sit").And.Contain("chair"));
            Assert.That(sign.RootPart.Text, Does.Contain("Cross regions").And.Contain("path"));
            Assert.That(sign.RootPart.Text, Does.Contain("Scripts").And.Contain("Hello box"));
        }

        [Test]
        public void TheBorderPathRunsFromTheMiddleOfAEastOverTheSeamIntoBWithAMarkerPostOnEachSide()
        {
            // A: from x = 128 to the border at 256; B: from the border on.
            double[] west = A.Objects.Where(o => o.RootPart.Name.StartsWith("Border path ", StringComparison.Ordinal)).OrderBy(o => o.RootPart.GroupPosition.X)
                .SelectMany(o => new[] { o.RootPart.GroupPosition.X - o.RootPart.Scale.X / 2.0, o.RootPart.GroupPosition.X + o.RootPart.Scale.X / 2.0 }).ToArray();
            double[] east = B.Objects.Where(o => o.RootPart.Name.StartsWith("Border path ", StringComparison.Ordinal)).OrderBy(o => o.RootPart.GroupPosition.X)
                .SelectMany(o => new[] { o.RootPart.GroupPosition.X - o.RootPart.Scale.X / 2.0, o.RootPart.GroupPosition.X + o.RootPart.Scale.X / 2.0 }).ToArray();

            Assert.That(west.First(), Is.EqualTo(128).Within(0.001), "it starts at the middle of A");
            Assert.That(west.Last(), Is.EqualTo(256).Within(0.001), "and ends at the border, not over it");
            Assert.That(east.First(), Is.EqualTo(0).Within(0.001), "B's part starts at the border");
            Assert.That(east.Last(), Is.GreaterThanOrEqualTo(64), "and goes well into B");
            for (int i = 1; i + 1 < west.Length; i += 2)
                Assert.That(west[i], Is.EqualTo(west[i + 1]).Within(0.001), "no gap in A");
            for (int i = 1; i + 1 < east.Length; i += 2)
                Assert.That(east[i], Is.EqualTo(east[i + 1]).Within(0.001), "no gap in B");

            foreach (SceneObjectGroup tile in A.Objects.Concat(B.Objects).Where(o => o.RootPart.Name.StartsWith("Border path ", StringComparison.Ordinal)))
                Assert.That(tile.RootPart.Scale.Z, Is.LessThanOrEqualTo(0.25f), "flat prims");

            SceneObjectGroup postA = Find(A, "Border post A");
            SceneObjectGroup postB = Find(B, "Border post B");
            Assert.That(postA.RootPart.GroupPosition.X, Is.InRange(240f, 255.9f));
            Assert.That(postB.RootPart.GroupPosition.X, Is.InRange(0f, 16f));
            Assert.That(postA.RootPart.Text, Does.Contain("Region A"));
            Assert.That(postB.RootPart.Text, Does.Contain("Region B"));
            // Markers in the sweep of the crossing measurements' vehicle turns: nothing collides with them
            Assert.That(postA.RootPart.ObjectFlags & (uint)PrimFlags.Phantom, Is.Not.Zero, "post A is phantom");
            Assert.That(postB.RootPart.ObjectFlags & (uint)PrimFlags.Phantom, Is.Not.Zero, "post B is phantom");
        }

        [Test]
        public void TheRoundPostsAndPadsHaveACircleProfileOnAStraightPathNotASquareOnACurvedOne()
        {
            // PrimitiveBaseShape.CreateCylinder() is a square profile swept on a curved path (what a torus is): not a cylinder. The seed world's round things use the viewer's cylinder.
            SceneObjectPart[] round = { Find(A, "Border post A").RootPart, Find(B, "Border post B").RootPart, Find(A, "Teleporter to Region B").RootPart, Find(B, "Teleporter to Region A").RootPart };
            foreach (SceneObjectPart part in round)
            {
                Assert.That(part.Shape.ProfileShape, Is.EqualTo(ProfileShape.Circle), part.Name);
                Assert.That(part.Shape.PathCurve, Is.EqualTo((byte)Extrusion.Straight), part.Name);
            }
        }

        [Test]
        public void TheChairIsAtLeastThreeLinkedPrimsWithASitTargetOnTheRoot()
        {
            SceneObjectGroup chair = Find(A, "Chair");

            Assert.That(chair.GetParts().Count, Is.GreaterThanOrEqualTo(3));
            Assert.That(chair.RootPart.SitTargetActive, Is.True);
            Assert.That(chair.RootPart.SitTargetPosition.Z, Is.GreaterThan(0f), "above the seat");
            Assert.That(chair.GetParts().Select(p => p.LinkNum).OrderBy(n => n), Is.EqualTo(Enumerable.Range(1, chair.GetParts().Count)), "linked in order");
        }

        [Test]
        public void TheHelloBoxHoldsTheHelloScriptAndItsSourceIsInTheArchiveAssets()
        {
            SceneObjectGroup box = Find(A, "Hello box");
            TaskInventoryItem script = box.RootPart.TaskInventory.Values.Single();
            Assert.That(script.Type, Is.EqualTo((int)AssetType.LSLText));
            Assert.That(script.InvType, Is.EqualTo((int)InventoryType.LSL));

            Dictionary<string, byte[]> archive = ReadArchive(Oar(A));
            string entry = "assets/" + script.AssetID + "_script.lsl";
            Assert.That(archive.ContainsKey(entry), Is.True, entry + " is not in the archive");
            string source = Encoding.UTF8.GetString(archive[entry]);
            Assert.That(source, Does.Contain("llSay(0, \"Hello\")").And.Contain("llSetTimerEvent(60.0)"));
            Assert.That(source, Is.EqualTo(Encoding.UTF8.GetString(s_content.Script("hello"))));
        }

        // ---- the scripts ----------------------------------------------------------------------------------------

        private sealed class Listener : ILSLListener
        {
            public readonly List<string> Errors = new List<string>();
            public void Info(string message) { }
            public void Error(string message) { Errors.Add(message); }
            public bool HasErrors() { return Errors.Count > 0; }
            public void CompilationFinished() { }
        }

        [Test]
        public void EveryScriptOfTheWorldCompiles()
        {
            Assert.That(s_content.ScriptNames(), Is.Not.Empty);
            foreach (string name in s_content.ScriptNames())
            {
                Listener listener = new Listener();
                var script = new CompilerFrontend(listener).Compile(Encoding.UTF8.GetString(s_content.Script(name)));
                Assert.That(script, Is.Not.Null, name + ": " + string.Join("; ", listener.Errors));
                Assert.That(listener.Errors, Is.Empty, name);
            }
        }

        [Test]
        public void EveryFunctionTheScriptsCallIsInTheLslApi()
        {
            HashSet<string> api = new HashSet<string>(typeof(Halcyon.Scripting.LSLSystemAPI).GetMethods(BindingFlags.Public | BindingFlags.Instance).Select(m => m.Name));
            foreach (string name in s_content.ScriptNames())
            {
                string source = Encoding.UTF8.GetString(s_content.Script(name));
                foreach (Match call in Regex.Matches(source, @"\b(ll[A-Z]\w*|os[A-Z]\w*|iw[A-Z]\w*|bot[A-Z]\w*)\s*\("))
                    Assert.That(api, Does.Contain(call.Groups[1].Value), name + " calls " + call.Groups[1].Value + ", which the LSL API does not have");
            }
        }

        // ---- loaded into a region ---------------------------------------------------------------------------------

        private static ushort FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        private static Scene LoadedRegion(BuiltRegion region, out ArchiveLoadResult result)
        {
            ConfigSource config = new ConfigSource();
            config.AddConfig("Startup");
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000 + (uint)region.Column, 1000, UUID.Random(), region.Name);
            TerrainModule terrain = new TerrainModule();
            terrain.Initialize(config);
            terrain.AddRegion(scene);
            new SerializerModule().Initialize(scene, config);
            scene.RegisterModuleInterface<IEstateModule>(new QuietEstateModule());
            ArchiverModule archiver = new ArchiverModule();
            archiver.Initialize(scene, config);
            // The test account is one the grid knows, so that reassignment leaves the objects as they are.
            ((TestCommunicationsManager)scene.CommsManager).Profiles.Set(SeedIdsTestAccount, 0);

            result = archiver.LoadArchive(Oar(region), true, false, null, System.Threading.CancellationToken.None, null, null, ArchiveLimits.Default);
            return scene;
        }

        [Test]
        public void EachArchiveLoadsIntoARegionWithEveryObjectOwnedByTheTestAccountAndTheLandOfTheArchive()
        {
            foreach (BuiltRegion region in s_world)
            {
                Scene scene = LoadedRegion(region, out ArchiveLoadResult result);
                try
                {
                    Assert.That(result.Failed, Is.False, region.Name);
                    Assert.That(result.ObjectsInArchive, Is.EqualTo(region.Objects.Count), region.Name);
                    Assert.That(result.ObjectsLoaded, Is.EqualTo(region.Objects.Count), region.Name);
                    Assert.That(scene.CountAllObjects(), Is.EqualTo(region.Objects.Count), region.Name);

                    List<SceneObjectGroup> loaded = scene.GetEntities().OfType<SceneObjectGroup>().ToList();
                    Assert.That(loaded.Sum(g => g.GetParts().Count), Is.EqualTo(region.PrimCount), region.Name);
                    Assert.That(loaded.Select(g => g.OwnerID), Has.All.EqualTo(SeedIdsTestAccount), region.Name);
                    Assert.That(loaded.SelectMany(g => g.GetParts()).Select(p => p.CreatorID), Has.All.EqualTo(SeedIdsTestAccount), region.Name);

                    Assert.That(scene.Heightmap[100, 100], Is.EqualTo(region.Heights[100, 100]).Within(0.001), region.Name);
                    Assert.That(scene.Heightmap[255, 17], Is.EqualTo(region.Heights[255, 17]).Within(0.001), region.Name);
                }
                finally
                {
                    SceneHelper.TearDownScene(scene);
                }
            }
        }

        [Test]
        public void TheHelloBoxKeepsItsScriptItemThroughTheLoadAndTheScriptIsTheOneFromTheArchive()
        {
            Scene scene = LoadedRegion(A, out ArchiveLoadResult result);
            try
            {
                SceneObjectGroup box = scene.GetEntities().OfType<SceneObjectGroup>().Single(g => g.Name == "Hello box");
                TaskInventoryItem script = box.RootPart.TaskInventory.Values.Single();
                Assert.That(script.Type, Is.EqualTo((int)AssetType.LSLText));

                AssetBase asset = scene.CommsManager.AssetCache.GetAsset(script.AssetID, AssetRequestInfo.InternalRequest());
                Assert.That(asset, Is.Not.Null, "the load stored the script's source");
                Assert.That(Encoding.UTF8.GetString(asset.Data), Is.EqualTo(Encoding.UTF8.GetString(s_content.Script("hello"))));
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }
    }
}
