using Halcyon.Configuration;
using Halcyon.Region.Framework.Scenes;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>The <c>[PbrMaterials]</c> section (handoff brief 17 stage d): the defaults of ADR 0042 point 5, the operator's values, and bounds on what an operator can type.</summary>
    [TestFixture]
    public class PbrMaterialSettingsTests
    {
        private static PbrMaterialSettings Read(string toml)
        {
            return PbrMaterialSettings.FromConfig(TomlConfigSource.Parse(toml, "test"));
        }

        [Test]
        public void TheDefaultsAreTheDecisionRecordsAndASourceWithNoSectionGivesThem()
        {
            foreach (PbrMaterialSettings settings in new[] { Read("[Startup]\n"), PbrMaterialSettings.FromConfig(null) })
            {
                Assert.That(settings.MaxUpdatesPerRequest, Is.EqualTo(255));
                Assert.That(settings.UpdatesPerAgentPerMinute, Is.EqualTo(2000));
                Assert.That(settings.UpdateIntervalMs, Is.EqualTo(250));
                Assert.That(settings.MaxMessagesPerViewerPerInterval, Is.EqualTo(32));
            }
        }

        [Test]
        public void TheOperatorsValuesAreRead()
        {
            PbrMaterialSettings settings = Read("[PbrMaterials]\nMaxUpdatesPerRequest = 100\nUpdatesPerAgentPerMinute = 500\nUpdateIntervalMs = 400\nMaxMessagesPerViewerPerInterval = 8\n");

            Assert.That(settings.MaxUpdatesPerRequest, Is.EqualTo(100));
            Assert.That(settings.UpdatesPerAgentPerMinute, Is.EqualTo(500));
            Assert.That(settings.UpdateIntervalMs, Is.EqualTo(400));
            Assert.That(settings.MaxMessagesPerViewerPerInterval, Is.EqualTo(8));
        }

        [Test]
        public void ValuesOutOfRangeAreHeldToIt()
        {
            PbrMaterialSettings low = Read("[PbrMaterials]\nMaxUpdatesPerRequest = 0\nUpdatesPerAgentPerMinute = -5\nUpdateIntervalMs = 1\nMaxMessagesPerViewerPerInterval = 0\n");
            Assert.That(low.MaxUpdatesPerRequest, Is.EqualTo(1));
            Assert.That(low.UpdatesPerAgentPerMinute, Is.EqualTo(1));
            Assert.That(low.UpdateIntervalMs, Is.EqualTo(10));
            Assert.That(low.MaxMessagesPerViewerPerInterval, Is.EqualTo(1));

            PbrMaterialSettings high = Read("[PbrMaterials]\nMaxUpdatesPerRequest = 100000\nUpdatesPerAgentPerMinute = 99999999\nUpdateIntervalMs = 99999\nMaxMessagesPerViewerPerInterval = 99999\n");
            Assert.That(high.MaxUpdatesPerRequest, Is.EqualTo(255), "the viewer never sends more than 255 in a request: a higher limit buys nothing and the body is bounded for it");
            Assert.That(high.UpdatesPerAgentPerMinute, Is.EqualTo(1000000));
            Assert.That(high.UpdateIntervalMs, Is.EqualTo(10000));
            Assert.That(high.MaxMessagesPerViewerPerInterval, Is.EqualTo(1000));
        }
    }
}
