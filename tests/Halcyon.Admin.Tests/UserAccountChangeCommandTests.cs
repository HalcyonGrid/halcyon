using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// <c>halcyon-admin user email</c>, <c>user home</c> and <c>user preferences</c>: the commands of <c>PUT /v1/users/{id}/email</c>, <c>/home</c> and <c>/preferences</c> (ADR 0052 point 5), and the new members <c>user show</c> prints.
    /// <c>CommandTableTests</c> holds them to the API's OpenAPI document and the docs' route table; here, what they send and print.
    /// </summary>
    [TestFixture]
    public sealed class UserAccountChangeCommandTests
    {
        private const string Token = "hl-0123456789abcdef0123456789abcdef0123456789abcdef";
        private const string Id = "123e4567-e89b-12d3-a456-426614174000";
        private const string Region = "7a1c0f0e-5b0a-4c4e-9d3b-0e5f6a7b8c9d";

        private static Dictionary<string, string> Shell()
        {
            return new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:8002", ["HALCYON_ADMIN_TOKEN"] = Token };
        }

        // ---- user email ----

        [Test]
        public async Task TheEmailCommandPutsTheAddressAndShowsTheAnswer()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"changed\":true}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "email", Id, "--email", "jane@example.org" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Method, Is.EqualTo("PUT"));
            Assert.That(handler.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:8002/v1/users/" + Id + "/email"));
            using JsonDocument body = JsonDocument.Parse(handler.Sent.Single().Body);
            Assert.That(body.RootElement.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "email" }));
            Assert.That(body.RootElement.GetProperty("email").GetString(), Is.EqualTo("jane@example.org"));
            Assert.That(result.Out, Does.Contain("changed").And.Contain("true"));
        }

        [Test]
        public async Task AnEmptyAddressSendsNullWhichClearsTheEmail()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"changed\":true}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "email", Id, "--email", "" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            using JsonDocument body = JsonDocument.Parse(handler.Sent.Single().Body);
            Assert.That(body.RootElement.GetProperty("email").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }

        [Test]
        public async Task AMissingEmailOptionIsAMistakeSentToNobody()
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "email", Id }, handler: handler);

            Assert.That(result.Exit, Is.Not.EqualTo(0));
            Assert.That(handler.Sent, Is.Empty);
        }

        // ---- user home ----

        [Test]
        public async Task TheHomeCommandPutsTheRegionThePositionAndTheLookAtAndShowsTheAnswer()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"changed\":true,\"regionId\":\"" + Region + "\",\"position\":{\"x\":128,\"y\":64.5,\"z\":25},\"lookAt\":{\"x\":1,\"y\":0,\"z\":0}}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "home", Id, "--region", Region, "--position", "128,64.5,25", "--look-at", "0, 1, 0" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Method, Is.EqualTo("PUT"));
            Assert.That(handler.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:8002/v1/users/" + Id + "/home"));
            using JsonDocument body = JsonDocument.Parse(handler.Sent.Single().Body);
            Assert.That(body.RootElement.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "regionId", "position", "lookAt" }));
            Assert.That(body.RootElement.GetProperty("regionId").GetString(), Is.EqualTo(Region));
            Assert.That(body.RootElement.GetProperty("position").GetProperty("x").GetDouble(), Is.EqualTo(128));
            Assert.That(body.RootElement.GetProperty("position").GetProperty("y").GetDouble(), Is.EqualTo(64.5));
            Assert.That(body.RootElement.GetProperty("position").GetProperty("z").GetDouble(), Is.EqualTo(25));
            Assert.That(body.RootElement.GetProperty("lookAt").GetProperty("y").GetDouble(), Is.EqualTo(1));
            Assert.That(result.Out, Does.Contain("changed").And.Contain(Region).And.Contain("128"));
        }

        [Test]
        public async Task ALookAtLeftOutIsLeftOutOfTheBody()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"changed\":true}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "home", Id, "--region", Region, "--position", "1,2,3" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            using JsonDocument body = JsonDocument.Parse(handler.Sent.Single().Body);
            Assert.That(body.RootElement.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "regionId", "position" }));
        }

        [TestCase("1,2", TestName = "TwoNumbers")]
        [TestCase("1,2,3,4", TestName = "FourNumbers")]
        [TestCase("1,2,x", TestName = "ALetter")]
        [TestCase("1,,3", TestName = "AGap")]
        [TestCase("", TestName = "NothingAtAll")]
        [TestCase("1,2,1e999", TestName = "ANumberThatIsNotFinite")]
        public async Task APositionThatIsNotThreeNumbersIsAMistakeSentToNobody(string position)
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "home", Id, "--region", Region, "--position", position }, handler: handler);

            Assert.That(result.Exit, Is.Not.EqualTo(0));
            Assert.That(handler.Sent, Is.Empty);
        }

        [TestCase("--region", "not-an-id", "--position", "1,2,3", TestName = "ARegionThatIsNoId")]
        [TestCase("--position", "1,2,3", TestName = "NoRegion")]
        [TestCase("--region", Region, TestName = "NoPosition")]
        public async Task AHomeWithoutItsRegionOrPositionIsAMistakeSentToNobody(params string[] options)
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "home", Id }.Concat(options).ToArray(), handler: handler);

            Assert.That(result.Exit, Is.Not.EqualTo(0));
            Assert.That(handler.Sent, Is.Empty);
        }

        // ---- user preferences ----

        [Test]
        public async Task ThePreferencesCommandSendsOnlyWhatIsGivenAsBooleans()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"changed\":true,\"imToEmail\":false,\"listedInDirectory\":true}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "preferences", Id, "--im-to-email", "off" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Method, Is.EqualTo("PUT"));
            Assert.That(handler.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:8002/v1/users/" + Id + "/preferences"));
            using JsonDocument body = JsonDocument.Parse(handler.Sent.Single().Body);
            Assert.That(body.RootElement.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "imToEmail" }));
            Assert.That(body.RootElement.GetProperty("imToEmail").GetBoolean(), Is.False);
            Assert.That(result.Out, Does.Contain("imToEmail").And.Contain("listedInDirectory"));

            RecordingHandler both = new RecordingHandler(200, "{\"changed\":false,\"imToEmail\":true,\"listedInDirectory\":true}");
            CliResult second = await Cli.Run(Shell(), new[] { "user", "preferences", Id, "--im-to-email", "on", "--listed-in-directory", "on" }, handler: both);
            Assert.That(second.Exit, Is.EqualTo(0), second.Error);
            using JsonDocument twice = JsonDocument.Parse(both.Sent.Single().Body);
            Assert.That(twice.RootElement.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "imToEmail", "listedInDirectory" }));
            Assert.That(twice.RootElement.GetProperty("listedInDirectory").GetBoolean(), Is.True);
        }

        [Test]
        public async Task PreferencesWithNothingToChangeAreAMistakeSentToNobody()
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "preferences", Id }, handler: handler);

            Assert.That(result.Exit, Is.Not.EqualTo(0));
            Assert.That(handler.Sent, Is.Empty);
        }

        [Test]
        public async Task APreferenceThatIsNeitherOnNorOffIsAMistakeSentToNobody()
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "preferences", Id, "--im-to-email", "maybe" }, handler: handler);

            Assert.That(result.Exit, Is.Not.EqualTo(0));
            Assert.That(handler.Sent, Is.Empty);
        }

        // ---- user show ----

        [Test]
        public async Task UserShowPrintsTheHomeThePartnerAndThePreferences()
        {
            RecordingHandler handler = new RecordingHandler(200,
                "{\"id\":\"" + Id + "\",\"firstName\":\"Jane\",\"lastName\":\"Doe\",\"name\":\"Jane Doe\",\"email\":\"jane@example.org\",\"created\":\"2026-01-01T00:00:00+00:00\",\"lastLogin\":null,\"state\":\"active\"," +
                "\"home\":{\"regionId\":\"" + Region + "\",\"position\":{\"x\":128,\"y\":128,\"z\":25},\"lookAt\":{\"x\":1,\"y\":0,\"z\":0}},\"partnerId\":null,\"preferences\":{\"imToEmail\":true,\"listedInDirectory\":false}}");

            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", Id }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Out, Does.Contain("home").And.Contain(Region).And.Contain("partnerId").And.Contain("preferences").And.Contain("listedInDirectory"));
        }

        // ---- the table ----

        [Test]
        public void TheCommandsNeedUsersWriteAndAreInTheUserGroup()
        {
            foreach ((string route, string verb) in new[] { ("/v1/users/{id}/email", "email"), ("/v1/users/{id}/home", "home"), ("/v1/users/{id}/preferences", "preferences") })
            {
                CommandSpec command = CommandTable.All.Single(c => c.Route == route);

                Assert.That(command.Group, Is.EqualTo("user"), route);
                Assert.That(command.Verb, Is.EqualTo(verb), route);
                Assert.That(command.Method, Is.EqualTo("PUT"), route);
                Assert.That(command.Needs, Is.EqualTo("users:write"), route);
                Assert.That(CommandTable.NoCommand.Keys.Any(k => k.Contains(route)), Is.False, "a route with a command is not listed as one with none");
            }
        }
    }
}
