using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Simulator.Tests.Metrics;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The audit of handoff brief 31 stage 1, kept as tests (ADR 0030): which code hands a <b>viewer</b> an address (it goes through the public address) and which code
    /// calls <b>another Halcyon process</b> (it stays on <c>http://ExternalHostName:HttpPort</c>). A new site that reads the wrong one fails here, in the file that read it.
    /// </summary>
    [TestFixture]
    public class PublicUrlGuardTests
    {
        private static IEnumerable<string> Sources()
        {
            string root = Path.Combine(MetricsCatalog.RepositoryRoot(), "src");
            return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "Halcyon.Phlox" + Path.DirectorySeparatorChar));
        }

        private static string[] FilesMatching(string pattern)
        {
            Regex regex = new Regex(pattern, RegexOptions.CultureInvariant);
            return Sources().Where(f => regex.IsMatch(File.ReadAllText(f))).Select(Path.GetFileName).OrderBy(n => n).ToArray();
        }

        [Test]
        public void OnlyTheListenerAndLlRequestUrlReadTheListenersOwnAddress()
        {
            // BaseHttpServer.ServerURI is the process's own http://host:port. A capability, an upload or a seed is built from PublicServerURI; llRequestURL (decision 6)
            // is the one caller that keeps the plain address on purpose, because scripts and the services they talk to depend on it.
            string[] files = FilesMatching(@"\.ServerURI\b(?!\s*\()");

            // RegionApplicationBase only logs the listener's own address next to the public one at start-up.
            Assert.That(files, Is.EquivalentTo(new[] { "RegionApplicationBase.cs", "UrlModule.cs" }),
                "a viewer-facing site reads PublicServerURI (ADR 0030); a new reader of ServerURI must be a server-to-server call and is added here with the reason");
        }

        [Test]
        public void TheServerToServerSitesAreTheOnesTheAuditFound()
        {
            // RegionInfo.InsecurePublicHTTPServerURI is where one process calls another: the region client, a neighbour's agent and region calls, the callback URI a destination
            // region posts back to. None of them hands a viewer anything. The seed capability of a teleport or a crossing is SeedCapabilityUrl instead.
            string[] files = FilesMatching(@"InsecurePublicHTTPServerURI");

            Assert.That(files, Is.EquivalentTo(new[]
            {
                "AvatarRemotePresences.cs", "AvatarRemoteCommandModule.cs", "RegionClient.cs", "RegionInfo.cs", "SendAvatarState.cs", "SurroundingRegionManager.cs",
            }), "a new reader of InsecurePublicHTTPServerURI must be a call from one Halcyon process to another; a viewer's address is PublicHTTPServerURI");
        }

        [Test]
        public void TheSeedCapabilityOfARegionIsBuiltInOnePlace()
        {
            // The 3-argument overload built "http://host:port" for a caller that no longer exists; the one string overload is handed a viewer-facing address.
            string[] files = FilesMatching(@"GetFullCapsSeedURL\(");

            Assert.That(files, Is.EquivalentTo(new[] { "CapsUtil.cs", "RegionInfo.cs", "UserLoginService.cs" }));
            Assert.That(File.ReadAllText(Path.Combine(MetricsCatalog.RepositoryRoot(), "src", "Halcyon.Framework", "CapsUtil.cs")), Does.Not.Contain("uint port, string capsObjectPath"));
        }

        [Test]
        public void NothingCallsWhatIsRemoved()
        {
            // The secure listener, its certificate and its settings (ADR 0030 point 5): the spike showed they could not work on Linux and failed without a word.
            string[] gone = { "SetSecureParams", "GetCertificateFromStore", "HttpUsesSSL", "HttpSSLCN", "HttpSSLCert", "HttpSSLPassword", "httpSSLPort", "SslProtocols", "SSLCaps" };
            foreach (string name in gone)
                Assert.That(FilesMatching(@"\b" + name + @"\b"), Is.Empty, name + " is removed with http_listener_ssl");
        }
    }
}
