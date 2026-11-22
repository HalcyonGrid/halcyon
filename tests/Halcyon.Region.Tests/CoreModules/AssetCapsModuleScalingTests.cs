using System;
using System.Linq;
using System.Threading;
using Halcyon.Configuration;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.Framework.Scenes;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// Running several Aperture instances behind a load balancer (ADR 0027, amendment of 2026-11-16, the owner): the three
    /// settings, what the region hands viewers, what it sends the instances, and that with none of the settings it does
    /// what it always did.
    /// </summary>
    [TestFixture]
    public class AssetCapsModuleScalingTests
    {
        private const string Local = "127.0.0.1:18000";
        private const string A = "10.0.0.1:8000";
        private const string B = "10.0.0.2:8000";

        private const string Required = "aperture_server_caps_token = \"" + FakeCluster.Token + "\"\n";

        private Scene m_scene;
        private FakeCluster m_cluster;
        private AssetCapsModule m_module;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateScene(9160, 1000, 1000);
            ((Halcyon.Framework.Servers.HttpServer.BaseHttpServer)m_scene.CommsManager.HttpServer).HostName = "127.0.0.1";
        }

        [TearDown]
        public void TearDown()
        {
            m_module?.Close();
            SceneHelper.TearDownScene(m_scene);
        }

        private static IConfigSource With(string startup)
        {
            return TomlConfigSource.Parse("[Startup]\n" + startup, "test");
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

        private AssetCapsModule Module(string startup, params string[] instances)
        {
            m_cluster = new FakeCluster(instances);
            m_module = new AssetCapsModule(FastTiming(), m_cluster);
            m_module.Initialize(With(startup));
            m_module.AddRegion(m_scene);
            return m_module;
        }

        private Caps Login(AssetCapsModule module)
        {
            Caps caps = new Caps(m_scene.CommsManager.HttpServer, "caps-path", UUID.Random(), "localhost");
            module.RegisterCaps(caps.AgentID, caps);
            return caps;
        }

        private static UUID CapabilityOf(Caps caps)
        {
            string url = caps.CapsHandlers["GetTexture"].ExternalHandlerURL;
            return UUID.Parse(url.Substring(url.LastIndexOf('/') + 1));
        }

        private void Idle()
        {
            Assert.That(m_module.Control.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True);
        }

        #region Defaults: nothing changes

        [Test]
        public void WithNoneOfTheNewSettingsTheRegionUsesItsOwnHostAndPort()
        {
            AssetCapsModule module = Module(Required + "aperture_server_port = 18000\n", Local);

            Caps caps = Login(module);
            UUID cap = CapabilityOf(caps);

            Assert.That(caps.CapsHandlers["GetTexture"].ExternalHandlerURL, Is.EqualTo("http://127.0.0.1:18000/CAPS/HTT/" + cap));
            Assert.That(caps.CapsHandlers["ViewerAsset"].ExternalHandlerURL, Is.EqualTo(caps.CapsHandlers["GetTexture"].ExternalHandlerURL));
            Assert.That(m_cluster[Local].Has(cap), Is.True);
            Assert.That(m_cluster[Local].Requests.Single(), Does.StartWith("ADDCAP " + cap.Guid), "ADDCAP without a bandwidth, as before");
        }

        [Test]
        public void TheDefaultPortIs8000AndTheDefaultResyncIsSixtySeconds()
        {
            string problem;
            ApertureRegionSettings settings = ApertureRegionSettings.Read(With(Required), out problem);

            Assert.That(problem, Is.Null);
            Assert.That(settings.Port, Is.EqualTo("8000"));
            Assert.That(settings.PublicBaseUrl, Is.Null);
            Assert.That(settings.ControlUrls, Is.Empty);
            Assert.That(settings.ResyncSeconds, Is.EqualTo(60));
        }

        [Test]
        public void TheLocalPortIsStillUsedWhenOnlyAPublicUrlIsSet()
        {
            AssetCapsModule module = Module(Required + "aperture_server_port = 18000\naperture_server_url = \"https://assets.example.com\"\n", Local);

            Caps caps = Login(module);
            UUID cap = CapabilityOf(caps);

            Assert.That(caps.CapsHandlers["GetTexture"].ExternalHandlerURL, Is.EqualTo("https://assets.example.com/CAPS/HTT/" + cap));
            Assert.That(m_cluster[Local].Has(cap), Is.True, "the control call still goes to the one on this host");
        }

        #endregion

        #region aperture_server_url

        [TestCase("http://lb.example.com:8000", "http://lb.example.com:8000")]
        [TestCase("http://lb.example.com:8000/", "http://lb.example.com:8000")]
        [TestCase("https://lb.example.com///", "https://lb.example.com")]
        [TestCase("  https://lb.example.com/assets/  ", "https://lb.example.com/assets")]
        public void ThePublicUrlHasNoTrailingSlashAndTheCapabilityPathIsAddedToIt(string setting, string expectedBase)
        {
            AssetCapsModule module = Module(Required + "aperture_server_port = 18000\naperture_server_url = \"" + setting + "\"\n", Local);

            Caps caps = Login(module);

            Assert.That(caps.CapsHandlers["GetTexture"].ExternalHandlerURL, Is.EqualTo(expectedBase + "/CAPS/HTT/" + CapabilityOf(caps)));
        }

        [TestCase("aperture_server_url = \"lb.example.com:8000\"", "aperture_server_url")]
        [TestCase("aperture_server_url = \"ftp://lb.example.com\"", "aperture_server_url")]
        [TestCase("aperture_server_url = \"/CAPS/HTT\"", "aperture_server_url")]
        [TestCase("aperture_server_url = \"http://\"", "aperture_server_url")]
        [TestCase("aperture_server_url = \"http://user:pw@lb.example.com\"", "aperture_server_url")]
        [TestCase("aperture_server_url = \"http://lb.example.com/?x=1\"", "aperture_server_url")]
        [TestCase("aperture_server_url = \"http://lb.example.com/#top\"", "aperture_server_url")]
        [TestCase("aperture_server_control_urls = \"10.0.0.1:8000\"", "aperture_server_control_urls")]
        [TestCase("aperture_server_control_urls = \"http://10.0.0.1:8000, gopher://x\"", "aperture_server_control_urls")]
        [TestCase("aperture_server_control_urls = [\"http://10.0.0.1:8000\", \"nonsense\"]", "aperture_server_control_urls")]
        [TestCase("aperture_server_resync_seconds = -1", "aperture_server_resync_seconds")]
        [TestCase("aperture_server_resync_seconds = \"soon\"", "aperture_server_resync_seconds")]
        [TestCase("aperture_server_resync_seconds = 1.5", "aperture_server_resync_seconds")]
        [TestCase("aperture_server_resync_seconds = 999999", "aperture_server_resync_seconds")]
        public void AnUnusableValueIsReportedByNameAndTheRegionDoesNotStart(string setting, string name)
        {
            IConfigSource source = With(Required + setting + "\n");

            string problem = AssetCapsModule.ApertureConfigurationProblem(source);
            Assert.That(problem, Does.Contain("[Startup] " + name));
            Assert.That(problem, Does.Not.Contain(FakeCluster.Token), "no secret in the message");

            AssetCapsModule module = new AssetCapsModule();
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => module.Initialize(source));
            Assert.That(e.Message, Does.Contain(name));
        }

        [TestCase("aperture_server_url = \"\"")]
        [TestCase("aperture_server_control_urls = \"\"")]
        [TestCase("aperture_server_control_urls = []")]
        [TestCase("aperture_server_url = \"http://lb:8000\"\naperture_server_control_urls = [\"http://a:8000\", \"http://b:8000\"]\naperture_server_resync_seconds = 0")]
        public void ValidSettingsAreNotAProblem(string setting)
        {
            Assert.That(AssetCapsModule.ApertureConfigurationProblem(With(Required + setting + "\n")), Is.Null);
        }

        [Test]
        public void TheControlUrlsAreReadAsAnArrayOrACommaListWithoutDuplicates()
        {
            string problem;
            ApertureRegionSettings array = ApertureRegionSettings.Read(With(Required + "aperture_server_control_urls = [\"http://a:8000/\", \"http://b:8000\"]\n"), out problem);
            Assert.That(problem, Is.Null);
            Assert.That(array.ControlUrls, Is.EqualTo(new[] { "http://a:8000", "http://b:8000" }));

            ApertureRegionSettings list = ApertureRegionSettings.Read(With(Required + "aperture_server_control_urls = \"http://a:8000, http://B:8000 ,http://b:8000,\"\n"), out problem);
            Assert.That(problem, Is.Null);
            Assert.That(list.ControlUrls, Is.EqualTo(new[] { "http://a:8000", "http://B:8000" }));
        }

        [Test]
        public void ResyncSecondsZeroIsOff()
        {
            string problem;
            Assert.That(ApertureRegionSettings.Read(With(Required + "aperture_server_resync_seconds = 0\n"), out problem).ResyncSeconds, Is.EqualTo(0));
            Assert.That(ApertureRegionSettings.Read(With(Required + "aperture_server_resync_seconds = 15\n"), out problem).ResyncSeconds, Is.EqualTo(15));
        }

        #endregion

        #region aperture_server_control_urls: the fan-out

        private const string TwoInstances =
            Required + "aperture_server_url = \"https://lb.example.com\"\naperture_server_control_urls = [\"http://10.0.0.1:8000\", \"http://10.0.0.2:8000\"]\naperture_server_resync_seconds = 0\n";

        [Test]
        public void TheRegistrationAndEveryVerbAfterItGoToEveryListedInstanceAndNotToTheLocalOne()
        {
            AssetCapsModule module = Module(TwoInstances + "aperture_server_port = 18000\n", A, B, Local);

            Caps caps = Login(module);
            UUID cap = CapabilityOf(caps);
            Assert.That(caps.CapsHandlers["GetTexture"].ExternalHandlerURL, Is.EqualTo("https://lb.example.com/CAPS/HTT/" + cap));

            caps.SetMaxBandwidth(250000);
            caps.PauseTraffic();
            Idle();
            foreach (string authority in new[] { A, B })
            {
                Assert.That(m_cluster[authority].Has(cap), Is.True, authority);
                Assert.That(m_cluster[authority].Get(cap).Limit, Is.EqualTo(250000), authority);
                Assert.That(m_cluster[authority].Get(cap).Paused, Is.True, authority);
            }

            caps.ResumeTraffic();
            Idle();
            Assert.That(m_cluster[A].Get(cap).Paused, Is.False);
            Assert.That(m_cluster[B].Get(cap).Paused, Is.False);

            module.DeregisterCaps(caps.AgentID, caps);
            Idle();
            Assert.That(m_cluster[A].Has(cap), Is.False);
            Assert.That(m_cluster[B].Has(cap), Is.False);
            Assert.That(m_cluster[Local].Requests, Is.Empty, "the local instance is not listed, so it is not asked");
        }

        [Test]
        public void ADeregistrationSendsOneRemcapAndAnUnrelatedCapsSendsNone()
        {
            AssetCapsModule module = Module(TwoInstances, A, B);
            Caps caps = Login(module);

            module.DeregisterCaps(caps.AgentID, caps);
            module.DeregisterCaps(caps.AgentID, caps);
            Idle();

            Assert.That(m_cluster[A].Verbs("REMCAP").Length, Is.EqualTo(1));

            Caps never = new Caps(m_scene.CommsManager.HttpServer, "other", UUID.Random(), "localhost");
            module.DeregisterCaps(never.AgentID, never);
            Idle();
            Assert.That(m_cluster[A].Verbs("REMCAP").Length, Is.EqualTo(1));
        }

        [Test]
        public void ACapabilityIsStillOfferedWhenOneInstanceDoesNotAnswer()
        {
            AssetCapsModule module = Module(TwoInstances, A, B);
            m_cluster[B].Up = false;

            Caps caps = Login(module);

            Assert.That(caps.CapsHandlers.ContainsCap("GetTexture"), Is.True);
            Assert.That(caps.CapsHandlers.ContainsCap("ViewerAsset"), Is.True);
            Assert.That(m_cluster[A].Has(CapabilityOf(caps)), Is.True);
        }

        [Test]
        public void WhenNoInstanceAnswersTheAgentIsRefusedAndNoCapabilityIsRegistered()
        {
            AssetCapsModule module = Module(TwoInstances, A, B);
            m_cluster[A].Up = false;
            m_cluster[B].Up = false;

            Caps caps = null;
            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Error))
            {
                Assert.DoesNotThrow(() => caps = Login(module));
                Assert.That(log.Messages.Any(m => m.Contains("[APERTURE]")), Is.True, "an error is logged");
            }

            Assert.That(caps.RefusalReason, Is.EqualTo(AssetCapsModule.ApertureUnavailableReason));
            Assert.That(caps.CapsHandlers.ContainsCap("GetTexture"), Is.False);
            Assert.That(caps.CapsHandlers.ContainsCap("ViewerAsset"), Is.False);
            Assert.That(caps.CapsHandlers.ContainsCap("GetMesh"), Is.False);
            Assert.That(caps.CapsHandlers.ContainsCap("UploadBakedTexture"), Is.False, "nothing is registered for a refused agent");
            Assert.That(m_cluster[A].Attempts, Is.GreaterThan(1), "the existing retry budget is used, once");
            Assert.DoesNotThrow(() => module.DeregisterCaps(caps.AgentID, caps));
        }

        #endregion

        #region aperture_server_resync_seconds

        [Test]
        public void TheRegionResyncsOnItsOwnAtTheConfiguredInterval()
        {
            AssetCapsModule module = Module(Required + "aperture_server_url = \"https://lb.example.com\"\n" +
                "aperture_server_control_urls = [\"http://10.0.0.1:8000\", \"http://10.0.0.2:8000\"]\naperture_server_resync_seconds = 1\n", A, B);
            module.RegionLoaded(m_scene);

            Caps caps = Login(module);
            UUID cap = CapabilityOf(caps);
            caps.SetMaxBandwidth(90000);
            Idle();

            m_cluster[B].Restart();   // the instance is restarted: it has lost the capability

            Assert.That(SpinWait.SpinUntil(() => m_cluster[B].Has(cap) && m_cluster[B].Get(cap).Limit == 90000, TimeSpan.FromSeconds(10)), Is.True,
                "the re-sync did not bring the restarted instance back");
        }

        [Test]
        public void ResyncOffMeansARestartedInstanceStaysEmpty()
        {
            AssetCapsModule module = Module(TwoInstances, A, B);   // resync 0
            module.RegionLoaded(m_scene);
            Caps caps = Login(module);
            UUID cap = CapabilityOf(caps);

            m_cluster[B].Restart();
            Thread.Sleep(1500);

            Assert.That(m_cluster[B].Has(cap), Is.False);
        }

        [Test]
        public void ARemovedAvatarIsNotResurrectedByTheModulesResync()
        {
            AssetCapsModule module = Module(TwoInstances, A, B);
            Caps caps = Login(module);
            UUID cap = CapabilityOf(caps);

            module.DeregisterCaps(caps.AgentID, caps);
            Idle();
            m_cluster[B].Restart();
            module.Control.ResyncAsync().GetAwaiter().GetResult();

            Assert.That(m_cluster[A].Has(cap), Is.False);
            Assert.That(m_cluster[B].Has(cap), Is.False);
        }

        #endregion
    }
}
