using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Avatar.Profiles;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The profile capability answers a PUT at its own URL; when the agent's capabilities are removed (logout) the PUT must go with the GET, or a holder of the old URL could still change that agent's
    /// profile (review of brief 20 session A, item 2). The route lookup is what the server answers 404 from.
    /// </summary>
    [TestFixture]
    public class AgentProfileCapsRemovalTests
    {
        private Scene m_scene;
        private BaseHttpServer m_server;
        private AgentProfileModule m_module;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9364, 1000, 1000);
            m_server = (BaseHttpServer)m_scene.CommsManager.HttpServer;
            m_server.HostName = "127.0.0.1";

            m_module = new AgentProfileModule();
            // The store only builds a connection factory: nothing here reads or writes a row.
            m_module.Initialize(TomlConfigSource.Parse("[Startup]\ncore_connection_string = \"Server=127.0.0.1;Database=none;Uid=none;Pwd=none\"\n", "test"));
            m_module.AddRegion(m_scene);
            m_module.RegionLoaded(m_scene);
        }

        [TearDown]
        public void TearDown()
        {
            m_module.RemoveRegion(m_scene);
            SceneHelper.TearDownScene(m_scene);
        }

        [Test]
        public void AfterTheAgentsCapabilitiesAreRemovedThePutAtTheOldUrlIsNotFound()
        {
            Caps caps = new Caps(m_server, "profilecaps" + System.Guid.NewGuid().ToString("N"), UUID.Random(), "localhost");
            m_scene.EventManager.TriggerOnRegisterCaps(caps.AgentID, caps);

            RestStreamHandler get = (RestStreamHandler)caps.CapsHandlers["AgentProfile"].RequestHandler;
            Assert.That(m_server.TryFindStreamHandler("GET", get.Path, out _), Is.True);
            Assert.That(m_server.TryFindStreamHandler("PUT", get.Path, out _), Is.True, "the PUT shares the URL while the agent is here");

            caps.DeregisterHandlers();

            Assert.That(m_server.TryFindStreamHandler("PUT", get.Path, out _), Is.False, "the PUT answers 404 once the capabilities are gone");
            Assert.That(m_server.TryFindStreamHandler("GET", get.Path, out _), Is.False);
        }
    }
}
