using System;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Console;
using Halcyon.Region.ClientStack.LindenUDP;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.Framework.Connection;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;
using ThrottleRates = Halcyon.Region.ClientStack.LindenUDP.ThrottleRates;
using TokenBucket = Halcyon.Region.ClientStack.LindenUDP.TokenBucket;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The viewer's bandwidth setting is the UDP throttle of its circuit and nothing else: it sets the circuit's rates, from the viewer itself (<c>AgentThrottle</c>)
    /// or from a neighbouring region (a child agent's throttles), and sends nothing to Aperture, whose downloads it does not govern (ADR aperture/0001). The chain is
    /// the real one: the circuit (<see cref="LLClientView"/> over an <see cref="LLUDPClient"/>), the avatar's connection, the capabilities module and
    /// <see cref="AssetCapsModule"/>, with Aperture in memory (<see cref="FakeCluster"/>).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ViewerThrottleApertureTests
    {
        private const string Instance = "10.0.0.1:8000";

        private Scene m_scene;
        private Halcyon.Framework.Servers.HttpServer.BaseHttpServer m_previousServer;
        private ushort m_port;
        private ICommandConsole m_previousConsole;
        private FakeCluster m_cluster;
        private AssetCapsModule m_assetCaps;
        private LLClientView m_client;
        private UUID m_capability;

        [OneTimeSetUp]
        public void StartThePool()
        {
            // The simulator starts its pool (FireAndForget); a unit test has none until it starts one.
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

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

            CapabilitiesModule capabilities = new CapabilitiesModule();
            capabilities.AddRegion(m_scene);

            m_cluster = new FakeCluster(Instance);
            m_assetCaps = new AssetCapsModule(new ApertureTiming { CallTimeout = TimeSpan.FromMilliseconds(500) }, m_cluster);
            m_assetCaps.Initialize(TomlConfigSource.Parse("[Startup]\naperture_server_caps_token = \"" + FakeCluster.Token + "\"\n" +
                "aperture_server_url = \"https://lb.example.com\"\naperture_server_control_urls = [\"http://" + Instance + "\"]\naperture_server_resync_seconds = 0\n", "test"));
            m_assetCaps.AddRegion(m_scene);
            m_assetCaps.RegionLoaded(m_scene);

            UUID agent = UUID.Random();
            UUID session = UUID.Random();
            const uint circuitCode = 4242;
            AvatarConnectionManager connections = new AvatarConnectionManager(capabilities, new Halcyon.Region.Framework.AvatarTransit.AvatarTransitController(null));
            AvatarConnection connection = connections.NewConnection(
                new AgentCircuitData { AgentID = agent, SessionID = session, CircuitCode = circuitCode, CapsPath = "/CAPS/throttle-test/" }, EstablishedBy.Login);

            ConfigSource config = new ConfigSource();
            uint port = 0;
            LLUDPServer udpServer = new LLUDPServer(IPAddress.Loopback, ref port, 0, false, config);
            LLUDPClient udp = new LLUDPClient(udpServer, new ThrottleRates(config), new TokenBucket(null, 0, 0), circuitCode, agent, new IPEndPoint(IPAddress.Loopback, 9), 0, 0);
            m_client = new LLClientView(new IPEndPoint(IPAddress.Loopback, 9), m_scene, udpServer, udp, agent, session, circuitCode);
            connection.AttachUdpCircuit(m_client);

            Assert.That(m_assetCaps.Control.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True);
            string registration = m_cluster[Instance].Requests.Single();
            Assert.That(registration, Does.StartWith("ADDCAP "), "the login registered the avatar's capability");
            m_capability = new UUID(registration.Split(' ')[1]);
        }

        [TearDown]
        public void TearDown()
        {
            m_assetCaps?.Close();
            MainConsole.Instance = m_previousConsole;
            if (m_previousServer != null && Halcyon.Framework.Servers.MainServer.Servers.ContainsValue(m_previousServer))
                Halcyon.Framework.Servers.MainServer.Instance = m_previousServer;
            Halcyon.Framework.Servers.MainServer.RemoveHttpServer(m_port);
            SceneHelper.TearDownScene(m_scene);
        }

        /// <summary>The throttles a viewer sends, in bits per second with Linden Lab's 50 % on top: its preset's shares of <paramref name="totalKbps"/>.</summary>
        private static byte[] Throttles(int totalKbps)
        {
            float[] kbps = { 100, 100, 20, 20, 310, 310, 140 };
            byte[] data = new byte[28];
            for (int i = 0; i < 7; i++)
                BitConverter.GetBytes(kbps[i] * (totalKbps / 1000f) * 1000f * 1.5f).CopyTo(data, i * 4);
            return data;
        }

        /// <summary>
        /// Gives anything the throttle could set off on the thread pool the time to reach Aperture, then waits for the control queue to empty, and says
        /// what Aperture was sent after the registration.
        /// </summary>
        private string[] SentAfterTheRegistration()
        {
            SpinWait.SpinUntil(() => m_cluster[Instance].Requests.Count > 1, TimeSpan.FromSeconds(1));
            Assert.That(m_assetCaps.Control.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True);
            return m_cluster[Instance].Requests.Skip(1).ToArray();
        }

        [Test]
        public void TheViewersOwnThrottlesSetTheCircuitsRatesAndSendNothingToAperture()
        {
            int before = m_client.GetThrottleTotal();
            AgentThrottlePacket packet = new AgentThrottlePacket();
            packet.AgentData.AgentID = m_client.AgentId;
            packet.AgentData.SessionID = m_client.SessionId;
            packet.AgentData.CircuitCode = m_client.CircuitCode;
            packet.Throttle.GenCounter = 1;
            packet.Throttle.Throttles = Throttles(1500);

            typeof(LLClientView).GetMethod("HandleAgentThrottle", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(m_client, new object[] { m_client, packet });

            Assert.That(m_client.GetThrottleTotal(), Is.Not.EqualTo(before), "the circuit's UDP rates follow the viewer's setting");
            Assert.That(SentAfterTheRegistration(), Is.Empty, "the viewer's bandwidth setting does not reach Aperture");
            Assert.That(m_cluster[Instance].Get(m_capability).Limit, Is.EqualTo(0));
        }

        [Test]
        public void ANeighbouringRegionsThrottlesSetTheCircuitsRatesAndSendNothingToAperture()
        {
            int before = m_client.GetThrottleTotal();

            m_client.SetChildAgentThrottle(Throttles(800));

            Assert.That(m_client.GetThrottleTotal(), Is.Not.EqualTo(before), "the circuit's UDP rates follow the throttles the neighbour passed on");
            Assert.That(SentAfterTheRegistration(), Is.Empty, "a child agent's throttles do not reach Aperture");
            Assert.That(m_cluster[Instance].Get(m_capability).Limit, Is.EqualTo(0));
        }
    }
}
