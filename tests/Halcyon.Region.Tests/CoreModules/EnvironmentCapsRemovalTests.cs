using Halcyon.Configuration;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The legacy <c>EnvironmentSettings</c> capability answers a GET and a POST at one URL; both are removed with the agent's capabilities, and neither replaces the other while the agent is here (the
    /// module registered the same capability name twice, and the first verb stayed behind only because replacing a handler removed the wrong verb).
    /// </summary>
    [TestFixture]
    public class EnvironmentCapsRemovalTests
    {
        private Scene m_scene;
        private BaseHttpServer m_server;
        private EnvironmentModule m_module;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9367, 1000, 1000);
            m_server = (BaseHttpServer)m_scene.CommsManager.HttpServer;
            m_server.HostName = "127.0.0.1";
            m_module = new EnvironmentModule();
            m_module.Initialize(new ConfigSource());
            m_module.AddRegion(m_scene);
            m_module.RegionLoaded(m_scene);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [Test]
        public void TheGetAndThePostShareTheUrlAndBothGoWhenTheAgentsCapabilitiesDo()
        {
            Caps caps = new Caps(m_server, "envcaps" + System.Guid.NewGuid().ToString("N"), UUID.Random(), "localhost");
            m_scene.EventManager.TriggerOnRegisterCaps(caps.AgentID, caps);

            string path = caps.CapsHandlers["EnvironmentSettings"].RequestHandler.Path;
            Assert.That(m_server.TryFindStreamHandler("GET", path, out _), Is.True, "the GET answers: a legacy viewer asks for the region's environment with it");
            Assert.That(m_server.TryFindStreamHandler("POST", path, out _), Is.True, "and the POST at the same URL saves one");

            caps.DeregisterHandlers();

            Assert.That(m_server.TryFindStreamHandler("GET", path, out _), Is.False);
            Assert.That(m_server.TryFindStreamHandler("POST", path, out _), Is.False);
        }
    }
}
