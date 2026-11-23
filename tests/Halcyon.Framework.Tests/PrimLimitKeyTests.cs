using System;
using System.IO;
using System.Xml;
using Halcyon.Configuration;
using Halcyon.Framework.RegionLoader.Filesystem;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The region's prim COUNT limit is the region key <c>prim_limit</c> (handoff brief 65, the owner's decision of 2026-11-23). The old <c>nonphysical_prim_max</c> means the same
    /// count, in spite of its name, and stays read as the count when <c>prim_limit</c> is absent (or 0), silently: the website toolkit's region definition and the admin API's
    /// region XML keep writing the old name. A key that is not set is not written into a region file, so a file with only the old key is not rewritten with both.
    /// </summary>
    [TestFixture]
    public class PrimLimitKeyTests
    {
        private const string RegionId = "11111111-2222-3333-4444-555555555555";
        private string _dir;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "halcyon-prim-limit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_dir, true);
        }

        private static RegionInfo FromXml(string attributes)
        {
            XmlDocument document = new XmlDocument();
            document.LoadXml("<Root><Config sim_UUID=\"" + RegionId + "\" sim_name=\"Count Region\" sim_location_x=\"1000\" sim_location_y=\"1001\" internal_ip_address=\"0.0.0.0\" "
                + "internal_ip_port=\"9002\" allow_alternate_ports=\"false\" external_host_name=\"sim.example.org\" master_avatar_uuid=\"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee\" "
                + "physical_prim_max=\"0\" clamp_prim_size=\"false\" region_product=\"0\" region_access=\"0\" outside_ip=\"\" " + attributes + " /></Root>");
            return new RegionInfo("test", document.DocumentElement, true, null);
        }

        private static string Toml(string limits)
        {
            return "[Region]\n" +
                "sim_UUID = \"" + RegionId + "\"\n" +
                "sim_name = \"Count Region\"\n" +
                "sim_location_x = 1001\n" +
                "sim_location_y = 1002\n" +
                "internal_ip_address = \"0.0.0.0\"\n" +
                "internal_ip_port = 9101\n" +
                "allow_alternate_ports = false\n" +
                "external_host_name = \"sim.example.org\"\n" +
                "master_avatar_uuid = \"00000000-0000-0000-0000-000000000000\"\n" +
                "master_avatar_first = \"Test\"\n" +
                "master_avatar_last = \"Owner\"\n" +
                "master_avatar_pass = \"test\"\n" +
                "lastmap_uuid = \"00000000-0000-0000-0000-000000000000\"\n" +
                "lastmap_refresh = 0\n" +
                limits +
                "region_product = 1\n" +
                "region_access = 0\n" +
                "outside_ip = \"\"\n";
        }

        /// <summary>Reads the file as a region process does (the loader writes defaults back into it) and returns the region and what the file says afterwards.</summary>
        private (RegionInfo Region, string After) Read(string limits)
        {
            string path = Path.Combine(_dir, "count.toml");
            File.WriteAllText(path, Toml(limits));
            ConfigSource source = new ConfigSource();
            source.AddConfig("Startup").Set("regionload_regionsdir", _dir);
            RegionLoaderFileSystem loader = new RegionLoaderFileSystem();
            loader.SetIniConfigSource(source);
            RegionInfo[] regions = loader.LoadRegions();
            Assert.That(regions, Has.Length.EqualTo(1));
            return (regions[0], File.ReadAllText(path));
        }

        [Test]
        public void ANewKeyThatIsSetOverridesTheOldOne()
        {
            Assert.That(FromXml("prim_limit=\"20000\" nonphysical_prim_max=\"15000\"").PrimLimit, Is.EqualTo(20000));
            Assert.That(FromXml("nonphysical_prim_max=\"15000\" prim_limit=\"20000\"").PrimLimit, Is.EqualTo(20000), "the order of the attributes does not matter");
        }

        [Test]
        public void TheOldKeyAloneIsTheCount()
        {
            Assert.That(FromXml("nonphysical_prim_max=\"15000\"").PrimLimit, Is.EqualTo(15000));
        }

        [Test]
        public void TheNewKeyAloneIsTheCount()
        {
            Assert.That(FromXml("prim_limit=\"15000\"").PrimLimit, Is.EqualTo(15000));
        }

        [Test]
        public void ANewKeyOfZeroFallsBackToTheOldOneAndThenToTheDefault()
        {
            Assert.That(FromXml("prim_limit=\"0\" nonphysical_prim_max=\"15000\"").PrimLimit, Is.EqualTo(15000));
            Assert.That(FromXml("prim_limit=\"0\"").PrimLimit, Is.EqualTo(RegionInfo.DEFAULT_REGION_PRIM_LIMIT));
            Assert.That(FromXml("").PrimLimit, Is.EqualTo(RegionInfo.DEFAULT_REGION_PRIM_LIMIT));
        }

        [Test]
        public void TheWebsiteToolkitsRegionDefinitionStillLoadsAsACountOf15000AndABothKeysDefinitionUsesTheNewOne()
        {
            string toolkit = File.ReadAllText(Path.Combine(RepositoryRoot(), "tests", "Fixtures", "website-toolkit-region.xml"));
            Assert.That(toolkit, Does.Contain("nonphysical_prim_max=\"15000\""), "the fixture is the toolkit's and is not edited");

            XmlDocument document = new XmlDocument();
            document.LoadXml(toolkit);
            XmlElement root = (XmlElement)document.SelectSingleNode("/Regions/Root");
            Assert.That(new RegionInfo("toolkit", root, true, null).PrimLimit, Is.EqualTo(15000));

            ((XmlElement)root.SelectSingleNode("Config")).SetAttribute("prim_limit", "30000");
            Assert.That(new RegionInfo("both", root, true, null).PrimLimit, Is.EqualTo(30000));
        }

        [Test]
        public void ARegionFileWithOnlyTheOldKeyIsNotRewrittenWithBoth()
        {
            (RegionInfo region, string after) = Read("nonphysical_prim_max = 15000\n");

            Assert.That(region.PrimLimit, Is.EqualTo(15000));
            Assert.That(after, Does.Not.Contain("prim_limit"));
            Assert.That(after, Does.Contain("nonphysical_prim_max"));
        }

        [Test]
        public void ARegionFileWithNeitherKeyGetsNeitherWrittenIn()
        {
            (RegionInfo region, string after) = Read(string.Empty);

            Assert.That(region.PrimLimit, Is.EqualTo(RegionInfo.DEFAULT_REGION_PRIM_LIMIT));
            Assert.That(after, Does.Not.Contain("prim_limit"));
            Assert.That(after, Does.Not.Contain("nonphysical_prim_max"), "the misleading old name is not written for a file that never had it");
        }

        [Test]
        public void ARegionFileWithOnlyTheNewKeyIsReadAndKeepsOnlyIt()
        {
            (RegionInfo region, string after) = Read("prim_limit = 15000\n");

            Assert.That(region.PrimLimit, Is.EqualTo(15000));
            Assert.That(after, Does.Contain("prim_limit"));
            Assert.That(after, Does.Not.Contain("nonphysical_prim_max"));
        }

        [Test]
        public void ARegionFileWithBothKeysUsesTheNewOneAndKeepsBoth()
        {
            (RegionInfo region, string after) = Read("prim_limit = 20000\nnonphysical_prim_max = 15000\n");

            Assert.That(region.PrimLimit, Is.EqualTo(20000));
            Assert.That(after, Does.Contain("prim_limit"));
            Assert.That(after, Does.Contain("nonphysical_prim_max"));
        }

        [Test]
        public void AnObjectCapacityLineInAnOldFileStillLoadsAndIsNotWrittenInWhereThereWasNone()
        {
            // object_capacity limited nothing and is removed (brief 65): an old file or toolkit definition that carries it must still load.
            (RegionInfo with, string kept) = Read("prim_limit = 15000\nobject_capacity = 0\n");
            Assert.That(with.PrimLimit, Is.EqualTo(15000));
            Assert.That(kept, Does.Contain("object_capacity"), "a line the operator wrote is left alone");

            File.Delete(Path.Combine(_dir, "count.toml"));
            (RegionInfo without, string after) = Read("prim_limit = 15000\n");
            Assert.That(without.PrimLimit, Is.EqualTo(15000));
            Assert.That(after, Does.Not.Contain("object_capacity"));
        }

        private static string RepositoryRoot()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            return directory.FullName;
        }
    }
}
