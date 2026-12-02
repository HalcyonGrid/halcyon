using System;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Groups on a fresh grid (brief 38): a grid region with no [Groups] settings runs the groups module against the core
    /// database, and one whose group database cannot be opened does not start and says why, without printing the string.
    /// The grid servers run once for the fixture (handoff brief 47: these tests ran a standalone simulator before ADR 0040).
    /// </summary>
    [TestFixture]
    public class GroupsBootTests
    {
        private TestGrid m_grid;
        private ChildProcess m_simulator;

        [OneTimeSetUp]
        public async Task StartTheGridServers()
        {
            m_grid = await TestGrid.Start();
        }

        [OneTimeTearDown]
        public void StopTheGridServers()
        {
            m_grid?.Dispose();
            m_grid = null;
        }

        [TearDown]
        public void StopSimulator()
        {
            m_simulator?.Dispose();
            m_simulator = null;
        }

        [Test]
        public async Task ASimulatorWithNoGroupsSettingsRunsTheGroupsModuleOnTheCoreDatabase()
        {
            int httpPort = ChildProcess.FreeTcpPort();

            m_simulator = m_grid.StartSimulator(httpPort, Guid.NewGuid(), null, config => config.Configs.Remove(config.Configs["Groups"]), TestGrid.UniqueRegionX());

            await m_simulator.WaitForHttp("http://127.0.0.1:" + httpPort + "/health/live", TimeSpan.FromSeconds(120));
            await m_simulator.WaitForOutput("[LOADREGIONS]: Creating Region", TimeSpan.FromSeconds(60));
            await Task.Delay(TimeSpan.FromSeconds(10));

            Assert.That(m_simulator.HasExited, Is.False, "The simulator exited after start-up.\n" + m_simulator.OutputTail());
            string output = m_simulator.Output();
            Assert.That(output, Does.Contain("[GROUPS]: Initializing FlexiGroups"), m_simulator.OutputTail());
            Assert.That(output, Does.Contain("[GROUPS]: Testing connection succeeded"), m_simulator.OutputTail());
            Assert.That(output, Does.Not.Contain(HalcyonDatabase.CoreConnectionString), "a connection string was logged");
        }

        [Test]
        public void ASimulatorWhoseGroupDatabaseCannotBeOpenedDoesNotStartAndSaysWhy()
        {
            int httpPort = ChildProcess.FreeTcpPort();
            const string unreachable = "Server=127.0.0.1;Port=1;Database=halcyon_secret_db;User ID=groupsecretuser;Password=hunter2secret;Pooling=False;Connection Timeout=3";

            m_simulator = m_grid.StartSimulator(httpPort, Guid.NewGuid(), null, config => config.Configs["Groups"].Set("NativeProviderConnString", unreachable), TestGrid.UniqueRegionX());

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
