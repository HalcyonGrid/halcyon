using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using log4net.Appender;
using log4net.Core;
using NUnit.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// <c>GET</c> and <c>PUT /v1/running-regions/{id}/debug</c> (ADR 0037 "Console leftovers, 2026-11-18"): the typed form of the console's <c>debug scene</c>, the operator's lag-storm lever that switches
    /// a region's scripts, script collision events and physics. Against a real scene: the three switches change the scene and nothing else, the state is not stored, and the refusals.
    /// </summary>
    public sealed partial class SimulatorOperationRoutesTests
    {
        private static string DebugUrl(Fixture f, int index = 0)
        {
            return "/v1/running-regions/" + RegionId(f, index) + "/debug";
        }

        private static (bool Scripting, bool Collisions, bool Physics) Switches(Scene scene)
        {
            return (scene.ScriptsEnabled, scene.CollisionEventsEnabled, scene.PhysicsEnabled);
        }

        private static (bool Scripting, bool Collisions, bool Physics) Answer(JsonElement body)
        {
            return (body.GetProperty("scripting").GetBoolean(), body.GetProperty("collisions").GetBoolean(), body.GetProperty("physics").GetBoolean());
        }

        private async Task<(HttpStatusCode Status, JsonElement Body)> PutRaw(Fixture f, string url, string token, string raw)
        {
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Content = new StringContent(raw, Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await f.Http.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
        }

        [Test]
        public async Task TheSwitchesAreReadWithDiagnosticsReadAndAFreshRegionRunsEverything()
        {
            using Fixture f = new Fixture(1);
            string reader = await f.Token("diagnostics:read");

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Get, DebugUrl(f), reader);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Answer(body), Is.EqualTo((true, true, true)));
        }

        [Test]
        public async Task EachSwitchChangesTheSceneAndNothingElseAndTheAnswerIsTheNewState()
        {
            using Fixture f = new Fixture(2);
            string control = await f.Token("regions:control");
            string reader = await f.Token("diagnostics:read");
            UUID owner = UUID.Random();
            AddObject(f.Created[0], owner, "must stay");
            f.Created[0].PhysicsScene.Simulating = true; // a scene starts simulating when its objects are loaded
            int agentsBefore = RootAgentCount(f.Created[0]);

            (HttpStatusCode scripts, JsonElement scriptsBody) = await f.Call(HttpMethod.Put, DebugUrl(f), control, new { scripting = false });
            Assert.That(scripts, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Answer(scriptsBody), Is.EqualTo((false, true, true)));
            Assert.That(Switches(f.Created[0]), Is.EqualTo((false, true, true)), "only scripts changed");

            Assert.That(Answer((await f.Call(HttpMethod.Put, DebugUrl(f), control, new { collisions = false })).Body), Is.EqualTo((false, false, true)), "the second call keeps what the first set");
            Assert.That(Switches(f.Created[0]), Is.EqualTo((false, false, true)));
            Assert.That(f.Created[0].PhysicsScene.Simulating, Is.True, "physics was not touched");

            Assert.That(Answer((await f.Call(HttpMethod.Put, DebugUrl(f), control, new { physics = false })).Body), Is.EqualTo((false, false, false)));
            Assert.That(f.Created[0].PhysicsScene.Simulating, Is.False, "the physics scene stopped");

            Assert.That(Answer((await f.Call(HttpMethod.Get, DebugUrl(f), reader)).Body), Is.EqualTo((false, false, false)), "the GET reads the same state");

            Assert.That(Answer((await f.Call(HttpMethod.Put, DebugUrl(f), control, new { scripting = true, collisions = true, physics = true })).Body), Is.EqualTo((true, true, true)));
            Assert.That(Switches(f.Created[0]), Is.EqualTo((true, true, true)));
            Assert.That(f.Created[0].PhysicsScene.Simulating, Is.True);

            Assert.That(Switches(f.Created[1]), Is.EqualTo((true, true, true)), "the other region was not touched: the region is named, never selected");
            Assert.That(ObjectCount(f.Created[0], owner), Is.EqualTo(1), "no object was deleted or changed");
            Assert.That(RootAgentCount(f.Created[0]), Is.EqualTo(agentsBefore));
            Assert.That(f.Stops, Is.Empty);
        }

        [Test]
        public async Task TheSwitchesAreRuntimeStateAndNothingIsStoredWithTheRegionSettings()
        {
            using Fixture f = new Fixture(1);
            string control = await f.Token("regions:control");

            await f.Call(HttpMethod.Put, DebugUrl(f), control, new { scripting = false, collisions = false, physics = false });

            RegionSettings settings = f.Created[0].RegionInfo.RegionSettings;
            Assert.That((settings.DisableScripts, settings.DisableCollisions, settings.DisablePhysics), Is.EqualTo((false, false, false)),
                "a region that starts again reads its stored settings and runs everything: the lever is not persisted");
        }

        [Test]
        public async Task SettingTheStateARegionAlreadyHasIsAnAnswerNotAnError()
        {
            using Fixture f = new Fixture(1);
            string control = await f.Token("regions:control");

            (HttpStatusCode first, JsonElement firstBody) = await f.Call(HttpMethod.Put, DebugUrl(f), control, new { physics = false });
            (HttpStatusCode second, JsonElement secondBody) = await f.Call(HttpMethod.Put, DebugUrl(f), control, new { physics = false });
            (HttpStatusCode already, JsonElement alreadyBody) = await f.Call(HttpMethod.Put, DebugUrl(f), control, new { scripting = true });

            Assert.That((first, second, already), Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK)));
            Assert.That((Answer(firstBody), Answer(secondBody), Answer(alreadyBody)), Is.EqualTo(((true, true, false), (true, true, false), (true, true, false))));
        }

        [TestCase("{}", TestName = "Debug_EmptyObject")]
        [TestCase("", TestName = "Debug_NoBody")]
        [TestCase("null", TestName = "Debug_NullBody")]
        [TestCase("{\"scripting\":null}", TestName = "Debug_OnlyNull")]
        [TestCase("{\"scripting\":\"off\"}", TestName = "Debug_StringForBool")]
        [TestCase("{\"scripting\":0}", TestName = "Debug_NumberForBool")]
        [TestCase("{\"physics\":\"false\"}", TestName = "Debug_QuotedBool")]
        [TestCase("{\"collisions\":[true]}", TestName = "Debug_ArrayForBool")]
        [TestCase("{\"scripts\":false}", TestName = "Debug_UnknownField")]
        [TestCase("{\"scripting\":false,\"extra\":1}", TestName = "Debug_KnownAndUnknownField")]
        [TestCase("[false]", TestName = "Debug_ArrayBody")]
        [TestCase("not json", TestName = "Debug_NotJson")]
        public async Task ABodyThatIsNotAtLeastOneOfTheThreeBooleansIsRefusedAndNothingChanges(string raw)
        {
            using Fixture f = new Fixture(1);
            string control = await f.Token("regions:control");

            (HttpStatusCode status, JsonElement body) = await PutRaw(f, DebugUrl(f), control, raw);

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body.ToString());
            Assert.That(Switches(f.Created[0]), Is.EqualTo((true, true, true)));
        }

        [Test]
        public async Task AnUnknownRegionIs404AndNothingChanges()
        {
            using Fixture f = new Fixture(1);
            string control = await f.Token("regions:control");
            string reader = await f.Token("diagnostics:read");

            (HttpStatusCode put, JsonElement putBody) = await f.Call(HttpMethod.Put, "/v1/running-regions/" + Guid.NewGuid() + "/debug", control, new { physics = false });
            (HttpStatusCode get, _) = await f.Call(HttpMethod.Get, "/v1/running-regions/" + Guid.NewGuid() + "/debug", reader);
            (HttpStatusCode junk, JsonElement junkBody) = await f.Call(HttpMethod.Put, "/v1/running-regions/not-a-guid/debug", control, new { physics = false });

            Assert.That((put, get, junk), Is.EqualTo((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound)));
            Assert.That((putBody.GetProperty("error").GetString(), junkBody.GetProperty("error").GetString()), Is.EqualTo(("region_not_found", "region_not_found")));
            Assert.That(Switches(f.Created[0]), Is.EqualTo((true, true, true)));
        }

        [Test]
        public async Task OnlyRegionsControlSwitchesAndOnlyDiagnosticsReadReadsAndARegionSelfTokenDoesNeither()
        {
            using Fixture f = new Fixture(1);
            string control = await f.Token("regions:control");
            string reader = await f.Token("diagnostics:read");
            string everythingElse = await f.Token(Halcyon.Security.AdminScopes.Grantable.Where(s => s != "regions:control" && s != "diagnostics:read").ToArray());
            Halcyon.AdminApi.Tokens.IssuedToken self = await f.Store.CreateAsync(new Halcyon.AdminApi.Tokens.NewPrincipal
            {
                Kind = Halcyon.AdminApi.Tokens.PrincipalKind.Region,
                UserId = Guid.NewGuid(),
                UserName = "region",
                Scopes = new[] { Halcyon.Security.AdminScopes.RegionSelf },
                RegionPort = f.Created[0].RegionInfo.InternalEndPoint.Port,
                RegionHost = "127.0.0.1",
                Label = "test",
                Origin = "test",
            });
            object off = new { scripting = false, collisions = false, physics = false };

            Assert.That((await f.Call(HttpMethod.Put, DebugUrl(f), null, off)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await f.Call(HttpMethod.Put, DebugUrl(f), reader, off)).Status, Is.EqualTo(HttpStatusCode.Forbidden), "diagnostics:read looks, it does not switch");
            Assert.That((await f.Call(HttpMethod.Put, DebugUrl(f), everythingElse, off)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await f.Call(HttpMethod.Put, DebugUrl(f), self.Token, off)).Status, Is.EqualTo(HttpStatusCode.Forbidden), "a region:self token, even the region's own");
            Assert.That((await f.Call(HttpMethod.Get, DebugUrl(f), control)).Status, Is.EqualTo(HttpStatusCode.Forbidden), "regions:control does not read: diagnostics:read does");
            Assert.That((await f.Call(HttpMethod.Get, DebugUrl(f), self.Token)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(Switches(f.Created[0]), Is.EqualTo((true, true, true)), "no refused request changed anything");
        }

        [Test]
        public async Task TheAuditLineNamesTheRegionAndTheSwitchesChangedAndNothingSecret()
        {
            using Fixture f = new Fixture(1);
            string control = await f.Token("regions:control");
            MemoryAppender appender = new MemoryAppender();
            log4net.Repository.Hierarchy.Hierarchy repository = (log4net.Repository.Hierarchy.Hierarchy)log4net.LogManager.GetRepository(typeof(Halcyon.AdminApi.AdminApiServer).Assembly);
            Level before = repository.Root.Level;
            repository.Root.AddAppender(appender);
            repository.Root.Level = Level.All;
            repository.Configured = true;
            try
            {
                await f.Call(HttpMethod.Put, DebugUrl(f), control, new { scripting = false, physics = false });
                await f.Call(HttpMethod.Put, DebugUrl(f), control, new { collisions = true });
            }
            finally
            {
                repository.Root.RemoveAppender(appender);
                repository.Root.Level = before;
            }

            string[] audit = appender.GetEvents().Select(e => e.RenderedMessage).Where(m => m.StartsWith("[ADMIN-API]", StringComparison.Ordinal) && m.Contains(" op regions.debug", StringComparison.Ordinal)).ToArray();
            Assert.That(audit.Length, Is.EqualTo(2), "one audit line per change");
            Assert.That(audit[0], Does.Contain(" op regions.debug.scripting-off.physics-off target " + RegionId(f, 0) + " outcome ok"));
            Assert.That(audit[1], Does.Contain(" op regions.debug.collisions-on target " + RegionId(f, 0) + " outcome ok"));
            Assert.That(audit.Any(l => l.Contains(control, StringComparison.Ordinal)), Is.False, "no token in a line");
        }

        private static int RootAgentCount(Scene scene)
        {
            return scene.GetScenePresences().Count(p => !p.IsChildAgent);
        }
    }
}
