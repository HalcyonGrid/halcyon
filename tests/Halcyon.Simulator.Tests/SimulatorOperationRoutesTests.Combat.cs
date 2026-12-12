using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// <c>GET</c> and <c>PUT /v1/running-regions/{id}/combat</c> (handoff brief 123 item B6 stage 5, ADR scripting/0010 point 13 and Amendments A5 to A7): the region's combat settings, against a real scene: what is
    /// read, what is set (and nothing else), what is refused, the scopes, that a change is stored in <c>regioncombat</c> and is live at once.
    /// </summary>
    public sealed partial class SimulatorOperationRoutesTests
    {
        private static string CombatUrl(Fixture f, int index = 0)
        {
            return "/v1/running-regions/" + RegionId(f, index) + "/combat";
        }

        private static readonly string[] CombatFields =
        {
            "entireRegionDamage", "allowDamage", "allowDamageAdjust", "restrictCombatLog", "restoreHealth", "invulnerabilityTime", "damageThrottle", "healthRegenRate", "deathAction", "damageLimit",
            "damageAdjustFloor", "damageAdjustCeiling", "healThrottle", "impactDamage",
        };

        [Test]
        public async Task TheCombatSettingsAreReadWithDiagnosticsReadAndAFreshRegionHasTheDefaults()
        {
            using Fixture f = new Fixture(1);
            string reader = await f.Token("diagnostics:read");

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Get, CombatUrl(f), reader);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.ToString());
            Assert.That(body.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(CombatFields), "every setting, and nothing else");
            Assert.That(body.GetProperty("entireRegionDamage").GetBoolean(), Is.False, "the whole-region switch starts off");
            Assert.That(body.GetProperty("allowDamageAdjust").GetBoolean(), Is.True);
            Assert.That(body.GetProperty("restrictCombatLog").GetBoolean(), Is.False);
            Assert.That(body.GetProperty("restoreHealth").GetBoolean(), Is.True);
            Assert.That(body.GetProperty("invulnerabilityTime").GetDouble(), Is.EqualTo(0.0));
            Assert.That(body.GetProperty("damageThrottle").GetDouble(), Is.EqualTo(0.0));
            Assert.That(body.GetProperty("healthRegenRate").GetDouble(), Is.EqualTo(1.0 / 6.0).Within(1e-6));
            Assert.That(body.GetProperty("deathAction").GetInt32(), Is.EqualTo(0));
            Assert.That(body.GetProperty("damageLimit").GetDouble(), Is.EqualTo(0.0));
            Assert.That(body.GetProperty("damageAdjustFloor").ValueKind, Is.EqualTo(JsonValueKind.Null), "unset");
            Assert.That(body.GetProperty("damageAdjustCeiling").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(body.GetProperty("healThrottle").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(body.GetProperty("impactDamage").GetBoolean(), Is.True);
        }

        [Test]
        public async Task ACombatSettingIsSetWithRegionsControlAndNothingElseChangesAndTheAnswerIsTheNewState()
        {
            using Fixture f = new Fixture(2);
            string control = await f.Token("regions:control");
            string reader = await f.Token("diagnostics:read");

            (HttpStatusCode put, JsonElement putBody) = await f.Call(HttpMethod.Put, CombatUrl(f), control, new { deathAction = 3, damageLimit = 60.0, healthRegenRate = 0.5, restoreHealth = false, impactDamage = false, damageAdjustCeiling = 90.0 });

            Assert.That(put, Is.EqualTo(HttpStatusCode.OK), putBody.ToString());
            Assert.That(putBody.GetProperty("deathAction").GetInt32(), Is.EqualTo(3));
            Assert.That(putBody.GetProperty("damageLimit").GetDouble(), Is.EqualTo(60.0));
            Assert.That(putBody.GetProperty("healthRegenRate").GetDouble(), Is.EqualTo(0.5));
            Assert.That(putBody.GetProperty("restoreHealth").GetBoolean(), Is.False);
            Assert.That(putBody.GetProperty("impactDamage").GetBoolean(), Is.False);
            Assert.That(putBody.GetProperty("damageAdjustCeiling").GetDouble(), Is.EqualTo(90.0));
            Assert.That(putBody.GetProperty("allowDamageAdjust").GetBoolean(), Is.True, "what was not given is as it was");
            Assert.That(putBody.GetProperty("invulnerabilityTime").GetDouble(), Is.EqualTo(0.0));

            (_, JsonElement again) = await f.Call(HttpMethod.Get, CombatUrl(f), reader);
            Assert.That(again.GetProperty("deathAction").GetInt32(), Is.EqualTo(3));
            (_, JsonElement other) = await f.Call(HttpMethod.Get, CombatUrl(f, 1), reader);
            Assert.That(other.GetProperty("deathAction").GetInt32(), Is.EqualTo(0), "the other region was not touched: the region is named, never selected");
        }

        [Test]
        public async Task ACombatChangeIsLiveAtOnceForTheRegionAndForTheScriptsThatAskItsSettings()
        {
            using Fixture f = new Fixture(1);
            string control = await f.Token("regions:control");

            (HttpStatusCode status, _) = await f.Call(HttpMethod.Put, CombatUrl(f), control, new { invulnerabilityTime = 2.5, damageThrottle = 30.0, healThrottle = 4.0, damageAdjustFloor = -5.0, deathAction = 2, restrictCombatLog = true, allowDamageAdjust = false });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            RegionCombatSettings settings = f.Created[0].CombatSettings;
            Assert.That((settings.InvulnerabilityTime, settings.DamageThrottle, settings.HealThrottle, settings.DamageAdjustFloor, settings.DeathAction, settings.RestrictCombatLog, settings.AllowDamageAdjust),
                Is.EqualTo((2.5, 30.0, (double?)4.0, (double?)-5.0, 2, true, false)));
            Assert.That(f.Created[0].GetEnv("death_action"), Is.EqualTo("2"), "llGetEnv answers it at once");
            Assert.That(f.Created[0].GetEnv("hal_damage_adjust_floor"), Is.EqualTo("-5.0"));
            Assert.That(f.Created[0].GetEnv("restrict_combat_log"), Is.EqualTo("1"));
        }

        [Test]
        public async Task ACombatChangeIsStoredInTheRegionsRowSoARestartKeepsIt()
        {
            RecordingDataStore store = new RecordingDataStore();
            using Fixture f = new Fixture(1, store: store);
            string control = await f.Token("regions:control");

            (HttpStatusCode status, _) = await f.Call(HttpMethod.Put, CombatUrl(f), control, new { deathAction = 1, damageLimit = 70.0, entireRegionDamage = true });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(store.RegionCombatStores, Is.GreaterThanOrEqualTo(1));
            RegionCombatSettings row = store.LoadRegionCombat(f.Created[0].RegionInfo.RegionID);
            Assert.That(row, Is.Not.Null, "the row of regioncombat");
            Assert.That((row.DeathAction, row.DamageLimit, row.EntireRegionDamage), Is.EqualTo((1, 70.0, true)));
        }

        [Test]
        public async Task AStoreThatFailsRefusesTheCombatChangeAndNothingChanges()
        {
            RecordingDataStore store = new RecordingDataStore();
            using Fixture f = new Fixture(1, store: store);
            string control = await f.Token("regions:control");
            store.RegionCombatFailing = true;

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Put, CombatUrl(f), control, new { deathAction = 3 });

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable), body.ToString());
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("unavailable"));
            Assert.That(f.Created[0].CombatSettings.DeathAction, Is.EqualTo(0), "a change is visible only after it is stored");
        }

        [Test]
        public async Task TheTwoDamageSwitchesAreSetByTheCombatRouteAndTheViewersAreToldTheRegionsFlagsAgain()
        {
            using Fixture f = new Fixture(1);
            IEstateModule estate = Substitute.For<IEstateModule>();
            f.Created[0].RegisterModuleInterface<IEstateModule>(estate);
            f.Created[0].RegionInfo.RegionSettings.AllowDamage = false;
            string control = await f.Token("regions:control");

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Put, CombatUrl(f), control, new { allowDamage = true, entireRegionDamage = true });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.ToString());
            Assert.That(body.GetProperty("allowDamage").GetBoolean(), Is.True);
            Assert.That(body.GetProperty("entireRegionDamage").GetBoolean(), Is.True);
            Assert.That(f.Created[0].RegionInfo.RegionSettings.AllowDamage, Is.True, "the old setting, which is the region's own row of settings");
            Assert.That(f.Created[0].CombatSettings.EntireRegionDamage, Is.True);
            estate.Received().sendRegionInfoPacketToAll();
        }

        [Test]
        public async Task ACombatSettingThatChangesNoDamageSwitchTellsNoViewer()
        {
            using Fixture f = new Fixture(1);
            IEstateModule estate = Substitute.For<IEstateModule>();
            f.Created[0].RegisterModuleInterface<IEstateModule>(estate);
            string control = await f.Token("regions:control");

            await f.Call(HttpMethod.Put, CombatUrl(f), control, new { deathAction = 1 });

            estate.DidNotReceive().sendRegionInfoPacketToAll();
        }

        [Test]
        public async Task ACombatBoundIsUnsetByNamingItInUnsetAndAnUnsetBoundReadsNull()
        {
            using Fixture f = new Fixture(1);
            string control = await f.Token("regions:control");
            await f.Call(HttpMethod.Put, CombatUrl(f), control, new { damageAdjustFloor = -10.0, damageAdjustCeiling = 10.0, healThrottle = 3.0 });

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Put, CombatUrl(f), control, new { unset = new[] { "damageAdjustFloor", "healThrottle" } });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.ToString());
            Assert.That(body.GetProperty("damageAdjustFloor").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(body.GetProperty("healThrottle").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(body.GetProperty("damageAdjustCeiling").GetDouble(), Is.EqualTo(10.0), "the one not named stays");
            Assert.That(f.Created[0].GetEnv("hal_damage_adjust_floor"), Is.EqualTo(string.Empty));
        }

        [TestCase("{\"unset\":[\"deathAction\"]}", TestName = "Combat_UnsetOfASettingThatCannotBeUnset")]
        [TestCase("{\"unset\":[\"damageAdjustFloor\"],\"damageAdjustFloor\":1}", TestName = "Combat_UnsetAndSetTogether")]
        [TestCase("{\"unset\":[]}", TestName = "Combat_EmptyUnsetIsNothingToChange")]
        public async Task ACombatUnsetThatNamesASettingItCannotOrAlsoSetsItIsRefused(string raw)
        {
            using Fixture f = new Fixture(1);
            string control = await f.Token("regions:control");
            string reader = await f.Token("diagnostics:read");
            await f.Call(HttpMethod.Put, CombatUrl(f), control, new { damageAdjustFloor = -10.0 });

            (HttpStatusCode status, JsonElement body) = await PutRaw(f, CombatUrl(f), control, raw);

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body.ToString());
            Assert.That((await f.Call(HttpMethod.Get, CombatUrl(f), reader)).Body.GetProperty("damageAdjustFloor").GetDouble(), Is.EqualTo(-10.0), "nothing changed");
        }

        [TestCase("{}", TestName = "Combat_EmptyObject")]
        [TestCase("", TestName = "Combat_NoBody")]
        [TestCase("null", TestName = "Combat_NullBody")]
        [TestCase("{\"deathAction\":null}", TestName = "Combat_OnlyNull")]
        [TestCase("{\"deathAction\":4}", TestName = "Combat_DeathActionOverTheRange")]
        [TestCase("{\"deathAction\":-1}", TestName = "Combat_DeathActionNegative")]
        [TestCase("{\"deathAction\":1.5}", TestName = "Combat_DeathActionNotAnInteger")]
        [TestCase("{\"deathAction\":\"home\"}", TestName = "Combat_DeathActionAString")]
        [TestCase("{\"invulnerabilityTime\":-1}", TestName = "Combat_InvulnerabilityNegative")]
        [TestCase("{\"invulnerabilityTime\":60.5}", TestName = "Combat_InvulnerabilityOverSixty")]
        [TestCase("{\"healthRegenRate\":-0.1}", TestName = "Combat_RegenNegative")]
        [TestCase("{\"healthRegenRate\":100.5}", TestName = "Combat_RegenOverTheRange")]
        [TestCase("{\"damageThrottle\":-1}", TestName = "Combat_ThrottleNegative")]
        [TestCase("{\"damageLimit\":-1}", TestName = "Combat_LimitNegative")]
        [TestCase("{\"healThrottle\":-1}", TestName = "Combat_HealThrottleNegative")]
        [TestCase("{\"damageAdjustFloor\":\"low\"}", TestName = "Combat_BoundAString")]
        [TestCase("{\"damageAdjustFloor\":50,\"damageAdjustCeiling\":-50}", TestName = "Combat_FloorAboveCeiling")]
        [TestCase("{\"restrictCombatLog\":\"yes\"}", TestName = "Combat_SwitchAString")]
        [TestCase("{\"restrictCombatLog\":1}", TestName = "Combat_SwitchANumber")]
        [TestCase("{\"deathAction\":2,\"gust\":5}", TestName = "Combat_KnownAndUnknownField")]
        [TestCase("{\"gust\":5}", TestName = "Combat_UnknownField")]
        [TestCase("[3]", TestName = "Combat_ArrayBody")]
        [TestCase("not json", TestName = "Combat_NotJson")]
        public async Task ACombatBodyThatIsNotAtLeastOneSettingInRangeIsRefusedAndNothingChanges(string raw)
        {
            using Fixture f = new Fixture(1);
            string control = await f.Token("regions:control");
            string reader = await f.Token("diagnostics:read");
            (_, JsonElement before) = await f.Call(HttpMethod.Get, CombatUrl(f), reader);

            (HttpStatusCode status, JsonElement body) = await PutRaw(f, CombatUrl(f), control, raw);

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body.ToString());
            (_, JsonElement after) = await f.Call(HttpMethod.Get, CombatUrl(f), reader);
            Assert.That(after.ToString(), Is.EqualTo(before.ToString()), "nothing changed, not even the field that was in range");
        }

        [Test]
        public async Task ACombatFloorAboveTheCeilingThatIsAlreadySetIsRefusedToo()
        {
            using Fixture f = new Fixture(1);
            string control = await f.Token("regions:control");
            await f.Call(HttpMethod.Put, CombatUrl(f), control, new { damageAdjustCeiling = 10.0 });

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Put, CombatUrl(f), control, new { damageAdjustFloor = 20.0 });

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body.ToString());
            Assert.That(f.Created[0].CombatSettings.DamageAdjustFloor, Is.Null);
        }

        [Test]
        public async Task ACombatRouteOfARunningRegionThatIsNotThisProcessesIs404()
        {
            using Fixture f = new Fixture(1);
            string control = await f.Token("regions:control");
            string reader = await f.Token("diagnostics:read");

            (HttpStatusCode get, JsonElement getBody) = await f.Call(HttpMethod.Get, "/v1/running-regions/" + Guid.NewGuid() + "/combat", reader);
            (HttpStatusCode put, JsonElement putBody) = await f.Call(HttpMethod.Put, "/v1/running-regions/" + Guid.NewGuid() + "/combat", control, new { deathAction = 1 });

            Assert.That((get, put), Is.EqualTo((HttpStatusCode.NotFound, HttpStatusCode.NotFound)));
            Assert.That((getBody.GetProperty("error").GetString(), putBody.GetProperty("error").GetString()), Is.EqualTo(("region_not_found", "region_not_found")));
        }

        [Test]
        public async Task OnlyRegionsControlSetsTheCombatSettingsAndOnlyDiagnosticsReadReadsThem()
        {
            using Fixture f = new Fixture(1);
            string control = await f.Token("regions:control");
            string reader = await f.Token("diagnostics:read");
            string everythingElse = await f.Token(Halcyon.Security.AdminScopes.Grantable.Where(s => s != "regions:control" && s != "diagnostics:read").ToArray());
            object change = new { deathAction = 3 };

            Assert.That((await f.Call(HttpMethod.Put, CombatUrl(f), null, change)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await f.Call(HttpMethod.Put, CombatUrl(f), reader, change)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await f.Call(HttpMethod.Put, CombatUrl(f), everythingElse, change)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await f.Call(HttpMethod.Get, CombatUrl(f), control)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await f.Call(HttpMethod.Get, CombatUrl(f), reader)).Body.GetProperty("deathAction").GetInt32(), Is.EqualTo(0), "no refused request changed anything");
        }
    }
}
