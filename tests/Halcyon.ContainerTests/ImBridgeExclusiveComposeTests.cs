using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using static Halcyon.ContainerTests.Processes;

namespace Halcyon.ContainerTests
{
    /// <summary>
    /// The instant-message bridge and the built-in offline message service are exclusive on a grid (ADR messaging/0001 amendment 5). This asks Compose what the combined project is
    /// (<c>docker compose config</c>: no images, no containers, nothing started): with the phone overlay there is no <c>offlinemessages</c> service, the bridge has no upstream to it, and
    /// the regions' offline URL is the bridge's with the service's address empty. Without the overlay the service is there and the regions use it. Needs Docker with Compose v2 only.
    /// </summary>
    [TestFixture]
    public class ImBridgeExclusiveComposeTests
    {
        private static JsonElement Config(params string[] files)
        {
            string directory = Path.Combine(RepositoryRoot(), "deploy", "compose");
            string[] arguments = files.SelectMany(f => new[] { "-f", Path.Combine(directory, f) }).Concat(new[] { "config", "--format", "json" }).ToArray();
            ProcessResult result = Run(TimeSpan.FromMinutes(2), "docker", new[] { "compose" }.Concat(arguments).ToArray());
            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            return JsonDocument.Parse(result.Output).RootElement.GetProperty("services");
        }

        private static string Environment(JsonElement services, string service, string name)
        {
            return services.GetProperty(service).GetProperty("environment").TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
        }

        [Test]
        public void WithThePhoneOverlayThereIsNoBuiltInOfflineServiceAndTheRegionsUseTheBridge()
        {
            JsonElement services = Config("compose.yaml", "compose.phone.yaml");

            Assert.That(services.EnumerateObject().Select(p => p.Name), Does.Not.Contain("offlinemessages").And.Contain("imbridge"));
            Assert.That(services.GetProperty("imbridge").TryGetProperty("depends_on", out JsonElement depends) ? depends.EnumerateObject().Select(p => p.Name) : new string[0], Does.Not.Contain("offlinemessages"));
            string imbridge = services.GetProperty("imbridge").GetProperty("environment").ToString();
            Assert.That(imbridge, Does.Not.Contain("OFFLINE_UPSTREAM_URL").And.Not.Contain("OFFLINE_UPSTREAM_TOKEN").And.Not.Contain(":8008"));

            foreach (string region in services.EnumerateObject().Select(p => p.Name).Where(n => n.StartsWith("region-", StringComparison.Ordinal)))
            {
                Assert.That(Environment(services, region, "HALCYON__MESSAGING__OFFLINEMESSAGESERVICE"), Is.Empty, region + " leaves the built-in service's address empty");
                Assert.That(Environment(services, region, "HALCYON__MESSAGING__OFFLINEMESSAGETOKEN"), Is.Empty, region + " holds no token for a service that is not there");
                Assert.That(Environment(services, region, "HALCYON__MESSAGING__OFFLINEMESSAGEURL"), Does.StartWith("http://127.0.0.1:8011/offline-hook/"), region + " sends its offline IMs to the bridge");
            }
        }

        [Test]
        public void WithoutThePhoneOverlayTheBuiltInServiceIsThereAndTheRegionsUseIt()
        {
            JsonElement services = Config("compose.yaml");

            Assert.That(services.EnumerateObject().Select(p => p.Name), Does.Contain("offlinemessages").And.Not.Contain("imbridge"));
            foreach (string region in services.EnumerateObject().Select(p => p.Name).Where(n => n.StartsWith("region-", StringComparison.Ordinal)))
            {
                Assert.That(Environment(services, region, "HALCYON__MESSAGING__OFFLINEMESSAGESERVICE"), Is.EqualTo("http://127.0.0.1:8008"));
                Assert.That(Environment(services, region, "HALCYON__MESSAGING__OFFLINEMESSAGEURL"), Is.Null);
            }
        }
    }
}
