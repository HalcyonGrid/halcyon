using System;
using System.IO;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.RegionLoader.Filesystem;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A region's prim COUNT limit and its prim SIZE maximums are two numbers (handoff brief 65, the owner's decision of 2026-11-22). They used to be one: the region file's
    /// <c>nonphysical_prim_max</c> was loaded as the count limit (<c>RegionInfo.PrimLimit</c>, which <c>LandObject</c> turns into a parcel's capacity) and the same number was
    /// then taken by <c>Scene</c> as the largest prim in metres, so a region file that said 256 had room for 256 prims in the whole region, and one that said 15000 allowed prims
    /// 15000 m on a side. The tests read region files as a region process does (the loader, the scene made from the definition) and look at what is enforced.
    /// </summary>
    [TestFixture]
    public class PrimCountAndSizeLimitsTests
    {
        private const string RegionId = "11111111-2222-3333-4444-555555555555";
        private static int s_nextPort = 41500;
        private Scene m_scene;

        [TearDown]
        public void TearDown()
        {
            if (m_scene != null)
                SceneHelper.TearDownScene(m_scene);
            m_scene = null;
        }

        /// <summary>A region file as <c>grid init</c> writes it, with <paramref name="limits"/> where it writes the prim keys.</summary>
        private static string RegionFile(string limits)
        {
            return "[Region]\n"
                + "sim_UUID = \"" + RegionId + "\"\n"
                + "sim_name = \"Limits Region\"\n"
                + "sim_location_x = \"1001\"\n"
                + "sim_location_y = \"1002\"\n"
                + "internal_ip_address = \"0.0.0.0\"\n"
                + "internal_ip_port = \"9101\"\n"
                + "allow_alternate_ports = \"false\"\n"
                + "external_host_name = \"127.0.0.1\"\n"
                + "master_avatar_uuid = \"00000000-0000-0000-0000-000000000000\"\n"
                + "master_avatar_first = \"Test\"\n"
                + "master_avatar_last = \"Owner\"\n"
                + "master_avatar_pass = \"test\"\n"
                + "lastmap_uuid = \"00000000-0000-0000-0000-000000000000\"\n"
                + "lastmap_refresh = \"0\"\n"
                + limits
                + "clamp_prim_size = \"false\"\n"
                + "object_capacity = \"0\"\n"
                + "region_product = \"1\"\n"
                + "region_access = \"0\"\n"
                + "outside_ip = \"\"\n";
        }

        /// <summary>The region file as the loader reads it (a copy in a folder of its own: the loader writes defaults back into the file it reads).</summary>
        private static RegionInfo Load(string toml)
        {
            string dir = TestTemp.NewDirectory("prim-limits");
            File.WriteAllText(Path.Combine(dir, "region.toml"), toml);
            ConfigSource source = new ConfigSource();
            source.AddConfig("Startup").Set("regionload_regionsdir", dir);
            RegionLoaderFileSystem loader = new RegionLoaderFileSystem();
            loader.SetIniConfigSource(source);
            RegionInfo[] regions = loader.LoadRegions();
            Assert.That(regions, Has.Length.EqualTo(1));
            return regions[0];
        }

        private Scene SceneOf(RegionInfo region, string startup = "")
        {
            m_scene = SceneHelper.CreateFullScene((ushort)System.Threading.Interlocked.Increment(ref s_nextPort), 1001, 1002, null, null, config =>
            {
                IConfig section = config.Configs["Startup"];
                foreach (string line in startup.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] pair = line.Split('=');
                    section.Set(pair[0].Trim(), pair[1].Trim());
                }
            }, null, region);
            return m_scene;
        }

        /// <summary>What a parcel of <paramref name="area"/> square metres may hold of the region's prims, as the land code and the viewer's parcel properties compute it.</summary>
        private static int ParcelCapacity(Scene scene, int area)
        {
            return new LandObject(UUID.Random(), false, scene).getMaxPrimCount(area, false);
        }

        private static string RepositoryFile(params string[] parts)
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null, "Halcyon.slnx not found above " + AppContext.BaseDirectory);
            return Path.Combine(directory.FullName, Path.Combine(parts));
        }

        [Test]
        public void TheComposeTestGridsRegionHasTheDefaultCountAndTheAnnouncedSizes()
        {
            // The Compose region files are written by hand to the shape grid init writes; they said nonphysical_prim_max = "256", which is a count of 256 prims
            // for the whole region (a whole-region parcel could hold 256 prims) and, by the same number, a 256 m maximum.
            foreach (string name in new[] { "region-a.toml", "region-b.toml" })
            {
                RegionInfo region = Load(File.ReadAllText(RepositoryFile("deploy", "compose", "config", "regions", name)).Replace("$HALCYON_PUBLIC_HOST", "127.0.0.1").Replace("$HALCYON_REGION_IP", "127.0.0.1"));
                Scene scene = SceneOf(region);

                Assert.That(ParcelCapacity(scene, 65536), Is.EqualTo(45000), name + ": a whole-region parcel");
                Assert.That(region.PrimLimit, Is.EqualTo(RegionInfo.DEFAULT_REGION_PRIM_LIMIT), name + ": the region's prim count limit");
                Assert.That(ParcelCapacity(scene, 4096), Is.EqualTo(2812), name + ": a 4096 square metre parcel is 1/16 of the region's 45000");
                Assert.That(scene.m_maxNonphys, Is.EqualTo(256f), name);
                Assert.That(scene.m_maxPhys, Is.EqualTo(10f), name);

                SceneHelper.TearDownScene(scene);
                m_scene = null;
            }
        }

        [Test]
        public void ARegionFileWithNoPrimKeysHasTheDefaultCountAndTheBuiltInSizes()
        {
            Scene scene = SceneOf(Load(RegionFile(string.Empty)));

            Assert.That(ParcelCapacity(scene, 65536), Is.EqualTo(RegionInfo.DEFAULT_REGION_PRIM_LIMIT));
            Assert.That(scene.m_maxNonphys, Is.EqualTo(256f));
            Assert.That(scene.m_maxPhys, Is.EqualTo(10f));
        }

        [Test]
        public void TheLegacyKeyIsTheCountAndWhatTheGridInitOfBeforeWroteIsACountOf256()
        {
            // nonphysical_prim_max has always meant the count here (the website toolkit's region definitions say 15000 by it); grid init wrote 256 by mistake, and
            // a region file that still says it has room for 256 prims. The sizes do not follow it.
            Scene scene = SceneOf(Load(RegionFile("nonphysical_prim_max = \"256\"\nphysical_prim_max = \"10\"\n")));

            Assert.That(ParcelCapacity(scene, 65536), Is.EqualTo(256));
            Assert.That(scene.m_maxNonphys, Is.EqualTo(256f), "the built-in size, which happens to be the same number");
            Assert.That(scene.m_maxPhys, Is.EqualTo(10f));
        }

        [Test]
        public void ARegionDefinitionWithACountOf15000KeepsItsCountAndDoesNotAllow15000MetrePrims()
        {
            // The website toolkit's definitions say nonphysical_prim_max="15000" and physical_prim_max="10".
            Scene scene = SceneOf(Load(RegionFile("nonphysical_prim_max = \"15000\"\nphysical_prim_max = \"10\"\n")));

            Assert.That(scene.RegionInfo.PrimLimit, Is.EqualTo(15000));
            Assert.That(ParcelCapacity(scene, 65536), Is.EqualTo(15000));
            Assert.That(ParcelCapacity(scene, 4096), Is.EqualTo(938), "1/16 of 15000");
            Assert.That(scene.m_maxNonphys, Is.EqualTo(256f), "the maximum size is not the count");
            Assert.That(scene.m_maxPhys, Is.EqualTo(10f));
        }

        [TestCase(100, 256f, 10f)]
        [TestCase(5, 256f, 10f)]
        [TestCase(600000, 256f, 10f)]
        public void TheSizeMaximumsNeverDependOnTheCount(int count, float nonPhysical, float physical)
        {
            Scene scene = SceneOf(Load(RegionFile("nonphysical_prim_max = \"" + count + "\"\n")));

            Assert.That(ParcelCapacity(scene, 65536), Is.EqualTo(count));
            Assert.That(scene.m_maxNonphys, Is.EqualTo(nonPhysical));
            Assert.That(scene.m_maxPhys, Is.EqualTo(physical));
        }

        [Test]
        public void TheStartupSettingsAreTheSizeMaximumsOfARegionThatSetsNone()
        {
            // [Startup] NonPhysicalPrimMax and PhysicalPrimMax never took effect: the region's count (45000) was always above 0 and replaced them.
            Scene scene = SceneOf(Load(RegionFile(string.Empty)), "NonPhysicalPrimMax = 128\nPhysicalPrimMax = 6\n");

            Assert.That(scene.m_maxNonphys, Is.EqualTo(128f));
            Assert.That(scene.m_maxPhys, Is.EqualTo(6f));
            Assert.That(ParcelCapacity(scene, 65536), Is.EqualTo(45000), "and the count is not theirs");
        }

        [Test]
        public void ARegionsOwnSizeKeysWinOverStartup()
        {
            Scene scene = SceneOf(Load(RegionFile("max_prim_size = \"64\"\nphysical_prim_max = \"4\"\n")), "NonPhysicalPrimMax = 128\nPhysicalPrimMax = 6\n");

            Assert.That(scene.m_maxNonphys, Is.EqualTo(64f));
            Assert.That(scene.m_maxPhys, Is.EqualTo(4f));
        }

        [Test]
        public void ARegionCanAllowBiggerPrimsThanTheBuiltInSizesAndItsCountIsUntouched()
        {
            Scene scene = SceneOf(Load(RegionFile("nonphysical_prim_max = \"15000\"\nmax_prim_size = \"2048\"\nphysical_prim_max = \"64\"\n")));

            Assert.That(scene.m_maxNonphys, Is.EqualTo(2048f));
            Assert.That(scene.m_maxPhys, Is.EqualTo(64f));
            Assert.That(ParcelCapacity(scene, 65536), Is.EqualTo(15000));
        }

        [Test]
        public void ASizeOfZeroOrLessInStartupFallsBackToTheBuiltInSizeAndNeverMakesPrimsZeroMetres()
        {
            Scene scene = SceneOf(Load(RegionFile(string.Empty)), "NonPhysicalPrimMax = 0\nPhysicalPrimMax = -1\n");

            Assert.That(scene.m_maxNonphys, Is.EqualTo(256f));
            Assert.That(scene.m_maxPhys, Is.EqualTo(10f));
        }

        [Test]
        public void TheCountTheViewerIsToldIsTheCountLimit()
        {
            // The viewer's parcel properties (MaxPrims, SimWideMaxPrims) are LandObject.getParcelMaxPrimCount and getSimulatorMaxPrimCount, and the region's whole limit is
            // what CheckLandImpact refuses a rez over; all three come from RegionInfo.PrimLimit.
            Scene scene = SceneOf(Load(RegionFile("nonphysical_prim_max = \"15000\"\n")));
            LandObject parcel = new LandObject(UUID.Random(), false, scene);
            // The overrides are static: another fixture's test may have left one (a script host's), which would answer instead of the count.
            parcel.setParcelObjectMaxOverride(null);
            parcel.setSimulatorObjectMaxOverride(null);
            parcel.landData.Area = 65536;
            parcel.landData.SimwideArea = 65536;

            Assert.That(parcel.getParcelMaxPrimCount(parcel, false), Is.EqualTo(15000), "MaxPrims");
            Assert.That(parcel.getSimulatorMaxPrimCount(parcel), Is.EqualTo(15000), "SimWideMaxPrims");
            Assert.That(scene.CheckLandImpact(parcel, 15001, out string reason), Is.False);
            Assert.That(reason, Is.EqualTo("region"));
        }
    }
}
