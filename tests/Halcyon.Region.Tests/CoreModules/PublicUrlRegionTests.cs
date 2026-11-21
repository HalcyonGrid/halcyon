using System;
using System.IO;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// <c>[Network] public_url</c> in the region (ADR 0030, handoff brief 31): the URLs a viewer is handed for Aperture and for uploads, the
    /// start-up warnings when the schemes of the public addresses disagree, and that with nothing set every URL is what it was.
    /// </summary>
    [TestFixture]
    public class PublicUrlRegionTests
    {
        private const string Local = "127.0.0.1:18000";

        private const string Required = "aperture_server_caps_token = \"" + FakeCluster.Token + "\"\naperture_server_port = 18000\n";

        private Scene m_scene;
        private FakeCluster m_cluster;
        private AssetCapsModule m_module;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateScene(0, 1000, 1000);
            BaseHttpServer server = (BaseHttpServer)m_scene.CommsManager.HttpServer;
            server.HostName = "127.0.0.1";
        }

        [TearDown]
        public void TearDown()
        {
            m_module?.Close();
            SceneHelper.TearDownScene(m_scene);
        }

        private static IConfigSource Config(string network, string startup)
        {
            return TomlConfigSource.Parse("[Network]\n" + network + "\n[Startup]\n" + startup, "test");
        }

        private static ApertureTiming FastTiming()
        {
            return new ApertureTiming
            {
                CallTimeout = TimeSpan.FromMilliseconds(500),
                RegisterAttemptTimeout = TimeSpan.FromMilliseconds(150),
                RegisterBudget = TimeSpan.FromMilliseconds(700),
                RegisterRetryDelay = TimeSpan.FromMilliseconds(40),
                InstanceBackoff = TimeSpan.FromMilliseconds(100),
            };
        }

        private AssetCapsModule Module(string network, string startup)
        {
            m_cluster = new FakeCluster(Local);
            m_module = new AssetCapsModule(FastTiming(), m_cluster);
            m_module.Initialize(Config(network, startup));
            m_module.AddRegion(m_scene);
            return m_module;
        }

        private Caps Login(AssetCapsModule module)
        {
            Caps caps = new Caps(m_scene.CommsManager.HttpServer, "caps-path", UUID.Random(), "localhost");
            module.RegisterCaps(caps.AgentID, caps);
            return caps;
        }

        /// <summary>What the baked-texture capability answers: the viewer then uploads to the URL in it.</summary>
        private static string UploaderUrl(Caps caps)
        {
            RestStreamHandler handler = (RestStreamHandler)caps.CapsHandlers["UploadBakedTexture"].RequestHandler;
            string reply = handler.Method(String.Empty, "/CAPS/caps-path0010/", String.Empty, null, null);
            Assert.That(reply, Is.Not.Null, "the capability answered");
            int start = reply.IndexOf("<key>uploader</key><string>", StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0), reply);
            start += "<key>uploader</key><string>".Length;
            return reply.Substring(start, reply.IndexOf("</string>", start, StringComparison.Ordinal) - start);
        }

        #region Uploads and Aperture follow the public address

        [Test]
        public void WithNoPublicUrlTheUploadAndTheApertureUrlsAreTodays()
        {
            AssetCapsModule module = Module(String.Empty, Required);
            Caps caps = Login(module);

            Assert.That(UploaderUrl(caps), Does.StartWith("http://127.0.0.1:" + ((BaseHttpServer)m_scene.CommsManager.HttpServer).Port + "/CAPS/UL/"));
            Assert.That(caps.CapsHandlers["GetTexture"].ExternalHandlerURL, Does.StartWith("http://127.0.0.1:18000/CAPS/HTT/"));
        }

        [Test]
        public void WithAPublicUrlTheUploadUrlStartsWithItAndApertureKeepsItsOwnAddressUntilItHasOne()
        {
            ((BaseHttpServer)m_scene.CommsManager.HttpServer).PublicUrl = "https://sim.example:9443";
            AssetCapsModule module = Module("public_url = \"https://sim.example:9443\"", Required);
            Caps caps = Login(module);

            Assert.That(UploaderUrl(caps), Does.StartWith("https://sim.example:9443/CAPS/UL/"));
            Assert.That(caps.CapsHandlers["GetTexture"].ExternalHandlerURL, Does.StartWith("http://127.0.0.1:18000/CAPS/HTT/"),
                "aperture_server_url is the Aperture key; the region's address is not guessed into it");
        }

        [Test]
        public void UnderAPrefixTheUploadUrlCarriesItInFrontOfThePathTheListenerServes()
        {
            ((BaseHttpServer)m_scene.CommsManager.HttpServer).PublicUrl = "https://sim.example/east";
            AssetCapsModule module = Module("public_url = \"https://sim.example/east\"", Required);
            Caps caps = Login(module);

            string url = UploaderUrl(caps);
            Assert.That(url, Does.StartWith("https://sim.example/east/CAPS/UL/"));
            // The proxy strips the prefix: what reaches the listener is the path, which is what the handler was registered under.
            string path = new Uri(url).AbsolutePath.Substring("/east".Length);
            Assert.That(((BaseHttpServer)m_scene.CommsManager.HttpServer).GetStreamHandlerKeys(), Does.Contain("POST:" + path));
        }

        [Test]
        public void ApertureServerUrlIsWhatViewersAreHandedForTexturesAndMeshesWhateverPublicUrlSays()
        {
            ((BaseHttpServer)m_scene.CommsManager.HttpServer).PublicUrl = "https://sim.example:9443";
            AssetCapsModule module = Module("public_url = \"https://sim.example:9443\"", Required + "aperture_server_url = \"https://assets.example:9444\"\n");
            Caps caps = Login(module);

            string texture = caps.CapsHandlers["GetTexture"].ExternalHandlerURL;
            Assert.That(texture, Does.StartWith("https://assets.example:9444/CAPS/HTT/"));
            Assert.That(caps.CapsHandlers["ViewerAsset"].ExternalHandlerURL, Is.EqualTo(texture));
            Assert.That(m_cluster[Local].Requests.Single(), Does.StartWith("ADDCAP "), "the control call still goes to the Aperture on this host, over http");
        }

        #endregion

        #region A public_url and an Aperture address that disagree in scheme are a start-up warning

        private static string[] Warnings(string network, string startup)
        {
            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
            {
                AssetCapsModule module = new AssetCapsModule();
                module.Initialize(Config(network, startup));
                module.Close();
                return log.Messages.Where(m => m.Contains("public_url")).ToArray();
            }
        }

        [Test]
        public void AnHttpsRegionAddressWithNoApertureAddressIsWarnedAboutNamingBothKeys()
        {
            string[] warnings = Warnings("public_url = \"https://sim.example:9443\"", Required);

            Assert.That(warnings, Has.Length.EqualTo(1), String.Join("\n", warnings));
            Assert.That(warnings[0], Does.Contain("[Network] public_url").And.Contain("aperture_server_url"));
            Assert.That(warnings[0], Does.Not.Contain(FakeCluster.Token));
        }

        [Test]
        public void AnHttpsRegionAddressWithAnHttpApertureAddressIsWarnedAbout()
        {
            string[] warnings = Warnings("public_url = \"https://sim.example:9443\"", Required + "aperture_server_url = \"http://assets.example:8000\"\n");

            Assert.That(warnings, Has.Length.EqualTo(1));
            Assert.That(warnings[0], Does.Contain("aperture_server_url"));
        }

        [Test]
        public void AnHttpRegionAddressWithAnHttpsApertureAddressIsWarnedAbout()
        {
            string[] warnings = Warnings("public_url = \"http://sim.example:9000\"", Required + "aperture_server_url = \"https://assets.example\"\n");

            Assert.That(warnings, Has.Length.EqualTo(1));
        }

        [TestCase("public_url = \"https://sim.example:9443\"", "aperture_server_url = \"https://assets.example\"\n")]
        [TestCase("public_url = \"http://sim.example:9000\"", "aperture_server_url = \"http://assets.example:8000\"\n")]
        [TestCase("public_url = \"http://sim.example:9000\"", "")]
        [TestCase("", "")]
        [TestCase("", "aperture_server_url = \"https://assets.example\"\n")]
        public void AgreeingSchemesOrNoRegionAddressAreNotWarnedAbout(string network, string aperture)
        {
            Assert.That(Warnings(network, Required + aperture), Is.Empty);
        }

        [Test]
        public void AnInventoryServiceAddressThatDisagreesWithAnHttpsRegionAddressIsWarnedAbout()
        {
            string inventory = "[InventoryService]\npublic_url = \"http://inventory.example:8004\"\ncontrol_url = \"http://127.0.0.1:8005\"\ntoken = \"x\"\n";
            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
            {
                new InventoryServiceModule().Initialize(TomlConfigSource.Parse("[Network]\npublic_url = \"https://sim.example:9443\"\n" + inventory, "test"));
                string[] warnings = log.Messages.Where(m => m.Contains("public_url")).ToArray();

                Assert.That(warnings, Has.Length.EqualTo(1), String.Join("\n", warnings));
                Assert.That(warnings[0], Does.Contain("[InventoryService] public_url"));
            }

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
            {
                new InventoryServiceModule().Initialize(TomlConfigSource.Parse("[Network]\npublic_url = \"https://sim.example:9443\"\n" + inventory.Replace("http://inventory", "https://inventory"), "test"));
                Assert.That(log.Messages.Where(m => m.Contains("public_url")), Is.Empty);
            }
        }

        #endregion
    }
}
