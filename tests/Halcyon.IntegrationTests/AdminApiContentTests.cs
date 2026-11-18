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
using Halcyon.Configuration;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.IntegrationTests.OperatorTooling;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.CoreModules.World.Serializer;
using Halcyon.Region.CoreModules.World.Terrain;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The content routes and the estates routes of handoff brief 43 stage 3 against the real simulator, the real grid servers and MySQL, with the admin API's tokens in a Valkey container: an archive an
    /// administrator put in the content folder is listed, loaded into a region as a job whose events are watched to the end, and saved under a second name with the same objects; a save over an
    /// existing name is <c>409 file_exists</c> and leaves the file as it was, a missing name is <c>404 file_not_found</c>, a name with a separator, a drive letter, a line break or a NUL is
    /// <c>400 invalid_file_name</c> and touches nothing; a cancelled save leaves nothing under its name; the audit line carries the file name and never the folder's path. The estate routes are
    /// served by the real user server over the estate tables the simulator's region wrote.
    /// </summary>
    [TestFixture]
    public class AdminApiContentTests
    {
        private const string ValkeyImage = "valkey/valkey:9.1";
        private const string Password = "content-test-password";
        private const int SeededObjects = 3;

        private IContainer m_valkey;
        private TestGrid m_grid;
        private HttpClient m_users;
        private ChildProcess m_simulator;
        private readonly List<string> m_directories = new List<string>();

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
            foreach (string directory in m_directories)
            {
                try
                {
                    Directory.Delete(directory, true);
                }
                catch (IOException)
                {
                }
            }
            m_directories.Clear();
        }

        private sealed record Rig(HttpClient Http, Guid RegionId, string RegionName, string Admin, string ContentDirectory, UUID AdminUser, string AdminName);

        private static IConfigSource EmptyConfig()
        {
            ConfigSource config = new ConfigSource();
            config.AddConfig("Startup");
            return config;
        }

        /// <summary>Copyable objects in the region's database before the process starts, as a region in use would have (an archive load keeps no-copy objects).</summary>
        private static void SeedObjects(Guid regionId)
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
                    part.BaseMask = part.OwnerMask = part.GroupMask = part.EveryoneMask = part.NextOwnerMask = 0x7FFFFFFF;
                    SceneObjectGroup group = new SceneObjectGroup(part);
                    scene.AddNewSceneObject(group, false);
                    groups.Add(group);
                }
                store.BulkStoreObjects(groups);
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
                store.Dispose();
            }
        }

        /// <summary>An archive of a few copyable objects, as an administrator would put one in the folder: made here with the archiver, in a scene of its own.</summary>
        private static async Task MakeArchive(string path, int objects)
        {
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new SerializationEngine());
            Scene scene = SceneHelper.CreateFullScene(9000, 1000, 1000);
            try
            {
                IConfigSource config = EmptyConfig();
                TerrainModule terrain = new TerrainModule();
                terrain.Initialize(config);
                terrain.AddRegion(scene);
                new SerializerModule().Initialize(scene, config);
                ArchiverModule archiver = new ArchiverModule();
                archiver.Initialize(scene, config);

                UUID owner = UUID.Random();
                for (int i = 1; i <= objects; i++)
                {
                    SceneObjectPart part = new SceneObjectPart(owner, PrimitiveBaseShape.CreateSphere(), new Vector3(10 + i, 20, 30), Quaternion.Identity, Vector3.Zero, false) { Name = "From the archive " + i };
                    scene.AddNewSceneObject(new SceneObjectGroup(part), false);
                }

                await archiver.SaveArchiveAsync(path, false, null, false, CancellationToken.None);
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        private async Task<Rig> StartSimulator()
        {
            string last = WebsiteAccountTests.UniqueSurname();
            UUID admin = WebsiteAccountTests.RegisterLikeTheWebsite("Content", last, Password, "content-" + last + "@example.org", godLevel: 250);
            AdminAccessSupport.GrantEverything(admin);

            string contentDirectory = Path.Combine(Path.GetTempPath(), "halcyon-it-content-" + Guid.NewGuid().ToString("N"));
            m_directories.Add(contentDirectory);

            Guid regionId = Guid.NewGuid();
            SeedObjects(regionId);

            int httpPort = ChildProcess.FreeTcpPort();
            int apiPort = ChildProcess.FreeTcpPort();
            string resp = Resp;
            m_simulator = m_grid.StartSimulator(httpPort, regionId, null, config =>
            {
                IConfig api = config.Configs["AdminApi"] ?? config.AddConfig("AdminApi");
                api.Set("enabled", true);
                api.Set("listen", "127.0.0.1:" + apiPort);
                api.Set("token_store", "resp");
                api.Set("content_directory", contentDirectory);
                api.Set("console_passthrough", false);
                api.Set("rate_limit_destructive_per_minute", 0);
                api.Set("rate_limit_write_per_minute", 0);
                IConfig store = config.Configs["SharedStore"] ?? config.AddConfig("SharedStore");
                store.Set("connection", resp);
            }, TestGrid.UniqueRegionX());

            await m_simulator.WaitForHttp("http://127.0.0.1:" + httpPort + "/health/live", TimeSpan.FromSeconds(120));
            await m_simulator.WaitForOutput("[LOADREGIONS]: Creating Region", TimeSpan.FromSeconds(60));
            await m_simulator.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));

            HttpClient http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + apiPort), Timeout = TimeSpan.FromSeconds(60) };
            using HttpResponseMessage login = await m_users.PostAsJsonAsync("/v1/auth/login", new { name = "Content " + last, password = Password });
            string body = await login.Content.ReadAsStringAsync();
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            string token = JsonDocument.Parse(body).RootElement.GetProperty("token").GetString();

            (_, JsonElement list, _) = await Call(http, HttpMethod.Get, "/v1/running-regions", token);
            string name = list.GetProperty("regions")[0].GetProperty("name").GetString();
            return new Rig(http, regionId, name, token, contentDirectory, admin, "Content " + last);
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

        /// <summary>
        /// Watches a job's events to its end: the event stream is replayed from the start of this process's run (<c>Last-Event-ID</c> of the run tag and 0), so the job's whole life is read, in order, however
        /// quickly it ran.
        /// </summary>
        private static async Task<List<JsonElement>> WatchJob(HttpClient http, string token, string jobId)
        {
            string run = jobId.Substring(0, jobId.IndexOf('-'));
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "/v1/events");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("Last-Event-ID", run + "-0");
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using StreamReader reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));

            List<JsonElement> mine = new List<JsonElement>();
            string eventName = null;
            string line;
            while ((line = await reader.ReadLineAsync(timeout.Token)) != null)
            {
                if (line.StartsWith("event: ", StringComparison.Ordinal))
                {
                    eventName = line.Substring("event: ".Length);
                }
                else if (line.StartsWith("data: ", StringComparison.Ordinal) && eventName == "job")
                {
                    JsonElement job = JsonDocument.Parse(line.Substring("data: ".Length)).RootElement.Clone();
                    if (job.GetProperty("jobId").GetString() != jobId)
                        continue;
                    mine.Add(job);
                    string state = job.GetProperty("state").GetString();
                    if (state == "succeeded" || state == "failed" || state == "cancelled")
                        return mine;
                }
            }

            Assert.Fail("The event stream ended before the job finished: " + jobId);
            return mine;
        }

        private static async Task<JsonElement> JobDone(HttpClient http, string token, JsonElement accepted, string expected = "succeeded")
        {
            string jobId = accepted.GetProperty("jobId").GetString();
            List<JsonElement> events = await WatchJob(http, token, jobId);
            Assert.That(events.Select(e => e.GetProperty("state").GetString()).First(), Is.AnyOf("queued", "running"), "the job's first event is its start");
            JsonElement last = events[^1];
            Assert.That(last.GetProperty("state").GetString(), Is.EqualTo(expected), last.ToString());
            return last;
        }

        private static async Task<int> ObjectsInTheScene(Rig rig)
        {
            (HttpStatusCode status, JsonElement body, _) = await Call(rig.Http, HttpMethod.Post, "/v1/running-regions/" + rig.RegionId + "/nuke", rig.Admin, new { ownerId = "all", confirm = "all", dryRun = true });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.ToString());
            return body.GetProperty("objects").GetInt32();
        }

        private static string Sha(string path)
        {
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        }

        private static string[] Names(Rig rig)
        {
            return Directory.EnumerateFileSystemEntries(rig.ContentDirectory).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        }

        [Test]
        public async Task AnArchiveInTheContentFolderIsListedLoadedAsAJobAndSavedUnderASecondNameWithTheSameObjects()
        {
            Rig rig = await StartSimulator();
            using HttpClient http = rig.Http;
            string region = "/v1/running-regions/" + rig.RegionId;
            Assert.That(await ObjectsInTheScene(rig), Is.EqualTo(SeededObjects), "the objects were loaded at start: " + m_simulator.OutputTail());

            // The administrator puts a small archive in the folder by their own means; the API lists it by name.
            await MakeArchive(Path.Combine(rig.ContentDirectory, "plaza.oar"), 2);
            (HttpStatusCode listed, JsonElement listing, _) = await Call(http, HttpMethod.Get, "/v1/process/content", rig.Admin);
            Assert.That(listed, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(listing.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("name").GetString()), Is.EqualTo(new[] { "plaza.oar" }));
            Assert.That(listing.ToString(), Does.Not.Contain(rig.ContentDirectory), "never the folder's path");

            // The dry run counts, and a refused request changes nothing.
            (_, JsonElement dry, _) = await Call(http, HttpMethod.Post, region + "/archives:load", rig.Admin, new { file = "plaza.oar", confirm = "load", dryRun = true });
            Assert.That((dry.GetProperty("archiveObjects").GetInt32(), dry.GetProperty("regionObjects").GetInt32()), Is.EqualTo((2, SeededObjects)));
            (HttpStatusCode missing, JsonElement missingBody, _) = await Call(http, HttpMethod.Post, region + "/archives:load", rig.Admin, new { file = "plaza.oar" });
            Assert.That((missing, missingBody.GetProperty("expected").GetString()), Is.EqualTo((HttpStatusCode.BadRequest, "load")));
            Assert.That((await Call(http, HttpMethod.Post, region + "/archives:load", rig.Admin, new { file = "plaza.oar", confirm = "LOAD" })).Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(await ObjectsInTheScene(rig), Is.EqualTo(SeededObjects), "a dry run and a refused request loaded nothing");

            // The load: a job, its events watched to the end, and the region holds what the archive held.
            (HttpStatusCode accepted, JsonElement job, HttpResponseMessage response) = await Call(http, HttpMethod.Post, region + "/archives:load", rig.Admin, new { file = "plaza.oar", confirm = "load" });
            Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted), m_simulator.OutputTail());
            Assert.That(response.Headers.Location?.ToString(), Does.StartWith("/v1/jobs/"));
            JsonElement done = await JobDone(http, rig.Admin, job);
            Assert.That(done.GetProperty("result").GetProperty("objectsLoaded").GetInt32(), Is.EqualTo(2), m_simulator.OutputTail());
            Assert.That(await ObjectsInTheScene(rig), Is.EqualTo(2), "the seeded objects were replaced by the archive's");

            // Saved under a second name: a job again, the same two objects.
            (HttpStatusCode saving, JsonElement saveJob, _) = await Call(http, HttpMethod.Post, region + "/archives:save", rig.Admin, new { file = "second.oar", storeAssets = false });
            Assert.That(saving, Is.EqualTo(HttpStatusCode.Accepted));
            JsonElement saved = await JobDone(http, rig.Admin, saveJob);
            Assert.That(saved.GetProperty("result").GetProperty("objects").GetInt32(), Is.EqualTo(2));
            Assert.That(Names(rig), Is.EqualTo(new[] { "plaza.oar", "second.oar" }), "no temporary file is left");
            (_, JsonElement secondDry, _) = await Call(http, HttpMethod.Post, region + "/archives:load", rig.Admin, new { file = "second.oar", confirm = "load", dryRun = true });
            Assert.That(secondDry.GetProperty("archiveObjects").GetInt32(), Is.EqualTo(2), "the saved archive holds the objects the region held");

            // A save to the first name without overwrite is 409 file_exists and leaves the file as it was.
            string before = Sha(Path.Combine(rig.ContentDirectory, "plaza.oar"));
            (HttpStatusCode exists, JsonElement existsBody, _) = await Call(http, HttpMethod.Post, region + "/archives:save", rig.Admin, new { file = "plaza.oar", storeAssets = false });
            Assert.That((exists, existsBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.Conflict, "file_exists")));
            Assert.That(Sha(Path.Combine(rig.ContentDirectory, "plaza.oar")), Is.EqualTo(before));

            // The audit line carries the file name, the operation and the administrator's id, and never the folder's path or the token.
            string log = m_simulator.Output();
            Assert.That(log, Does.Contain("op content.archive.load").And.Contain("file plaza.oar").And.Contain("op content.archive.save"));
            Assert.That(log, Does.Contain("user " + rig.AdminUser.Guid.ToString("D")));
            Assert.That(log, Does.Not.Contain(rig.ContentDirectory), "the folder's path is in no log line");
            Assert.That(log, Does.Not.Contain(rig.Admin));
        }

        [Test]
        public async Task AMissingFileIs404AndABadNameIs400AndTouchesNothingAndTheScopesAreSeparate()
        {
            Rig rig = await StartSimulator();
            using HttpClient http = rig.Http;
            string region = "/v1/running-regions/" + rig.RegionId;
            await MakeArchive(Path.Combine(rig.ContentDirectory, "plaza.oar"), 1);
            string[] before = Names(rig);

            (HttpStatusCode missing, JsonElement missingBody, _) = await Call(http, HttpMethod.Post, region + "/archives:load", rig.Admin, new { file = "missing.oar", confirm = "load" });
            Assert.That((missing, missingBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.NotFound, "file_not_found")));

            foreach (string bad in new[] { "../plaza.oar", "..\\plaza.oar", "sub/plaza.oar", "sub\\plaza.oar", "C:plaza.oar", "C:\\plaza.oar", "plaza\nquit.oar", "plaza\0.oar", ".plaza.oar", "plaza.oar.", "nul", "a b.oar", new string('x', 256) })
            {
                (HttpStatusCode status, JsonElement body, _) = await Call(http, HttpMethod.Post, region + "/archives:load", rig.Admin, new { file = bad, confirm = "load" });
                Assert.That((status, body.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.BadRequest, "invalid_file_name")), bad.Replace("\n", "\\n").Replace("\0", "\\0"));
                Assert.That((await Call(http, HttpMethod.Post, region + "/archives:save", rig.Admin, new { file = bad, storeAssets = false, overwrite = true })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            }

            Assert.That(Names(rig), Is.EqualTo(before), "nothing was created or removed");
            Assert.That(await ObjectsInTheScene(rig), Is.EqualTo(SeededObjects));

            // A service token with content:read can list and scan and cannot load or save; one with content:write cannot list.
            string reader = await ServiceToken(rig, "content:read", "jobs:read");
            string writer = await ServiceToken(rig, "content:write", "jobs:read");
            Assert.That((await Call(http, HttpMethod.Get, "/v1/process/content", reader)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Call(http, HttpMethod.Post, region + "/archives:scan", reader, new { file = "plaza.oar" })).Status, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That((await Call(http, HttpMethod.Post, region + "/archives:load", reader, new { file = "plaza.oar", confirm = "load" })).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await Call(http, HttpMethod.Get, "/v1/process/content", writer)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await Call(http, HttpMethod.Get, "/v1/process/content", null)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await ObjectsInTheScene(rig), Is.EqualTo(SeededObjects), "a refused request loaded nothing");
        }

        private async Task<string> ServiceToken(Rig rig, params string[] scopes)
        {
            // Made at the user server by the administrator's own login: the creator must hold each scope.
            (HttpStatusCode status, JsonElement body, _) = await Call(m_users, HttpMethod.Post, "/v1/tokens", rig.Admin, new { label = "content test", scopes });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), body.ToString());
            return body.GetProperty("token").GetString();
        }

        [Test]
        public async Task ASaveThatIsCancelledLeavesNothingUnderItsNameOrItIsComplete()
        {
            Rig rig = await StartSimulator();
            using HttpClient http = rig.Http;
            string region = "/v1/running-regions/" + rig.RegionId;
            File.WriteAllText(Path.Combine(rig.ContentDirectory, "taken.oar"), "the first file");
            string before = Sha(Path.Combine(rig.ContentDirectory, "taken.oar"));

            // Cancelled at once: whether the job stops before it finishes is a race on a region this small, so both ends are checked: a cancelled job left nothing under its name (and no
            // temporary file), a finished one left a whole file. The unit tests hold a save open to cancel it deterministically.
            (_, JsonElement job, _) = await Call(http, HttpMethod.Post, region + "/archives:save", rig.Admin, new { file = "taken.oar", storeAssets = false, overwrite = true });
            (HttpStatusCode cancel, _, _) = await Call(http, HttpMethod.Delete, "/v1/jobs/" + job.GetProperty("jobId").GetString(), rig.Admin);
            Assert.That(cancel, Is.AnyOf(HttpStatusCode.OK, HttpStatusCode.Accepted, HttpStatusCode.Conflict, HttpStatusCode.NotFound), "cancelled, or too late (409: it has finished)");

            List<JsonElement> events = await WatchJob(http, rig.Admin, job.GetProperty("jobId").GetString());
            string state = events[^1].GetProperty("state").GetString();
            Assert.That(Names(rig), Is.EqualTo(new[] { "taken.oar" }), "no temporary file is left");
            if (state == "cancelled")
                Assert.That(Sha(Path.Combine(rig.ContentDirectory, "taken.oar")), Is.EqualTo(before), "the first file is as it was");
            else
                Assert.That(new FileInfo(Path.Combine(rig.ContentDirectory, "taken.oar")).Length, Is.GreaterThan("the first file".Length), "a finished save is a whole archive");
        }

        [Test]
        public async Task TerrainIsChangedSavedAndLoadedThroughTheRoutesAndTheRegionSeesIt()
        {
            Rig rig = await StartSimulator();
            using HttpClient http = rig.Http;
            string region = "/v1/running-regions/" + rig.RegionId;

            Assert.That((await Call(http, HttpMethod.Post, region + "/terrain:fill", rig.Admin, new { value = 18.0 })).Status, Is.EqualTo(HttpStatusCode.BadRequest), "fill needs its confirmation");
            Assert.That((await Call(http, HttpMethod.Post, region + "/terrain:fill", rig.Admin, new { value = 18.0, confirm = "fill" })).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Call(http, HttpMethod.Post, region + "/terrain:elevate", rig.Admin, new { amount = 2.5 })).Status, Is.EqualTo(HttpStatusCode.OK));
            (HttpStatusCode saved, JsonElement savedBody, _) = await Call(http, HttpMethod.Post, region + "/terrain:save", rig.Admin, new { file = "flat.r32" });
            Assert.That((saved, savedBody.GetProperty("file").GetString()), Is.EqualTo((HttpStatusCode.OK, "flat.r32")));
            Assert.That(Names(rig), Is.EqualTo(new[] { "flat.r32" }));
            Assert.That((await Call(http, HttpMethod.Post, region + "/terrain:save", rig.Admin, new { file = "flat.r32" })).Body.GetProperty("error").GetString(), Is.EqualTo("file_exists"));

            Assert.That((await Call(http, HttpMethod.Post, region + "/terrain:fill", rig.Admin, new { value = 40.0, confirm = "fill" })).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Call(http, HttpMethod.Post, region + "/terrain:load", rig.Admin, new { file = "flat.r32", confirm = "load" })).Status, Is.EqualTo(HttpStatusCode.OK), m_simulator.OutputTail());
            Assert.That((await Call(http, HttpMethod.Post, region + "/terrain:save", rig.Admin, new { file = "again.r32" })).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(File.ReadAllBytes(Path.Combine(rig.ContentDirectory, "again.r32")), Is.EqualTo(File.ReadAllBytes(Path.Combine(rig.ContentDirectory, "flat.r32"))),
                "what was loaded back is what was saved (the region's terrain is the file's again)");
        }

        // ---- estates, over the real user server and the estate the simulator's region wrote ----

        [Test]
        public async Task AnEstateIsListedShownAndItsOwnerManagersAndRegionsAreSetByTheUserServer()
        {
            Rig rig = await StartSimulator();
            using HttpClient http = rig.Http;

            // The region wrote its estate when it started (a new estate, with the region in the map): the user server reads it.
            MySQLEstateStore store = new MySQLEstateStore();
            store.Initialize(HalcyonDatabase.CoreConnectionString);
            EstateSettings estate = store.LoadEstateSettings(new UUID(rig.RegionId));
            Assert.That(estate, Is.Not.Null, "the region has an estate");

            (HttpStatusCode shown, JsonElement body, _) = await Call(m_users, HttpMethod.Get, "/v1/estates/" + estate.EstateID, rig.Admin);
            Assert.That(shown, Is.EqualTo(HttpStatusCode.OK), body.ToString());
            Assert.That(body.GetProperty("regions").EnumerateArray().Select(r => r.GetString()), Does.Contain(rig.RegionId.ToString("D")));
            (_, JsonElement list, _) = await Call(m_users, HttpMethod.Get, "/v1/estates?limit=200", rig.Admin);
            Assert.That(list.GetProperty("estates").GetArrayLength(), Is.GreaterThan(0));

            // Owner and managers: the administrator's own account is one that exists.
            string account = rig.AdminUser.Guid.ToString("D");
            // The region is running: it would write the estate's old owner and managers back at its next estate save, so the change is refused until it is offline.
            (HttpStatusCode running, JsonElement runningBody, _) = await Call(m_users, HttpMethod.Put, "/v1/estates/" + estate.EstateID + "/owner", rig.Admin, new { ownerId = account });
            Assert.That((running, runningBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.Conflict, "estate_region_running")), m_simulator.OutputTail());
            Assert.That((await Call(m_users, HttpMethod.Put, "/v1/estates/" + estate.EstateID + "/managers", rig.Admin, new { managers = new[] { account } })).Body.GetProperty("error").GetString(), Is.EqualTo("estate_region_running"));
            Assert.That(store.LoadEstateSettings(new UUID(rig.RegionId)).EstateOwner, Is.EqualTo(estate.EstateOwner), "nothing was written");
            (HttpStatusCode offline, JsonElement offlineJob, _) = await Call(http, HttpMethod.Delete, "/v1/running-regions/" + rig.RegionId, rig.Admin, new { confirm = rig.RegionName });
            Assert.That(offline, Is.EqualTo(HttpStatusCode.Accepted));
            await JobDone(http, rig.Admin, offlineJob);

            (HttpStatusCode owner, JsonElement ownerBody, _) = await Call(m_users, HttpMethod.Put, "/v1/estates/" + estate.EstateID + "/owner", rig.Admin, new { ownerId = account });
            Assert.That(owner, Is.EqualTo(HttpStatusCode.OK), ownerBody.ToString());
            Assert.That(ownerBody.GetProperty("revocation").GetString(), Is.AnyOf("applied", "recorded", "no_store", "not_needed"));
            Assert.That(store.LoadEstateSettings(new UUID(rig.RegionId)).EstateOwner, Is.EqualTo(rig.AdminUser), "the owner is in the table");
            // The owner became the administrator's own account, so its tokens were revoked (a role change does that); log in again for the next calls.
            string token = await LogIn(rig);
            Assert.That((await Call(m_users, HttpMethod.Get, "/v1/estates", rig.Admin)).Status, Is.EqualTo(HttpStatusCode.Unauthorized), "the old token is revoked");
            (HttpStatusCode nobody, JsonElement nobodyBody, _) = await Call(m_users, HttpMethod.Put, "/v1/estates/" + estate.EstateID + "/owner", token, new { ownerId = Guid.NewGuid().ToString() });
            Assert.That((nobody, nobodyBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.NotFound, "user_not_found")));

            (HttpStatusCode managers, JsonElement managersBody, _) = await Call(m_users, HttpMethod.Put, "/v1/estates/" + estate.EstateID + "/managers", token, new { managers = new[] { account } });
            Assert.That(managers, Is.EqualTo(HttpStatusCode.OK), managersBody.ToString());
            Assert.That(store.LoadEstateSettings(new UUID(rig.RegionId)).EstateManagers, Does.Contain(rig.AdminUser));

            // A region goes into another estate: put it there, and the map says so.
            EstateSettings other = store.LoadEstateSettings(UUID.Random(), "Another estate", UUID.Random(), true);
            string again = await LogIn(rig);
            (HttpStatusCode moved, JsonElement movedBody, _) = await Call(m_users, HttpMethod.Put, "/v1/estates/" + other.EstateID + "/regions/" + rig.RegionId, again, new { });
            Assert.That(moved, Is.EqualTo(HttpStatusCode.OK), movedBody.ToString());
            Assert.That(movedBody.GetProperty("previousEstateId").GetUInt32(), Is.EqualTo(estate.EstateID));
            Assert.That(store.GetEstateRegions(other.EstateID), Does.Contain(new UUID(rig.RegionId)));
            (HttpStatusCode unknown, JsonElement unknownBody, _) = await Call(m_users, HttpMethod.Put, "/v1/estates/" + other.EstateID + "/regions/" + Guid.NewGuid(), again, new { });
            Assert.That((unknown, unknownBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.NotFound, "region_not_found")));
        }

        private async Task<string> LogIn(Rig rig)
        {
            // An estate change revokes the tokens of the accounts it names, the administrator's own among them here: log in again.
            using HttpResponseMessage login = await m_users.PostAsJsonAsync("/v1/auth/login", new { name = rig.AdminName, password = Password });
            string text = await login.Content.ReadAsStringAsync();
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK), text);
            return JsonDocument.Parse(text).RootElement.GetProperty("token").GetString();
        }
    }
}
