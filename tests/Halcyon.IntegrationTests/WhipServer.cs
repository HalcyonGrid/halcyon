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
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// A real WHIP asset server (the C++ whip-server, built from its public repository) in a
    /// container, for the whole test run.
    ///
    /// The image is built with the docker CLI and tagged by the content of what it is built from,
    /// so the compile happens once and every later run finds it in the layer cache. The sources
    /// (whip/Dockerfile, whip/whip.cfg) are shared with Chattel's own integration tests, which
    /// use the same tag, so there is one image on a machine. The image is left in place on purpose;
    /// `docker rmi` the tag to force a rebuild.
    /// </summary>
    [SetUpFixture]
    public class WhipServer
    {
        public const string Password = "chattel-integration-only";

        private const int Port = 32700;

        private static IContainer s_container;

        public static string Host { get { return s_container.Hostname; } }

        public static int MappedPort { get { return s_container.GetMappedPublicPort(Port); } }

        /// <summary>The form that goes in [Network] asset_server_url.</summary>
        public static string Url
        {
            get { return "whip://" + Password + "@" + Host + ":" + MappedPort; }
        }

        [OneTimeSetUp]
        public async Task StartServer()
        {
            using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10)))
            {
                string tag = await BuildImage(Path.Combine(AppContext.BaseDirectory, "whip"), timeout.Token);

                s_container = new ContainerBuilder(tag)
                    .WithPortBinding(Port, true)
                    .WithLabel("halcyon.integration-tests", "whip")
                    .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(Port))
                    .Build();

                await s_container.StartAsync(timeout.Token);
            }
        }

        [OneTimeTearDown]
        public async Task StopServer()
        {
            if (s_container != null)
                await s_container.DisposeAsync();
        }

        public static async Task<string> Logs()
        {
            (string stdout, string stderr) = await s_container.GetLogsAsync();
            return stdout + stderr;
        }

        private static async Task<string> BuildImage(string directory, CancellationToken token)
        {
            string hash = Convert.ToHexString(SHA256.HashData(
                File.ReadAllBytes(Path.Combine(directory, "Dockerfile"))
                    .Concat(File.ReadAllBytes(Path.Combine(directory, "whip.cfg"))).ToArray()))[..12].ToLowerInvariant();
            string tag = "chattel-whip-integration:" + hash;

            System.Diagnostics.ProcessStartInfo start = new System.Diagnostics.ProcessStartInfo("docker")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string argument in new[] { "build", "--tag", tag, directory })
                start.ArgumentList.Add(argument);

            using (System.Diagnostics.Process process = System.Diagnostics.Process.Start(start))
            {
                Task<string> output = process.StandardOutput.ReadToEndAsync(token);
                Task<string> errors = process.StandardError.ReadToEndAsync(token);
                await process.WaitForExitAsync(token);
                if (process.ExitCode != 0)
                    throw new InvalidOperationException("docker build of the WHIP server failed:\n" + await output + await errors);
            }

            return tag;
        }
    }
}
