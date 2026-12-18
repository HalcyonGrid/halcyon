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
        private readonly OutputBuffer m_output = new OutputBuffer();
        private readonly Process m_process;

        public string Name { get; private set; }

        public bool HasExited { get { return m_process.HasExited; } }

        public int ExitCode { get { return m_process.ExitCode; } }

        public int Id { get { return m_process.Id; } }

        [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
        private static extern int kill(int pid, int signal);

        public const int SigTerm = 15;

        public const int SigInt = 2;

        /// <summary>Sends a signal to the process, as kill(2) does. Linux and macOS only.</summary>
        public void Signal(int signal)
        {
            Assert.That(kill(m_process.Id, signal), Is.EqualTo(0), "kill(" + m_process.Id + ", " + signal + ") failed");
        }

        /// <summary>Writes a line to the process's standard input (a console command).</summary>
        public void WriteLine(string line)
        {
            m_process.StandardInput.WriteLine(line);
            m_process.StandardInput.Flush();
        }

        /// <summary>Waits for the process to exit; true if it did within the time.</summary>
        public bool WaitForExit(TimeSpan timeout)
        {
            return m_process.WaitForExit((int)timeout.TotalMilliseconds);
        }

        /// <summary>The status of a GET of the URL, or null when nothing answered.</summary>
        public static async Task<int?> TryGetStatus(string url)
        {
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            {
                try
                {
                    using (HttpResponseMessage response = await client.GetAsync(url))
                        return (int)response.StatusCode;
                }
                catch (HttpRequestException)
                {
                    return null;
                }
                catch (TaskCanceledException)
                {
                    return null;
                }
            }
        }

        /// <summary>
        /// Polls until the process answers 200 on its readiness endpoint, or fails the test when it exits
        /// first or the time runs out. Every Halcyon process answers /health/ready (ADR 0028).
        /// </summary>
        public async Task WaitForReady(int port, TimeSpan timeout)
        {
            string url = "http://127.0.0.1:" + port + "/health/ready";
            DateTime deadline = DateTime.UtcNow + timeout;

            while (DateTime.UtcNow < deadline)
            {
                if (m_process.HasExited)
                    Assert.Fail(Name + " exited with code " + m_process.ExitCode + " during start-up.\n" + OutputTail());

                if (await TryGetStatus(url) == 200)
                    return;

                await Task.Delay(250);
            }

            Assert.Fail(Name + " was not ready (" + url + ") in time.\n" + OutputTail());
        }

        /// <param name="project">Project (and assembly) name, for example Halcyon.UserServer.</param>
        public ChildProcess(string project, string workingDirectory, params string[] arguments)
            : this(project, project, workingDirectory, arguments)
        {
        }

        /// <param name="project">Project name, which is its output folder, for example Halcyon.Aperture.</param>
        /// <param name="assembly">The assembly it builds, when that is not the project's name, for example aperture.</param>
        public ChildProcess(string project, string assembly, string workingDirectory, string[] arguments)
            : this(project, assembly, workingDirectory, arguments, null)
        {
        }

        /// <param name="environment">Environment variables to add for this process, or null.</param>
        public ChildProcess(string project, string assembly, string workingDirectory, string[] arguments, IDictionary<string, string> environment)
            : this(assembly, StartOfBuiltAssembly(project, assembly, workingDirectory, arguments, environment))
        {
        }

        /// <summary>
        /// A program that is not part of this build, run as it is (the apphost of a release's archive, brief 123 item A9: the earlier version the crossing harness stands beside region A), in the working directory given.
        /// </summary>
        /// <param name="name">What the process is called in a failure message.</param>
        /// <param name="executable">The program's file.</param>
        public static ChildProcess FromExecutable(string name, string executable, string workingDirectory, string[] arguments, IDictionary<string, string> environment = null)
        {
            Assert.That(File.Exists(executable), Is.True, "Program not found at " + executable);
            ProcessStartInfo start = StartInfo(executable, workingDirectory, environment);
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);
            return new ChildProcess(name, start);
        }

        private static ProcessStartInfo StartOfBuiltAssembly(string project, string assembly, string workingDirectory, string[] arguments, IDictionary<string, string> environment)
        {
            // .../artifacts/bin/Halcyon.IntegrationTests/<configuration>/ -> .../artifacts/bin/<project>/<configuration>/
            DirectoryInfo testOutput = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
            string dll = Path.Combine(testOutput.Parent.Parent.FullName, project, testOutput.Name, assembly + ".dll");

            Assert.That(File.Exists(dll), Is.True, "Build output not found at " + dll);

            ProcessStartInfo start = StartInfo(DotnetHost(), workingDirectory, environment);
            start.ArgumentList.Add(dll);
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);
            return start;
        }

        private static ProcessStartInfo StartInfo(string fileName, string workingDirectory, IDictionary<string, string> environment)
        {
            ProcessStartInfo start = new ProcessStartInfo(fileName)
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                // Redirected and never written to: a missing setting must fail, not wait for a prompt.
                RedirectStandardInput = true,
                UseShellExecute = false,
            };
            if (environment != null)
            {
                foreach (KeyValuePair<string, string> variable in environment)
                    start.Environment[variable.Key] = variable.Value;
            }
            return start;
        }

        private ChildProcess(string name, ProcessStartInfo start)
        {
            Name = name;
            m_process = new Process { StartInfo = start };
            m_process.OutputDataReceived += Collect;
            m_process.ErrorDataReceived += Collect;
            m_process.Start();
            m_process.BeginOutputReadLine();
            m_process.BeginErrorReadLine();
        }

        /// <summary>
        /// The <c>dotnet</c> that runs a child's assembly. This process is the test host: on Linux that is <c>dotnet</c> itself, but on Windows <c>dotnet test</c> runs the tests
        /// in <c>testhost.exe</c>, an apphost that cannot run another assembly (exit code 0x80008083), so the muxer is found next to the runtime this process runs on.
        /// </summary>
        internal static string DotnetHost()
        {
            string current = Environment.ProcessPath;
            if (string.Equals(Path.GetFileNameWithoutExtension(current), "dotnet", StringComparison.OrdinalIgnoreCase))
                return current;

            string fromBuild = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
            if (!string.IsNullOrEmpty(fromBuild) && File.Exists(fromBuild))
                return fromBuild;

            // <root>/shared/Microsoft.NETCore.App/<version>/ -> <root>/dotnet[.exe]
            string runtime = System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string root = Directory.GetParent(Directory.GetParent(Directory.GetParent(runtime).FullName).FullName).FullName;
            return Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        }

        private void Collect(object sender, DataReceivedEventArgs e)
        {
            if (e.Data == null)
                return;

            m_output.Add(e.Data);
        }

        public string Output()
        {
            return m_output.ToString();
        }

        /// <summary>
        /// Whether a whole line of the output matches (the pattern is anchored at both ends). A test that waits for something the process says waits for a line,
        /// not for some text anywhere in a copy of everything it has printed.
        /// </summary>
        public bool HasLine(System.Text.RegularExpressions.Regex pattern)
        {
            return m_output.HasLine(pattern);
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

        private static readonly object s_portGate = new object();

        // Every port this process has handed out, for the life of the process. The operating system is free to give a port back as soon as
        // its listener is closed, so two calls in a row (a viewer port and an internal port) could be told the same number.
        private static readonly HashSet<int> s_portsHandedOut = new HashSet<int>();

        /// <summary>
        /// A TCP port on the loopback address that nothing is listening on and that this process has not handed out before. For several ports
        /// at once use <see cref="FreeTcpPorts"/>. A port is free only until something else takes it: another test process can, which no
        /// helper in this process can prevent, so a test that fails with "address already in use" once in a long while is that.
        /// </summary>
        public static int FreeTcpPort()
        {
            return FreeTcpPorts(1)[0];
        }

        /// <summary>
        /// <paramref name="count"/> different free TCP ports, chosen while every listener is still open, so the operating system cannot hand one
        /// number out twice inside the call, and none that this process handed out in an earlier call. The listeners are closed on return.
        /// </summary>
        public static int[] FreeTcpPorts(int count)
        {
            if (count < 0)
                throw new ArgumentOutOfRangeException(nameof(count));

            lock (s_portGate)
            {
                List<TcpListener> held = new List<TcpListener>();
                try
                {
                    int[] ports = new int[count];
                    while (held.Count < count)
                    {
                        TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
                        listener.Start();
                        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                        if (!s_portsHandedOut.Add(port))
                        {
                            listener.Stop();
                            continue;
                        }

                        held.Add(listener);
                        ports[held.Count - 1] = port;
                    }

                    return ports;
                }
                finally
                {
                    foreach (TcpListener listener in held)
                        listener.Stop();
                }
            }
        }

        public static int FreeUdpPort()
        {
            using (UdpClient client = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
                return ((IPEndPoint)client.Client.LocalEndPoint).Port;
        }
    }
}
