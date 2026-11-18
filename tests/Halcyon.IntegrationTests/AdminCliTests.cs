using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.Admin;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Tokens;
using Halcyon.Data;
using Halcyon.Data.Inventory.MySQL;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.IntegrationTests.OperatorTooling;
using Halcyon.Security;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// <c>halcyon-admin</c> (handoff brief 12 stage 1) against the user server's real route groups over a real core database (MySQL in a container) and an in-process
    /// listener with the memory token store: what an operator types to log in, create and manage accounts, give and take access, define regions and make a region token,
    /// and what comes back, including the honest revocation outcome. The administrator is made the way the first one is (the administrator template applied from the server),
    /// since nothing in the API makes the first.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class AdminCliTests
    {
        private const string Password = "a long enough password";

        private sealed class TestUsers : UserProfileManager
        {
            public TestUsers(MySQLUserData users) : base(null)
            {
                AddPlugin(users);
                Passwords = new PasswordVerifier(new Argon2idHasher(new Argon2Settings { MemoryKib = 256, Iterations = 1, Parallelism = 1, MaxConcurrent = 8, AllowLegacyHashes = true }));
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        private MemoryTokenStore m_store;
        private AdminApiServer m_server;
        private TokenStorePrincipalInvalidator m_invalidator;
        private string m_adminFirst, m_adminLast;
        private Guid m_adminId;
        private string m_url;

        [OneTimeSetUp]
        public void StartTheApi()
        {
            MySQLUserData data = new MySQLUserData();
            data.Initialize(HalcyonDatabase.CoreConnectionString);
            TestUsers users = new TestUsers(data);
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(new InventoryProviders(new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString)));
            m_store = new MemoryTokenStore();

            AdminAccounts accounts = AdminAccounts.From(users, null, AdminApiHosting.GrantsFrom(HalcyonDatabase.CoreConnectionString));
            AdminApiSettings settings = new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" };
            AdminLogin login = new AdminLogin(accounts, settings) { FailureFloor = TimeSpan.Zero };
            List<AdminApiRouteGroup> groups = new List<AdminApiRouteGroup> { AuthRoutes.Group(login), TokenRoutes.Group() };
            groups.AddRange(AdminApiHosting.AccessGroups(accounts, HalcyonDatabase.CoreConnectionString, users));
            m_server = new AdminApiServer(settings, groups, null, m_store);
            m_server.Start();
            m_url = m_server.Addresses.First();

            m_invalidator = new TokenStorePrincipalInvalidator(m_store);
            PrincipalInvalidation.Current = m_invalidator;

            // The first administrator: an account that exists (the website's, or the console's) and the administrator template applied to it from the server.
            m_adminFirst = "Adm";
            m_adminLast = WebsiteAccountTests.UniqueSurname();
            UUID id = WebsiteAccountTests.RegisterLikeTheWebsite(m_adminFirst, m_adminLast, Password, "admin@example.org");
            m_adminId = id.Guid;
            AdminAccessSupport.Open().Grant(m_adminId, AdminScopes.Administrator, MySQLAdminAccess.NobodyGranted, AdminScopes.AdministratorName);
        }

        [OneTimeTearDown]
        public void StopTheApi()
        {
            PrincipalInvalidation.Current = null;
            m_invalidator?.Dispose();
            m_server?.Dispose();
            m_store?.Dispose();
        }

        private Dictionary<string, string> Shell(string token = null)
        {
            Dictionary<string, string> variables = new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = m_url, ["PW"] = Password };
            if (token != null)
                variables["HALCYON_ADMIN_TOKEN"] = token;
            return variables;
        }

        private static async Task<(int Exit, string Out, string Error)> Run(Dictionary<string, string> shell, params string[] args)
        {
            StringWriter output = new StringWriter(), error = new StringWriter();
            int exit = await AdminCli.RunAsync(args, new CliEnvironment
            {
                Out = output,
                Error = error,
                In = new StringReader(string.Empty),
                GetVariable = name => shell.TryGetValue(name, out string value) ? value : null,
            });
            return (exit, output.ToString(), error.ToString());
        }

        private async Task<string> Login(string first, string last)
        {
            (int exit, string text, string error) = await Run(Shell(), "login", "--name", first + " " + last, "--password-env", "PW");
            Assert.That(exit, Is.EqualTo(0), error);
            return text.Trim();
        }

        private static JsonDocument Parse((int Exit, string Out, string Error) result)
        {
            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            return JsonDocument.Parse(result.Out);
        }

        [Test]
        public async Task AnOperatorLogsInManagesAnAccountAndItsAccessAndTheTokensEndWhenAccessDoes()
        {
            string admin = await Login(m_adminFirst, m_adminLast);
            string last = "Cli" + Guid.NewGuid().ToString("N").Substring(0, 10);

            // Create the account (the password from a variable), find it, show it.
            (int Exit, string Out, string Error) created = await Run(Shell(admin), "user", "create", "--first", "Jane", "--last", last, "--email", "jane@example.org", "--password-env", "PW", "--json");
            string id;
            using (JsonDocument account = Parse(created))
            {
                id = account.RootElement.GetProperty("id").GetString();
                Assert.That(account.RootElement.GetProperty("state").GetString(), Is.EqualTo("active"));
            }
            Assert.That(created.Out + created.Error, Does.Not.Contain(Password));

            (int Exit, string Out, string Error) listed = await Run(Shell(admin), "user", "list", "--name", "Jane " + last);
            Assert.That(listed.Exit, Is.EqualTo(0), listed.Error);
            Assert.That(listed.Out, Does.Contain(id).And.Contain("Jane " + last).And.Contain("active"));

            Assert.That((await Run(Shell(admin), "user", "show", id)).Out, Does.Contain("jane@example.org"));
            Assert.That((await Run(Shell(admin), "user", "create", "--first", "Jane", "--last", last, "--password-env", "PW")).Error, Does.Contain("name_taken"));

            // An account with no grant cannot log in; applying observer gives it exactly that.
            (int Exit, string Out, string Error) refused = await Run(Shell(), "login", "--name", "Jane " + last, "--password-env", "PW");
            Assert.That(refused.Exit, Is.EqualTo(3));

            (int Exit, string Out, string Error) applied = await Run(Shell(admin), "access", "apply", id, "--template", "observer", "--json");
            using (JsonDocument result = Parse(applied))
                Assert.That(result.RootElement.GetProperty("granted").EnumerateArray().Select(s => s.GetString()), Does.Contain("auth:login").And.Contain("users:read"));

            (int Exit, string Out, string Error) shown = await Run(Shell(admin), "access", "show", id);
            Assert.That(shown.Out, Does.Contain("auth:login").And.Contain("observer"));
            (int Exit, string Out, string Error) holders = await Run(Shell(admin), "access", "holders", "users:read", "--json");
            using (JsonDocument parsed = Parse(holders))
                Assert.That(parsed.RootElement.GetProperty("holders").EnumerateArray().Select(h => h.GetProperty("userId").GetString()), Does.Contain(id));

            string jane = await Login("Jane", last);
            Assert.That((await Run(Shell(jane), "user", "list")).Exit, Is.EqualTo(0), "observer reads accounts");
            (int Exit, string Out, string Error) forbidden = await Run(Shell(jane), "user", "block", id);
            Assert.That(forbidden.Exit, Is.EqualTo(3), "and does not write them");
            Assert.That(forbidden.Error, Does.Contain("forbidden"));

            // Removing a scope revokes the account's tokens, and the answer says what happened.
            (int Exit, string Out, string Error) removed = await Run(Shell(admin), "access", "remove", id, "users:read");
            Assert.That(removed.Exit, Is.EqualTo(0), removed.Error);
            Assert.That(removed.Out, Does.Contain("revocation").And.Contain("applied"));
            Assert.That((await Run(Shell(jane), "token", "whoami")).Exit, Is.EqualTo(3), "Jane's token is revoked");

            // A password change ends tokens too; a block then an unblock; a soft delete needs --yes.
            string again = await Login("Jane", last);
            (int Exit, string Out, string Error) passwd = await Run(Shell(admin), "user", "passwd", id, "--password-env", "PW");
            Assert.That(passwd.Exit, Is.EqualTo(0), passwd.Error);
            Assert.That(passwd.Out, Does.Contain("applied"));
            Assert.That((await Run(Shell(again), "token", "whoami")).Exit, Is.EqualTo(3));

            (int Exit, string Out, string Error) blocked = await Run(Shell(admin), "user", "block", id);
            Assert.That(blocked.Exit, Is.EqualTo(0), blocked.Error);
            Assert.That(blocked.Out, Does.Contain("blocked"));
            Assert.That((await Run(Shell(), "login", "--name", "Jane " + last, "--password-env", "PW")).Exit, Is.EqualTo(3));
            Assert.That((await Run(Shell(admin), "user", "unblock", id)).Exit, Is.EqualTo(0));

            Assert.That((await Run(Shell(admin), "user", "delete", id)).Exit, Is.EqualTo(2), "no terminal and no --yes");
            (int Exit, string Out, string Error) deleted = await Run(Shell(admin), "user", "delete", id, "--yes");
            Assert.That(deleted.Exit, Is.EqualTo(0), deleted.Error);
            Assert.That((await Run(Shell(admin), "user", "show", id, "--json")).Out, Does.Contain("blocked"));
        }

        [Test]
        public async Task NoRequestGrantsMoreThanTheCallerHoldsAndTheServersRefusalIsExitCode3()
        {
            string admin = await Login(m_adminFirst, m_adminLast);
            // A service token that may grant but holds nothing of the template it tries to apply.
            string file = Path.Combine(Directory.CreateTempSubdirectory("hca").FullName, "t");
            try
            {
                (int Exit, string Out, string Error) made = await Run(Shell(admin), "token", "create", "--label", "writer", "--scope", "access:write", "--token-out", file);
                Assert.That(made.Exit, Is.EqualTo(0), made.Error);
                string target = Guid.NewGuid().ToString();
                (int Exit, string Out, string Error) result = await Run(Shell(), "access", "apply", target, "--template", "administrator", "--token-file", file);

                Assert.That(result.Exit, Is.EqualTo(3), result.Error);
                Assert.That(result.Error, Does.Contain("forbidden"));
            }
            finally
            {
                Directory.Delete(Path.GetDirectoryName(file), true);
            }
        }

        [Test]
        public async Task RoleTemplatesAreMadeShownAndDeleted()
        {
            string admin = await Login(m_adminFirst, m_adminLast);
            string name = "cli-" + Guid.NewGuid().ToString("N").Substring(0, 8);

            (int Exit, string Out, string Error) put = await Run(Shell(admin), "role-template", "put", name, "--description", "Reads regions", "--scope", "regions:read,users:read");
            Assert.That(put.Exit, Is.EqualTo(0), put.Error);
            Assert.That(put.Out, Does.Contain("regions:read, users:read"));

            Assert.That((await Run(Shell(admin), "role-template", "show", name)).Out, Does.Contain("Reads regions"));
            Assert.That((await Run(Shell(admin), "role-template", "list", "--limit", "200")).Out, Does.Contain("administrator").And.Contain("observer").And.Contain(name));
            Assert.That((await Run(Shell(admin), "role-template", "delete", name)).Exit, Is.EqualTo(2));
            Assert.That((await Run(Shell(admin), "role-template", "delete", name, "--yes")).Exit, Is.EqualTo(0));
            Assert.That((await Run(Shell(admin), "role-template", "show", name)).Exit, Is.EqualTo(1));
            Assert.That((await Run(Shell(admin), "role-template", "put", "administrator", "--description", "x", "--scope", "users:read")).Error, Does.Contain("invalid_template_name"));
        }

        [Test]
        public async Task ARegionDefinitionIsMadeReadByItsPortGivenATokenAndDeleted()
        {
            string admin = await Login(m_adminFirst, m_adminLast);
            string name = "Cli " + Guid.NewGuid().ToString("N").Substring(0, 10);
            int x = 3000 + Random.Shared.Next(0, 5000), y = 3000 + Random.Shared.Next(0, 5000), port = 20000 + Random.Shared.Next(0, 20000);
            string create = "region";

            (int Exit, string Out, string Error) created = await Run(Shell(admin), create, "create", "--name", name, "--location-x", x.ToString(), "--location-y", y.ToString(),
                "--internal-port", port.ToString(), "--external-host", "cli.example.org", "--owner-id", m_adminId.ToString(), "--json");
            string id;
            using (JsonDocument definition = Parse(created))
            {
                id = definition.RootElement.GetProperty("id").GetString();
                Assert.That(definition.RootElement.GetProperty("httpPort").GetInt32(), Is.EqualTo(port), "the HTTP port defaults to the UDP port");
            }

            try
            {
                Assert.That((await Run(Shell(admin), "region", "list", "--name", name)).Out, Does.Contain(id));
                Assert.That((await Run(Shell(admin), "region", "show", id)).Out, Does.Contain(name).And.Contain("cli.example.org"));
                Assert.That((await Run(Shell(admin), "region", "create", "--name", name, "--location-x", "1", "--location-y", "2", "--internal-port", "9", "--external-host", "h", "--owner-id", m_adminId.ToString())).Error, Does.Contain("name_taken"));

                (int Exit, string Out, string Error) updated = await Run(Shell(admin), "region", "update", id, "--enabled", "false", "--object-capacity", "5000");
                Assert.That(updated.Exit, Is.EqualTo(0), updated.Error);
                Assert.That(updated.Out, Does.Contain("enabled").And.Contain("false"));

                (int Exit, string Out, string Error) byPort = await Run(Shell(admin), "region", "by-port", port.ToString());
                Assert.That(byPort.Exit, Is.EqualTo(0), byPort.Error);
                Assert.That(byPort.Out, Does.Contain(id));

                // Enable it again, make the region process's token, and read the toolkit's XML with that token alone.
                Assert.That((await Run(Shell(admin), "region", "update", id, "--enabled", "true")).Exit, Is.EqualTo(0));
                string file = Path.Combine(Directory.CreateTempSubdirectory("hca").FullName, "region.token");
                try
                {
                    (int Exit, string Out, string Error) token = await Run(Shell(admin), "region", "token", id, "--expires-in-days", "30", "--token-out", file);
                    Assert.That(token.Exit, Is.EqualTo(0), token.Error);
                    Assert.That(token.Error, Does.Contain("region:self"));

                    (int Exit, string Out, string Error) xml = await Run(Shell(), "region", "by-port", port.ToString(), "--xml", "--token-file", file);
                    Assert.That(xml.Exit, Is.EqualTo(0), xml.Error);
                    Assert.That(xml.Out, Does.StartWith("<Regions>").And.Contain("sim_name=\"" + name + "\""));

                    (int Exit, string Out, string Error) otherRoute = await Run(Shell(), "region", "list", "--token-file", file);
                    Assert.That(otherRoute.Exit, Is.EqualTo(3), "a region token reads its own port and nothing else");
                }
                finally
                {
                    Directory.Delete(Path.GetDirectoryName(file), true);
                }
            }
            finally
            {
                (int Exit, string Out, string Error) deleted = await Run(Shell(admin), "region", "delete", id, "--yes");
                Assert.That(deleted.Exit, Is.EqualTo(0), deleted.Error);
            }

            Assert.That((await Run(Shell(admin), "region", "show", id)).Exit, Is.EqualTo(1));
        }
    }
}
