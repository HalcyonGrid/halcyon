using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Framework.Console;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The viewer's in-world region console answers <c>help</c> and nothing else (brief 43 stage 5, review 4): there is no
    /// remote console, so a line a god-level estate manager sends over <c>SimConsoleAsync</c> never reaches the process's
    /// console, and <c>set console on</c> does nothing (it used to hand every later line to <c>MainConsole.Instance.RunCommand</c>).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class RegionConsoleModuleTests
    {
        private Scene m_scene;
        private ICommandConsole m_previousConsole;
        private CommandConsole m_console;
        private int m_canaryRuns;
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
            m_canaryRuns = 0;
            m_console = new CommandConsole("Test");
            MainConsole.Instance = m_console;
            // A command the process console would run if a line ever reached it (stands for config save, quit, command-script...).
            m_console.Commands.AddCommand("Test", false, "canary", "canary", "A command that counts its runs",
                                          (module, cmd) => m_canaryRuns++);

            m_module = new RegionConsoleModule();
            m_module.Initialize(null);
            m_module.AddRegion(m_scene);
            m_module.RegionLoaded(m_scene);
        }

        [TearDown]
        public void TearDown()
        {
            MainConsole.Instance = m_previousConsole;
            SceneHelper.TearDownScene(m_scene);
        }

        private ConsoleHandler Handler()
        {
            return new ConsoleHandler("/CAPS/x/", "SimConsoleAsync", m_agent, m_module, m_scene);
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
        public void TheCanaryRunsOnTheProcessConsole()
        {
            // The guard of the tests below: the canary is a command the console would run, so "never ran" means "never reached it".
            Assert.That(m_console.RunCommand("canary"), Is.True);
            Assert.That(m_canaryRuns, Is.EqualTo(1));
        }

        [Test]
        public void AGodEstateManagersLineNeverReachesTheProcessConsole()
        {
            Assert.That(m_scene.Permissions.IsGod(m_agent), Is.True, "the agent is god-level, the case that used to run commands");
            ConsoleHandler handler = Handler();

            Send(handler, "canary");
            Send(handler, "set console on");
            Send(handler, "canary");
            Send(handler, "config save");
            Send(handler, "quit");

            Assert.That(m_canaryRuns, Is.EqualTo(0), "no line sent by the viewer ran a console command");
        }

        [Test]
        public void SetConsoleOnDoesNothing()
        {
            ConsoleHandler handler = Handler();

            Send(handler, "set console on");
            Send(handler, "set console on");

            Assert.That(Subscribers(), Is.EqualTo(0), "the in-world console does not follow the process console's output");
        }

        [Test]
        public void HelpIsStillAnswered()
        {
            Assert.That(m_module.RunCommand("help", m_agent), Is.True);
            Assert.DoesNotThrow(() => Send(Handler(), "help"));
            Assert.That(m_canaryRuns, Is.EqualTo(0));
        }

        [Test]
        public void RemovingTheRegionAndClosingTheModuleAreHarmless()
        {
            Send(Handler(), "set console on");

            Assert.DoesNotThrow(() => m_module.RemoveRegion(m_scene));
            Assert.DoesNotThrow(() => m_module.Close());
            Assert.That(Subscribers(), Is.EqualTo(0));
            Assert.DoesNotThrow(() => m_console.Notice("a command's line after remove-region"));
        }
    }
}
