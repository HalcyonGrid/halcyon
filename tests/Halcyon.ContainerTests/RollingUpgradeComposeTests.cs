using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LibreMetaverse;
using NUnit.Framework;
using static Halcyon.ContainerTests.Processes;

namespace Halcyon.ContainerTests
{
    /// <summary>
    /// The rolling-upgrade test, the release gate of every minor from 10.1 on (ADR 0047 point 6, <c>mise run test:containers:rolling</c>). The previous release's images (HALCYON_PREVIOUS_TAG, default 10.0.1, from
    /// GHCR, public) run on this checkout's Compose files and configuration, and the build's images take their place a step at a time, in the order of the promise (ADR 0047 point 1): the databases, the grid
    /// services one copy at a time, the regions. In six phases, each a test of this fixture, in order, on one grid:
    /// <list type="number">
    /// <item>The previous release alone, with its own seed world (halcyon-seed-&lt;tag&gt;.tar.gz of its GitHub release): state is made (an account with inventory, a folder, an offline message for an account that is offline).</item>
    /// <item>The databases: the build's <c>hc-database --upgrade</c> on the core and the region schema while a viewer walks and fetches its inventory through the previous processes.</item>
    /// <item>The grid services one at a time to the build, each waiting for <c>/health/ready</c>; with one inventory copy new and one old behind the balancer, the viewer's requests reach both.</item>
    /// <item>The mixed window: region A on the build, region B on the previous release; the checks of <see cref="CheckGrid"/>.</item>
    /// <item>The build alone: region B moved to a process of the build (ADR 0047 point 5), timed against a restart in place of region A; the same checks.</item>
    /// <item>The rollback: region B and then two services back to the previous images on the newer schema; the same checks.</item>
    /// </list>
    /// It is in the category "Rolling" and is left out of <c>mise run test:containers</c> and of CI (its images and its time are its own). It publishes nothing on the host (see <see cref="RollingGrid"/>), so it can run beside
    /// the developer grid. If a previous process does not start, or fails a check, on this checkout's files, that is the finding: the test records it and does not work round it.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [Category("Rolling")]
    public class RollingUpgradeComposeTests
    {
        private const string Password = "password";

        private RollingGrid m_grid;
        private string m_previousTag;
        private string m_seedDirectory;
        private readonly List<string> m_report = new List<string>();
        private readonly Stopwatch m_total = Stopwatch.StartNew();
        private int m_phasesDone;
        private string m_marker;

        [OneTimeSetUp]
        public void PrepareTheSeedAndTheGrid()
        {
            m_previousTag = Environment.GetEnvironmentVariable("HALCYON_PREVIOUS_TAG");
            if (string.IsNullOrWhiteSpace(m_previousTag))
                m_previousTag = "10.0.1";
            string registry = Environment.GetEnvironmentVariable("HALCYON_PREVIOUS_REGISTRY");
            if (string.IsNullOrWhiteSpace(registry))
                registry = "ghcr.io/halcyongrid";

            m_seedDirectory = SeedOfThePreviousRelease(m_previousTag);
            foreach (string image in new[] { "halcyon-simulator", "halcyon-userserver", "halcyon-gridserver", "halcyon-messagingserver", "halcyon-aperture", "halcyon-inventoryserver", "halcyon-offlinemessages", "halcyon-gridpages", "halcyon-tools" })
            {
                ProcessResult build = Run(TimeSpan.FromSeconds(60), "docker", "image", "inspect", RollingGrid.BuildRegistry + "/" + image + ":" + RollingGrid.BuildTag);
                Assert.That(build.ExitCode, Is.EqualTo(0), "The build's image " + RollingGrid.BuildRegistry + "/" + image + ":" + RollingGrid.BuildTag + " is not here: run `mise run images:build:rolling` (`mise run test:containers:rolling` does).");
            }

            m_grid = new RollingGrid(m_previousTag, registry, m_seedDirectory);
            m_marker = "rolling-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            Note("previous release " + registry + "/halcyon-*:" + m_previousTag + "; the build " + RollingGrid.BuildRegistry + "/halcyon-*:" + RollingGrid.BuildTag + "; project " + m_grid.Project + ", subnet " + m_grid.Prefix + ".0/24, public host " + m_grid.PublicHost + " (nothing is published on the host)");
            Note("machine at the start: " + Uptime());
        }

        [OneTimeTearDown]
        public void WriteTheReportAndTakeTheGridDown()
        {
            Note("machine at the end: " + Uptime() + "; whole run " + m_total.Elapsed.TotalMinutes.ToString("0.0") + " min, phases completed " + m_phasesDone + " of 6");
            string text = string.Join("\n", m_report);
            TestContext.Out.WriteLine("\n==== rolling upgrade: " + m_previousTag + " to the build ====\n" + text);
            try
            {
                string folder = Path.Combine(RepositoryRoot(), "artifacts", "rolling");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "last-run.txt"), text + "\n");
            }
            catch (IOException)
            {
                // The report is in the test output too.
            }
            m_grid?.Dispose();
        }

        // ---- the six phases ----

        [Test, Order(1)]
        public async Task Phase1_ThePreviousReleaseAloneWithItsOwnSeedAndMakesState()
        {
            Stopwatch clock = Stopwatch.StartNew();
            m_grid.UpOnThePreviousRelease();
            Note("phase 1: the grid is up on " + m_previousTag + " in " + clock.Elapsed.TotalSeconds.ToString("0") + " s");

            foreach (string service in RollingGrid.ServiceOrder.Concat(new[] { "region-a", "region-b" }))
                Assert.That(m_grid.ImageOf(service), Does.EndWith(":" + m_previousTag), service + " runs the previous release");
            Assert.That(m_grid.States().Where(s => s.StartsWith("db-init")).Select(s => s.Split(' ')[1]), Has.All.EqualTo("exited"));

            // The seed world of the previous release is in both regions.
            using (JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(m_seedDirectory, "manifest.json"))))
            {
                foreach (JsonElement region in manifest.RootElement.GetProperty("regions").EnumerateArray())
                {
                    string id = region.GetProperty("name").GetString() == "Test Region A" ? RollingGrid.RegionAId : RollingGrid.RegionBId;
                    Assert.That(m_grid.Count("halcyon_rdb", "SELECT COUNT(*) FROM prims WHERE RegionUUID = '" + id + "'"), Is.EqualTo(region.GetProperty("prims").GetInt32()), region.GetProperty("name").GetString() + " holds its archive");
                }
            }
            Assert.That(m_grid.Count("halcyon_rdb", "SELECT COUNT(*) FROM prims WHERE RegionUUID = '" + RollingGrid.RegionAId + "' AND Name = 'Ride platform'"), Is.EqualTo(1), "the seed's vehicle is in region A");

            // State: the account is logged in, its inventory is fetched through the balancer, a folder is made, an instant message is left for an account that is offline.
            await using (RollingViewer user = await LogIn("Test", "User", "uri:" + RollingViewer.RegionA + "&128&128&30"))
            {
                Assert.That(user.Region, Is.EqualTo(RollingViewer.RegionA));
                (HttpStatusCode status, string[] folders, string[] items) = await user.Fetch(user.InventoryRoot);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), m_grid.Logs("inventoryserver-1"));
                Assert.That(folders, Does.Contain("Test Kit"), "the account's inventory has its test kit");
                UUID kit = await FolderId(user, "Test Kit");
                RollingViewer.Listing kitListing = await user.Fetch(kit);
                string[] kitFolders = kitListing.Folders, kitItems = kitListing.Items;
                Assert.That(kitItems.Length + kitFolders.Length, Is.GreaterThan(5), "the test kit holds items and folders: fetch answered " + kitListing.Status + "; the database has "
                    + m_grid.Count("halcyon", "SELECT COUNT(*) FROM inventoryitems WHERE parentFolderID = '" + kit + "'") + " items and " + m_grid.Count("halcyon", "SELECT COUNT(*) FROM inventoryfolders WHERE parentFolderID = '" + kit + "'") + " folders in it\n" + kitListing.Raw);
                await user.CreateFolder(user.InventoryRoot, m_marker + "-made-before");
                Assert.That((await user.Fetch(user.InventoryRoot)).Folders, Does.Contain(m_marker + "-made-before"));

                // Region and balancer are the previous release's, and the baseline for the rest.
                Note("phase 1: Test User logged in at " + user.Region + "; its root holds " + folders.Length + " folders and " + items.Length + " items; Test Kit holds " + kitFolders.Length + " folders and " + kitItems.Length + " items");
                await Task.Delay(1000);
                user.Client.Self.InstantMessage(new UUID(RollingGrid.FriendAccount), m_marker + " waiting for Test Friend, left on " + m_previousTag);
                await Eventually(() => m_grid.Count("halcyon", "SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + RollingGrid.FriendAccount + "'") >= 1, 30, "the offline message was not stored\n" + m_grid.Logs("offlinemessages"));
            }
            // The baseline of the other direction: a message from region B to an account that is offline is stored too.
            await Task.Delay(3000);
            await using (RollingViewer friend = await LogIn("Test", "Friend", "uri:" + RollingViewer.RegionB + "&128&128&30"))
            {
                await Task.Delay(1500);
                long before = m_grid.Count("halcyon", "SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + RollingGrid.TestAccount + "'");
                friend.Client.Self.InstantMessage(new UUID(RollingGrid.TestAccount), m_marker + " waiting for Test User, left from region B on " + m_previousTag);
                await Eventually(() => m_grid.Count("halcyon", "SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + RollingGrid.TestAccount + "'") > before, 30, "the offline message from region B was not stored on the previous release alone\nagents:\n" + m_grid.Mysql("halcyon", "SELECT UUID, agentOnline, currentRegion, logoutTime FROM agents") + m_grid.Logs("offlinemessages") + m_grid.Logs("userserver") + m_grid.Logs("region-b"));
            }
            Note("phase 1: an offline message is stored for Test Friend (" + m_grid.Count("halcyon", "SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + RollingGrid.FriendAccount + "'") + " row)");
            Done(1, clock);
        }

        [Test, Order(2)]
        public async Task Phase2_TheDatabasesAreUpgradedByTheBuildWhileTheViewerWorksOnThePreviousProcesses()
        {
            RequireDone(1);
            Stopwatch clock = Stopwatch.StartNew();
            string before = SchemaLevels();
            await using (RollingViewer user = await LogIn("Test", "User", "uri:" + RollingViewer.RegionA + "&128&128&30"))
            using (FetchLoop loop = new FetchLoop(user, walk: true))
            {
                await Task.Delay(3000);
                Assert.That(loop.Failures, Is.EqualTo(0), "the loop works before the upgrade: " + loop.FirstFailure);

                foreach (string type in new[] { "core", "rdb" })
                {
                    Stopwatch step = Stopwatch.StartNew();
                    ProcessResult upgrade = m_grid.UpgradeSchema(type);
                    Note("phase 2: hc-database --upgrade --type " + type + " (the build's tools image) exit " + upgrade.ExitCode + " in " + step.Elapsed.TotalSeconds.ToString("0.0") + " s: " + Tail(upgrade.Output, 400));
                    Assert.That(upgrade.ExitCode, Is.EqualTo(0), "the build's hc-database --upgrade --type " + type + " failed\n" + upgrade.Output);
                }

                await Task.Delay(5000);
                int succeeded = loop.Successes;
                Assert.That(loop.Failures, Is.EqualTo(0), "the viewer's walk and inventory fetches never failed through the upgrade: " + loop.FirstFailure);
                Assert.That(succeeded, Is.GreaterThan(10), "the viewer kept fetching through the upgrade");
                Note("phase 2: the viewer fetched its inventory " + succeeded + " times and walked through the upgrade, " + loop.Failures + " failures");
            }

            string after = SchemaLevels();
            Note("phase 2: schema levels before: " + before + "; after: " + after);
            foreach (string state in m_grid.States().Where(s => !s.StartsWith("db-init")))
                Assert.That(state, Does.Contain(" running ").And.Not.Contain("unhealthy"), "every previous process still runs on the upgraded schema\n" + m_grid.Logs());
            foreach (string service in RollingGrid.ServiceOrder.Concat(new[] { "region-a", "region-b" }))
                Assert.That(m_grid.ImageOf(service), Does.EndWith(":" + m_previousTag), service + " is still the previous release");
            await using (RollingViewer again = await LogIn("Test", "User", "uri:" + RollingViewer.RegionB + "&128&128&30"))
                Assert.That((await again.Fetch(again.InventoryRoot)).Status, Is.EqualTo(HttpStatusCode.OK), "a new login to the previous region B works on the newer schema");
            Done(2, clock);
        }

        [Test, Order(3)]
        public async Task Phase3_TheGridServicesAreRolledOneCopyAtATimeEachToTheBuildWithTheViewerFetchingThroughTheBalancer()
        {
            RequireDone(2);
            Stopwatch clock = Stopwatch.StartNew();
            await using (RollingViewer user = await LogIn("Test", "User", "uri:" + RollingViewer.RegionA + "&128&128&30"))
            using (FetchLoop loop = new FetchLoop(user, walk: false))
            {
                await Task.Delay(2000);
                foreach (string service in RollingGrid.ServiceOrder)
                {
                    Dictionary<string, int> beforeServed = m_grid.InventoryServedByCopy();
                    TimeSpan took = m_grid.Roll(service);
                    Assert.That(m_grid.ImageOf(service), Does.Contain(RollingGrid.BuildRegistry + "/").And.EndWith(":" + RollingGrid.BuildTag), service + " now runs the build");
                    Note("phase 3: " + service + " to the build in " + took.TotalSeconds.ToString("0.0") + " s (stop, create, healthy); fetches so far " + loop.Successes + ", failed " + loop.Failures);

                    if (service == "inventoryserver-1")
                    {
                        // One copy new, one old, behind the balancer: the viewer's requests reach both.
                        await WaitUntilBothInventoryCopiesAreInRotation();
                        int atStart = loop.Successes;
                        await Task.Delay(15000);
                        Dictionary<string, int> afterServed = m_grid.InventoryServedByCopy();
                        int newer = afterServed["inventoryserver-1"] - beforeServed["inventoryserver-1"], older = afterServed["inventoryserver-2"] - beforeServed["inventoryserver-2"];
                        Note("phase 3: with inventoryserver-1 on the build and -2 on " + m_previousTag + ", the balancer sent " + newer + " requests to the new copy and " + older + " to the old one over the step; the viewer fetched " + (loop.Successes - atStart) + " times in 15 s");
                        Assert.That(newer, Is.GreaterThan(5), "the new inventory copy answered the viewer");
                        Assert.That(older, Is.GreaterThan(5), "the old inventory copy answered the viewer");
                    }
                }

                await Task.Delay(3000);
                Assert.That(loop.Failures, Is.EqualTo(0), "no inventory fetch failed while the services were rolled (two copies behind the balancer): " + loop.FirstFailure);
                Note("phase 3: " + loop.Successes + " fetches, " + loop.Failures + " failed, through the whole rolling of the services");
            }

            // The login service and the rest are the build's now, in front of previous regions: a viewer logs in and the checks that need no region pair pass.
            await using (RollingViewer user = await LogIn("Test", "User", "uri:" + RollingViewer.RegionB + "&128&128&30"))
            {
                Assert.That((await user.Fetch(user.InventoryRoot)).Folders, Does.Contain(m_marker + "-made-before"), "the folder made before the upgrade is still there");
                UUID before = await FolderId(user, m_marker + "-made-before");
                UUID inner = await user.CreateFolder(user.InventoryRoot, m_marker + "-after-services");
                Assert.That(await user.MoveFolder(before, inner), Is.True, "AIS move");
            }
            foreach (string service in RollingGrid.ServiceOrder)
                Assert.That(m_grid.ImageOf(service), Does.EndWith(":" + RollingGrid.BuildTag));
            Assert.That(m_grid.ImageOf("region-a"), Does.EndWith(":" + m_previousTag));
            Done(3, clock);
        }

        [Test, Order(4)]
        public async Task Phase4_TheMixedWindowRegionAOnTheBuildAndRegionBOnThePreviousRelease()
        {
            RequireDone(3);
            Stopwatch clock = Stopwatch.StartNew();
            TimeSpan restart = m_grid.Roll("region-a");
            m_restartInPlace = restart;
            Note("phase 4: region A restarted in place on the build in " + restart.TotalSeconds.ToString("0.0") + " s (stop, create, healthy; the region loads before it is healthy)");
            Assert.That(m_grid.ImageOf("region-a"), Does.EndWith(":" + RollingGrid.BuildTag));
            Assert.That(m_grid.ImageOf("region-b"), Does.EndWith(":" + m_previousTag));
            await CheckGrid("phase 4");
            Done(4, clock);
        }

        [Test, Order(5)]
        public async Task Phase5_TheBuildAloneRegionBMovedToAProcessOfTheBuild()
        {
            RequireDone(4);
            Stopwatch clock = Stopwatch.StartNew();
            await MoveRegionBToTheSpareProcess();
            Assert.That(m_grid.ImageOf("region-spare"), Does.EndWith(":" + RollingGrid.BuildTag));
            await CheckGrid("phase 5");
            Done(5, clock);
        }

        /// <summary>Test Friend, logged in at region B, leaves a message for Test User, who is not logged in: whether the offline store took it within 30 s.</summary>
        private async Task<bool> OfflineFromRegionBIsStored()
        {
            await Task.Delay(3000);
            await using RollingViewer friend = await LogIn("Test", "Friend", "uri:" + RollingViewer.RegionB + "&128&128&30");
            await Task.Delay(1500);
            long before = m_grid.Count("halcyon", "SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + RollingGrid.TestAccount + "'");
            friend.Client.Self.InstantMessage(new UUID(RollingGrid.TestAccount), m_marker + " probe from region B");
            try
            {
                await Eventually(() => m_grid.Count("halcyon", "SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + RollingGrid.TestAccount + "'") > before, 30, "not stored");
                return true;
            }
            catch (AssertionException)
            {
                return false;
            }
        }

        [Test, Order(6)]
        public async Task Phase6_RollbackRegionBAndThenTwoServicesBackToThePreviousImagesOnTheNewerSchema()
        {
            RequireDone(5);
            Stopwatch clock = Stopwatch.StartNew();
            // Region B goes back to the address it left (the previous process, 9001, not the spare's 9013). Region A is NOT restarted here: it keeps the address it was last given for B in its remote region
            // cache (RemoteRegionInfoCache, found entries 15 minutes), so it calls B at the spare's port, the child agent of a viewer that was at A is never closed in B, and the next instant message to that
            // account is delivered to the ghost and not stored. That is a finding about moving a region (the code is the same in 10.0.1; the STATUS entry of the run that found it has the evidence); no step
            // here works round it, and a restart of region A at this point makes all six phases pass.
            await MoveRegionBBackToThePreviousRegionProcess();
            Note("phase 6: after region B went back, a message from region B to an account that is offline " + (await OfflineFromRegionBIsStored() ? "is stored" : "is NOT stored"));
            foreach (string service in new[] { "inventoryserver-1", "userserver" })
            {
                TimeSpan took = m_grid.RollBack(service);
                Assert.That(m_grid.ImageOf(service), Does.EndWith(":" + m_previousTag), service + " is the previous release again");
                Note("phase 6: " + service + " back to " + m_previousTag + " in " + took.TotalSeconds.ToString("0.0") + " s, on the schema as the build left it: " + SchemaLevels());
                Note("phase 6: with " + service + " back, a message from region B to an account that is offline " + (await OfflineFromRegionBIsStored() ? "is stored" : "is NOT stored"));
            }
            await CheckGrid("phase 6");
            Done(6, clock);
        }

        private TimeSpan m_restartInPlace;

        // ---- phase 5 and 6: moving region B between processes ----

        private string m_adminToken;
        private static readonly HttpClient s_http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        /// <summary>A token of Test User, given the administrator template (the schema tool of the build, as docs/containers.md says), for the admin API of the processes.</summary>
        private async Task<string> AdminToken()
        {
            if (m_adminToken != null)
                return m_adminToken;
            ProcessResult apply = m_grid.Compose(TimeSpan.FromMinutes(3), "run", "--rm", "--no-deps", "db-init-core", "--access-apply", "administrator", "--account", "Test User", "--host", "mysql", "--user", "root", "--password", "halcyon-test-root");
            Assert.That(apply.ExitCode, Is.EqualTo(0), "granting the administrator template to Test User failed\n" + apply.Output);
            using (HttpResponseMessage login = await s_http.PostAsync("http://" + m_grid.PublicHost + ":9701/v1/auth/login", new StringContent("{\"name\":\"Test User\",\"password\":\"" + Password + "\"}", Encoding.UTF8, "application/json")))
            {
                string body = await login.Content.ReadAsStringAsync();
                Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK), "the admin API login: " + body + "\n" + m_grid.Logs("userserver"));
                m_adminToken = JsonDocument.Parse(body).RootElement.GetProperty("token").GetString();
            }
            return m_adminToken;
        }

        /// <summary>One admin API call; waits for the job when the answer is 202 and returns the final state, the body of the last answer.</summary>
        private async Task<string> Admin(HttpMethod method, int port, string path, string json)
        {
            string token = await AdminToken();
            using (HttpRequestMessage request = new HttpRequestMessage(method, "http://" + m_grid.PublicHost + ":" + port + path))
            {
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                if (method == HttpMethod.Post)
                    request.Headers.TryAddWithoutValidation("Idempotency-Key", Guid.NewGuid().ToString("N"));
                if (json != null)
                    request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                using (HttpResponseMessage response = await s_http.SendAsync(request))
                {
                    string body = await response.Content.ReadAsStringAsync();
                    Assert.That((int)response.StatusCode, Is.InRange(200, 202), method + " " + path + " on " + port + " answered " + (int)response.StatusCode + ": " + body);
                    if (response.StatusCode != HttpStatusCode.Accepted)
                        return body;

                    string job = JsonDocument.Parse(body).RootElement.GetProperty("jobId").GetString();
                    DateTime deadline = DateTime.UtcNow.AddMinutes(3);
                    while (DateTime.UtcNow < deadline)
                    {
                        await Task.Delay(500);
                        using (HttpRequestMessage poll = new HttpRequestMessage(HttpMethod.Get, "http://" + m_grid.PublicHost + ":" + port + "/v1/jobs/" + job))
                        {
                            poll.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                            using (HttpResponseMessage status = await s_http.SendAsync(poll))
                            {
                                string text = await status.Content.ReadAsStringAsync();
                                string state = JsonDocument.Parse(text).RootElement.GetProperty("state").GetString();
                                if (state == "succeeded")
                                    return text;
                                Assert.That(state, Is.AnyOf("queued", "running"), method + " " + path + " on " + port + ": the job " + state + ": " + text);
                            }
                        }
                    }
                    Assert.Fail(method + " " + path + " on " + port + ": the job did not finish in three minutes");
                    return null;
                }
            }
        }

        private string SpareDefinition { get { return Path.Combine(m_grid.SpareRegionsDirectory, "region-b.toml"); } }

        /// <summary>
        /// ADR 0047 point 5, the second way: the region is taken out of its old process (<c>DELETE /v1/running-regions/{id}</c>: it persists, logs the agents out, deregisters and deletes nothing), its definition is given to a
        /// process of the build, and that process serves it. The gap is timed from the call to the new process being healthy with the region registered; the old process is stopped afterwards, and a restart in place of
        /// region A on the build is timed beside it.
        /// <para>The ADR's text starts the new process first, with no region, and then brings the region online in it (<c>POST /v1/running-regions</c>). A simulator whose definitions are files cannot be started
        /// with none: with an empty <c>Regions</c> folder it tries to write a <c>default.toml</c>, finds no <c>sim_name</c> and exits (FATAL, "there is no terminal to ask for it"). Only the admin API's definition source,
        /// with every definition of the process disabled, starts one with no region. The Compose grid's regions are files, so here the build's process starts once the region is offline and loads it at start-up; the
        /// gap therefore includes the process's own start, which the ADR's order does not.</para>
        /// </summary>
        private async Task MoveRegionBToTheSpareProcess()
        {
            Stopwatch gap = Stopwatch.StartNew();
            await AdminToken();
            await Admin(HttpMethod.Delete, 9703, "/v1/running-regions/" + RollingGrid.RegionBId, "{\"confirm\":\"Test Region B\"}");
            TimeSpan offlineTook = gap.Elapsed;
            string definition = File.ReadAllText(Path.Combine(RepositoryRoot(), "deploy", "compose", "config", "regions", "region-b.toml"));
            Assert.That(definition, Does.Contain("internal_ip_port = \"9001\""));
            File.WriteAllText(SpareDefinition, definition.Replace("internal_ip_port = \"9001\"", "internal_ip_port = \"" + RollingGrid.SparePort + "\""));
            ProcessResult up = m_grid.Compose(TimeSpan.FromMinutes(10), "up", "-d", "--no-deps", "--wait", "--quiet-pull", "region-spare");
            gap.Stop();
            Assert.That(up.ExitCode, Is.EqualTo(0), "the process of the build that takes region B did not become healthy\n" + up.Output + "\n" + m_grid.Logs("region-spare"));
            Note("phase 5: region B moved from the previous process to a process of the build: offline job " + offlineTook.TotalSeconds.ToString("0.0") + " s, back in service " + gap.Elapsed.TotalSeconds.ToString("0.0") + " s after the call (the new process's start included); the grid's rows for the regions: " + RegionRows());
            Assert.That(m_grid.Count("halcyon_rdb", "SELECT COUNT(*) FROM prims WHERE RegionUUID = '" + RollingGrid.RegionBId + "'"), Is.GreaterThan(0), "the move deleted nothing");

            ProcessResult stop = m_grid.Compose(TimeSpan.FromMinutes(3), "stop", "--timeout", "60", "region-b");
            Assert.That(stop.ExitCode, Is.EqualTo(0), stop.Output);

            // Timed against it: a restart in place of region A, on the build (stop, start, the region loads).
            Stopwatch restart = Stopwatch.StartNew();
            ProcessResult restarted = m_grid.Compose(TimeSpan.FromMinutes(5), "restart", "--timeout", "60", "region-a");
            Assert.That(restarted.ExitCode, Is.EqualTo(0), restarted.Output);
            ProcessResult healthy = m_grid.Compose(TimeSpan.FromMinutes(5), "up", "-d", "--no-deps", "--wait", "region-a");
            Assert.That(healthy.ExitCode, Is.EqualTo(0), healthy.Output);
            Note("phase 5: a restart in place of region A on the build took " + restart.Elapsed.TotalSeconds.ToString("0.0") + " s (stop and start, healthy); a move of region B took " + gap.Elapsed.TotalSeconds.ToString("0.0") + " s; the first recreate of region A in phase 4 took " + m_restartInPlace.TotalSeconds.ToString("0.0") + " s");
        }

        /// <summary>Region B back into a process of the previous release: out of the spare (offline), then the old process is started and loads it from its own definition.</summary>
        private async Task MoveRegionBBackToThePreviousRegionProcess()
        {
            Stopwatch gap = Stopwatch.StartNew();
            await Admin(HttpMethod.Delete, 9708, "/v1/running-regions/" + RollingGrid.RegionBId, "{\"confirm\":\"Test Region B\"}");
            File.Delete(SpareDefinition);
            ProcessResult start = m_grid.Compose(TimeSpan.FromMinutes(10), "up", "-d", "--no-deps", "--wait", "region-b");
            gap.Stop();
            Assert.That(start.ExitCode, Is.EqualTo(0), "the previous release's region B did not start on the newer schema\n" + start.Output + "\n" + m_grid.Logs("region-b"));
            Assert.That(m_grid.ImageOf("region-b"), Does.EndWith(":" + m_previousTag));
            ProcessResult stop = m_grid.Compose(TimeSpan.FromMinutes(3), "stop", "--timeout", "60", "region-spare");
            Assert.That(stop.ExitCode, Is.EqualTo(0), stop.Output);
            Note("phase 6: region B back in a process of " + m_previousTag + " (spare taken offline, old process started and healthy) in " + gap.Elapsed.TotalSeconds.ToString("0.0") + " s; the grid's rows for the regions: " + RegionRows());
        }

        /// <summary>The grid server's rows for the regions (name, address, ports), to see where each region says it is.</summary>
        private string RegionRows()
        {
            return m_grid.Mysql("halcyon", "SELECT regionName, serverIP, serverPort, serverHttpPort, outside_ip, serverURI FROM regions").Replace("\n", " | ").Replace("\t", " ");
        }

        // ---- the checks of the mixed window, of the build alone and of the rollback ----

        /// <summary>
        /// What must work whichever of the regions are on which release (ADR 0047 point 6, phase 4): offline messages stored through one region and claimed at a login to the other, both ways; instant messages
        /// from one region to the other; the inventory fetched, made and moved through each region; crossings both ways on foot, flying and on the seed's vehicle.
        /// </summary>
        private async Task CheckGrid(string label)
        {
            Stopwatch clock = Stopwatch.StartNew();
            UUID friend = new UUID(RollingGrid.FriendAccount), user = new UUID(RollingGrid.TestAccount);
            string tag = m_marker + "-" + label.Replace(' ', '-');

            // Offline messages. A, then B: Test User at A leaves one for Test Friend, who is not logged in; Test Friend logs in at B and claims it (and the one the previous release left in phase 1, once).
            // Then B to A: Test Friend at B leaves one for Test User, who is not logged in; Test User logs in at A and claims it.
            string offlineAb = tag + " offline A to B", offlineBa = tag + " offline B to A";
            await using (RollingViewer sender = await LogIn("Test", "User", "uri:" + RollingViewer.RegionA + "&128&128&30"))
            {
                await Task.Delay(1500);
                long before = m_grid.Count("halcyon", "SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + RollingGrid.FriendAccount + "'");
                sender.Client.Self.InstantMessage(friend, offlineAb);
                await Eventually(() => m_grid.Count("halcyon", "SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + RollingGrid.FriendAccount + "'") > before, 30, "the offline message from region A was not stored\n" + m_grid.Logs("offlinemessages") + m_grid.Logs("region-a"));
            }
            await Task.Delay(3000);
            await using (RollingViewer receiver = await LogIn("Test", "Friend", "uri:" + RollingViewer.RegionB + "&128&128&30"))
            {
                await Task.Delay(1500);
                receiver.RequestOfflineMessages();
                Assert.That(await receiver.WaitForMessage(offlineAb, TimeSpan.FromSeconds(30)), Is.True, label + ": Test Friend, logging in at region B, did not receive what region A stored\n" + m_grid.Logs("offlinemessages") + m_grid.Logs("region-b"));
                long before = m_grid.Count("halcyon", "SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + RollingGrid.TestAccount + "'");
                receiver.Client.Self.InstantMessage(user, offlineBa);
                await Eventually(() => m_grid.Count("halcyon", "SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + RollingGrid.TestAccount + "'") > before, 30, "the offline message from region B was not stored\nthe grid's rows for the regions: " + RegionRows() + "\nagents (UUID, agentOnline, currentRegion, logoutTime):\n" + m_grid.Mysql("halcyon", "SELECT UUID, agentOnline, currentRegion, logoutTime FROM agents") + "\n--- region-a, last 100 s\n" + m_grid.RecentLogs("region-a", 100) + "\n--- region-b, last 100 s\n" + m_grid.RecentLogs("region-b", 100) + "\n--- userserver, last 100 s\n" + m_grid.RecentLogs("userserver", 100));
            }
            await Task.Delay(3000);
            await using (RollingViewer receiver = await LogIn("Test", "User", "uri:" + RollingViewer.RegionA + "&128&128&30"))
            {
                await Task.Delay(1500);
                receiver.RequestOfflineMessages();
                Assert.That(await receiver.WaitForMessage(offlineBa, TimeSpan.FromSeconds(30)), Is.True, label + ": Test User, logging in at region A, did not receive what region B stored\n" + m_grid.Logs("offlinemessages") + m_grid.Logs("region-a"));
            }
            await Task.Delay(3000);

            // Both in at once, one at each region: instant messages across, both ways; the inventory fetched, made and moved through each.
            await using (RollingViewer a = await LogIn("Test", "User", "uri:" + RollingViewer.RegionA + "&128&128&30"))
            await using (RollingViewer b = await LogIn("Test", "Friend", "uri:" + RollingViewer.RegionB + "&128&128&30"))
            {
                Assert.That(a.Region, Is.EqualTo(RollingViewer.RegionA));
                Assert.That(b.Region, Is.EqualTo(RollingViewer.RegionB));
                await Task.Delay(2000);
                string liveAb = tag + " live A to B", liveBa = tag + " live B to A";
                a.Client.Self.InstantMessage(friend, liveAb);
                b.Client.Self.InstantMessage(user, liveBa);
                Assert.That(await b.WaitForMessage(liveAb, TimeSpan.FromSeconds(30)), Is.True, label + ": the instant message from region A did not reach region B\n" + m_grid.Logs("messagingserver"));
                Assert.That(await a.WaitForMessage(liveBa, TimeSpan.FromSeconds(30)), Is.True, label + ": the instant message from region B did not reach region A\n" + m_grid.Logs("messagingserver"));

                foreach (RollingViewer v in new[] { a, b })
                {
                    string who = v.Region == RollingViewer.RegionA ? "a" : "b";
                    (HttpStatusCode status, string[] folders, string[] items) = await v.Fetch(v.InventoryRoot);
                    Assert.That(status, Is.EqualTo(HttpStatusCode.OK), label + ": the fetch through region " + who);
                    Assert.That(folders, Does.Contain("Test Kit"));
                    UUID first = await v.CreateFolder(v.InventoryRoot, tag + " folder " + who + " 1");
                    UUID second = await v.CreateFolder(v.InventoryRoot, tag + " folder " + who + " 2");
                    Assert.That(await v.MoveFolder(first, second), Is.True, label + ": AIS move through region " + who);
                    (HttpStatusCode _, string[] inside, string[] _) = await v.Fetch(second);
                    Assert.That(inside, Does.Contain(tag + " folder " + who + " 1"), label + ": the moved folder is in its new parent when fetched through region " + who);
                    Assert.That(m_grid.Count("halcyon", "SELECT COUNT(*) FROM inventoryfolders WHERE folderID = '" + first + "' AND parentFolderID = '" + second + "'"), Is.EqualTo(1), "and in the database");
                }
            }
            await Task.Delay(3000);
            Note(label + ": offline messages both ways, instant messages both ways, inventory fetch, create and move through each region: ok (" + clock.Elapsed.TotalSeconds.ToString("0") + " s)");

            // Crossings, each the first of a session of its own (LibreMetaverse's note).
            foreach ((string name, string start, string destination, bool east, bool run, bool fly) in new[]
            {
                ("walking east, A to B", "uri:" + RollingViewer.RegionA + "&236&122&27", RollingViewer.RegionB, true, false, false),
                ("walking west, B to A", "uri:" + RollingViewer.RegionB + "&20&122&27", RollingViewer.RegionA, false, false, false),
                ("flying east, A to B", "uri:" + RollingViewer.RegionA + "&236&128&40", RollingViewer.RegionB, true, true, true),
                ("flying west, B to A", "uri:" + RollingViewer.RegionB + "&20&128&40", RollingViewer.RegionA, false, true, true),
            })
            {
                await using (RollingViewer walker = await LogIn("Test", "User", start))
                {
                    await Task.Delay(4000);
                    double? crossed = await walker.WalkAcross(destination, east, run, fly, TimeSpan.FromSeconds(60));
                    Assert.That(crossed, Is.Not.Null, label + ": " + name + ": the viewer did not change region (it is in " + walker.Region + ")\n" + m_grid.Logs("region-a") + m_grid.Logs("region-b") + m_grid.Logs("region-spare"));
                    Assert.That(walker.Client.Network.CurrentSim.Connected, Is.True, label + ": " + name + ": the circuit to " + destination + " is up");
                    Note(label + ": " + name + ": crossed after " + crossed.Value.ToString("0.0") + " s");
                }
                await Task.Delay(3000);
            }

            // The seed's vehicle: the ride platform of region A carries a rider east over the border (60 m at 2 m/s; the border is 30 m along) and back.
            await using (RollingViewer rider = await LogIn("Test", "User", "uri:" + RollingViewer.RegionA + "&222&104&27"))
            {
                (double? there, double? back) = await rider.RideThePlatformThereAndBack(RollingViewer.RegionB, TimeSpan.FromSeconds(150), WhereIsThePlatform);
                Assert.That(there, Is.Not.Null, label + ": riding the seed's platform: the viewer did not reach region B (it is in " + rider.Region + ")\n" + WhereIsThePlatform() + "\n" + m_grid.Logs("region-a") + m_grid.Logs("region-b") + m_grid.Logs("region-spare"));
                Assert.That(back, Is.Not.Null, label + ": riding the seed's platform: the viewer did not come back to region A (it is in " + rider.Region + ")\n" + WhereIsThePlatform() + "\n" + m_grid.Logs("region-a") + m_grid.Logs("region-b") + m_grid.Logs("region-spare"));
                Note(label + ": the seed's vehicle (ride platform) carried a rider A to B in " + there.Value.ToString("0.0") + " s and back to A in " + back.Value.ToString("0.0") + " s");
            }
            await Task.Delay(3000);
            Note(label + ": all checks passed in " + clock.Elapsed.TotalSeconds.ToString("0") + " s");
        }

        // ---- helpers ----

        /// <summary>Where the database has the seed's ride platform, for a failure message.</summary>
        private string WhereIsThePlatform()
        {
            return "ride platform rows (region, x, y, z): " + m_grid.Mysql("halcyon_rdb", "SELECT RegionUUID, GroupPositionX, GroupPositionY, GroupPositionZ FROM prims WHERE Name = 'Ride platform'").Replace("\t", " ").Replace("\n", "; ");
        }

        private Task<RollingViewer> LogIn(string first, string last, string start)
        {
            return RollingViewer.LogIn(m_grid.LoginUri, first, last, Password, start, () => string.Join("\n", m_grid.States()) + "\n" + m_grid.Logs());
        }

        private static Task<UUID> FolderId(RollingViewer viewer, string name)
        {
            return viewer.RootFolder(name);
        }

        /// <summary>
        /// A viewer's steady work in the background: it walks back and forth in its region (when asked to) and fetches its inventory root through its region's capability every 300 ms, and counts what worked and what did not.
        /// </summary>
        private sealed class FetchLoop : IDisposable
        {
            private readonly CancellationTokenSource m_stop = new CancellationTokenSource();
            private readonly Task m_task;
            private int m_successes, m_failures;
            private string m_firstFailure;

            public FetchLoop(RollingViewer viewer, bool walk)
            {
                m_task = Task.Run(async () =>
                {
                    Uri fetch = await viewer.Capability("FetchInventoryDescendents2");
                    int tick = 0;
                    while (!m_stop.IsCancellationRequested)
                    {
                        try
                        {
                            if (walk)
                                viewer.Step((tick / 8) % 2 == 0 ? true : false, ((tick / 16) % 2 == 0) ? 0.0 : Math.PI);
                            RollingViewer.Listing listing = await viewer.Fetch(fetch, viewer.InventoryRoot);
                            if (listing.Status == HttpStatusCode.OK && listing.Folders.Length > 0)
                                Interlocked.Increment(ref m_successes);
                            else
                                Fail("status " + listing.Status);
                        }
                        catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || e is AssertionException)
                        {
                            Fail(e.GetType().Name + ": " + e.Message);
                        }
                        tick++;
                        await Task.Delay(300);
                    }
                });
            }

            private void Fail(string what)
            {
                Interlocked.Increment(ref m_failures);
                Interlocked.CompareExchange(ref m_firstFailure, what, null);
            }

            public int Successes { get { return Volatile.Read(ref m_successes); } }
            public int Failures { get { return Volatile.Read(ref m_failures); } }
            public string FirstFailure { get { return m_firstFailure; } }

            public void Dispose()
            {
                m_stop.Cancel();
                try { m_task.Wait(TimeSpan.FromSeconds(10)); } catch (AggregateException) { }
            }
        }

        private async Task WaitUntilBothInventoryCopiesAreInRotation()
        {
            // The balancer's slowstart (10 s) ramps a copy that has just joined; wait until both have been up longer than that.
            await Task.Delay(TimeSpan.FromSeconds(14));
        }

        private string SchemaLevels()
        {
            string core = m_grid.Mysql("halcyon", "SELECT series, MAX(version) FROM schema_version GROUP BY series ORDER BY series").Replace("\t", "=").Replace("\n", " ").Trim();
            string rdb = m_grid.Mysql("halcyon_rdb", "SELECT series, MAX(version) FROM schema_version GROUP BY series ORDER BY series").Replace("\t", "=").Replace("\n", " ").Trim();
            return "core [" + core + "], rdb [" + rdb + "]";
        }

        private static async Task Eventually(Func<bool> condition, int seconds, string failure)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (!condition())
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), failure);
                await Task.Delay(500);
            }
        }

        private void RequireDone(int phase)
        {
            if (m_phasesDone < phase)
                Assert.Fail("Phase " + phase + " did not finish, so the later phases have nothing to run on: see its failure.");
        }

        private void Done(int phase, Stopwatch clock)
        {
            m_phasesDone = phase;
            Note("phase " + phase + " done in " + clock.Elapsed.TotalSeconds.ToString("0") + " s; machine: " + Uptime());
        }

        private void Note(string line)
        {
            lock (m_report)
                m_report.Add(DateTime.Now.ToString("HH:mm:ss") + " " + line);
            TestContext.Out.WriteLine(line);
        }

        private static string Uptime()
        {
            return Run(TimeSpan.FromSeconds(10), "uptime").Output.Trim();
        }

        private static string Tail(string text, int length)
        {
            text = Regex.Replace(text.Trim(), "\\s+", " ");
            return text.Length <= length ? text : "..." + text.Substring(text.Length - length);
        }

        /// <summary>The seed archives of the previous release: <c>HALCYON_ROLLING_SEED_DIR</c> if set, else <c>artifacts/rolling/&lt;tag&gt;/seed</c>, fetched from the release (<c>gh release download</c>, read only) when it is not there.</summary>
        private static string SeedOfThePreviousRelease(string tag)
        {
            string given = Environment.GetEnvironmentVariable("HALCYON_ROLLING_SEED_DIR");
            if (!string.IsNullOrWhiteSpace(given))
            {
                Assert.That(File.Exists(Path.Combine(given, "region-a.oar")), Is.True, "HALCYON_ROLLING_SEED_DIR has no region-a.oar: " + given);
                return given;
            }

            string folder = Path.Combine(RepositoryRoot(), "artifacts", "rolling", tag);
            string seed = Path.Combine(folder, "seed");
            if (File.Exists(Path.Combine(seed, "region-a.oar")) && File.Exists(Path.Combine(seed, "manifest.json")))
                return seed;

            Directory.CreateDirectory(folder);
            ProcessResult download = Run(TimeSpan.FromMinutes(5), "gh", "release", "download", "v" + tag, "--repo", "HalcyonGrid/halcyon", "--pattern", "halcyon-seed-*", "--dir", folder, "--clobber");
            Assert.That(download.ExitCode, Is.EqualTo(0), "Could not fetch the seed archives of v" + tag + " (gh release download): " + download.Output + "\nSet HALCYON_ROLLING_SEED_DIR to a folder that holds them.");
            ProcessResult extract = Run(TimeSpan.FromMinutes(2), "tar", "xzf", Path.Combine(folder, "halcyon-seed-" + tag + ".tar.gz"), "-C", folder);
            Assert.That(extract.ExitCode, Is.EqualTo(0), extract.Output);
            Assert.That(File.Exists(Path.Combine(seed, "region-a.oar")), Is.True, "the archive has no seed/region-a.oar");
            return seed;
        }
    }
}
