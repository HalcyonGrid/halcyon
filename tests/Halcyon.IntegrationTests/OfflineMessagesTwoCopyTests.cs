using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Halcyon.IntegrationTests.Viewer;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Two copies of the offline message service as real processes behind a round-robin proxy that keeps no affinity (ADR 0032, ADR 0033
    /// point 4, brief 37 stage 1 item 5): what a balancer makes of them. At stage 1 the service is empty, so the test is of the host:
    /// every copy answers <c>GET /offline/v1/status</c> to the token and refuses everything else the same way, both are reached, the
    /// proxy carries the <c>Authorization</c> header through, one copy going away leaves the other answering, and both stop with exit code
    /// 0 on SIGTERM. Stage 2 adds the claim protocol to this fixture (two copies over one MySQL).
    /// </summary>
    [TestFixture]
    public class OfflineMessagesTwoCopyTests
    {
        private const string Token = "offline-two-copies-test-token";

        private sealed class Copy : IDisposable
        {
            public ChildProcess Process;
            public int Port;
            public string Directory;

            public string Url { get { return "http://127.0.0.1:" + Port; } }

            public void Dispose()
            {
                Process?.Dispose();
                if (Directory != null && System.IO.Directory.Exists(Directory))
                {
                    try { System.IO.Directory.Delete(Directory, true); } catch (IOException) { }
                }
            }
        }

        private readonly List<Copy> m_copies = new List<Copy>();
        private Copy m_a, m_b;
        private RoundRobinProxy m_proxy;

        private async Task<Copy> StartCopy()
        {
            Copy copy = new Copy
            {
                Port = ChildProcess.FreeTcpPort(),
                Directory = Path.Combine(Path.GetTempPath(), "halcyon-offline-scale-" + Guid.NewGuid().ToString("N")),
            };
            System.IO.Directory.CreateDirectory(copy.Directory);

            string config = Path.Combine(copy.Directory, "offlinemessages.toml");
            File.WriteAllText(config,
                "[OfflineMessages]\n" +
                "listen_address = \"127.0.0.1\"\n" +
                "port = " + copy.Port + "\n");

            // The token and the connection string are secrets: from the environment, as a container gets them, and never from the settings file.
            copy.Process = new ChildProcess("Halcyon.OfflineMessages", "Halcyon.OfflineMessages", copy.Directory, new[] { "-config=" + config },
                new Dictionary<string, string>
                {
                    { "HALCYON__OFFLINEMESSAGES__TOKEN", Token },
                    { "HALCYON__OFFLINEMESSAGES__CORE_CONNECTION_STRING", HalcyonDatabase.CoreConnectionString },
                });
            m_copies.Add(copy);
            await copy.Process.WaitForReady(copy.Port, TimeSpan.FromSeconds(60));
            return copy;
        }

        [SetUp]
        public async Task TwoCopiesBehindAProxy()
        {
            m_a = await StartCopy();
            m_b = await StartCopy();
            m_proxy = new RoundRobinProxy(ChildProcess.FreeTcpPort(), m_a.Url, m_b.Url);
        }

        [TearDown]
        public void StopThem()
        {
            m_proxy?.Dispose();
            foreach (Copy copy in m_copies)
                copy.Dispose();
            m_copies.Clear();
        }

        private static async Task<HttpResponseMessage> Get(string url, string token)
        {
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) })
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (token != null)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                return await client.SendAsync(request);
            }
        }

        [Test]
        public async Task BothCopiesAnswerTheStatusToTheTokenThroughTheProxy()
        {
            for (int i = 0; i < 10; i++)
            {
                using (HttpResponseMessage response = await Get(m_proxy.Url + "/offline/v1/status", Token))
                {
                    Assert.That((int)response.StatusCode, Is.EqualTo(200), "request " + i);
                    Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("{\"service\":\"offline-messages\",\"contract\":1}"));
                }
            }

            int[] served = m_proxy.Served;
            Assert.That(served[0], Is.GreaterThan(0), "copy A was reached");
            Assert.That(served[1], Is.GreaterThan(0), "copy B was reached");
        }

        [Test]
        public async Task EveryCopyRefusesACallWithoutTheTokenOrWithAWrongOneIdentically()
        {
            string[] bodies = new string[6];
            for (int i = 0; i < 6; i++)
            {
                using (HttpResponseMessage response = await Get(m_proxy.Url + "/offline/v1/status", i % 2 == 0 ? null : "a-token-that-is-not-the-grids"))
                {
                    Assert.That((int)response.StatusCode, Is.EqualTo(401), "request " + i);
                    bodies[i] = await response.Content.ReadAsStringAsync();
                }
            }

            Assert.That(bodies.Distinct().Count(), Is.EqualTo(1), "one answer for every refusal, from either copy");
            Assert.That(m_proxy.Served.All(n => n > 0), Is.True, "both copies refused something");
        }

        [Test]
        public async Task TheHealthEndpointsAreReachableThroughTheProxyWithoutTheToken()
        {
            for (int i = 0; i < 4; i++)
            {
                using (HttpResponseMessage response = await Get(m_proxy.Url + "/health/ready", null))
                {
                    Assert.That((int)response.StatusCode, Is.EqualTo(200));
                    Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("{\"status\":\"Healthy\"}"));
                }
            }
        }

        [Test]
        public async Task OneCopyGoingAwayLeavesTheOtherAnsweringAndBothStopCleanlyOnSigterm()
        {
            if (OperatingSystem.IsWindows())
                Assert.Ignore("SIGTERM is sent with kill(2).");

            m_a.Process.Signal(ChildProcess.SigTerm);
            Assert.That(m_a.Process.WaitForExit(TimeSpan.FromSeconds(20)), Is.True, m_a.Process.OutputTail());
            Assert.That(m_a.Process.ExitCode, Is.EqualTo(0), m_a.Process.OutputTail());

            // The proxy skips a copy that refuses the connection, as a balancer does, so nothing fails.
            for (int i = 0; i < 6; i++)
            {
                using (HttpResponseMessage response = await Get(m_proxy.Url + "/offline/v1/status", Token))
                    Assert.That((int)response.StatusCode, Is.EqualTo(200), "request " + i + " with copy A gone");
            }

            m_b.Process.Signal(ChildProcess.SigTerm);
            Assert.That(m_b.Process.WaitForExit(TimeSpan.FromSeconds(20)), Is.True, m_b.Process.OutputTail());
            Assert.That(m_b.Process.ExitCode, Is.EqualTo(0), m_b.Process.OutputTail());
        }
    }
}
