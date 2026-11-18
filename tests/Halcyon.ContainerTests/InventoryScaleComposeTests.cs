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
    /// The scale overlay (deploy/compose/compose.inventory-scale.yaml, ADR 0032, ADR 0034, ADR inventory/0003 as amended): MySQL, the
    /// valkey service the two copies keep their registrations in, two copies of the inventory service and HAProxy in front of
    /// them (a viewer front, and a control front the regions send to), nothing else. It runs under a project name of its own and publishes the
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

            // Only the services the overlay is about: MySQL, the schema, the shared store, the two copies and the balancer.
            ProcessResult up = Compose(UpTimeLimit, "up", "--wait", "--quiet-pull", "mysql", "db-init-core", "valkey", "inventoryserver-1", "inventoryserver-2", "inventory-lb");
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

            foreach (string name in new[] { "inventoryserver-1", "inventoryserver-2", "inventory-lb", "valkey" })
                Assert.That(lines, Has.Some.EqualTo(name + " healthy"), ps.Output + "\n" + Logs(name));
            Assert.That(lines.Any(l => l.StartsWith("inventoryserver ")), Is.False, "the single copy is not part of this grid");
        }

        [Test, Order(2)]
        public async Task TheBalancerAnswersOnItsPublishedPortAndSendsRequestsToBothCopies()
        {
            // A copy that has just joined the rotation takes its share slowly (`slowstart` in haproxy.cfg: its weight grows from 0 to full over that time), and the two copies
            // join at different moments, so 40 requests sent as soon as both are healthy go about 9 to 31, which is the ramp and not a balancing fault. The share is measured
            // once both are at full weight, which the stats page says by the time since each last changed state.
            await WaitUntilBothCopiesAreAtFullWeight();
            Dictionary<string, int> before = ServedByCopy();

            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            {
                for (int i = 0; i < 40; i++)
                {
                    using (HttpResponseMessage unknown = await Unknown(client))
                        Assert.That((int)unknown.StatusCode, Is.EqualTo(404), "a capability nobody holds is a 404 from whichever copy answers");
                }
            }

            Dictionary<string, int> after = ServedByCopy();
            Dictionary<string, int> served = after.ToDictionary(p => p.Key, p => p.Value - before.GetValueOrDefault(p.Key));
            TestContext.Out.WriteLine("requests per copy: " + String.Join(", ", served.Select(p => p.Key + "=" + p.Value)));
            Assert.That(served.Keys, Is.EquivalentTo(new[] { "inventoryserver-1", "inventoryserver-2" }));
            Assert.That(served.Values, Has.All.GreaterThanOrEqualTo(10), "round-robin: 40 requests, both copies had a good share");
        }

        /// <summary>
        /// Waits until HAProxy has had each copy up for longer than the backend's <c>slowstart</c> (read from haproxy.cfg, so the wait follows the setting), so that both take an equal share.
        /// </summary>
        private async Task WaitUntilBothCopiesAreAtFullWeight()
        {
            string config = File.ReadAllText(Path.Combine(RepositoryRoot(), "deploy", "compose", "config", "inventory", "haproxy.cfg"));
            Match slowstart = Regex.Match(config, @"backend inventory\b[^\r\n]*[\s\S]*?default-server [^\r\n]*\bslowstart (\d+)s");
            Assert.That(slowstart.Success, Is.True, "haproxy.cfg gives the inventory backend a slowstart");
            int seconds = int.Parse(slowstart.Groups[1].Value);

            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(seconds + 60);
            Dictionary<string, (string Status, int SinceChange)> rows = null;
            while (DateTime.UtcNow < deadline)
            {
                rows = ServerRows();
                if (rows.Count == 2 && rows.Values.All(r => r.Status == "UP" && r.SinceChange > seconds))
                {
                    TestContext.Out.WriteLine("both copies up for more than the " + seconds + " s slowstart: " + String.Join(", ", rows.Select(p => p.Key + " " + p.Value.SinceChange + " s")));
                    return;
                }
                await Task.Delay(500);
            }
            Assert.Fail("the copies were not both at full weight in time: " + (rows == null ? "no stats" : String.Join(", ", rows.Select(p => p.Key + " " + p.Value.Status + " " + p.Value.SinceChange + " s"))));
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

        [Test, Order(4)]
        public async Task ACapabilityRegisteredThroughTheControlFrontIsAnsweredByBothCopiesAndSurvivesTheStoreRestartingAndIsRestoredByTheNextRenewal()
        {
            const string token = "halcyon-test-inventory-token";   // the compose file's throwaway
            string cap = Guid.NewGuid().ToString(), agent = Guid.NewGuid().ToString(), session = Guid.NewGuid().ToString();

            // The region's call: one URL, the balancer's control front (not published, so from inside the balancer's container).
            Assert.That(ControlCall("ADDCAP/" + token + "/" + cap + "/" + agent + "/" + session), Is.True, "ADDCAP through the control front\n" + Logs());

            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            {
                // Round-robin over two copies: 40 requests, and each copy had a good share of answers for a capability only one call registered.
                Dictionary<string, int> before = ServedByCopy();
                for (int i = 0; i < 40; i++)
                {
                    using (HttpResponseMessage known = await Fetch(client, cap))
                        Assert.That((int)known.StatusCode, Is.EqualTo(200), "any copy answers a capability one ADDCAP registered (the store, not fan-out)");
                }
                Dictionary<string, int> after = ServedByCopy();
                Assert.That(after["inventoryserver-1"] - before.GetValueOrDefault("inventoryserver-1"), Is.GreaterThanOrEqualTo(10));
                Assert.That(after["inventoryserver-2"] - before.GetValueOrDefault("inventoryserver-2"), Is.GreaterThanOrEqualTo(10));

                // The store restarts (its data is on a volume, appendonly): the copies reconnect and still know the capability.
                Assert.That(Run(TimeSpan.FromMinutes(2), "docker", "restart", ContainerOf("valkey")).ExitCode, Is.EqualTo(0));
                DateTime healthy = DateTime.UtcNow + TimeSpan.FromSeconds(60);
                while (DateTime.UtcNow < healthy && Run(TimeSpan.FromSeconds(30), "docker", "inspect", "--format", "{{.State.Health.Status}}", ContainerOf("valkey")).Output.Trim() != "healthy")
                    await Task.Delay(500);
                // Past registration_cache_seconds (5) and with the store answering again: a copy cannot still be serving from its cache or
                // from the stale rule, so a 200 now was read back from what the store kept across its restart (the append-only file).
                await Task.Delay(TimeSpan.FromSeconds(7));
                Assert.That(await Eventually(client, cap, 200, TimeSpan.FromSeconds(90)), Is.True, "the capability is served again after the store restarted\n" + Logs("inventoryserver-1"));

                // The store comes back empty (a lost volume, a managed server that was replaced): until the next renewal a copy that has
                // let its cache lapse answers 404, and the renewal, which is the same ADDCAP, brings it back.
                ProcessResult flush = Run(TimeSpan.FromSeconds(30), "docker", "exec", ContainerOf("valkey"), "valkey-cli", "--no-auth-warning", "flushall");
                Assert.That(flush.ExitCode, Is.EqualTo(0), flush.Output);
                Assert.That(await Eventually(client, cap, 404, TimeSpan.FromSeconds(30)), Is.True, "the empty store is noticed once the copies' caches lapse");
                Assert.That(ControlCall("ADDCAP/" + token + "/" + cap + "/" + agent + "/" + session), Is.True, "the region's renewal");
                Assert.That(await Eventually(client, cap, 200, TimeSpan.FromSeconds(30)), Is.True, "restored by the next renewal and nothing else");

                // And a removal through the control front ends it on both copies, within the cache's five seconds.
                Assert.That(ControlCall("REMCAP/" + token + "/" + cap), Is.True);
                Assert.That(await Eventually(client, cap, 404, TimeSpan.FromSeconds(30)), Is.True, "REMCAP through the front, honoured by both copies");
            }

            // The balancer's log carries none of it: not the token, not the capability, agent or session (the control front does not log, the
            // viewer front logs without the request line).
            string log = Logs("inventory-lb");
            foreach (string secret in new[] { token, cap, agent, session })
                Assert.That(log, Does.Not.Contain(secret), "the balancer logged a credential-grade value");
        }

        [Test, Order(5)]
        public void TheControlFrontRefusesAWrongTokenAsTheServiceDoesAndIsNotPublished()
        {
            string lb = ContainerOf("inventory-lb");
            string cap = Guid.NewGuid().ToString(), agent = Guid.NewGuid().ToString(), session = Guid.NewGuid().ToString();
            string path = "/CAPS/INV/ADDCAP/not-the-token/" + cap + "/" + agent + "/" + session;

            // From inside the balancer's container: through the control front, and straight to a copy's internal port.
            ProcessResult viaFront = Run(TimeSpan.FromSeconds(30), "docker", "exec", lb, "wget", "-S", "-q", "-O", "-", "http://127.0.0.1:8005" + path);
            ProcessResult direct = Run(TimeSpan.FromSeconds(30), "docker", "exec", lb, "wget", "-S", "-q", "-O", "-", "http://inventoryserver-1:8005" + path);
            Assert.That(viaFront.ExitCode, Is.Not.EqualTo(0));
            Assert.That(Regex.Match(viaFront.Output, @"HTTP/1\.\d (\d+)").Groups[1].Value, Is.EqualTo("400"), viaFront.Output);
            Assert.That(Regex.Match(viaFront.Output, @"HTTP/1\.\d (\d+)").Groups[1].Value, Is.EqualTo(Regex.Match(direct.Output, @"HTTP/1\.\d (\d+)").Groups[1].Value),
                "the front answers a wrong token as the service does: " + direct.Output);
            Assert.That(viaFront.Output, Does.Not.Contain(session), "nothing is echoed");

            // Only the viewer port is published on the host.
            string ports = Run(TimeSpan.FromSeconds(30), "docker", "port", lb).Output;
            Assert.That(ports, Does.Contain("8004/tcp"));
            Assert.That(ports, Does.Not.Contain("8005"), "the control front is not published: " + ports);
        }

        /// <summary>Waits until ten requests in a row all answer the status, so that both copies agree.</summary>
        private async Task<bool> Eventually(HttpClient client, string cap, int status, TimeSpan within)
        {
            DateTime deadline = DateTime.UtcNow + within;
            while (DateTime.UtcNow < deadline)
            {
                bool all = true;
                for (int i = 0; i < 10 && all; i++)
                {
                    try
                    {
                        using (HttpResponseMessage response = await Fetch(client, cap))
                            all = (int)response.StatusCode == status;
                    }
                    catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException)
                    {
                        all = false;
                    }
                }
                if (all)
                    return true;
                await Task.Delay(500);
            }
            return false;
        }

        /// <summary>A GET to the balancer's control front, from inside the balancer's container (the front is not published).</summary>
        private bool ControlCall(string path)
        {
            ProcessResult call = Run(TimeSpan.FromSeconds(30), "docker", "exec", ContainerOf("inventory-lb"), "wget", "-q", "-O", "/dev/null", "http://127.0.0.1:8005/CAPS/INV/" + path);
            return call.ExitCode == 0;
        }

        #region Docker

        private Task<HttpResponseMessage> Unknown(HttpClient client)
        {
            return Fetch(client, Guid.NewGuid().ToString());
        }

        private Task<HttpResponseMessage> Fetch(HttpClient client, string capability)
        {
            return client.PostAsync("http://127.0.0.1:" + m_port + "/CAPS/INV/" + capability + "/FetchInventory2",
                new StringContent("<llsd><map><key>items</key><array/></map></llsd>", Encoding.UTF8, "application/llsd+xml"));
        }

        /// <summary>HAProxy's own count of the requests each server answered (its stats page, inside its container).</summary>
        private Dictionary<string, int> ServedByCopy()
        {
            return ServerColumns("stot").ToDictionary(p => p.Key, p => int.Parse(p.Value[0]));
        }

        /// <summary>HAProxy's status and the seconds since it last changed, for each copy in the viewers' backend.</summary>
        private Dictionary<string, (string Status, int SinceChange)> ServerRows()
        {
            return ServerColumns("status", "lastchg").ToDictionary(p => p.Key, p => (p.Value[0], int.Parse(p.Value[1])));
        }

        /// <summary>The named columns of HAProxy's stats CSV for each copy in the `inventory` backend (the viewers' one).</summary>
        private Dictionary<string, string[]> ServerColumns(params string[] names)
        {
            ProcessResult stats = Run(TimeSpan.FromSeconds(30), "docker", "exec", ContainerOf("inventory-lb"), "wget", "-q", "-O", "-", "http://127.0.0.1:8404/stats;csv");
            Assert.That(stats.ExitCode, Is.EqualTo(0), stats.Output);

            Dictionary<string, string[]> served = new Dictionary<string, string[]>();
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
                served[columns[1]] = names.Select(n => columns[Array.IndexOf(header, n)]).ToArray();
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
