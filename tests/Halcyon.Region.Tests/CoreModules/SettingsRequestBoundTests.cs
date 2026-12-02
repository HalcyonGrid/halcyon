using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The bound on what a settings or environment capability reads (handoff brief 16 review): each handler a resident posts a document to carries a <c>MaxRequestBytes</c>, asserted on the
    /// handler object after the capabilities are registered, so removing an initialiser fails here and not in front of a hostile client.
    /// </summary>
    [TestFixture]
    public class SettingsRequestBoundTests
    {
        private Scene m_scene;
        private BaseHttpServer m_server;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9363, 1000, 1000);
            m_server = (BaseHttpServer)m_scene.CommsManager.HttpServer;
            m_server.HostName = "127.0.0.1";
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private Caps NewAgent()
        {
            return new Caps(m_server, "agentcaps" + System.Guid.NewGuid().ToString("N"), UUID.Random(), "localhost");
        }

        [Test]
        public void TheSettingsCapabilitiesBoundTheirAskToASmallMap()
        {
            Caps caps = NewAgent();
            SettingsCapsModule.RegisterCaps(m_scene, caps.AgentID, caps);

            foreach (string name in new[] { "UpdateSettingsAgentInventory", "UpdateSettingsTaskInventory" })
            {
                RestStreamHandler handler = (RestStreamHandler)caps.CapsHandlers[name].RequestHandler;
                Assert.That(handler.MaxRequestBytes, Is.EqualTo(16 * 1024), name + ": the ask is a map of two ids");
            }
        }

        [Test]
        public void TheExtEnvironmentHandlersOfAllThreeVerbsAreBoundedToTheSettingsRequestSize()
        {
            Caps caps = NewAgent();
            EnvironmentState state = new EnvironmentState(UUID.Random(), new Halcyon.Data.Null.NullDataStore(), id => null);
            ExtEnvironmentModule.RegisterCaps(m_scene, state, new ExtEnvironmentModule(), caps.AgentID, caps);

            RestStreamHandler get = (RestStreamHandler)caps.CapsHandlers["ExtEnvironment"].RequestHandler;
            Assert.That(get.HttpMethod, Is.EqualTo("GET"));
            Assert.That(get.MaxRequestBytes, Is.EqualTo(SettingsAsset.MaxRequestBytes));
            foreach (string verb in new[] { "PUT", "DELETE" })
            {
                Assert.That(m_server.TryFindStreamHandler(verb, get.Path, out IRequestHandler found), Is.True, verb + " shares the capability's URL");
                Assert.That(((RestStreamHandler)found).MaxRequestBytes, Is.EqualTo(SettingsAsset.MaxRequestBytes), verb);
            }
        }

        [Test]
        public void AfterTheAgentsCapabilitiesAreRemovedNoVerbOfExtEnvironmentIsFound()
        {
            Caps caps = NewAgent();
            EnvironmentState state = new EnvironmentState(UUID.Random(), new Halcyon.Data.Null.NullDataStore(), id => null);
            ExtEnvironmentModule.RegisterCaps(m_scene, state, new ExtEnvironmentModule(), caps.AgentID, caps);
            string path = caps.CapsHandlers["ExtEnvironment"].RequestHandler.Path;
            Assert.That(m_server.TryFindStreamHandler("PUT", path, out _), Is.True);

            caps.DeregisterHandlers();

            foreach (string verb in new[] { "GET", "PUT", "DELETE" })
                Assert.That(m_server.TryFindStreamHandler(verb, path, out _), Is.False, verb + " answers 404 at the old URL");
        }
    }
}
