using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi.Consoles;
using Halcyon.Framework.Console;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary><c>[AdminApi] console_passthrough</c> (ADR 0037 decision 14, brief 43 stage 1 item 2): off, the console routes do not exist and are not described; the local console is untouched.</summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class ConsolePassthroughSettingTests
    {
        private static async Task<JsonElement> Get(AuthFixture auth, string path, string token = null)
        {
            using HttpResponseMessage response = await auth.Send(HttpMethod.Get, path, token);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
        }

        [Test]
        public async Task OnTheConsoleRoutesAreServedAndDescribed()
        {
            CommandConsole console = new CommandConsole("Test");
            using AuthFixture auth = new AuthFixture(moreGroups: new[] { ConsoleRoutes.Group(console) });
            string token = await auth.TokenFor("Grid Owner");

            Assert.That((await Get(auth, "/v1/capabilities")).GetProperty("groups").EnumerateArray().Select(g => g.GetString()), Does.Contain("console"));
            Assert.That((await Get(auth, "/v1/openapi.json")).GetProperty("paths").EnumerateObject().Select(p => p.Name), Does.Contain("/v1/console/commands"));
            using HttpResponseMessage stream = await auth.Send(HttpMethod.Post, "/v1/console/commands", token, new { command = "help" });
            Assert.That(stream.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task OffNeitherRouteExistsNothingNamesThemAndTheLocalConsoleStillRuns()
        {
            CommandConsole console = new CommandConsole("Test");
            int ran = 0;
            console.Commands.AddCommand("test", false, "ping", "ping", "Pings", (module, args) => ran++);
            using AuthFixture auth = new AuthFixture(settings => settings.ConsolePassthrough = false, moreGroups: new[] { ConsoleRoutes.Group(console) });
            string token = await auth.TokenFor("Grid Owner");

            using HttpResponseMessage commands = await auth.Send(HttpMethod.Post, "/v1/console/commands", token, new { command = "ping" });
            using HttpResponseMessage stream = await auth.Send(HttpMethod.Get, "/v1/console/stream", token);
            Assert.That(commands.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(stream.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(ran, Is.EqualTo(0), "the command was not run");

            Assert.That((await Get(auth, "/v1/capabilities")).GetProperty("groups").EnumerateArray().Select(g => g.GetString()), Does.Not.Contain("console"));
            Assert.That((await Get(auth, "/v1/openapi.json")).GetProperty("paths").EnumerateObject().Select(p => p.Name), Has.None.StartsWith("/v1/console"));
            Assert.That(auth.Api.Server.RouteGroups, Does.Not.Contain("console"));

            // The local console is not touched: the terminal still runs its commands.
            Assert.That(console.RunCommand("ping"), Is.True);
            Assert.That(ran, Is.EqualTo(1));
        }

        [Test]
        public void TheSettingIsReadFromTheEnvironmentName()
        {
            AdminApiSettings settings = AdminApiSettings.FromConfig(new Halcyon.Configuration.ConfigSource());
            Assert.That(settings.ConsolePassthrough, Is.True, "true as built");
        }
    }
}
