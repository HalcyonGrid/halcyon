using System;
using System.IO;
using System.Threading.Tasks;
using Halcyon.Configuration;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Groups on a fresh grid (brief 38): a simulator with no [Groups] settings runs the groups module against the core
    /// database, and one whose group database cannot be opened does not start and says why, without printing the string.
    /// </summary>
    [TestFixture]
    public class GroupsBootTests
    {
        private string m_runDirectory;
        private ChildProcess m_simulator;

        [TearDown]
        public void StopSimulator()
        {
            if (m_simulator != null)
            {
                m_simulator.Dispose();
                m_simulator = null;
            }

            if (m_runDirectory != null && Directory.Exists(m_runDirectory))
            {
                try { Directory.Delete(m_runDirectory, true); } catch (IOException) { }
            }
        }

        [Test]
        public async Task ASimulatorWithNoGroupsSettingsRunsTheGroupsModuleOnTheCoreDatabase()
        {
            int httpPort = ChildProcess.FreeTcpPort();
            int regionPort = ChildProcess.FreeUdpPort();

            m_runDirectory = SimulatorRunDirectory.Create(httpPort, regionPort, null, null, Guid.NewGuid(), null,
                config => config.Configs.Remove(config.Configs["Groups"]));
            m_simulator = new ChildProcess("Halcyon", m_runDirectory, "-background=true");

            await m_simulator.WaitForHttp("http://127.0.0.1:" + httpPort + "/get_grid_info", TimeSpan.FromSeconds(120));
            await m_simulator.WaitForOutput("[LOADREGIONS]: Creating Region", TimeSpan.FromSeconds(60));
            await Task.Delay(TimeSpan.FromSeconds(10));

            Assert.That(m_simulator.HasExited, Is.False, "The simulator exited after start-up.\n" + m_simulator.OutputTail());
            string output = m_simulator.Output();
            Assert.That(output, Does.Contain("[GROUPS]: Initializing FlexiGroups"), m_simulator.OutputTail());
            Assert.That(output, Does.Contain("[GROUPS]: Testing connection succeeded"), m_simulator.OutputTail());
            Assert.That(output, Does.Not.Contain("No configuration found"), "the stub groups module ran: " + m_simulator.OutputTail());
            Assert.That(output, Does.Not.Contain(HalcyonDatabase.CoreConnectionString), "a connection string was logged");
        }

        [Test]
        public async Task ASimulatorWhoseGroupDatabaseCannotBeOpenedDoesNotStartAndSaysWhy()
        {
            int httpPort = ChildProcess.FreeTcpPort();
            int regionPort = ChildProcess.FreeUdpPort();
            const string unreachable = "Server=127.0.0.1;Port=1;Database=halcyon_secret_db;User ID=groupsecretuser;Password=hunter2secret;Pooling=False;Connection Timeout=3";

            m_runDirectory = SimulatorRunDirectory.Create(httpPort, regionPort, null, null, Guid.NewGuid(), null,
                config => config.Configs["Groups"].Set("NativeProviderConnString", unreachable));
            m_simulator = new ChildProcess("Halcyon", m_runDirectory, "-background=true");

            Assert.That(m_simulator.WaitForExit(TimeSpan.FromSeconds(120)), Is.True, "The simulator kept running.\n" + m_simulator.OutputTail());
            Assert.That(m_simulator.ExitCode, Is.Not.EqualTo(0), m_simulator.OutputTail());
            string output = m_simulator.Output();
            Assert.That(output, Does.Contain("Groups are enabled but the group database cannot be opened"), m_simulator.OutputTail());
            Assert.That(output, Does.Contain("[Groups] NativeProviderConnString"), m_simulator.OutputTail());
            Assert.That(output, Does.Not.Contain("hunter2secret"), "the connection string was printed");
            Assert.That(output, Does.Not.Contain("groupsecretuser"), "the connection string was printed");
        }
    }
}
