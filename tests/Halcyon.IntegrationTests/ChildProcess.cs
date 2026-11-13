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
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// One of the built Halcyon executables (the simulator or a grid server) running as a child
    /// process in its own working directory, with its output collected so that a failing test can
    /// show the end of it.
    /// </summary>
    public sealed class ChildProcess : IDisposable
    {
        private readonly StringBuilder m_output = new StringBuilder();
        private readonly Process m_process;

        public string Name { get; private set; }

        public bool HasExited { get { return m_process.HasExited; } }

        public int ExitCode { get { return m_process.ExitCode; } }

        /// <param name="project">Project (and assembly) name, for example Halcyon.UserServer.</param>
        public ChildProcess(string project, string workingDirectory, params string[] arguments)
            : this(project, project, workingDirectory, arguments)
        {
        }

        /// <param name="project">Project name, which is its output folder, for example Halcyon.Aperture.</param>
        /// <param name="assembly">The assembly it builds, when that is not the project's name, for example aperture.</param>
        public ChildProcess(string project, string assembly, string workingDirectory, string[] arguments)
        {
            Name = assembly;

            // .../artifacts/bin/Halcyon.IntegrationTests/<configuration>/ -> .../artifacts/bin/<project>/<configuration>/
            DirectoryInfo testOutput = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
            string dll = Path.Combine(testOutput.Parent.Parent.FullName, project, testOutput.Name, assembly + ".dll");

            Assert.That(File.Exists(dll), Is.True, "Build output not found at " + dll);

            ProcessStartInfo start = new ProcessStartInfo(Environment.ProcessPath)
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                // Redirected and never written to: a missing setting must fail, not wait for a prompt.
                RedirectStandardInput = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add(dll);
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);

            m_process = new Process { StartInfo = start };
            m_process.OutputDataReceived += Collect;
            m_process.ErrorDataReceived += Collect;
            m_process.Start();
            m_process.BeginOutputReadLine();
            m_process.BeginErrorReadLine();
        }

        private void Collect(object sender, DataReceivedEventArgs e)
        {
            if (e.Data == null)
                return;

            lock (m_output)
                m_output.AppendLine(e.Data);
        }

        public string Output()
        {
            lock (m_output)
                return m_output.ToString();
        }

        public string OutputTail()
        {
            string[] lines = Output().Split('\n');
            int from = Math.Max(0, lines.Length - 60);
            return "--- last " + Name + " output ---\n" + String.Join("\n", lines, from, lines.Length - from);
        }

        public async Task WaitForOutput(string marker, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline && !Output().Contains(marker) && !m_process.HasExited)
                await Task.Delay(250);
        }

        /// <summary>
        /// Polls until the process answers an HTTP GET with any status, or fails the test when it
        /// exits first or the time runs out.
        /// </summary>
        public async Task WaitForHttp(string url, TimeSpan timeout)
        {
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            {
                DateTime deadline = DateTime.UtcNow + timeout;

                while (DateTime.UtcNow < deadline)
                {
                    if (m_process.HasExited)
                        Assert.Fail(Name + " exited with code " + m_process.ExitCode + " during start-up.\n" + OutputTail());

                    try
                    {
                        using (await client.GetAsync(url))
                            return;
                    }
                    catch (HttpRequestException)
                    {
                    }
                    catch (TaskCanceledException)
                    {
                    }

                    await Task.Delay(500);
                }
            }

            Assert.Fail(Name + " did not answer " + url + " in time.\n" + OutputTail());
        }

        public void Dispose()
        {
            try
            {
                if (!m_process.HasExited)
                    m_process.Kill(true);
                m_process.WaitForExit(10000);
            }
            catch (InvalidOperationException)
            {
            }

            m_process.Dispose();
        }

        public static int FreeTcpPort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        public static int FreeUdpPort()
        {
            using (UdpClient client = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
                return ((IPEndPoint)client.Client.LocalEndPoint).Port;
        }
    }
}
