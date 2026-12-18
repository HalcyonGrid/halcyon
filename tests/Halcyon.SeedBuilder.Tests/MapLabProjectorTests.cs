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
    /// The map lab, stage 2e (handoff brief 107): the projectors of region 04. Each cited projector loads from the archive at its position with the parameters the manifest gives, its stored <c>ExtraParams</c> round-trips through
    /// <c>PrimitiveBaseShape</c> to the same bytes, the two edge cases (no texture, no light) store what they say, the missing texture is not in the archive and every other projector texture is, and the facts about
    /// the ground and the nearest other object are what the objects say.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class MapLabProjectorTests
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

        private static ContentFiles s_content;
        private static string s_output;
        private static string s_archive;
        private static LabBuilt s_night;
        private static JsonElement s_manifest;
        private static JsonElement[] s_projectors;
        private static JsonElement[] s_supports;

        [OneTimeSetUp]
        public void BuildRegionNight()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            s_content = new ContentFiles(Path.Combine(directory.FullName, "deploy", "compose", "seed"));
            s_output = Path.Combine(Path.GetTempPath(), "halcyon-map-lab-projectors-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(s_output);
            s_night = LabBuild.Build(LabWorld.ByNumber(4), s_content);
            s_archive = Path.Combine(s_output, s_night.Archive.ArchiveName);
            OarWriter.Write(s_archive, s_night.Archive);
            s_manifest = JsonDocument.Parse(LabManifest.Json(new[] { s_night })).RootElement;
            JsonElement region = s_manifest.GetProperty("regions").EnumerateArray().Single();
            s_projectors = Feature(region, LabProjectors.Feature);
            s_supports = Feature(region, LabProjectors.Support);
        }

        [OneTimeTearDown]
        public void RemoveTheOutput()
        {
            if (s_output != null && Directory.Exists(s_output))
                Directory.Delete(s_output, true);
        }

        private static JsonElement[] Feature(JsonElement region, string name)
        {
            return region.GetProperty("features").EnumerateArray().Where(f => f.GetProperty("feature").GetString() == name).SelectMany(f => f.GetProperty("objects").EnumerateArray()).ToArray();
        }

        private static JsonElement ByItem(int item, int which = 0)
        {
            return s_projectors.Where(p => p.GetProperty("item").GetInt32() == item).OrderBy(p => p.GetProperty("carrier").GetString(), StringComparer.Ordinal).ElementAt(which);
        }

        private static Vector3 Vec(JsonElement array)
        {
            double[] v = array.EnumerateArray().Select(e => e.GetDouble()).ToArray();
            return new Vector3((float)v[0], (float)v[1], (float)v[2]);
        }

        private static SceneObjectPart CarrierOf(JsonElement projector)
        {
            string name = projector.GetProperty("carrier").GetString();
            return s_night.Archive.Objects.SelectMany(g => g.GetParts()).Single(p => p.Name == name);
        }

        // ---- what is cited -----------------------------------------------------------------------------------------

        [Test]
        public void FourteenCasesAndSeventeenProjectorsAreCitedEachWithAUniqueNameAndOnlyRegionNightHasThem()
        {
            Assert.That(s_projectors.Select(p => p.GetProperty("item").GetInt32()).Distinct().OrderBy(i => i), Is.EqualTo(Enumerable.Range(1, 14)));
            Assert.That(s_projectors, Has.Length.EqualTo(17), "items 5, 6 and 7 are pairs");
            foreach (int item in new[] { 5, 6, 7 })
                Assert.That(s_projectors.Count(p => p.GetProperty("item").GetInt32() == item), Is.EqualTo(2), "item " + item);

            string[] names = s_projectors.Select(p => p.GetProperty("carrier").GetString()).ToArray();
            Assert.That(names, Is.Unique);
            foreach (string name in names)
                Assert.That(s_night.Archive.Objects.SelectMany(g => g.GetParts()).Count(p => p.Name == name), Is.EqualTo(1), name);

            foreach (int number in new[] { 1, 2, 3, 5, 6, 7, 8, 9, 0x0a, 0x0b, 0x0c, 0x0d })
                Assert.That(LabBuild.Build(LabWorld.ByNumber(number), s_content).Records.Any(r => r.Feature.StartsWith("projectors", StringComparison.Ordinal)), Is.False, "region " + number);
        }

        // ---- every cited projector loads at its place ----------------------------------------------------------------

        private static ushort FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try { return (ushort)((IPEndPoint)listener.LocalEndpoint).Port; }
            finally { listener.Stop(); }
        }

        private static Scene Load(out ArchiveLoadResult result)
        {
            LabRegion region = s_night.Region;
            ConfigSource config = new ConfigSource();
            config.AddConfig("Startup");
            Scene scene = SceneHelper.CreateFullScene(FreePort(), (uint)region.CellX, (uint)region.CellY, region.Id, region.Name);
            TerrainModule terrain = new TerrainModule();
            terrain.Initialize(config);
            terrain.AddRegion(scene);
            new SerializerModule().Initialize(scene, config);
            scene.RegisterModuleInterface<IEstateModule>(new QuietEstateModule());
            ArchiverModule archiver = new ArchiverModule();
            archiver.Initialize(scene, config);
            ((TestCommunicationsManager)scene.CommsManager).Profiles.Set(TestAccount, 0);
            result = archiver.LoadArchive(s_archive, true, false, null, System.Threading.CancellationToken.None, null, null, ArchiveLimits.Default);
            return scene;
        }

        [Test]
        public void EveryCitedProjectorLoadsFromTheArchiveAtItsPositionWithTheParametersTheManifestGivesAndTheSameStoredBytes()
        {
            Scene scene = Load(out ArchiveLoadResult result);
            try
            {
                Assert.That(result.Failed, Is.False);
                Assert.That(result.ObjectsLoaded, Is.EqualTo(s_night.Archive.Objects.Count));
                SceneObjectPart[] parts = scene.GetEntities().OfType<SceneObjectGroup>().SelectMany(g => g.GetParts()).ToArray();

                foreach (JsonElement projector in s_projectors)
                {
                    string name = projector.GetProperty("carrier").GetString();
                    SceneObjectPart part = parts.Single(p => p.Name == name);
                    Vector3 at = Vec(projector.GetProperty("carrierPosition"));
                    Assert.That(Vector3.Distance(part.GetWorldPosition(), at), Is.LessThan(0.001f), name + " position");
                    Assert.That(Vector3.Distance(part.Scale, Vec(projector.GetProperty("carrierScale"))), Is.LessThan(0.001f), name + " scale");

                    double[] rotation = projector.GetProperty("carrierRotation").EnumerateArray().Select(e => e.GetDouble()).ToArray();
                    Quaternion world = part.GetWorldRotation();
                    Assert.That(new[] { world.X, world.Y, world.Z, world.W }.Zip(rotation, (a, b) => Math.Abs(a - b)).Max(), Is.LessThan(0.0001), name + " rotation");
                    Assert.That(Vector3.Distance(LabProjectors.LocalMinusZ(world), Vec(projector.GetProperty("localMinusZ"))), Is.LessThan(0.001f), name + " local -Z");

                    PrimitiveBaseShape shape = part.Shape;
                    JsonElement light = projector.GetProperty("light");
                    Assert.That(shape.LightEntry, Is.EqualTo(light.GetProperty("on").GetBoolean()), name + " light on");
                    if (shape.LightEntry)
                    {
                        Assert.That(new[] { shape.LightColorR, shape.LightColorG, shape.LightColorB }, Is.EqualTo(new[] { 1f, 1f, 1f }), name + " light colour");
                        Assert.That(shape.LightRadius, Is.EqualTo((float)light.GetProperty("radius").GetDouble()));
                        Assert.That(shape.LightIntensity, Is.EqualTo(1f));
                        Assert.That(shape.LightFalloff, Is.EqualTo(0.5f));
                    }

                    JsonElement image = projector.GetProperty("lightImage");
                    Assert.That(shape.ProjectionEntry, Is.EqualTo(image.GetProperty("on").GetBoolean()), name + " light image on");
                    Assert.That(shape.ProjectionTextureUUID.ToString(), Is.EqualTo(image.GetProperty("texture").GetString()), name);
                    Assert.That(shape.ProjectionFOV, Is.EqualTo((float)image.GetProperty("fov").GetDouble()), name);
                    Assert.That(shape.ProjectionFocus, Is.EqualTo((float)image.GetProperty("focus").GetDouble()), name);
                    Assert.That(shape.ProjectionAmbiance, Is.EqualTo((float)image.GetProperty("ambiance").GetDouble()), name);

                    // The bytes the region stores for the prim are the ones the builder wrote.
                    Assert.That(Convert.ToHexString(shape.ExtraParams), Is.EqualTo(projector.GetProperty("extraParams").GetString()), name + " stored bytes");
                    Assert.That(Convert.ToHexString(CarrierOf(projector).Shape.ExtraParams), Is.EqualTo(projector.GetProperty("extraParams").GetString()), name + " built bytes");
                }
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        [Test]
        public void TheStoredExtraParamsOfEachProjectorRoundTripThroughAShapeToTheSameBytesAndTheSameFields()
        {
            foreach (JsonElement projector in s_projectors)
            {
                byte[] stored = Convert.FromHexString(projector.GetProperty("extraParams").GetString());
                PrimitiveBaseShape shape = new PrimitiveBaseShape();
                shape.ExtraParams = stored;
                Assert.That(shape.ExtraParams, Is.EqualTo(stored), projector.GetProperty("carrier").GetString());

                PrimitiveBaseShape built = CarrierOf(projector).Shape;
                Assert.That((shape.LightEntry, shape.ProjectionEntry, shape.ProjectionTextureUUID, shape.ProjectionFOV, shape.ProjectionFocus, shape.ProjectionAmbiance, shape.LightRadius),
                    Is.EqualTo((built.LightEntry, built.ProjectionEntry, built.ProjectionTextureUUID, built.ProjectionFOV, built.ProjectionFocus, built.ProjectionAmbiance, built.LightRadius)));
            }
        }

        // ---- the format --------------------------------------------------------------------------------------------

        [Test]
        public void ALightImageParameterIsKind0x40AfterTheLightWith28BytesOfTextureFovFocusAndAmbiance()
        {
            // Item 1: two parameters, the light (0x20, 16 bytes) then the light image (0x40, 28 bytes); each is its type (2 bytes), its length (4) and its data.
            byte[] bytes = Convert.FromHexString(ByItem(1).GetProperty("extraParams").GetString());
            Assert.That(bytes, Has.Length.EqualTo(1 + (2 + 4 + 16) + (2 + 4 + 28)));
            Assert.That(bytes[0], Is.EqualTo(2), "the number of parameters");
            Assert.That(BitConverter.ToUInt16(bytes, 1), Is.EqualTo(0x20));
            Assert.That(BitConverter.ToUInt32(bytes, 3), Is.EqualTo(16u));
            int image = 1 + 6 + 16;
            Assert.That(BitConverter.ToUInt16(bytes, image), Is.EqualTo(0x40));
            Assert.That(bytes.AsSpan(image + 2, 4).ToArray(), Is.EqualTo(new byte[] { 28, 0, 0, 0 }), "the length, little-endian");
            int data = image + 6;
            Assert.That(new UUID(bytes, data).ToString(), Is.EqualTo(ByItem(1).GetProperty("lightImage").GetProperty("texture").GetString()));
            Assert.That(BitConverter.ToSingle(bytes, data + 16), Is.EqualTo(1.0f), "FOV in radians");
            Assert.That(BitConverter.ToSingle(bytes, data + 20), Is.EqualTo(0f), "focus");
            Assert.That(BitConverter.ToSingle(bytes, data + 24), Is.EqualTo(0f), "ambiance");
        }

        [Test]
        public void TheFovIsClippedToZeroToThreeAndTheAmbianceBelowAtZeroTheFocusIsNotClippedAndANotANumberGetsThrough()
        {
            PrimitiveBaseShape shape = new PrimitiveBaseShape();
            shape.ProjectionFOV = 5f;
            Assert.That(shape.ProjectionFOV, Is.EqualTo(3f));
            shape.ProjectionFOV = -1f;
            Assert.That(shape.ProjectionFOV, Is.EqualTo(0f));
            shape.ProjectionFOV = float.PositiveInfinity;
            Assert.That(shape.ProjectionFOV, Is.EqualTo(3f));
            shape.ProjectionAmbiance = -2f;
            Assert.That(shape.ProjectionAmbiance, Is.EqualTo(0f));
            shape.ProjectionAmbiance = 7f;
            Assert.That(shape.ProjectionAmbiance, Is.EqualTo(7f), "no upper limit");
            shape.ProjectionAmbiance = float.PositiveInfinity;
            Assert.That(shape.ProjectionAmbiance, Is.EqualTo(float.PositiveInfinity));
            shape.ProjectionFocus = -5f;
            Assert.That(shape.ProjectionFocus, Is.EqualTo(-5f), "no limit at all");

            // Not a number is not clipped (Math.Min and Math.Max return it): it is stored, and read back, as it is.
            shape.ProjectionFOV = float.NaN;
            shape.ProjectionAmbiance = float.NaN;
            Assert.That(float.IsNaN(shape.ProjectionFOV) && float.IsNaN(shape.ProjectionAmbiance), Is.True);
            shape.ProjectionEntry = true;
            PrimitiveBaseShape again = new PrimitiveBaseShape();
            again.ExtraParams = shape.ExtraParams;
            Assert.That(again.ProjectionEntry && float.IsNaN(again.ProjectionFOV) && float.IsNaN(again.ProjectionAmbiance), Is.True);
        }

        [Test]
        public void AParameterShorterThan28BytesIsIgnoredALongerOneIsReadFromItsFirst28AndARepeatedOneReplacesTheEarlier()
        {
            byte[] Parameter(int length, float fov)
            {
                byte[] data = new byte[1 + 6 + length];
                data[0] = 1;
                data[1] = 0x40;
                BitConverter.GetBytes((uint)length).CopyTo(data, 3);
                BitConverter.GetBytes(fov).CopyTo(data, 7 + 16);
                return data;
            }

            PrimitiveBaseShape shorter = new PrimitiveBaseShape();
            shorter.ExtraParams = Parameter(27, 1f);
            Assert.That(shorter.ProjectionEntry, Is.False, "27 bytes is no projection parameter");

            PrimitiveBaseShape longer = new PrimitiveBaseShape();
            longer.ExtraParams = Parameter(40, 1.5f);
            Assert.That(longer.ProjectionEntry && longer.ProjectionFOV == 1.5f, Is.True);
            Assert.That(longer.ExtraParams, Has.Length.EqualTo(1 + 6 + 28), "written back as 28 bytes");

            byte[] one = Parameter(28, 0.5f), two = Parameter(28, 2.5f);
            byte[] both = new byte[1 + 2 * 34];
            both[0] = 2;
            Array.Copy(one, 1, both, 1, 34);
            Array.Copy(two, 1, both, 35, 34);
            PrimitiveBaseShape repeated = new PrimitiveBaseShape();
            repeated.ExtraParams = both;
            Assert.That(repeated.ProjectionFOV, Is.EqualTo(2.5f), "the later wins");
            Assert.That(repeated.ExtraParams, Has.Length.EqualTo(1 + 6 + 28), "and only one is written");
        }

        // ---- the two cases at the edge -----------------------------------------------------------------------------

        [Test]
        public void ANoTextureProjectorHasALightAndALightImageNamingTheNullUuidAndANoLightProjectorHasTheImageAlone()
        {
            PrimitiveBaseShape none = CarrierOf(ByItem(12)).Shape;
            Assert.That(none.LightEntry && none.ProjectionEntry, Is.True);
            Assert.That(none.ProjectionTextureUUID, Is.EqualTo(UUID.Zero));
            Assert.That(ByItem(12).GetProperty("textureKind").GetString(), Is.EqualTo("none"));

            PrimitiveBaseShape noLight = CarrierOf(ByItem(13)).Shape;
            Assert.That(noLight.LightEntry, Is.False);
            Assert.That(noLight.ProjectionEntry, Is.True);
            Assert.That(noLight.ProjectionTextureUUID, Is.EqualTo(s_night.NotedAssets.Single(a => a.Name == "projector white").Id));
            byte[] bytes = Convert.FromHexString(ByItem(13).GetProperty("extraParams").GetString());
            Assert.That(bytes, Has.Length.EqualTo(1 + 6 + 28));
            Assert.That(bytes[0], Is.EqualTo(1), "one parameter");
            Assert.That(BitConverter.ToUInt16(bytes, 1), Is.EqualTo(0x40));
        }

        // ---- the textures -------------------------------------------------------------------------------------------

        private static string[] ArchiveEntries()
        {
            List<string> entries = new List<string>();
            using (FileStream stream = File.OpenRead(s_archive))
            using (GZipStream gzip = new GZipStream(stream, CompressionMode.Decompress))
            {
                TarArchiveReader tar = new TarArchiveReader(gzip);
                while (tar.ReadEntry(out string path, out TarArchiveReader.TarEntryType type) != null)
                    if (type != TarArchiveReader.TarEntryType.TYPE_DIRECTORY)
                        entries.Add(path);
            }
            return entries.ToArray();
        }

        [Test]
        public void TheMissingTextureIsNotInTheArchiveAndEveryOtherProjectorTextureIs()
        {
            string[] entries = ArchiveEntries();
            bool InArchive(UUID id) { return entries.Any(e => e.StartsWith("assets/", StringComparison.Ordinal) && e.Contains(id.ToString(), StringComparison.Ordinal)); }

            Assert.That(InArchive(LabProjectors.MissingTexture), Is.False, "the missing texture is in the archive");
            Assert.That(s_night.Archive.Assets.Any(a => a.Id == LabProjectors.MissingTexture), Is.False);
            Assert.That(ByItem(9).GetProperty("lightImage").GetProperty("texture").GetString(), Is.EqualTo(LabProjectors.MissingTexture.ToString()));
            Assert.That(ByItem(9).GetProperty("textureInAssetStore").GetBoolean(), Is.False);

            foreach (JsonElement projector in s_projectors.Where(p => p.GetProperty("lightImage").GetProperty("on").GetBoolean()))
            {
                UUID id = new UUID(projector.GetProperty("lightImage").GetProperty("texture").GetString());
                string kind = projector.GetProperty("textureKind").GetString();
                if (kind == "missing" || kind == "none")
                {
                    Assert.That(projector.GetProperty("textureInAssetStore").GetBoolean(), Is.False, projector.GetProperty("carrier").GetString());
                    continue;
                }
                Assert.That(InArchive(id), Is.True, projector.GetProperty("carrier").GetString() + " names a texture the archive does not carry");
                Assert.That(projector.GetProperty("textureInAssetStore").GetBoolean(), Is.True);
                Assert.That(s_night.Archive.Assets.Single(a => a.Id == id).Type, Is.EqualTo(AssetType.Texture));
            }

            // Only two textures are generated for the projectors, the white one (every projector but item 8) and the quadrant one (item 8 alone); the region's other two are the PBR night samples'
            // (LabPbr: the arrow of their projector and the emissive rings of the F7 copy).
            Assert.That(s_night.Archive.Assets.Count(a => a.Type == AssetType.Texture), Is.EqualTo(4));
            Assert.That(s_projectors.Where(p => p.GetProperty("textureKind").GetString() == "quadrant").Select(p => p.GetProperty("item").GetInt32()), Is.EqualTo(new[] { 8 }));
            Assert.That(s_projectors.Count(p => p.GetProperty("textureKind").GetString() == "white"), Is.EqualTo(17 - 3), "all but items 8, 9 and 12");
        }

        [Test]
        public void TheQuadrantTextureHasRedTopLeftGreenTopRightBlueBottomLeftAndYellowBottomRightWithRowZeroAtTheTop()
        {
            UUID id = new UUID(ByItem(8).GetProperty("lightImage").GetProperty("texture").GetString());
            using (SkiaSharp.SKBitmap bitmap = J2K.Decode(s_night.Archive.Assets.Single(a => a.Id == id).Data))
            {
                Assert.That((bitmap.Width, bitmap.Height), Is.EqualTo((LabProjectors.TextureSize, LabProjectors.TextureSize)));
                int quarter = LabProjectors.TextureSize / 4, threeQuarters = 3 * quarter;
                Assert.That(bitmap.GetPixel(quarter, quarter), Is.EqualTo(LabProjectors.TopLeft), "top left (x 16, row 16)");
                Assert.That(bitmap.GetPixel(threeQuarters, quarter), Is.EqualTo(LabProjectors.TopRight), "top right");
                Assert.That(bitmap.GetPixel(quarter, threeQuarters), Is.EqualTo(LabProjectors.BottomLeft), "bottom left");
                Assert.That(bitmap.GetPixel(threeQuarters, threeQuarters), Is.EqualTo(LabProjectors.BottomRight), "bottom right");
            }

            UUID white = s_night.NotedAssets.Single(a => a.Name == "projector white").Id;
            using (SkiaSharp.SKBitmap bitmap = J2K.Decode(s_night.Archive.Assets.Single(a => a.Id == white).Data))
                Assert.That(new[] { bitmap.GetPixel(0, 0), bitmap.GetPixel(63, 0), bitmap.GetPixel(31, 40), bitmap.GetPixel(63, 63) }, Has.All.EqualTo(new SkiaSharp.SKColor(255, 255, 255, 255)));
        }

        // ---- the geometry of each case ------------------------------------------------------------------------------

        private static void AssertDirection(int item, int which, float x, float y, float z)
        {
            JsonElement projector = ByItem(item, which);
            Assert.That(Vector3.Distance(Vec(projector.GetProperty("localMinusZ")), new Vector3(x, y, z)), Is.LessThan(0.001f), projector.GetProperty("carrier").GetString());
        }

        [Test]
        public void EachProjectorsLocalMinusZPointsWhereTheBriefSaysAndTheRotatedChildPointsWhereNeitherPartAlonePoints()
        {
            float h = (float)Math.Sqrt(0.5);
            foreach (int item in new[] { 1, 2, 8, 9, 10, 12, 13 })
                AssertDirection(item, 0, 0, 0, -1);
            foreach (int item in new[] { 5, 6, 7 })
                for (int which = 0; which < 2; which++)
                    AssertDirection(item, which, 0, 0, -1);
            AssertDirection(3, 0, 0, 1, 0);
            AssertDirection(4, 0, 0, 0, 1);
            AssertDirection(11, 0, 0, h, -h);
            AssertDirection(14, 0, -h, 0, -h);

            SceneObjectGroup turned = s_night.Archive.Objects.Single(g => g.RootPart.Name == "Projector 14 on a rotated child");
            Assert.That(turned.GetParts(), Has.Count.EqualTo(2));
            SceneObjectPart child = turned.GetParts().Single(p => !p.IsRootPart());
            Assert.That(Vector3.Distance(LabProjectors.LocalMinusZ(turned.RootPart.RotationOffset), new Vector3(0, 0, -1)), Is.LessThan(0.001f), "the root alone: straight down");
            Vector3 childAlone = LabProjectors.LocalMinusZ(child.RotationOffset);
            Assert.That(Vector3.Distance(childAlone, new Vector3(0, h, -h)), Is.LessThan(0.001f), "the child alone: north and down");
            Assert.That(Vector3.Distance(Vec(ByItem(14).GetProperty("localMinusZ")), childAlone), Is.GreaterThan(0.5f), "together: neither");
            Assert.That(Vector3.Distance(Vec(ByItem(14).GetProperty("localMinusZ")), new Vector3(0, 0, -1)), Is.GreaterThan(0.5f));
            Assert.That(ByItem(14).GetProperty("carrier").GetString(), Is.EqualTo(child.Name));
            Assert.That(turned.RootPart.Shape.LightEntry || turned.RootPart.Shape.ProjectionEntry, Is.False, "the root carries nothing");
        }

        [Test]
        public void TheOtherParametersOfTheCasesAreTheOnesTheBriefGives()
        {
            Assert.That(Vec(ByItem(1).GetProperty("carrierScale")), Is.EqualTo(new Vector3(0.5f, 0.5f, 0.1f)));
            Assert.That(Vec(ByItem(2).GetProperty("carrierScale")), Is.EqualTo(new Vector3(1.0f, 0.5f, 0.1f)));
            foreach (JsonElement projector in s_projectors.Where(p => p.GetProperty("item").GetInt32() != 2))
                Assert.That(Vec(projector.GetProperty("carrierScale")), Is.EqualTo(new Vector3(0.5f, 0.5f, 0.1f)), projector.GetProperty("carrier").GetString());

            double Image(JsonElement p, string field) { return p.GetProperty("lightImage").GetProperty(field).GetDouble(); }
            Assert.That(new[] { Image(ByItem(5, 0), "fov"), Image(ByItem(5, 1), "fov") }.OrderBy(f => f).Zip(new[] { 0.2, 2.8 }, (a, b) => Math.Abs(a - b)), Has.All.LessThan(0.0001));
            Assert.That(new[] { Image(ByItem(6, 0), "ambiance"), Image(ByItem(6, 1), "ambiance") }, Is.EquivalentTo(new[] { 0.0, 1.0 }));
            Assert.That(new[] { Image(ByItem(7, 0), "focus"), Image(ByItem(7, 1), "focus") }, Is.EquivalentTo(new[] { 0.0, 10.0 }));
            foreach (JsonElement projector in s_projectors.Where(p => !new[] { 5, 6, 7 }.Contains(p.GetProperty("item").GetInt32())))
                Assert.That(Image(projector, "fov"), Is.EqualTo(1.0).Within(0.0001), projector.GetProperty("carrier").GetString());

            foreach (JsonElement projector in s_projectors.Where(p => p.GetProperty("item").GetInt32() != 13))
            {
                JsonElement light = projector.GetProperty("light");
                Assert.That(light.GetProperty("on").GetBoolean(), Is.True);
                Assert.That(light.GetProperty("radius").GetDouble(), Is.EqualTo(projector.GetProperty("item").GetInt32() == 11 ? 15.0 : 12.0));
                Assert.That((light.GetProperty("intensity").GetDouble(), light.GetProperty("falloff").GetDouble()), Is.EqualTo((1.0, 0.5)));
            }

            // Heights above the ground: 10 m (items 1, 2, 5 to 9, 12, 13), 2 m (3 and 4), 12 m (10), 0.5 m below a 4 m roof (11), 10 m for the root of 14.
            foreach ((int item, double height) in new[] { (1, 10.0), (2, 10.0), (3, 2.0), (4, 2.0), (8, 10.0), (9, 10.0), (10, 12.0), (11, 3.5), (12, 10.0), (13, 10.0) })
            {
                Vector3 at = Vec(ByItem(item).GetProperty("carrierPosition"));
                Assert.That(at.Z - LabTerrain.GroundAt(s_night.Heights, at.X, at.Y), Is.EqualTo(height).Within(0.01), "item " + item);
            }
        }

        private static SceneObjectGroup Support(string name)
        {
            return s_night.Archive.Objects.Single(g => g.RootPart.Name == name);
        }

        [Test]
        public void TheWallTheCasterTheRoofAndTheTurnedRootStandWhereTheBriefPutsThem()
        {
            Vector3 p3 = Vec(ByItem(3).GetProperty("carrierPosition"));
            SceneObjectPart wall = Support("Projector 03 wall").RootPart;
            Assert.That(wall.Scale, Is.EqualTo(new Vector3(10f, 0.5f, 6f)));
            Assert.That(wall.GroupPosition.X, Is.EqualTo(p3.X).Within(0.01));
            Assert.That(wall.GroupPosition.Y - p3.Y, Is.EqualTo(8f).Within(0.01), "8 m from the projector, to the north (the way its local -Z points)");
            Assert.That(wall.GroupPosition.Z - 3f, Is.EqualTo(LabTerrain.GroundAt(s_night.Heights, wall.GroupPosition.X, wall.GroupPosition.Y)).Within(0.01), "standing on the ground");
            Assert.That((wall.ObjectFlags & (uint)PrimFlags.Phantom) == 0 && !wall.Shape.LightEntry, Is.True, "an ordinary opaque prim");

            Vector3 p10 = Vec(ByItem(10).GetProperty("carrierPosition"));
            SceneObjectPart box = Support("Projector 10 caster box").RootPart;
            Assert.That(box.Scale, Is.EqualTo(new Vector3(3f, 3f, 3f)));
            Assert.That(Math.Abs(box.GroupPosition.X - p10.X) + Math.Abs(box.GroupPosition.Y - p10.Y), Is.GreaterThan(1f), "off-centre");
            Assert.That(Math.Abs(box.GroupPosition.X - p10.X), Is.LessThan(1.5f + 3f).And.GreaterThan(0f));
            Assert.That(box.GroupPosition.Z - 1.5f, Is.EqualTo(LabTerrain.GroundAt(s_night.Heights, box.GroupPosition.X, box.GroupPosition.Y)).Within(0.01), "on the ground");

            Vector3 p11 = Vec(ByItem(11).GetProperty("carrierPosition"));
            SceneObjectPart roof = Support("Projector 11 roof").RootPart;
            Assert.That(roof.Scale, Is.EqualTo(new Vector3(12f, 12f, 0.3f)));
            double ground = LabTerrain.GroundAt(s_night.Heights, roof.GroupPosition.X, roof.GroupPosition.Y);
            Assert.That(roof.GroupPosition.Z - 0.15 - ground, Is.EqualTo(4.0).Within(0.01), "the underside is 4 m above the ground");
            Assert.That(roof.GroupPosition.Z - 0.15 - p11.Z, Is.EqualTo(0.5).Within(0.01), "the projector is 0.5 m below the roof");
            Assert.That(Math.Abs(p11.X - roof.GroupPosition.X), Is.LessThan(6.0), "under the roof (x)");
            Assert.That(Math.Abs(p11.Y - roof.GroupPosition.Y), Is.LessThan(6.0), "under the roof (y)");
            SceneObjectGroup[] posts = s_night.Archive.Objects.Where(g => g.RootPart.Name.StartsWith("Projector 11 post ", StringComparison.Ordinal)).ToArray();
            Assert.That(posts, Has.Length.EqualTo(4));
            Assert.That(posts.Select(p => (Math.Sign(p.RootPart.GroupPosition.X - roof.GroupPosition.X), Math.Sign(p.RootPart.GroupPosition.Y - roof.GroupPosition.Y))).Distinct().Count(), Is.EqualTo(4), "one at each corner");
            // The beam leaves the roof's edge: from 1.5 m inside the north edge, 45 degrees down and north, it is past the edge after 1.5 m and has fallen 1.5 m.
            Assert.That(roof.GroupPosition.Y + 6f - p11.Y, Is.EqualTo(1.5f).Within(0.01));

            SceneObjectGroup turned = Support("Projector 14 on a rotated child");
            Quaternion expected = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(Math.PI / 2));
            Assert.That(Math.Abs(Quaternion.Dot(turned.RootPart.RotationOffset, expected)), Is.GreaterThan(0.9999f), "the root is turned 90 degrees about Z");
        }

        // ---- level ground, and the nearest other thing --------------------------------------------------------------

        [Test]
        public void EveryProjectorStandsOnLevelLandAboveTheWaterAndFarEnoughFromTheEdges()
        {
            foreach (JsonElement projector in s_projectors)
            {
                Vector3 at = Vec(projector.GetProperty("carrierPosition"));
                double radius = Math.Max(projector.GetProperty("light").GetProperty("radius").GetDouble(), 6.0);
                double low = double.MaxValue, high = double.MinValue;
                for (double dx = -radius; dx <= radius; dx += 1.0)
                    for (double dy = -radius; dy <= radius; dy += 1.0)
                    {
                        if (dx * dx + dy * dy > radius * radius)
                            continue;
                        double g = LabTerrain.GroundAt(s_night.Heights, at.X + dx, at.Y + dy);
                        low = Math.Min(low, g);
                        high = Math.Max(high, g);
                    }
                Assert.That(high - low, Is.LessThanOrEqualTo(0.1), projector.GetProperty("carrier").GetString() + " is not on level ground");
                Assert.That(low, Is.GreaterThan(s_night.Water + 2), projector.GetProperty("carrier").GetString() + " is near water");
                Assert.That(at.X, Is.InRange(8f, 248f));
                Assert.That(at.Y, Is.InRange(8f, 248f));
            }
        }

        [Test]
        public void TheClearanceFactsAreWhatTheObjectsOfTheRegionAndOfItsNeighboursSayAndNoProjectorFallsShortOfOnlyWhatNothingCouldAvoid()
        {
            // Every object of 04 and every object of the three regions that touch it, as those regions build them whole (not only their edge kit and edge plants), in 04's metres.
            List<LabProjectors.Obstacle> others = new List<LabProjectors.Obstacle>();
            foreach (SceneObjectGroup group in s_night.Archive.Objects)
                others.AddRange(LabProjectors.ObstaclesOf(group, Vector3.Zero));
            foreach (LabRegion neighbour in LabWorld.Surrounding(s_night.Region))
            {
                LabBuilt built = LabBuild.Build(neighbour, s_content);
                Vector3 shift = new Vector3((neighbour.CellX - s_night.Region.CellX) * 256f, (neighbour.CellY - s_night.Region.CellY) * 256f, 0f);
                foreach (SceneObjectGroup group in built.Archive.Objects)
                    others.AddRange(LabProjectors.ObstaclesOf(group, shift, neighbour.Hex + ": "));
            }

            foreach (JsonElement projector in s_projectors)
            {
                int item = projector.GetProperty("item").GetInt32();
                string prefix = "Projector " + item.ToString("00") + " ";
                Vector3 at = Vec(projector.GetProperty("carrierPosition"));
                double nearest = others.Where(o => !o.Name.StartsWith(prefix, StringComparison.Ordinal)).Min(o => LabProjectors.Distance(at, o));
                JsonElement clearance = projector.GetProperty("clearance");
                string who = projector.GetProperty("carrier").GetString();
                Assert.That(clearance.GetProperty("distance").GetDouble(), Is.EqualTo(nearest).Within(0.002), who + ": the nearest other thing");
                double required = projector.GetProperty("light").GetProperty("on").GetBoolean() ? projector.GetProperty("light").GetProperty("radius").GetDouble() * 1.5 + 10.0 : 10.0;
                Assert.That(clearance.GetProperty("required").GetDouble(), Is.EqualTo(required).Within(0.001), who);
                Assert.That(clearance.GetProperty("shortfall").GetDouble(), Is.EqualTo(Math.Max(0.0, required - nearest)).Within(0.002), who);
            }
        }
    }
}
