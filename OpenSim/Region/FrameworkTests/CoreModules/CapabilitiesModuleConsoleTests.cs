using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Framework.Console;
using OpenSim.Region.CoreModules.Capabilities;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.FrameworkTests.CoreModules;
using Caps = OpenSim.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// What <c>show caps</c> and the "Recreating caps" warning put on the console (review of brief 10 stage 4, F1): a capability
    /// path is a bearer secret, shown to the operator at the terminal and never in the console's output event, which the admin
    /// API's stream and the viewer's region console read.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class CapabilitiesModuleConsoleTests
    {
        private const string Path = "/CAPS/7f3a9c2e-seed-secret/";

        private Scene m_scene;
        private ICommandConsole m_previousConsole;
        private CommandConsole m_console;
        private List<string> m_event;
        private CapabilitiesModule m_module;
        private OpenSim.Framework.Servers.HttpServer.BaseHttpServer m_previousServer;
        private ushort m_port;

        [SetUp]
        public void SetUp()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            ushort port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            m_port = port;
            m_scene = SceneHelper.CreateScene(port, 1000, 1000);

            // The capabilities register their handlers with the main HTTP server.
            m_previousServer = OpenSim.Framework.Servers.MainServer.Instance;
            OpenSim.Framework.Servers.HttpServer.BaseHttpServer server = (OpenSim.Framework.Servers.HttpServer.BaseHttpServer)m_scene.CommsManager.HttpServer;
            OpenSim.Framework.Servers.MainServer.AddHttpServer(server);
            OpenSim.Framework.Servers.MainServer.Instance = server;
            m_previousConsole = MainConsole.Instance;
            m_console = new CommandConsole("Test");
            MainConsole.Instance = m_console;
            m_event = new List<string>();
            m_console.OnOutput += text => { lock (m_event) m_event.Add(text); };

            m_module = new CapabilitiesModule();
            m_module.AddRegion(m_scene);
        }

        [TearDown]
        public void TearDown()
        {
            MainConsole.Instance = m_previousConsole;
            // Back to the server that was the main one, if it is still registered (a removed one cannot be set again).
            if (m_previousServer != null && OpenSim.Framework.Servers.MainServer.Servers.ContainsValue(m_previousServer))
                OpenSim.Framework.Servers.MainServer.Instance = m_previousServer;
            OpenSim.Framework.Servers.MainServer.RemoveHttpServer(m_port);
            SceneHelper.TearDownScene(m_scene);
        }

        private string AtTheTerminal(Action write)
        {
            TextWriter before = System.Console.Out;
            StringWriter terminal = new StringWriter();
            System.Console.SetOut(terminal);
            try
            {
                write();
            }
            finally
            {
                System.Console.SetOut(before);
            }
            return terminal.ToString();
        }

        [Test]
        public void ShowCapsShowsThePathAtTheTerminalAndRedactsItInTheOutputEvent()
        {
            UUID agent = UUID.Random();
            m_module.CreateCaps(agent, Path);
            RegisterExternal(agent);

            string terminal = AtTheTerminal(() => Assert.That(m_console.RunCommand("show caps"), Is.True));

            Assert.That(terminal, Does.Contain("/CAPS/viewer-secret/"), "the operator at the terminal sees the path");
            string reported = String.Join("\n", m_event);
            Assert.That(reported, Does.Contain("TestCap"));
            Assert.That(reported, Does.Contain(ConsoleRedaction.Placeholder));
            Assert.That(reported, Does.Not.Contain("viewer-secret"));
            Assert.That(reported, Does.Not.Contain(""));
        }

        [Test]
        public void ShowChildseedsPrintsNoCapabilityAtAll()
        {
            UUID agent = UUID.Random();
            m_module.CreateCaps(agent, Path);

            AtTheTerminal(() => Assert.That(m_console.RunCommand("show childseeds"), Is.True));

            string reported = String.Join("\n", m_event);
            Assert.That(reported, Does.Contain(agent.ToString()));
            Assert.That(reported, Does.Not.Contain("seed-secret"));
        }

        [Test]
        public void TheRecreatingWarningNamesNeitherTheOldNorTheNewPath()
        {
            UUID agent = UUID.Random();
            m_module.CreateCaps(agent, Path);

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
            {
                m_module.CreateCaps(agent, "/CAPS/another-secret-path/");

                string warned = String.Join("\n", log.Messages);
                Assert.That(warned, Does.Contain("Recreating caps for agent " + agent));
                Assert.That(warned, Does.Not.Contain("seed-secret"));
                Assert.That(warned, Does.Not.Contain("another-secret-path"));
            }
        }

        private void RegisterExternal(UUID agent)
        {
            // A capability served elsewhere: its URL is what a viewer is given.
            Dictionary<UUID, Caps> all = (Dictionary<UUID, Caps>)typeof(CapabilitiesModule)
                .GetField("m_capsObjects", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(m_module);
            all[agent].RegisterHandler("TestCap", "http://127.0.0.1:9000/CAPS/viewer-secret/");
        }
    }
}
