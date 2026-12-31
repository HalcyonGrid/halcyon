using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// <c>halcyon-admin grid counts</c>: the command of <c>GET /v1/grid/counts</c> (ADR 0052 point 6). <c>CommandTableTests</c> holds it to the API's OpenAPI document and the docs' route table;
    /// here, what it sends and prints.
    /// </summary>
    [TestFixture]
    public sealed class GridCountsCommandTests
    {
        private const string Token = "hl-0123456789abcdef0123456789abcdef0123456789abcdef";

        private static Dictionary<string, string> Shell()
        {
            return new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:8002", ["HALCYON_ADMIN_TOKEN"] = Token };
        }

        [Test]
        public async Task TheCommandReadsTheCountsAndShowsThem()
        {
            RecordingHandler handler = new RecordingHandler(200,
                "{\"asOf\":\"2026-12-22T10:00:00Z\",\"online\":42,\"accounts\":3121,\"logins\":{\"day\":{\"logins\":310,\"residents\":120},\"week\":{\"logins\":1900,\"residents\":410},\"month\":{\"logins\":7100,\"residents\":860}}}");

            CliResult result = await Cli.Run(Shell(), new[] { "grid", "counts" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Method, Is.EqualTo("GET"));
            Assert.That(handler.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:8002/v1/grid/counts"));
            Assert.That(handler.Sent.Single().Authorization, Is.EqualTo("Bearer " + Token));
            Assert.That(result.Out, Does.Contain("online").And.Contain("42").And.Contain("accounts").And.Contain("3121").And.Contain("2026-12-22T10:00:00Z"));
            Assert.That(result.Out, Does.Contain("310").And.Contain("7100"), "the logins of each window");
        }

        [Test]
        public void TheCommandNeedsGridReadAndIsInTheGridGroup()
        {
            CommandSpec command = CommandTable.All.Single(c => c.Route == "/v1/grid/counts");

            Assert.That(command.Group, Is.EqualTo("grid"));
            Assert.That(command.Verb, Is.EqualTo("counts"));
            Assert.That(command.Method, Is.EqualTo("GET"));
            Assert.That(command.Needs, Is.EqualTo("grid:read"));
            Assert.That(CommandTable.NoCommand.Keys.Any(k => k.Contains("/v1/grid/counts")), Is.False, "a route with a command is not listed as one with none");
        }
    }
}
