using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Framework.Console;
using OpenSim.Region.CoreModules.Capabilities;
using OpenSim.Region.Framework.Scenes;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The viewer's region console follows the console's output event only while its region is there (review of brief 10
    /// stage 4, F2): a handler left subscribed after <c>remove-region</c> threw on every later line, and a console line that
    /// throws aborts the command that wrote it.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class RegionConsoleModuleTests
    {
        private Scene m_scene;
        private ICommandConsole m_previousConsole;
        private CommandConsole m_console;
        private RegionConsoleModule m_module;
        private UUID m_agent;

        [SetUp]
        public void SetUp()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            ushort port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            m_scene = SceneHelper.CreateScene(port, 1000, 1000);
            m_agent = UUID.Random();
            m_scene.Permissions.OnIsGod += (user, scene) => user == m_agent;

            m_previousConsole = MainConsole.Instance;
            m_console = new CommandConsole("Test");
            MainConsole.Instance = m_console;

            m_module = new RegionConsoleModule();
            m_module.AddRegion(m_scene);
            m_module.RegionLoaded(m_scene);
        }

        [TearDown]
        public void TearDown()
        {
            MainConsole.Instance = m_previousConsole;
            SceneHelper.TearDownScene(m_scene);
        }

        private ConsoleHandler ConsoleOn()
        {
            ConsoleHandler handler = new ConsoleHandler("/CAPS/x/", "SimConsoleAsync", m_agent, m_module, m_scene);
            Send(handler, "set console on");
            return handler;
        }

        private static void Send(ConsoleHandler handler, string command)
        {
            string llsd = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><llsd><string>" + command + "</string></llsd>";
            handler.Handle("/CAPS/x/", new MemoryStream(Encoding.UTF8.GetBytes(llsd)), null, null);
        }

        private int Subscribers()
        {
            FieldInfo field = typeof(CommandConsole).GetField("OnOutput", BindingFlags.NonPublic | BindingFlags.Instance);
            Delegate subscribers = (Delegate)field.GetValue(m_console);
            return subscribers == null ? 0 : subscribers.GetInvocationList().Length;
        }

        [Test]
        public void TurningTheConsoleOnSubscribesOnceAndOffUnsubscribes()
        {
            ConsoleHandler handler = ConsoleOn();
            Send(handler, "set console on");
            Assert.That(Subscribers(), Is.EqualTo(1), "on twice is on once");

            Send(handler, "set console off");
            Assert.That(Subscribers(), Is.EqualTo(0));
        }

        [Test]
        public void RemovingTheRegionUnsubscribesItsConsolesAndLaterLinesAreHarmless()
        {
            ConsoleOn();
            ConsoleOn();
            Assert.That(Subscribers(), Is.EqualTo(2));

            m_module.RemoveRegion(m_scene);

            Assert.That(Subscribers(), Is.EqualTo(0), "no handler of a removed region is left on the console");
            Assert.DoesNotThrow(() => m_console.Notice("a command's line after remove-region"));
        }

        [Test]
        public void ClosingTheModuleUnsubscribesToo()
        {
            ConsoleOn();

            m_module.Close();

            Assert.That(Subscribers(), Is.EqualTo(0));
        }
    }
}
