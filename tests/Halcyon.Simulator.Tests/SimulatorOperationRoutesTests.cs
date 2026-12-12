using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Operations;
using Halcyon.AdminApi.Tokens;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Security;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// The simulator's routes of brief 43 stage 1 (<see cref="SimulatorOperationRoutes"/>) over HTTP, against real scenes and a recording dialog module: the running regions and
    /// their agents, the three alerts, the process routes the simulator adds the alert route to, the authorisation of every route in the simulator's own groups, and that no route
    /// takes the console's "selected region".
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed partial class SimulatorOperationRoutesTests
    {
        private sealed class RecordingDialog : IDialogModule
        {
            public readonly List<string> General = new List<string>();
            public readonly List<(UUID Agent, string Message)> ToUser = new List<(UUID, string)>();

            public void SendAlertToUser(IClientAPI client, string message) { }
            public void SendAlertToUser(UUID agentID, string message) { lock (ToUser) ToUser.Add((agentID, message)); }
            public void SendAlertToUser(string firstName, string lastName, string message, bool modal) { }
            public void SendAlertToUser(UUID agentID, string message, string infoMessage, OSD extraParams) { }
            public void SendAlertToUser(IClientAPI client, string message, string infoMessage, OSD extraParams) { }
            public void SendGeneralAlert(string message) { lock (General) General.Add(message); }
            public void SendGeneralAlert(string message, string infoMessage, OSD extraParams) { SendGeneralAlert(message); }
            public void SendDialogToUser(UUID avatarID, string objectName, UUID objectID, UUID ownerID, string message, UUID textureID, int ch, string[] buttonlabels) { }
            public void SendUrlToUser(UUID avatarID, string objectName, UUID objectID, UUID ownerID, bool groupOwned, string message, string url) { }
            public void SendNotificationToUsersInRegion(UUID fromAvatarID, string fromAvatarName, string message) { }
            public void SendNotificationToUsersInEstate(UUID fromAvatarID, string fromAvatarName, string message) { }
            public void SendTextBoxToUser(UUID avatarid, string message, int chatChannel, string name, UUID objectid, UUID ownerid) { }
        }

        private sealed class Fixture : IDisposable
        {
            public readonly SceneManager Scenes = new SceneManager();
            public readonly List<Scene> Created = new List<Scene>();
            public readonly List<RecordingDialog> Dialogs = new List<RecordingDialog>();
            public readonly List<string> Stops = new List<string>();
            public readonly MemoryTokenStore Store = new MemoryTokenStore();
            public readonly AdminApiServer Server;
            public readonly HttpClient Http;

            public readonly RegionLifecycle Lifecycle;
            public readonly List<Task> Blocked = new List<Task>();

            public Fixture(int regions, Func<Fixture, RegionLifecycle> lifecycle = null, Halcyon.Region.Framework.Interfaces.IRegionDataStore store = null, Halcyon.AdminApi.Content.ContentFolder content = null, int writeLimit = 0, Halcyon.Region.CoreModules.World.Archiver.ArchiveLimits limits = null, Halcyon.Framework.Console.AnsiConsoleAppender logAppender = null)
            {
                for (int i = 0; i < regions; i++)
                {
                    Scene scene = SceneHelper.CreateFullScene(FreePort(), (uint)(1000 + i), 1000, UUID.Random(), "Region " + (char)('A' + i), null, i == 0 ? store : null);
                    RecordingDialog dialog = new RecordingDialog();
                    scene.RegisterModuleInterface<IDialogModule>(dialog);
                    Scenes.Add(scene);
                    Created.Add(scene);
                    Dialogs.Add(dialog);
                }

                ProcessControl control = new ProcessControl
                {
                    Name = "simulator-9000",
                    Version = "test",
                    StartedAt = DateTimeOffset.UtcNow,
                    Regions = () => Scenes.Scenes.Select(s => new ProcessRegion(s.RegionInfo.RegionID.ToString(), s.RegionInfo.RegionName)).ToList(),
                    Shutdown = () => { lock (Stops) Stops.Add("shutdown"); },
                    Restart = () => { lock (Stops) Stops.Add("restart"); },
                    Alert = message => { foreach (RecordingDialog d in Dialogs) d.SendGeneralAlert(message); return Task.CompletedTask; },
                    Delay = (time, cancel) => Task.CompletedTask,
                };

                Lifecycle = lifecycle?.Invoke(this);
                Server = new AdminApiServer(new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0", RateLimitDestructivePerMinute = 0, RateLimitWritePerMinute = writeLimit }, SimulatorOperationRoutes.Groups(Scenes, control, Lifecycle, content ?? new Halcyon.AdminApi.Content.ContentFolder(Halcyon.Testing.TestTemp.NewDirectory("halcyon-content")), limits).Concat(logAppender == null ? Enumerable.Empty<AdminApiRouteGroup>() : new[] { Halcyon.AdminApi.Diagnostics.DiagnosticsRoutes.Group(logAppender) }), null, Store);
                Server.Start();
                Http = new HttpClient { BaseAddress = new Uri(Server.Addresses.First()), Timeout = TimeSpan.FromSeconds(10) };
            }

            public async Task<string> Token(params string[] scopes)
            {
                IssuedToken issued = await Store.CreateAsync(new NewPrincipal
                {
                    Kind = PrincipalKind.Service,
                    UserId = Guid.NewGuid(),
                    UserName = "test",
                    Scopes = scopes,
                    Label = "test",
                    Origin = "test",
                });
                return issued.Token;
            }

            public async Task<(HttpStatusCode Status, JsonElement Body)> Call(HttpMethod method, string path, string token, object body = null)
            {
                using HttpRequestMessage request = new HttpRequestMessage(method, path);
                if (token != null)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (body != null)
                    request.Content = JsonContent.Create(body);
                using HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                string text = response.Content.Headers.ContentType?.MediaType == "text/event-stream" ? String.Empty : await response.Content.ReadAsStringAsync();
                return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
            }

            public void Dispose()
            {
                Http.Dispose();
                Server.Dispose();
                Store.Dispose();
                foreach (Scene scene in Created)
                {
                    try
                    {
                        scene.Close();
                    }
                    catch (NullReferenceException)
                    {
                        // already closed by a test that took the region offline
                    }
                }
            }
        }

        private static string RepositoryRoot()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir, "Halcyon.slnx")))
                dir = System.IO.Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("The repository root was not found.");
        }

        private static ushort FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        [Test]
        public async Task TheRunningRegionsAreListedByIdAndNeverBySelection()
        {
            using Fixture f = new Fixture(2);
            string token = await f.Token("regions:read");

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Get, "/v1/running-regions", token);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            JsonElement[] regions = body.GetProperty("regions").EnumerateArray().ToArray();
            Assert.That(regions.Select(r => r.GetProperty("name").GetString()), Is.EquivalentTo(new[] { "Region A", "Region B" }));
            Assert.That(regions[0].GetProperty("maturity").GetString(), Is.AnyOf("PG", "MATURE", "ADULT"));
            Assert.That(regions[0].GetProperty("agentCount").GetInt32(), Is.EqualTo(0));

            string id = regions[1].GetProperty("id").GetString();
            (HttpStatusCode one, JsonElement oneBody) = await f.Call(HttpMethod.Get, "/v1/running-regions/" + id, token);
            Assert.That(one, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(oneBody.GetProperty("id").GetString(), Is.EqualTo(id));
            Assert.That((await f.Call(HttpMethod.Get, "/v1/running-regions/" + Guid.NewGuid(), token)).Status, Is.EqualTo(HttpStatusCode.NotFound));
            (HttpStatusCode junk, JsonElement junkBody) = await f.Call(HttpMethod.Get, "/v1/running-regions/not-a-guid", token);
            Assert.That(junk, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(junkBody.GetProperty("error").GetString(), Is.EqualTo("region_not_found"));
        }

        [Test]
        public async Task AgentsAreListedWithIdNameAndKindOnly()
        {
            using Fixture f = new Fixture(1);
            string token = await f.Token("diagnostics:read");
            string id = f.Created[0].RegionInfo.RegionID.ToString();

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Get, "/v1/running-regions/" + id + "/agents", token);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("agents").GetArrayLength(), Is.EqualTo(0));
            Assert.That((await f.Call(HttpMethod.Get, "/v1/running-regions/" + Guid.NewGuid() + "/agents", token)).Status, Is.EqualTo(HttpStatusCode.NotFound));
        }

        [Test]
        public async Task AGeneralAlertGoesToOneRegionOnlyAndTheProcessAlertToEveryRegion()
        {
            using Fixture f = new Fixture(2);
            string token = await f.Token("announce:write");
            string first = f.Created[0].RegionInfo.RegionID.ToString();

            (HttpStatusCode one, JsonElement oneBody) = await f.Call(HttpMethod.Post, "/v1/running-regions/" + first + "/alerts", token, new { message = "Region only" });
            Assert.That(one, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(oneBody.GetProperty("delivered").GetInt32(), Is.EqualTo(0), "no agent was in the region");
            Assert.That(f.Dialogs[0].General, Is.EqualTo(new[] { "Region only" }));
            Assert.That(f.Dialogs[1].General, Is.Empty, "the other region heard nothing: the region is named, never selected");

            Assert.That((await f.Call(HttpMethod.Post, "/v1/process/alerts", token, new { message = "Everyone" })).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(f.Dialogs[0].General, Is.EqualTo(new[] { "Region only", "Everyone" }));
            Assert.That(f.Dialogs[1].General, Is.EqualTo(new[] { "Everyone" }));
        }

        [Test]
        public async Task AnAlertToAnAgentWhoIsNotThereIsAgentNotFound()
        {
            using Fixture f = new Fixture(1);
            string token = await f.Token("announce:write");
            string region = f.Created[0].RegionInfo.RegionID.ToString();

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Post, "/v1/running-regions/" + region + "/agents/" + Guid.NewGuid() + "/alerts", token, new { message = "Hello" });

            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("agent_not_found"));
            Assert.That(f.Dialogs[0].ToUser, Is.Empty);
        }

        [TestCase("{}")]
        [TestCase("{\"message\":\"\"}")]
        [TestCase("{\"message\":\"   \"}")]
        [TestCase("{\"message\":\"a\\u0000b\"}")]
        [TestCase("{\"message\":\"hi\",\"region\":\"x\"}")]
        [TestCase("{\"message\":\"line\\nbreak\"}")]
        [TestCase("{\"message\":\"tab\\there\"}")]
        [TestCase("{\"message\":\"zero\\u200bwidth\"}")]
        [TestCase("{\"message\":\"bidi\\u202eevil\"}")]
        [TestCase("{\"message\":\"lone \\ud800 surrogate\"}")]
        [TestCase("{\"message\":\"private \\ue000 use\"}")]
        [TestCase("{\"message\":\"unassigned \\u0378\"}")]
        public async Task AnInvalidAlertIsRefusedAndNothingIsSent(string raw)
        {
            using Fixture f = new Fixture(1);
            string token = await f.Token("announce:write");

            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/v1/process/alerts");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Content = new StringContent(raw, System.Text.Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await f.Http.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(f.Dialogs[0].General, Is.Empty);
        }

        [Test]
        public async Task AnAlertOf230CharactersIsSentAndOneOf231IsRefusedWithAClearError()
        {
            using Fixture f = new Fixture(1);
            string token = await f.Token("announce:write");

            (HttpStatusCode ok, _) = await f.Call(HttpMethod.Post, "/v1/process/alerts", token, new { message = new string('x', 230) });
            (HttpStatusCode tooLong, JsonElement body) = await f.Call(HttpMethod.Post, "/v1/process/alerts", token, new { message = new string('x', 231) });

            Assert.That(ok, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(tooLong, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body.GetProperty("message").GetString(), Does.Contain("230"));
            Assert.That(f.Dialogs[0].General.Count, Is.EqualTo(1), "only the one within the limit was sent");
        }

        [Test]
        public async Task AMessageHoldingACommandIsDataAndNothingElse()
        {
            using Fixture f = new Fixture(1);
            string token = await f.Token("announce:write");
            string region = f.Created[0].RegionInfo.RegionID.ToString();

            // Words that look like a command are text: there is no command line here.
            Assert.That((await f.Call(HttpMethod.Post, "/v1/running-regions/" + region + "/alerts", token, new { message = "x quit \"shutdown\" ${HOME}" })).Status, Is.EqualTo(HttpStatusCode.OK));

            Assert.That(f.Dialogs[0].General, Is.EqualTo(new[] { "x quit \"shutdown\" ${HOME}" }));
            Assert.That(f.Stops, Is.Empty);
        }

        [Test]
        public async Task TheAnnounceRateClassStopsAnAlertFlood()
        {
            using Fixture f = new Fixture(1);
            string token = await f.Token("announce:write");

            List<HttpStatusCode> statuses = new List<HttpStatusCode>();
            for (int i = 0; i < 12; i++)
                statuses.Add((await f.Call(HttpMethod.Post, "/v1/process/alerts", token, new { message = "spam " + i })).Status);

            Assert.That(statuses.Take(10), Has.All.EqualTo(HttpStatusCode.OK));
            Assert.That(statuses.Skip(10), Has.All.EqualTo((HttpStatusCode)429));
            Assert.That(f.Dialogs[0].General.Count, Is.EqualTo(10), "the refused ones sent nothing");
        }

        [Test]
        public async Task EveryRouteOfTheSimulatorsGroupsRequiresExactlyItsScope()
        {
            using LogTap tap = new LogTap();
            using Fixture f = new Fixture(1, logAppender: tap.Appender);
            string region = f.Created[0].RegionInfo.RegionID.ToString();
            string[] typed = { "/v1/process", "/v1/running-regions", "/v1/jobs", "/v1/events", "/v1/diagnostics" };

            var routes = f.Server.RouteEndpoints
                .Where(e => typed.Any(p => e.RoutePattern.RawText == p || e.RoutePattern.RawText.StartsWith(p + "/")))
                .SelectMany(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>().HttpMethods.Select(m => (Method: m, Pattern: e.RoutePattern.RawText, Scope: e.Metadata.GetMetadata<AccessRule>().Scope)))
                .ToList();
            Assert.That(routes.Count, Is.EqualTo(53), "brief 123 item B6: the combat settings (get, put); brief 79c: the wind (get, put); console leftovers: the debug switches (get, put); stage 4: owners, an object and the capability names of an agent, the log and its level; stage 1: process (get, shutdown, restart, two cancels, alerts), running-regions (list, get, agents, two alerts), jobs (three) and events; stage 2: online, backup, offline, kick, teleport, nuke, purge, the blacklist (list, add, remove, clear) and the logins (get, put); stage 3: the content listing, archives (scan, load, save) and terrain (fill, elevate, lower, multiply, flip, rescale, bake, revert, load, save)");
            Assert.That(routes.Select(r => r.Scope).Distinct(), Is.EquivalentTo(new[] { "diagnostics:read", "process:control", "jobs:read", "announce:write", "regions:read", "regions:control", "sessions:write", "moderation:write", "content:read", "content:write", "diagnostics:write" }));

            string docs = System.IO.File.ReadAllText(System.IO.Path.Combine(RepositoryRoot(), "docs", "admin-api.md"));
            foreach ((string method, string pattern, string scope) in routes)
            {
                string trimmed = pattern.TrimEnd('/');
                string prefix = "| `" + method + " " + trimmed;
                string row = docs.Split('\n').FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal) && l.Length > prefix.Length && (l[prefix.Length] == ' ' || l[prefix.Length] == '`' || l[prefix.Length] == '?'));
                Assert.That(row, Is.Not.Null, "docs/admin-api.md has no row for " + method + " " + trimmed);
                Assert.That(row, Does.Contain("`" + scope + "`"), "the row of " + method + " " + trimmed + " names its scope");

                string path = pattern.Replace("{id}", pattern.StartsWith("/v1/jobs") ? "0a0a0a0a-1" : region).Replace("{agentId}", Guid.NewGuid().ToString()).Replace("{uuid}", Guid.NewGuid().ToString());
                HttpMethod http = new HttpMethod(method);
                object body = method == "POST" ? new { message = "x" } : method == "PUT" && pattern == "/v1/diagnostics/log-level" ? new { level = "INFO" } : null;

                Assert.That((await f.Call(http, path, null, body)).Status, Is.EqualTo(HttpStatusCode.Unauthorized), method + " " + pattern + ", no token");
                string allButOne = await f.Token(AdminScopes.Grantable.Where(s => s != scope).ToArray());
                Assert.That((await f.Call(http, path, allButOne, body)).Status, Is.EqualTo(HttpStatusCode.Forbidden), method + " " + pattern + ", every scope but " + scope);
                string only = await f.Token(scope);
                HttpStatusCode allowed = (await f.Call(http, path, only, body)).Status;
                Assert.That(allowed, Is.Not.EqualTo(HttpStatusCode.Unauthorized), method + " " + pattern + ", " + scope + " alone");
                if (!(method == "DELETE" && pattern == "/v1/jobs/{id}"))
                    Assert.That(allowed, Is.Not.EqualTo(HttpStatusCode.Forbidden), method + " " + pattern + ", " + scope + " alone");
            }

            Assert.That(f.Stops, Is.Empty, "no process was stopped by a refused request");
        }

        [Test]
        public async Task ARefusedAlertSendsNothing()
        {
            using Fixture f = new Fixture(1);
            string wrong = await f.Token("process:control", "diagnostics:read", "regions:read", "jobs:read");
            string region = f.Created[0].RegionInfo.RegionID.ToString();

            Assert.That((await f.Call(HttpMethod.Post, "/v1/process/alerts", wrong, new { message = "nope" })).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/running-regions/" + region + "/alerts", wrong, new { message = "nope" })).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(f.Dialogs[0].General, Is.Empty);
        }
    }
}
