using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi.Tokens;
using DotNet.Testcontainers.Containers;
using NUnit.Framework;
using Testcontainers.Redis;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// The tool against a real admin API in process (the real routes of auth and tokens, accounts in memory, the real password verifier), on a free port: what a person types
    /// and what comes back, end to end. The accounts, access and region routes need a database and are run through the tool in the integration tests
    /// (<c>AdminCliTests</c> in Halcyon.IntegrationTests).
    /// </summary>
    [TestFixture]
    public class ServerFlowTests
    {
        private protected virtual ITokenStore OpenStore() => null;

        private protected ServerFixture m_server;

        [SetUp]
        public void StartServer()
        {
            m_server = new ServerFixture(OpenStore());
        }

        [TearDown]
        public void StopServer()
        {
            m_server.Dispose();
        }

        private Task<CliResult> Admin(string token, params string[] args) => Cli.Run(m_server.Shell(token), args);

        [Test]
        public async Task HealthAndCapabilitiesNeedNoToken()
        {
            CliResult health = await Admin(null, "health");
            Assert.That(health.Exit, Is.EqualTo(0), health.Error);
            Assert.That(health.Out, Does.Contain("status").And.Contain("up"));

            CliResult capabilities = await Admin(null, "capabilities", "--json");
            Assert.That(capabilities.Exit, Is.EqualTo(0));
            using JsonDocument groups = capabilities.Json();
            Assert.That(groups.RootElement.GetProperty("groups").EnumerateArray().Select(g => g.GetString()), Is.EquivalentTo(new[] { "auth", "tokens" }));
        }

        [Test]
        public async Task ALoginGivesATokenThatWhoamiShowsAndLogoutEnds()
        {
            string token = await m_server.Login();
            Assert.That(token, Has.Length.EqualTo(64));

            CliResult whoami = await Admin(token, "token", "whoami");
            Assert.That(whoami.Exit, Is.EqualTo(0), whoami.Error);
            Assert.That(whoami.Out, Does.Contain("kind").And.Contain("user").And.Contain("Grid Owner").And.Contain("tokens:admin"));
            Assert.That(whoami.Out + whoami.Error, Does.Not.Contain(token));

            CliResult logout = await Admin(token, "logout");
            Assert.That(logout.Exit, Is.EqualTo(0), logout.Error);

            CliResult again = await Admin(token, "token", "whoami");
            Assert.That(again.Exit, Is.EqualTo(3), "a revoked token is not authorised");
            Assert.That(again.Error, Does.Contain("unauthorized"));
        }

        [Test]
        public async Task AWrongPasswordIsNotAuthorisedAndSaysNothingAboutWhy()
        {
            Dictionary<string, string> shell = m_server.Shell();
            shell["BAD"] = "not the password";
            CliResult result = await Cli.Run(shell, new[] { "login", "--name", "Grid Owner", "--password-env", "BAD" });

            Assert.That(result.Exit, Is.EqualTo(3));
            Assert.That(result.Out, Is.Empty);
            Assert.That(result.Error, Does.Contain("invalid_credentials").And.Not.Contain("not the password"));

            CliResult nobody = await Cli.Run(shell, new[] { "login", "--name", "No Body", "--password-env", "BAD" });
            Assert.That(nobody.Exit, Is.EqualTo(3));
            Assert.That(nobody.Error, Is.EqualTo(result.Error), "an unknown name and a wrong password look the same");
        }

        [Test]
        public async Task ServiceTokensAreMadeListedAndRevokedWithTheirOwnScopes()
        {
            string login = await m_server.Login();
            string file = Path.Combine(Directory.CreateTempSubdirectory("hca").FullName, "service-token");
            try
            {
                CliResult created = await Admin(login, "token", "create", "--label", "website", "--scope", "users:read", "--token-out", file);
                Assert.That(created.Exit, Is.EqualTo(0), created.Error);
                Assert.That(created.Out, Is.Empty);
                string service = File.ReadAllText(file).Trim();
                Assert.That(created.Error, Does.Not.Contain(service));
                Assert.That(created.Error, Does.Contain("website").And.Contain("users:read"));

                CliResult listed = await Admin(login, "token", "list", "--json");
                using JsonDocument tokens = listed.Json();
                JsonElement mine = tokens.RootElement.GetProperty("tokens").EnumerateArray().Single(t => t.GetProperty("label").ValueKind == JsonValueKind.String && t.GetProperty("label").GetString() == "website");
                Assert.That(listed.Out, Does.Not.Contain(service));
                string id = mine.GetProperty("tokenId").GetString();

                // The token works through a token file, for what it holds, and is refused for what it does not.
                CliResult whoami = await Cli.Run(m_server.Shell(), new[] { "token", "whoami", "--token-file", file });
                Assert.That(whoami.Exit, Is.EqualTo(0), whoami.Error);
                Assert.That(whoami.Out, Does.Contain("service").And.Contain("users:read"));

                CliResult forbidden = await Cli.Run(m_server.Shell(), new[] { "token", "list", "--token-file", file });
                Assert.That(forbidden.Exit, Is.EqualTo(3), "a service token without tokens:admin may not list tokens");
                Assert.That(forbidden.Error, Does.Contain("forbidden").And.Contain("HTTP 403"));

                CliResult revoked = await Admin(login, "token", "revoke", id);
                Assert.That(revoked.Exit, Is.EqualTo(0), revoked.Error);
                Assert.That((await Cli.Run(m_server.Shell(), new[] { "token", "whoami", "--token-file", file })).Exit, Is.EqualTo(3));

                CliResult missing = await Admin(login, "token", "revoke", id);
                Assert.That(missing.Exit, Is.EqualTo(1), "a token that is not there is a plain error");
            }
            finally
            {
                Directory.Delete(Path.GetDirectoryName(file), true);
            }
        }

        [Test]
        public async Task ATokenMayNotHoldMoreThanItsMakerDoesAndRevokeAllEndsEveryTokenOfAnAccount()
        {
            string login = await m_server.Login();
            CliResult beyond = await Admin(login, "token", "create", "--label", "x", "--scope", "console:execute");
            Assert.That(beyond.Exit, Is.EqualTo(0), "the administrator holds every scope an account may hold, the console's included");

            CliResult unknown = await Admin(login, "token", "create", "--label", "x", "--scope", "region:self");
            Assert.That(unknown.Exit, Is.EqualTo(1));
            Assert.That(unknown.Error, Does.Contain("invalid_request"));

            string second = await m_server.Login();
            CliResult unconfirmed = await Admin(login, "token", "revoke-all", "--user", m_server.Accounts.Admin.ID.ToString());
            Assert.That(unconfirmed.Exit, Is.EqualTo(2), "destructive: it needs --yes without a terminal");

            CliResult all = await Admin(login, "token", "revoke-all", "--user", m_server.Accounts.Admin.ID.ToString(), "--yes");
            Assert.That(all.Exit, Is.EqualTo(0), all.Error);
            Assert.That((await Admin(login, "token", "whoami")).Exit, Is.EqualTo(3));
            Assert.That((await Admin(second, "token", "whoami")).Exit, Is.EqualTo(3));

            string fresh = await m_server.Login();
            Assert.That((await Admin(fresh, "token", "whoami")).Exit, Is.EqualTo(0), "logging in again afterwards works");
        }

        [Test]
        public async Task AGroupTheProcessDoesNotServeIsNotFound()
        {
            string login = await m_server.Login();
            CliResult result = await Admin(login, "user", "list");

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("not_found").And.Contain("HTTP 404"));
        }

        [Test]
        public async Task AnAddressNobodyListensOnIsAnErrorNotAHang()
        {
            CliResult result = await Cli.Run(new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:1" }, new[] { "health", "--timeout", "5" });

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("connection_failed").And.Contain("127.0.0.1:1"));
        }
    }

    /// <summary>The same flows with the RESP token store (Valkey in a container, on a random port): what a grid with several processes runs.</summary>
    [TestFixture]
    [Category("Integration")]
    public sealed class RespServerFlowTests : ServerFlowTests
    {
        private RedisContainer m_valkey;
        private RespTokenStore m_store;

        [OneTimeSetUp]
        public async Task StartValkey()
        {
            m_valkey = new RedisBuilder("valkey/valkey:9.1").WithLabel("halcyon.integration-tests", "resp").Build();
            await m_valkey.StartAsync();
        }

        [OneTimeTearDown]
        public async Task StopValkey()
        {
            await m_valkey.DisposeAsync();
        }

        private protected override ITokenStore OpenStore()
        {
            m_store = RespTokenStore.Connect(m_valkey.Hostname + ":" + m_valkey.GetMappedPublicPort(6379) + ",connectTimeout=3000,syncTimeout=3000,asyncTimeout=3000");
            return m_store;
        }
    }
}
