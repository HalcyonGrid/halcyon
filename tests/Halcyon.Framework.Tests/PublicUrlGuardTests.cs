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

        /// <summary>Lines of each file (by name) that match <paramref name="pattern"/>, not counting comment lines: a new use inside an allowed file changes its count.</summary>
        private static Dictionary<string, int> LinesMatching(string pattern)
        {
            Regex regex = new Regex(pattern, RegexOptions.CultureInvariant);
            return Sources()
                .Select(f => (File: Path.GetFileName(f), Count: File.ReadAllLines(f).Count(l => !l.TrimStart().StartsWith("//") && !l.TrimStart().StartsWith("///") && !l.TrimStart().StartsWith("*") && regex.IsMatch(l))))
                .Where(x => x.Count > 0)
                .GroupBy(x => x.File)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Count));
        }

        [Test]
        public void TheTwoFilesThatMayReadTheListenersOwnAddressDoSoOnTheExpectedLinesOnly()
        {
            // UrlModule: llRequestURL builds its URL from it and URLFromURI looks that URL up (two lines). RegionApplicationBase: one log line.
            // A third line in either is a new reader of the plain address, which is a viewer-facing mistake unless it is server to server.
            Assert.That(LinesMatching(@"\.ServerURI\b(?!\s*\()"), Is.EquivalentTo(new Dictionary<string, int> { { "UrlModule.cs", 2 }, { "RegionApplicationBase.cs", 1 } }));
        }

        /// <summary>
        /// <c>RegionProfileData.httpServerURI</c> is the region's private-network address (<c>http://host:port/</c>); <c>ViewerHttpServerURI</c> is what a viewer is handed (the region's public address
        /// when it registered one). A reader of the first that hands the result to a viewer, or a reader of the second that calls another process, is the mistake ADR 0030 point 3 names.
        /// </summary>
        [Test]
        public void TheRegionProfilesPrivateAddressIsReadOnlyWhereOneProcessCallsAnotherAndItsViewerAddressOnlyForTheLoginSeed()
        {
            // Server to server: the user server's calls to a region (the one place that sends logoff_user, its two log lines, the expect-user and the like, lines of UserLoginService), the grid server's contact check, the messaging server's presence call.
            Assert.That(LinesMatching(@"\.httpServerURI\b"), Is.EquivalentTo(new Dictionary<string, int>
            {
                { "UserLoginService.cs", 5 }, { "GridXmlRpcModule.cs", 1 }, { "PresenceInformer.cs", 2 },
            }), "a new reader of httpServerURI must be a call from one Halcyon process to another and is added here with the reason; what a viewer is handed is ViewerHttpServerURI");

            // The one thing a viewer is handed from a region profile: the seed capability in the login response.
            Assert.That(LinesMatching(@"\.ViewerHttpServerURI\b"), Is.EquivalentTo(new Dictionary<string, int> { { "UserLoginService.cs", 1 } }),
                "a viewer-facing site that reads a RegionProfileData reads ViewerHttpServerURI; a new one is added here with the reason");
        }

        [Test]
        public void AnAddressBuiltFromAHostAndPortIsOnlyWhereTheAuditFoundIt()
        {
            // "http://" + host + ":" + port outside this list is a new URL built by hand: if a viewer can be handed it, it must come from PublicServerURI or
            // PublicHTTPServerURI; if it is a call to another process it is added here with the reason. Every entry is server to server, a definition of the
            // listener's or the region's own address (BaseHttpServer: its two address properties and the prefix it binds, "+" or the address it was given; RegionProfileData: its httpServerURI, and the legacy form a stored serverURI is compared with, which is never handed out), or (LSLSystemAPI) the XML-RPC channel a script opens, which the script's author chose.
            Dictionary<string, int> expected = new Dictionary<string, int>
            {
                { "RegionClient.cs", 11 }, { "RegionProfileData.cs", 2 }, { "HGNetworkServersInfo.cs", 1 }, { "Util.cs", 1 }, { "RegionInfo.cs", 1 },
                { "BaseHttpServer.cs", 3 }, { "GridClient.cs", 1 }, { "InterMessageUserServerModule.cs", 4 }, { "OGS1GridServices.cs", 1 },
                { "FriendsModule.cs", 2 }, { "MessageTransferModule.cs", 1 }, { "WorldMapModule.cs", 1 }, { "LSLSystemAPI.cs", 1 },
            };

            Assert.That(LinesMatching(@"""https?://""\s*\+|\$""https?://"), Is.EquivalentTo(expected));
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
                "Scene.cs",   // the release address, resolved by the receiving region (handoff brief 64 stage b)
                "ChatRelay.cs",   // a region's chat sent to a neighbour in another process (handoff brief 110)
                "AccessCopyService.cs",   // a region's access snapshot pushed to, and checked with, a neighbour in another process (brief 63d-c stage C3)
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
