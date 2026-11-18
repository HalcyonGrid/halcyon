using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using Halcyon.Configuration;
using Halcyon.Framework.Communications;
using Halcyon.Framework.RegionLoader.Filesystem;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// A region's <c>outside_ip</c> (ADR 0030 decision 3): an IPv4 address or a DNS name. The region is the only resolver, once at each registration with the grid server, and sends
    /// the literal; a name must resolve to exactly one IPv4 address; whichever form it takes it is checked at start-up; an IPv6 literal is refused; no message holds the value.
    /// A fake resolver stands in for DNS: these tests never look anything up.
    /// </summary>
    [TestFixture]
    public class OutsideIpTests
    {
        private const string Name = "region-host.example.org";

        private static Func<string, IPAddress[]> Answers(params string[] addresses)
        {
            IPAddress[] parsed = Array.ConvertAll(addresses, IPAddress.Parse);
            return name => parsed;
        }

        private static Func<string, IPAddress[]> NeverCalled()
        {
            return name => throw new AssertionException("the resolver must not be called for an address");
        }

        #region The form, checked at start-up

        [TestCase("203.0.113.9")]
        [TestCase("127.0.0.1")]
        [TestCase("region-host.example.org")]
        [TestCase("Region-Host.Example.ORG")]
        [TestCase("gridhost")]
        [TestCase("under_score.example")]
        [TestCase("a1.b2.c3")]
        [TestCase("xn--bcher-kva.example")]
        public void AnIPv4AddressOrADnsNameIsAccepted(string text)
        {
            Assert.That(OutsideIpRules.Problem(text), Is.Null);
            Assert.That(OutsideIpRules.IsValid(text), Is.True);
        }

        [TestCase("")]
        [TestCase(null)]
        public void NoValueMeansNone(string text)
        {
            Assert.That(OutsideIpRules.Problem(text), Is.Null);
            Assert.That(OutsideIpRules.IsValid(text), Is.True);
        }

        [TestCase("::1", "an IPv6 literal")]
        [TestCase("2001:db8::1", "an IPv6 literal")]
        [TestCase("[2001:db8::1]", "brackets")]
        [TestCase("::ffff:203.0.113.9", "an IPv4-mapped IPv6 literal")]
        [TestCase("999.1.1.1", "an octet over 255")]
        [TestCase("1.2.3", "three parts")]
        [TestCase("127.1", "two parts")]
        [TestCase("2130706433", "a single number")]
        [TestCase("1.2.3.4.5", "five parts")]
        [TestCase("203.0.113.9:7000", "a port")]
        [TestCase("http://region-host.example.org", "a URL")]
        [TestCase("region-host.example.org/", "a path")]
        [TestCase("-region.example", "a label starting with a dash")]
        [TestCase("region-.example", "a label ending with a dash")]
        [TestCase("region..example", "an empty label")]
        [TestCase(".example", "a leading dot")]
        [TestCase("region host.example", "a space")]
        [TestCase(" region-host.example", "a leading space")]
        [TestCase("$SECRET", "an environment indirection")]
        [TestCase("region%20host", "a percent escape")]
        public void AnythingElseIsAProblemThatNamesTheKeyAndNotTheValue(string text, string why)
        {
            string problem = OutsideIpRules.Problem(text);

            Assert.That(problem, Is.Not.Null, why);
            Assert.That(OutsideIpRules.IsValid(text), Is.False, why);
            Assert.That(problem, Does.Contain("outside_ip"));
            Assert.That(problem, Does.Not.Contain(text.Trim()), "the value is never in the message");
        }

        [Test]
        public void ANameLongerThan253CharactersOrWithALabelLongerThan63IsAProblem()
        {
            string label63 = new string('a', 63);
            Assert.That(OutsideIpRules.Problem(label63 + ".example"), Is.Null);
            Assert.That(OutsideIpRules.Problem(label63 + "a.example"), Is.Not.Null);
            Assert.That(OutsideIpRules.Problem(string.Join(".", new string('a', 62), new string('b', 62), new string('c', 62), new string('d', 62), "example")), Is.Not.Null);
        }

        [Test]
        public void ALiteralIsToldFromAName()
        {
            Assert.That(OutsideIpRules.IsLiteral("203.0.113.9"), Is.True);
            Assert.That(OutsideIpRules.IsLiteral(Name), Is.False);
            Assert.That(OutsideIpRules.IsLiteral(String.Empty), Is.False);
            Assert.That(OutsideIpRules.IsLiteral(null), Is.False);
        }

        #endregion

        #region Resolving, with a fake resolver

        [Test]
        public void ALiteralIsReturnedAsItIsAndNothingIsLookedUp()
        {
            Assert.That(OutsideIpRules.Resolve("203.0.113.9", NeverCalled()), Is.EqualTo("203.0.113.9"));
        }

        [Test]
        public void ANameThatResolvesToOneIPv4AddressGivesThatLiteral()
        {
            string asked = null;
            string literal = OutsideIpRules.Resolve(Name, n => { asked = n; return new[] { IPAddress.Parse("198.51.100.7") }; });

            Assert.That(literal, Is.EqualTo("198.51.100.7"));
            Assert.That(asked, Is.EqualTo(Name));
        }

        [Test]
        public void AnIPv6RecordBesideTheOneIPv4RecordIsIgnored()
        {
            Assert.That(OutsideIpRules.Resolve(Name, Answers("2001:db8::7", "198.51.100.7")), Is.EqualTo("198.51.100.7"));
        }

        [Test]
        public void TheSameAddressTwiceIsOneAddress()
        {
            Assert.That(OutsideIpRules.Resolve(Name, Answers("198.51.100.7", "198.51.100.7")), Is.EqualTo("198.51.100.7"));
        }

        [Test]
        public void ANameThatResolvesToTwoIPv4AddressesIsRefusedNamingTheKeyAndNotTheName()
        {
            OutsideIpException e = Assert.Throws<OutsideIpException>(() => OutsideIpRules.Resolve(Name, Answers("198.51.100.7", "198.51.100.8")));

            Assert.That(e.Message, Does.Contain("outside_ip"));
            Assert.That(e.Message, Does.Contain("more than one"));
            Assert.That(e.Message, Does.Not.Contain(Name));
            Assert.That(e.Message, Does.Not.Contain("198.51.100"));
        }

        [Test]
        public void ANameThatResolvesToNothingIsRefused()
        {
            OutsideIpException e = Assert.Throws<OutsideIpException>(() => OutsideIpRules.Resolve(Name, Answers()));

            Assert.That(e.Message, Does.Contain("outside_ip"));
            Assert.That(e.Message, Does.Contain("no IPv4"));
            Assert.That(e.Message, Does.Not.Contain(Name));
        }

        [Test]
        public void ANameThatResolvesToIPv6OnlyIsRefused()
        {
            OutsideIpException e = Assert.Throws<OutsideIpException>(() => OutsideIpRules.Resolve(Name, Answers("2001:db8::7")));

            Assert.That(e.Message, Does.Contain("outside_ip"));
            Assert.That(e.Message, Does.Contain("no IPv4"));
            Assert.That(e.Message, Does.Not.Contain(Name));
        }

        [Test]
        public void ALookupThatFailsIsRefusedWithoutTheExceptionTextOrTheName()
        {
            OutsideIpException e = Assert.Throws<OutsideIpException>(() => OutsideIpRules.Resolve(Name, n => throw new SocketException((int)SocketError.HostNotFound)));

            Assert.That(e.Message, Does.Contain("outside_ip"));
            Assert.That(e.Message, Does.Contain("did not resolve"));
            Assert.That(e.Message, Does.Not.Contain(Name));
            Assert.That(e.InnerException, Is.TypeOf<SocketException>());
        }

        [Test]
        public void ALookupReturningNothingAtAllIsRefused()
        {
            Assert.Throws<OutsideIpException>(() => OutsideIpRules.Resolve(Name, n => null));
        }

        [Test]
        public void ABadSettingIsRefusedBeforeAnythingIsLookedUp()
        {
            Assert.Throws<OutsideIpException>(() => OutsideIpRules.Resolve("2001:db8::1", NeverCalled()));
            Assert.Throws<OutsideIpException>(() => OutsideIpRules.Resolve("not a name", NeverCalled()));
        }

        [TestCase("10.1.2.3")]
        [TestCase("127.0.0.1")]
        [TestCase("169.254.10.1")]
        [TestCase("172.16.0.1")]
        [TestCase("172.31.255.254")]
        [TestCase("192.168.1.1")]
        [TestCase("100.64.0.1")]
        [TestCase("100.127.255.254")]
        public void AResultInAPrivateLoopbackLinkLocalOrCarrierGradeRangeIsAWarningThatNamesTheKeyAndNotTheAddress(string literal)
        {
            string warning = OutsideIpRules.PrivateRangeWarning(literal);

            Assert.That(warning, Is.Not.Null);
            Assert.That(warning, Does.Contain("outside_ip"));
            Assert.That(warning, Does.Not.Contain(literal));
        }

        [TestCase("203.0.113.9")]
        [TestCase("198.51.100.7")]
        [TestCase("172.32.0.1")]
        [TestCase("100.128.0.1")]
        [TestCase("8.8.8.8")]
        public void APublicResultIsNoWarning(string literal)
        {
            Assert.That(OutsideIpRules.PrivateRangeWarning(literal), Is.Null);
        }

        [Test]
        public void TheSystemLookupAnswersForAnAddressWithoutTheNetwork()
        {
            // Dns.GetHostAddresses returns a literal as it is, so this is not a real lookup.
            Assert.That(OutsideIpRules.SystemLookup("203.0.113.9"), Is.EqualTo(new[] { IPAddress.Parse("203.0.113.9") }));
        }

        #endregion

        #region The region's own setting: the literal travels, the name stays

        private static RegionInfo Region(string outsideIp)
        {
            RegionInfo region = new RegionInfo();
            region.RegionName = "Test Region";
            region.SetOutsideIpSetting(outsideIp);
            return region;
        }

        [Test]
        public void ALiteralSettingIsTheOutsideAddressAtOnce()
        {
            RegionInfo region = Region("203.0.113.9");

            Assert.That(region.OutsideIP, Is.EqualTo("203.0.113.9"));
            Assert.That(region.OutsideIpSetting, Is.EqualTo("203.0.113.9"));
        }

        [Test]
        public void ANameSettingIsNotTheOutsideAddressUntilItIsResolved()
        {
            RegionInfo region = Region(Name);

            Assert.That(region.OutsideIP, Is.Null, "a name never reaches the grid server or a viewer");
            Assert.That(region.OutsideIpSetting, Is.EqualTo(Name));
            Assert.That(region.ToSnapshot().OutsideIP, Is.Null);
        }

        [Test]
        public void NoSettingIsNone()
        {
            Assert.That(Region(null).OutsideIP, Is.Null);
            Assert.That(Region(String.Empty).OutsideIP, Is.Null);
            Assert.That(Region(String.Empty).OutsideIpSetting, Is.Null);
        }

        [Test]
        public void ResolvingAtRegistrationSetsTheLiteralAndEachRegistrationLooksTheNameUpAgain()
        {
            RegionInfo region = Region(Name);
            int lookups = 0;

            Assert.That(region.ResolveOutsideIp(n => { lookups++; return new[] { IPAddress.Parse("198.51.100.7") }; }), Is.EqualTo("198.51.100.7"));
            Assert.That(region.OutsideIP, Is.EqualTo("198.51.100.7"));
            Assert.That(region.ToSnapshot().OutsideIP, Is.EqualTo("198.51.100.7"));
            Assert.That(region.OutsideIpSetting, Is.EqualTo(Name), "the setting is still the name");

            // The next registration (a region brought offline and online in its process) picks up a new address.
            Assert.That(region.ResolveOutsideIp(n => { lookups++; return new[] { IPAddress.Parse("198.51.100.99") }; }), Is.EqualTo("198.51.100.99"));
            Assert.That(region.OutsideIP, Is.EqualTo("198.51.100.99"));
            Assert.That(lookups, Is.EqualTo(2), "one lookup per registration");
        }

        [Test]
        public void ANameThatFailsToResolveLeavesNoAddressBehind()
        {
            RegionInfo region = Region(Name);
            region.ResolveOutsideIp(Answers("198.51.100.7"));

            Assert.Throws<OutsideIpException>(() => region.ResolveOutsideIp(Answers("198.51.100.7", "198.51.100.8")));

            Assert.That(region.OutsideIP, Is.Null, "a stale address is never sent in place of the failure");
        }

        [Test]
        public void ResolvingAnUnsetOrLiteralSettingLooksNothingUp()
        {
            Assert.That(Region(null).ResolveOutsideIp(NeverCalled()), Is.Null);
            Assert.That(Region("203.0.113.9").ResolveOutsideIp(NeverCalled()), Is.EqualTo("203.0.113.9"));
        }

        [Test]
        public void TheErrorOfAFailedResolutionNamesTheRegion()
        {
            OutsideIpException e = Assert.Throws<OutsideIpException>(() => Region(Name).ResolveOutsideIp(Answers()));

            Assert.That(e.Message, Does.Contain("Test Region"));
        }

        #endregion

        #region Reading the region definition (start-up)

        private string m_dir;

        [SetUp]
        public void MakeDirectory()
        {
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-outsideip-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_dir);
        }

        [TearDown]
        public void RemoveDirectory()
        {
            Directory.Delete(m_dir, true);
        }

        private RegionInfo[] LoadWith(string outsideIp)
        {
            File.WriteAllText(Path.Combine(m_dir, "one.toml"),
                "[Region]\n" +
                "sim_UUID = \"11111111-2222-3333-4444-555555555555\"\n" +
                "sim_name = \"Outside Region\"\n" +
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
                "nonphysical_prim_max = 256\n" +
                "physical_prim_max = 10\n" +
                "clamp_prim_size = false\n" +
                "object_capacity = 0\n" +
                "region_product = 1\n" +
                "region_access = 0\n" +
                "outside_ip = \"" + outsideIp + "\"\n");
            ConfigSource source = new ConfigSource();
            source.AddConfig("Startup").Set("regionload_regionsdir", m_dir);
            RegionLoaderFileSystem loader = new RegionLoaderFileSystem();
            loader.SetIniConfigSource(source);
            return loader.LoadRegions();
        }

        [Test]
        public void ARegionFileWithAnAddressIsReadAsBefore()
        {
            RegionInfo region = LoadWith("203.0.113.9")[0];

            Assert.That(region.OutsideIP, Is.EqualTo("203.0.113.9"));
        }

        [Test]
        public void ARegionFileWithANameIsReadAndWaitsForRegistrationToResolveIt()
        {
            RegionInfo region = LoadWith(Name)[0];

            Assert.That(region.OutsideIP, Is.Null);
            Assert.That(region.OutsideIpSetting, Is.EqualTo(Name));
        }

        [Test]
        public void ARegionFileWithNoValueHasNone()
        {
            RegionInfo region = LoadWith(String.Empty)[0];

            Assert.That(region.OutsideIP, Is.Null);
            Assert.That(region.OutsideIpSetting, Is.Null);
        }

        [TestCase("2001:db8::1")]
        [TestCase("not a name")]
        [TestCase("999.1.1.1")]
        public void ARegionFileWithABadValueStopsStartUpNamingTheKeyAndNotTheValue(string bad)
        {
            ConfigException e = Assert.Throws<ConfigException>(() => LoadWith(bad));

            Assert.That(e.Message, Does.Contain("outside_ip"));
            Assert.That(e.Message, Does.Not.Contain(bad));
        }

        #endregion

        #region The admin API's region definitions

        [TestCase("")]
        [TestCase("203.0.113.9")]
        [TestCase("region-host.example.org")]
        [TestCase("gridhost")]
        public void ARegionDefinitionAcceptsAnEmptyValueAnIPv4AddressOrADnsName(string value)
        {
            Assert.That(RegionDefinitionRules.IsValidOutsideIp(value), Is.True);
        }

        [TestCase("2001:db8::1")]
        [TestCase("::1")]
        [TestCase("not a name")]
        [TestCase("999.1.1.1")]
        [TestCase(null)]
        public void ARegionDefinitionRefusesAnIPv6AddressAndAnythingThatIsNeitherAddressNorName(string value)
        {
            Assert.That(RegionDefinitionRules.IsValidOutsideIp(value), Is.False);
        }

        [Test]
        public void ARegionDefinitionsNameIsHeldTo64Characters()
        {
            string label = new string('a', 50);
            Assert.That(RegionDefinitionRules.IsValidOutsideIp(label + ".example.org"), Is.True, "62 characters");
            Assert.That(RegionDefinitionRules.IsValidOutsideIp(label + ".example.org.example"), Is.False, "70 characters");
        }

        #endregion
    }
}
