using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.Framework;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;
using Halcyon.Framework.Console;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Security;
using Halcyon.Testing;
using LibreMetaverse;
using log4net.Core;
using log4net.Layout;
using NUnit.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// Stage 4 of handoff brief 43 (ADR 0037): the diagnostics reads of a region process (<c>show users</c>, <c>show owners</c>, <c>show object</c>, <c>show caps</c> as JSON) with a schema test each, over HTTP
    /// against real scenes with a seeded agent, a seeded object and seeded capabilities; and the secret scan, which runs every route of the process with every scope and its log stream and fails if anything
    /// in an answer is a capability path, the token used, a connection string, a password hash or an email address.
    /// </summary>
    public sealed partial class SimulatorOperationRoutesTests
    {
        /// <summary>A capabilities module that holds what the test registered, as the real one holds an agent's.</summary>
        private sealed class SeededCaps : ICapabilitiesModule
        {
            private readonly Dictionary<UUID, Caps> m_caps = new Dictionary<UUID, Caps>();

            public Caps Add(Scene scene, UUID agent, string capsPath)
            {
                Caps caps = new Caps(scene.CommsManager.HttpServer, capsPath, agent, scene.RegionInfo.RegionName);
                m_caps[agent] = caps;
                return caps;
            }

            public ICapsControl CreateCaps(UUID agentId, string capsPath) { throw new NotSupportedException(); }

            public void RemoveCaps(UUID agentId) { m_caps.Remove(agentId); }

            public Caps GetCapsForUser(UUID agentId) { return m_caps.TryGetValue(agentId, out Caps caps) ? caps : null; }

            public string GetCapsPath(UUID agentId) { return m_caps.TryGetValue(agentId, out Caps caps) ? caps.CapsObjectPath : null; }
        }

        private static uint s_localIds = 9000;

        private static UUID AddAgent(Scene scene, bool root, string name = null)
        {
            name ??= "Mock User";
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = scene, NameOverride = name };
            string[] words = name.Split(' ');
            ScenePresence presence = new ScenePresence(scene, 256f, client) { UUID = client.AgentId, LocalId = s_localIds++, IsChildAgent = !root, Firstname = words[0], Lastname = words[1] };
            scene.SceneContents.ScenePresences[client.AgentId] = presence;
            return client.AgentId;
        }

        private static SceneObjectGroup AddLinkedObject(Scene scene, UUID owner, string rootName, string childName)
        {
            SceneObjectPart root = SceneUtil.RandomSOP(rootName, s_localIds++);
            root.OwnerID = owner;
            SceneObjectGroup group = new SceneObjectGroup(root);
            SceneObjectPart child = SceneUtil.RandomSOP(childName, s_localIds++);
            child.OwnerID = owner;
            group.AddPart(child);
            scene.AddNewSceneObject(group, false);
            return group;
        }

        private static string[] Properties(JsonElement element)
        {
            return element.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        }

        [Test]
        public async Task AgentsCarryIdNameKindAndTheirRegion()
        {
            using Fixture f = new Fixture(2);
            UUID root = AddAgent(f.Created[0], true, "Root Resident");
            UUID child = AddAgent(f.Created[0], false, "Child Resident");
            AddAgent(f.Created[1], true, "Elsewhere Resident");
            string token = await f.Token("diagnostics:read");

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Get, "/v1/running-regions/" + RegionId(f, 0) + "/agents", token);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Properties(body), Is.EqualTo(new[] { "agents" }));
            JsonElement[] agents = body.GetProperty("agents").EnumerateArray().ToArray();
            Assert.That(agents, Has.Length.EqualTo(2), "this region's two, not the other region's");
            Assert.That(agents.Select(Properties), Has.All.EqualTo(new[] { "id", "kind", "name", "regionId" }));
            JsonElement rootAgent = agents.Single(a => a.GetProperty("id").GetString() == root.ToString());
            Assert.That(rootAgent.GetProperty("kind").GetString(), Is.EqualTo("root"));
            Assert.That(rootAgent.GetProperty("name").GetString(), Is.EqualTo("Root Resident"), "the presence's own name");
            Assert.That(rootAgent.GetProperty("regionId").GetString(), Is.EqualTo(RegionId(f, 0)));
            Assert.That(agents.Single(a => a.GetProperty("id").GetString() == child.ToString()).GetProperty("kind").GetString(), Is.EqualTo("child"));
        }

        [Test]
        public async Task OwnersAreCountedPerRegionWithTheirNamesAndFilteredByPrims()
        {
            using Fixture f = new Fixture(2);
            UUID big = UUID.Random(), small = UUID.Random(), stranger = UUID.Random();
            ((TestCommunicationsManager)f.Created[0].CommsManager).Profiles.Set(new UserProfileData { ID = big, FirstName = "Big", SurName = "Builder", Email = "big@example.org" });
            ((TestCommunicationsManager)f.Created[0].CommsManager).Profiles.Set(new UserProfileData { ID = small, FirstName = "Small", SurName = "Builder", Email = "small@example.org" });
            AddLinkedObject(f.Created[0], big, "Tower", "Tower top");
            AddLinkedObject(f.Created[0], big, "Wall", "Wall piece");
            AddObject(f.Created[0], small, "Lamp");
            AddObject(f.Created[0], stranger, "Unowned thing");
            AddObject(f.Created[1], UUID.Random(), "Other region");
            string token = await f.Token("diagnostics:read");
            string path = "/v1/running-regions/" + RegionId(f, 0) + "/owners";

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Get, path, token);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Properties(body), Is.EqualTo(new[] { "owners", "truncated" }));
            Assert.That(body.GetProperty("truncated").GetBoolean(), Is.False);
            JsonElement[] owners = body.GetProperty("owners").EnumerateArray().ToArray();
            Assert.That(owners, Has.Length.EqualTo(3), "the other region's owner is not counted");
            Assert.That(owners.Select(Properties), Has.All.EqualTo(new[] { "name", "objects", "ownerId", "prims" }));
            Assert.That(owners[0].GetProperty("ownerId").GetString(), Is.EqualTo(big.ToString()), "most prims first");
            Assert.That(owners[0].GetProperty("name").GetString(), Is.EqualTo("Big Builder"));
            Assert.That(owners[0].GetProperty("objects").GetInt32(), Is.EqualTo(2));
            Assert.That(owners[0].GetProperty("prims").GetInt32(), Is.GreaterThanOrEqualTo(4));
            Assert.That(owners.Single(o => o.GetProperty("ownerId").GetString() == stranger.ToString()).GetProperty("name").GetString(), Does.StartWith("(Group-deeded"));
            Assert.That(body.GetRawText(), Does.Not.Contain("example.org"), "an owner's email is never here");

            (_, JsonElement filtered) = await f.Call(HttpMethod.Get, path + "?minPrims=3", token);
            Assert.That(filtered.GetProperty("owners").EnumerateArray().Select(o => o.GetProperty("ownerId").GetString()), Is.EqualTo(new[] { big.ToString() }));
        }

        [Test]
        public async Task AnOwnersListLooksUpAtMostAHundredNamesNoMatterHowManyOwnersAreListed()
        {
            const int MaxNames = 100;  // SimulatorDiagnosticsRoutes.MaxNameLookups (internal to the executable)
            using Fixture f = new Fixture(1);
            TestCommunicationsManager comms = (TestCommunicationsManager)f.Created[0].CommsManager;
            List<UUID> owners = new List<UUID>();
            for (int i = 0; i < 250; i++)
            {
                UUID owner = UUID.Random();
                owners.Add(owner);
                comms.Profiles.Set(new UserProfileData { ID = owner, FirstName = "Owner", SurName = "N" + i });
                // One part each, with a local id of its own: the other helper's random ids can collide and drop an object.
                SceneObjectPart part = SceneUtil.RandomSOP("Thing " + i, s_localIds++);
                part.OwnerID = owner;
                f.Created[0].AddNewSceneObject(new SceneObjectGroup(part), false);
            }
            string token = await f.Token("diagnostics:read");
            int before = comms.ProfileCalls;

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Get, "/v1/running-regions/" + RegionId(f, 0) + "/owners", token);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            JsonElement[] listed = body.GetProperty("owners").EnumerateArray().ToArray();
            Assert.That(listed, Has.Length.EqualTo(250), "every owner is still counted and listed");
            Assert.That(comms.ProfileCalls - before, Is.LessThanOrEqualTo(MaxNames), "the user service is asked about at most that many owners per request");
            Assert.That(listed.Take(MaxNames).Select(o => o.GetProperty("name").GetString()), Has.All.StartsWith("Owner "));
            Assert.That(listed.Skip(MaxNames).Select(o => o.GetProperty("name").GetString()), Has.All.EqualTo("(name not looked up)"));
        }

        [TestCase("?minPrims=-1")]
        [TestCase("?minPrims=x")]
        [TestCase("?minPrims=99999999999")]
        public async Task AnOwnersThresholdThatIsNotAWholeNumberIsRefused(string query)
        {
            using Fixture f = new Fixture(1);
            string token = await f.Token("diagnostics:read");

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Get, "/v1/running-regions/" + RegionId(f, 0) + "/owners" + query, token);

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("invalid_request"));
            Assert.That((await f.Call(HttpMethod.Get, "/v1/running-regions/" + Guid.NewGuid() + "/owners", token)).Status, Is.EqualTo(HttpStatusCode.NotFound));
        }

        [Test]
        public async Task AnObjectIsShownByIdWithItsRootIfItIsAChildPrim()
        {
            using Fixture f = new Fixture(2);
            SceneObjectGroup group = AddLinkedObject(f.Created[0], UUID.Random(), "The root", "The child");
            SceneObjectPart child = group.GetParts().Single(p => p.Name == "The child");
            AddObject(f.Created[1], UUID.Random(), "In the other region");
            UUID otherId = f.Created[1].GetEntities().OfType<SceneObjectGroup>().Single().RootPart.UUID;
            string token = await f.Token("diagnostics:read");
            string path = "/v1/running-regions/" + RegionId(f, 0) + "/objects/";

            (HttpStatusCode rootStatus, JsonElement root) = await f.Call(HttpMethod.Get, path + group.RootPart.UUID, token);
            (HttpStatusCode childStatus, JsonElement kid) = await f.Call(HttpMethod.Get, path + child.UUID, token);

            Assert.That(rootStatus, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Properties(root), Is.EqualTo(new[] { "id", "isRoot", "localId", "name", "position", "root" }));
            Assert.That(root.GetProperty("id").GetString(), Is.EqualTo(group.RootPart.UUID.ToString()));
            Assert.That(root.GetProperty("name").GetString(), Is.EqualTo("The root"));
            Assert.That(root.GetProperty("isRoot").GetBoolean(), Is.True);
            Assert.That(Properties(root.GetProperty("position")), Is.EqualTo(new[] { "x", "y", "z" }));
            Assert.That(Properties(root.GetProperty("root")), Is.EqualTo(new[] { "id", "localId", "name", "position" }));
            Assert.That(childStatus, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(kid.GetProperty("isRoot").GetBoolean(), Is.False);
            Assert.That(kid.GetProperty("root").GetProperty("id").GetString(), Is.EqualTo(group.RootPart.UUID.ToString()));
            Assert.That(kid.GetProperty("root").GetProperty("name").GetString(), Is.EqualTo("The root"));

            foreach (string missing in new[] { Guid.NewGuid().ToString(), otherId.ToString(), "not-a-uuid", "12345" })
            {
                (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Get, path + missing, token);
                Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), missing + " is not an object of this region");
                Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("object_not_found"));
            }
            Assert.That((await f.Call(HttpMethod.Get, "/v1/running-regions/" + Guid.NewGuid() + "/objects/" + group.RootPart.UUID, token)).Status, Is.EqualTo(HttpStatusCode.NotFound));
        }

        [Test]
        public async Task CapabilitiesAreListedByNameAndNeverByPath()
        {
            using Fixture f = new Fixture(1);
            SeededCaps module = new SeededCaps();
            f.Created[0].RegisterModuleInterface<ICapabilitiesModule>(module);
            UUID agent = AddAgent(f.Created[0], true);
            UUID quiet = AddAgent(f.Created[0], false);
            Caps caps = module.Add(f.Created[0], agent, "pathSecret-" + Guid.NewGuid().ToString("N"));
            caps.RegisterHandler("GetTexture", "https://aperture.example.org:8080/CAPS/HTT/apertureSecret123/GetTexture");
            caps.RegisterHandler("FetchInventory2", "https://inventory.example.org/CAPS/INV/inventorySecret456/FetchInventory2");
            caps.RegisterHandler("SEED", "https://sim.example.org:9000/CAPS/seedSecret789/");
            string token = await f.Token("diagnostics:read");
            string path = "/v1/running-regions/" + RegionId(f, 0) + "/agents/";

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Get, path + agent + "/capabilities", token);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Properties(body), Is.EqualTo(new[] { "agentId", "capabilities" }));
            Assert.That(body.GetProperty("agentId").GetString(), Is.EqualTo(agent.ToString()));
            Assert.That(body.GetProperty("capabilities").EnumerateArray().Select(e => e.GetString()), Is.EqualTo(new[] { "FetchInventory2", "GetTexture", "SEED" }), "names, in order");
            string text = body.GetRawText();
            Assert.That(text, Does.Not.Contain("Secret").And.Not.Contain("example.org").And.Not.Contain("CAPS").And.Not.Contain("http"));

            (HttpStatusCode noCaps, JsonElement none) = await f.Call(HttpMethod.Get, path + quiet + "/capabilities", token);
            Assert.That(noCaps, Is.EqualTo(HttpStatusCode.OK), "an agent here with no capabilities registered");
            Assert.That(none.GetProperty("capabilities").GetArrayLength(), Is.EqualTo(0));

            foreach (string missing in new[] { Guid.NewGuid().ToString(), "not-a-uuid" })
            {
                (HttpStatusCode gone, JsonElement error) = await f.Call(HttpMethod.Get, path + missing + "/capabilities", token);
                Assert.That(gone, Is.EqualTo(HttpStatusCode.NotFound), missing);
                Assert.That(error.GetProperty("error").GetString(), Is.EqualTo("agent_not_found"));
            }
        }

        // ---- the secret scan ----

        private const string AccountEmail = "secret.person@example.org";
        private const string ArgonHash = "$argon2id$v=19$m=65536,t=3,p=4$c2VlZGVkc2FsdHNlZWRlZA$c2VlZGVkaGFzaHNlZWRlZGhhc2g";
        private const string LegacyHash = "5f4dcc3b5aa765d61d8327deb882cf99";
        private const string ConnectionString = "Server=db.internal.example;Database=halcyon;Uid=halcyon_app;Pwd=Sup3rSecretDbPassword;";

        [Test]
        public async Task NoRouteOfTheProcessAnswersWithASecret()
        {
            using LogTap tap = new LogTap();
            using Fixture f = new Fixture(1, logAppender: tap.Appender);
            Scene scene = f.Created[0];

            // What a process really holds: an agent with capabilities, an object owned by an account that has an email and password hashes.
            SeededCaps module = new SeededCaps();
            scene.RegisterModuleInterface<ICapabilitiesModule>(module);
            UUID agent = AddAgent(scene, true, "Seeded Resident");
            string capsPath = "capsPathSecret" + Guid.NewGuid().ToString("N");
            Caps caps = module.Add(scene, agent, capsPath);
            string apertureSecret = "apertureCapSecret" + Guid.NewGuid().ToString("N");
            caps.RegisterHandler("GetTexture", "https://aperture.example.org:8080/CAPS/HTT/" + apertureSecret + "/GetTexture");
            caps.RegisterHandler("SEED", "https://sim.example.org:9000/CAPS/" + capsPath + "/");
            UUID owner = UUID.Random();
            ((TestCommunicationsManager)scene.CommsManager).Profiles.Set(new UserProfileData
            {
                ID = owner, FirstName = "Account", SurName = "Holder", Email = AccountEmail, PasswordHash = LegacyHash, PasswordHash2 = ArgonHash, PasswordSalt = "saltsaltsalt",
            });
            AddLinkedObject(scene, owner, "A thing", "A thing's child");
            UUID objectId = scene.GetEntities().OfType<SceneObjectGroup>().Single().RootPart.UUID;

            string token = await f.Token(AdminScopes.Grantable.ToArray());
            string[] secrets = { capsPath, apertureSecret, token, AccountEmail, ArgonHash, LegacyHash, "saltsaltsalt", "Sup3rSecretDbPassword", "db.internal.example", "halcyon_app" };

            // The log, with hostile lines of every kind in it, before the stream opens and while it is open.
            log4net.ILog log = log4net.LogManager.GetLogger("Secret.Scan");
            void Hostile(string when)
            {
                log.Info(when + " caps https://sim.example.org:9000/CAPS/" + capsPath + "/ and /CAPS/HTT/" + apertureSecret + "/GetTexture");
                log.Info(when + " the admin token " + token + " and Authorization: Bearer " + token);
                log.Info(when + " connecting with " + ConnectionString);
                log.Warn(when + " hashes " + ArgonHash + " passwordHash=" + LegacyHash + " for " + AccountEmail);
                log.Error(when + " failed", new InvalidOperationException("quoted " + ConnectionString + " and " + AccountEmail));
            }
            Hostile("before");

            StringBuilder everything = new StringBuilder();
            string region = RegionId(f, 0);

            // Every route of the process that can be read with a GET, as a token with every scope, and every one of the others with a body that is refused or harmless.
            var routes = f.Server.RouteEndpoints
                .SelectMany(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>().HttpMethods.Select(m => (Method: m, Pattern: e.RoutePattern.RawText.TrimEnd('/'))))
                .Where(r => r.Pattern.StartsWith("/v1/process") || r.Pattern.StartsWith("/v1/running-regions") || r.Pattern.StartsWith("/v1/diagnostics") || r.Pattern.StartsWith("/v1/jobs") || r.Pattern.StartsWith("/v1/events"))
                .ToList();
            Assert.That(routes.Count(r => r.Method == "GET"), Is.GreaterThanOrEqualTo(13), "the reads of the process are in the scan");

            foreach ((string method, string pattern) in routes)
            {
                // Nothing that stops, deletes or loads: only the reads (a write answers a refusal that quotes nothing, which the table test and the route tests hold).
                if (method != "GET" || pattern == "/v1/events" || pattern == "/v1/diagnostics/log")
                    continue;
                string path = pattern.Replace("{id}", pattern.StartsWith("/v1/jobs") ? "0a0a0a0a-1" : region).Replace("{agentId}", agent.ToString()).Replace("{uuid}", objectId.ToString());
                (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Get, path, token);
                Assert.That((int)status, Is.LessThan(500), path);
                everything.AppendLine(path + " -> " + (int)status + " " + (body.ValueKind == JsonValueKind.Undefined ? "" : body.GetRawText()));
            }

            // The level route's answer, too.
            (_, JsonElement level) = await f.Call(HttpMethod.Put, "/v1/diagnostics/log-level", token, new { level = "DEBUG" });
            everything.AppendLine("PUT log-level -> " + level.GetRawText());

            // The log stream: the scrollback holds the lines above, and more are logged while it is open.
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "/v1/diagnostics/log"))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using HttpResponseMessage response = await f.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                using StreamReader reader = new StreamReader(await response.Content.ReadAsStreamAsync(), Encoding.UTF8);
                Hostile("while open");
                log.Info("END-OF-SCAN-MARKER");

                using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                int redacted = 0;
                while (true)
                {
                    string line = await reader.ReadLineAsync(timeout.Token);
                    Assert.That(line, Is.Not.Null, "the stream ended before the marker");
                    everything.AppendLine(line);
                    if (line.Contains("[redacted"))
                        redacted++;
                    if (line.Contains("END-OF-SCAN-MARKER"))
                        break;
                }
                Assert.That(redacted, Is.GreaterThanOrEqualTo(10), "the hostile lines were seen, and cleaned");
            }

            string seen = everything.ToString();
            foreach (string secret in secrets)
                Assert.That(seen, Does.Not.Contain(secret), "an answer or a log line carried: " + secret);
            Assert.That(seen, Does.Not.Contain("/CAPS/" + capsPath).And.Not.Contain("/CAPS/HTT/" + apertureSecret));
        }

        /// <summary>The console appender of a process, taking every line of every logger for the length of a test (as the process's configuration attaches it to the root logger).</summary>
        private sealed class LogTap : IDisposable
        {
            private readonly log4net.Repository.Hierarchy.Hierarchy m_repository;
            private readonly Level m_before;
            public readonly AnsiConsoleAppender Appender = new AnsiConsoleAppender { Name = "Console", Layout = new PatternLayout("%-5level %logger - %message%newline"), Threshold = Level.All };

            public LogTap()
            {
                Appender.ActivateOptions();
                m_repository = (log4net.Repository.Hierarchy.Hierarchy)log4net.LogManager.GetRepository(typeof(Halcyon.AdminApi.AdminApiServer).Assembly);
                m_before = m_repository.Root.Level;
                m_repository.Root.AddAppender(Appender);
                m_repository.Root.Level = Level.All;
                m_repository.Configured = true;
            }

            public void Dispose()
            {
                m_repository.Root.RemoveAppender(Appender);
                m_repository.Root.Level = m_before;
            }
        }
    }
}
