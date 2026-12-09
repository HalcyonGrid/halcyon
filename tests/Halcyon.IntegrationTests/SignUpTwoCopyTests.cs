using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>What both fixtures need to call the account service of a real user server and to read what it made.</summary>
    internal static class SignUpSupport
    {
        public const string Token = "signup-integration-account-service-token-0123456789";

        public static Dictionary<string, string> Environment(string resp = null)
        {
            Dictionary<string, string> environment = new Dictionary<string, string>
            {
                ["HALCYON__ACCOUNTSERVICE__TOKEN"] = Token,
                ["HALCYON__SIGNUP__MODES"] = "open",
                ["HALCYON__SIGNUP__POSTS_PER_ADDRESS_HOUR"] = "5",
                ["HALCYON__SIGNUP__ACCOUNTS_PER_ADDRESS_DAY"] = "2",
                ["HALCYON__SIGNUP__ACCOUNTS_PER_HOUR"] = "4",
            };
            if (resp != null)
                environment["HALCYON__SHAREDSTORE__CONNECTION"] = resp;
            return environment;
        }

        public static async Task<(int Status, JsonElement Body)> Create(int port, string address, string first, string last, string password)
        {
            using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + port + "/account-service/v1/signup/create")
            {
                Content = new StringContent(JsonSerializer.Serialize(new { address, first, last, password }), Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            using HttpResponseMessage response = await http.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            return ((int)response.StatusCode, text.Length > 0 && text[0] == '{' ? JsonDocument.Parse(text).RootElement.Clone() : default);
        }

        public static string Outcome(JsonElement body)
        {
            return body.ValueKind == JsonValueKind.Object && body.TryGetProperty("outcome", out JsonElement outcome) ? outcome.GetString() : "(no outcome: " + body + ")";
        }

        public static string Unique()
        {
            return Guid.NewGuid().ToString("N").Substring(0, 12);
        }

        public static List<Dictionary<string, string>> Rows(string sql, params (string Name, object Value)[] parameters)
        {
            using MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString);
            connection.Open();
            using MySqlCommand command = new MySqlCommand(sql, connection);
            foreach ((string name, object value) in parameters)
                command.Parameters.AddWithValue(name, value);
            using MySqlDataReader reader = command.ExecuteReader();
            List<Dictionary<string, string>> rows = new List<Dictionary<string, string>>();
            while (reader.Read())
            {
                Dictionary<string, string> row = new Dictionary<string, string>();
                for (int i = 0; i < reader.FieldCount; i++)
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i));
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>The account sign-up made: its row, its inventory folders and its appearance.</summary>
        public static (string Id, string Email, int Folders, int Appearances) Account(string first, string last)
        {
            Dictionary<string, string> user = Rows("SELECT UUID, email FROM users WHERE username = @first AND lastname = @last", ("@first", first), ("@last", last)).Single();
            string id = user["UUID"];
            int folders = int.Parse(Rows("SELECT COUNT(*) AS n FROM inventoryfolders WHERE agentID = @id", ("@id", id)).Single()["n"]);
            int appearances = Rows("SELECT owner FROM avatarappearance WHERE owner = @id", ("@id", id)).Count;
            return (id, user["email"], folders, appearances);
        }
    }

    /// <summary>
    /// Sign-up through two copies of the user server over one MySQL and one shared store (ADR 0051 decisions 7 and 17, brief 123 item C1 stage 2): the throttles are counted in the store, so the limit of an address and the limit of the whole
    /// grid hold however the calls are spread across the copies; an account made through either copy is a whole account, with its inventory and its outfit, the look of one made by an operator.
    /// </summary>
    [TestFixture]
    public class SignUpTwoCopyTests
    {
        private const string ValkeyImage = "valkey/valkey:9.1";
        private const string Password = "a-good-sign-up-password";

        private IContainer m_valkey;
        private TestGrid m_grid;
        private int m_portA;
        private int m_portB;

        [OneTimeSetUp]
        public async Task StartEverything()
        {
            m_valkey = new ContainerBuilder(ValkeyImage)
                .WithCommand("valkey-server", "--maxmemory-policy", "noeviction", "--appendonly", "yes")
                .WithPortBinding(6379, true)
                .WithLabel("halcyon.integration-tests", "valkey")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .Build();
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await m_valkey.StartAsync(timeout.Token);

            string resp = m_valkey.Hostname + ":" + m_valkey.GetMappedPublicPort(6379);
            m_grid = await TestGrid.Start(userServerEnvironment: SignUpSupport.Environment(resp));
            m_portA = m_grid.Endpoints.UserServerPort;
            m_portB = (await m_grid.StartSecondUserServer(environment: SignUpSupport.Environment(resp))).Port;
        }

        [OneTimeTearDown]
        public async Task StopEverything()
        {
            m_grid?.Dispose();
            if (m_valkey != null)
                await m_valkey.DisposeAsync();
        }

        private async Task<string> SignUp(int port, string address, string first, string password = Password)
        {
            (_, JsonElement body) = await SignUpSupport.Create(port, address, first, "Copy" + SignUpSupport.Unique().Substring(0, 6), password);
            return SignUpSupport.Outcome(body);
        }

        [Test]
        public async Task AnAccountMadeThroughEitherCopyIsAWholeAccountWithItsInventoryAndOutfitAndNoEmail()
        {
            string first = "Wh" + SignUpSupport.Unique();
            string address = "198.51.100." + new Random().Next(100, 200);

            (int status, JsonElement body) = await SignUpSupport.Create(m_portB, address, first, "Resident", Password);

            Assert.That(status, Is.EqualTo(200), body.ToString());
            Assert.That(SignUpSupport.Outcome(body), Is.EqualTo("created"), m_grid.UserServer.OutputTail());
            (string id, string email, int folders, int appearances) = SignUpSupport.Account(first, "Resident");
            Assert.That(folders, Is.GreaterThanOrEqualTo(Halcyon.Data.InventorySkeleton.Create(LibreMetaverse.UUID.Zero).Count), "the starting inventory");
            Assert.That(appearances, Is.EqualTo(1), "the default outfit");
            Assert.That(email ?? "", Is.Empty, "sign-up sets no email address");
            Assert.That(id, Is.Not.Empty);
        }

        [Test]
        public async Task TheLimitsOfAnAddressAndOfTheWholeGridHoldAcrossTheTwoCopies()
        {
            string tag = SignUpSupport.Unique().Substring(0, 8);

            // Posts: five an hour from one address, counted together by the two copies, whatever the outcome. The password is bad, so no account is made.
            string postAddress = "203.0.113.10";
            for (int i = 0; i < 5; i++)
                Assert.That(await SignUp(i % 2 == 0 ? m_portA : m_portB, postAddress, "Pa" + tag + i, "short"), Is.EqualTo("bad_password"), "post " + i);
            Assert.That(await SignUp(m_portA, postAddress, "Pa" + tag + "x"), Is.EqualTo("busy"), "the sixth, at the first copy");
            Assert.That(await SignUp(m_portB, postAddress, "Pa" + tag + "y"), Is.EqualTo("busy"), "and at the second");

            // Accounts: two a day from one address, one made at each copy; the third is refused at either.
            string accountAddress = "203.0.113.20";
            Assert.That(await SignUp(m_portA, accountAddress, "Ac" + tag + "a"), Is.EqualTo("created"));
            Assert.That(await SignUp(m_portB, accountAddress, "Ac" + tag + "b"), Is.EqualTo("created"));
            Assert.That(await SignUp(m_portA, accountAddress, "Ac" + tag + "c"), Is.EqualTo("busy"));
            Assert.That(await SignUp(m_portB, accountAddress, "Ac" + tag + "d"), Is.EqualTo("busy"));

            // The whole grid: four an hour. Two are made already (the account test above may have made one more, which only makes this refuse sooner).
            string[] outcomes =
            {
                await SignUp(m_portA, "203.0.113.31", "Gr" + tag + "a"),
                await SignUp(m_portB, "203.0.113.32", "Gr" + tag + "b"),
                await SignUp(m_portA, "203.0.113.33", "Gr" + tag + "c"),
                await SignUp(m_portB, "203.0.113.34", "Gr" + tag + "d"),
            };
            Assert.That(outcomes, Does.Contain("busy"), "the grid-wide limit of 4 an hour was passed by the accounts made above and these");
            Assert.That(await SignUp(m_portA, "203.0.113.35", "Gr" + tag + "e"), Is.EqualTo("busy"));
            Assert.That(await SignUp(m_portB, "203.0.113.36", "Gr" + tag + "f"), Is.EqualTo("busy"));
        }
    }

    /// <summary>With no shared store the user server counts in its own memory and holds the same limits (one copy of the user server, today's rule for a grid with no store).</summary>
    [TestFixture]
    public class SignUpNoStoreTests
    {
        private TestGrid m_grid;

        [OneTimeSetUp]
        public async Task Start()
        {
            m_grid = await TestGrid.StartUserServerOnly(SignUpSupport.Environment());
        }

        [OneTimeTearDown]
        public void Stop()
        {
            m_grid?.Dispose();
        }

        [Test]
        public async Task OneCopyHoldsTheLimitsInItsOwnMemory()
        {
            string tag = SignUpSupport.Unique().Substring(0, 8);
            int port = m_grid.Endpoints.UserServerPort;

            (_, JsonElement first) = await SignUpSupport.Create(port, "203.0.113.50", "Ms" + tag + "a", "Mem", "a-good-sign-up-password");
            (_, JsonElement second) = await SignUpSupport.Create(port, "203.0.113.50", "Ms" + tag + "b", "Mem", "a-good-sign-up-password");
            (_, JsonElement third) = await SignUpSupport.Create(port, "203.0.113.50", "Ms" + tag + "c", "Mem", "a-good-sign-up-password");

            Assert.That(SignUpSupport.Outcome(first), Is.EqualTo("created"), m_grid.UserServer.OutputTail());
            Assert.That(SignUpSupport.Outcome(second), Is.EqualTo("created"));
            Assert.That(SignUpSupport.Outcome(third), Is.EqualTo("busy"), "two accounts a day from one address");

            for (int i = 0; i < 2; i++)
                Assert.That(SignUpSupport.Outcome((await SignUpSupport.Create(port, "203.0.113." + (60 + i), "Mg" + tag + i, "Mem", "a-good-sign-up-password")).Body), Is.AnyOf("created", "busy"));
            Assert.That(SignUpSupport.Outcome((await SignUpSupport.Create(port, "203.0.113.70", "Mg" + tag + "z", "Mem", "a-good-sign-up-password")).Body), Is.EqualTo("busy"), "four an hour on the whole grid");
        }
    }
}
