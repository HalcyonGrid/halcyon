using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// <c>running-region combat-show</c> and <c>running-region combat</c> (handoff brief 123 item B6 stage 5, ADR scripting/0010 point 13): the region's combat settings, each typed as the route takes it, at least one
    /// of them, a switch as on or off, a bound unset by name. <c>CommandTableTests</c> holds both to the OpenAPI document and the docs' route table.
    /// </summary>
    [TestFixture]
    public sealed class CombatCommandTests
    {
        private const string Token = "hl-0123456789abcdef0123456789abcdef0123456789abcdef";
        private const string Region = "123e4567-e89b-12d3-a456-426614174000";
        private const string Answer = "{\"entireRegionDamage\":false,\"allowDamage\":true,\"allowDamageAdjust\":true,\"restrictCombatLog\":false,\"restoreHealth\":true,\"invulnerabilityTime\":0,\"damageThrottle\":0,\"healthRegenRate\":0.1667,\"deathAction\":0,\"damageLimit\":0,\"damageAdjustFloor\":null,\"damageAdjustCeiling\":null,\"healThrottle\":null,\"impactDamage\":true}";

        private static Dictionary<string, string> Shell()
        {
            return new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701", ["HALCYON_ADMIN_TOKEN"] = Token };
        }

        [Test]
        public void TheTwoCommandsAreInTheTableWithTheScopesOfTheirRoutes()
        {
            CommandSpec show = CommandTable.Find("running-region", "combat-show");
            CommandSpec set = CommandTable.Find("running-region", "combat");

            Assert.That(show, Is.Not.Null, "running-region combat-show");
            Assert.That(set, Is.Not.Null, "running-region combat");
            Assert.That((show.Method, show.Route, show.Needs), Is.EqualTo(("GET", "/v1/running-regions/{id}/combat", "diagnostics:read")));
            Assert.That((set.Method, set.Route, set.Needs), Is.EqualTo(("PUT", "/v1/running-regions/{id}/combat", "regions:control")));
            Assert.That(set.Destructive, Is.False, "it deletes nothing, so it asks for no confirmation");
        }

        [Test]
        public async Task CombatSendsEachSettingGivenWithTheTypeTheRouteTakesAndLeavesTheOthersOut()
        {
            RecordingHandler handler = new RecordingHandler(200, Answer);

            CliResult result = await Cli.Run(Shell(), new[]
            {
                "running-region", "combat", Region, "--death-action", "3", "--damage-limit", "60.5", "--restrict-combat-log", "on", "--restore-health", "off", "--damage-adjust-floor", "-10", "--invulnerability-time", "2",
            }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            (string method, string uri, _, string body) = handler.Sent.Single();
            Assert.That((method, uri), Is.EqualTo(("PUT", "http://127.0.0.1:9701/v1/running-regions/" + Region + "/combat")));
            using JsonDocument json = JsonDocument.Parse(body);
            Assert.That(json.RootElement.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "deathAction", "damageLimit", "restrictCombatLog", "restoreHealth", "damageAdjustFloor", "invulnerabilityTime" }));
            Assert.That(json.RootElement.GetProperty("deathAction").GetInt32(), Is.EqualTo(3));
            Assert.That(json.RootElement.GetProperty("damageLimit").GetDouble(), Is.EqualTo(60.5));
            Assert.That(json.RootElement.GetProperty("restrictCombatLog").GetBoolean(), Is.True);
            Assert.That(json.RootElement.GetProperty("restoreHealth").GetBoolean(), Is.False);
            Assert.That(json.RootElement.GetProperty("damageAdjustFloor").GetDouble(), Is.EqualTo(-10.0));
            Assert.That(result.Out, Does.Contain("deathAction").And.Contain("healthRegenRate"));
        }

        [Test]
        public async Task TheTwoDamageSwitchesAreSettingsOfTheSameCommand()
        {
            RecordingHandler handler = new RecordingHandler(200, Answer);

            CliResult result = await Cli.Run(Shell(), new[] { "running-region", "combat", Region, "--entire-region-damage", "on", "--allow-damage", "on", "--impact-damage", "off" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Body, Does.Contain("\"entireRegionDamage\":true").And.Contain("\"allowDamage\":true").And.Contain("\"impactDamage\":false"));
        }

        [Test]
        public async Task ABoundIsUnsetByNamingItAndTheOptionRepeats()
        {
            RecordingHandler handler = new RecordingHandler(200, Answer);

            CliResult result = await Cli.Run(Shell(), new[] { "running-region", "combat", Region, "--unset", "damageAdjustFloor", "--unset", "healThrottle" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Body, Is.EqualTo("{\"unset\":[\"damageAdjustFloor\",\"healThrottle\"]}"));
        }

        [Test]
        public async Task CombatNeedsAtLeastOneSettingAndSendsNothingWithoutOne()
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            CliResult result = await Cli.Run(Shell(), new[] { "running-region", "combat", Region }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(2));
            Assert.That(result.Error, Does.Contain("Nothing to change"));
            Assert.That(handler.Sent, Is.Empty);
        }

        [TestCase("--restrict-combat-log", "true")]
        [TestCase("--restrict-combat-log", "1")]
        [TestCase("--death-action", "home")]
        [TestCase("--damage-limit", "lots")]
        public async Task AValueOfTheWrongTypeIsAUsageErrorAndNothingIsSent(string option, string value)
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            CliResult result = await Cli.Run(Shell(), new[] { "running-region", "combat", Region, option, value }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(2));
            Assert.That(handler.Sent, Is.Empty);
        }

        [Test]
        public async Task CombatShowReadsTheStateWithAGet()
        {
            RecordingHandler handler = new RecordingHandler(200, Answer);

            CliResult result = await Cli.Run(Shell(), new[] { "running-region", "combat-show", Region }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            (string method, string uri, _, string body) = handler.Sent.Single();
            Assert.That((method, uri, body), Is.EqualTo(("GET", "http://127.0.0.1:9701/v1/running-regions/" + Region + "/combat", (string)null)));
            Assert.That(result.Out, Does.Contain("deathAction").And.Contain("healthRegenRate").And.Contain("damageAdjustFloor"));
        }
    }
}
