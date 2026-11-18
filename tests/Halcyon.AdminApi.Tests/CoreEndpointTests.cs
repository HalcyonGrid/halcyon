using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary><c>GET /v1/health</c> and <c>GET /v1/capabilities</c>, and the OpenAPI rules every route of the API keeps.</summary>
    [TestFixture]
    public sealed class CoreEndpointTests
    {
        private static AdminApiRouteGroup EmptyGroup(string name)
        {
            return new AdminApiRouteGroup(name, group => { });
        }

        [Test]
        public async Task HealthIsUpAndSaysNothingElse()
        {
            using ApiServerFixture api = new ApiServerFixture();

            using HttpResponseMessage response = await api.Http.GetAsync("/v1/health");

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType.MediaType, Is.EqualTo("application/json"));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("{\"status\":\"up\"}"));
        }

        [Test]
        public async Task HealthIsDownWhenTheProcessSaysSo()
        {
            bool up = true;
            using ApiServerFixture api = new ApiServerFixture(isUp: () => up);

            up = false;
            using HttpResponseMessage response = await api.Http.GetAsync("/v1/health");

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("{\"status\":\"down\"}"));
        }

        [Test]
        public async Task AHealthCheckThatThrowsIsDown()
        {
            using ApiServerFixture api = new ApiServerFixture(isUp: () => throw new InvalidOperationException("broken"));

            using HttpResponseMessage response = await api.Http.GetAsync("/v1/health");

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("{\"status\":\"down\"}"));
        }

        [Test]
        public async Task CapabilitiesListNoGroupsWhenTheProcessServesNone()
        {
            using ApiServerFixture api = new ApiServerFixture();

            using HttpResponseMessage response = await api.Http.GetAsync("/v1/capabilities");

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("{\"groups\":[]}"));
        }

        [Test]
        public async Task CapabilitiesListTheGroupsInTheOrderGiven()
        {
            using ApiServerFixture api = new ApiServerFixture(groups: new[] { EmptyGroup("console"), EmptyGroup("auth"), EmptyGroup("tokens") });

            using HttpResponseMessage response = await api.Http.GetAsync("/v1/capabilities");

            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("{\"groups\":[\"console\",\"auth\",\"tokens\"]}"));
        }

        [Test]
        public async Task HealthAndCapabilitiesNeedNoCredentialAndTakeOnlyGet()
        {
            using ApiServerFixture api = new ApiServerFixture();

            foreach (string path in new[] { "/v1/health", "/v1/capabilities" })
            {
                using (HttpResponseMessage get = await api.Http.GetAsync(path))
                    Assert.That(get.IsSuccessStatusCode, Is.True, path);

                using HttpResponseMessage post = await api.Http.PostAsync(path, new StringContent("{}"));
                Assert.That(post.StatusCode, Is.EqualTo(HttpStatusCode.MethodNotAllowed), path);
            }
        }

        /// <summary>
        /// The OpenAPI rules for every route: a name (the operation id), a typed answer, and the error shape at least for
        /// 500. Each route group the API gains is added to the server here, so its routes are held to the same rules.
        /// </summary>
        [Test]
        public async Task EveryRouteOfTheRealServerIsDescribed()
        {
            Auth.AdminLogin login = new Auth.AdminLogin(new TestAccounts().Accounts(), new AdminApiSettings());
            IEnumerable<AdminApiRouteGroup> groups = new[]
            {
                Auth.AuthRoutes.Group(login), Auth.TokenRoutes.Group(), Consoles.ConsoleRoutes.Group(new Halcyon.Framework.Console.CommandConsole("Test")),
            };
            using ApiServerFixture api = new ApiServerFixture(groups: groups);
            using JsonDocument document = await OpenApiTests.FetchDocument(api);

            List<string> operations = new List<string>();
            foreach (JsonProperty path in document.RootElement.GetProperty("paths").EnumerateObject())
            {
                Assert.That(path.Name, Does.StartWith("/v1/"), path.Name);

                foreach (JsonProperty method in path.Value.EnumerateObject())
                {
                    string where = method.Name + " " + path.Name;
                    operations.Add(where);
                    JsonElement operation = method.Value;

                    Assert.That(operation.TryGetProperty("operationId", out JsonElement id) && id.GetString().Length > 0, Is.True, where + " has no name");

                    JsonElement responses = operation.GetProperty("responses");
                    JsonProperty success = responses.EnumerateObject().FirstOrDefault(r => r.Name.StartsWith("2", StringComparison.Ordinal));
                    Assert.That(success.Value.ValueKind, Is.EqualTo(JsonValueKind.Object), where + " has no success answer");
                    // JSON, or a typed event stream (the console's lines).
                    JsonElement content = success.Value.GetProperty("content");
                    JsonElement media = content.TryGetProperty("application/json", out JsonElement json) ? json : content.GetProperty(Consoles.ConsoleRoutes.EventStream);
                    Assert.That(media.GetProperty("schema").TryGetProperty("$ref", out _), Is.True, where + " has no typed answer");

                    Assert.That(responses.TryGetProperty("500", out JsonElement error), Is.True, where + " declares no 500");
                    Assert.That(error.GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString(),
                        Is.EqualTo("#/components/schemas/ApiError"), where);
                }
            }

            Assert.That(operations, Is.SupersetOf(new[]
            {
                "get /v1/health", "get /v1/capabilities",
                "post /v1/auth/login", "post /v1/auth/logout", "get /v1/auth/whoami",
                "post /v1/tokens", "get /v1/tokens", "delete /v1/tokens/{id}", "post /v1/tokens/revoke-all",
                "post /v1/console/commands", "get /v1/console/stream",
            }));
        }
    }
}
