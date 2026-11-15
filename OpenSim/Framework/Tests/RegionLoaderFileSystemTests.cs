using System;
using System.IO;
using Halcyon.Configuration;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Framework.RegionLoader.Filesystem;

namespace OpenSim.Framework.Tests
{
    /// <summary>
    /// Region definitions on disk: TOML (ADR 0016) is the form, the XML form stays readable and has no end date.
    /// </summary>
    [TestFixture]
    public class RegionLoaderFileSystemTests
    {
        private const string RegionId = "11111111-2222-3333-4444-555555555555";
        private string _dir;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "halcyon-regions-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_dir, true);
        }

        private RegionInfo[] Load()
        {
            ConfigSource source = new ConfigSource();
            source.AddConfig("Startup").Set("regionload_regionsdir", _dir);
            RegionLoaderFileSystem loader = new RegionLoaderFileSystem();
            loader.SetIniConfigSource(source);
            return loader.LoadRegions();
        }

        private static string Toml(string name, int port)
        {
            return "[Region]\n" +
                "sim_UUID = \"" + RegionId + "\"\n" +
                "sim_name = \"" + name + "\"\n" +
                "sim_location_x = 1001\n" +
                "sim_location_y = 1002\n" +
                "internal_ip_address = \"0.0.0.0\"\n" +
                "internal_ip_port = " + port + "\n" +
                "allow_alternate_ports = false\n" +
                "external_host_name = \"sim.example.org\"\n" +
                "master_avatar_uuid = \"00000000-0000-0000-0000-000000000000\"\n" +
                "master_avatar_first = \"Test\"\n" +
                "master_avatar_last = \"Owner\"\n" +
                "master_avatar_pass = \"test\"\n" +
                "lastmap_uuid = \"00000000-0000-0000-0000-000000000000\"\n" +
                "lastmap_refresh = 0\n" +
                "nonphysical_prim_max = 256\n" +
                "physical_prim_max = 10\n" +
                "clamp_prim_size = false\n" +
                "object_capacity = 0\n" +
                "region_product = 1\n" +
                "region_access = 0\n" +
                "outside_ip = \"\"\n";
        }

        private static string Xml(string name, int port)
        {
            return "<Root><Config sim_UUID=\"" + RegionId + "\" sim_name=\"" + name + "\" sim_location_x=\"1001\" sim_location_y=\"1002\" " +
                "internal_ip_address=\"0.0.0.0\" internal_ip_port=\"" + port + "\" allow_alternate_ports=\"false\" external_host_name=\"sim.example.org\" " +
                "master_avatar_uuid=\"00000000-0000-0000-0000-000000000000\" master_avatar_first=\"Test\" master_avatar_last=\"Owner\" master_avatar_pass=\"test\" " +
                "lastmap_uuid=\"00000000-0000-0000-0000-000000000000\" lastmap_refresh=\"0\" nonphysical_prim_max=\"256\" physical_prim_max=\"10\" " +
                "clamp_prim_size=\"false\" object_capacity=\"0\" region_product=\"1\" region_access=\"0\" outside_ip=\"\" /></Root>";
        }

        [Test]
        public void ATomlRegionFileIsRead()
        {
            File.WriteAllText(Path.Combine(_dir, "one.toml"), Toml("Toml Region", 9101));

            RegionInfo[] regions = Load();

            Assert.That(regions, Has.Length.EqualTo(1));
            Assert.That(regions[0].RegionName, Is.EqualTo("Toml Region"));
            Assert.That(regions[0].RegionID, Is.EqualTo(LibreMetaverse.UUID.Parse(RegionId)));
            Assert.That(regions[0].RegionLocX, Is.EqualTo(1001u));
            Assert.That(regions[0].InternalEndPoint.Port, Is.EqualTo(9101));
            Assert.That(regions[0].ExternalHostName, Is.EqualTo("sim.example.org"));
        }

        [Test]
        public void AnXmlRegionFileIsStillRead()
        {
            File.WriteAllText(Path.Combine(_dir, "one.xml"), Xml("Xml Region", 9102));

            RegionInfo[] regions = Load();

            Assert.That(regions, Has.Length.EqualTo(1));
            Assert.That(regions[0].RegionName, Is.EqualTo("Xml Region"));
            Assert.That(regions[0].InternalEndPoint.Port, Is.EqualTo(9102));
        }

        [Test]
        public void TheTomlFileWinsOverTheXmlFileOfTheSameName()
        {
            File.WriteAllText(Path.Combine(_dir, "one.xml"), Xml("Old", 9102));
            File.WriteAllText(Path.Combine(_dir, "one.toml"), Toml("New", 9103));
            File.WriteAllText(Path.Combine(_dir, "two.xml"), Xml("Other", 9104));

            RegionInfo[] regions = Load();

            Assert.That(regions, Has.Length.EqualTo(2));
            Assert.That(regions[0].RegionName, Is.EqualTo("New"));
            Assert.That(regions[1].RegionName, Is.EqualTo("Other"));
        }

        [Test]
        public void AReadLeavesACompleteTomlFileIntact()
        {
            string path = Path.Combine(_dir, "one.toml");
            File.WriteAllText(path, Toml("Round Trip", 9105));

            Load();

            ConfigSource written = new TomlConfigSource(path);
            Assert.That(written.Configs["Region"].GetString("sim_name"), Is.EqualTo("Round Trip"));
            Assert.That(written.Configs["Region"].GetInt("internal_ip_port"), Is.EqualTo(9105));
        }
    }
}
