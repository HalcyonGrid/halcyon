using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Halcyon.IntegrationTests.Viewer;
using NUnit.Framework;
using static Halcyon.IntegrationTests.OfflineTestSupport;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Two copies of the offline message service as real processes behind a round-robin proxy that keeps no affinity (ADR 0032, ADR 0033
    /// point 4, brief 37 stage 1 item 5): what a balancer makes of them. At stage 1 the service is empty, so the test is of the host:
    /// every copy answers <c>GET /offline/v1/status</c> to the token and refuses everything else the same way, both are reached, the
    /// proxy carries the <c>Authorization</c> header through, one copy going away leaves the other answering, and both stop with exit code
    /// 0 on SIGTERM. Stage 2 adds the claim protocol (the ADR 0032 test): two copies over one MySQL, 50 concurrent claims for one agent hand out every
    /// message exactly once, two copies storing against a cap, two copies purging at once, and a copy killed between its claim and its acknowledgement.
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

        private async Task<Copy> StartCopy(IDictionary<string, string> settings = null)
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
            Dictionary<string, string> environment = new Dictionary<string, string>
            {
                { "HALCYON__OFFLINEMESSAGES__TOKEN", Token },
                { "HALCYON__OFFLINEMESSAGES__CORE_CONNECTION_STRING", HalcyonDatabase.CoreConnectionString },
            };
            foreach (KeyValuePair<string, string> setting in settings ?? new Dictionary<string, string>())
                environment["HALCYON__OFFLINEMESSAGES__" + setting.Key.ToUpperInvariant()] = setting.Value;
            copy.Process = new ChildProcess("Halcyon.OfflineMessages", "Halcyon.OfflineMessages", copy.Directory, new[] { "-config=" + config }, environment);
            m_copies.Add(copy);
            await copy.Process.WaitForReady(copy.Port, TimeSpan.FromSeconds(60));
            return copy;
        }

        /// <summary>Two copies of the service over the one MySQL, behind a balancer that keeps no affinity, with the given settings (key = value of <c>[OfflineMessages]</c>).</summary>
        private async Task TwoCopiesBehindAProxy(IDictionary<string, string> settings = null)
        {
            m_a = await StartCopy(settings);
            m_b = await StartCopy(settings);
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
            await TwoCopiesBehindAProxy();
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
            await TwoCopiesBehindAProxy();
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
            await TwoCopiesBehindAProxy();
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
            await TwoCopiesBehindAProxy();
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

        // stage 2: the claim protocol over two copies and one MySQL (ADR 0032)

        private static async Task<(int Status, string Body)> Post(string baseUrl, string path, JsonNode body)
        {
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) })
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, baseUrl + path))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
                request.Content = new StringContent(body.ToJsonString(), new UTF8Encoding(false), "application/json");
                using (HttpResponseMessage response = await client.SendAsync(request))
                    return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
            }
        }

        /// <summary>Messages for one agent, straight into the table, in one statement (the toolkit's columns and the service's expiry).</summary>
        private static void InsertMessages(string agent, int count, string expiry)
        {
            Sql("SET SESSION cte_max_recursion_depth = 100000");
            using (MySqlConnector.MySqlConnection connection = new MySqlConnector.MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                new MySqlConnector.MySqlCommand("SET SESSION cte_max_recursion_depth = 100000", connection).ExecuteNonQuery();
                using (MySqlConnector.MySqlCommand insert = new MySqlConnector.MySqlCommand(
                    "INSERT INTO offlines (fromAgentId, fromAgentName, toAgentId, dialogVal, fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket, parentEstateId, regionId, messageTimestamp, offlineVal, expiresAt) " +
                    "WITH RECURSIVE n AS (SELECT 1 AS i UNION ALL SELECT i + 1 FROM n WHERE i < " + count + ") " +
                    "SELECT UUID(), 'Bulk', '" + agent + "', 0, 'false', CONCAT('message ', i), UUID(), '1', '2', '3', 'AAAA', 1, UUID(), UNIX_TIMESTAMP(), 0, " + expiry + " FROM n", connection))
                    insert.ExecuteNonQuery();
            }
        }

        [Test]
        public async Task FiftyConcurrentClaimsForOneAgentThroughTwoCopiesReturnEveryMessageExactlyOnce()
        {
            await TwoCopiesBehindAProxy(new Dictionary<string, string> { { "claim_batch", "10" } });
            string agent = CreateAccount();
            InsertMessages(agent, 100, "UNIX_TIMESTAMP() + 86400");

            var replies = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Post(m_proxy.Url, "/offline/v1/claim", new JsonObject { ["agentId"] = agent })));

            Assert.That(replies.Select(r => r.Status), Is.All.EqualTo(200), "no 500 and no 503: a deadlock is retried inside the service\n" + m_a.Process.OutputTail() + m_b.Process.OutputTail());
            long[] ids = replies.SelectMany(r => JsonNode.Parse(r.Body)["messages"].AsArray().Select(m => m["id"].GetValue<long>())).ToArray();
            Assert.That(ids, Has.Length.EqualTo(100), "every message was handed out");
            Assert.That(ids.Distinct().Count(), Is.EqualTo(100), "and none of them twice: the claim sets are disjoint");
            Assert.That(Rows(agent), Is.EqualTo(100), "a claim deletes nothing");
            Assert.That(m_proxy.Served.All(n => n > 0), Is.True, "both copies took part");
        }

        [Test]
        public async Task TwoCopiesStoringAtOnceAgainstACapOfTenKeepToTheBoundTheDocsState()
        {
            // H4: the caps are a bound, not a lock. A store counts what is waiting and then inserts, so it can overshoot by the stores for the same recipient that
            // are in flight at that moment: here 10 at a time through two copies, so at most 9 more than the cap. The single-statement form was tried first and is
            // strict, but its shared locks deadlock under a burst (the retry runs out and the sender gets a 503): see ADR offline-messages/0001.
            const int Cap = 10, InFlight = 10, Waves = 10;
            await TwoCopiesBehindAProxy(new Dictionary<string, string> { { "max_per_agent", Cap.ToString() }, { "max_per_sender_per_hour", "1000" } });
            string agent = CreateAccount();
            List<(int Status, string Body)> replies = new List<(int Status, string Body)>();

            for (int wave = 0; wave < Waves; wave++)
                replies.AddRange(await Task.WhenAll(Enumerable.Range(0, InFlight).Select(_ => Post(m_proxy.Url, "/offline/v1/store", Message(agent)))));

            Assert.That(replies.Select(r => r.Status), Is.All.EqualTo(200), "no 503: a plain INSERT never deadlocks\n" + m_a.Process.OutputTail() + m_b.Process.OutputTail());
            int stored = replies.Count(r => JsonNode.Parse(r.Body)["stored"].GetValue<bool>());
            Assert.That(Rows(agent), Is.EqualTo(stored), "what was reported stored is what is there");
            Assert.That(stored, Is.GreaterThanOrEqualTo(Cap));
            Assert.That(stored, Is.LessThanOrEqualTo(Cap + InFlight - 1), "the bound: the cap plus the stores in flight, less the one that saw it full");
            Assert.That(replies.Where(r => !JsonNode.Parse(r.Body)["stored"].GetValue<bool>()).Select(r => JsonNode.Parse(r.Body)["reason"].GetValue<string>()), Is.All.EqualTo("mailbox_full"));
            Assert.That(m_proxy.Served.All(n => n > 0), Is.True, "both copies took part");
        }

        [Test]
        public async Task AHundredStoresAtOnceForOneRecipientThroughTwoCopiesAreNeverAnErrorAndTheMailboxEndsNearItsCap()
        {
            // The burst that deadlocked the single-statement form: every store is answered 200, and the overshoot is bounded by the burst.
            await TwoCopiesBehindAProxy(new Dictionary<string, string> { { "max_per_agent", "10" }, { "max_per_sender_per_hour", "1000" } });
            string agent = CreateAccount();

            var replies = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => Post(m_proxy.Url, "/offline/v1/store", Message(agent))));

            Assert.That(replies.Select(r => r.Status), Is.All.EqualTo(200), m_a.Process.OutputTail() + m_b.Process.OutputTail());
            Assert.That(Rows(agent), Is.EqualTo(replies.Count(r => JsonNode.Parse(r.Body)["stored"].GetValue<bool>())));
            Assert.That(Rows(agent), Is.InRange(10, 109));
        }

        [Test]
        public async Task TwoCopiesPurgingFiveThousandExpiredRowsAtOnceLeaveNoneAndALiveRowAndNoError()
        {
            await TwoCopiesBehindAProxy(new Dictionary<string, string> { { "purge_interval_seconds", "1" } });
            string agent = CreateAccount();
            InsertMessages(agent, 5000, "UNIX_TIMESTAMP() - 10");
            InsertMessages(agent, 1, "UNIX_TIMESTAMP() + 86400");
            Assert.That(Rows(agent), Is.EqualTo(5001));

            DateTime until = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            while (Rows(agent) > 1 && DateTime.UtcNow < until)
                await Task.Delay(250);

            Assert.That(Rows(agent), Is.EqualTo(1), "every expired row is gone, the live one is not\n" + m_a.Process.OutputTail() + m_b.Process.OutputTail());
            Assert.That(m_a.Process.Output() + m_b.Process.Output(), Does.Not.Contain("ERROR").And.Not.Contain("FATAL"), "a lost race between the copies is not an error");
        }

        [Test]
        public async Task ACopyKilledBetweenItsClaimAndItsAcknowledgementLosesNothingTheOtherCopyClaimsTheRowsAfterTheLease()
        {
            if (OperatingSystem.IsWindows())
                Assert.Ignore("SIGKILL is sent with kill(2).");

            await TwoCopiesBehindAProxy(new Dictionary<string, string> { { "claim_lease_seconds", "2" } });
            string agent = CreateAccount();
            InsertMessages(agent, 3, "UNIX_TIMESTAMP() + 86400");

            var claimed = await Post(m_a.Url, "/offline/v1/claim", new JsonObject { ["agentId"] = agent });
            Assert.That(JsonNode.Parse(claimed.Body)["messages"].AsArray(), Has.Count.EqualTo(3));
            m_a.Process.Signal(9);
            Assert.That(m_a.Process.WaitForExit(TimeSpan.FromSeconds(20)), Is.True);

            var during = await Post(m_b.Url, "/offline/v1/claim", new JsonObject { ["agentId"] = agent });
            Assert.That(JsonNode.Parse(during.Body)["messages"].AsArray(), Is.Empty, "the lease still holds");
            await Task.Delay(TimeSpan.FromSeconds(3));
            var after = await Post(m_b.Url, "/offline/v1/claim", new JsonObject { ["agentId"] = agent });

            Assert.That(JsonNode.Parse(after.Body)["messages"].AsArray(), Has.Count.EqualTo(3), "the rows come back once the dead copy's lease lapses");
            Assert.That(Rows(agent), Is.EqualTo(3));
            Assert.That(Number("SELECT MAX(attempts) FROM offlines WHERE toAgentId = '" + agent + "'"), Is.EqualTo(2), "two hand-overs, the first to the copy that died: each claim counts an attempt");
        }
    }
}
