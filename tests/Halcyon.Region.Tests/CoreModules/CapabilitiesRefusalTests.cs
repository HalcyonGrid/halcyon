using System;
using Halcyon.Framework;
using Halcyon.Framework.Console;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.Framework.Connection;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// A module that finds an agent cannot be given a session (Aperture could not be reached: <see cref="AssetCapsModule"/>) says so by setting <c>Caps.RefusalReason</c> while the capabilities are
    /// created. The capabilities module then removes the agent's capabilities and throws <see cref="CapsRefusedException"/>; the connection manager forgets the connection; and the scene refuses
    /// the agent with the reason. An agent nobody refused proceeds as before.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class CapabilitiesRefusalTests
    {
        private const string Path = "/CAPS/7f3a9c2e-refusal-secret/";
        private const string Reason = "This grid's asset service is unavailable. Please try again later.";

        private Scene m_scene;
        private CapabilitiesModule m_module;
        private Halcyon.Framework.Servers.HttpServer.BaseHttpServer m_previousServer;
        private ushort m_port;
        private ICommandConsole m_previousConsole;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateScene(0, 1000, 1000);
            m_previousServer = Halcyon.Framework.Servers.MainServer.Instance;
            Halcyon.Framework.Servers.HttpServer.BaseHttpServer server = (Halcyon.Framework.Servers.HttpServer.BaseHttpServer)m_scene.CommsManager.HttpServer;
            m_port = (ushort)server.Port;
            Halcyon.Framework.Servers.MainServer.AddHttpServer(server);
            Halcyon.Framework.Servers.MainServer.Instance = server;

            m_previousConsole = MainConsole.Instance;
            MainConsole.Instance = new CommandConsole("Test");

            m_module = new CapabilitiesModule();
            m_module.AddRegion(m_scene);
        }

        [TearDown]
        public void TearDown()
        {
            MainConsole.Instance = m_previousConsole;
            if (m_previousServer != null && Halcyon.Framework.Servers.MainServer.Servers.ContainsValue(m_previousServer))
                Halcyon.Framework.Servers.MainServer.Instance = m_previousServer;
            Halcyon.Framework.Servers.MainServer.RemoveHttpServer(m_port);
            SceneHelper.TearDownScene(m_scene);
        }

        [Test]
        public void ARefusedAgentGetsNoCapabilitiesAndTheModulesThatRegisteredAreToldToLetGo()
        {
            UUID agent = UUID.Random();
            int registered = 0;
            int deregistered = 0;
            m_scene.EventManager.OnRegisterCaps += (id, caps) => registered++;
            m_scene.EventManager.OnRegisterCaps += (id, caps) => caps.RefusalReason = Reason;
            m_scene.EventManager.OnDeregisterCaps += (id, caps) => deregistered++;

            CapsRefusedException e = Assert.Throws<CapsRefusedException>(() => m_module.CreateCaps(agent, Path));

            Assert.That(e.Message, Is.EqualTo(Reason));
            Assert.That(m_module.GetCapsForUser(agent), Is.Null, "no capabilities are kept for a refused agent");
            Assert.That(registered, Is.EqualTo(1));
            Assert.That(deregistered, Is.EqualTo(1), "what other modules registered is released");
        }

        [Test]
        public void AnAgentNobodyRefusedGetsItsCapabilities()
        {
            UUID agent = UUID.Random();

            Assert.That(m_module.CreateCaps(agent, Path), Is.Not.Null);
            Assert.That(m_module.GetCapsForUser(agent), Is.Not.Null);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void TheSceneRefusesALoginOrAnArrivalWhoseCapabilitiesWereRefusedWithTheFixedReason(bool login)
        {
            m_scene.SetModuleInterfaces();
            m_scene.EventManager.OnRegisterCaps += (id, caps) => caps.RefusalReason = Reason;
            AgentCircuitData circuit = new AgentCircuitData { AgentID = UUID.Random(), FirstName = "Refused", LastName = "Agent", SessionID = UUID.Random(), CircuitCode = 77, CapsPath = Path, child = true };

            string reason;
            bool accepted = login ? m_scene.NewUserLogin(circuit, out reason) : m_scene.NewUserConnection(circuit, out reason);

            Assert.That(accepted, Is.False);
            Assert.That(reason, Is.EqualTo(Reason));
            Assert.That(m_module.GetCapsForUser(circuit.AgentID), Is.Null);
        }

        private sealed class RefusingCapsModule : ICapabilitiesModule
        {
            public ICapsControl CreateCaps(UUID agentId, string capsPath) { throw new CapsRefusedException(Reason); }
            public void RemoveCaps(UUID agentId) { }
            public Caps GetCapsForUser(UUID agentId) { return null; }
            public string GetCapsPath(UUID agentId) { return agentId.ToString(); }
        }

        [Test]
        public void TheConnectionManagerForgetsAConnectionWhoseCapabilitiesWereRefusedSoTheAgentCanTryAgain()
        {
            UUID agent = UUID.Random();
            Halcyon.Region.Framework.AvatarTransit.AvatarTransitController transit = new Halcyon.Region.Framework.AvatarTransit.AvatarTransitController(null);
            AvatarConnectionManager refusing = new AvatarConnectionManager(new RefusingCapsModule(), transit);

            Assert.Throws<CapsRefusedException>(() => refusing.NewConnection(new AgentCircuitData { AgentID = agent }, EstablishedBy.Login));

            Assert.That(refusing.GetConnection(agent), Is.Null, "a half-made connection would turn the next try into 'already connected'");
        }
    }
}
