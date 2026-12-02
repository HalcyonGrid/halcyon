using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Region.CoreModules;
using Halcyon.Region.Framework.Scenes;
using NUnit.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// <c>GET</c> and <c>PUT /v1/running-regions/{id}/wind</c> (brief 79c, ADR physics/0007 item 6): the operator's control of the wind objects feel, against a real scene with the real wind module: what is
    /// read, what is set (and nothing else), what is refused, the scopes, that it is not stored.
    /// </summary>
    public sealed partial class SimulatorOperationRoutesTests
    {
        private static string WindUrl(Fixture f, int index = 0)
        {
            return "/v1/running-regions/" + RegionId(f, index) + "/wind";
        }

        private static WindModule AddWindModule(Scene scene, string plugin = null)
        {
            ConfigSource source = new ConfigSource();
            IConfig section = source.AddConfig("Wind");
            section.Set("enabled", "true");
            if (plugin != null) section.Set("wind_plugin", plugin);
            WindModule module = new WindModule();
            module.Initialize(scene, source);
            return module;
        }

        [Test]
        public async Task TheWindIsReadWithItsDefaultsAndSetWithRegionsControlAndNothingElseChanges()
        {
            using Fixture f = new Fixture(2);
            AddWindModule(f.Created[0]);
            AddWindModule(f.Created[1]);
            string control = await f.Token("regions:control");
            string reader = await f.Token("diagnostics:read");

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Get, WindUrl(f), reader);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.ToString());
            Assert.That(body.GetProperty("plugin").GetString(), Is.EqualTo("ZephyrWind"));
            Assert.That(body.GetProperty("avgStrength").GetDouble(), Is.EqualTo(1.5).Within(1e-6), "the default wind is low");
            Assert.That(body.GetProperty("varStrength").GetDouble(), Is.EqualTo(0.4).Within(1e-6));
            Assert.That(body.GetProperty("avgWaterStrength").GetDouble(), Is.EqualTo(0.2).Within(1e-6), "and the currents");

            (HttpStatusCode put, JsonElement putBody) = await f.Call(HttpMethod.Put, WindUrl(f), control, new { avgStrength = 8.0, avgDirection = 90.0, avgWaterStrength = 1.0 });
            Assert.That(put, Is.EqualTo(HttpStatusCode.OK), putBody.ToString());
            Assert.That(putBody.GetProperty("avgStrength").GetDouble(), Is.EqualTo(8.0).Within(1e-6));
            Assert.That(putBody.GetProperty("avgDirection").GetDouble(), Is.EqualTo(90.0).Within(1e-6));
            Assert.That(putBody.GetProperty("avgWaterStrength").GetDouble(), Is.EqualTo(1.0).Within(1e-6));
            Assert.That(putBody.GetProperty("varStrength").GetDouble(), Is.EqualTo(0.4).Within(1e-6), "what was not given is as it was");

            (_, JsonElement other) = await f.Call(HttpMethod.Get, WindUrl(f, 1), reader);
            Assert.That(other.GetProperty("avgStrength").GetDouble(), Is.EqualTo(1.5).Within(1e-6), "the other region was not touched: the region is named, never selected");
        }

        [Test]
        public async Task TheSettingsReachTheWindThePhysicsFeels()
        {
            using Fixture f = new Fixture(1);
            WindModule module = AddWindModule(f.Created[0]);
            string control = await f.Token("regions:control");

            await f.Call(HttpMethod.Put, WindUrl(f), control, new { avgStrength = 6.0, varStrength = 0.0, avgDirection = 0.0, varDirection = 0.0 });
            module.WindUpdate();   // the module's own update, as the next one would be; frame 0 is a multiple of the rate

            LibreMetaverse.Vector3 wind = LibreMetaverse.Vector3.Zero;
            f.Created[0].PhysicsScene.Simulating = true;
            Assert.That(System.Threading.SpinWait.SpinUntil(() => (wind = f.Created[0].PhysicsScene.WindVelocityAt(new LibreMetaverse.Vector3(100f, 100f, 400f))).X > 5.9f, 5000), Is.True, wind.ToString());
            Assert.That(wind.Length(), Is.EqualTo(6f).Within(0.05f));
        }

        [Test]
        public async Task ARegionWhoseWindIsOffIs409AndAnUnknownRegionIs404()
        {
            using Fixture f = new Fixture(1);
            string control = await f.Token("regions:control");
            string reader = await f.Token("diagnostics:read");

            (HttpStatusCode get, JsonElement getBody) = await f.Call(HttpMethod.Get, WindUrl(f), reader);
            (HttpStatusCode put, JsonElement putBody) = await f.Call(HttpMethod.Put, WindUrl(f), control, new { avgStrength = 3.0 });
            (HttpStatusCode missing, JsonElement missingBody) = await f.Call(HttpMethod.Put, "/v1/running-regions/" + Guid.NewGuid() + "/wind", control, new { avgStrength = 3.0 });

            Assert.That((get, put, missing), Is.EqualTo((HttpStatusCode.Conflict, HttpStatusCode.Conflict, HttpStatusCode.NotFound)));
            Assert.That((getBody.GetProperty("error").GetString(), putBody.GetProperty("error").GetString(), missingBody.GetProperty("error").GetString()), Is.EqualTo(("wind_disabled", "wind_disabled", "region_not_found")));
        }

        [TestCase("{}", TestName = "Wind_EmptyObject")]
        [TestCase("", TestName = "Wind_NoBody")]
        [TestCase("null", TestName = "Wind_NullBody")]
        [TestCase("{\"avgStrength\":null}", TestName = "Wind_OnlyNull")]
        [TestCase("{\"avgStrength\":\"fast\"}", TestName = "Wind_StringForNumber")]
        [TestCase("{\"avgStrength\":-1}", TestName = "Wind_NegativeStrength")]
        [TestCase("{\"avgStrength\":101}", TestName = "Wind_StrengthOverTheRange")]
        [TestCase("{\"avgDirection\":361}", TestName = "Wind_DirectionOverTheRange")]
        [TestCase("{\"avgWaterStrength\":51}", TestName = "Wind_CurrentOverTheRange")]
        [TestCase("{\"gust\":5}", TestName = "Wind_UnknownField")]
        [TestCase("{\"avgStrength\":3,\"extra\":1}", TestName = "Wind_KnownAndUnknownField")]
        [TestCase("[3]", TestName = "Wind_ArrayBody")]
        [TestCase("not json", TestName = "Wind_NotJson")]
        public async Task ABodyThatIsNotAtLeastOneSettingInRangeIsRefusedAndNothingChanges(string raw)
        {
            using Fixture f = new Fixture(1);
            AddWindModule(f.Created[0]);
            string control = await f.Token("regions:control");
            string reader = await f.Token("diagnostics:read");

            (HttpStatusCode status, JsonElement body) = await PutRaw(f, WindUrl(f), control, raw);

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body.ToString());
            Assert.That((await f.Call(HttpMethod.Get, WindUrl(f), reader)).Body.GetProperty("avgStrength").GetDouble(), Is.EqualTo(1.5).Within(1e-6));
        }

        [Test]
        public async Task AModelWithoutASettingRefusesTheWholeRequest()
        {
            using Fixture f = new Fixture(1);
            AddWindModule(f.Created[0], "ConfigurableWind");
            string control = await f.Token("regions:control");
            string reader = await f.Token("diagnostics:read");

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Put, WindUrl(f), control, new { avgStrength = 2.0, avgWaterStrength = 1.0 });

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body.ToString());
            Assert.That(body.GetProperty("message").GetString(), Does.Contain("avgWaterStrength").And.Contain("ConfigurableWind"));
            (_, JsonElement state) = await f.Call(HttpMethod.Get, WindUrl(f), reader);
            Assert.That(state.GetProperty("avgStrength").GetDouble(), Is.EqualTo(1.5).Within(1e-6), "the setting it does have was not changed either");
            Assert.That(state.GetProperty("avgWaterStrength").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }

        [Test]
        public async Task OnlyRegionsControlSetsAndOnlyDiagnosticsReadReads()
        {
            using Fixture f = new Fixture(1);
            AddWindModule(f.Created[0]);
            string control = await f.Token("regions:control");
            string reader = await f.Token("diagnostics:read");
            string everythingElse = await f.Token(Halcyon.Security.AdminScopes.Grantable.Where(s => s != "regions:control" && s != "diagnostics:read").ToArray());
            object change = new { avgStrength = 9.0 };

            Assert.That((await f.Call(HttpMethod.Put, WindUrl(f), null, change)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await f.Call(HttpMethod.Put, WindUrl(f), reader, change)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await f.Call(HttpMethod.Put, WindUrl(f), everythingElse, change)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await f.Call(HttpMethod.Get, WindUrl(f), control)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await f.Call(HttpMethod.Get, WindUrl(f), reader)).Body.GetProperty("avgStrength").GetDouble(), Is.EqualTo(1.5).Within(1e-6), "no refused request changed anything");
        }
    }
}
