using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Halcyon.IntegrationTests.OperatorTooling;
using Halcyon.Security;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The access routes on the real user server (ADR 0036, brief 44 stage B): the process that serves <c>auth</c> in a grid, with the admin API on
    /// (read from the environment only, as the grid servers do) and its tokens in a Valkey container. An administrator logs in, gives another account
    /// access, and takes a scope away: the other account's token is refused at once through the shared store.
    /// </summary>
    [TestFixture]
    public class AdminApiUserServerAccessTests
    {
        private const string ValkeyImage = "valkey/valkey:9.1";
        private const string Password = "user-server-access-pw";

        private IContainer m_valkey;
        private TestGrid m_grid;
        private HttpClient m_http;

        [OneTimeSetUp]
        public async Task StartTheUserServerWithTheApiOn()
        {
            m_valkey = new ContainerBuilder(ValkeyImage)
                .WithCommand("valkey-server", "--maxmemory-policy", "noeviction", "--appendonly", "yes")
                .WithPortBinding(6379, true)
                .WithLabel("halcyon.integration-tests", "valkey")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .Build();
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await m_valkey.StartAsync(timeout.Token);

            int apiPort = ChildProcess.FreeTcpPort();
            m_grid = await TestGrid.StartUserServerOnly(new Dictionary<string, string>
            {
                ["HALCYON__ADMINAPI__ENABLED"] = "true",
                ["HALCYON__ADMINAPI__LISTEN"] = "127.0.0.1:" + apiPort,
                ["HALCYON__ADMINAPI__TOKEN_STORE"] = "resp",
                ["HALCYON__ADMINAPI__RESP_CONNECTION"] = m_valkey.Hostname + ":" + m_valkey.GetMappedPublicPort(6379),
            });
            await m_grid.UserServer.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));
            m_http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + apiPort), Timeout = TimeSpan.FromSeconds(60) };
        }

        [OneTimeTearDown]
        public async Task Stop()
        {
            m_http?.Dispose();
            m_grid?.Dispose();
            if (m_valkey != null)
                await m_valkey.DisposeAsync();
        }

        private static (string Name, UUID Id) NewAccount(string first)
        {
            string last = WebsiteAccountTests.UniqueSurname();
            UUID id = WebsiteAccountTests.RegisterLikeTheWebsite(first, last, Password, first.ToLowerInvariant() + "-" + last + "@example.org");
            return (first + " " + last, id);
        }

        private async Task<string> Login(string name)
        {
            using HttpResponseMessage login = await m_http.PostAsJsonAsync("/v1/auth/login", new { name, password = Password });
            string body = await login.Content.ReadAsStringAsync();
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK), body + "\n" + m_grid.UserServer.OutputTail());
            return JsonDocument.Parse(body).RootElement.GetProperty("token").GetString();
        }

        private async Task<(HttpStatusCode Status, JsonElement Body)> Call(HttpMethod method, string path, string token, object json = null)
        {
            using HttpRequestMessage request = new HttpRequestMessage(method, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (json != null)
                request.Content = JsonContent.Create(json);
            using HttpResponseMessage response = await m_http.SendAsync(request);
            using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return (response.StatusCode, body.RootElement.Clone());
        }

        [Test]
        public async Task TheUserServerServesTheRegionDefinitionRoutesAndAMadeRegionTokenReadsItsOwnPortThroughTheSharedStore()
        {
            // Handoff brief 11 stage 2: the regions group is served by the same hosting callback as the account and access routes.
            (string adminName, UUID admin) = NewAccount("Regions");
            AdminAccessSupport.GrantEverything(admin);
            string adminToken = await Login(adminName);

            using (HttpResponseMessage capabilities = await m_http.GetAsync("/v1/capabilities"))
                Assert.That(await capabilities.Content.ReadAsStringAsync(), Does.Contain("\"regions\""));

            int port = 30000 + new Random().Next(0, 20000);
            string name = "Usr" + Guid.NewGuid().ToString("N").Substring(0, 10);
            (HttpStatusCode status, JsonElement created) = await Call(HttpMethod.Post, "/v1/regions", adminToken,
                new { name, locationX = 900000 + port, locationY = 900001, internalPort = port, externalHost = "user-server-test.example.org", ownerId = admin.Guid });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), created.GetRawText() + m_grid.UserServer.OutputTail());
            Guid id = created.GetProperty("id").GetGuid();

            try
            {
                (status, JsonElement made) = await Call(HttpMethod.Post, "/v1/regions/" + id + "/tokens", adminToken);
                Assert.That(status, Is.EqualTo(HttpStatusCode.Created), made.GetRawText());
                string regionToken = made.GetProperty("token").GetString();

                (status, JsonElement own) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + port, regionToken);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), own.GetRawText());
                Assert.That(own.GetProperty("regions")[0].GetProperty("name").GetString(), Is.EqualTo(name));
                (status, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + (port + 1), regionToken);
                Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));

                string log = m_grid.UserServer.Output();
                Assert.That(log, Does.Contain("op region.create target " + id.ToString("D")));
                Assert.That(log, Does.Not.Contain(regionToken).And.Not.Contain(adminToken).And.Not.Contain(name));
            }
            finally
            {
                (status, _) = await Call(HttpMethod.Delete, "/v1/regions/" + id, adminToken);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            }
        }

        [Test]
        public async Task TheUserServerServesTheAccessRoutesAndARemovalRevokesTheOtherAccountsTokenAtOnce()
        {
            (string adminName, UUID admin) = NewAccount("Admin");
            AdminAccessSupport.GrantEverything(admin);
            (string otherName, UUID other) = NewAccount("Other");
            string adminToken = await Login(adminName);

            using (HttpResponseMessage capabilities = await m_http.GetAsync("/v1/capabilities"))
                Assert.That(await capabilities.Content.ReadAsStringAsync(), Does.Contain("role-templates").And.Contain("\"users\"").And.Contain("\"scopes\"").And.Contain("\"auth\""));

            (HttpStatusCode status, JsonElement applied) = await Call(HttpMethod.Post, "/v1/users/" + other + "/scopes:apply", adminToken, new { template = "observer" });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), applied.GetRawText() + m_grid.UserServer.OutputTail());
            Assert.That(applied.GetProperty("granted").EnumerateArray().Select(e => e.GetString()), Is.EquivalentTo(AdminScopes.Observer));

            string otherToken = await Login(otherName);
            (status, JsonElement shown) = await Call(HttpMethod.Get, "/v1/users/" + other + "/scopes", otherToken);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "the observer template includes access:read: " + shown.GetRawText());
            Assert.That(shown.GetProperty("scopes").EnumerateArray().Select(e => e.GetProperty("scope").GetString()), Is.EquivalentTo(AdminScopes.Observer));

            // The observer cannot write, and a refusal changes nothing.
            (status, _) = await Call(HttpMethod.Put, "/v1/users/" + other + "/scopes/" + AdminScopes.UsersWrite, otherToken);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));

            // Taking a scope away revokes the account's tokens at once, through the shared store; the administrator's own token goes on.
            (status, JsonElement removed) = await Call(HttpMethod.Delete, "/v1/users/" + other + "/scopes/" + AdminScopes.UsersRead, adminToken);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), removed.GetRawText());
            Assert.That(removed.GetProperty("revoked").GetBoolean(), Is.True);
            (status, _) = await Call(HttpMethod.Get, "/v1/auth/whoami", otherToken);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized), "the old token is refused now");
            (status, _) = await Call(HttpMethod.Get, "/v1/auth/whoami", adminToken);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));

            // The next login reads the new set.
            string again = await Login(otherName);
            (_, JsonElement whoami) = await Call(HttpMethod.Get, "/v1/auth/whoami", again);
            Assert.That(whoami.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()), Does.Not.Contain(AdminScopes.UsersRead).And.Contain(AdminScopes.RegionsRead));

            // The audit line is in the user server's log, with the token's identifier and no token.
            string log = m_grid.UserServer.Output();
            Assert.That(log, Does.Contain("op access.remove target " + other.Guid.ToString("D") + " scope users:read via - outcome removed"));
            Assert.That(log, Does.Not.Contain(adminToken));
            Assert.That(log, Does.Not.Contain(Password));
        }
    }
}
