using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Halcyon.AdminApi.Auth;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// <c>/v1/openapi.json</c>: the framework's generator describes each route's typed request and answer and its
    /// <see cref="ApiError"/> answers.
    /// </summary>
    [TestFixture]
    public sealed class OpenApiTests
    {
        public sealed record EchoRequest(string Text);

        public sealed record EchoAnswer(string Text, int Length);

        private static AdminApiRouteGroup TestGroup()
        {
            return new AdminApiRouteGroup("console", group =>
            {
                // A listener test, not an access test: the routes take no token (every group route must say what it takes).
                group.AllowWithoutToken();
                group.MapPost("/echo", (EchoRequest request) => TypedResults.Ok(new EchoAnswer(request.Text, request.Text.Length)))
                    .WithName("echo")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest);
            });
        }

        internal static async Task<JsonDocument> FetchDocument(ApiServerFixture api)
        {
            using HttpResponseMessage response = await api.Http.GetAsync(AdminApiServer.OpenApiPath);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType.MediaType, Is.EqualTo("application/json"));
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        }

        private static string SchemaRef(JsonElement content)
        {
            return content.GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString();
        }

        [Test]
        public async Task TheDocumentIsServedAtV1OpenApiJson()
        {
            using ApiServerFixture api = new ApiServerFixture();
            using JsonDocument document = await FetchDocument(api);
            JsonElement root = document.RootElement;

            Assert.That(root.GetProperty("openapi").GetString(), Does.StartWith("3."));
            Assert.That(root.GetProperty("info").GetProperty("title").GetString(), Is.EqualTo("Halcyon admin API"));
            Assert.That(root.GetProperty("info").GetProperty("version").GetString(), Is.EqualTo("v1"));
        }

        [Test]
        public async Task ARouteIsDescribedWithItsTypesAndItsErrors()
        {
            using ApiServerFixture api = new ApiServerFixture(groups: new[] { TestGroup() });
            using JsonDocument document = await FetchDocument(api);
            JsonElement root = document.RootElement;

            JsonElement post = root.GetProperty("paths").GetProperty("/v1/console/echo").GetProperty("post");
            Assert.That(post.GetProperty("operationId").GetString(), Is.EqualTo("echo"));
            Assert.That(SchemaRef(post.GetProperty("requestBody").GetProperty("content")), Is.EqualTo("#/components/schemas/EchoRequest"));

            JsonElement responses = post.GetProperty("responses");
            Assert.That(SchemaRef(responses.GetProperty("200").GetProperty("content")), Is.EqualTo("#/components/schemas/EchoAnswer"));
            Assert.That(SchemaRef(responses.GetProperty("400").GetProperty("content")), Is.EqualTo("#/components/schemas/ApiError"));
            Assert.That(SchemaRef(responses.GetProperty("500").GetProperty("content")), Is.EqualTo("#/components/schemas/ApiError"));

            JsonElement error = root.GetProperty("components").GetProperty("schemas").GetProperty("ApiError").GetProperty("properties");
            Assert.That(error.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "error", "message" }));
        }

        [Test]
        public async Task TheDocumentDoesNotDescribeItself()
        {
            using ApiServerFixture api = new ApiServerFixture(groups: new[] { TestGroup() });
            using JsonDocument document = await FetchDocument(api);

            string[] paths = document.RootElement.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToArray();
            Assert.That(paths, Does.Not.Contain(AdminApiServer.OpenApiPath));
        }
    }
}
