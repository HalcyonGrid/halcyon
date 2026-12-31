using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Operations;
using Halcyon.AdminApi.Tokens;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.IntegrationTests.OperatorTooling;
using Halcyon.Security;
using Halcyon.ServiceHost.Tests.Contract;
using Halcyon.SharedStore;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The password check of a website's account jobs (<c>POST /v1/users/credentials:check</c>, ADR 0052 point 4) over the real core database, the real second-factor tables, a real Valkey for the login's counters and the API in
    /// process: the three results, one refusal for every reason, the counters shared with a viewer login (and with a second copy of the user server on the same Valkey), the second factor with its recovery codes and its lock,
    /// an account that may log in to the API (answered, given nothing), what a check does not write, and what it costs in time.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class AdminApiCredentialsCheckTests
    {
        private const string ValkeyImage = "valkey/valkey:9.2";
        private const string Password = "a long enough password";
        private static readonly byte[] TwoFactorKey = Enumerable.Range(3, 32).Select(i => (byte)i).ToArray();
        private static int s_addresses = 20;

        private sealed class TestUsers : UserProfileManager
        {
            public TestUsers(MySQLUserData users, Argon2Settings argon) : base(null)
            {
                AddPlugin(users);
                Passwords = new PasswordVerifier(new Argon2idHasher(argon));
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        /// <summary>One copy of the user server's login: the real users layer, the throttle on the shared counters.</summary>
        private sealed class CopyLogin : LoginService
        {
            public int Level;

            public CopyLogin(UserProfileManager users) : base(users, null, null, null, null) { }

            protected override int MinLoginLevel { get { return Level; } }
            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }
        }

        private sealed class WatchedIdempotency : IIdempotencyStore
        {
            private readonly MemoryIdempotencyStore m_inner = new MemoryIdempotencyStore();
            public int Calls;

            public Task<IdempotencyRecord> TryReserveAsync(string key, string bodyHash) { Interlocked.Increment(ref Calls); return m_inner.TryReserveAsync(key, bodyHash); }
            public Task CompleteAsync(string key, string bodyHash, int status, string body, string location) { Interlocked.Increment(ref Calls); return m_inner.CompleteAsync(key, bodyHash, status, body, location); }
            public Task ReleaseAsync(string key) { Interlocked.Increment(ref Calls); return m_inner.ReleaseAsync(key); }
            public void Dispose() { m_inner.Dispose(); }
        }

        private IContainer m_valkey;
        private SharedStoreConnection m_sharedA, m_sharedB;
        private IThrottleCounters m_countersA;
        private MySQLUserData m_data;
        private TestUsers m_users;
        private CopyLogin m_login, m_otherCopy;
        private AccountTwoFactor m_factor;
        private CredentialCheck m_check;
        private CredentialsControl m_control;
        private LogCapture m_log;
        private MemoryTokenStore m_store;
        private WatchedIdempotency m_idempotency;
        private AdminApiServer m_server;
        private HttpClient m_http;
        private MySQLAdminAccess m_access;
        private string m_token;
        private bool m_checkOn = true;
        private AdminApiSettings m_api;

        private static Argon2Settings Cheap()
        {
            return new Argon2Settings { MemoryKib = 8192, Iterations = 2, Parallelism = 1, MaxConcurrent = 8, AllowLegacyHashes = true };
        }

        private static LoginThrottle ViewerThrottle(IThrottleCounters counters, int perNameAndAddress = 5)
        {
            return new LoginThrottle(counters, new ThrottleLimits(perNameAndAddress, 1000, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer");
        }

        [OneTimeSetUp]
        public async Task StartTheApi()
        {
            m_valkey = new ContainerBuilder(ValkeyImage)
                .WithCommand("valkey-server", "--maxmemory-policy", "noeviction")
                .WithPortBinding(6379, true)
                .WithLabel("halcyon.integration-tests", "valkey")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .Build();
            using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5)))
                await m_valkey.StartAsync(timeout.Token);
            SharedStoreSettings settings = new SharedStoreSettings { Connection = m_valkey.Hostname + ":" + m_valkey.GetMappedPublicPort(6379) + ",connectTimeout=3000,syncTimeout=3000,abortConnect=false" };
            m_sharedA = SharedStoreConnection.Open(settings, RespTokenStore.RequiredFeatures, "check-copy-a");
            m_sharedB = SharedStoreConnection.Open(settings, RespTokenStore.RequiredFeatures, "check-copy-b");
            IThrottleCounters countersA = m_countersA = new TokenStoreThrottleCounters(new RespTokenStore(m_sharedA));
            IThrottleCounters countersB = new TokenStoreThrottleCounters(new RespTokenStore(m_sharedB));

            m_log = new LogCapture();
            m_data = new MySQLUserData();
            m_data.Initialize(HalcyonDatabase.CoreConnectionString);
            m_users = new TestUsers(m_data, Cheap());
            m_login = new CopyLogin(m_users) { Throttle = ViewerThrottle(countersA), Gate = new LoginGate(8) };
            m_otherCopy = new CopyLogin(m_users) { Throttle = ViewerThrottle(countersB), Gate = new LoginGate(8) };
            m_factor = new AccountTwoFactor(new AccountTwoFactorStore(HalcyonDatabase.CoreConnectionString), new TwoFactorKeys(TwoFactorKey), countersA, 30, TimeProvider.System);
            m_login.TwoFactor = m_factor;
            m_otherCopy.TwoFactor = new AccountTwoFactor(new AccountTwoFactorStore(HalcyonDatabase.CoreConnectionString), new TwoFactorKeys(TwoFactorKey), countersB, 30, TimeProvider.System);
            m_check = new CredentialCheck(m_login, m_users);
            m_control = new CredentialsControl
            {
                Enabled = () => m_checkOn && m_check.Enabled,
                Check = m_check.Check,
            };

            m_access = AdminAccessSupport.Open();
            m_store = new MemoryTokenStore();
            m_idempotency = new WatchedIdempotency();
            AdminAccounts accounts = AdminAccounts.From(m_users, null, AdminApiHosting.GrantsFrom(HalcyonDatabase.CoreConnectionString));
            AdminApiSettings api = m_api = new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0", RateLimitAuthenticatePerMinute = 100000 };
            List<AdminApiRouteGroup> groups = new List<AdminApiRouteGroup> { AuthRoutes.Group(new AdminLogin(accounts, api) { FailureFloor = TimeSpan.Zero }), TokenRoutes.Group() };
            groups.AddRange(AdminApiHosting.AccessGroups(accounts, HalcyonDatabase.CoreConnectionString, m_users, credentials: m_control));
            m_server = new AdminApiServer(api, groups, null, m_store, idempotencyStore: m_idempotency);
            m_server.Start();
            m_http = new HttpClient { BaseAddress = new Uri(m_server.Addresses.First()), Timeout = TimeSpan.FromSeconds(60) };

            m_token = (await Issue(Guid.NewGuid(), new[] { Scopes.UsersAuthenticate })).Token;
        }

        [OneTimeTearDown]
        public async Task StopTheApi()
        {
            m_http?.Dispose();
            m_server?.Dispose();
            m_store?.Dispose();
            m_log?.Dispose();
            m_sharedA?.Dispose();
            m_sharedB?.Dispose();
            if (m_valkey != null)
                await m_valkey.DisposeAsync();
        }

        [TearDown]
        public void LeaveNoSecondFactorBehind()
        {
            // A confirmed second factor left in the shared database stops the next fixture's user server from starting.
            foreach (string table in new[] { "account_two_factor", "account_recovery_codes", "account_remembered_computers" })
                Sql("DELETE FROM " + table + " WHERE user_id IN (SELECT UUID FROM users WHERE username = 'Chk')");
        }

        [SetUp]
        public void Reset()
        {
            m_checkOn = true;
            m_login.Level = 0;
            m_login.Throttle = ViewerThrottle(m_countersA);
            m_login.Gate = new LoginGate(8);
        }

        // ---- helpers ----

        private async Task<IssuedToken> Issue(Guid user, IEnumerable<string> scopes, PrincipalKind kind = PrincipalKind.Service)
        {
            return await m_store.CreateAsync(new NewPrincipal
            {
                Kind = kind,
                UserId = user,
                UserName = "Website",
                Scopes = scopes.ToArray(),
                Label = "website",
                Origin = "test",
                IdleTimeout = kind == PrincipalKind.User ? TimeSpan.FromHours(1) : null,
                Lifetime = kind == PrincipalKind.User ? TimeSpan.FromHours(12) : null,
            });
        }

        private static string NextAddress()
        {
            int n = Interlocked.Increment(ref s_addresses);
            return "198.51." + (n / 250 % 250) + "." + (n % 250 + 1);
        }

        private sealed class Resident
        {
            public Guid Id;
            public string First;
            public string Last;
            public string Name => First + " " + Last;
        }

        /// <summary>An account made as the website toolkit makes one (a legacy hash).</summary>
        private static Resident Register(int godLevel = 0, string password = Password)
        {
            string last = WebsiteAccountTests.UniqueSurname();
            Guid id = WebsiteAccountTests.RegisterLikeTheWebsite("Chk", last, password, "chk-" + last + "@example.org", godLevel).Guid;
            return new Resident { Id = id, First = "Chk", Last = last };
        }

        private static List<Dictionary<string, string>> Rows(string sql, params (string Name, object Value)[] parameters)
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
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
                rows.Add(row);
            }
            return rows;
        }

        private static void Sql(string sql, params (string Name, object Value)[] parameters)
        {
            WebsiteAccountTests.Execute(sql, parameters);
        }

        private static string Body(string name, string password, string address, string code = null)
        {
            return code == null
                ? JsonSerializer.Serialize(new { name, password, address })
                : JsonSerializer.Serialize(new { name, password, code, address });
        }

        private async Task<(HttpStatusCode Status, string Text)> Post(string json, string token = null)
        {
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/v1/users/credentials:check") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token ?? m_token);
            using HttpResponseMessage response = await m_http.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        private async Task<string> ResultOf(string name, string password, string address, string code = null)
        {
            (HttpStatusCode status, string text) = await Post(Body(name, password, address, code));
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), text);
            return JsonDocument.Parse(text).RootElement.GetProperty("result").GetString();
        }

        private async Task<string> TextOf(string name, string password, string address, string code = null)
        {
            (HttpStatusCode status, string text) = await Post(Body(name, password, address, code));
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), text);
            return text;
        }

        private static bool ViewerLetsIn(string answer)
        {
            return !answer.StartsWith("Too many login attempts", StringComparison.Ordinal) && !answer.StartsWith("Could not authenticate", StringComparison.Ordinal);
        }

        private static string ViewerLogin(LoginService login, Resident who, string password, string address)
        {
            Hashtable data = new Hashtable { { "first", who.First }, { "last", who.Last }, { "start", "last" }, { "version", "Test Viewer 1.0" }, { "passwd", LoginSecret.Prefix + LoginSecret.Md5Hex(password) } };
            XmlRpcRequest request = new XmlRpcRequest("login_to_simulator", new ArrayList { data, new IPEndPoint(IPAddress.Parse(address), 40000), new Uri("http://localhost:8002/") });
            // A login that gets past the throttle and the password has no refusal to quote: a message of another kind, or none at all. A step after the password that fails (a region
            // lookup, say, when other fixtures share the database) answers the blank response, whose value is null: that login got past the password too.
            return (login.XmlRpcLoginMethod(request, new IPEndPoint(IPAddress.Parse(address), 40000)).Value as Hashtable)?["message"] as string ?? String.Empty;
        }

        private byte[] TurnOnTwoFactor(Resident who, out string[] recovery)
        {
            Assert.That(m_factor.Begin(who.Id, out string secret), Is.EqualTo(BeginOutcome.Begun));
            Totp.TryDecodeBase32(secret, out byte[] key);
            Assert.That(m_factor.Confirm(who.Id, Totp.Code(key, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 30), IPAddress.Parse(NextAddress()), out recovery), Is.EqualTo(ConfirmOutcome.Confirmed));
            return key;
        }

        // ---- the three results ----

        [Test]
        public async Task TheRightPasswordIsGoodWithTheNamesAsStoredAndAnAccountMadeByTheWebsiteIsOneToo()
        {
            Resident who = Register();

            (HttpStatusCode status, string text) = await Post(Body(who.Name.ToLowerInvariant(), Password, NextAddress()));

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), text);
            using JsonDocument body = JsonDocument.Parse(text);
            Assert.That(body.RootElement.GetProperty("result").GetString(), Is.EqualTo("good"));
            Assert.That(body.RootElement.GetProperty("userId").GetGuid(), Is.EqualTo(who.Id));
            Assert.That(body.RootElement.GetProperty("firstName").GetString(), Is.EqualTo(who.First), "as stored, not as typed");
            Assert.That(body.RootElement.GetProperty("lastName").GetString(), Is.EqualTo(who.Last));
            Assert.That(await ResultOf(who.Name, Password, NextAddress()), Is.EqualTo("good"), "again, after the first check improved the stored hash");
        }

        [Test]
        public async Task AccountWithASecondFactorIsNeverGoodOnThePasswordAloneAndTheRightCodeIsGood()
        {
            Resident who = Register();
            byte[] key = TurnOnTwoFactor(who, out _);
            string address = NextAddress();

            Assert.That(await ResultOf(who.Name, Password, address), Is.EqualTo("second_factor"));
            Assert.That(await ResultOf(who.Name, Password, address, "000000"), Is.EqualTo("second_factor"), "a wrong code");
            Assert.That(await TextOf(who.Name, "a wrong password", address, Totp.Code(key, DateTimeOffset.UtcNow.ToUnixTimeSeconds())), Is.EqualTo("{\"result\":\"refused\"}"), "a code is never looked at after a wrong password");

            string good = await TextOf(who.Name, Password, address, Totp.Code(key, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
            Assert.That(JsonDocument.Parse(good).RootElement.GetProperty("result").GetString(), Is.EqualTo("good"));
            Assert.That(good, Does.Not.Contain("recoveryCode"));
        }

        [Test]
        public async Task ARecoveryCodeWithDashesAndSpacesIsGoodSaysSoAndIsSpentInTheDatabase()
        {
            Resident who = Register();
            TurnOnTwoFactor(who, out string[] recovery);
            string address = NextAddress();
            string typed = recovery[0].Replace("-", " - ").ToLowerInvariant();
            string before = Rows("SELECT COUNT(*) AS n FROM account_recovery_codes WHERE user_id = @id AND used = 0", ("@id", who.Id.ToString())).Single()["n"];

            string good = await TextOf(who.Name, Password, address, typed);

            using JsonDocument body = JsonDocument.Parse(good);
            Assert.That(body.RootElement.GetProperty("result").GetString(), Is.EqualTo("good"));
            Assert.That(body.RootElement.GetProperty("recoveryCode").GetBoolean(), Is.True);
            string after = Rows("SELECT COUNT(*) AS n FROM account_recovery_codes WHERE user_id = @id AND used = 0", ("@id", who.Id.ToString())).Single()["n"];
            Assert.That(int.Parse(after), Is.EqualTo(int.Parse(before) - 1), "the code was spent");
            Assert.That(await ResultOf(who.Name, Password, address, recovery[0]), Is.EqualTo("second_factor"), "a recovery code is used once");
            Assert.That(m_log.Text(), Does.Contain(who.Id.ToString("D")).And.Contain("recovery code"), "logged by id");
        }

        [Test]
        public async Task TenWrongCodesLockTheAccountsSecondFactorForTheViewerLoginToo()
        {
            Resident who = Register();
            byte[] key = TurnOnTwoFactor(who, out _);

            for (int i = 0; i < 10; i++)
                Assert.That(await ResultOf(who.Name, Password, NextAddress(), "00000" + i), Is.AnyOf("second_factor", "refused"), "wrong code " + i);

            Assert.That(await TextOf(who.Name, Password, NextAddress(), Totp.Code(key, DateTimeOffset.UtcNow.ToUnixTimeSeconds())), Is.EqualTo("{\"result\":\"refused\"}"), "locked: a right code is refused too");
            Assert.That(m_factor.Verify(who.Id, Totp.Code(key, DateTimeOffset.UtcNow.ToUnixTimeSeconds()), IPAddress.Parse(NextAddress())).Outcome, Is.EqualTo(CodeOutcome.Locked), "the viewer login's own lock");
        }

        // ---- one refusal ----

        [Test]
        public async Task EveryReasonToRefuseIsOneAnswerByteForByte()
        {
            Resident wrong = Register(), blocked = Register(), deleted = Register(), leveled = Register(), locked = Register(), throttled = Register(), ceiling = Register(), viewerPair = Register();
            Sql("UPDATE users SET passwordSalt = email WHERE UUID = @id", ("@id", blocked.Id.ToString()));
            Sql("UPDATE users SET email = @mail WHERE UUID = @id", ("@id", deleted.Id.ToString()), ("@mail", AccountRules.DeletedEmail(deleted.Id)));
            byte[] key = TurnOnTwoFactor(locked, out _);
            for (int i = 0; i < 10; i++)
                m_factor.Verify(locked.Id, "00000" + (i % 10), IPAddress.Parse("198.18.0." + (1 + i / 5)));
            string address = NextAddress();
            for (int i = 0; i < 5; i++)
                await ResultOf(throttled.Name, "wrong " + i, address);
            for (int i = 0; i < 30; i++)
                await ResultOf(ceiling.Name, "wrong " + i, NextAddress());
            string viewerAddress = NextAddress();
            for (int i = 0; i < 5; i++)
                ViewerLogin(m_login, viewerPair, "viewer wrong " + i, viewerAddress);

            List<(string Reason, string Text)> answers = new List<(string, string)>
            {
                ("unknown name", await TextOf("Nobody " + WebsiteAccountTests.UniqueSurname(), Password, NextAddress())),
                ("wrong password", await TextOf(wrong.Name, "not it", NextAddress())),
                ("blocked", await TextOf(blocked.Name, Password, NextAddress())),
                ("deleted", await TextOf(deleted.Name, Password, NextAddress())),
                ("locked second factor", await TextOf(locked.Name, Password, NextAddress(), Totp.Code(key, DateTimeOffset.UtcNow.ToUnixTimeSeconds()))),
                ("throttled", await TextOf(throttled.Name, Password, address)),
                ("over the ceiling of the account", await TextOf(ceiling.Name, Password, NextAddress())),
                ("viewer pair over its limit", await TextOf(viewerPair.Name, Password, viewerAddress)),
                ("name past its bound", await TextOf(new string('a', 300) + " Jones", Password, NextAddress())),
                ("password past its bound", await TextOf(wrong.Name, new string('p', 300), NextAddress())),
                ("no name", await TextOf("not@a.name", Password, NextAddress())),
                ("three words", await TextOf("One Two Three", Password, NextAddress())),
            };
            m_login.Level = 100;
            answers.Add(("login level", await TextOf(leveled.Name, Password, NextAddress())));
            m_login.Level = 0;
            m_login.Throttle = ViewerThrottle(new DeadCounters());
            answers.Add(("unreadable counters", await TextOf(wrong.Name, Password, NextAddress())));
            m_login.Gate = new LoginGate(1);
            using (IDisposable slot = m_login.Gate.TryEnter())
                answers.Add(("full gate", await TextOf(wrong.Name, Password, NextAddress())));
            m_login.Gate = new LoginGate(8);

            Assert.That(answers.Select(a => a.Text).Distinct().Single(), Is.EqualTo("{\"result\":\"refused\"}"), String.Join("\n", answers.Select(a => a.Reason + ": " + a.Text)));
        }

        private sealed class DeadCounters : IThrottleCounters
        {
            public Task<(long Count, TimeSpan RetryAfter)> IncrementAsync(string key, TimeSpan window) { throw new InvalidOperationException("the counters are away"); }
            public Task<long> GetAsync(string key) { throw new InvalidOperationException("the counters are away"); }
            public Task ResetAsync(string key) { throw new InvalidOperationException("the counters are away"); }
        }

        // ---- one set of counters, in Valkey ----

        [Test]
        public async Task ManyWrongRouteCallsNamingAnAddressLeaveAViewerLoginAndTheSignInPageFromItWithTheRightPasswordWorking()
        {
            Resident who = Register();
            string address = NextAddress();

            for (int i = 0; i < 25; i++)
                await ResultOf(who.Name, "wrong " + i, address);

            Assert.That(ViewerLetsIn(ViewerLogin(m_login, who, Password, address)), Is.True, "the viewer login from the address the check was told");
            Assert.That(ViewerLetsIn(ViewerLogin(m_otherCopy, who, Password, address)), Is.True, "and from a second copy on the same Valkey");
            SignInCheck page = m_login.CheckSignIn(m_users, who.First, who.Last, Password, IPAddress.Parse(address));
            Assert.That(page.Outcome, Is.EqualTo(SignInCheckOutcome.Passed), "and the sign-in page, which shares the viewer's counters");
        }

        [Test]
        public async Task RouteFailuresStillReachTheRoutesOwnPairLimitInValkeyAndASecondCopySeesThem()
        {
            Resident who = Register();
            string address = NextAddress();
            for (int i = 0; i < 5; i++)
                await ResultOf(who.Name, "wrong " + i, address);

            Assert.That(await TextOf(who.Name, Password, address), Is.EqualTo("{\"result\":\"refused\"}"), "five failures: the right password of this pair is refused by the check's own counter");
            Assert.That(m_otherCopy.CheckSignIn(m_users, who.First, who.Last, Password, IPAddress.Parse(address)).Outcome, Is.EqualTo(SignInCheckOutcome.Passed), "the page of a second copy is not");
            Assert.That(new CredentialCheck(m_otherCopy, m_users).Check(new CredentialRequest(who.Name, Password, null, IPAddress.Parse(address))).Result, Is.EqualTo(CredentialResult.Refused), "the check of a second copy shares the check's own counters");
            Assert.That(await ResultOf(who.Name, Password, NextAddress()), Is.EqualTo("good"), "another address is another pair");
        }

        [Test]
        public async Task AViewerPairOverItsLimitMakesTheRouteRefuseARightPasswordFromThatAddressAndTheRouteAddsNothingToIt()
        {
            Resident who = Register();
            string address = NextAddress();
            for (int i = 0; i < 5; i++)
                ViewerLogin(m_login, who, "viewer wrong " + i, address);

            Assert.That(await TextOf(who.Name, Password, address), Is.EqualTo("{\"result\":\"refused\"}"));
            Assert.That(await ResultOf(who.Name, Password, NextAddress()), Is.EqualTo("good"), "another address is another pair");
            Assert.That(ViewerLogin(m_login, who, Password, address), Does.StartWith("Too many login attempts"), "the viewer's own count is where it was left");
        }

        [Test]
        public async Task AViewerAddressOverItsLimitMakesTheRouteRefuseWhateverTheName()
        {
            Resident who = Register();
            string address = NextAddress();
            m_login.Throttle = new LoginThrottle(m_countersA, new ThrottleLimits(1000, 4, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer");
            Resident other = Register();
            for (int i = 0; i < 4; i++)
                ViewerLogin(m_login, other, "viewer wrong " + i, address);

            Assert.That(await TextOf(who.Name, Password, address), Is.EqualTo("{\"result\":\"refused\"}"), "the address is over the viewer's limit");
            Assert.That(await ResultOf(who.Name, Password, NextAddress()), Is.EqualTo("good"));
        }

        [Test]
        public async Task ARightPasswordThroughTheRouteDoesNotResetTheViewersPair()
        {
            Resident who = Register();
            string address = NextAddress();
            for (int i = 0; i < 4; i++)
                ViewerLogin(m_login, who, "viewer wrong " + i, address);

            Assert.That(await ResultOf(who.Name, Password, address), Is.EqualTo("good"), "four viewer failures: not yet over the limit of five");
            ViewerLogin(m_login, who, "viewer wrong 5", address);

            Assert.That(await TextOf(who.Name, Password, address), Is.EqualTo("{\"result\":\"refused\"}"), "the right password through the route did not forget the viewer's four");
        }

        // ---- the ceiling per account ----

        [Test]
        public async Task ThirtyWrongCallsFromThirtyInventedAddressesThenTheRightPasswordIsRefusedAndTheViewerLoginAndTheOtherAccountAreNot()
        {
            Resident who = Register(), other = Register();
            for (int i = 0; i < 30; i++)
                await ResultOf(who.Name, "wrong " + i, NextAddress());

            Assert.That(await TextOf(who.Name, Password, NextAddress()), Is.EqualTo("{\"result\":\"refused\"}"), "over the ceiling: refused, right password or not");
            Assert.That(await TextOf(who.Name, Password, NextAddress()), Is.EqualTo("{\"result\":\"refused\"}"), "and a right password does not lower it");
            Assert.That(ViewerLetsIn(ViewerLogin(m_login, who, Password, NextAddress())), Is.True, "the viewer login with the right password still works");
            Assert.That(m_login.CheckSignIn(m_users, who.First, who.Last, Password, IPAddress.Parse(NextAddress())).Outcome, Is.EqualTo(SignInCheckOutcome.Passed), "so does the sign-in page");
            Assert.That(await ResultOf(other.Name, Password, NextAddress()), Is.EqualTo("good"), "another account is unaffected");
            Assert.That(new CredentialCheck(m_otherCopy, m_users).Check(new CredentialRequest(who.Name, Password, null, IPAddress.Parse(NextAddress()))).Result, Is.EqualTo(CredentialResult.Refused), "a second copy on the same Valkey sees the same ceiling");
        }

        // ---- what is typed is a password ----

        [Test]
        public async Task TheViewersHashedFormTypedIntoTheRouteIsRefusedAndAPasswordThatBeginsWithDollarOneDollarPassesTheRouteAndThePage()
        {
            Resident plain = Register(password: "secret");
            string hashed = LoginSecret.Prefix + LoginSecret.Md5Hex("secret");

            Assert.That(await TextOf(plain.Name, hashed, NextAddress()), Is.EqualTo("{\"result\":\"refused\"}"), "md5(\"secret\") typed as $1$ and the digest is not the password");
            Assert.That(m_login.CheckSignIn(m_users, plain.First, plain.Last, hashed, IPAddress.Parse(NextAddress())).Outcome, Is.EqualTo(SignInCheckOutcome.Refused), "nor on the page");
            Assert.That(await ResultOf(plain.Name, "secret", NextAddress()), Is.EqualTo("good"));
            Assert.That(ViewerLetsIn(ViewerLogin(m_login, plain, "secret", NextAddress())), Is.True, "the viewer login itself is unchanged: its own hashed form still works");

            string odd = "$1$" + new string('a', 29);
            Resident dollar = Register(password: odd);

            Assert.That(await ResultOf(dollar.Name, odd, NextAddress()), Is.EqualTo("good"), "a password that begins with $1$ passes the route");
            Assert.That(m_login.CheckSignIn(m_users, dollar.First, dollar.Last, odd, IPAddress.Parse(NextAddress())).Outcome, Is.EqualTo(SignInCheckOutcome.Passed), "and the page");
            Assert.That(await TextOf(dollar.Name, LoginSecret.Prefix + LoginSecret.Md5Hex(odd), NextAddress()), Is.EqualTo("{\"result\":\"refused\"}"));
        }

        [Test]
        public async Task ARateClassOfZeroTurnsTheCheckOffAs409OnTheRealStack()
        {
            m_api.RateLimitAuthenticatePerMinute = 0;
            try
            {
                (HttpStatusCode status, string text) = await Post("this is not json");

                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict));
                Assert.That(JsonDocument.Parse(text).RootElement.GetProperty("error").GetString(), Is.EqualTo("password_check_off"));
            }
            finally
            {
                m_api.RateLimitAuthenticatePerMinute = 100000;
            }
        }

        [Test]
        public async Task ARightPasswordForgetsTheFailuresInTheSharedCountersAsALoginDoes()
        {
            Resident who = Register();
            string address = NextAddress();

            for (int round = 0; round < 3; round++)
            {
                for (int i = 0; i < 4; i++)
                    await ResultOf(who.Name, "wrong " + i, address);
                Assert.That(await ResultOf(who.Name, Password, address), Is.EqualTo("good"), "round " + round);
            }
        }

        // ---- an account that may log in to the API ----

        [Test]
        public async Task AnAdministratorAccountIsAnsweredLikeAnyOtherAndGivenNoTokenNoSessionAndNoLogin()
        {
            Resident admin = Register(godLevel: 250);
            m_access.Grant(admin.Id, new[] { Scopes.AuthLogin, Scopes.UsersWrite, Scopes.UsersAuthenticate, Scopes.TokensAdmin }, MySQLAdminAccess.NobodyGranted, null);
            Dictionary<string, string> before = Rows("SELECT lastLogin FROM users WHERE UUID = @id", ("@id", admin.Id.ToString())).Single();
            long history = long.Parse(Rows("SELECT COUNT(*) AS n FROM LoginHistory WHERE user_id = @id", ("@id", admin.Id.ToString())).Single()["n"]);
            string address = NextAddress();

            (HttpStatusCode status, string good) = await Post(Body(admin.Name, Password, address));
            string wrong = await TextOf(admin.Name, "not it", address);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            using (JsonDocument body = JsonDocument.Parse(good))
            {
                Assert.That(body.RootElement.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[] { "result", "userId", "firstName", "lastName" }), "no token, session or scope in the answer");
                Assert.That(body.RootElement.GetProperty("result").GetString(), Is.EqualTo("good"));
            }
            Assert.That(wrong, Is.EqualTo("{\"result\":\"refused\"}"));
            Assert.That(await m_store.ListAsync(admin.Id), Is.Empty, "no token was made for the account");
            Assert.That(Rows("SELECT lastLogin FROM users WHERE UUID = @id", ("@id", admin.Id.ToString())).Single()["lastLogin"], Is.EqualTo(before["lastLogin"]), "not a login");
            Assert.That(long.Parse(Rows("SELECT COUNT(*) AS n FROM LoginHistory WHERE user_id = @id", ("@id", admin.Id.ToString())).Single()["n"]), Is.EqualTo(history), "no LoginHistory row");

            // Read from the viewer counters, not the admin login's: a viewer login's failures refuse the check of the same pair, and the check's own failures refuse nothing of the viewer's.
            string pair = NextAddress();
            for (int i = 0; i < 5; i++)
                ViewerLogin(m_login, admin, "viewer wrong " + i, pair);
            Assert.That(await TextOf(admin.Name, Password, pair), Is.EqualTo("{\"result\":\"refused\"}"));
            string own = NextAddress();
            for (int i = 0; i < 6; i++)
                await ResultOf(admin.Name, "wrong " + i, own);
            Assert.That(ViewerLetsIn(ViewerLogin(m_login, admin, Password, own)), Is.True);
        }

        [Test]
        public async Task ACheckIsNoLoginItWritesNoLastLoginAndNoHistoryRow()
        {
            Resident who = Register();
            string lastLogin = Rows("SELECT lastLogin FROM users WHERE UUID = @id", ("@id", who.Id.ToString())).Single()["lastLogin"];
            long history = long.Parse(Rows("SELECT COUNT(*) AS n FROM LoginHistory WHERE user_id = @id", ("@id", who.Id.ToString())).Single()["n"]);

            for (int i = 0; i < 3; i++)
                await ResultOf(who.Name, Password, NextAddress());

            Assert.That(Rows("SELECT lastLogin FROM users WHERE UUID = @id", ("@id", who.Id.ToString())).Single()["lastLogin"], Is.EqualTo(lastLogin));
            Assert.That(long.Parse(Rows("SELECT COUNT(*) AS n FROM LoginHistory WHERE user_id = @id", ("@id", who.Id.ToString())).Single()["n"]), Is.EqualTo(history));
        }

        // ---- the route's own rules, on the real stack ----

        [Test]
        public async Task WithTheViewerThrottleOffItIs409AndNothingIsLookedUp()
        {
            m_checkOn = false;

            (HttpStatusCode status, string text) = await Post("this is not json");

            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(JsonDocument.Parse(text).RootElement.GetProperty("error").GetString(), Is.EqualTo("password_check_off"));
        }

        [Test]
        public async Task AnAddressNoVisitorHasIs400AndNothingIsCountedInValkeyNorLookedUp()
        {
            Resident who = Register();
            string[] before = ValkeyKeys();

            foreach (string address in new[] { "0.0.0.0", "255.255.255.255", "224.0.0.1", "::", "ff02::1", "not an address" })
                Assert.That((await Post(Body(who.Name, Password, address))).Status, Is.EqualTo(HttpStatusCode.BadRequest), address);

            Assert.That(ValkeyKeys(), Is.EquivalentTo(before), "no counter was made or moved");
        }

        private string[] ValkeyKeys()
        {
            using StackExchange.Redis.ConnectionMultiplexer inspect = StackExchange.Redis.ConnectionMultiplexer.Connect(m_valkey.Hostname + ":" + m_valkey.GetMappedPublicPort(6379) + ",allowAdmin=true");
            return inspect.GetServer(inspect.GetEndPoints().First()).Keys(pattern: "*").Select(k => (string)k).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        }

        [Test]
        public async Task TheScopeIsNeededAServiceTokenWithItWorksAndAnIdempotencyKeyIsIgnoredAndRecordsNothing()
        {
            Resident who = Register();
            string without = (await Issue(Guid.NewGuid(), new[] { Scopes.UsersWrite, Scopes.UsersRead, Scopes.TokensAdmin })).Token;
            string with = (await Issue(Guid.NewGuid(), new[] { Scopes.UsersAuthenticate })).Token;
            int recorded = m_idempotency.Calls;

            Assert.That((await Post(Body(who.Name, Password, NextAddress()), without)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/v1/users/credentials:check") { Content = new StringContent(Body(who.Name, Password, NextAddress()), Encoding.UTF8, "application/json") })
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", with);
                request.Headers.Add("Idempotency-Key", "a-key-for-a-check-1");
                using HttpResponseMessage response = await m_http.SendAsync(request);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(response.Headers.Contains("Idempotent-Replay"), Is.False);
            }

            Assert.That(m_idempotency.Calls, Is.EqualTo(recorded), "nothing of the request was kept as an idempotency record");
        }

        [Test]
        public async Task TheAuditLineNamesTheOutcomeAndTheAccountsIdAndNeverANamePasswordCodeOrAddress()
        {
            Resident who = Register();
            string address = NextAddress();
            string secretPassword = "a-very-secret-password-" + Guid.NewGuid().ToString("N");

            int before = m_log.Text().Length;   // what the setting-up logged (the account's name, in the line of its stored hash) is not the checks' to answer for
            await ResultOf(who.Name, Password, address);
            await ResultOf(who.Name, secretPassword, address);
            await ResultOf("Nobody " + WebsiteAccountTests.UniqueSurname(), secretPassword, address, "123456");

            string lines = m_log.Text().Substring(before);
            Regex audit = new Regex(@"op user\.credentials-check target (?<target>\S+) outcome (?<outcome>\S+)");
            List<(string Target, string Outcome)> mine = lines.Split('\n').Select(l => audit.Match(l)).Where(m => m.Success)
                .Select(m => (m.Groups["target"].Value, m.Groups["outcome"].Value)).Where(a => a.Item1 == who.Id.ToString("D") || a.Item1 == "-").TakeLast(3).ToList();
            Assert.That(mine, Is.EqualTo(new[] { (who.Id.ToString("D"), "good"), (who.Id.ToString("D"), "refused"), ("-", "refused") }));
            // The audit lines only: the login's own lines (the stored hash of a legacy account improved by its first right password names the account, a refusal by a limit names the address) are the viewer login's, shared by the page.
            string audited = String.Join("\n", lines.Split('\n').Where(l => l.Contains("[ADMIN-API]")));
            foreach (string secret in new[] { secretPassword, address, who.Last, "123456", Password })
                Assert.That(audited, Does.Not.Contain(secret), "never \"" + secret + "\"");
        }

        // ---- time ----

        [Test]
        public async Task AnUnknownNameAndAWrongPasswordEachTakeAtLeastTheTimeOfACheckAndNoLessThanAGoodOne()
        {
            Resident who = Register();
            m_login.Throttle = ViewerThrottle(new MemoryThrottleCounters(), perNameAndAddress: 1000);
            await ResultOf(who.Name, Password, NextAddress());   // the first right password improves the stored hash; from here every check of the account is one Argon2id check

            // Argon2id runs several times slower until the runtime has optimised it (the first twenty or so checks): warm it up with forty checks, and on until three in a row are as fast as the fastest seen.
            double fastest = Double.MaxValue;
            int quick = 0;
            for (int i = 0; i < 160 && (i < 40 || quick < 3); i++)
            {
                Stopwatch warm = Stopwatch.StartNew();
                await ResultOf(who.Name, Password, NextAddress());
                double took = warm.Elapsed.TotalMilliseconds;
                fastest = Math.Min(fastest, took);
                quick = took <= fastest * 1.5 ? quick + 1 : 0;
            }

            async Task<double> Median(Func<Task> work)
            {
                await work();
                List<double> times = new List<double>();
                for (int i = 0; i < 7; i++)
                {
                    Stopwatch clock = Stopwatch.StartNew();
                    await work();
                    times.Add(clock.Elapsed.TotalMilliseconds);
                }
                times.Sort();
                return times[times.Count / 2];
            }

            double good = await Median(async () => await ResultOf(who.Name, Password, NextAddress()));
            double wrong = await Median(async () => await ResultOf(who.Name, "not it", NextAddress()));
            double unknown = await Median(async () => await ResultOf("Nobody " + WebsiteAccountTests.UniqueSurname(), Password, NextAddress()));
            double blocked = await Median(async () => await ResultOf(who.Name, new string('p', 300), NextAddress()));

            Assert.That(wrong, Is.GreaterThanOrEqualTo(good * 0.5), "a wrong password: the time of a check (good " + good + " ms, wrong " + wrong + " ms)");
            Assert.That(unknown, Is.GreaterThanOrEqualTo(good * 0.5), "an unknown name spends the time of a check (good " + good + " ms, unknown " + unknown + " ms)");
            Assert.That(blocked, Is.LessThan(good * 0.5), "a field past its bound is fast on purpose (good " + good + " ms, fast " + blocked + " ms)");
        }
    }
}
