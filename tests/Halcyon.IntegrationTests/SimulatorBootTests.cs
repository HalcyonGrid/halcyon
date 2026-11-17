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
    /// Starts the real simulator executable, standalone, against the MySQL container, with
    /// assets on local disk or on the WHIP server and the Jolt physics engine, and waits for it
    /// to answer HTTP. This is the test that notices when start-up wiring breaks.
    /// </summary>
    [TestFixture]
    public class SimulatorBootTests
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

        [TestCase(false, TestName = "StandaloneSimulatorStartsAndAnswersHttp(assets on local disk)")]
        [TestCase(true, TestName = "StandaloneSimulatorStartsAndAnswersHttp(assets on a WHIP server)")]
        public async Task StandaloneSimulatorStartsAndAnswersHttp(bool assetsOnWhip)
        {
            int httpPort = ChildProcess.FreeTcpPort();
            int regionPort = ChildProcess.FreeUdpPort();

            m_runDirectory = SimulatorRunDirectory.Create(httpPort, regionPort, assetsOnWhip ? WhipServer.Url : null, null, Guid.NewGuid());
            m_simulator = new ChildProcess("Halcyon", m_runDirectory, "-background=true");

            await m_simulator.WaitForHttp("http://127.0.0.1:" + httpPort + "/get_grid_info", TimeSpan.FromSeconds(120));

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
            int regionPort = ChildProcess.FreeUdpPort();

            m_runDirectory = SimulatorRunDirectory.Create(httpPort, regionPort, null, null, Guid.NewGuid(), null,
                config => config.Configs.Remove(config.Configs["Economy"]));
            m_simulator = new ChildProcess("Halcyon", m_runDirectory, "-background=true");

            await m_simulator.WaitForHttp("http://127.0.0.1:" + httpPort + "/get_grid_info", TimeSpan.FromSeconds(120));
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
        public async Task TheSimulatorRefusesToStartWithoutAnApertureToken()
        {
            int httpPort = ChildProcess.FreeTcpPort();
            int regionPort = ChildProcess.FreeUdpPort();

            m_runDirectory = SimulatorRunDirectory.Create(httpPort, regionPort, null, null, Guid.NewGuid(), null,
                config => config.Configs["Startup"].Remove("aperture_server_caps_token"));
            m_simulator = new ChildProcess("Halcyon", m_runDirectory, "-background=true");

            Assert.That(m_simulator.WaitForExit(TimeSpan.FromSeconds(120)), Is.True, "The simulator kept running.\n" + m_simulator.OutputTail());
            Assert.That(m_simulator.ExitCode, Is.EqualTo(1), m_simulator.OutputTail());
            Assert.That(m_simulator.Output(), Does.Contain("[Startup] aperture_server_caps_token is not set"), m_simulator.OutputTail());
        }

        /// <summary>
        /// The way a container is run: Halcyon.toml holds no database settings, and every connection string
        /// arrives as a HALCYON__SECTION__KEY environment variable. The simulator has to reach the databases with them.
        /// </summary>
        [Test]
        public async Task StandaloneSimulatorTakesItsDatabaseSettingsFromTheEnvironment()
        {
            int httpPort = ChildProcess.FreeTcpPort();
            int regionPort = ChildProcess.FreeUdpPort();
            Dictionary<string, string> environment = new Dictionary<string, string>();

            m_runDirectory = SimulatorRunDirectory.Create(httpPort, regionPort, null, null, Guid.NewGuid(), environment);
            Assert.That(File.ReadAllText(Path.Combine(m_runDirectory, "Halcyon.toml")), Does.Not.Contain(HalcyonDatabase.CoreConnectionString), "the file must not hold the secret");

            m_simulator = new ChildProcess("Halcyon", "Halcyon", m_runDirectory, new[] { "-background=true" }, environment);

            await m_simulator.WaitForHttp("http://127.0.0.1:" + httpPort + "/get_grid_info", TimeSpan.FromSeconds(120));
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
