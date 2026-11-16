using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using static Halcyon.ContainerTests.Processes;

namespace Halcyon.ContainerTests
{
    /// <summary>
    /// The scale overlay (deploy/compose/compose.inventory-scale.yaml, ADR 0032, ADR inventory/0003): MySQL, two copies of the
    /// inventory service and HAProxy in front of them, nothing else. It runs under a project name of its own and publishes the
    /// balancer on a free port (HALCYON_INVENTORY_PORT), so it can run while another grid holds 8004 and the other default ports.
    /// Both copies answer through the balancer; a copy that is stopped leaves the rotation before it closes, so not one
    /// request fails; it exits 0 after its drain.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class InventoryScaleComposeTests
    {
        private static readonly TimeSpan UpTimeLimit = TimeSpan.FromMinutes(10);

        private string m_project;
        private string[] m_files;
        private int m_port;
        private string m_savedPort;

        [OneTimeSetUp]
        public void BringUpTheCopiesAndTheBalancer()
        {
            string compose = Path.Combine(RepositoryRoot(), "deploy", "compose");
            m_files = new[] { Path.Combine(compose, "compose.yaml"), Path.Combine(compose, "compose.inventory-scale.yaml") };
            foreach (string file in m_files)
                Assert.That(File.Exists(file), Is.True, "Not found: " + file);

            m_project = "halcyon-ct-inv-" + Guid.NewGuid().ToString("N").Substring(0, 8);

            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            m_port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            m_savedPort = Environment.GetEnvironmentVariable("HALCYON_INVENTORY_PORT");
            Environment.SetEnvironmentVariable("HALCYON_INVENTORY_PORT", m_port.ToString());

            // Only the services the overlay is about: MySQL, the schema, the two copies and the balancer.
            ProcessResult up = Compose(UpTimeLimit, "up", "--wait", "--quiet-pull", "mysql", "db-init-core", "inventoryserver-1", "inventoryserver-2", "inventory-lb");
            Assert.That(up.ExitCode, Is.EqualTo(0),
                "docker compose up --wait failed (are the images built with `mise run images:build`?)\n" + up.Output + "\n" + Logs());
        }

        [OneTimeTearDown]
        public void TakeDown()
        {
            if (m_project != null)
                Compose(TimeSpan.FromMinutes(3), "down", "--volumes", "--remove-orphans");
            Environment.SetEnvironmentVariable("HALCYON_INVENTORY_PORT", m_savedPort);
        }

        [Test, Order(1)]
        public void BothCopiesAndTheBalancerAreHealthyAndTheSingleCopyIsNotStarted()
        {
            ProcessResult ps = Compose(TimeSpan.FromSeconds(30), "ps", "-a", "--format", "{{.Service}} {{.Health}}");
            string[] lines = ps.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => Regex.Replace(l, "\u001b\\[[0-9;?]*[A-Za-z]", "").Trim()).ToArray();

            foreach (string name in new[] { "inventoryserver-1", "inventoryserver-2", "inventory-lb" })
                Assert.That(lines, Has.Some.EqualTo(name + " healthy"), ps.Output + "\n" + Logs(name));
            Assert.That(lines.Any(l => l.StartsWith("inventoryserver ")), Is.False, "the single copy is not part of this grid");
        }

        [Test, Order(2)]
        public async Task TheBalancerAnswersOnItsPublishedPortAndSendsRequestsToBothCopies()
        {
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            {
                for (int i = 0; i < 40; i++)
                {
                    using (HttpResponseMessage unknown = await Unknown(client))
                        Assert.That((int)unknown.StatusCode, Is.EqualTo(404), "a capability nobody holds is a 404 from whichever copy answers");
                }
            }

            Dictionary<string, int> served = ServedByCopy();
            TestContext.Out.WriteLine("requests per copy: " + String.Join(", ", served.Select(p => p.Key + "=" + p.Value)));
            Assert.That(served.Keys, Is.EquivalentTo(new[] { "inventoryserver-1", "inventoryserver-2" }));
            Assert.That(served.Values, Has.All.GreaterThanOrEqualTo(10), "round-robin: 40 requests, both copies had a good share");
        }

        [Test, Order(3)]
        public async Task ACopyThatIsStoppedLeavesTheRotationBeforeItClosesSoNoRequestFailsAndItExitsCleanly()
        {
            string container = ContainerOf("inventoryserver-1");
            int failures = 0, answered = 0;
            string firstFailure = null;
            using (CancellationTokenSource stop = new CancellationTokenSource())
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            {
                Task load = Task.Run(async () =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        try
                        {
                            using (HttpResponseMessage response = await Unknown(client))
                            {
                                if ((int)response.StatusCode == 404)
                                    Interlocked.Increment(ref answered);
                                else
                                {
                                    Interlocked.Increment(ref failures);
                                    Interlocked.CompareExchange(ref firstFailure, "status " + (int)response.StatusCode, null);
                                }
                            }
                        }
                        catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException)
                        {
                            Interlocked.Increment(ref failures);
                            Interlocked.CompareExchange(ref firstFailure, e.GetType().Name, null);
                        }
                        await Task.Delay(25);
                    }
                });

                Stopwatch stopwatch = Stopwatch.StartNew();
                ProcessResult stopped = Run(TimeSpan.FromMinutes(2), "docker", "stop", "--timeout", "30", container);
                stopwatch.Stop();
                Assert.That(stopped.ExitCode, Is.EqualTo(0), stopped.Output);

                await Task.Delay(1500);   // load for a moment after it has gone
                stop.Cancel();
                await load;

                ProcessResult inspect = Run(TimeSpan.FromSeconds(30), "docker", "inspect", "--format", "{{.State.ExitCode}} {{.State.Status}}", container);
                Assert.That(inspect.Output.Trim(), Is.EqualTo("0 exited"), Logs("inventoryserver-1"));
                Assert.That(stopwatch.Elapsed, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(4.5)), "it kept serving for its 5-second drain before it stopped");
                Assert.That(answered, Is.GreaterThan(50));
                Assert.That(failures, Is.EqualTo(0), "no request failed while a copy was stopped: " + firstFailure);
                TestContext.Out.WriteLine("stopped in {0:0.0} s; {1} requests answered, {2} failed", stopwatch.Elapsed.TotalSeconds, answered, failures);
            }

            // It comes back, passes its health check, and takes its share again.
            Assert.That(Compose(TimeSpan.FromMinutes(3), "up", "--wait", "inventoryserver-1").ExitCode, Is.EqualTo(0), Logs("inventoryserver-1"));
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            bool back = false;
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            {
                int before = ServedByCopy().GetValueOrDefault("inventoryserver-1");
                while (DateTime.UtcNow < deadline && !back)
                {
                    using (await Unknown(client)) { }
                    back = ServedByCopy().GetValueOrDefault("inventoryserver-1") > before;
                    await Task.Delay(500);
                }
            }
            Assert.That(back, Is.True, "the restarted copy rejoined the rotation within a minute\n" + Logs("inventory-lb"));
        }

        #region Docker

        private Task<HttpResponseMessage> Unknown(HttpClient client)
        {
            return client.PostAsync("http://127.0.0.1:" + m_port + "/CAPS/INV/" + Guid.NewGuid() + "/FetchInventory2",
                new StringContent("<llsd><map/></llsd>", Encoding.UTF8, "application/llsd+xml"));
        }

        /// <summary>HAProxy's own count of the requests each server answered (its stats page, inside its container).</summary>
        private Dictionary<string, int> ServedByCopy()
        {
            ProcessResult stats = Run(TimeSpan.FromSeconds(30), "docker", "exec", ContainerOf("inventory-lb"), "wget", "-q", "-O", "-", "http://127.0.0.1:8404/stats;csv");
            Assert.That(stats.ExitCode, Is.EqualTo(0), stats.Output);

            Dictionary<string, int> served = new Dictionary<string, int>();
            string[] header = null;
            foreach (string line in stats.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] columns = line.TrimEnd('\r').Split(',');
                if (line.StartsWith("#"))
                {
                    header = columns;
                    continue;
                }
                if (header == null || columns.Length < header.Length - 1 || columns[0] != "inventory" || !columns[1].StartsWith("inventoryserver-"))
                    continue;
                served[columns[1]] = int.Parse(columns[Array.IndexOf(header, "stot")]);
            }
            return served;
        }

        private ProcessResult Compose(TimeSpan limit, params string[] arguments)
        {
            List<string> all = new List<string> { "compose", "-p", m_project };
            foreach (string file in m_files)
            {
                all.Add("-f");
                all.Add(file);
            }
            all.AddRange(arguments);
            return Run(limit, "docker", all.ToArray());
        }

        private string Logs(string service = null)
        {
            ProcessResult logs = service == null
                ? Compose(TimeSpan.FromMinutes(1), "logs", "--no-color", "--tail", "200")
                : Compose(TimeSpan.FromMinutes(1), "logs", "--no-color", "--tail", "200", service);
            return Regex.Replace(logs.Output, "\u001b\\[[0-9;?]*[A-Za-z]", string.Empty);
        }

        private string ContainerOf(string service)
        {
            return Compose(TimeSpan.FromSeconds(30), "ps", "-a", "-q", service).Output.Trim();
        }

        #endregion
    }
}
