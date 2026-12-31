using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// <c>halcyon-admin user partner</c> and <c>user partner-end</c>: the commands of <c>PUT</c> and <c>DELETE /v1/users/{id}/partner</c> (ADR 0052 point 5). <c>CommandTableTests</c> holds them to the API's OpenAPI document and
    /// the docs' route table; here, what they send and print.
    /// </summary>
    [TestFixture]
    public sealed class UserPartnerCommandTests
    {
        private const string Token = "hl-0123456789abcdef0123456789abcdef0123456789abcdef";
        private const string Id = "123e4567-e89b-12d3-a456-426614174000";
        private const string Other = "9b2d6f1e-3c4a-4d5b-8e7f-0a1b2c3d4e5f";

        private static Dictionary<string, string> Shell()
        {
            return new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:8002", ["HALCYON_ADMIN_TOKEN"] = Token };
        }

        [Test]
        public async Task ThePartnerCommandPutsThePartnerIdAndShowsTheAnswer()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"changed\":true,\"partnerId\":\"" + Other + "\"}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "partner", Id, "--partner", Other }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Method, Is.EqualTo("PUT"));
            Assert.That(handler.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:8002/v1/users/" + Id + "/partner"));
            using JsonDocument body = JsonDocument.Parse(handler.Sent.Single().Body);
            Assert.That(body.RootElement.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "partnerId" }));
            Assert.That(body.RootElement.GetProperty("partnerId").GetString(), Is.EqualTo(Other));
            Assert.That(result.Out, Does.Contain("changed").And.Contain("true").And.Contain(Other));
        }

        [TestCase("--partner", "not-an-id", TestName = "APartnerThatIsNoId")]
        [TestCase(TestName = "NoPartner")]
        public async Task APartnerCommandWithoutAPartnerIdIsAMistakeSentToNobody(params string[] options)
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "partner", Id }.Concat(options).ToArray(), handler: handler);

            Assert.That(result.Exit, Is.Not.EqualTo(0));
            Assert.That(handler.Sent, Is.Empty);
        }

        [Test]
        public async Task ThePartnerEndCommandDeletesAndShowsTheFormerPartner()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"changed\":true,\"formerPartnerId\":\"" + Other + "\"}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "partner-end", Id }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Method, Is.EqualTo("DELETE"));
            Assert.That(handler.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:8002/v1/users/" + Id + "/partner"));
            Assert.That(result.Out, Does.Contain("changed").And.Contain("formerPartnerId").And.Contain(Other));
        }

        [Test]
        public void TheCommandsNeedUsersWriteAndAreInTheUserGroup()
        {
            CommandSpec set = CommandTable.All.Single(c => c.Route == "/v1/users/{id}/partner" && c.Method == "PUT");
            CommandSpec end = CommandTable.All.Single(c => c.Route == "/v1/users/{id}/partner" && c.Method == "DELETE");

            Assert.That((set.Group, set.Verb, set.Needs), Is.EqualTo(("user", "partner", "users:write")));
            Assert.That((end.Group, end.Verb, end.Needs), Is.EqualTo(("user", "partner-end", "users:write")));
            Assert.That(end.Destructive, Is.False, "ending a partnership needs no confirmation: it is a set state, repeated with no harm");
            Assert.That(CommandTable.NoCommand.Keys.Any(k => k.Contains("/partner")), Is.False, "a route with a command is not listed as one with none");
        }
    }
}
