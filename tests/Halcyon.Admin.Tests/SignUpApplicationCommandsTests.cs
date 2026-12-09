using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// The <c>sign-up</c> commands of the approval queue (ADR 0051 decisions 6 and 14, brief 123 item C1 stage 4): list the applications, read one, approve and reject, each the request the API's route takes, and a note
    /// that an applicant typed is cleaned before it is printed (it is a stranger's text: it may carry a terminal escape). <c>CommandTableTests</c> holds every command to the API's document and the docs' route table.
    /// </summary>
    [TestFixture]
    public sealed class SignUpApplicationCommandsTests
    {
        private const string Token = "hl-0123456789abcdef0123456789abcdef0123456789abcdef";
        private const string Id = "123e4567-e89b-12d3-a456-426614174000";

        private static Dictionary<string, string> Shell()
        {
            return new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701", ["HALCYON_ADMIN_TOKEN"] = Token };
        }

        [Test]
        public void TheFourCommandsAreThereWithTheScopesTheDocsSay()
        {
            Assert.That(CommandTable.All.Single(c => c.Name == "sign-up applications").Needs, Is.EqualTo("signup:read"));
            Assert.That(CommandTable.All.Single(c => c.Name == "sign-up application").Needs, Is.EqualTo("signup:read"));
            Assert.That(CommandTable.All.Single(c => c.Name == "sign-up approve").Needs, Is.EqualTo("signup:write"));
            Assert.That(CommandTable.All.Single(c => c.Name == "sign-up reject").Needs, Is.EqualTo("signup:write"));
            Assert.That(CommandTable.All.Single(c => c.Name == "sign-up reject").Destructive, Is.True, "a rejection asks before it sends anything");
        }

        [Test]
        public async Task ApplicationsListsByStateAndPrintsTheNameTheStateAndTheTime()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"applications\":[{\"id\":\"" + Id + "\",\"firstName\":\"Alice\",\"lastName\":\"Jones\",\"note\":\"hello\",\"state\":\"waiting\",\"applied\":\"2026-12-09T00:00:00Z\",\"expires\":\"2026-12-23T00:00:00Z\"}],\"next\":null}");

            CliResult result = await Cli.Run(Shell(), new[] { "sign-up", "applications", "--state", "waiting", "--limit", "20" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            (string method, string uri, _, _) = handler.Sent.Single();
            Assert.That(method, Is.EqualTo("GET"));
            Assert.That(uri, Does.StartWith("http://127.0.0.1:9701/v1/sign-up/applications?").And.Contain("state=waiting").And.Contain("limit=20"));
            Assert.That(result.Out, Does.Contain("Alice").And.Contain("Jones").And.Contain("waiting").And.Contain("hello"));
        }

        [Test]
        public async Task ApplicationReadsOneByIdAndPrintsTheNote()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"id\":\"" + Id + "\",\"firstName\":\"Alice\",\"lastName\":\"Jones\",\"note\":\"Please let me in.\",\"state\":\"waiting\",\"applied\":\"2026-12-09T00:00:00Z\",\"expires\":\"2026-12-23T00:00:00Z\"}");

            CliResult result = await Cli.Run(Shell(), new[] { "sign-up", "application", Id }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:9701/v1/sign-up/applications/" + Id));
            Assert.That(result.Out, Does.Contain("Please let me in."));
        }

        [Test]
        public async Task ANoteWithTerminalEscapesIsCleanedBeforeItIsPrintedInAListAndInOne()
        {
            string note = "evil \\u001b[2J\\u001b]0;owned\\u0007 \\u202e done";
            string one = "{\"id\":\"" + Id + "\",\"firstName\":\"Alice\",\"lastName\":\"Jones\",\"note\":\"" + note + "\",\"state\":\"waiting\",\"applied\":\"2026-12-09T00:00:00Z\",\"expires\":\"2026-12-23T00:00:00Z\"}";
            RecordingHandler list = new RecordingHandler(200, "{\"applications\":[" + one + "],\"next\":null}");
            RecordingHandler single = new RecordingHandler(200, one);

            CliResult listed = await Cli.Run(Shell(), new[] { "sign-up", "applications" }, handler: list);
            CliResult read = await Cli.Run(Shell(), new[] { "sign-up", "application", Id }, handler: single);

            foreach (CliResult result in new[] { listed, read })
            {
                Assert.That(result.Exit, Is.EqualTo(0), result.Error);
                // Ordinal: NUnit's string constraints compare by culture, which ignores control and format characters (every text "contains" the escape).
                Assert.That(result.Out.Any(c => c == '\u001b' || c == '\u0007' || c == '\u202e'), Is.False);
                Assert.That(result.Out, Does.Contain("evil").And.Contain("done"));
            }
        }

        [Test]
        public async Task ApproveAndRejectTakeTheIdAndPostToTheRoutesWithAColon()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"id\":\"" + Id + "\",\"state\":\"approved\"}");

            CliResult approved = await Cli.Run(Shell(), new[] { "sign-up", "approve", Id }, handler: handler);
            CliResult rejected = await Cli.Run(Shell(), new[] { "sign-up", "reject", Id, "--yes" }, handler: handler);

            Assert.That(approved.Exit, Is.EqualTo(0), approved.Error);
            Assert.That(handler.Sent.Select(s => (s.Method, s.Uri)), Is.EqualTo(new[]
            {
                ("POST", "http://127.0.0.1:9701/v1/sign-up/applications/" + Id + ":approve"),
                ("POST", "http://127.0.0.1:9701/v1/sign-up/applications/" + Id + ":reject"),
            }));
            Assert.That(approved.Out, Does.Contain("approved"));
        }

        [Test]
        public async Task RejectWithNoYesAndNoTerminalAsksAndSendsNothing()
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            CliResult result = await Cli.Run(Shell(), new[] { "sign-up", "reject", Id }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(2));
            Assert.That(handler.Sent, Is.Empty);
        }

        [TestCase("approve")]
        [TestCase("reject")]
        [TestCase("application")]
        public async Task ABadIdIsAUsageErrorAndSendsNothing(string verb)
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            CliResult result = await Cli.Run(Shell(), new[] { "sign-up", verb, "not-an-id", "--yes" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(2));
            Assert.That(handler.Sent, Is.Empty);
        }
    }
}
