using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Tokens;
using Halcyon.Data.Inventory.MySQL;
using Halcyon.IntegrationTests.OperatorTooling;
using Halcyon.Security;
using Halcyon.ServiceHost.Tests.Contract;
using LibreMetaverse;
using MySqlConnector;
using Halcyon.Testing;
using NUnit.Framework;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The account routes of <c>/v1/users</c> (ADR 0020 point 1) over the real core database, the real user data layer and an in-process
    /// listener: creating an account (and that it logs in to the viewer's path and the admin API's, and has what a website-made account has), reading and searching,
    /// setting a password, blocking, unblocking and soft-deleting. The centrepieces are <see cref="NoRouteTakesOverAnAccountHoldingAScopeTheCallerLacks"/> (the takeover
    /// rule of every write route), <see cref="TheLastHolderOfAScopeCannotBeBlockedOrDeleted"/> and the two races that close ADR 0036's documented gap (a block against
    /// a removal, a block against a block), and the honest <c>revocation</c> field of every write that ends tokens.
    /// </summary>
    [TestFixture]
    public class AdminApiAccountRoutesTests
    {
        private static readonly string[] AllScopes = AdminScopes.AccountGrantable.OrderBy(s => s, StringComparer.Ordinal).ToArray();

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

        private sealed class StubInvalidator : IPrincipalInvalidator
        {
            private readonly Func<RevocationOutcome> m_outcome;

            public StubInvalidator(Func<RevocationOutcome> outcome)
            {
                m_outcome = outcome;
            }

            public RevocationOutcome InvalidateUser(UUID userId, string reason)
            {
                return m_outcome();
            }
        }

        private LogCapture m_log;
        private MemoryTokenStore m_store;
        private AdminApiServer m_server;
        private HttpClient m_http;
        private TokenStorePrincipalInvalidator m_invalidator;
        private MySQLAdminAccess m_access;
        private MySQLUserData m_data;
        private TestUsers m_users;
        private AdminLogin m_login;
        private Guid m_reserve;

        [OneTimeSetUp]
        public void StartTheApi()
        {
            m_log = new LogCapture();
            m_data = new MySQLUserData();
            m_data.Initialize(HalcyonDatabase.CoreConnectionString);
            m_users = new TestUsers(m_data);
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(new InventoryProviders(new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString)));
            m_access = AdminAccessSupport.Open();
            m_store = new MemoryTokenStore();

            AdminAccounts accounts = AdminAccounts.From(m_users, null, AdminApiHosting.GrantsFrom(HalcyonDatabase.CoreConnectionString));
            AdminApiSettings settings = new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" };
            m_login = new AdminLogin(accounts, settings) { FailureFloor = TimeSpan.Zero };

            List<AdminApiRouteGroup> groups = new List<AdminApiRouteGroup> { AuthRoutes.Group(m_login), TokenRoutes.Group() };
            groups.AddRange(AdminApiHosting.AccessGroups(accounts, HalcyonDatabase.CoreConnectionString, m_users));
            m_server = new AdminApiServer(settings, groups, null, m_store);
            m_server.Start();

            m_invalidator = new TokenStorePrincipalInvalidator(m_store);
            PrincipalInvalidation.Current = m_invalidator;

            m_http = new HttpClient { BaseAddress = new Uri(m_server.Addresses.First()), Timeout = TimeSpan.FromSeconds(60) };

            // Someone who always holds every scope, so a block in a test is not the last holder's unless the test says so.
            m_reserve = WebsiteAccount();
        }

        [OneTimeTearDown]
        public void StopTheApi()
        {
            PrincipalInvalidation.Current = null;
            m_invalidator?.Dispose();
            m_http?.Dispose();
            m_server?.Dispose();
            m_store?.Dispose();
            m_log?.Dispose();
        }

        [SetUp]
        public void ARealHolderOfEveryScopeExists()
        {
            m_access.Grant(m_reserve, AllScopes, MySQLAdminAccess.NobodyGranted, null);
        }

        // ---- helpers ----

        /// <summary>An account made as the website toolkit makes one (a legacy hash, an empty salt), with the password <see cref="Password"/>.</summary>
        private static Guid WebsiteAccount(string email = null)
        {
            string last = WebsiteAccountTests.UniqueSurname();
            return WebsiteAccountTests.RegisterLikeTheWebsite("Acc", last, Password, email ?? "acc-" + last + "@example.org").Guid;
        }

        private static string UniqueName()
        {
            return "Api" + Guid.NewGuid().ToString("N").Substring(0, 10);
        }

        private static void Sql(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    command.ExecuteNonQuery();
                }
            }
        }

        private static List<Dictionary<string, string>> Rows(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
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
                }
            }
        }

        /// <summary>The columns a change of password or state writes, as stored (never shown by the API).</summary>
        private static string Stored(Guid account)
        {
            Dictionary<string, string> row = Rows("SELECT passwordHash, passwordSalt, passwordHash2, passwordScheme, passwordMarker, email FROM users WHERE UUID = @id", ("@id", account.ToString())).Single();
            return String.Join("|", row.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + (kv.Value ?? "<null>")));
        }

        private static Dictionary<string, string> Row(Guid account)
        {
            return Rows("SELECT * FROM users WHERE UUID = @id", ("@id", account.ToString())).Single();
        }

        private PasswordOutcome ViewerLogin(Guid account, string password)
        {
            UserProfileData profile = m_data.GetUserByUUID(new UUID(account));
            m_users.AuthenticatePassword(profile, LoginSecret.Prefix + LoginSecret.Md5Hex(password), out PasswordOutcome outcome);
            return outcome;
        }

        private string[] Held(Guid account)
        {
            return m_access.GrantsOf(account).Select(g => g.Scope).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        }

        /// <summary>A token of a login (kind User: its account held auth:login, which no token carries) or of a service, holding exactly these scopes.</summary>
        private async Task<IssuedToken> Issue(Guid user, PrincipalKind kind, IEnumerable<string> scopes)
        {
            return await m_store.CreateAsync(new NewPrincipal
            {
                Kind = kind,
                UserId = user,
                UserName = "Test Caller",
                Scopes = scopes.Distinct(StringComparer.Ordinal).ToArray(),
                Label = kind == PrincipalKind.User ? "login" : "service",
                Origin = "test",
                IdleTimeout = kind == PrincipalKind.User ? TimeSpan.FromHours(1) : null,
                Lifetime = kind == PrincipalKind.User ? TimeSpan.FromHours(12) : null,
            });
        }

        private async Task<string> Login(IEnumerable<string> scopes)
        {
            return (await Issue(WebsiteAccount(), PrincipalKind.User, scopes)).Token;
        }

        private async Task<string> Service(IEnumerable<string> scopes)
        {
            return (await Issue(m_reserve, PrincipalKind.Service, scopes)).Token;
        }

        private async Task<bool> IsValid(string token)
        {
            return (await m_store.ValidateAsync(token)).IsValid;
        }

        private async Task<(HttpStatusCode Status, JsonElement Body)> Call(HttpMethod method, string path, string token, object json = null)
        {
            (HttpStatusCode status, JsonElement body, _) = await CallWithHeaders(method, path, token, json);
            return (status, body);
        }

        private async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> CallWithHeaders(HttpMethod method, string path, string token, object json = null)
        {
            using HttpRequestMessage request = new HttpRequestMessage(method, path);
            if (token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (json != null)
                request.Content = JsonContent.Create(json);
            HttpResponseMessage response = await m_http.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            using JsonDocument body = JsonDocument.Parse(text.Length == 0 ? "{}" : text);
            return (response.StatusCode, body.RootElement.Clone(), response);
        }

        private static string Error(JsonElement body)
        {
            return body.TryGetProperty("error", out JsonElement error) ? error.GetString() : null;
        }

        /// <summary>Creates an account through the API and returns its id.</summary>
        private async Task<Guid> Create(string token, string first = "Api", string last = null, string email = null, string password = Password)
        {
            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Post, "/v1/users", token,
                new { firstName = first, lastName = last ?? UniqueName(), password, email = email ?? "created@example.org" });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), body.GetRawText());
            return body.GetProperty("id").GetGuid();
        }

        private static string UserPath(Guid account, string tail = null)
        {
            return "/v1/users/" + account + tail;
        }

        // ---- creating an account ----

        [Test]
        public async Task AFirstNameAloneMakesASingleNameAccountWhoseLastNameIsResidentAndWhoLogsIn()
        {
            string writer = await Login(new[] { AdminScopes.UsersWrite });
            string first = "Solo" + UniqueName();

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Post, "/v1/users", writer, new { firstName = first, password = Password });

            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), body.GetRawText());
            Assert.That(body.GetProperty("firstName").GetString(), Is.EqualTo(first));
            Assert.That(body.GetProperty("lastName").GetString(), Is.EqualTo("Resident"));
            Guid id = body.GetProperty("id").GetGuid();
            Assert.That(Row(id)["lastname"], Is.EqualTo("Resident"));

            (HttpStatusCode again, JsonElement refused) = await Call(HttpMethod.Post, "/v1/users", writer, new { firstName = first, lastName = "Resident", password = Password });
            Assert.That(again, Is.EqualTo(HttpStatusCode.Conflict), "the single name is taken, whether it is asked for as a first name alone or with the last name Resident: " + refused.GetRawText());
        }

        [TestCase("resident")]
        [TestCase("RESIDENT")]
        [TestCase("rESIDENT")]
        public async Task ALastNameThatIsResidentInOtherLettersIsRefusedAndNothingIsCreated(string last)
        {
            string writer = await Login(new[] { AdminScopes.UsersWrite });
            string first = "Look" + UniqueName();

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Post, "/v1/users", writer, new { firstName = first, lastName = last, password = Password });

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body.GetRawText());
            Assert.That(body.GetRawText(), Does.Not.Contain(first).And.Not.Contain("Resident"), "the refusal quotes neither the name nor the name it looks like");
            Assert.That(Rows("SELECT UUID FROM users WHERE username = @f", ("@f", first)), Is.Empty);
        }


        [Test]
        public async Task AnAccountIsCreatedWithNoScopeAndNoGodLevelAndLogsInToTheViewersPathAndTheAdminApiOnceItMayAndNeverShowsASecret()
        {
            string writer = await Login(new[] { AdminScopes.UsersWrite });
            string last = UniqueName();

            (HttpStatusCode status, JsonElement body, HttpResponseMessage response) = await CallWithHeaders(HttpMethod.Post, "/v1/users", writer,
                new { firstName = "Api", lastName = last, password = Password, email = "new@example.org", startRegionX = 1001u, startRegionY = 1002u });

            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), body.GetRawText());
            Guid id = body.GetProperty("id").GetGuid();
            Assert.That(response.Headers.Location.ToString(), Is.EqualTo("/v1/users/" + id));
            Assert.That(body.GetProperty("firstName").GetString(), Is.EqualTo("Api"));
            Assert.That(body.GetProperty("name").GetString(), Is.EqualTo("Api " + last));
            Assert.That(body.GetProperty("email").GetString(), Is.EqualTo("new@example.org"));
            Assert.That(body.GetProperty("state").GetString(), Is.EqualTo("active"));
            string raw = body.GetRawText();
            Assert.That(raw, Does.Not.Contain(Password).And.Not.Contain("argon2").IgnoreCase.And.Not.Contain("passwordHash").IgnoreCase.And.Not.Contain("godLevel").IgnoreCase.And.Not.Contain("salt").IgnoreCase);

            Dictionary<string, string> row = Row(id);
            Assert.That(row["passwordHash2"], Does.StartWith("$argon2id$"), "Argon2id from the start");
            Assert.That(row["passwordHash"], Has.Length.EqualTo(32), "a placeholder, never the legacy formula");
            Assert.That(row["godLevel"], Is.EqualTo("0"), "an account is made with no god level");
            Assert.That(Held(id), Is.Empty, "and no scope");
            Assert.That(UserFolders(id), Is.Not.Empty, "with its starting inventory");

            // The viewer's path (the same verifier the login service calls), the plain password and the $1$ form alike.
            Assert.That(ViewerLogin(id, Password), Is.EqualTo(PasswordOutcome.Accepted));
            Assert.That(ViewerLogin(id, "another password"), Is.EqualTo(PasswordOutcome.Rejected));

            // The admin API: refused until the account holds auth:login, whatever else is true.
            (status, JsonElement refused) = await Call(HttpMethod.Post, "/v1/auth/login", null, new { name = "Api " + last, password = Password });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized), refused.GetRawText());

            m_access.Grant(id, new[] { AdminScopes.AuthLogin, AdminScopes.UsersRead }, MySQLAdminAccess.NobodyGranted, null);
            (status, JsonElement login) = await Call(HttpMethod.Post, "/v1/auth/login", null, new { name = "Api " + last, password = Password });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), login.GetRawText());
            Assert.That(login.GetProperty("details").GetProperty("scopes").EnumerateArray().Select(s => s.GetString()), Is.EqualTo(new[] { AdminScopes.UsersRead }));

            Assert.That(m_log.Text(), Does.Not.Contain(Password).And.Not.Contain("new@example.org"), "no password or address in the log");
        }

        [Test]
        public async Task AnAccountCreatedThroughTheRouteIsDressedInTheDefaultOutfitWhenTheProcessHasOne()
        {
            string writer = await Login(new[] { AdminScopes.UsersWrite });

            Guid undressed = await Create(writer);
            Assert.That(Rows("SELECT owner FROM avatarappearance WHERE owner = @id", ("@id", undressed.ToString())), Is.Empty, "no outfit set: the empty appearance, as before");

            m_users.DefaultOutfit = DefaultOutfit.FromLibraryFiles(System.IO.Path.Combine(HalcyonDatabase.RepositoryRoot, "bin", "inventory", "Libraries.xml"), "Library", DefaultOutfit.ShippedFolder);
            try
            {
                Guid dressed = await Create(writer);

                Assert.That(Rows("SELECT body_item, body_asset, serial FROM avatarappearance WHERE owner = @id", ("@id", dressed.ToString())).Single()["serial"], Is.EqualTo("1"));
                Assert.That(Rows("SELECT COUNT(*) AS n FROM inventoryitems WHERE avatarID = @id AND assetType = 24", ("@id", dressed.ToString())).Single()["n"], Is.EqualTo("12"), "six links in Current Outfit and six in the outfit folder");
                Assert.That(Rows("SELECT COUNT(*) AS n FROM inventoryitems WHERE avatarID = @id AND assetType IN (5, 13)", ("@id", dressed.ToString())).Single()["n"], Is.EqualTo("6"));
                Assert.That(Rows("SELECT owner FROM avatarappearance WHERE owner = @id", ("@id", undressed.ToString())), Is.Empty, "the account made before is untouched");
            }
            finally
            {
                m_users.DefaultOutfit = null;
            }
        }

        private static List<(string Name, string Type, string Version)> UserFolders(Guid account)
        {
            return Rows("SELECT folderName, type, version FROM inventoryfolders WHERE agentID = @id ORDER BY folderName, type", ("@id", account.ToString()))
                .Select(r => (r["folderName"], r["type"], r["version"])).ToList();
        }

        [Test]
        public async Task AnAccountMadeThroughTheApiHasTheSameStartingInventoryAsAWebsiteMadeOneAndTheDifferencesAreTheseOnly()
        {
            Guid website = WebsiteAccount();
            Guid api = await Create(await Login(new[] { AdminScopes.UsersWrite }));

            // Everything the website writes is there, with the same types and versions; the account skeleton (InventorySkeleton, which the console's create user uses
            // too) adds the three folders the modern viewers ask for, which a login adds to a website-made account anyway (InventoryAccountMaintenance).
            List<(string Name, string Type, string Version)> apiFolders = UserFolders(api);
            List<(string Name, string Type, string Version)> websiteFolders = UserFolders(website);
            Assert.That(websiteFolders, Has.Count.EqualTo(18));
            // (The root's version is a counter the two writers advance differently, so it is left out.)
            Assert.That(apiFolders.Where(f => f.Type != "8"), Is.SupersetOf(websiteFolders.Where(f => f.Type != "8")), "the same folders, types and versions");
            Assert.That(apiFolders.Where(f => f.Type == "8").Select(f => f.Name), Is.EqualTo(new[] { "My Inventory" }));
            Assert.That(apiFolders.Where(f => f.Type != "8").Except(websiteFolders).Select(f => f.Name), Is.EquivalentTo(new[] { "Received Items", "Settings", "Materials" }));

            // The differences (reported to the owner): the website also writes an agents row and a userpreferences row; the simulator writes the first at the first login and
            // reads the second with in-world defaults when it is missing.
            Assert.That(Rows("SELECT UUID FROM agents WHERE UUID = @id", ("@id", website.ToString())), Has.Count.EqualTo(1));
            Assert.That(Rows("SELECT UUID FROM agents WHERE UUID = @id", ("@id", api.ToString())), Is.Empty);
            Assert.That(Rows("SELECT user_id FROM userpreferences WHERE user_id = @id", ("@id", website.ToString())), Has.Count.EqualTo(1));
            Assert.That(Rows("SELECT user_id FROM userpreferences WHERE user_id = @id", ("@id", api.ToString())), Is.Empty);
            UserPreferencesData defaults = m_users.RetrieveUserPreferences(new UUID(api));
            Assert.That(defaults.ListedInDirectory, Is.False, "the in-world default is not to be listed in the directory; the website lists a new account");
            Assert.That(defaults.ReceiveIMsViaEmail, Is.True);

            // The same account columns the simulator reads (names, email, created, home location) are filled.
            Dictionary<string, string> row = Row(api);
            Assert.That(row["created"], Is.Not.EqualTo("0"));
            Assert.That(row["homeRegion"], Is.Not.Null);
        }

        [Test]
        public async Task ANameInUseIsRefusedWhateverItsCaseAndTwoCreationsOfTheSameNameAtOnceMakeOneAccount()
        {
            string writer = await Login(new[] { AdminScopes.UsersWrite });
            string last = UniqueName();
            await Create(writer, "Api", last);

            foreach (string spelling in new[] { last, last.ToUpperInvariant(), last.ToLowerInvariant() })
            {
                (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Post, "/v1/users", writer, new { firstName = "api", lastName = spelling, password = Password });
                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), spelling + ": " + body.GetRawText());
                Assert.That(Error(body), Is.EqualTo("name_taken"));
            }

            string raceLast = UniqueName();
            Task<(HttpStatusCode Status, JsonElement Body)>[] calls = Enumerable.Range(0, 6)
                .Select(_ => Call(HttpMethod.Post, "/v1/users", writer, new { firstName = "Api", lastName = raceLast, password = Password })).ToArray();
            HttpStatusCode[] statuses = (await Task.WhenAll(calls)).Select(r => r.Status).ToArray();

            Assert.That(statuses.Count(s => s == HttpStatusCode.Created), Is.EqualTo(1), String.Join(", ", statuses));
            Assert.That(statuses.Count(s => s == HttpStatusCode.Conflict), Is.EqualTo(5), String.Join(", ", statuses));
            Assert.That(Rows("SELECT UUID FROM users WHERE username = 'Api' AND lastname = @l", ("@l", raceLast)), Has.Count.EqualTo(1));
        }

        [Test]
        public async Task OnlyAWriterCreatesAnAccountAndAServiceTokenWithUsersWriteMayToo()
        {
            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Post, "/v1/users", await Login(new[] { AdminScopes.UsersRead }),
                new { firstName = "Api", lastName = UniqueName(), password = Password });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body.GetRawText());

            (status, body) = await Call(HttpMethod.Post, "/v1/users", await Service(new[] { AdminScopes.UsersWrite }),
                new { firstName = "Api", lastName = UniqueName(), password = Password });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), body.GetRawText());
        }

        [Test]
        public async Task AnAccountWhoseStartingInventoryCannotBeCreatedIsStillCreatedWithInventoryPendingAndItsNameIsThenTaken()
        {
            // The account row exists; the login repair builds the inventory at the first login. The API
            // says so (201 with inventory "pending") and never reports the name taken for the account it just made.
            string writer = await Login(new[] { AdminScopes.UsersWrite });
            string last = UniqueName();
            FailingWritesInventoryStorage failing = new FailingWritesInventoryStorage(new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString)) { FailWrites = true };
            HttpStatusCode status;
            JsonElement body;
            using (new InventoryProvidersSwap(new InventoryProviders(failing)))
            {
                (status, body) = await Call(HttpMethod.Post, "/v1/users", writer, new { firstName = "Api", lastName = last, password = Password, email = "pending@example.org" });
            }

            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), body.GetRawText());
            Guid id = body.GetProperty("id").GetGuid();
            Assert.That(body.GetProperty("inventory").GetString(), Is.EqualTo("pending"));
            Assert.That(UserFolders(id), Is.Empty, "no inventory yet");

            (HttpStatusCode retry, JsonElement retryBody) = await Call(HttpMethod.Post, "/v1/users", writer, new { firstName = "Api", lastName = last, password = Password });
            Assert.That(retry, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(retryBody.GetProperty("error").GetString(), Is.EqualTo("name_taken"), "a retry is refused, correctly");

            Guid ordinary = await Create(writer);
            (HttpStatusCode got, JsonElement ordinaryBody) = await Call(HttpMethod.Get, UserPath(ordinary), await Login(new[] { AdminScopes.UsersRead }));
            Assert.That(ordinaryBody.TryGetProperty("inventory", out _), Is.False, "a normal account has no inventory field");
        }

        [Test]
        public async Task AnAccountCreatedByTheApiCanBeFoundByTheConsolesCreationPathToo()
        {
            // One implementation: the console's create user calls UserProfileManager.AddUser, which the route calls; an account the console made is read the same.
            string last = UniqueName();
            UUID viaConsole = m_users.AddUser("Con", last, Password, "con@example.org", 1000, 1000);
            Assert.That(viaConsole, Is.Not.EqualTo(UUID.Zero));

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Get, UserPath(viaConsole.Guid), await Login(new[] { AdminScopes.UsersRead }));

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("name").GetString(), Is.EqualTo("Con " + last));
            Assert.That(UserFolders(viaConsole.Guid), Has.Count.EqualTo(21), "the account skeleton: the root and the 20 folders under it, which the API's creation makes too");
        }

        // ---- reading and searching ----

        [Test]
        public async Task AccountsAreReadAndSearchedByNameAndEmailAPageAtATimeAndNeverShowASecret()
        {
            string reader = await Login(new[] { AdminScopes.UsersRead });
            string writer = await Login(new[] { AdminScopes.UsersWrite });
            string tag = "Sx" + Guid.NewGuid().ToString("N").Substring(0, 8);
            Guid[] ids = new Guid[3];
            for (int i = 0; i < ids.Length; i++)
                ids[i] = await Create(writer, tag + "n" + i, tag + "Last", tag.ToLowerInvariant() + i + "@example.org");

            (HttpStatusCode status, JsonElement one) = await Call(HttpMethod.Get, UserPath(ids[1]), reader);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), one.GetRawText());
            Assert.That(one.GetProperty("email").GetString(), Is.EqualTo(tag.ToLowerInvariant() + "1@example.org"));
            Assert.That(one.GetRawText(), Does.Not.Contain("argon2").IgnoreCase.And.Not.Contain("passwordHash").IgnoreCase.And.Not.Contain("godLevel").IgnoreCase);

            // One word: a first or a last name that begins with it. Two words: a first name and a last name.
            (_, JsonElement byWord) = await Call(HttpMethod.Get, "/v1/users?name=" + tag + "&limit=50", reader);
            Assert.That(byWord.GetProperty("users").EnumerateArray().Select(u => u.GetProperty("id").GetGuid()), Is.EquivalentTo(ids));
            (_, JsonElement byLast) = await Call(HttpMethod.Get, "/v1/users?name=" + tag + "last", reader);
            Assert.That(byLast.GetProperty("users").GetArrayLength(), Is.EqualTo(3), "case does not matter");
            (_, JsonElement byBoth) = await Call(HttpMethod.Get, "/v1/users?name=" + Uri.EscapeDataString(tag + "n2 " + tag + "L"), reader);
            Assert.That(byBoth.GetProperty("users").EnumerateArray().Select(u => u.GetProperty("id").GetGuid()), Is.EqualTo(new[] { ids[2] }));
            (_, JsonElement byEmail) = await Call(HttpMethod.Get, "/v1/users?email=" + Uri.EscapeDataString(tag.ToUpperInvariant() + "0@example.org"), reader);
            Assert.That(byEmail.GetProperty("users").EnumerateArray().Select(u => u.GetProperty("id").GetGuid()), Is.EqualTo(new[] { ids[0] }));
            (_, JsonElement both) = await Call(HttpMethod.Get, "/v1/users?name=" + tag + "&email=" + Uri.EscapeDataString(tag.ToLowerInvariant() + "1@example.org"), reader);
            Assert.That(both.GetProperty("users").EnumerateArray().Select(u => u.GetProperty("id").GetGuid()), Is.EqualTo(new[] { ids[1] }));

            // Paged, by name, with the next offset.
            List<Guid> seen = new List<Guid>();
            int? offset = 0;
            int pages = 0;
            while (offset != null)
            {
                (status, JsonElement page) = await Call(HttpMethod.Get, "/v1/users?name=" + tag + "&limit=2&offset=" + offset, reader);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), page.GetRawText());
                seen.AddRange(page.GetProperty("users").EnumerateArray().Select(u => u.GetProperty("id").GetGuid()));
                JsonElement next = page.GetProperty("next");
                offset = next.ValueKind == JsonValueKind.Null ? null : next.GetInt32();
                pages++;
            }

            Assert.That(pages, Is.EqualTo(2));
            Assert.That(seen, Is.EqualTo(ids), "by first name, which the three differ in at the end");

            // A wildcard is a character, not a pattern; a name no stored name could hold finds nothing and is no error.
            foreach (string nothing in new[] { "%", "_", "%25%25", "|", "\U0001F600", "a b c" })
            {
                (status, JsonElement empty) = await Call(HttpMethod.Get, "/v1/users?name=" + Uri.EscapeDataString(nothing), reader);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), nothing);
                Assert.That(empty.GetProperty("users").GetArrayLength(), Is.Zero, nothing);
            }
            (status, JsonElement noEmail) = await Call(HttpMethod.Get, "/v1/users?email=" + Uri.EscapeDataString("\U0001F600@example.org"), reader);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(noEmail.GetProperty("users").GetArrayLength(), Is.Zero);

            (status, JsonElement missing) = await Call(HttpMethod.Get, UserPath(Guid.NewGuid()), reader);
            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(Error(missing), Is.EqualTo("user_not_found"));
        }

        // ---- the takeover rule ----

        public static IEnumerable<TestCaseData> TakeoverCases()
        {
            foreach (string route in new[] { "password", "block", "unblock", "delete" })
            {
                foreach (string scope in AllScopes)
                    yield return new TestCaseData(route, scope).SetName("NoRouteTakesOverAnAccountHoldingAScopeTheCallerLacks(" + route + ", " + scope + ")");
            }
        }

        private async Task<(HttpStatusCode Status, JsonElement Body)> Act(string route, Guid account, string token)
        {
            switch (route)
            {
                case "password": return await Call(HttpMethod.Put, UserPath(account, "/password"), token, new { password = "another good password" });
                case "block": return await Call(HttpMethod.Post, UserPath(account, "/block"), token, new { });
                case "unblock": return await Call(HttpMethod.Post, UserPath(account, "/unblock"), token, new { });
                default: return await Call(HttpMethod.Delete, UserPath(account), token);
            }
        }

        [TestCaseSource(nameof(TakeoverCases))]
        public async Task NoRouteTakesOverAnAccountHoldingAScopeTheCallerLacks(string route, string scope)
        {
            // The caller holds users:write and every scope but one that the account holds: refused, nothing changes, no token ends.
            Guid target = await Create(await Service(new[] { AdminScopes.UsersWrite }));
            m_access.Grant(target, new[] { scope, AdminScopes.AuthLogin }, MySQLAdminAccess.NobodyGranted, null);
            if (route == "unblock")
                Sql("UPDATE users SET passwordHash = 'NoPass' WHERE UUID = @id", ("@id", target.ToString()));
            string before = Stored(target);
            string targetToken = (await Issue(target, PrincipalKind.User, new[] { AdminScopes.RegionsRead })).Token;

            // users:write is what reaches the handler at all: when the account holds it, a caller without it is refused by the route's own scope check (a different 403).
            string[] held = AllScopes.Where(s => s != scope && s != AdminScopes.AuthLogin).Concat(scope == AdminScopes.UsersWrite ? Array.Empty<string>() : new[] { AdminScopes.UsersWrite }).ToArray();
            // auth:login is the caller's by being a login; when the scope in question is auth:login the caller is a service token, which cannot hold it.
            PrincipalKind kind = scope == AdminScopes.AuthLogin ? PrincipalKind.Service : PrincipalKind.User;
            string caller = (await Issue(m_reserve, kind, held)).Token;
            int refusalsBefore = m_log.Events.Count(e => e.RenderedMessage.Contains("outcome refused: the account holds scopes the caller does not"));

            (HttpStatusCode status, JsonElement body) = await Act(route, target, caller);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("forbidden"));
            Assert.That(body.GetRawText(), Does.Not.Contain(scope), "the answer names no scope");
            Assert.That(Stored(target), Is.EqualTo(before), "nothing was written");
            Assert.That(await IsValid(targetToken), Is.True, "and no token was revoked");
            if (scope != AdminScopes.UsersWrite)
            {
                Assert.That(m_log.Events.Count(e => e.RenderedMessage.Contains("outcome refused: the account holds scopes the caller does not")), Is.EqualTo(refusalsBefore + 1),
                    "the refusal is one audit line");
            }

            // The same request from a caller that holds everything the account holds goes through.
            string full = (await Issue(m_reserve, PrincipalKind.User, AllScopes.Where(s => s != AdminScopes.AuthLogin))).Token;
            (status, body) = await Act(route, target, full);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
        }

        [Test]
        public async Task ServiceTokenMayManageAnAccountThatHoldsNothingButNotOneThatCanLogIn()
        {
            string service = await Service(new[] { AdminScopes.UsersWrite });
            Guid player = await Create(service);
            Guid administrator = await Create(service);
            m_access.Grant(administrator, new[] { AdminScopes.AuthLogin }, MySQLAdminAccess.NobodyGranted, null);

            foreach (string route in new[] { "password", "block", "delete" })
            {
                (HttpStatusCode status, JsonElement body) = await Act(route, administrator, service);
                Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), route + ": a service token cannot hold auth:login, so it cannot manage an account that holds it: " + body.GetRawText());
            }

            (HttpStatusCode ok, JsonElement blocked) = await Act("block", player, service);
            Assert.That(ok, Is.EqualTo(HttpStatusCode.OK), blocked.GetRawText());
            (ok, _) = await Act("unblock", player, service);
            Assert.That(ok, Is.EqualTo(HttpStatusCode.OK));
            (ok, _) = await Act("password", player, service);
            Assert.That(ok, Is.EqualTo(HttpStatusCode.OK));
            (ok, _) = await Act("delete", player, service);
            Assert.That(ok, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task AnAccountThatDoesNotExistIsNotFoundByEveryWriteRoute()
        {
            string caller = await Login(new[] { AdminScopes.UsersWrite });

            foreach (string route in new[] { "password", "block", "unblock", "delete" })
            {
                (HttpStatusCode status, JsonElement body) = await Act(route, Guid.NewGuid(), caller);
                Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), route + ": " + body.GetRawText());
                Assert.That(Error(body), Is.EqualTo("user_not_found"), route);
            }
        }

        // ---- the password ----

        [Test]
        public async Task APasswordIsSetAsArgon2idReplacesAWebsitesLegacyHashEndsTheAccountsTokensAndAnswersNothingSecret()
        {
            Guid account = WebsiteAccount();
            Assert.That(ViewerLogin(account, Password), Is.EqualTo(PasswordOutcome.Accepted), "a website account logs in with its legacy hash");
            string token = (await Issue(account, PrincipalKind.User, new[] { AdminScopes.RegionsRead })).Token;
            string caller = await Login(new[] { AdminScopes.UsersWrite });

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Put, UserPath(account, "/password"), caller, new { password = "brand new password" });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(body.GetProperty("revoked").GetBoolean(), Is.True);
            Assert.That(body.GetProperty("revocation").GetString(), Is.EqualTo("applied"));
            Assert.That(body.GetRawText(), Does.Not.Contain("brand new password").And.Not.Contain("argon2").IgnoreCase.And.Not.Contain("hash").IgnoreCase);
            Dictionary<string, string> row = Row(account);
            Assert.That(row["passwordHash2"], Does.StartWith("$argon2id$"));
            Assert.That(row["passwordSalt"], Is.EqualTo(""));
            Assert.That(row["passwordHash"], Is.EqualTo(row["passwordMarker"]), "the placeholder, never the legacy formula");
            Assert.That(ViewerLogin(account, "brand new password"), Is.EqualTo(PasswordOutcome.Accepted));
            Assert.That(ViewerLogin(account, Password), Is.EqualTo(PasswordOutcome.Rejected), "the old password, and the old hash, are gone");
            Assert.That(await IsValid(token), Is.False, "tokens made with the old password end at once");
            Assert.That(m_log.Text(), Does.Not.Contain("brand new password"));
        }

        [TestCase("recorded", false)]
        [TestCase("failed", false)]
        [TestCase("no_store", false)]
        public async Task ARevocationIsOnlyClaimedWhenItReallyHappened(string revocation, bool revoked)
        {
            IPrincipalInvalidator before = PrincipalInvalidation.Current;
            try
            {
                PrincipalInvalidation.Current = revocation switch
                {
                    "recorded" => new StubInvalidator(() => RevocationOutcome.Recorded),
                    "failed" => new StubInvalidator(() => throw new InvalidOperationException("the store blew up")),
                    _ => null,
                };
                string caller = await Login(new[] { AdminScopes.UsersWrite });
                foreach (string route in new[] { "password", "block", "delete" })
                {
                    Guid account = await Create(caller);
                    string token = (await Issue(account, PrincipalKind.User, new[] { AdminScopes.RegionsRead })).Token;

                    (HttpStatusCode status, JsonElement body) = await Act(route, account, caller);

                    Assert.That(status, Is.EqualTo(HttpStatusCode.OK), route + ": " + body.GetRawText());
                    Assert.That(body.GetProperty("changed").GetBoolean(), Is.True, route + ": the change itself is made");
                    Assert.That(body.GetProperty("revoked").GetBoolean(), Is.EqualTo(revoked), route);
                    Assert.That(body.GetProperty("revocation").GetString(), Is.EqualTo(revocation), route);
                    Assert.That(body.GetProperty("note").GetString(), Does.Contain(revocation == "failed" ? "FAILED" : revocation == "recorded" ? "recorded" : "no token store"), route);
                    Assert.That(await IsValid(token), Is.True, route + ": the answer says no token was revoked, and none was");
                }

                Assert.That(m_log.Text(), Does.Not.Contain("the store blew up"), "the exception's text is not logged");
            }
            finally
            {
                PrincipalInvalidation.Current = before;
            }
        }

        private sealed class RecordingEnder : IWebSessionEnder
        {
            public readonly List<(Guid Account, string Via)> Ended = new List<(Guid, string)>();

            public void EndLoginSession(UUID account, UUID loginSession) { }

            public int EndAccount(UUID account)
            {
                lock (Ended)
                    Ended.Add((account.Guid, null));
                return 1;
            }
        }

        [Test]
        public async Task ASetPasswordABlockAndADeleteEachEndTheAccountsBrowserSessionsWhateverBecomesOfItsTokens()
        {
            // ADR 0051 decision 10.5: the browser's session of a signed-in account ends with the access it was given; it does not depend on the admin API's token store being there.
            IWebSessionEnder before = WebSessionEnding.Current;
            IPrincipalInvalidator invalidatorBefore = PrincipalInvalidation.Current;
            RecordingEnder ender = new RecordingEnder();
            try
            {
                WebSessionEnding.Current = ender;
                PrincipalInvalidation.Current = null;
                string caller = await Login(new[] { AdminScopes.UsersWrite });
                foreach (string route in new[] { "password", "block", "delete" })
                {
                    Guid account = await Create(caller);
                    int ended = ender.Ended.Count;

                    (HttpStatusCode status, JsonElement body) = await Act(route, account, caller);

                    Assert.That(status, Is.EqualTo(HttpStatusCode.OK), route + ": " + body.GetRawText());
                    Assert.That(ender.Ended.Skip(ended).Select(e => e.Account), Is.EqualTo(new[] { account }), route);
                }
            }
            finally
            {
                WebSessionEnding.Current = before;
                PrincipalInvalidation.Current = invalidatorBefore;
            }
        }

        [Test]
        public async Task AnUnblockOrAnAccountsOtherChangeEndsNoBrowserSession()
        {
            IWebSessionEnder before = WebSessionEnding.Current;
            RecordingEnder ender = new RecordingEnder();
            try
            {
                WebSessionEnding.Current = ender;
                string caller = await Login(new[] { AdminScopes.UsersWrite });
                Guid account = await Create(caller);
                await Act("block", account, caller);
                ender.Ended.Clear();

                (HttpStatusCode status, _) = await Act("unblock", account, caller);

                Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(ender.Ended, Is.Empty, "an unblock gives access back; it ends nothing");
            }
            finally
            {
                WebSessionEnding.Current = before;
            }
        }

        // ---- block, unblock, delete ----

        [Test]
        public async Task BlockingEndsTheAccountsTokensAtOnceAndKeepsItOutOfBothLoginsUntilUnblockedWithTheSamePassword()
        {
            string caller = await Login(AllScopes.Where(sc => sc != AdminScopes.AuthLogin));   // the account holds scopes, so the caller must hold them too
            Guid account = await Create(caller, "Api", UniqueName(), "block@example.org");
            m_access.Grant(account, new[] { AdminScopes.AuthLogin, AdminScopes.RegionsRead }, MySQLAdminAccess.NobodyGranted, null);
            string name = Row(account)["username"] + " " + Row(account)["lastname"];
            string token = (await Issue(account, PrincipalKind.User, new[] { AdminScopes.RegionsRead })).Token;
            string held = Stored(account);

            (HttpStatusCode status, JsonElement blocked) = await Call(HttpMethod.Post, UserPath(account, "/block"), caller, new { });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), blocked.GetRawText());
            Assert.That(blocked.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(blocked.GetProperty("state").GetString(), Is.EqualTo("blocked"));
            Assert.That(blocked.GetProperty("revocation").GetString(), Is.EqualTo("applied"));
            Assert.That(await IsValid(token), Is.False, "an existing admin token ends at once");
            Assert.That(Row(account)["passwordHash"], Is.EqualTo("NoPass"), "the website's marker");
            Assert.That(ViewerLogin(account, Password), Is.EqualTo(PasswordOutcome.Blocked));
            (status, _) = await Call(HttpMethod.Post, "/v1/auth/login", null, new { name, password = Password });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized), "the admin API refuses it too");
            (_, JsonElement view) = await Call(HttpMethod.Get, UserPath(account), caller);
            Assert.That(view.GetProperty("state").GetString(), Is.EqualTo("blocked"));

            // Safe to repeat: nothing changes, and the tokens are revoked again (a block the website wrote does not end them).
            string again = (await Issue(account, PrincipalKind.User, new[] { AdminScopes.RegionsRead })).Token;
            (status, JsonElement twice) = await Call(HttpMethod.Post, UserPath(account, "/block"), caller, new { });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(twice.GetProperty("changed").GetBoolean(), Is.False);
            Assert.That(twice.GetProperty("revocation").GetString(), Is.EqualTo("applied"));
            Assert.That(await IsValid(again), Is.False);

            (status, JsonElement unblocked) = await Call(HttpMethod.Post, UserPath(account, "/unblock"), caller, new { });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), unblocked.GetRawText());
            Assert.That(unblocked.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(unblocked.GetProperty("state").GetString(), Is.EqualTo("active"));
            Assert.That(unblocked.GetProperty("revocation").GetString(), Is.EqualTo("not_needed"));
            Assert.That(Stored(account), Is.EqualTo(held), "the block lost nothing: every column is as it was");
            Assert.That(ViewerLogin(account, Password), Is.EqualTo(PasswordOutcome.Accepted));
            (status, _) = await Call(HttpMethod.Post, "/v1/auth/login", null, new { name, password = Password });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));

            (status, JsonElement already) = await Call(HttpMethod.Post, UserPath(account, "/unblock"), caller, new { });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(already.GetProperty("changed").GetBoolean(), Is.False);
        }

        [Test]
        public async Task ALegacyAccountIsBlockedTheWebsitesWayWhenThatLosesNothingAndUnblockedBack()
        {
            string caller = await Login(new[] { AdminScopes.UsersWrite });
            Guid account = WebsiteAccount();   // legacy hash, empty salt, a short email: the salt can carry the marker
            string held = Stored(account);

            (HttpStatusCode status, JsonElement blocked) = await Call(HttpMethod.Post, UserPath(account, "/block"), caller, new { });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), blocked.GetRawText());
            Dictionary<string, string> row = Row(account);
            Assert.That(row["passwordSalt"], Is.EqualTo(row["email"]), "the website's marker: the salt is the email");
            Assert.That(row["passwordHash"], Is.Not.EqualTo("NoPass"), "the legacy hash is untouched");
            Assert.That(ViewerLogin(account, Password), Is.EqualTo(PasswordOutcome.Blocked));

            (status, JsonElement unblocked) = await Call(HttpMethod.Post, UserPath(account, "/unblock"), caller, new { });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), unblocked.GetRawText());
            Assert.That(Stored(account), Is.EqualTo(held));
            Assert.That(ViewerLogin(account, Password), Is.EqualTo(PasswordOutcome.Accepted));
        }

        [Test]
        public async Task ALegacyAccountThatOnlyNoPassCanBlockNeedsANewPasswordToComeBackAndASetPasswordKeepsItBlocked()
        {
            string caller = await Login(new[] { AdminScopes.UsersWrite });
            Guid account = WebsiteAccount("a-long-address-" + Guid.NewGuid().ToString("N") + "@example.org");   // longer than the salt column

            await Call(HttpMethod.Post, UserPath(account, "/block"), caller, new { });
            Assert.That(Row(account)["passwordHash"], Is.EqualTo("NoPass"), "the only hash is overwritten");

            (HttpStatusCode status, JsonElement refused) = await Call(HttpMethod.Post, UserPath(account, "/unblock"), caller, new { });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), refused.GetRawText());
            Assert.That(Error(refused), Is.EqualTo("password_required"));
            Assert.That(Row(account)["passwordHash"], Is.EqualTo("NoPass"), "nothing was written");

            (status, JsonElement set) = await Call(HttpMethod.Put, UserPath(account, "/password"), caller, new { password = "a replacement password" });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), set.GetRawText());
            Assert.That(set.GetProperty("state").GetString(), Is.EqualTo("blocked"), "a password change is never a way to unblock");
            Assert.That(ViewerLogin(account, "a replacement password"), Is.EqualTo(PasswordOutcome.Blocked));

            (status, JsonElement unblocked) = await Call(HttpMethod.Post, UserPath(account, "/unblock"), caller, new { });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), unblocked.GetRawText());
            Assert.That(ViewerLogin(account, "a replacement password"), Is.EqualTo(PasswordOutcome.Accepted));
            Assert.That(ViewerLogin(account, Password), Is.EqualTo(PasswordOutcome.Rejected));
        }

        [Test]
        public async Task ASetPasswordOnAnAccountTheWebsiteBlockedBySaltKeepsTheBlock()
        {
            string caller = await Login(new[] { AdminScopes.UsersWrite });
            Guid account = WebsiteAccount();
            Sql("UPDATE users SET passwordSalt = email WHERE UUID = @id", ("@id", account.ToString()));

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Put, UserPath(account, "/password"), caller, new { password = "a replacement password" });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("state").GetString(), Is.EqualTo("blocked"));
            Assert.That(ViewerLogin(account, "a replacement password"), Is.EqualTo(PasswordOutcome.Blocked));
            await Call(HttpMethod.Post, UserPath(account, "/unblock"), caller, new { });
            Assert.That(ViewerLogin(account, "a replacement password"), Is.EqualTo(PasswordOutcome.Accepted));
        }

        [Test]
        public async Task ADeleteKeepsEveryRowAndTheNameBlocksForGoodReplacesTheEmailAndEndsTheTokens()
        {
            string caller = await Login(new[] { AdminScopes.UsersWrite, AdminScopes.UsersRead });
            string last = UniqueName();
            Guid account = await Create(caller, "Api", last, "delete-me@example.org");
            string token = (await Issue(account, PrincipalKind.User, new[] { AdminScopes.RegionsRead })).Token;
            int folders = UserFolders(account).Count;

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Delete, UserPath(account), caller);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(body.GetProperty("revocation").GetString(), Is.EqualTo("applied"));
            Assert.That(await IsValid(token), Is.False);
            Dictionary<string, string> row = Row(account);
            Assert.That(row["passwordHash"], Is.EqualTo("NoPass"));
            Assert.That(row["passwordHash2"], Is.Null, "no credential survives");
            Assert.That(row["email"], Is.EqualTo(AccountRules.DeletedEmail(account)));
            Assert.That(row["username"], Is.EqualTo("Api"), "the row and the name are kept");
            Assert.That(UserFolders(account), Has.Count.EqualTo(folders), "and the account's other rows");
            Assert.That(ViewerLogin(account, Password), Is.EqualTo(PasswordOutcome.Blocked));
            (_, JsonElement view) = await Call(HttpMethod.Get, UserPath(account), caller);
            Assert.That(view.GetProperty("state").GetString(), Is.EqualTo("blocked"));
            Assert.That(view.GetRawText(), Does.Not.Contain("delete-me@example.org"));

            (status, JsonElement taken) = await Call(HttpMethod.Post, "/v1/users", caller, new { firstName = "Api", lastName = last, password = Password });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), "the name stays taken");
            Assert.That(Error(taken), Is.EqualTo("name_taken"));

            (status, JsonElement unblock) = await Call(HttpMethod.Post, UserPath(account, "/unblock"), caller, new { });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), "a deleted account does not come back by unblocking alone");
            Assert.That(Error(unblock), Is.EqualTo("password_required"));

            (status, JsonElement again) = await Call(HttpMethod.Delete, UserPath(account), caller);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(again.GetProperty("changed").GetBoolean(), Is.False, "deleting twice changes nothing");
        }

        // ---- the last holder ----

        /// <summary>Makes <paramref name="only"/> the one account that holds the scope (and the reserve and every other holder lose it); the test puts the reserve back.</summary>
        private void MakeTheOnlyHolder(string scope, Guid only)
        {
            Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", scope));
            m_access.Grant(only, new[] { scope, AdminScopes.AuthLogin }, MySQLAdminAccess.NobodyGranted, null);   // a holder is an account that can log in
        }

        private const string AuthenticateScope = "users:authenticate";

        /// <summary>The scopes <c>last_holder</c> guards: every scope an account may hold but the ones granted one by one (ADR 0052 point 3).</summary>
        public static IEnumerable<string> EveryScope()
        {
            return AllScopes.Where(s => s != AuthenticateScope);
        }

        [Test]
        public async Task TheLastHolderOfTheScopeGrantedOneByOneCanBeBlockedAndThenDeleted()
        {
            Guid first = await Create(await Service(new[] { AdminScopes.UsersWrite }));
            Guid second = await Create(await Service(new[] { AdminScopes.UsersWrite }));
            try
            {
                string caller = (await Issue(m_reserve, PrincipalKind.User, AllScopes.Where(s => s != AdminScopes.AuthLogin))).Token;

                MakeTheOnlyHolder(AuthenticateScope, first);
                string token = (await Issue(first, PrincipalKind.User, new[] { AdminScopes.RegionsRead, AuthenticateScope })).Token;
                (HttpStatusCode status, JsonElement block) = await Call(HttpMethod.Post, UserPath(first, "/block"), caller, new { });
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "a website's account is blocked in an incident with no other holder: " + block.GetRawText());
                Assert.That(await IsValid(token), Is.False, "and its tokens are revoked as any block revokes them");

                MakeTheOnlyHolder(AuthenticateScope, second);
                (status, JsonElement delete) = await Call(HttpMethod.Delete, UserPath(second), caller);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "nor does a delete of the only holder need another: " + delete.GetRawText());
            }
            finally
            {
                m_access.Grant(m_reserve, AllScopes, MySQLAdminAccess.NobodyGranted, null);
            }
        }

        [TestCaseSource(nameof(EveryScope))]
        public async Task TheLastHolderOfAScopeCannotBeBlockedOrDeleted(string scope)
        {
            Guid only = await Create(await Service(new[] { AdminScopes.UsersWrite }));
            Guid blocked = await Create(await Service(new[] { AdminScopes.UsersWrite }));
            try
            {
                MakeTheOnlyHolder(scope, only);
                m_access.Grant(blocked, new[] { scope, AdminScopes.AuthLogin }, MySQLAdminAccess.NobodyGranted, null);
                Sql("UPDATE users SET passwordHash = 'NoPass' WHERE UUID = @id", ("@id", blocked.ToString()));   // a blocked holder does not count
                string caller = (await Issue(m_reserve, PrincipalKind.User, AllScopes.Where(s => s != AdminScopes.AuthLogin))).Token;
                string token = (await Issue(only, PrincipalKind.User, new[] { AdminScopes.RegionsRead })).Token;
                string before = Stored(only);

                (HttpStatusCode status, JsonElement block) = await Call(HttpMethod.Post, UserPath(only, "/block"), caller, new { });
                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), block.GetRawText());
                Assert.That(Error(block), Is.EqualTo("last_holder"));
                Assert.That(block.GetProperty("message").GetString(), Does.Contain(scope), "the answer names the scope that would be left");

                (status, JsonElement delete) = await Call(HttpMethod.Delete, UserPath(only), caller);
                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), delete.GetRawText());
                Assert.That(Error(delete), Is.EqualTo("last_holder"));

                Assert.That(Stored(only), Is.EqualTo(before), "nothing was written");
                Assert.That(await IsValid(token), Is.True, "and nothing was revoked");
                Assert.That(Held(only), Is.EquivalentTo(new[] { scope, AdminScopes.AuthLogin }.Distinct()));

                // Someone who counts holds it too: the same block goes through.
                m_access.Grant(m_reserve, new[] { scope }, MySQLAdminAccess.NobodyGranted, null);
                (status, JsonElement allowed) = await Call(HttpMethod.Post, UserPath(only, "/block"), caller, new { });
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), allowed.GetRawText());
                Assert.That(await IsValid(token), Is.False);
            }
            finally
            {
                m_access.Grant(m_reserve, AllScopes, MySQLAdminAccess.NobodyGranted, null);
            }
        }

        [Test]
        public async Task AnAccountThatIsNotAHolderIsBlockedFreelyEvenWhenItIsTheOnlyOneHoldingAScope()
        {
            // It holds the scope but cannot log in (no auth:login), so it is not a holder: blocking it takes nothing from anyone.
            string scope = AdminScopes.UsersRead;
            Guid account = await Create(await Service(new[] { AdminScopes.UsersWrite }));
            try
            {
                Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", scope));
                m_access.Grant(account, new[] { scope }, MySQLAdminAccess.NobodyGranted, null);
                string caller = (await Issue(m_reserve, PrincipalKind.User, AllScopes.Where(s => s != AdminScopes.AuthLogin))).Token;

                (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Post, UserPath(account, "/block"), caller, new { });

                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            }
            finally
            {
                m_access.Grant(m_reserve, AllScopes, MySQLAdminAccess.NobodyGranted, null);
            }
        }

        [Test]
        public async Task ABlockAndARemovalAtOnceCannotBothLeaveTheScopeWithNoHolder()
        {
            // ADR 0036's documented gap: a removal of one holder's scope and a block of the other holder at once could both pass, because blocking wrote users and not
            // the rows the removal locked. Now the block takes the same locks in the same order, so exactly one of them wins.
            string scope = AdminScopes.RegionsWrite;
            string caller = (await Issue(m_reserve, PrincipalKind.User, AllScopes.Where(s => s != AdminScopes.AuthLogin))).Token;
            try
            {
                for (int round = 0; round < 8; round++)
                {
                    Guid a = await Create(await Service(new[] { AdminScopes.UsersWrite }));
                    Guid b = await Create(await Service(new[] { AdminScopes.UsersWrite }));
                    Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", scope));
                    m_access.Grant(a, new[] { scope, AdminScopes.AuthLogin }, MySQLAdminAccess.NobodyGranted, null);
                    m_access.Grant(b, new[] { scope, AdminScopes.AuthLogin }, MySQLAdminAccess.NobodyGranted, null);

                    Task<(HttpStatusCode Status, JsonElement Body)> removeA = Call(HttpMethod.Delete, UserPath(a, "/scopes/" + scope), caller);
                    Task<(HttpStatusCode Status, JsonElement Body)> blockB = Call(HttpMethod.Post, UserPath(b, "/block"), caller, new { });
                    HttpStatusCode[] statuses = (await Task.WhenAll(removeA, blockB)).Select(r => r.Status).ToArray();

                    Assert.That(statuses.Count(s => s == HttpStatusCode.OK), Is.EqualTo(1), "round " + round + ": " + String.Join(", ", statuses));
                    Assert.That(statuses.Count(s => s == HttpStatusCode.Conflict), Is.EqualTo(1), "round " + round + ": " + String.Join(", ", statuses));
                    Assert.That(m_access.CountHolders(scope), Is.EqualTo(1), "round " + round + ": one holder that counts is left");
                }
            }
            finally
            {
                m_access.Grant(m_reserve, AllScopes, MySQLAdminAccess.NobodyGranted, null);
            }
        }

        [Test]
        public async Task TwoBlocksAtOnceCannotBothLeaveTheScopeWithNoHolder()
        {
            string scope = AdminScopes.RegionsWrite;
            string caller = (await Issue(m_reserve, PrincipalKind.User, AllScopes.Where(s => s != AdminScopes.AuthLogin))).Token;
            try
            {
                for (int round = 0; round < 8; round++)
                {
                    Guid a = await Create(await Service(new[] { AdminScopes.UsersWrite }));
                    Guid b = await Create(await Service(new[] { AdminScopes.UsersWrite }));
                    Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", scope));
                    m_access.Grant(a, new[] { scope, AdminScopes.AuthLogin }, MySQLAdminAccess.NobodyGranted, null);
                    m_access.Grant(b, new[] { scope, AdminScopes.AuthLogin }, MySQLAdminAccess.NobodyGranted, null);

                    Task<(HttpStatusCode Status, JsonElement Body)> blockA = Call(HttpMethod.Post, UserPath(a, "/block"), caller, new { });
                    Task<(HttpStatusCode Status, JsonElement Body)> deleteB = Call(HttpMethod.Delete, UserPath(b), caller);
                    HttpStatusCode[] statuses = (await Task.WhenAll(blockA, deleteB)).Select(r => r.Status).ToArray();

                    Assert.That(statuses.Count(s => s == HttpStatusCode.OK), Is.EqualTo(1), "round " + round + ": " + String.Join(", ", statuses));
                    Assert.That(statuses.Count(s => s == HttpStatusCode.Conflict), Is.EqualTo(1), "round " + round + ": " + String.Join(", ", statuses));
                    Assert.That(m_access.CountHolders(scope), Is.EqualTo(1), "round " + round);
                }
            }
            finally
            {
                m_access.Grant(m_reserve, AllScopes, MySQLAdminAccess.NobodyGranted, null);
            }
        }

        // ---- blocks, unblocks and password changes under concurrency ----

        private static string NewMd5(string password)
        {
            return WebsiteAccountTests.WebsiteHash(password, "");
        }

        [Test]
        public async Task ABlockNeverBringsBackAPasswordTheWebsiteReplacedAfterTheUpgrade()
        {
            // The website resets the password after the account was upgraded: a new legacy hash, the Argon2id columns stale. NoPass over that and an unblock that copied the
            // marker back would make the OLD password work again.
            string caller = await Login(new[] { AdminScopes.UsersWrite });
            foreach (string email in new string[] { null, "a-long-address-" + Guid.NewGuid().ToString("N") + "@example.org" })
            {
                Guid account = WebsiteAccount(email);
                Assert.That(ViewerLogin(account, Password), Is.EqualTo(PasswordOutcome.Accepted), "the first login upgrades it");
                Sql("UPDATE users SET passwordHash = @h, passwordSalt = '' WHERE UUID = @id", ("@h", NewMd5("the websites new password")), ("@id", account.ToString()));

                (HttpStatusCode status, _) = await Call(HttpMethod.Post, UserPath(account, "/block"), caller, new { });
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
                (status, JsonElement unblock) = await Call(HttpMethod.Post, UserPath(account, "/unblock"), caller, new { });

                Assert.That(ViewerLogin(account, Password), Is.EqualTo(PasswordOutcome.Rejected).Or.EqualTo(PasswordOutcome.Blocked),
                    "the old password must not come back (" + (email == null ? "short" : "long") + " email): " + unblock.GetRawText());
                if (email == null)
                {
                    Assert.That(status, Is.EqualTo(HttpStatusCode.OK), unblock.GetRawText());
                    Assert.That(ViewerLogin(account, "the websites new password"), Is.EqualTo(PasswordOutcome.Accepted), "the current password was never lost");
                }
                else
                {
                    Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), "the only current hash was overwritten: a password is needed");
                    Assert.That(Error(unblock), Is.EqualTo("password_required"));
                    Dictionary<string, string> row = Row(account);
                    Assert.That(row["passwordHash2"], Is.Null.Or.Empty);
                    Assert.That(row["passwordMarker"], Is.Null.Or.Empty);
                }
            }
        }

        [Test]
        public async Task APasswordOfAGodAvatarIsNotSetThroughTheApiButTheAccountCanBeBlockedAndUnblocked()
        {
            // The users:write scope must not become a working login to an in-world god.
            string last = WebsiteAccountTests.UniqueSurname();
            Guid god = WebsiteAccountTests.RegisterLikeTheWebsite("God", last, Password, "god-" + last + "@example.org", 250).Guid;
            string caller = await Login(new[] { AdminScopes.UsersWrite });
            string token = (await Issue(god, PrincipalKind.User, new[] { AdminScopes.RegionsRead })).Token;
            string before = Stored(god);

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Put, UserPath(god, "/password"), caller, new { password = "a takeover password" });

            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("forbidden"));
            Assert.That(body.GetProperty("message").GetString(), Does.Contain("god level").And.Contain("server"));
            Assert.That(Stored(god), Is.EqualTo(before), "nothing was written");
            Assert.That(await IsValid(token), Is.True, "and nothing was revoked");
            Assert.That(ViewerLogin(god, Password), Is.EqualTo(PasswordOutcome.Accepted));
            Assert.That(m_log.Text(), Does.Contain("outcome refused: in-world god account"));

            (status, _) = await Call(HttpMethod.Post, UserPath(god, "/block"), caller, new { });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "blocking keeps a god out, and takes nothing over");
            (status, _) = await Call(HttpMethod.Post, UserPath(god, "/unblock"), caller, new { });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(ViewerLogin(god, Password), Is.EqualTo(PasswordOutcome.Accepted), "the god's own password is as it was");
        }

        [Test]
        public async Task TheStoreRefusesATakeoverWhenTheCallerLacksUsersWriteItselfWhichTheRoutesScopeCheckHidesFromTheTable()
        {
            // For a target that holds users:write, the HTTP table's caller cannot reach the handler without it, so the storage rule is tested directly.
            MySQLAdminAccounts accounts = new MySQLAdminAccounts(HalcyonDatabase.CoreConnectionString);
            Guid target = await Create(await Service(new[] { AdminScopes.UsersWrite }));
            m_access.Grant(target, new[] { AdminScopes.AuthLogin, AdminScopes.UsersWrite }, MySQLAdminAccess.NobodyGranted, null);
            string[] held = AllScopes.Where(s => s != AdminScopes.UsersWrite).ToArray();
            m_users.Passwords.HashNewPassword("a new password", out string phc, out string placeholder);
            string before = Stored(target);

            Assert.That(accounts.SetPassword(target, held, phc, placeholder).Outcome, Is.EqualTo(AccountOutcome.Escalation));
            Assert.That(accounts.Block(target, held).Outcome, Is.EqualTo(AccountOutcome.Escalation));
            Assert.That(accounts.Unblock(target, held).Outcome, Is.EqualTo(AccountOutcome.Escalation));
            Assert.That(accounts.SoftDelete(target, held).Outcome, Is.EqualTo(AccountOutcome.Escalation));
            Assert.That(accounts.SetPassword(target, held, phc, placeholder).Lacking, Is.EqualTo(new[] { AdminScopes.UsersWrite }));
            Assert.That(Stored(target), Is.EqualTo(before), "nothing was written");
            Assert.That(accounts.Block(target, AllScopes).Outcome, Is.EqualTo(AccountOutcome.Done), "with the scope it goes through");
        }

        [Test]
        public async Task AScopeGrantedWhileATakeoverCheckRunsIsSeenByTheCheck()
        {
            // The check reads the target's grants under lock. Hold those rows in a second connection: the write must wait, and when the second connection grants a scope the
            // caller lacks and commits, the write must see it and refuse.
            MySQLAdminAccounts accounts = new MySQLAdminAccounts(HalcyonDatabase.CoreConnectionString);
            Guid target = await Create(await Service(new[] { AdminScopes.UsersWrite }));
            m_access.Grant(target, new[] { AdminScopes.RegionsRead }, MySQLAdminAccess.NobodyGranted, null);
            string[] held = AllScopes.Where(s => s != AdminScopes.GridWrite).ToArray();
            m_users.Passwords.HashNewPassword("a new password", out string phc, out string placeholder);
            string before = Stored(target);

            using (MySqlConnection other = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                other.Open();
                using (MySqlTransaction transaction = other.BeginTransaction())
                {
                    using (MySqlCommand hold = new MySqlCommand("SELECT scope FROM adminapi_account_scopes WHERE userId = @u FOR UPDATE", other, transaction))
                    {
                        hold.Parameters.AddWithValue("@u", target.ToString());
                        using (MySqlDataReader reader = hold.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                            }
                        }
                    }

                    // The other request has granted a scope the caller lacks, and not yet committed it.
                    using (MySqlCommand grant = new MySqlCommand(
                        "INSERT INTO adminapi_account_scopes (userId, scope, granted, grantedBy, via) VALUES (@u, 'grid:write', UTC_TIMESTAMP(), @g, NULL)", other, transaction))
                    {
                        grant.Parameters.AddWithValue("@u", target.ToString());
                        grant.Parameters.AddWithValue("@g", Guid.Empty.ToString());
                        grant.ExecuteNonQuery();
                    }

                    Task<AccountChange> write = Task.Run(() => accounts.SetPassword(target, held, phc, placeholder));
                    await Task.Delay(1500);
                    Assert.That(write.IsCompleted, Is.False, "the check waits for the rows another request holds (a read that did not lock would not see the uncommitted grant and would finish)");

                    transaction.Commit();
                    Assert.That(await Task.WhenAny(write, Task.Delay(30000)), Is.SameAs(write), "and goes on once they are released");
                    AccountChange result = await write;

                    Assert.That(result.Outcome, Is.EqualTo(AccountOutcome.Escalation), "seeing the scope that arrived");
                    Assert.That(result.Lacking, Is.EqualTo(new[] { AdminScopes.GridWrite }));
                }
            }

            Assert.That(Stored(target), Is.EqualTo(before), "nothing was written");
        }

        [Test]
        public async Task APasswordChangeAndABlockOfTheSameAccountAtOnceBothSucceedWithoutAServerErrorAndLeaveItBlockedWithTheNewPassword()
        {
            // Twenty rounds. Every write takes the auth:login rows first, so none can wait for another in a cycle; whichever goes first, the account ends blocked and an unblock gives back the NEW password.
            string caller = await Login(AllScopes.Where(sc => sc != AdminScopes.AuthLogin));
            for (int round = 0; round < 20; round++)
            {
                Guid account = await Create(caller);
                string password = "the round " + round + " password";

                Task<(HttpStatusCode Status, JsonElement Body)> set = Call(HttpMethod.Put, UserPath(account, "/password"), caller, new { password });
                Task<(HttpStatusCode Status, JsonElement Body)> block = Call(HttpMethod.Post, UserPath(account, "/block"), caller, new { });
                (HttpStatusCode Status, JsonElement Body)[] results = await Task.WhenAll(set, block);

                Assert.That(results.Select(r => r.Status), Is.All.EqualTo(HttpStatusCode.OK), "round " + round + ": " + String.Join(" ", results.Select(r => r.Body.GetRawText())));
                Assert.That(ViewerLogin(account, password), Is.EqualTo(PasswordOutcome.Blocked), "round " + round);
                (HttpStatusCode status, JsonElement unblock) = await Call(HttpMethod.Post, UserPath(account, "/unblock"), caller, new { });
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "round " + round + ": " + unblock.GetRawText());
                Assert.That(ViewerLogin(account, password), Is.EqualTo(PasswordOutcome.Accepted), "round " + round + ": the new password");
                Assert.That(ViewerLogin(account, Password), Is.EqualTo(PasswordOutcome.Rejected), "round " + round + ": not the old one");
            }
        }

        [Test]
        public async Task AProfileThisProcessCachedIsForgottenAfterEveryAccountChange()
        {
            // A region (and a user server with profile_cache_seconds) keeps profiles; a change made behind the cache must not be hidden by it.
            string caller = await Login(new[] { AdminScopes.UsersWrite });
            Guid account = await Create(caller, "Api", UniqueName(), "cached@example.org");
            UUID id = new UUID(account);

            Assert.That(m_users.GetUserProfile(id).Email, Is.EqualTo("cached@example.org"), "now cached");
            await Call(HttpMethod.Put, UserPath(account, "/password"), caller, new { password = "a changed password" });
            Assert.That(m_users.GetUserProfile(id).PasswordHash2, Is.EqualTo(Row(account)["passwordHash2"]), "after a password change");

            await Call(HttpMethod.Post, UserPath(account, "/block"), caller, new { });
            Assert.That(m_users.GetUserProfile(id).PasswordHash, Is.EqualTo("NoPass"), "after a block");
            await Call(HttpMethod.Post, UserPath(account, "/unblock"), caller, new { });
            Assert.That(m_users.GetUserProfile(id).PasswordHash, Is.Not.EqualTo("NoPass"), "after an unblock");

            await Call(HttpMethod.Delete, UserPath(account), caller);
            Assert.That(m_users.GetUserProfile(id).Email, Is.EqualTo(AccountRules.DeletedEmail(account)), "after a delete");
        }

        [Test]
        public async Task AProfileSavedFromACopyReadBeforeADeleteDoesNotWriteTheOldEmailBack()
        {
            string caller = await Login(new[] { AdminScopes.UsersWrite });
            Guid account = await Create(caller, "Api", UniqueName(), "stale@example.org");
            UserProfileData stale = m_data.GetUserByUUID(new UUID(account));
            await Call(HttpMethod.Delete, UserPath(account), caller);

            m_data.UpdateUserProfile(stale, UserProfileFields.All);   // what a log-off of a resident who was online does

            Assert.That(Row(account)["email"], Is.EqualTo(AccountRules.DeletedEmail(account)));

            // A live account still saves its email as it always did.
            Guid live = await Create(caller, "Api", UniqueName(), "before@example.org");
            UserProfileData profile = m_data.GetUserByUUID(new UUID(live));
            profile.Email = "after@example.org";
            m_data.UpdateUserProfile(profile, UserProfileFields.All);
            Assert.That(Row(live)["email"], Is.EqualTo("after@example.org"));
        }

        // ---- throttling, audit and the log ----

        [Test]
        public async Task ACreatedAccountsLoginIsThrottledByNameLikeAnyOther()
        {
            string last = UniqueName();
            Guid account = await Create(await Login(new[] { AdminScopes.UsersWrite }), "Api", last);
            m_access.Grant(account, new[] { AdminScopes.AuthLogin }, MySQLAdminAccess.NobodyGranted, null);

            HttpStatusCode[] statuses = new HttpStatusCode[12];
            for (int i = 0; i < statuses.Length; i++)
                statuses[i] = (await Call(HttpMethod.Post, "/v1/auth/login", null, new { name = "Api " + last, password = "wrong password " + i })).Status;

            Assert.That(statuses, Does.Contain(HttpStatusCode.TooManyRequests), String.Join(", ", statuses));
            (HttpStatusCode status, _) = await Call(HttpMethod.Post, "/v1/auth/login", null, new { name = "Api " + last, password = Password });
            Assert.That(status, Is.EqualTo(HttpStatusCode.TooManyRequests), "even the right password, until the window passes");
        }

        [Test]
        public async Task EveryChangeIsOneAuditLineThatNamesTheCallerAndTheAccountByIdAndNothingElse()
        {
            string caller = await Login(new[] { AdminScopes.UsersWrite });
            string last = UniqueName();
            Guid account = await Create(caller, "Api", last, "audit-line@example.org");
            await Call(HttpMethod.Put, UserPath(account, "/password"), caller, new { password = "an audited password" });
            await Call(HttpMethod.Post, UserPath(account, "/block"), caller, new { });
            await Call(HttpMethod.Post, UserPath(account, "/unblock"), caller, new { });
            await Call(HttpMethod.Delete, UserPath(account), caller);

            string[] lines = m_log.Text().Split('\n').Where(l => l.Contains("[ADMIN API]") && l.Contains("target " + account)).ToArray();

            foreach (string op in new[] { "user.password", "user.block", "user.unblock", "user.delete" })
                Assert.That(lines.Count(l => l.Contains(" op " + op + " ")), Is.EqualTo(1), op);
            Assert.That(m_log.Text(), Does.Contain(" op user.create target " + account));
            Assert.That(String.Join("\n", lines), Does.Not.Contain(last).And.Not.Contain("audit-line@example.org").And.Not.Contain("an audited password"));
            Assert.That(m_log.Text(), Does.Not.Contain(Password).And.Not.Contain("an audited password").And.Not.Contain("audit-line@example.org").And.Not.Contain("$argon2"));
        }
    }
}
