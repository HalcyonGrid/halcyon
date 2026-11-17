/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */


using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Starts the real simulator executable as a region of a grid (the user, grid and messaging servers run beside it, one set for the whole
    /// fixture) against the MySQL container, with assets on local disk or on the WHIP server and the Jolt physics engine, and waits for it
    /// to answer HTTP. This is the test that notices when start-up wiring breaks. (Until handoff brief 47 these tests ran a standalone
    /// simulator; ADR 0040 removes that mode, so the same claims are made of a grid region.)
    /// </summary>
    [TestFixture]
    public class SimulatorBootTests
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

        /// <summary>A region process reaches HTTP before the region exists; /health/live answers as soon as it does (a grid region has no get_grid_info: the user server serves that).</summary>
        private static string Live(int httpPort)
        {
            return "http://127.0.0.1:" + httpPort + "/health/live";
        }

        [TestCase(false, TestName = "SimulatorStartsAndAnswersHttp(assets on local disk)")]
        [TestCase(true, TestName = "SimulatorStartsAndAnswersHttp(assets on a WHIP server)")]
        public async Task SimulatorStartsAndAnswersHttp(bool assetsOnWhip)
        {
            int httpPort = ChildProcess.FreeTcpPort();

            m_simulator = m_grid.StartSimulator(httpPort, Guid.NewGuid(), assetsOnWhip ? WhipServer.Url : null, regionX: TestGrid.UniqueRegionX());

            await m_simulator.WaitForHttp(Live(httpPort), TimeSpan.FromSeconds(120));

            // Answering HTTP comes before the region is created; give region start-up a
            // moment, then make sure nothing fell over.
            await m_simulator.WaitForOutput("[LOADREGIONS]: Creating Region", TimeSpan.FromSeconds(60));
            await Task.Delay(TimeSpan.FromSeconds(10));

            Assert.That(m_simulator.HasExited, Is.False, "The simulator exited after start-up.\n" + m_simulator.OutputTail());

            string output = m_simulator.Output();
            Assert.That(output, Does.Not.Contain("APPLICATION EXCEPTION DETECTED"), m_simulator.OutputTail());
            Assert.That(output, Does.Contain("[LOADREGIONS]: Creating Region"), m_simulator.OutputTail());
            Assert.That(output, Does.Contain("[Halcyon.Physics]: Creating Jolt scene"), "The region did not start on Jolt.\n" + m_simulator.OutputTail());
            Assert.That(output, Does.Not.Contain("is ignored: Jolt is the only physics engine"), "The sample configuration still sets physics.\n" + m_simulator.OutputTail());

            if (assetsOnWhip)
                Assert.That(output, Does.Not.Contain("[ASSETS]: No asset_server_url set"), "The simulator did not use the WHIP server.\n" + m_simulator.OutputTail());

            Assert.That(output, Does.Contain("[CONFIG] Layer: main file"), "The simulator did not read Halcyon.toml.\n" + m_simulator.OutputTail());
            Assert.That(output, Does.Not.Contain("old INI format"), m_simulator.OutputTail());
        }

        /// <summary>
        /// A configuration with no [Economy] section is a free economy (brief 38, H3): the currency module used to read the
        /// section before checking it and the whole simulator died with a NullReferenceException (exit 134).
        /// </summary>
        [Test]
        public async Task ASimulatorWithNoEconomySectionStartsAsAFreeEconomy()
        {
            int httpPort = ChildProcess.FreeTcpPort();

            m_simulator = m_grid.StartSimulator(httpPort, Guid.NewGuid(), null, config => config.Configs.Remove(config.Configs["Economy"]), TestGrid.UniqueRegionX());

            await m_simulator.WaitForHttp(Live(httpPort), TimeSpan.FromSeconds(120));
            await m_simulator.WaitForOutput("[LOADREGIONS]: Creating Region", TimeSpan.FromSeconds(60));
            await Task.Delay(TimeSpan.FromSeconds(10));

            Assert.That(m_simulator.HasExited, Is.False, "The simulator exited after start-up.\n" + m_simulator.OutputTail());
            string output = m_simulator.Output();
            Assert.That(output, Does.Contain("[CURRENCY]"), m_simulator.OutputTail());
            Assert.That(output, Does.Contain("No economy is configured"), m_simulator.OutputTail());
            Assert.That(output, Does.Not.Contain("APPLICATION EXCEPTION DETECTED"), m_simulator.OutputTail());
        }

        /// <summary>
        /// Aperture is mandatory (ADR 0027 point 9): a simulator whose configuration has no
        /// aperture_server_caps_token stops at start-up and the log names the setting.
        /// </summary>
        [Test]
        public void TheSimulatorRefusesToStartWithoutAnApertureToken()
        {
            int httpPort = ChildProcess.FreeTcpPort();

            m_simulator = m_grid.StartSimulator(httpPort, Guid.NewGuid(), null, config => config.Configs["Startup"].Remove("aperture_server_caps_token"), TestGrid.UniqueRegionX());

            Assert.That(m_simulator.WaitForExit(TimeSpan.FromSeconds(120)), Is.True, "The simulator kept running.\n" + m_simulator.OutputTail());
            Assert.That(m_simulator.ExitCode, Is.EqualTo(1), m_simulator.OutputTail());
            Assert.That(m_simulator.Output(), Does.Contain("[Startup] aperture_server_caps_token is not set"), m_simulator.OutputTail());
        }

        /// <summary>
        /// Standalone mode is removed (ADR 0040): <c>gridmode = false</c>, from the file, the environment or the command line, stops the process at
        /// start-up with exit code 1 and a reason that names the setting and the docs, before any region exists.
        /// </summary>
        [Test]
        public void TheSimulatorRefusesToStartInStandaloneModeFromTheFile()
        {
            m_simulator = m_grid.StartSimulator(ChildProcess.FreeTcpPort(), Guid.NewGuid(), null, config => config.Configs["Startup"].Set("gridmode", false), TestGrid.UniqueRegionX());

            AssertRefusedForStandaloneMode();
        }

        [Test]
        public void TheSimulatorRefusesToStartInStandaloneModeFromTheEnvironment()
        {
            m_simulator = m_grid.StartSimulator(ChildProcess.FreeTcpPort(), Guid.NewGuid(), regionX: TestGrid.UniqueRegionX(),
                environment: new Dictionary<string, string> { ["HALCYON__STARTUP__GRIDMODE"] = "false" });

            AssertRefusedForStandaloneMode();
        }

        [Test]
        public void TheSimulatorRefusesToStartInStandaloneModeFromTheCommandLine()
        {
            m_simulator = m_grid.StartSimulator(ChildProcess.FreeTcpPort(), Guid.NewGuid(), null, config => config.Configs["Startup"].Set("gridmode", true), TestGrid.UniqueRegionX(),
                arguments: new[] { "--gridmode=false" });

            AssertRefusedForStandaloneMode();
        }

        /// <summary>A value that is not true or false (a typo for false, say) is not guessed at: the process stops and says so.</summary>
        [Test]
        public void TheSimulatorRefusesToStartWhenGridModeIsNotTrueOrFalse()
        {
            m_simulator = m_grid.StartSimulator(ChildProcess.FreeTcpPort(), Guid.NewGuid(), null, config => config.Configs["Startup"].Set("gridmode", "flase"), TestGrid.UniqueRegionX());

            Assert.That(m_simulator.WaitForExit(TimeSpan.FromSeconds(120)), Is.True, "The simulator kept running.\n" + m_simulator.OutputTail());
            Assert.That(m_simulator.ExitCode, Is.EqualTo(1), m_simulator.OutputTail());
            Assert.That(m_simulator.Output(), Does.Contain("[Startup] gridmode is not true or false"), m_simulator.OutputTail());
            Assert.That(m_simulator.Output(), Does.Not.Contain("[LOADREGIONS]"), m_simulator.OutputTail());
        }

        /// <summary>
        /// <c>storage_plugin</c> used to name a DLL and the two old names were removed (ADR 0039): a file that still has one stops the process at
        /// start-up with a reason that names the setting and the two words it takes, rather than guessing which store was meant.
        /// </summary>
        [Test]
        public void TheSimulatorRefusesToStartWithAnOldStoragePluginDllName()
        {
            m_simulator = m_grid.StartSimulator(ChildProcess.FreeTcpPort(), Guid.NewGuid(), null, config => config.Configs["Startup"].Set("storage_plugin", "OpenSim.Data.Null.dll"), TestGrid.UniqueRegionX());

            Assert.That(m_simulator.WaitForExit(TimeSpan.FromSeconds(120)), Is.True, "The simulator kept running.\n" + m_simulator.OutputTail());
            Assert.That(m_simulator.ExitCode, Is.EqualTo(1), m_simulator.OutputTail());
            Assert.That(m_simulator.Output(), Does.Contain("[Startup] storage_plugin must be \"mysql\""), m_simulator.OutputTail());
            Assert.That(m_simulator.Output(), Does.Not.Contain("[LOADREGIONS]"), "a region was started: " + m_simulator.OutputTail());
        }

        private void AssertRefusedForStandaloneMode()
        {
            Assert.That(m_simulator.WaitForExit(TimeSpan.FromSeconds(120)), Is.True, "The simulator kept running.\n" + m_simulator.OutputTail());
            Assert.That(m_simulator.ExitCode, Is.EqualTo(1), m_simulator.OutputTail());
            string output = m_simulator.Output();
            Assert.That(output, Does.Contain("[Startup] gridmode = false asks for standalone mode, which is removed (ADR 0040)"), m_simulator.OutputTail());
            Assert.That(output, Does.Contain("docs/developing.md"), m_simulator.OutputTail());
            Assert.That(output, Does.Not.Contain("[LOADREGIONS]"), "a region was started: " + m_simulator.OutputTail());
        }

        /// <summary>The old setting that agrees with what is true now still starts the simulator, with one warning that says why it is ignored.</summary>
        [Test]
        public async Task GridModeTrueStillStartsTheSimulatorWithOneWarning()
        {
            int httpPort = ChildProcess.FreeTcpPort();

            m_simulator = m_grid.StartSimulator(httpPort, Guid.NewGuid(), null, config => config.Configs["Startup"].Set("gridmode", true), TestGrid.UniqueRegionX());

            await m_simulator.WaitForHttp(Live(httpPort), TimeSpan.FromSeconds(120));
            await m_simulator.WaitForOutput("[LOADREGIONS]: Creating Region", TimeSpan.FromSeconds(60));

            string output = m_simulator.Output();
            Assert.That(output, Does.Contain("[Startup] gridmode = \"true\" is ignored: the simulator always runs as a grid region (ADR 0040)"), m_simulator.OutputTail());
            Assert.That(System.Text.RegularExpressions.Regex.Matches(output, "gridmode = \"true\" is ignored").Count, Is.EqualTo(1), "one warning, not one per layer");
        }

        /// <summary>
        /// The way a container is run: Halcyon.toml holds no database settings, and every connection string
        /// arrives as a HALCYON__SECTION__KEY environment variable. The simulator has to reach the databases with them.
        /// </summary>
        [Test]
        public async Task SimulatorTakesItsDatabaseSettingsFromTheEnvironment()
        {
            int httpPort = ChildProcess.FreeTcpPort();
            Dictionary<string, string> environment = new Dictionary<string, string>();

            m_simulator = m_grid.StartSimulator(httpPort, Guid.NewGuid(), regionX: TestGrid.UniqueRegionX(), environment: environment);
            Assert.That(File.ReadAllText(Path.Combine(m_grid.RunDirectoryOf(m_simulator), "Halcyon.toml")), Does.Not.Contain(HalcyonDatabase.CoreConnectionString), "the file must not hold the secret");

            await m_simulator.WaitForHttp(Live(httpPort), TimeSpan.FromSeconds(120));
            await m_simulator.WaitForOutput("[LOADREGIONS]: Creating Region", TimeSpan.FromSeconds(60));
            await Task.Delay(TimeSpan.FromSeconds(10));

            Assert.That(m_simulator.HasExited, Is.False, "The simulator exited after start-up.\n" + m_simulator.OutputTail());

            string output = m_simulator.Output();
            Assert.That(output, Does.Contain("[CONFIG] Layer: environment variable HALCYON__STARTUP__CORE_CONNECTION_STRING"), m_simulator.OutputTail());
            Assert.That(output, Does.Not.Contain(HalcyonDatabase.CoreConnectionString), "a connection string was logged");
            Assert.That(output, Does.Not.Contain("APPLICATION EXCEPTION DETECTED"), m_simulator.OutputTail());
        }
    }
}
