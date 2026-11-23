using System;
using System.IO;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.RegionLoader.Filesystem;
using Halcyon.Region.CoreModules.Avatar.Currency;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The prim COUNT limit has a clear name, <c>prim_limit</c> (handoff brief 65, the owner's decision of 2026-11-23); the old <c>nonphysical_prim_max</c> is still read as the
    /// count when the new key is absent. And the two capacity numbers the viewer is sent, the statistics message's <c>ObjectCapacity</c> and the economy data's, report the region's
    /// real count limit: they were a constant 45000 whatever the region's limit was. The viewer reads the first as the region's maximum number of tasks and, in the About Land,
    /// Build and object weights floaters and the buy land floater, takes the smaller of it and the parcel's capacity; the second it stores and logs.
    /// </summary>
    [TestFixture]
    public class PrimLimitCapacityReportTests
    {
        private const string RegionId = "11111111-2222-3333-4444-555555555555";
        private static int s_nextPort = 41700;
        private Scene m_scene;

        [TearDown]
        public void TearDown()
        {
            if (m_scene != null)
                SceneHelper.TearDownScene(m_scene);
            m_scene = null;
        }

        private static string RegionFile(string limits)
        {
            return "[Region]\n"
                + "sim_UUID = \"" + RegionId + "\"\n"
                + "sim_name = \"Capacity Region\"\n"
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
                + "region_product = \"1\"\n"
                + "region_access = \"0\"\n"
                + "outside_ip = \"\"\n";
        }

        private static RegionInfo Load(string toml)
        {
            string dir = TestTemp.NewDirectory("prim-limit-capacity");
            File.WriteAllText(Path.Combine(dir, "region.toml"), toml);
            ConfigSource source = new ConfigSource();
            source.AddConfig("Startup").Set("regionload_regionsdir", dir);
            RegionLoaderFileSystem loader = new RegionLoaderFileSystem();
            loader.SetIniConfigSource(source);
            RegionInfo[] regions = loader.LoadRegions();
            Assert.That(regions, Has.Length.EqualTo(1));
            return regions[0];
        }

        private Scene SceneOf(RegionInfo region)
        {
            m_scene = SceneHelper.CreateFullScene((ushort)System.Threading.Interlocked.Increment(ref s_nextPort), 1001, 1002, null, null, null, null, region);
            return m_scene;
        }

        private static int ParcelCapacity(Scene scene, int area)
        {
            return new LandObject(UUID.Random(), false, scene).getMaxPrimCount(area, false);
        }

        /// <summary>The statistics message the region would send now: the reporter's own timer stopped, one beat taken.</summary>
        private static SimStats StatisticsMessage(Scene scene)
        {
            SimStatsReporter reporter = scene.StatsReporter;
            ((System.Timers.Timer)typeof(SimStatsReporter).GetField("m_report", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(reporter)).Stop();
            SimStats sent = null;
            reporter.OnSendStatsResult += stats => sent = stats;
            typeof(SimStatsReporter).GetMethod("statsHeartBeat", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(reporter, new object[] { null, null });
            Assert.That(sent, Is.Not.Null);
            return sent;
        }

        /// <summary>The ObjectCapacity of the economy data a client is sent when it asks for it, by a money module made as a region's is.</summary>
        private static int EconomyCapacity(Scene scene, string economyLines)
        {
            ConfigSource config = new ConfigSource();
            IConfig economy = config.AddConfig("Economy");
            foreach (string line in economyLines.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] pair = line.Split('=');
                economy.Set(pair[0].Trim(), pair[1].Trim());
            }

            AvatarCurrency currency = new AvatarCurrency();
            currency.Initialize(scene, config);

            MockClientAPI client = new MockClientAPI { Scene = scene };
            scene.EventManager.TriggerOnNewClient(client);
            client.RaiseEconomyDataRequest(UUID.Random());
            Assert.That(client.EconomyDataSent, Is.True, "the money module answered the request");
            return client.EconomyObjectCapacity;
        }

        [Test]
        public void PrimLimitIsTheCountAndWinsOverTheOldKey()
        {
            Scene scene = SceneOf(Load(RegionFile("prim_limit = \"15000\"\nnonphysical_prim_max = \"256\"\n")));

            Assert.That(scene.RegionInfo.PrimLimit, Is.EqualTo(15000));
            Assert.That(ParcelCapacity(scene, 65536), Is.EqualTo(15000), "a whole-region parcel holds the count");
        }

        [Test]
        public void TheOldKeyAloneIsStillTheCount()
        {
            Scene scene = SceneOf(Load(RegionFile("nonphysical_prim_max = \"15000\"\n")));

            Assert.That(scene.RegionInfo.PrimLimit, Is.EqualTo(15000));
        }

        [Test]
        public void TheStatisticsMessageReportsTheRegionsRealCountLimit()
        {
            // It said 45000 whatever the region's limit was; the viewer takes the smaller of this and a parcel's capacity (llviewermessage's process_sim_stats, setMaxTasks).
            Scene scene = SceneOf(Load(RegionFile("prim_limit = \"15000\"\n")));

            Assert.That(StatisticsMessage(scene).ObjectCapacity, Is.EqualTo(15000u));
        }

        [Test]
        public void TheStatisticsMessageOfARegionWithTheOldKeyReportsItsCount()
        {
            Scene scene = SceneOf(Load(RegionFile("nonphysical_prim_max = \"15000\"\n")));

            Assert.That(StatisticsMessage(scene).ObjectCapacity, Is.EqualTo(15000u));
        }

        [Test]
        public void TheStatisticsMessageOfARegionWithNoLimitReportsTheDefault()
        {
            Scene scene = SceneOf(Load(RegionFile(string.Empty)));

            Assert.That(StatisticsMessage(scene).ObjectCapacity, Is.EqualTo((uint)RegionInfo.DEFAULT_REGION_PRIM_LIMIT));
        }

        [Test]
        public void TheEconomyDataReportsTheRegionsRealCountLimit()
        {
            Scene scene = SceneOf(Load(RegionFile("prim_limit = \"15000\"\n")));

            Assert.That(EconomyCapacity(scene, string.Empty), Is.EqualTo(15000));
        }

        [Test]
        public void AnObjectCapacityInTheEconomySectionChangesNothing()
        {
            // The setting limited nothing and is removed; a file that still has it loads (the start-up warning is ObsoleteSettings's).
            Scene scene = SceneOf(Load(RegionFile("prim_limit = \"15000\"\n")));

            Assert.That(EconomyCapacity(scene, "ObjectCapacity = 99\n"), Is.EqualTo(15000));
        }
    }
}
