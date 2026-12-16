using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// The commands of handoff brief 43 stage 2 (agents, blacklist, nuke, running-region backup, stop and start, the process's logins, the grid's settings): the request each sends, checked against a handler
    /// that records it. <c>CommandTableTests</c> holds every one of these to the API's OpenAPI document and the route table of the docs; what is tested here is what the tool does with an argument: nothing reaches
    /// a path, a query or a body except as the value it was typed as, a destructive command asks, and <c>--keep-stopped</c> sets the definition first and takes nothing offline if that fails.
    /// </summary>
    [TestFixture]
    public sealed class Stage2CommandTests
    {
        private const string Token = "hl-0123456789abcdef0123456789abcdef0123456789abcdef";
        private const string Region = "123e4567-e89b-12d3-a456-426614174000";
        private const string Agent = "223e4567-e89b-12d3-a456-426614174000";

        private static Dictionary<string, string> Shell()
        {
            return new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701", ["HALCYON_ADMIN_TOKEN"] = Token };
        }

        [Test]
        public async Task NukeSendsTheOwnerTheConfirmationAndTheDryRunAsTypedAndAsksBeforeAnythingIsSent()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"dryRun\":true,\"objects\":3,\"prims\":7}");

            CliResult asks = await Cli.Run(Shell(), new[] { "nuke", Region, "--owner-id", "all", "--confirm", "all" }, handler: handler);
            Assert.That(asks.Exit, Is.EqualTo(2), "no terminal: a destructive command needs --yes");
            Assert.That(handler.Sent, Is.Empty);

            CliResult dry = await Cli.Run(Shell(), new[] { "nuke", Region, "--owner-id", "all", "--confirm", "all", "--dry-run", "--yes" }, handler: handler);

            Assert.That(dry.Exit, Is.EqualTo(0), dry.Error);
            (string method, string uri, _, string body) = handler.Sent.Single();
            Assert.That((method, uri), Is.EqualTo(("POST", "http://127.0.0.1:9701/v1/running-regions/" + Region + "/nuke")));
            using JsonDocument json = JsonDocument.Parse(body);
            Assert.That((json.RootElement.GetProperty("ownerId").GetString(), json.RootElement.GetProperty("confirm").GetString(), json.RootElement.GetProperty("dryRun").GetBoolean()), Is.EqualTo(("all", "all", true)));
            Assert.That(dry.Out, Does.Contain("objects"));
        }

        [Test]
        public async Task ANukeWithoutItsConfirmationSendsWhatItHasAndShowsWhatTheServerSaysItMustBe()
        {
            RecordingHandler handler = new RecordingHandler(400, "{\"error\":\"confirmation_required\",\"message\":\"x\",\"expected\":\"all\"}");

            CliResult result = await Cli.Run(Shell(), new[] { "nuke", Region, "--owner-id", "all", "--yes" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("confirmation_required").And.Contain("\"all\""));
            using JsonDocument json = JsonDocument.Parse(handler.Sent.Single().Body);
            Assert.That(json.RootElement.TryGetProperty("confirm", out _), Is.False, "left out, not sent empty");
        }

        [Test]
        public async Task KeepStoppedDisablesTheDefinitionAtTheOtherAddressAfterTheStopWasAccepted()
        {
            RecordingHandler handler = new RecordingHandler(req => req.Method.Method == "PUT" ? (200, "{\"id\":\"" + Region + "\",\"name\":\"Plaza\"}", null) : (202, "{\"jobId\":\"0a0a0a0a-1\",\"state\":\"queued\",\"kind\":\"regions.offline\",\"target\":\"" + Region + "\"}", null));

            CliResult result = await Cli.Run(Shell(), new[] { "running-region", "stop", Region, "--confirm", "Plaza", "--keep-stopped", "--definitions-url", "http://127.0.0.1:9702", "--yes" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Select(s => (s.Method, s.Uri)), Is.EqualTo(new[]
            {
                ("DELETE", "http://127.0.0.1:9701/v1/running-regions/" + Region),
                ("PUT", "http://127.0.0.1:9702/v1/regions/" + Region),
            }), "the region first, and the definition once the stop was accepted");
            Assert.That(handler.Sent[1].Body, Is.EqualTo("{\"enabled\":false}"));
            using JsonDocument stop = JsonDocument.Parse(handler.Sent[0].Body);
            Assert.That(stop.RootElement.GetProperty("confirm").GetString(), Is.EqualTo("Plaza"));
            Assert.That(result.Error, Does.Contain("stays offline across a restart"));
        }

        [TestCase(400, "confirmation_required")]
        [TestCase(409, "confirmation_mismatch")]
        [TestCase(404, "region_not_found")]
        [TestCase(409, "region_busy")]
        public async Task KeepStoppedLeavesTheDefinitionAloneWhenTheStopIsRefused(int status, string code)
        {
            RecordingHandler handler = new RecordingHandler(status, "{\"error\":\"" + code + "\",\"message\":\"no\"}");

            CliResult result = await Cli.Run(Shell(), new[] { "running-region", "stop", Region, "--confirm", "Plaza", "--keep-stopped", "--definitions-url", "http://127.0.0.1:9702", "--yes" }, handler: handler);

            Assert.That(result.Exit, Is.Not.EqualTo(0));
            Assert.That(handler.Sent.Select(s => s.Method), Is.EqualTo(new[] { "DELETE" }), "the definition was not touched");
        }

        [Test]
        public async Task AStopThatStandsButWhoseDefinitionCannotBeDisabledSaysSoAndExitsNonZero()
        {
            RecordingHandler handler = new RecordingHandler(req => req.Method.Method == "PUT" ? (403, "{\"error\":\"forbidden\",\"message\":\"no\"}", null) : (202, "{\"jobId\":\"0a0a0a0a-1\",\"state\":\"queued\",\"kind\":\"k\",\"target\":\"t\"}", null));

            CliResult result = await Cli.Run(Shell(), new[] { "running-region", "stop", Region, "--confirm", "Plaza", "--keep-stopped", "--definitions-url", "http://127.0.0.1:9702", "--yes" }, handler: handler);

            Assert.That(result.Exit, Is.Not.EqualTo(0));
            Assert.That(result.Error, Does.Contain("stop was accepted").And.Contain("definition could not be disabled"));
        }

        [TestCase("--keep-stopped")]
        [TestCase("--definitions-url http://127.0.0.1:9702 --keep-stopped --dry-run")]
        public async Task KeepStoppedNeedsTheDefinitionsAddressAndCannotBeADryRun(string extra)
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            CliResult result = await Cli.Run(Shell(), new[] { "running-region", "stop", Region, "--confirm", "Plaza", "--yes" }.Concat(extra.Split(' ')).ToArray(), handler: handler);

            Assert.That(result.Exit, Is.EqualTo(2), result.Error);
            Assert.That(handler.Sent, Is.Empty);
        }

        [Test]
        public async Task ABlacklistEntryToRemoveGoesInTheQueryEscapedAndAddGoesInTheBody()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"removed\":true,\"added\":true,\"persisted\":true}");

            Assert.That((await Cli.Run(Shell(), new[] { "blacklist", "remove", "--kind", "name", "--value", "a&kind=owner b" }, handler: handler)).Exit, Is.EqualTo(0));
            Assert.That((await Cli.Run(Shell(), new[] { "blacklist", "add", "--kind", "name", "--value", "Spam \"box\"" }, handler: handler)).Exit, Is.EqualTo(0));

            Assert.That(handler.Sent[0].Uri, Is.EqualTo("http://127.0.0.1:9701/v1/process/blacklist?kind=name&value=a%26kind%3Downer%20b"));
            Assert.That(handler.Sent[0].Body, Is.Null, "the entry is in the query: a DELETE carries no body here");
            Assert.That(JsonDocument.Parse(handler.Sent[1].Body).RootElement.GetProperty("value").GetString(), Is.EqualTo("Spam \"box\""));
        }

        [Test]
        public async Task TheGridsLocationListsAreRepeatedOptionsAndAnEmptyOneIsTheEmptyList()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"locations\":[]}");

            Assert.That((await Cli.Run(Shell(), new[] { "grid", "set-default-regions", "--location", "Plaza/128/128/25", "--location", "Beach, north/1/2/3" }, handler: handler)).Exit, Is.EqualTo(0));
            Assert.That((await Cli.Run(Shell(), new[] { "grid", "set-default-logins", "--location", "" }, handler: handler)).Exit, Is.EqualTo(0));

            Assert.That(handler.Sent[0].Method + " " + handler.Sent[0].Uri, Is.EqualTo("PUT http://127.0.0.1:9701/v1/grid/default-regions"));
            Assert.That(handler.Sent[0].Body, Is.EqualTo("{\"locations\":[\"Plaza/128/128/25\",\"Beach, north/1/2/3\"]}"), "a comma is part of a location, not a separator");
            Assert.That(handler.Sent[1].Body, Is.EqualTo("{\"locations\":[]}"));
        }

        [Test]
        public async Task TheSignUpModesAreRepeatedOptionsAnEmptyOneIsTheEmptyListAndNoneIsAMistakeSentToNobody()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"modes\":[\"invite\"]}");

            Assert.That((await Cli.Run(Shell(), new[] { "grid", "set-sign-up", "--mode", "invite", "--mode", "approval" }, handler: handler)).Exit, Is.EqualTo(0));
            Assert.That((await Cli.Run(Shell(), new[] { "grid", "set-sign-up", "--mode", "" }, handler: handler)).Exit, Is.EqualTo(0));
            Assert.That((await Cli.Run(Shell(), new[] { "grid", "set-sign-up" }, handler: handler)).Exit, Is.EqualTo(2), "off is said with an empty --mode, never by saying nothing");

            Assert.That(handler.Sent.Select(s => s.Method + " " + s.Uri), Is.EqualTo(new[] { "PUT http://127.0.0.1:9701/v1/grid/sign-up", "PUT http://127.0.0.1:9701/v1/grid/sign-up" }));
            Assert.That(handler.Sent[0].Body, Is.EqualTo("{\"modes\":[\"invite\",\"approval\"]}"));
            Assert.That(handler.Sent[1].Body, Is.EqualTo("{\"modes\":[]}"));
        }

        [Test]
        public async Task TheSignUpModesInForceAreShownAsAList()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"modes\":[\"invite\",\"approval\"]}");

            CliResult result = await Cli.Run(Shell(), new[] { "grid", "sign-up" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Method + " " + handler.Sent.Single().Uri, Is.EqualTo("GET http://127.0.0.1:9701/v1/grid/sign-up"));
            Assert.That(result.Out, Does.Contain("invite").And.Contain("approval"));
        }

        [Test]
        public async Task TheTermsVersionIsShownAndSetByOneOptionAndAMissingOneIsAMistakeSentToNobody()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"version\":\"2027-01-01\",\"require\":[\"signup\",\"login\"]}");

            CliResult shown = await Cli.Run(Shell(), new[] { "grid", "terms" }, handler: handler);
            CliResult set = await Cli.Run(Shell(), new[] { "grid", "set-terms", "--terms-version", "2027-01-01" }, handler: handler);
            CliResult none = await Cli.Run(Shell(), new[] { "grid", "set-terms" }, handler: handler);

            Assert.That(shown.Exit, Is.EqualTo(0), shown.Error);
            Assert.That(shown.Out, Does.Contain("2027-01-01").And.Contain("signup").And.Contain("login"));
            Assert.That(set.Exit, Is.EqualTo(0), set.Error);
            Assert.That(none.Exit, Is.EqualTo(2), "a version is always given");
            Assert.That(handler.Sent.Select(s => s.Method + " " + s.Uri), Is.EqualTo(new[] { "GET http://127.0.0.1:9701/v1/grid/terms", "PUT http://127.0.0.1:9701/v1/grid/terms" }));
            Assert.That(handler.Sent[1].Body, Is.EqualTo("{\"version\":\"2027-01-01\"}"));
        }

        [Test]
        public async Task AnAccountsTermsAreShownAsRowsWithTheCurrentVersionAfterThem()
        {
            RecordingHandler handler = new RecordingHandler(200,
                "{\"version\":\"2027-01-01\",\"acceptedCurrent\":false,\"accepted\":[{\"version\":\"2026-12-09\",\"accepted\":\"2026-12-09T10:00:00+00:00\",\"via\":\"sign-up\"}]}");
            string id = "6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c";

            CliResult result = await Cli.Run(Shell(), new[] { "user", "terms", id }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Method + " " + handler.Sent.Single().Uri, Is.EqualTo("GET http://127.0.0.1:9701/v1/users/" + id + "/terms"));
            Assert.That(result.Out, Does.Contain("2026-12-09").And.Contain("sign-up"));
            Assert.That(result.Out, Does.Contain("version: 2027-01-01").And.Contain("acceptedCurrent: False").IgnoreCase);
        }

        [Test]
        public async Task AnAccountsTermsNeedAnAccountAndANonIdIsLookedUpAsANameAndNeverSentToTheRoute()
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            Assert.That((await Cli.Run(Shell(), new[] { "user", "terms", "not-an-id" }, handler: handler)).Exit, Is.EqualTo(1), "a name, and the search's answer here is not a list of accounts");
            Assert.That((await Cli.Run(Shell(), new[] { "user", "terms" }, handler: handler)).Exit, Is.EqualTo(2));
            Assert.That(handler.Sent.Select(s => new Uri(s.Uri).AbsolutePath), Is.All.EqualTo("/v1/users"), "only the account search was made");
        }

        [Test]
        public async Task ALogOffSaysOnStandardErrorThatTheSignInPagesBrowserSessionsStandAndNamesTheCommandThatEndsThem()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"loggedOff\":true}");
            string id = "6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c";

            CliResult result = await Cli.Run(Shell(), new[] { "agent", "logoff", id }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Error, Does.Contain("user end-web-sessions").And.Contain("does not end the browser sessions"));
            Assert.That(result.Out, Does.Not.Contain("end-web-sessions"), "standard output is the answer and nothing else");
            Assert.That(handler.Sent.Single().Method + " " + handler.Sent.Single().Uri, Is.EqualTo("POST http://127.0.0.1:9701/v1/users/" + id + "/logoff"));
        }

        [Test]
        public async Task AnAccountsBrowserSessionsAreEndedByIdAndTheCountIsShown()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"ended\":3}");
            string id = "6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c";

            CliResult result = await Cli.Run(Shell(), new[] { "user", "end-web-sessions", id }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Method + " " + handler.Sent.Single().Uri, Is.EqualTo("DELETE http://127.0.0.1:9701/v1/users/" + id + "/web-sessions"));
            Assert.That(result.Out, Does.Contain("3"));
            Assert.That((await Cli.Run(Shell(), new[] { "user", "end-web-sessions", "not-an-id" }, handler: handler)).Exit, Is.EqualTo(1), "a name, and nobody has it");
            Assert.That((await Cli.Run(Shell(), new[] { "user", "end-web-sessions" }, handler: handler)).Exit, Is.EqualTo(2));
            Assert.That(handler.Sent.Count(s => s.Method == "DELETE"), Is.EqualTo(1), "a mistake ends no one's sessions");
        }

        [Test]
        public async Task TheTwoFactorCommandsReadResetAndForgetByTheAccountsId()
        {
            string id = "6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c";
            RecordingHandler read = new RecordingHandler(200, "{\"state\":\"on\",\"confirmed\":\"2026-12-11T10:00:00+00:00\",\"recoveryCodesLeft\":9,\"rememberedComputers\":2,\"lockedUntil\":null}");
            CliResult shown = await Cli.Run(Shell(), new[] { "user", "two-factor", id }, handler: read);
            Assert.That(shown.Exit, Is.EqualTo(0), shown.Error);
            Assert.That(read.Sent.Single().Method + " " + read.Sent.Single().Uri, Is.EqualTo("GET http://127.0.0.1:9701/v1/users/" + id + "/two-factor"));
            Assert.That(shown.Out, Does.Contain("on").And.Contain("9"));

            RecordingHandler reset = new RecordingHandler(200, "{\"removed\":true,\"sessionsEnded\":2,\"revocation\":\"applied\"}");
            CliResult removed = await Cli.Run(Shell(), new[] { "user", "reset-two-factor", id }, handler: reset);
            Assert.That(removed.Exit, Is.EqualTo(0), removed.Error);
            Assert.That(reset.Sent.Single().Method + " " + reset.Sent.Single().Uri, Is.EqualTo("DELETE http://127.0.0.1:9701/v1/users/" + id + "/two-factor"));
            Assert.That(removed.Out, Does.Contain("applied"));

            RecordingHandler forget = new RecordingHandler(200, "{\"forgotten\":2}");
            CliResult forgotten = await Cli.Run(Shell(), new[] { "user", "forget-computers", id }, handler: forget);
            Assert.That(forgotten.Exit, Is.EqualTo(0), forgotten.Error);
            Assert.That(forget.Sent.Single().Method + " " + forget.Sent.Single().Uri, Is.EqualTo("DELETE http://127.0.0.1:9701/v1/users/" + id + "/remembered-computers"));

            RecordingHandler never = new RecordingHandler(200, "{}");
            foreach (string verb in new[] { "two-factor", "reset-two-factor", "forget-computers" })
            {
                Assert.That((await Cli.Run(Shell(), new[] { "user", verb, "not-an-id" }, handler: never)).Exit, Is.EqualTo(1), "a name, and nobody has it");
                Assert.That((await Cli.Run(Shell(), new[] { "user", verb }, handler: never)).Exit, Is.EqualTo(2));
            }
            Assert.That(never.Sent.Select(s => new Uri(s.Uri).AbsolutePath), Is.All.EqualTo("/v1/users"), "only the account search was made");
        }

        [Test]
        public async Task TheResetCodeCommandsMakeAndCancelByTheAccountsId()
        {
            string id = "6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c";
            RecordingHandler make = new RecordingHandler(200, "{\"code\":\"ABCDE-FGHJK-MNPQR-STVWX\",\"expires\":\"2026-12-12T10:00:00+00:00\"}");
            CliResult made = await Cli.Run(Shell(), new[] { "user", "reset-code", id }, handler: make);
            Assert.That(made.Exit, Is.EqualTo(0), made.Error);
            Assert.That(make.Sent.Single().Method + " " + make.Sent.Single().Uri, Is.EqualTo("POST http://127.0.0.1:9701/v1/users/" + id + "/password-reset-code"));
            Assert.That(made.Out, Does.Contain("ABCDE-FGHJK-MNPQR-STVWX").And.Contain("2026-12-12"), "the one time the code is shown");

            RecordingHandler cancel = new RecordingHandler(200, "{\"removed\":true}");
            CliResult cancelled = await Cli.Run(Shell(), new[] { "user", "cancel-reset-code", id }, handler: cancel);
            Assert.That(cancelled.Exit, Is.EqualTo(0), cancelled.Error);
            Assert.That(cancel.Sent.Single().Method + " " + cancel.Sent.Single().Uri, Is.EqualTo("DELETE http://127.0.0.1:9701/v1/users/" + id + "/password-reset-code"));

            RecordingHandler never = new RecordingHandler(200, "{}");
            foreach (string verb in new[] { "reset-code", "cancel-reset-code" })
            {
                Assert.That((await Cli.Run(Shell(), new[] { "user", verb, "not-an-id" }, handler: never)).Exit, Is.EqualTo(1), "a name, and nobody has it");
                Assert.That((await Cli.Run(Shell(), new[] { "user", verb }, handler: never)).Exit, Is.EqualTo(2));
            }
            Assert.That(never.Sent.Select(s => new Uri(s.Uri).AbsolutePath), Is.All.EqualTo("/v1/users"), "only the account search was made");
        }

        [Test]
        public async Task TheLoginSettingsNeedOneOptionAndTheLevelIsAWholeNumber()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"minLevel\":100,\"text\":\"Back soon\"}");

            Assert.That((await Cli.Run(Shell(), new[] { "grid", "set-login" }, handler: handler)).Exit, Is.EqualTo(2), "nothing to change");
            Assert.That((await Cli.Run(Shell(), new[] { "grid", "set-login", "--min-level", "-1" }, handler: handler)).Exit, Is.EqualTo(2));
            Assert.That((await Cli.Run(Shell(), new[] { "grid", "set-login", "--min-level", "high" }, handler: handler)).Exit, Is.EqualTo(2));
            Assert.That(handler.Sent, Is.Empty);

            CliResult ok = await Cli.Run(Shell(), new[] { "grid", "set-login", "--min-level", "100", "--text", "Back soon" }, handler: handler);

            Assert.That(ok.Exit, Is.EqualTo(0), ok.Error);
            Assert.That(handler.Sent.Single().Body, Is.EqualTo("{\"minLevel\":100,\"text\":\"Back soon\"}"));
        }

        [Test]
        public async Task ATeleportOutsideTheRegionIsRefusedBeforeAnythingIsSent()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"requested\":true}");

            foreach (string[] args in new[]
            {
                new[] { "agent", "teleport", Region, Agent, "--region-name", "Plaza", "--x", "256", "--y", "1", "--z", "1" },
                new[] { "agent", "teleport", Region, Agent, "--region-name", "Plaza", "--x", "1", "--y", "-1", "--z", "1" },
                new[] { "agent", "teleport", Region, Agent, "--region-name", "Plaza", "--x", "1", "--y", "1" },
                new[] { "agent", "teleport", Region, "not-an-id", "--region-name", "Plaza", "--x", "1", "--y", "1", "--z", "1" },
            })
            {
                Assert.That((await Cli.Run(Shell(), args, handler: handler)).Exit, Is.EqualTo(2), string.Join(" ", args));
            }
            Assert.That(handler.Sent, Is.Empty);

            Assert.That((await Cli.Run(Shell(), new[] { "agent", "teleport", Region, Agent, "--region-name", "Plaza", "--x", "128", "--y", "128", "--z", "25" }, handler: handler)).Exit, Is.EqualTo(0));
            Assert.That(handler.Sent.Single().Body, Is.EqualTo("{\"regionName\":\"Plaza\",\"x\":128,\"y\":128,\"z\":25}"));
        }

        [Test]
        public async Task StartBackupLoginsAndKickSendWhatTheRouteTakes()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"enabled\":false,\"kicked\":true,\"jobId\":\"0a0a0a0a-1\",\"state\":\"queued\",\"kind\":\"k\",\"target\":\"t\"}");

            await Cli.Run(Shell(), new[] { "running-region", "start", "--region-id", Region }, handler: handler);
            await Cli.Run(Shell(), new[] { "running-region", "backup", Region }, handler: handler);
            await Cli.Run(Shell(), new[] { "process", "set-logins", "--enabled", "false" }, handler: handler);
            await Cli.Run(Shell(), new[] { "agent", "kick", Region, Agent, "--message", "Behave" }, handler: handler);

            Assert.That(handler.Sent.Select(s => s.Method + " " + s.Uri.Replace("http://127.0.0.1:9701", string.Empty)), Is.EqualTo(new[]
            {
                "POST /v1/running-regions", "POST /v1/running-regions/" + Region + "/backup", "PUT /v1/process/logins", "POST /v1/running-regions/" + Region + "/agents/" + Agent + "/kick",
            }));
            Assert.That(handler.Sent[0].Body, Is.EqualTo("{\"regionId\":\"" + Region + "\"}"));
            Assert.That(handler.Sent[2].Body, Is.EqualTo("{\"enabled\":false}"));
        }
    }
}
