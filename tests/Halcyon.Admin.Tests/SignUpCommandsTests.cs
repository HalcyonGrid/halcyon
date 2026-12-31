using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// The <c>sign-up</c> commands of the invitation codes (ADR 0051 decisions 5 and 14): the request each sends, checked against a handler that records it, and that a code is printed where the answer holds it and
    /// nowhere else. <c>CommandTableTests</c> holds every command to the API's document and the docs' route table.
    /// </summary>
    [TestFixture]
    public sealed class SignUpCommandsTests
    {
        private const string Token = "hl-0123456789abcdef0123456789abcdef0123456789abcdef";
        private const string Id = "123e4567-e89b-12d3-a456-426614174000";
        private const string Maker = "223e4567-e89b-12d3-a456-426614174000";

        private static Dictionary<string, string> Shell()
        {
            return new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701", ["HALCYON_ADMIN_TOKEN"] = Token };
        }

        [Test]
        public void TheSixCommandsAreThereWithTheScopesTheDocsSay()
        {
            Assert.That(CommandTable.All.Single(c => c.Name == "sign-up invite").Needs, Is.EqualTo("signup:write"));
            Assert.That(CommandTable.All.Single(c => c.Name == "sign-up invites").Needs, Is.EqualTo("signup:read"));
            foreach (string verb in new[] { "revoke-invite", "clear-invite", "retire-invites", "clear-invites" })
            {
                CommandSpec command = CommandTable.All.Single(c => c.Name == "sign-up " + verb);
                Assert.That(command.Needs, Is.EqualTo("signup:write"), verb);
                Assert.That(command.Destructive, Is.True, verb + " asks before it sends anything");
            }
            Assert.That(CommandTable.Groups.Select(g => g.Name), Does.Contain("sign-up"));
        }

        [Test]
        public async Task InviteSendsTheChoicesAsTypedAndPrintsTheCodeOnce()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"id\":\"" + Id + "\",\"code\":\"ABCDE-FGHJK-MNPQR-STVWX\",\"created\":\"2026-12-09T00:00:00Z\",\"expires\":\"2026-12-10T00:00:00Z\",\"maxUses\":5,\"label\":\"friends\"}");

            CliResult result = await Cli.Run(Shell(), new[] { "sign-up", "invite", "--uses", "5", "--hours", "24", "--label", "friends" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            (string method, string uri, _, string body) = handler.Sent.Single();
            Assert.That((method, uri), Is.EqualTo(("POST", "http://127.0.0.1:9701/v1/sign-up/invites")));
            using JsonDocument json = JsonDocument.Parse(body);
            Assert.That((json.RootElement.GetProperty("maxUses").GetInt32(), json.RootElement.GetProperty("lifetimeHours").GetInt32(), json.RootElement.GetProperty("label").GetString()), Is.EqualTo((5, 24, "friends")));
            Assert.That(json.RootElement.TryGetProperty("unlimited", out _), Is.False, "left out, not false");
            Assert.That(System.Text.RegularExpressions.Regex.Matches(result.Out, "ABCDE-FGHJK-MNPQR-STVWX").Count, Is.EqualTo(1));
            Assert.That(result.Error, Does.Not.Contain("ABCDE"));
        }

        [Test]
        public async Task UnlimitedAndNoExpirySendTheirSwitchesAndNothingElse()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"id\":\"" + Id + "\",\"code\":\"ABCDE-FGHJK-MNPQR-STVWX\",\"created\":\"2026-12-09T00:00:00Z\",\"expires\":null,\"maxUses\":null}");

            CliResult result = await Cli.Run(Shell(), new[] { "sign-up", "invite", "--unlimited", "--no-expiry" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            using JsonDocument json = JsonDocument.Parse(handler.Sent.Single().Body);
            Assert.That((json.RootElement.GetProperty("unlimited").GetBoolean(), json.RootElement.GetProperty("noExpiry").GetBoolean()), Is.EqualTo((true, true)));
            Assert.That(json.RootElement.EnumerateObject().Count(), Is.EqualTo(2));
        }

        [TestCase("--uses", "0")]
        [TestCase("--hours", "0")]
        [TestCase("--uses", "many")]
        public async Task ABadNumberIsRefusedBeforeAnythingIsSent(string flag, string value)
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            CliResult result = await Cli.Run(Shell(), new[] { "sign-up", "invite", flag, value }, handler: handler);

            Assert.That(result.Exit, Is.Not.EqualTo(0));
            Assert.That(handler.Sent, Is.Empty);
        }

        [Test]
        public async Task InvitesListsByFilterAndPrintsLabelsAndCountsNotCodes()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"invites\":[{\"id\":\"" + Id + "\",\"label\":\"friends\",\"state\":\"partly_used\",\"uses\":2,\"maxUses\":5,\"created\":\"2026-12-09T00:00:00Z\",\"expires\":null,\"createdBy\":\"" + Maker + "\"}],\"next\":null}");

            CliResult result = await Cli.Run(Shell(), new[] { "sign-up", "invites", "--state", "partly_used", "--created-by", Maker, "--limit", "20" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            (string method, string uri, _, _) = handler.Sent.Single();
            Assert.That(method, Is.EqualTo("GET"));
            Assert.That(uri, Does.StartWith("http://127.0.0.1:9701/v1/sign-up/invites?").And.Contain("state=partly_used").And.Contain("createdBy=" + Maker).And.Contain("limit=20"));
            Assert.That(result.Out, Does.Contain("friends").And.Contain("partly_used"));
        }

        [Test]
        public async Task RetireAndClearAskFirstThenSendTheFilterAndPrintTheCounts()
        {
            RecordingHandler retire = new RecordingHandler(200, "{\"retired\":7}");
            RecordingHandler clear = new RecordingHandler(200, "{\"cleared\":4,\"usesRemoved\":9}");

            CliResult asks = await Cli.Run(Shell(), new[] { "sign-up", "retire-invites", "--state", "all" }, handler: retire);
            CliResult retired = await Cli.Run(Shell(), new[] { "sign-up", "retire-invites", "--state", "live", "--created-by", Maker, "--created-before", "2026-12-01T00:00:00Z", "--yes" }, handler: retire);
            CliResult cleared = await Cli.Run(Shell(), new[] { "sign-up", "clear-invites", "--state", "expired", "--yes" }, handler: clear);

            Assert.That(asks.Exit, Is.EqualTo(2), "no terminal: a destructive command needs --yes");
            (string method, string uri, _, string body) = retire.Sent.Single();
            Assert.That((method, uri), Is.EqualTo(("POST", "http://127.0.0.1:9701/v1/sign-up/invites/retire")));
            using JsonDocument json = JsonDocument.Parse(body);
            Assert.That((json.RootElement.GetProperty("state").GetString(), json.RootElement.GetProperty("createdBy").GetString()), Is.EqualTo(("live", Maker)));
            Assert.That(retired.Out, Does.Contain("7"));
            Assert.That(clear.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:9701/v1/sign-up/invites/clear"));
            Assert.That(cleared.Out, Does.Contain("4").And.Contain("9"));
        }

        [Test]
        public async Task ABulkActionWithNoStateIsAUsageErrorAndSendsNothing()
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            CliResult result = await Cli.Run(Shell(), new[] { "sign-up", "clear-invites", "--yes" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(2));
            Assert.That(handler.Sent, Is.Empty);
        }

        [Test]
        public async Task RevokeAndClearOneTakeTheIdAsAPathArgument()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"id\":\"" + Id + "\",\"state\":\"revoked\",\"cleared\":true}");

            await Cli.Run(Shell(), new[] { "sign-up", "revoke-invite", Id, "--yes" }, handler: handler);
            await Cli.Run(Shell(), new[] { "sign-up", "clear-invite", Id, "--yes" }, handler: handler);

            Assert.That(handler.Sent.Select(s => (s.Method, s.Uri)), Is.EqualTo(new[]
            {
                ("DELETE", "http://127.0.0.1:9701/v1/sign-up/invites/" + Id),
                ("POST", "http://127.0.0.1:9701/v1/sign-up/invites/" + Id + "/clear"),
            }));
        }
    }
}
