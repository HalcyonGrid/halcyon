using System.Collections;
using System.Net;
using Halcyon.Configuration;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Avatar.Currency;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// What the SimulatorFeatures capability says that is a region's own (handoff brief 53 D1 and D2): the prim limits and the currency symbol.
    /// The module is shared by every region of a process, so each answer comes from the region the agent's capabilities were made for; the
    /// limits are per region (a region definition overrides the process setting), and the tests below ask the capability the way a viewer does,
    /// through the handler registered for each scene.
    /// </summary>
    [TestFixture]
    public class SimulatorFeaturesPerRegionTests
    {
        private static int s_nextPort = 40500;
        private Scene m_a;
        private Scene m_b;

        [TearDown]
        public void TearDown()
        {
            if (m_a != null)
                SceneHelper.TearDownScene(m_a);
            if (m_b != null)
                SceneHelper.TearDownScene(m_b);
        }

        private static ushort Port()
        {
            return (ushort)System.Threading.Interlocked.Increment(ref s_nextPort);
        }

        /// <summary>
        /// A region whose limits are as its definition made them. The scene reads them from the region definition and <c>[Startup]</c> when it is made, and the
        /// definition's <c>nonphysical_prim_max</c> and <c>physical_prim_max</c> are what every generated grid sets (256 and 10, <c>grid init</c>); the fields are
        /// what the resize paths enforce, so the tests set the fields (the definition's own reading is another matter, see the report of brief 53).
        /// </summary>
        private static Scene SceneWith(uint x, string name, float nonPhysicalMax, float physicalMax)
        {
            Scene scene = SceneHelper.CreateFullScene(Port(), x, 1000, UUID.Random(), name);
            scene.m_maxNonphys = nonPhysicalMax;
            scene.m_maxPhys = physicalMax;
            return scene;
        }

        /// <summary>The map a viewer in <paramref name="scene"/> reads: the module registers the capability for each agent through that scene's event.</summary>
        private static OSDMap AskAsAViewerIn(Scene scene)
        {
            Caps caps = new Caps(new BaseHttpServer(Port(), IPAddress.Loopback), "caps-" + UUID.Random(), UUID.Random(), scene.RegionInfo.RegionName);
            scene.EventManager.TriggerOnRegisterCaps(caps.AgentID, caps);

            RestHTTPHandler handler = (RestHTTPHandler)caps.CapsHandlers["SimulatorFeatures"].RequestHandler;
            Hashtable answer = handler.Handle("/CAPS/x", new Hashtable());

            Assert.That(answer["int_response_code"], Is.EqualTo(200));
            return (OSDMap)OSDParser.DeserializeLLSDXml((string)answer["str_response_string"]);
        }

        private static SimulatorFeaturesModule ModuleFor(string toml, params Scene[] scenes)
        {
            SimulatorFeaturesModule module = new SimulatorFeaturesModule();
            module.Initialize(TomlConfigSource.Parse(toml, "test"));
            foreach (Scene scene in scenes)
                module.AddRegion(scene);
            return module;
        }

        [Test]
        public void ARegionAnnouncesHalcyonsPrimLimitsAsItsDefinitionSetsThem()
        {
            m_a = SceneWith(1000, "Region A", 256, 10);
            ModuleFor("[Startup]\n", m_a);

            OSDMap extras = (OSDMap)AskAsAViewerIn(m_a)["OpenSimExtras"];

            Assert.That(extras["MinPrimScale"].AsReal(), Is.EqualTo(0.001).Within(1e-6), "SceneObjectPart.MIN_PART_SCALE");
            Assert.That(extras["MaxPrimScale"].AsReal(), Is.EqualTo(256));
            Assert.That(extras["MaxPhysPrimScale"].AsReal(), Is.EqualTo(10));
        }

        [Test]
        public void EachRegionOfOneProcessAnnouncesItsOwnLimitsAndNotTheLastRegionAdded()
        {
            // The module is shared; it used to keep the last scene added, so the capability of every region would have answered for one of them.
            m_a = SceneWith(1000, "Region A", 200, 10);
            m_b = SceneWith(1001, "Region B", 100, 5);
            ModuleFor("[Startup]\n", m_a, m_b);

            OSDMap fromA = (OSDMap)AskAsAViewerIn(m_a)["OpenSimExtras"];
            OSDMap fromB = (OSDMap)AskAsAViewerIn(m_b)["OpenSimExtras"];

            Assert.That(fromA["MaxPrimScale"].AsReal(), Is.EqualTo(200));
            Assert.That(fromA["MaxPhysPrimScale"].AsReal(), Is.EqualTo(10));
            Assert.That(fromB["MaxPrimScale"].AsReal(), Is.EqualTo(100));
            Assert.That(fromB["MaxPhysPrimScale"].AsReal(), Is.EqualTo(5));
        }

        [Test]
        public void TheLimitsAreReadWhenAskedSoARegionChangedAfterStartUpIsTold()
        {
            m_a = SceneWith(1000, "Region A", 256, 10);
            ModuleFor("[Startup]\n", m_a);

            m_a.m_maxPhys = 20;

            Assert.That(((OSDMap)AskAsAViewerIn(m_a)["OpenSimExtras"])["MaxPhysPrimScale"].AsReal(), Is.EqualTo(20));
        }

        [Test]
        public void TheLimitsAreNotInTheSharedMapThatCarriesNoRegion()
        {
            // GetFeatures() is the process-wide part (other modules add to it); the per-region keys are added to a copy at request time, never stored.
            m_a = SceneWith(1000, "Region A", 256, 10);
            SimulatorFeaturesModule module = ModuleFor("[Startup]\n", m_a);

            OSDMap extras = (OSDMap)module.GetFeatures()["OpenSimExtras"];

            foreach (string key in new[] { "MinPrimScale", "MaxPrimScale", "MaxPhysPrimScale", "currency" })
                Assert.That(extras.ContainsKey(key), Is.False, key);
            Assert.That(((OSDMap)AskAsAViewerIn(m_a)["OpenSimExtras"]).ContainsKey("MaxPrimScale"), Is.True);
            Assert.That(((OSDMap)module.GetFeatures()["OpenSimExtras"]).ContainsKey("MaxPrimScale"), Is.False, "asking changed nothing in the shared map");
        }

        [Test]
        public void TheCurrencyIsTheSymbolTheRegionsMoneyModuleSays()
        {
            m_a = SceneWith(1000, "Region A", 256, 10);
            ConfigSource economy = new ConfigSource();
            economy.AddConfig("Economy").Set("CurrencySymbol", "Elsewhere$");
            new AvatarCurrency().Initialize(m_a, economy);
            ModuleFor("[Startup]\n", m_a);

            Assert.That(((OSDMap)AskAsAViewerIn(m_a)["OpenSimExtras"])["currency"].AsString(), Is.EqualTo("Elsewhere$"), "the messages and the announcement cannot differ");
        }

        [Test]
        public void ARegionWithNoMoneyModuleOrSettingAnnouncesHalAndNeverOsDollar()
        {
            m_a = SceneWith(1000, "Region A", 256, 10);
            ModuleFor("[Startup]\n", m_a);
            Assert.That(((OSDMap)AskAsAViewerIn(m_a)["OpenSimExtras"])["currency"].AsString(), Is.EqualTo("hal$"), "no money module");

            m_b = SceneWith(1001, "Region B", 256, 10);
            new AvatarCurrency().Initialize(m_b, new ConfigSource());
            ModuleFor("[Startup]\n", m_b);
            Assert.That(((OSDMap)AskAsAViewerIn(m_b)["OpenSimExtras"])["currency"].AsString(), Is.EqualTo("hal$"), "a money module with no setting");
        }
    }
}
