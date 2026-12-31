using Halcyon.Configuration;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// ADR 0030 decision 9: regions are on a host of their own. A script can serve any content type, HTML included, from <c>llRequestSecureURL</c>'s address, and cookies are scoped
    /// by host and ignore the port, so <c>[Network] public_url</c> and <c>[GridPages] public_url</c> on one host is a warning (not an error: a private or test grid may not care),
    /// once at start-up, naming both keys and quoting neither value.
    /// </summary>
    [TestFixture]
    public class PublicUrlSameHostTests
    {
        private static IConfigSource Source(string network, string pages)
        {
            return TomlConfigSource.Parse("[Network]\n" + (network == null ? string.Empty : "public_url = \"" + network + "\"\n") + "[GridPages]\n" + (pages == null ? string.Empty : "public_url = \"" + pages + "\"\n"), "test");
        }

        [TestCase("https://grid.example:9443", "https://grid.example")]
        [TestCase("https://grid.example/east", "https://grid.example/pages")]
        [TestCase("http://GRID.example:9000", "https://grid.EXAMPLE:8009")]
        [TestCase("https://127.0.0.1:9000", "http://127.0.0.1:8009")]
        [TestCase("https://[2001:db8::1]:9000", "https://[2001:db8::1]:8009")]
        public void TheSameHostIsAWarningThatNamesBothKeysAndQuotesNeitherValue(string region, string pages)
        {
            string warning = PublicUrlSetting.SameHostWarning(Source(region, pages));

            Assert.That(warning, Is.Not.Null);
            Assert.That(warning, Does.Contain("[Network] public_url").And.Contain("[GridPages] public_url"));
            Assert.That(warning, Does.Not.Contain("grid.example").And.Not.Contain("127.0.0.1").And.Not.Contain("2001:db8").And.Not.Contain("9443").And.Not.Contain("/east").And.Not.Contain("/pages"),
                "neither value is quoted");
        }

        [TestCase("https://region.grid.example:9443", "https://grid.example")]
        [TestCase("https://a.b.grid.example/east", "https://grid.example:8009")]
        [TestCase("https://REGION.Grid.Example", "http://grid.example")]
        public void ARegionUnderTheHostOfThePagesIsWarnedAboutTooAndTheWarningQuotesNeitherValue(string region, string pages)
        {
            string warning = PublicUrlSetting.SameHostWarning(Source(region, pages));

            Assert.That(warning, Is.Not.Null, "a script's content on a sub-domain can read a cookie scoped to the pages' host (ADR 0051 decision 10.8)");
            Assert.That(warning, Does.Contain("[Network] public_url").And.Contain("[GridPages] public_url").And.Contain("sub-domain"));
            Assert.That(warning, Does.Not.Contain("grid.example").And.Not.Contain("9443").And.Not.Contain("/east"));
        }

        [TestCase("https://sim.example", "https://grid.example")]
        [TestCase("https://sim.example:9443", "https://grid.example:9443")]
        [TestCase("https://grid.example.org", "https://grid.example")]
        [TestCase("https://notgrid.example", "https://grid.example")]
        [TestCase("https://xgrid.example", "https://grid.example")]
        [TestCase("https://grid.example", "https://region.grid.example")]
        [TestCase(null, "https://grid.example")]
        [TestCase("https://sim.example", null)]
        [TestCase(null, null)]
        [TestCase("", "https://grid.example")]
        public void DifferentHostsOrAnUnsetKeyAreNotWarnedAbout(string region, string pages)
        {
            Assert.That(PublicUrlSetting.SameHostWarning(Source(region, pages)), Is.Null);
        }

        [Test]
        public void AValueThatIsNotAValidAddressIsItsOwnProblemAndNotThisWarning()
        {
            Assert.That(PublicUrlSetting.SameHostWarning(Source("https://grid.example/a//b", "https://grid.example")), Is.Null);
            Assert.That(PublicUrlSetting.SameHostWarning(Source("https://grid.example", "not a url")), Is.Null);
        }
    }
}
