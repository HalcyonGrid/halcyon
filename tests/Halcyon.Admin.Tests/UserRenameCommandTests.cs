using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// <c>halcyon-admin user rename</c>: the command of <c>PUT /v1/users/{id}/name</c> (ADR 0052 point 5). <c>CommandTableTests</c> holds it to the API's OpenAPI document and the docs' route table;
    /// here, what it sends and prints.
    /// </summary>
    [TestFixture]
    public sealed class UserRenameCommandTests
    {
        private const string Token = "hl-0123456789abcdef0123456789abcdef0123456789abcdef";
        private const string Id = "123e4567-e89b-12d3-a456-426614174000";

        private static Dictionary<string, string> Shell()
        {
            return new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:8002", ["HALCYON_ADMIN_TOKEN"] = Token };
        }

        [Test]
        public async Task TheCommandPutsTheNamesAndShowsTheAnswer()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"changed\":true,\"firstName\":\"Jane\",\"lastName\":\"Doe\",\"name\":\"Jane Doe\"}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "rename", Id, "--first", "Jane", "--last", "Doe" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Method, Is.EqualTo("PUT"));
            Assert.That(handler.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:8002/v1/users/" + Id + "/name"));
            using JsonDocument body = JsonDocument.Parse(handler.Sent.Single().Body);
            Assert.That(body.RootElement.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "firstName", "lastName" }));
            Assert.That(body.RootElement.GetProperty("firstName").GetString(), Is.EqualTo("Jane"));
            Assert.That(body.RootElement.GetProperty("lastName").GetString(), Is.EqualTo("Doe"));
            Assert.That(result.Out, Does.Contain("changed").And.Contain("true").And.Contain("Jane Doe"));
        }

        [Test]
        public async Task ALastNameLeftOutIsLeftOutOfTheBodySoTheAccountIsASingleNameAccount()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"changed\":true,\"firstName\":\"Jane\",\"lastName\":\"Resident\",\"name\":\"Jane Resident\"}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "rename", Id, "--first", "Jane" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            using JsonDocument body = JsonDocument.Parse(handler.Sent.Single().Body);
            Assert.That(body.RootElement.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "firstName" }));
        }

        [Test]
        public async Task TheOverrideIsASwitchThatIsSentOnlyWhenGiven()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"changed\":true,\"firstName\":\"Jane\",\"lastName\":\"Doe\",\"name\":\"Jane Doe\"}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "rename", Id, "--first", "Jane", "--last", "Doe", "--allow-reserved-name" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            using JsonDocument body = JsonDocument.Parse(handler.Sent.Single().Body);
            Assert.That(body.RootElement.GetProperty("allowReservedName").GetBoolean(), Is.True);
        }

        [Test]
        public async Task AMissingFirstNameIsAMistakeSentToNobody()
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "rename", Id, "--last", "Doe" }, handler: handler);

            Assert.That(result.Exit, Is.Not.EqualTo(0));
            Assert.That(handler.Sent, Is.Empty);
        }

        [Test]
        public void TheCommandNeedsUsersWriteAndIsInTheUserGroup()
        {
            CommandSpec command = CommandTable.All.Single(c => c.Route == "/v1/users/{id}/name");

            Assert.That(command.Group, Is.EqualTo("user"));
            Assert.That(command.Verb, Is.EqualTo("rename"));
            Assert.That(command.Method, Is.EqualTo("PUT"));
            Assert.That(command.Needs, Is.EqualTo("users:write"));
            Assert.That(CommandTable.NoCommand.Keys.Any(k => k.Contains("/name")), Is.False, "a route with a command is not listed as one with none");
        }
    }
}
