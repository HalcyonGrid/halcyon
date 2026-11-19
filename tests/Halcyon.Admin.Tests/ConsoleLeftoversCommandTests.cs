using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// <c>running-region debug</c> and <c>running-region debug-show</c> (ADR 0037 "Console leftovers, 2026-11-18"): the lag-storm lever's switches typed as on or off, sent as booleans,
    /// at least one of them, and nothing reaches the body except as the value it was typed as. <c>CommandTableTests</c> holds both to the OpenAPI document and the docs' route table.
    /// </summary>
    [TestFixture]
    public sealed class ConsoleLeftoversCommandTests
    {
        private const string Token = "hl-0123456789abcdef0123456789abcdef0123456789abcdef";
        private const string Region = "123e4567-e89b-12d3-a456-426614174000";

        private static Dictionary<string, string> Shell()
        {
            return new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701", ["HALCYON_ADMIN_TOKEN"] = Token };
        }

        [Test]
        public async Task DebugSendsEachSwitchGivenAsABooleanAndLeavesTheOthersOut()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"scripting\":false,\"collisions\":true,\"physics\":false}");

            CliResult result = await Cli.Run(Shell(), new[] { "running-region", "debug", Region, "--scripting", "off", "--physics", "off" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            (string method, string uri, _, string body) = handler.Sent.Single();
            Assert.That((method, uri), Is.EqualTo(("PUT", "http://127.0.0.1:9701/v1/running-regions/" + Region + "/debug")));
            using JsonDocument json = JsonDocument.Parse(body);
            Assert.That(json.RootElement.EnumerateObject().Select(p => (p.Name, p.Value.GetBoolean())), Is.EquivalentTo(new[] { ("scripting", false), ("physics", false) }));
            Assert.That(result.Out, Does.Contain("scripting").And.Contain("collisions").And.Contain("physics"));
        }

        [Test]
        public async Task DebugOnSendsTrue()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"scripting\":true,\"collisions\":true,\"physics\":true}");

            CliResult result = await Cli.Run(Shell(), new[] { "running-region", "debug", Region, "--collisions", "on" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Body, Is.EqualTo("{\"collisions\":true}"));
        }

        [Test]
        public async Task DebugNeedsAtLeastOneSwitchAndSendsNothingWithoutOne()
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            CliResult result = await Cli.Run(Shell(), new[] { "running-region", "debug", Region }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(2));
            Assert.That(result.Error, Does.Contain("Nothing to change"));
            Assert.That(handler.Sent, Is.Empty);
        }

        [TestCase("true")]
        [TestCase("false")]
        [TestCase("1")]
        [TestCase("yes")]
        [TestCase("ON")]
        [TestCase("")]
        public async Task ASwitchThatIsNotOnOrOffIsAUsageErrorAndNothingIsSent(string value)
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            CliResult result = await Cli.Run(Shell(), new[] { "running-region", "debug", Region, "--scripting", value }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(2));
            Assert.That(result.Error, Does.Contain("--scripting").And.Contain("on or off"));
            Assert.That(handler.Sent, Is.Empty);
        }

        [Test]
        public async Task ABadRegionIdIsAUsageErrorAndNothingIsSent()
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            CliResult result = await Cli.Run(Shell(), new[] { "running-region", "debug", "../x", "--physics", "off" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(2));
            Assert.That(handler.Sent, Is.Empty);
        }

        [Test]
        public async Task DebugShowReadsTheStateWithAGet()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"scripting\":true,\"collisions\":false,\"physics\":true}");

            CliResult result = await Cli.Run(Shell(), new[] { "running-region", "debug-show", Region }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            (string method, string uri, _, string body) = handler.Sent.Single();
            Assert.That((method, uri, body), Is.EqualTo(("GET", "http://127.0.0.1:9701/v1/running-regions/" + Region + "/debug", (string)null)));
        }

        [Test]
        public async Task DebugIsNotDestructiveSoItAsksForNoYes()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"scripting\":false,\"collisions\":true,\"physics\":true}");

            CliResult result = await Cli.Run(Shell(), new[] { "running-region", "debug", Region, "--scripting", "off" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), "no terminal and no --yes: a lever that must work in an emergency does not ask");
            Assert.That(handler.Sent.Count, Is.EqualTo(1));
        }
    }
}
