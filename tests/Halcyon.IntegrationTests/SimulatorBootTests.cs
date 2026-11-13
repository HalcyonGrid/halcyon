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
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Starts the real simulator executable, standalone, against the MySQL container, with
    /// assets on local disk and the basic physics engine, and waits for it to answer HTTP.
    /// This is the test that notices when start-up wiring breaks.
    /// </summary>
    [TestFixture]
    public class SimulatorBootTests
    {
        private string m_runDirectory;
        private Process m_simulator;
        private readonly StringBuilder m_output = new StringBuilder();

        [TearDown]
        public void StopSimulator()
        {
            if (m_simulator != null)
            {
                try
                {
                    if (!m_simulator.HasExited)
                        m_simulator.Kill(true);
                    m_simulator.WaitForExit(10000);
                }
                catch (InvalidOperationException)
                {
                }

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
            int httpPort = FreeTcpPort();
            int regionPort = FreeUdpPort();

            PrepareRunDirectory(httpPort, regionPort, assetsOnWhip);
            StartSimulator();

            Uri probe = new Uri("http://127.0.0.1:" + httpPort + "/get_grid_info");

            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            {
                DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(120);
                HttpStatusCode? status = null;

                while (DateTime.UtcNow < deadline && status != HttpStatusCode.OK)
                {
                    if (m_simulator.HasExited)
                        Assert.Fail("The simulator exited with code " + m_simulator.ExitCode + " during start-up.\n" + OutputTail());

                    try
                    {
                        using (HttpResponseMessage response = await client.GetAsync(probe))
                            status = response.StatusCode;
                    }
                    catch (HttpRequestException)
                    {
                    }
                    catch (TaskCanceledException)
                    {
                    }

                    if (status != HttpStatusCode.OK)
                        await Task.Delay(500);
                }

                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "The simulator did not answer " + probe + " in time.\n" + OutputTail());
            }

            // Answering HTTP comes before the region is created; give region start-up a
            // moment, then make sure nothing fell over.
            await WaitForOutput("[LOADREGIONS]: Creating Region", TimeSpan.FromSeconds(60));
            await Task.Delay(TimeSpan.FromSeconds(10));

            Assert.That(m_simulator.HasExited, Is.False, "The simulator exited after start-up.\n" + OutputTail());

            string output = Output();
            Assert.That(output, Does.Not.Contain("APPLICATION EXCEPTION DETECTED"), OutputTail());
            Assert.That(output, Does.Contain("[LOADREGIONS]: Creating Region"), OutputTail());

            if (assetsOnWhip)
                Assert.That(output, Does.Not.Contain("[ASSETS]: No asset_server_url set"), "The simulator did not use the WHIP server.\n" + OutputTail());
        }

        private void PrepareRunDirectory(int httpPort, int regionPort, bool assetsOnWhip)
        {
            string repository = HalcyonDatabase.RepositoryRoot;

            m_runDirectory = Path.Combine(Path.GetTempPath(), "halcyon-boot-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_runDirectory);

            // Run-time data the simulator reads from its working directory. The default asset
            // set (bin/assets) is left out on purpose: loading it is slow and not what is
            // being tested.
            CopyDirectory(Path.Combine(repository, "bin", "inventory"), Path.Combine(m_runDirectory, "inventory"));
            CopyDirectory(Path.Combine(repository, "bin", "data"), Path.Combine(m_runDirectory, "data"));

            string ini = File.ReadAllText(Path.Combine(repository, "bin", "Halcyon.sample.ini"));

            // Region data (prims, terrain, parcels) is in the region database; estates are in core.
            ini = SetKey(ini, "storage_connection_string", HalcyonDatabase.RegionConnectionString);
            ini = Regex.Replace(ini, @"^(\s*)(storage_connection_string\s*=.*)$",
                m => m.Groups[1].Value + m.Groups[2].Value + "\n" + m.Groups[1].Value + "estate_connection_string = \"" + HalcyonDatabase.CoreConnectionString + "\"",
                RegexOptions.Multiline);
            ini = SetKey(ini, "core_connection_string", HalcyonDatabase.CoreConnectionString);
            ini = SetKey(ini, "rdb_connection_template", HalcyonDatabase.RegionConnectionString);
            ini = SetKey(ini, "user_source", HalcyonDatabase.CoreConnectionString);
            ini = SetKey(ini, "http_listener_port", httpPort.ToString(), false);
            ini = Regex.Replace(ini, @"^(\s*)physics\s*=.*$", "$1physics = basicphysics", RegexOptions.Multiline);
            if (assetsOnWhip)
            {
                // No local storage: every asset read and write goes to the server.
                ini = SetKey(ini, "asset_server_url", WhipServer.Url);
            }
            else
            {
                ini = Regex.Replace(ini, @"^(\s*)asset_server_url\s*=.*$", "$1;asset_server_url not set: assets are local for this test", RegexOptions.Multiline);
                ini = ini.Replace(";LocalStoragePath = \"./assets-local\"", "LocalStoragePath = \"./assets-local\"");
            }
            ini = ini.Replace("192.168.147.100", "127.0.0.1");

            File.WriteAllText(Path.Combine(m_runDirectory, "Halcyon.ini"), ini);

            Directory.CreateDirectory(Path.Combine(m_runDirectory, "Regions"));
            File.WriteAllText(Path.Combine(m_runDirectory, "Regions", "test.xml"),
                "<Root>\n  <Config\n" +
                "   sim_UUID=\"" + Guid.NewGuid() + "\"\n" +
                "   sim_name=\"Integration Test Region\"\n" +
                "   sim_location_x=\"1000\"\n" +
                "   sim_location_y=\"1000\"\n" +
                "   internal_ip_address=\"0.0.0.0\"\n" +
                "   internal_ip_port=\"" + regionPort + "\"\n" +
                "   allow_alternate_ports=\"false\"\n" +
                "   external_host_name=\"127.0.0.1\"\n" +
                "   master_avatar_uuid=\"00000000-0000-0000-0000-000000000000\"\n" +
                "   master_avatar_first=\"Test\"\n" +
                "   master_avatar_last=\"Owner\"\n" +
                "   master_avatar_pass=\"test\"\n" +
                "   lastmap_uuid=\"00000000-0000-0000-0000-000000000000\"\n" +
                "   lastmap_refresh=\"0\"\n" +
                "   nonphysical_prim_max=\"256\"\n" +
                "   physical_prim_max=\"10\"\n" +
                "   clamp_prim_size=\"false\"\n" +
                "   object_capacity=\"0\"\n" +
                "   region_product=\"1\"\n" +
                "   region_access=\"0\"\n" +
                "   outside_ip=\"\"\n" +
                "  />\n</Root>\n");
        }

        private void StartSimulator()
        {
            // .../artifacts/bin/Halcyon.IntegrationTests/<configuration>/ -> .../artifacts/bin/Halcyon/<configuration>/
            DirectoryInfo testOutput = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
            string simulatorDll = Path.Combine(testOutput.Parent.Parent.FullName, "Halcyon", testOutput.Name, "Halcyon.dll");

            Assert.That(File.Exists(simulatorDll), Is.True, "Simulator build output not found at " + simulatorDll);

            ProcessStartInfo start = new ProcessStartInfo(Environment.ProcessPath)
            {
                WorkingDirectory = m_runDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add(simulatorDll);
            start.ArgumentList.Add("-background=true");

            // The fixture instance is shared by the test cases; each starts with an empty log.
            lock (m_output)
                m_output.Clear();

            m_simulator = new Process { StartInfo = start };
            m_simulator.OutputDataReceived += Collect;
            m_simulator.ErrorDataReceived += Collect;
            m_simulator.Start();
            m_simulator.BeginOutputReadLine();
            m_simulator.BeginErrorReadLine();
        }

        private void Collect(object sender, DataReceivedEventArgs e)
        {
            if (e.Data == null)
                return;

            lock (m_output)
                m_output.AppendLine(e.Data);
        }

        private string Output()
        {
            lock (m_output)
                return m_output.ToString();
        }

        private string OutputTail()
        {
            string[] lines = Output().Split('\n');
            int from = Math.Max(0, lines.Length - 60);
            return "--- last simulator output ---\n" + String.Join("\n", lines, from, lines.Length - from);
        }

        private async Task WaitForOutput(string marker, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline && !Output().Contains(marker) && !m_simulator.HasExited)
                await Task.Delay(250);
        }

        private static string SetKey(string ini, string key, string value, bool quote = true)
        {
            string replacement = quote ? key + " = \"" + value + "\"" : key + " = " + value;
            string result = Regex.Replace(ini, @"^(\s*)" + Regex.Escape(key) + @"\s*=.*$", m => m.Groups[1].Value + replacement, RegexOptions.Multiline);

            if (ReferenceEquals(result, ini) || result == ini)
                throw new InvalidOperationException("Setting '" + key + "' not found in the sample configuration");

            return result;
        }

        private static void CopyDirectory(string source, string destination)
        {
            if (!Directory.Exists(source))
                return;

            Directory.CreateDirectory(destination);

            foreach (string file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);

            foreach (string directory in Directory.GetDirectories(source))
                CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }

        private static int FreeTcpPort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static int FreeUdpPort()
        {
            using (UdpClient client = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
                return ((IPEndPoint)client.Client.LocalEndPoint).Port;
        }
    }
}
