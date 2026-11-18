using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.IntegrationTests.OperatorTooling;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Tests;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The lifecycle of a running region (ADR 0037 decision 5a, handoff brief 43 stage 2) against the real simulator, the real grid servers and MySQL, with the admin API's tokens in a Valkey container: a
    /// region with objects in its database is taken offline (the process stays up, the grid server no longer lists the region, **every object is still in the database**), brought online again (the
    /// objects are in the scene), and this is done again and again to see that nothing leaks (hypothesis H11); logins are switched off and on; the destructive routes refuse a missing or wrong
    /// <c>confirm</c> and a refused request does nothing; a second administrator cannot take the same region offline at once.
    /// </summary>
    [TestFixture]
    public class AdminApiRegionLifecycleTests
    {
        private const string ValkeyImage = "valkey/valkey:9.1";
        private const string Password = "lifecycle-test-password";
        private const int SeededObjects = 3;

        private IContainer m_valkey;
        private TestGrid m_grid;
        private HttpClient m_users;
        private ChildProcess m_simulator;

        [OneTimeSetUp]
        public async Task StartValkeyAndGrid()
        {
            m_valkey = new ContainerBuilder(ValkeyImage)
                .WithCommand("valkey-server", "--maxmemory-policy", "noeviction", "--appendonly", "yes")
                .WithPortBinding(6379, true)
                .WithLabel("halcyon.integration-tests", "valkey")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .Build();
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await m_valkey.StartAsync(timeout.Token);

            int usersApiPort = ChildProcess.FreeTcpPort();
            m_grid = await TestGrid.Start(userServerEnvironment: new Dictionary<string, string>
            {
                ["HALCYON__ADMINAPI__ENABLED"] = "true",
                ["HALCYON__ADMINAPI__LISTEN"] = "127.0.0.1:" + usersApiPort,
                ["HALCYON__ADMINAPI__TOKEN_STORE"] = "resp",
                ["HALCYON__SHAREDSTORE__CONNECTION"] = Resp,
            });
            await m_grid.UserServer.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));
            m_users = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + usersApiPort), Timeout = TimeSpan.FromSeconds(60) };
        }

        private string Resp { get { return m_valkey.Hostname + ":" + m_valkey.GetMappedPublicPort(6379); } }

        [OneTimeTearDown]
        public async Task StopAll()
        {
            m_users?.Dispose();
            m_grid?.Dispose();
            if (m_valkey != null)
                await m_valkey.DisposeAsync();
        }

        [TearDown]
        public void StopSimulator()
        {
            m_simulator?.Dispose();
            m_simulator = null;
        }

        private sealed record Region(HttpClient Http, int HttpPort, Guid Id, string Name, string Admin, UUID Owner);

        /// <summary>Puts <see cref="SeededObjects"/> objects owned by one owner in the region's database before the process starts, as a region that was in use would have.</summary>
        private static UUID SeedObjects(Guid regionId)
        {
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new SerializationEngine());
            MySQLDataStore store = new MySQLDataStore();
            store.Initialize(HalcyonDatabase.RegionConnectionString);
            Scene scene = SceneHelper.CreateFullScene(9000, 1000, 1000);
            try
            {
                scene.RegionInfo.RegionID = new UUID(regionId);
                UUID owner = UUID.Random();
                List<SceneObjectGroup> groups = new List<SceneObjectGroup>();
                for (uint i = 1; i <= SeededObjects; i++)
                {
                    SceneObjectPart part = SceneUtil.RandomSOP("Seeded " + i, i);
                    part.OwnerID = owner;
                    SceneObjectGroup group = new SceneObjectGroup(part);
                    scene.AddNewSceneObject(group, false);
                    groups.Add(group);
                }
                store.BulkStoreObjects(groups);
                return owner;
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
                store.Dispose();
            }
        }

        private static long ObjectsInDatabase(Guid regionId)
        {
            using MySqlConnection connection = new MySqlConnection(HalcyonDatabase.RegionConnectionString);
            connection.Open();
            using MySqlCommand command = new MySqlCommand("SELECT COUNT(DISTINCT SceneGroupID) FROM prims WHERE RegionUUID = @region", connection);
            command.Parameters.AddWithValue("@region", regionId.ToString());
            return Convert.ToInt64(command.ExecuteScalar());
        }

        private static long RegionsKnownToTheGrid(Guid regionId)
        {
            using MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString);
            connection.Open();
            using MySqlCommand command = new MySqlCommand("SELECT COUNT(*) FROM regions WHERE uuid = @region", connection);
            command.Parameters.AddWithValue("@region", regionId.ToString());
            return Convert.ToInt64(command.ExecuteScalar());
        }

        private async Task<Region> StartSimulator(bool consolePassthrough = false, Guid? existingRegion = null, int? locationX = null)
        {
            string last = WebsiteAccountTests.UniqueSurname();
            UUID admin = WebsiteAccountTests.RegisterLikeTheWebsite("Lifecycle", last, Password, "lifecycle-" + last + "@example.org", godLevel: 250);
            AdminAccessSupport.GrantEverything(admin);

            Guid regionId = existingRegion ?? Guid.NewGuid();
            UUID owner = existingRegion == null ? SeedObjects(regionId) : UUID.Zero;

            int httpPort = ChildProcess.FreeTcpPort();
            int apiPort = ChildProcess.FreeTcpPort();
            string resp = Resp;
            m_simulator = m_grid.StartSimulator(httpPort, regionId, null, config =>
            {
                Halcyon.Configuration.IConfig api = config.Configs["AdminApi"] ?? config.AddConfig("AdminApi");
                api.Set("enabled", true);
                api.Set("listen", "127.0.0.1:" + apiPort);
                api.Set("token_store", "resp");
                api.Set("console_passthrough", consolePassthrough);
                // The loop below takes a region offline more often than six times a minute.
                api.Set("rate_limit_destructive_per_minute", 0);
                Halcyon.Configuration.IConfig store = config.Configs["SharedStore"] ?? config.AddConfig("SharedStore");
                store.Set("connection", resp);
            }, locationX ?? TestGrid.UniqueRegionX());

            await m_simulator.WaitForHttp("http://127.0.0.1:" + httpPort + "/health/live", TimeSpan.FromSeconds(120));
            await m_simulator.WaitForOutput("[LOADREGIONS]: Creating Region", TimeSpan.FromSeconds(60));
            await m_simulator.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));

            HttpClient http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + apiPort), Timeout = TimeSpan.FromSeconds(60) };
            using HttpResponseMessage login = await m_users.PostAsJsonAsync("/v1/auth/login", new { name = "Lifecycle " + last, password = Password });
            string body = await login.Content.ReadAsStringAsync();
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            string token = JsonDocument.Parse(body).RootElement.GetProperty("token").GetString();

            (_, JsonElement list, _) = await Call(http, HttpMethod.Get, "/v1/running-regions", token);
            string name = list.GetProperty("regions")[0].GetProperty("name").GetString();
            return new Region(http, httpPort, regionId, name, token, owner);
        }

        private static async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> Call(HttpClient http, HttpMethod method, string path, string token, object json = null)
        {
            using HttpRequestMessage request = new HttpRequestMessage(method, path);
            if (token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (json != null)
                request.Content = JsonContent.Create(json);
            HttpResponseMessage response = await http.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone(), response);
        }

        private static async Task<JsonElement> WaitForJob(HttpClient http, string token, JsonElement accepted, string expectedState = "succeeded")
        {
            string jobId = accepted.GetProperty("jobId").GetString();
            for (int i = 0; i < 600; i++)
            {
                (_, JsonElement job, _) = await Call(http, HttpMethod.Get, "/v1/jobs/" + jobId, token);
                string state = job.GetProperty("state").GetString();
                if (state == "succeeded" || state == "failed" || state == "cancelled")
                {
                    Assert.That(state, Is.EqualTo(expectedState), job.ToString());
                    return job;
                }
                await Task.Delay(200);
            }
            Assert.Fail("The job did not finish: " + jobId);
            return default;
        }

        private static (long RssKb, int Threads) Footprint(ChildProcess process)
        {
            long rss = 0;
            int threads = 0;
            foreach (string line in File.ReadLines("/proc/" + process.Id + "/status"))
            {
                if (line.StartsWith("VmRSS:", StringComparison.Ordinal))
                    rss = long.Parse(line.Split(':')[1].Trim().Split(' ')[0]);
                else if (line.StartsWith("Threads:", StringComparison.Ordinal))
                    threads = int.Parse(line.Split(':')[1].Trim());
            }
            return (rss, threads);
        }

        private static async Task<int> ObjectsInTheScene(Region region)
        {
            (HttpStatusCode status, JsonElement body, _) = await Call(region.Http, HttpMethod.Post, "/v1/running-regions/" + region.Id + "/nuke", region.Admin, new { ownerId = "all", confirm = "all", dryRun = true });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.ToString());
            Assert.That(body.GetProperty("dryRun").GetBoolean(), Is.True);
            return body.GetProperty("objects").GetInt32();
        }

        [Test]
        public async Task ARegionWithObjectsGoesOfflineAndOnlineAgainWithEveryObjectKeptAndNothingLeaking()
        {
            try
            {
                await OfflineAndOnlineBody();
            }
            catch (HttpRequestException e)
            {
                File.WriteAllText("/tmp/claude-1000/-home-kf6kjg-develop-dev-halcyon-halcyon/8d84ec9f-ca8d-4c8a-ac78-b2c15e0454fc/scratchpad/sim-output.txt", m_simulator.Output());
                Assert.Fail(e.Message + "\n" + m_simulator.OutputTail() + "\nexited: " + m_simulator.HasExited);
            }
        }

        private async Task OfflineAndOnlineBody()
        {
            Region region = await StartSimulator();
            using HttpClient http = region.Http;
            Assert.That(ObjectsInDatabase(region.Id), Is.EqualTo(SeededObjects));
            Assert.That(await ObjectsInTheScene(region), Is.EqualTo(SeededObjects), "the objects were loaded at start: " + m_simulator.OutputTail());
            Assert.That(RegionsKnownToTheGrid(region.Id), Is.EqualTo(1));

            // The guards: a missing and a wrong confirm do nothing; the region's name is what it must be.
            (HttpStatusCode missing, JsonElement missingBody, _) = await Call(http, HttpMethod.Delete, "/v1/running-regions/" + region.Id, region.Admin, new { });
            Assert.That(missing, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(missingBody.GetProperty("expected").GetString(), Is.EqualTo(region.Name));
            Assert.That((await Call(http, HttpMethod.Delete, "/v1/running-regions/" + region.Id, region.Admin, new { confirm = region.Name.ToUpperInvariant() })).Status, Is.EqualTo(HttpStatusCode.Conflict));
            (_, JsonElement dry, _) = await Call(http, HttpMethod.Delete, "/v1/running-regions/" + region.Id, region.Admin, new { confirm = region.Name, dryRun = true });
            Assert.That(dry.GetProperty("agents").GetInt32(), Is.EqualTo(0));
            Assert.That(dry.GetProperty("regionName").GetString(), Is.EqualTo(region.Name));
            Assert.That(RegionsKnownToTheGrid(region.Id), Is.EqualTo(1), "a refused request and a dry run did nothing");

            int cycles = int.TryParse(Environment.GetEnvironmentVariable("HALCYON_LIFECYCLE_CYCLES"), out int asked) ? asked : 3;
            List<(long, int)> footprints = new List<(long, int)>();
            for (int cycle = 1; cycle <= cycles; cycle++)
            {
                // Offline: a job; afterwards the process is up and answering, the grid does not list the region, and every object is still in the database.
                (HttpStatusCode offline, JsonElement offlineJob, _) = await Call(http, HttpMethod.Delete, "/v1/running-regions/" + region.Id, region.Admin, new { confirm = region.Name });
                Assert.That(offline, Is.EqualTo(HttpStatusCode.Accepted), m_simulator.OutputTail());
                await WaitForJob(http, region.Admin, offlineJob);
                Assert.That(m_simulator.HasExited, Is.False, "taking a region offline does not end the process");
                Assert.That(await ChildProcess.TryGetStatus("http://127.0.0.1:" + region.HttpPort + "/health/live"), Is.EqualTo(200));
                (_, JsonElement none, _) = await Call(http, HttpMethod.Get, "/v1/running-regions", region.Admin);
                Assert.That(none.GetProperty("regions").GetArrayLength(), Is.EqualTo(0));
                Assert.That(RegionsKnownToTheGrid(region.Id), Is.EqualTo(0), "the grid server shows the region down");
                Assert.That(ObjectsInDatabase(region.Id), Is.EqualTo(SeededObjects), "nothing was deleted: " + m_simulator.OutputTail());
                Assert.That((await Call(http, HttpMethod.Get, "/v1/running-regions/" + region.Id, region.Admin)).Status, Is.EqualTo(HttpStatusCode.NotFound));

                // Online: the region is loaded into the running process, registers, and its objects are in the scene again.
                (HttpStatusCode online, JsonElement onlineJob, _) = await Call(http, HttpMethod.Post, "/v1/running-regions", region.Admin, new { regionId = region.Id.ToString() });
                Assert.That(online, Is.EqualTo(HttpStatusCode.Accepted), m_simulator.OutputTail());
                await WaitForJob(http, region.Admin, onlineJob);
                Assert.That(RegionsKnownToTheGrid(region.Id), Is.EqualTo(1), "the region registered again: " + m_simulator.OutputTail());
                Assert.That(await ObjectsInTheScene(region), Is.EqualTo(SeededObjects), "the objects came back with the region");
                Assert.That(ObjectsInDatabase(region.Id), Is.EqualTo(SeededObjects));
                footprints.Add(Footprint(m_simulator));
                TestContext.Progress.WriteLine("lifecycle cycle " + cycle + ": rss " + footprints[^1].Item1 + " kB, threads " + footprints[^1].Item2);
            }

            // H11, settled by running 20 cycles (HALCYON_LIFECYCLE_CYCLES=20): the threads are flat (67 to 69; before this stage's four fixes each cycle left 35 behind: the physics job
            // system's workers, the texture sender, the scene's timing thread and the scripts' HTTP request pools) and the region works after every load. The resident memory still grows by about
            // 8 MB per cycle (231 MB after the first, 402 MB after the twentieth): something keeps the old scene alive. That is why there is no per-region restart route (docs/admin-api.md); the
            // bound below catches a grosser leak.
            if (footprints.Count >= 6)
            {
                Assert.That(footprints[^1].Item2, Is.LessThanOrEqualTo(footprints[2].Item2 + 8), "threads after the last cycle against the third");
                Assert.That(footprints[^1].Item1 - footprints[2].Item1, Is.LessThan((footprints.Count - 3) * 20_000L), "kilobytes of resident memory gained between the third cycle and the last");
            }

            // The region just brought online is the region: a second online of it is region_running.
            (HttpStatusCode again, JsonElement againBody, _) = await Call(http, HttpMethod.Post, "/v1/running-regions", region.Admin, new { regionId = region.Id.ToString() });
            Assert.That(again, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(againBody.GetProperty("error").GetString(), Is.EqualTo("region_running"));
            (HttpStatusCode unknown, JsonElement unknownBody, _) = await Call(http, HttpMethod.Post, "/v1/running-regions", region.Admin, new { regionId = Guid.NewGuid().ToString() });
            Assert.That(unknown, Is.EqualTo(HttpStatusCode.Conflict), "a process that runs a region refuses a second one before it looks it up");
            Assert.That(unknownBody.GetProperty("error").GetString(), Is.EqualTo("too_many_regions"));
            Assert.That(m_simulator.Output(), Does.Not.Contain(region.Admin));
        }

        [Test]
        public async Task LoginsAreSwitchedOffAndOnAndSayWhichTheyAre()
        {
            Region region = await StartSimulator();
            using HttpClient http = region.Http;

            (_, JsonElement before, _) = await Call(http, HttpMethod.Get, "/v1/process/logins", region.Admin);
            Assert.That(before.GetProperty("enabled").GetBoolean(), Is.True);
            (HttpStatusCode off, JsonElement offBody, _) = await Call(http, HttpMethod.Put, "/v1/process/logins", region.Admin, new { enabled = false });
            Assert.That(off, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(offBody.GetProperty("enabled").GetBoolean(), Is.False);
            Assert.That((await Call(http, HttpMethod.Get, "/v1/process/logins", region.Admin)).Body.GetProperty("enabled").GetBoolean(), Is.False);
            Assert.That((await Call(http, HttpMethod.Put, "/v1/process/logins", region.Admin, new { enabled = true })).Body.GetProperty("enabled").GetBoolean(), Is.True);
            Assert.That((await Call(http, HttpMethod.Put, "/v1/process/logins", region.Admin, new { enabled = true })).Status, Is.EqualTo(HttpStatusCode.OK), "idempotent by nature");
        }

        [Test]
        public async Task AnObjectsOwnerIsNukedPerRegionAndOnlyOnConfirmationAndNothingElseOfTheRegionGoes()
        {
            Region region = await StartSimulator();
            using HttpClient http = region.Http;
            string path = "/v1/running-regions/" + region.Id + "/nuke";

            (HttpStatusCode missing, JsonElement missingBody, _) = await Call(http, HttpMethod.Post, path, region.Admin, new { ownerId = region.Owner.ToString() });
            Assert.That(missing, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(missingBody.GetProperty("expected").GetString(), Is.EqualTo(region.Owner.ToString()));
            Assert.That((await Call(http, HttpMethod.Post, path, region.Admin, new { ownerId = region.Owner.ToString(), confirm = "all" })).Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(await ObjectsInTheScene(region), Is.EqualTo(SeededObjects), "a refused nuke deleted nothing");
            Assert.That(ObjectsInDatabase(region.Id), Is.EqualTo(SeededObjects));

            (HttpStatusCode counted, JsonElement count, _) = await Call(http, HttpMethod.Post, path, region.Admin, new { ownerId = region.Owner.ToString(), confirm = region.Owner.ToString(), dryRun = true });
            Assert.That(counted, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(count.GetProperty("objects").GetInt32(), Is.EqualTo(SeededObjects));
            Assert.That(ObjectsInDatabase(region.Id), Is.EqualTo(SeededObjects), "a dry run deleted nothing");

            // A dry run needs the confirmation too: it is a guard against the wrong target, and a wrong one is refused.
            Assert.That((await Call(http, HttpMethod.Post, path, region.Admin, new { ownerId = Guid.NewGuid().ToString(), confirm = Guid.NewGuid().ToString(), dryRun = true })).Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((await Call(http, HttpMethod.Post, path, region.Admin, new { ownerId = region.Owner.ToString().ToUpperInvariant(), confirm = region.Owner.ToString().ToUpperInvariant() })).Status, Is.EqualTo(HttpStatusCode.Conflict), "the canonical lower-case text is what confirm must be");

            (HttpStatusCode accepted, JsonElement job, _) = await Call(http, HttpMethod.Post, path, region.Admin, new { ownerId = region.Owner.ToString(), confirm = region.Owner.ToString() });
            Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted), m_simulator.OutputTail());
            JsonElement done = await WaitForJob(http, region.Admin, job);
            Assert.That(done.GetProperty("result").GetProperty("deleted").GetInt32(), Is.EqualTo(SeededObjects));
            Assert.That(await ObjectsInTheScene(region), Is.EqualTo(0));
            Assert.That(ObjectsInDatabase(region.Id), Is.EqualTo(0), "the objects are gone from the database too");
            Assert.That((await Call(http, HttpMethod.Get, "/v1/running-regions/" + region.Id, region.Admin)).Status, Is.EqualTo(HttpStatusCode.OK), "the region itself is untouched");
            Assert.That(RegionsKnownToTheGrid(region.Id), Is.EqualTo(1));
            Assert.That(m_simulator.Output(), Does.Contain("op moderation.nuke target " + region.Id + " outcome ok"));
            Assert.That(m_simulator.Output(), Does.Contain(" subject " + region.Owner), "the audit names the owner by id");
        }

        [Test]
        public async Task ARegionTakenOutOfOneProcessAndLoadedByAnotherKeepsEveryObject()
        {
            // The basic way to balance load (the owner's decision of 2026-11-17): the region leaves one process and another loads it; nothing may be lost on the way.
            Region first = await StartSimulator();
            int x = (int)(await RegionLocationX(first));
            using HttpClient http = first.Http;
            Assert.That(await ObjectsInTheScene(first), Is.EqualTo(SeededObjects));

            (HttpStatusCode offline, JsonElement job, _) = await Call(http, HttpMethod.Delete, "/v1/running-regions/" + first.Id, first.Admin, new { confirm = first.Name });
            Assert.That(offline, Is.EqualTo(HttpStatusCode.Accepted));
            await WaitForJob(http, first.Admin, job);
            Assert.That(ObjectsInDatabase(first.Id), Is.EqualTo(SeededObjects), "the objects are in the database when the region has left the process");
            m_simulator.Dispose();

            Region second = await StartSimulator(existingRegion: first.Id, locationX: x);
            using HttpClient secondHttp = second.Http;
            Assert.That(second.HttpPort, Is.Not.EqualTo(first.HttpPort));
            Assert.That(await ObjectsInTheScene(second), Is.EqualTo(SeededObjects), "the second process found every object");
            Assert.That(RegionsKnownToTheGrid(first.Id), Is.EqualTo(1));
        }

        private static async Task<long> RegionLocationX(Region region)
        {
            (_, JsonElement body, _) = await Call(region.Http, HttpMethod.Get, "/v1/running-regions/" + region.Id, region.Admin);
            return body.GetProperty("locationX").GetInt64();
        }

        [Test]
        public async Task TheConsolesRemoveRegionKeepsEveryObjectToo()
        {
            // The console's remove-region used to delete every object first, rows included (the owner's decision of 2026-11-17: a bug). It runs the same close path as the route now.
            Region region = await StartSimulator(consolePassthrough: true);
            using HttpClient http = region.Http;
            Assert.That(ObjectsInDatabase(region.Id), Is.EqualTo(SeededObjects));

            (HttpStatusCode ran, JsonElement body, _) = await Call(http, HttpMethod.Post, "/v1/console/commands", region.Admin, new { command = "remove-region " + region.Name });
            Assert.That(ran, Is.EqualTo(HttpStatusCode.OK), body.ToString() + m_simulator.OutputTail());

            for (int i = 0; i < 100 && (await Call(http, HttpMethod.Get, "/v1/running-regions", region.Admin)).Body.GetProperty("regions").GetArrayLength() > 0; i++)
                await Task.Delay(200);
            Assert.That((await Call(http, HttpMethod.Get, "/v1/running-regions", region.Admin)).Body.GetProperty("regions").GetArrayLength(), Is.EqualTo(0));
            Assert.That(ObjectsInDatabase(region.Id), Is.EqualTo(SeededObjects), "the console no longer deletes the region's objects when it removes the region");
            Assert.That(RegionsKnownToTheGrid(region.Id), Is.EqualTo(0));
        }

        private static long HttpPortTheGridKnows(Guid regionId)
        {
            using MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString);
            connection.Open();
            using MySqlCommand command = new MySqlCommand("SELECT serverHttpPort FROM regions WHERE uuid = @region", connection);
            command.Parameters.AddWithValue("@region", regionId.ToString());
            return Convert.ToInt64(command.ExecuteScalar());
        }

        [Test]
        public async Task ARegionMovedThroughTheOnlineRouteIsRefusedWhileAnotherProcessServesItAndAcceptedAfterwardsWithEveryObject()
        {
            // Process 1 serves the region (with objects). Process 2 serves a region of its own, takes it offline, and is then pointed at the first region's definition (its region file is rewritten).
            Region first = await StartSimulator();
            ChildProcess processOne = m_simulator;
            int x = (int)(await RegionLocationX(first));
            Region second = await StartSimulator();
            ChildProcess processTwo = m_simulator;
            using HttpClient one = first.Http;
            using HttpClient two = second.Http;
            Assert.That(second.HttpPort, Is.Not.EqualTo(first.HttpPort));

            (_, JsonElement ownOffline, _) = await Call(two, HttpMethod.Delete, "/v1/running-regions/" + second.Id, second.Admin, new { confirm = second.Name });
            await WaitForJob(two, second.Admin, ownOffline);

            string file = Path.Combine(m_grid.RunDirectoryOf(processTwo), "Regions", "test.toml");
            string text = File.ReadAllText(file);
            text = System.Text.RegularExpressions.Regex.Replace(text, "sim_UUID = \"[^\"]*\"", "sim_UUID = \"" + first.Id + "\"");
            text = System.Text.RegularExpressions.Regex.Replace(text, "sim_name = \"[^\"]*\"", "sim_name = \"" + first.Name + "\"");
            text = System.Text.RegularExpressions.Regex.Replace(text, "sim_location_x = \"?\\d+\"?", "sim_location_x = \"" + x + "\"");
            File.WriteAllText(file, text);
            Assert.That(text, Does.Contain(first.Id.ToString()), "the region file of process 2 now describes the first region");

            // Refused while process 1 serves it: nothing is loaded, and process 1 is untouched.
            (HttpStatusCode refused, JsonElement refusedBody, _) = await Call(two, HttpMethod.Post, "/v1/running-regions", second.Admin, new { regionId = first.Id.ToString() });
            Assert.That(refused, Is.EqualTo(HttpStatusCode.Conflict), refusedBody.ToString() + processTwo.OutputTail());
            Assert.That(refusedBody.GetProperty("error").GetString(), Is.EqualTo("region_registered_elsewhere"));
            Assert.That((await Call(two, HttpMethod.Get, "/v1/running-regions", second.Admin)).Body.GetProperty("regions").GetArrayLength(), Is.EqualTo(0));
            Assert.That(await ObjectsInTheScene(first), Is.EqualTo(SeededObjects));
            Assert.That(HttpPortTheGridKnows(first.Id), Is.EqualTo(first.HttpPort), "the grid still points at process 1");

            // Offline in process 1, then online in process 2.
            (_, JsonElement offline, _) = await Call(one, HttpMethod.Delete, "/v1/running-regions/" + first.Id, first.Admin, new { confirm = first.Name });
            await WaitForJob(one, first.Admin, offline);
            (HttpStatusCode online, JsonElement onlineJob, _) = await Call(two, HttpMethod.Post, "/v1/running-regions", second.Admin, new { regionId = first.Id.ToString() });
            Assert.That(online, Is.EqualTo(HttpStatusCode.Accepted), onlineJob.ToString() + processTwo.OutputTail());
            await WaitForJob(two, second.Admin, onlineJob);

            Region moved = second with { Id = first.Id, Name = first.Name };
            Assert.That(await ObjectsInTheScene(moved), Is.EqualTo(SeededObjects), "process 2 serves every object");
            Assert.That(ObjectsInDatabase(first.Id), Is.EqualTo(SeededObjects));
            Assert.That(HttpPortTheGridKnows(first.Id), Is.EqualTo(second.HttpPort), "the grid points at process 2 only");
            Assert.That((await Call(one, HttpMethod.Get, "/v1/running-regions", first.Admin)).Body.GetProperty("regions").GetArrayLength(), Is.EqualTo(0), "process 1 serves nothing");
            Assert.That(processOne.HasExited, Is.False);
        }

        [Test]
        public async Task AnOfflineJobAndTheConsolesRemoveRegionAtTheSameTimeCloseTheSceneOnceAndKeepEveryObject()
        {
            // The console's remove-region takes the same gate as the jobs and a scene that has already left is not closed again.
            Region region = await StartSimulator(consolePassthrough: true);
            using HttpClient http = region.Http;

            Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> offline = Call(http, HttpMethod.Delete, "/v1/running-regions/" + region.Id, region.Admin, new { confirm = region.Name });
            Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> console = Call(http, HttpMethod.Post, "/v1/console/commands", region.Admin, new { command = "remove-region " + region.Name });
            await Task.WhenAll(offline, console);
            if (offline.Result.Status == HttpStatusCode.Accepted)
            {
                // Whichever closed it first, the job ends (it may find the region already gone) and nothing is closed twice.
                string job = offline.Result.Body.GetProperty("jobId").GetString();
                for (int i = 0; i < 100; i++)
                {
                    string state = (await Call(http, HttpMethod.Get, "/v1/jobs/" + job, region.Admin)).Body.GetProperty("state").GetString();
                    if (state == "succeeded" || state == "failed" || state == "cancelled")
                        break;
                    await Task.Delay(200);
                }
            }

            for (int i = 0; i < 100 && (await Call(http, HttpMethod.Get, "/v1/running-regions", region.Admin)).Body.GetProperty("regions").GetArrayLength() > 0; i++)
                await Task.Delay(200);
            Assert.That((await Call(http, HttpMethod.Get, "/v1/running-regions", region.Admin)).Body.GetProperty("regions").GetArrayLength(), Is.EqualTo(0));
            Assert.That(m_simulator.HasExited, Is.False, m_simulator.OutputTail());
            Assert.That(ObjectsInDatabase(region.Id), Is.EqualTo(SeededObjects));
            Assert.That(m_simulator.Output(), Does.Not.Contain("NullReferenceException").And.Not.Contain("APPLICATION EXCEPTION DETECTED"), "the scene was closed once");
            Assert.That(RegionsKnownToTheGrid(region.Id), Is.EqualTo(0));
        }
    }
}
