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
using Halcyon.AdminApi.Regions;
using Halcyon.AdminApi.Tokens;
using Halcyon.Configuration;
using Halcyon.Data.Inventory.MySQL;
using Halcyon.Security;
using Halcyon.ServiceHost.Tests.Contract;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.RegionLoader.AdminApi;
using Halcyon.Framework.RegionLoader.Web;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The region definition routes of <c>/v1/regions</c> (ADR 0020 point 2, handoff brief 11 stage 2) over the real core database (core upgrade 8) and an in-process listener,
    /// served by the same hosting callback the user server uses (<see cref="AdminApiHosting.AccessGroups"/>): create, read, search, update and
    /// delete a definition; the three collision rules (name, location, external host and UDP port) including two requests at once; <c>by-port</c>, as JSON and as the website
    /// toolkit's region XML, for a login's token and for a <c>region:self</c> token that reads its own port only; making and revoking that token; and the two loaders reading
    /// the API (<c>region_info_source = "adminapi"</c> and the web loader with its header).
    /// </summary>
    [TestFixture]
    public class AdminApiRegionRoutesTests
    {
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

        private LogCapture m_log;
        private MemoryTokenStore m_store;
        private AdminApiServer m_server;
        private HttpClient m_http;
        private TokenStorePrincipalInvalidator m_invalidator;
        private MySQLRegionDefinitions m_definitions;
        private string m_url;

        private static readonly Guid Maker = Guid.NewGuid();

        /// <summary>An owner the routes accept: they do not look the account up (a region whose owner is not an account fails when its simulator starts, not here).</summary>
        private static readonly Guid Owner = Guid.Parse("0a0a0a0a-0000-4000-8000-0000000000aa");
        private readonly List<Guid> m_created = new List<Guid>();
        private string m_admin;
        private string m_reader;
        private string m_writer;

        [OneTimeSetUp]
        public async Task StartTheApi()
        {
            m_log = new LogCapture();
            MySQLUserData data = new MySQLUserData();
            data.Initialize(HalcyonDatabase.CoreConnectionString);
            TestUsers users = new TestUsers(data);
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(new InventoryProviders(new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString)));
            m_store = new MemoryTokenStore();
            m_definitions = new MySQLRegionDefinitions(HalcyonDatabase.CoreConnectionString);

            AdminAccounts accounts = AdminAccounts.From(users, null, AdminApiHosting.GrantsFrom(HalcyonDatabase.CoreConnectionString));
            AdminApiSettings settings = new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" };
            AdminLogin login = new AdminLogin(accounts, settings) { FailureFloor = TimeSpan.Zero };

            List<AdminApiRouteGroup> groups = new List<AdminApiRouteGroup> { AuthRoutes.Group(login), TokenRoutes.Group() };
            groups.AddRange(AdminApiHosting.AccessGroups(accounts, HalcyonDatabase.CoreConnectionString, users));
            m_server = new AdminApiServer(settings, groups, null, m_store);
            m_server.Start();

            m_invalidator = new TokenStorePrincipalInvalidator(m_store);
            PrincipalInvalidation.Current = m_invalidator;

            m_url = m_server.Addresses.First();
            m_http = new HttpClient { BaseAddress = new Uri(m_url), Timeout = TimeSpan.FromSeconds(60) };

            m_admin = await ServiceToken(AdminScopes.RegionsRead, AdminScopes.RegionsWrite, AdminScopes.TokensAdmin);
            m_reader = await ServiceToken(AdminScopes.RegionsRead);
            m_writer = await ServiceToken(AdminScopes.RegionsWrite);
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

        [TearDown]
        public void RemoveWhatTheTestMade()
        {
            foreach (Guid id in m_created)
                m_definitions.Delete(id);
            m_created.Clear();
        }

        // ---- helpers ----

        private async Task<string> ServiceToken(params string[] scopes)
        {
            IssuedToken issued = await m_store.CreateAsync(new NewPrincipal { Kind = PrincipalKind.Service, UserId = Maker, UserName = "Region Maker", Scopes = scopes, Label = "test" });
            return issued.Token;
        }

        private async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> Call(HttpMethod method, string path, string token, object json = null)
        {
            using HttpRequestMessage request = new HttpRequestMessage(method, path);
            if (token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (json != null)
                request.Content = JsonContent.Create(json);
            HttpResponseMessage response = await m_http.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            JsonElement body = default;
            if (text.StartsWith("{") || text.StartsWith("["))
                body = JsonDocument.Parse(text).RootElement.Clone();
            return (response.StatusCode, body, response);
        }

        private static readonly Random s_random = new Random();
        private static int s_counter = s_random.Next(2000, 500000);

        private sealed record Fresh(string Name, uint X, uint Y, int UdpPort, int HttpPort, string Host)
        {
            public Guid SharedId { get; } = Guid.NewGuid();
        }

        /// <summary>Values no other test (and no earlier run: the database is shared) uses, so a test sees only the collisions it makes.</summary>
        private static Fresh NewValues()
        {
            int n = System.Threading.Interlocked.Increment(ref s_counter);
            return new Fresh("Rg" + Guid.NewGuid().ToString("N").Substring(0, 10), (uint)n, (uint)(n % 1000 + 3000), 20000 + n % 40000, 20000 + (n * 7) % 40000, "h" + n + ".example.org");
        }

        private object Body(Fresh v, Guid? id = null, bool? enabled = null, string name = null, uint? x = null, uint? y = null, int? port = null, string host = null, int? httpPort = null)
        {
            Dictionary<string, object> body = new Dictionary<string, object>
            {
                ["name"] = name ?? v.Name,
                ["locationX"] = x ?? v.X,
                ["locationY"] = y ?? v.Y,
                ["internalPort"] = port ?? v.UdpPort,
                ["externalHost"] = host ?? v.Host,
                ["httpPort"] = httpPort ?? v.HttpPort,
                ["ownerId"] = Owner,
            };
            if (id != null)
                body["id"] = id.Value;
            if (enabled != null)
                body["enabled"] = enabled.Value;
            return body;
        }

        private async Task<Guid> Create(Fresh v, Guid? id = null, bool? enabled = null, string name = null, uint? x = null, uint? y = null, int? port = null, string host = null, int? httpPort = null)
        {
            (HttpStatusCode status, JsonElement body, _) = await Call(HttpMethod.Post, "/v1/regions", m_admin, Body(v, id, enabled, name, x, y, port, host, httpPort));
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), body.ToString());
            Guid created = body.GetProperty("id").GetGuid();
            m_created.Add(created);
            return created;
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

        private static async Task<string> Error(HttpResponseMessage response)
        {
            using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return body.RootElement.GetProperty("error").GetString();
        }

        // ---- create, read, update, delete ----

        [Test]
        public async Task ADefinitionIsCreatedReadUpdatedAndDeleted()
        {
            Fresh v = NewValues();
            (HttpStatusCode status, JsonElement created, HttpResponseMessage response) = await Call(HttpMethod.Post, "/v1/regions", m_admin, new
            {
                name = v.Name, locationX = v.X, locationY = v.Y, internalPort = v.UdpPort, externalHost = v.Host, ownerId = Owner,
            });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), created.ToString());
            Guid id = created.GetProperty("id").GetGuid();
            m_created.Add(id);
            Assert.That(id, Is.Not.EqualTo(Guid.Empty), "a random id when none is given");
            Assert.That(response.Headers.Location.ToString(), Is.EqualTo("/v1/regions/" + id.ToString("D")));

            // The defaults: the http port is the UDP port (the one number most grids use for both), bound to every address, enabled, no limits.
            Assert.That(created.GetProperty("name").GetString(), Is.EqualTo(v.Name));
            Assert.That(created.GetProperty("httpPort").GetInt32(), Is.EqualTo(v.UdpPort));
            Assert.That(created.GetProperty("internalAddress").GetString(), Is.EqualTo("0.0.0.0"));
            Assert.That(created.GetProperty("enabled").GetBoolean(), Is.True);
            Assert.That(created.GetProperty("ownerId").GetGuid(), Is.EqualTo(Owner));
            Assert.That(created.GetProperty("nonphysicalPrimMax").GetInt32(), Is.Zero);
            Assert.That(created.GetProperty("primLimit").GetInt32(), Is.Zero);
            Assert.That(created.GetProperty("allowAlternatePorts").GetBoolean(), Is.False);
            Assert.That(created.GetProperty("outsideIp").GetString(), Is.Empty);
            Assert.That(created.GetProperty("created").GetDateTimeOffset(), Is.EqualTo(DateTimeOffset.UtcNow).Within(TimeSpan.FromMinutes(2)));
            Assert.That(created.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[]
            {
                "id", "name", "locationX", "locationY", "internalAddress", "internalPort", "externalHost", "httpPort", "allowAlternatePorts", "ownerId", "nonphysicalPrimMax", "primLimit", "physicalPrimMax",
                "clampPrimSize", "product", "access", "outsideIp", "enabled", "created", "updated",
            }), "no estate, no status");

            (status, JsonElement read, _) = await Call(HttpMethod.Get, "/v1/regions/" + id, m_reader);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(read.GetRawText(), Is.EqualTo(created.GetRawText()));

            // An update changes the fields given and leaves the rest.
            Guid owner = Guid.NewGuid();
            (status, JsonElement updated, _) = await Call(HttpMethod.Put, "/v1/regions/" + id, m_admin, new
            {
                externalHost = "moved." + v.Host, ownerId = owner, nonphysicalPrimMax = 1000, primLimit = 45000, physicalPrimMax = 10, clampPrimSize = true, product = 3, access = 1, outsideIp = "203.0.113.7",
                internalAddress = "10.1.2.3", allowAlternatePorts = true, httpPort = v.HttpPort,
            });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), updated.ToString());
            Assert.That(updated.GetProperty("name").GetString(), Is.EqualTo(v.Name), "left out: kept");
            Assert.That(updated.GetProperty("locationX").GetUInt32(), Is.EqualTo(v.X));
            Assert.That(updated.GetProperty("internalPort").GetInt32(), Is.EqualTo(v.UdpPort));
            Assert.That(updated.GetProperty("externalHost").GetString(), Is.EqualTo("moved." + v.Host));
            Assert.That(updated.GetProperty("ownerId").GetGuid(), Is.EqualTo(owner));
            Assert.That(updated.GetProperty("primLimit").GetInt32(), Is.EqualTo(45000), "the new name wins when both are sent");
            Assert.That(updated.GetProperty("nonphysicalPrimMax").GetInt32(), Is.EqualTo(45000), "and the old name reads the same number");
            Assert.That(updated.GetProperty("clampPrimSize").GetBoolean(), Is.True);
            Assert.That(updated.GetProperty("allowAlternatePorts").GetBoolean(), Is.True);
            Assert.That(updated.GetProperty("httpPort").GetInt32(), Is.EqualTo(v.HttpPort));
            Assert.That(updated.GetProperty("internalAddress").GetString(), Is.EqualTo("10.1.2.3"));
            Assert.That(updated.GetProperty("outsideIp").GetString(), Is.EqualTo("203.0.113.7"));
            Assert.That(updated.GetProperty("product").GetInt32(), Is.EqualTo(3));
            Assert.That(updated.GetProperty("access").GetInt32(), Is.EqualTo(1));
            Assert.That(updated.TryGetProperty("objectCapacity", out _), Is.False);
            Assert.That(updated.GetProperty("created").GetRawText(), Is.EqualTo(created.GetProperty("created").GetRawText()), "created does not change");

            // enabled is one field of its own: the way a region is kept offline across a restart (brief 43).
            (status, JsonElement disabled, _) = await Call(HttpMethod.Put, "/v1/regions/" + id, m_writer, new { enabled = false });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(disabled.GetProperty("enabled").GetBoolean(), Is.False);
            Assert.That(disabled.GetProperty("name").GetString(), Is.EqualTo(v.Name));
            Assert.That(Rows("SELECT CAST(enabled AS UNSIGNED) AS enabled FROM region_definitions WHERE id = @id", ("@id", id.ToString())).Single()["enabled"], Is.EqualTo("0"));

            (status, JsonElement deleted, _) = await Call(HttpMethod.Delete, "/v1/regions/" + id, m_writer);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(deleted.GetProperty("deleted").GetBoolean(), Is.True);
            Assert.That(deleted.GetProperty("note").GetString(), Does.Contain("running region keeps"));
            Assert.That(Rows("SELECT id FROM region_definitions WHERE id = @id", ("@id", id.ToString())), Is.Empty);

            foreach ((HttpMethod method, object body) in new (HttpMethod, object)[] { (HttpMethod.Get, null), (HttpMethod.Put, new { enabled = true }), (HttpMethod.Delete, null) })
            {
                (status, _, HttpResponseMessage gone) = await Call(method, "/v1/regions/" + id, m_admin, body);
                Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), method + " of a deleted definition");
                Assert.That(await Error(gone), Is.EqualTo("region_not_found"));
            }
        }

        [Test]
        public async Task ADefinitionMayKeepTheIdOfARegionThatExistsAndTheIdIsUniqueAndStaysPut()
        {
            Fresh v = NewValues();
            Guid existing = Guid.NewGuid();
            Guid id = await Create(v, existing);
            Assert.That(id, Is.EqualTo(existing), "the id the region's stored objects are filed under");

            Fresh other = NewValues();
            (HttpStatusCode status, _, HttpResponseMessage clash) = await Call(HttpMethod.Post, "/v1/regions", m_admin, Body(other, existing));
            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(await Error(clash), Is.EqualTo("region_exists"));
            Assert.That(Rows("SELECT name FROM region_definitions WHERE locX = @x AND locY = @y", ("@x", other.X), ("@y", other.Y)), Is.Empty, "nothing was written");
        }

        [Test]
        public async Task TheThreeCollisionRulesAreRefusedWithTheirOwnCodeAndNothingIsWritten()
        {
            Fresh v = NewValues();
            Guid id = await Create(v);

            // The collation ignores case and accents, so a name that differs only by them is the same name.
            (string Reason, string Code, Fresh With, Func<Fresh, object> Body)[] collisions =
            {
                ("the same name", "name_taken", NewValues(), f => Body(f, name: v.Name)),
                ("the same name in other letters", "name_taken", NewValues(), f => Body(f, name: v.Name.ToUpperInvariant())),
                ("the same location", "location_taken", NewValues(), f => Body(f, x: v.X, y: v.Y)),
                ("the same external host and UDP port", "port_taken", NewValues(), f => Body(f, host: v.Host, port: v.UdpPort)),
                ("the same external host in other letters and UDP port", "port_taken", NewValues(), f => Body(f, host: v.Host.ToUpperInvariant(), port: v.UdpPort)),
            };

            foreach ((string reason, string code, Fresh with, Func<Fresh, object> body) in collisions)
            {
                (HttpStatusCode status, _, HttpResponseMessage response) = await Call(HttpMethod.Post, "/v1/regions", m_admin, body(with));
                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), reason);
                Assert.That(await Error(response), Is.EqualTo(code), reason);
            }

            // Not collisions: the same UDP port on another host, the same location one step over, the same http port (a second region of one process).
            Guid second = await Create(NewValues(), host: "another." + v.Host, port: v.UdpPort);
            Guid third = await Create(NewValues(), httpPort: v.HttpPort);
            Assert.That(Rows("SELECT id FROM region_definitions WHERE id IN (@a, @b)", ("@a", second.ToString()), ("@b", third.ToString())), Has.Count.EqualTo(2));

            // An update that would collide is refused whole, whichever field collides; the row is as it was.
            Fresh w = NewValues();
            Guid mine = await Create(w);
            Dictionary<string, string> before = Rows("SELECT * FROM region_definitions WHERE id = @id", ("@id", mine.ToString())).Single();
            foreach ((object body, string code) in new (object, string)[]
            {
                (new { name = v.Name, ownerId = Guid.NewGuid() }, "name_taken"),
                (new { locationX = v.X, locationY = v.Y, ownerId = Guid.NewGuid() }, "location_taken"),
                (new { externalHost = v.Host, internalPort = v.UdpPort, ownerId = Guid.NewGuid() }, "port_taken"),
            })
            {
                (HttpStatusCode status, _, HttpResponseMessage response) = await Call(HttpMethod.Put, "/v1/regions/" + mine, m_admin, body);
                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), code);
                Assert.That(await Error(response), Is.EqualTo(code));
            }

            Assert.That(Rows("SELECT * FROM region_definitions WHERE id = @id", ("@id", mine.ToString())).Single(), Is.EqualTo(before), "nothing changed, not even the owner that rode along");

            // A definition does not collide with itself: it may be written again with its own values.
            (HttpStatusCode same, _, _) = await Call(HttpMethod.Put, "/v1/regions/" + id, m_admin, new { name = v.Name, locationX = v.X, locationY = v.Y });
            Assert.That(same, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task TwoCreatesOfTheSameRegionAtOnceCannotBothWinWhicheverKeyTheyShare()
        {
            for (int round = 0; round < 8; round++)
            {
                // Each pair is two requests that share exactly one thing and are otherwise different from each other and from every earlier request.
                (string Key, Func<Fresh, Fresh, Fresh, object> First, Func<Fresh, Fresh, Fresh, object> Second)[] pairs =
                {
                    ("name_taken", (v, a, b) => Body(a, name: v.Name), (v, a, b) => Body(b, name: v.Name)),
                    ("location_taken", (v, a, b) => Body(a, x: v.X, y: v.Y), (v, a, b) => Body(b, x: v.X, y: v.Y)),
                    ("port_taken", (v, a, b) => Body(a, host: v.Host, port: v.UdpPort), (v, a, b) => Body(b, host: v.Host, port: v.UdpPort)),
                    ("region_exists", (v, a, b) => Body(a, id: v.SharedId), (v, a, b) => Body(b, id: v.SharedId)),
                };

                foreach ((string key, var makeFirst, var makeSecond) in pairs)
                {
                    Fresh v = NewValues();
                    Fresh a = NewValues();
                    Fresh b = NewValues();
                    Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> one = Call(HttpMethod.Post, "/v1/regions", m_admin, makeFirst(v, a, b));
                    Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> two = Call(HttpMethod.Post, "/v1/regions", m_admin, makeSecond(v, a, b));
                    var results = await Task.WhenAll(one, two);
                    foreach (var result in results.Where(r => r.Status == HttpStatusCode.Created))
                        m_created.Add(result.Body.GetProperty("id").GetGuid());

                    Assert.That(results.Select(r => r.Status).OrderBy(s => s), Is.EqualTo(new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }), key + " in round " + round);
                    Assert.That(await Error(results.Single(r => r.Status == HttpStatusCode.Conflict).Response), Is.EqualTo(key));
                }
            }
        }

        // ---- search ----

        [Test]
        public async Task ASearchPagesByNameAndAPercentOrUnderscoreIsALetterNotAWildcard()
        {
            string stem = "Pg" + Guid.NewGuid().ToString("N").Substring(0, 6);
            for (int i = 0; i < 5; i++)
                await Create(NewValues(), name: stem + (char)('a' + i));
            await Create(NewValues(), name: stem + "%x");
            await Create(NewValues(), name: stem.Substring(0, 3) + "_" + stem.Substring(4));

            (HttpStatusCode status, JsonElement first, _) = await Call(HttpMethod.Get, "/v1/regions?name=" + stem + "&limit=2", m_reader);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(first.GetProperty("regions").EnumerateArray().Select(r => r.GetProperty("name").GetString()), Is.EqualTo(new[] { stem + "%x", stem + "a" }), "by name");
            Assert.That(first.GetProperty("limit").GetInt32(), Is.EqualTo(2));
            Assert.That(first.GetProperty("offset").GetInt32(), Is.Zero);
            Assert.That(first.GetProperty("next").GetInt32(), Is.EqualTo(2));

            (_, JsonElement last, _) = await Call(HttpMethod.Get, "/v1/regions?name=" + stem + "&limit=2&offset=4", m_reader);
            Assert.That(last.GetProperty("regions").EnumerateArray().Select(r => r.GetProperty("name").GetString()), Is.EqualTo(new[] { stem + "d", stem + "e" }));
            Assert.That(last.GetProperty("next").ValueKind, Is.EqualTo(JsonValueKind.Null), "the end");

            (_, JsonElement percent, _) = await Call(HttpMethod.Get, "/v1/regions?name=" + Uri.EscapeDataString(stem + "%"), m_reader);
            Assert.That(percent.GetProperty("regions").EnumerateArray().Select(r => r.GetProperty("name").GetString()), Is.EqualTo(new[] { stem + "%x" }), "% is a character of the name");

            (_, JsonElement underscore, _) = await Call(HttpMethod.Get, "/v1/regions?name=" + Uri.EscapeDataString(stem.Substring(0, 3) + "_"), m_reader);
            Assert.That(underscore.GetProperty("regions").GetArrayLength(), Is.EqualTo(1), "_ is a character of the name, not any one character");

            (_, JsonElement none, _) = await Call(HttpMethod.Get, "/v1/regions?name=" + stem + "zzz", m_reader);
            Assert.That(none.GetProperty("regions").GetArrayLength(), Is.Zero);
        }

        // ---- by-port ----

        [Test]
        public async Task AProcessReadsEveryDefinitionOfItsPortAndAnUnknownPortIsNotFound()
        {
            Fresh v = NewValues();
            Guid first = await Create(v);
            Guid second = await Create(NewValues(), httpPort: v.HttpPort, enabled: false, host: v.Host);
            await Create(NewValues(), host: "elsewhere." + v.Host, httpPort: v.HttpPort);

            (HttpStatusCode status, JsonElement body, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + v.HttpPort + "?host=" + v.Host, m_reader);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("port").GetInt32(), Is.EqualTo(v.HttpPort));
            Assert.That(body.GetProperty("regions").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).ToHashSet(), Is.EquivalentTo(new[] { first, second }),
                "the process's definitions, the disabled one too (it says so), none of the other host's");
            Assert.That(body.GetProperty("regions").EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == second).GetProperty("enabled").GetBoolean(), Is.False);

            (_, JsonElement everyHost, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + v.HttpPort, m_reader);
            Assert.That(everyHost.GetProperty("regions").GetArrayLength(), Is.EqualTo(3), "without a host, every host's: the loader refuses that unless the one host is named");

            (status, _, HttpResponseMessage unknown) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + (v.HttpPort == 65535 ? 65534 : 65535), m_reader);
            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(await Error(unknown), Is.EqualTo("region_not_found"));

            (status, _, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + v.HttpPort + "?host=nobody." + v.Host, m_reader);
            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), "no definition for that host on that port");
        }

        [Test]
        public async Task TheRegionXmlHasOnlyTheEnabledDefinitionsAndTheWebLoaderReadsItWithTheTokenInItsHeader()
        {
            Fresh v = NewValues();
            Guid owner = Guid.NewGuid();
            (HttpStatusCode created, JsonElement made, _) = await Call(HttpMethod.Post, "/v1/regions", m_admin, new Dictionary<string, object>
            {
                ["name"] = v.Name, ["locationX"] = v.X, ["locationY"] = v.Y, ["internalPort"] = v.UdpPort, ["externalHost"] = v.Host, ["httpPort"] = v.HttpPort, ["ownerId"] = owner,
                ["nonphysicalPrimMax"] = 15000, ["physicalPrimMax"] = 10, ["clampPrimSize"] = true, ["product"] = 1, ["internalAddress"] = "0.0.0.0",
            });
            Assert.That(created, Is.EqualTo(HttpStatusCode.Created), made.ToString());
            Guid id = made.GetProperty("id").GetGuid();
            m_created.Add(id);
            await Create(NewValues(), httpPort: v.HttpPort, enabled: false, host: v.Host);

            string path = "/v1/regions/by-port/" + v.HttpPort + "?format=regionxml&host=" + v.Host;
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, path))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", m_reader);
                using HttpResponseMessage response = await m_http.SendAsync(request);
                string xml = await response.Content.ReadAsStringAsync();
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), xml);
                Assert.That(response.Content.Headers.ContentType.MediaType, Is.EqualTo("text/xml"));
                Assert.That(xml, Does.StartWith("<Regions><Root><Config sim_UUID=\"" + id.ToString("D") + "\" sim_name=\"" + v.Name + "\""));
                Assert.That(xml.Split("<Root>").Length - 1, Is.EqualTo(1), "the disabled definition is not in the document: the legacy loader has no way to skip it");
            }

            // The web loader, pointed at the API, with the credential in its header setting: it builds the region the definition describes.
            ConfigSource source = new ConfigSource();
            IConfig startup = source.AddConfig("Startup");
            startup.Set("region_info_source", "webserver");
            startup.Set("regionload_webserver_url", m_url + path);
            startup.Set("regionload_webserver_header", "Authorization: Bearer " + m_reader);
            RegionLoaderWebServer loader = new RegionLoaderWebServer();
            loader.SetIniConfigSource(source);

            RegionInfo[] regions = await Task.Run(() => loader.LoadRegions());
            Assert.That(regions, Has.Length.EqualTo(1));
            Assert.That(regions[0].RegionID, Is.EqualTo(new UUID(id)));
            Assert.That(regions[0].RegionName, Is.EqualTo(v.Name));
            Assert.That(regions[0].RegionLocX, Is.EqualTo(v.X));
            Assert.That(regions[0].InternalEndPoint.Port, Is.EqualTo(v.UdpPort));
            Assert.That(regions[0].ExternalHostName, Is.EqualTo(v.Host));
            Assert.That(regions[0].MasterAvatarAssignedUUID, Is.EqualTo(new UUID(owner)));
            Assert.That(regions[0].MaxPhysPrimSize, Is.EqualTo(10));
            Assert.That(regions[0].PrimLimitDefault, Is.EqualTo(15000));

            // Without the header the API says no, and the loader stops.
            startup.Remove("regionload_webserver_header");
            Assert.That(await Task.Run(() => loader.LoadRegions()), Is.Null);
        }

        [Test]
        public async Task TheJsonLoaderAndTheXmlLoaderBuildTheSameRegionFromTheSameDefinition()
        {
            Fresh v = NewValues();
            (_, JsonElement made, _) = await Call(HttpMethod.Post, "/v1/regions", m_admin, new Dictionary<string, object>
            {
                ["name"] = v.Name, ["locationX"] = v.X, ["locationY"] = v.Y, ["internalPort"] = v.UdpPort, ["externalHost"] = v.Host, ["httpPort"] = v.HttpPort, ["ownerId"] = Guid.NewGuid(),
                ["primLimit"] = 45000, ["physicalPrimMax"] = 10, ["clampPrimSize"] = true, ["product"] = 3, ["access"] = 1, ["outsideIp"] = "203.0.113.5",
                ["allowAlternatePorts"] = true, ["internalAddress"] = "127.0.0.1",
            });
            m_created.Add(made.GetProperty("id").GetGuid());
            string token = await RegionToken(made.GetProperty("id").GetGuid());

            RegionInfo[] fromJson = await Task.Run(() => AdminApiLoader(v.HttpPort, token, v.Host).LoadRegions());

            ConfigSource source = new ConfigSource();
            IConfig startup = source.AddConfig("Startup");
            startup.Set("regionload_webserver_url", m_url + "/v1/regions/by-port/" + v.HttpPort + "?format=regionxml&host=" + v.Host);
            startup.Set("regionload_webserver_header", "Authorization: Bearer " + token);
            RegionLoaderWebServer web = new RegionLoaderWebServer();
            web.SetIniConfigSource(source);
            RegionInfo[] fromXml = await Task.Run(() => web.LoadRegions());

            Assert.That(fromJson, Has.Length.EqualTo(1));
            Assert.That(fromXml, Has.Length.EqualTo(1));
            // Every setting of the region XML that RegionInfo reads, as the two loaders built it (some are fields and some properties of RegionInfo).
            (string Name, Func<RegionInfo, object> Read)[] settings =
            {
                ("RegionID", r => r.RegionID), ("RegionName", r => r.RegionName), ("RegionLocX", r => r.RegionLocX), ("RegionLocY", r => r.RegionLocY),
                ("ExternalHostName", r => r.ExternalHostName), ("MasterAvatarAssignedUUID", r => r.MasterAvatarAssignedUUID), ("MaxPhysPrimSize", r => r.MaxPhysPrimSize),
                ("PrimLimitDefault", r => r.PrimLimitDefault), ("MaxPrimSize", r => r.MaxPrimSize), ("OutsideIP", r => r.OutsideIP), ("InternalEndPoint", r => r.InternalEndPoint),
                ("m_allow_alternate_ports", r => r.m_allow_alternate_ports),
            };
            foreach ((string name, Func<RegionInfo, object> read) in settings)
                Assert.That(read(fromJson[0]), Is.EqualTo(read(fromXml[0])), name);
            Assert.That(fromJson[0].OutsideIP, Is.EqualTo("203.0.113.5"));
            Assert.That(fromJson[0].PrimLimitDefault, Is.EqualTo(45000));

            Assert.That(fromJson[0].m_allow_alternate_ports, Is.True);
        }

        // ---- the region process's token ----

        private async Task<string> RegionToken(Guid definition, string maker = null)
        {
            (HttpStatusCode status, JsonElement body, _) = await Call(HttpMethod.Post, "/v1/regions/" + definition + "/tokens", maker ?? m_admin);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), body.ToString());
            return body.GetProperty("token").GetString();
        }

        private RegionLoaderAdminApi AdminApiLoader(int port, string token, string host = null)
        {
            ConfigSource source = new ConfigSource();
            IConfig startup = source.AddConfig("Startup");
            startup.Set("region_info_source", "adminapi");
            startup.Set("adminapi_url", m_url);
            startup.Set("adminapi_token", token);
            if (host != null)
                startup.Set("adminapi_host", host);
            source.AddConfig("Network").Set("http_listener_port", port);
            RegionLoaderAdminApi loader = new RegionLoaderAdminApi { FirstDelay = TimeSpan.FromMilliseconds(10), MaxDelay = TimeSpan.FromMilliseconds(40) };
            loader.SetIniConfigSource(source);
            return loader;
        }

        [Test]
        public async Task ARegionTokenIsMadeForTheDefinitionsPortReadsThatPortAndNothingElseAndEndsWhenRevoked()
        {
            Fresh v = NewValues();
            Guid id = await Create(v);
            Fresh other = NewValues();
            await Create(other);

            (HttpStatusCode status, JsonElement made, HttpResponseMessage response) = await Call(HttpMethod.Post, "/v1/regions/" + id + "/tokens", m_admin);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), made.ToString());
            string token = made.GetProperty("token").GetString();
            string tokenId = made.GetProperty("details").GetProperty("tokenId").GetString();
            Assert.That(made.GetProperty("details").GetProperty("kind").GetString(), Is.EqualTo("region"));
            Assert.That(made.GetProperty("details").GetProperty("scopes").EnumerateArray().Select(e => e.GetString()), Is.EqualTo(new[] { AdminScopes.RegionSelf }));
            Assert.That(made.GetProperty("details").GetProperty("expiresAt").ValueKind, Is.EqualTo(JsonValueKind.Null), "lasts until revoked");
            Assert.That(response.Headers.Location.ToString(), Is.EqualTo("/v1/tokens/" + tokenId));

            // whoami shows what it is.
            (_, JsonElement whoami, _) = await Call(HttpMethod.Get, "/v1/auth/whoami", token);
            Assert.That(whoami.GetProperty("kind").GetString(), Is.EqualTo("region"));

            // Its own port: yes. Another definition's port: no, and the answer names nothing. Every other route: no.
            (status, JsonElement own, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + v.HttpPort, token);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(own.GetProperty("regions").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()), Is.EqualTo(new[] { id }));
            (status, _, HttpResponseMessage otherPort) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + other.HttpPort, token);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(await Error(otherPort), Is.EqualTo("forbidden"));
            foreach ((HttpMethod method, string path) in new[] { (HttpMethod.Get, "/v1/regions"), (HttpMethod.Get, "/v1/regions/" + id), (HttpMethod.Delete, "/v1/regions/" + id), (HttpMethod.Get, "/v1/tokens") })
            {
                (status, _, _) = await Call(method, path, token);
                Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), method + " " + path);
            }
            Assert.That(Rows("SELECT id FROM region_definitions WHERE id = @id", ("@id", id.ToString())), Has.Count.EqualTo(1), "a region token deletes nothing");

            // A definition that is later moved to another port makes its token useless, not widened: the token is for the port it was made for.
            (status, _, _) = await Call(HttpMethod.Put, "/v1/regions/" + id, m_admin, new { httpPort = v.HttpPort == 61000 ? 61001 : 61000 });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            (status, _, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + (v.HttpPort == 61000 ? 61001 : 61000), token);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), "the old token does not follow the definition");
            (status, _, _) = await Call(HttpMethod.Put, "/v1/regions/" + id, m_admin, new { httpPort = v.HttpPort });

            // Revoked one by one: refused at once.
            (status, _, _) = await Call(HttpMethod.Delete, "/v1/tokens/" + tokenId, m_admin);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            (status, _, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + v.HttpPort, token);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized));

            // It carries its maker's id: revoking everything of the maker ends it too.
            string second = await RegionToken(id);
            (status, _, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + v.HttpPort, second);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            await m_store.RevokeAllAsync(Maker);
            (status, _, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + v.HttpPort, second);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized));

            // The maker's other tokens went with it: make the callers again for the rest of the fixture (after the marker's millisecond).
            await Task.Delay(100);
            m_admin = await ServiceToken(AdminScopes.RegionsRead, AdminScopes.RegionsWrite, AdminScopes.TokensAdmin);
            m_reader = await ServiceToken(AdminScopes.RegionsRead);
            m_writer = await ServiceToken(AdminScopes.RegionsWrite);
        }

        [Test]
        public async Task AMakerNeedsTokensAdminAndRegionsReadAndTheDefinitionMustExistAndAnExpiryIsChecked()
        {
            Fresh v = NewValues();
            Guid id = await Create(v);

            string tokensOnly = await ServiceToken(AdminScopes.TokensAdmin);
            (HttpStatusCode status, _, HttpResponseMessage cannotHold) = await Call(HttpMethod.Post, "/v1/regions/" + id + "/tokens", tokensOnly);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(await Error(cannotHold), Is.EqualTo("scope_not_held"), "a maker gives away only what it holds");

            (status, _, _) = await Call(HttpMethod.Post, "/v1/regions/" + id + "/tokens", m_reader);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), "regions:read alone is not tokens:admin");

            (status, _, HttpResponseMessage missing) = await Call(HttpMethod.Post, "/v1/regions/" + Guid.NewGuid() + "/tokens", m_admin);
            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(await Error(missing), Is.EqualTo("region_not_found"));

            (status, _, _) = await Call(HttpMethod.Post, "/v1/regions/" + id + "/tokens", m_admin, new { expiresAt = DateTimeOffset.UtcNow.AddSeconds(5) });
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), "less than a minute ahead");
            (status, JsonElement dated, _) = await Call(HttpMethod.Post, "/v1/regions/" + id + "/tokens", m_admin, new { expiresAt = DateTimeOffset.UtcNow.AddDays(30) });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), dated.ToString());
            Assert.That(dated.GetProperty("details").GetProperty("expiresAt").GetDateTimeOffset(), Is.EqualTo(DateTimeOffset.UtcNow.AddDays(30)).Within(TimeSpan.FromMinutes(2)));

            // region:self is still never a service token's scope, however it is asked for.
            (status, _, _) = await Call(HttpMethod.Post, "/v1/tokens", m_admin, new { label = "x", scopes = new[] { "region:self" } });
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        // ---- the loader against the real API ----

        [Test]
        public async Task TheAdminApiLoaderReadsTheDefinitionOfItsPortThroughTheRealApiAndFollowsEnabledAndDelete()
        {
            Fresh v = NewValues();
            Guid id = await Create(v);
            string token = await RegionToken(id);

            RegionInfo[] loaded = await Task.Run(() => AdminApiLoader(v.HttpPort, token).LoadRegions());
            Assert.That(loaded, Has.Length.EqualTo(1));
            Assert.That(loaded[0].RegionID, Is.EqualTo(new UUID(id)));
            Assert.That(loaded[0].RegionName, Is.EqualTo(v.Name));
            Assert.That(loaded[0].InternalEndPoint.Port, Is.EqualTo(v.UdpPort));

            // Taken offline: a restart starts no region, and that is no error.
            (HttpStatusCode status, _, _) = await Call(HttpMethod.Put, "/v1/regions/" + id, m_admin, new { enabled = false });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            RegionInfo[] offline = await Task.Run(() => AdminApiLoader(v.HttpPort, token).LoadRegions());
            Assert.That(offline, Is.Not.Null.And.Empty);

            // Deleted: nothing is defined for the port, and the process does not start with some other region.
            (status, _, _) = await Call(HttpMethod.Delete, "/v1/regions/" + id, m_admin);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await Task.Run(() => AdminApiLoader(v.HttpPort, token).LoadRegions()), Is.Null);

            // A wrong token and a token for another port.
            Fresh w = NewValues();
            Guid mine = await Create(w);
            Assert.That(await Task.Run(() => AdminApiLoader(w.HttpPort, "A".PadRight(64, 'A')).LoadRegions()), Is.Null, "a token the store does not know");
            Assert.That(await Task.Run(() => AdminApiLoader(w.HttpPort, token).LoadRegions()), Is.Null, "a token made for another port");
            _ = mine;
        }


        // ---- an owner, names, and what a stored definition may hold ----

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

        [Test]
        public async Task ADefinitionNeedsAnOwnerToBeCreatedNeverLosesItAndAStoredOneWithoutIsNotServedOrStarted()
        {
            Fresh v = NewValues();
            Dictionary<string, object> noOwner = (Dictionary<string, object>)Body(v);
            noOwner.Remove("ownerId");
            (HttpStatusCode status, _, HttpResponseMessage missing) = await Call(HttpMethod.Post, "/v1/regions", m_admin, noOwner);
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await Error(missing), Is.EqualTo("owner_required"));
            noOwner["ownerId"] = Guid.Empty;
            (status, _, HttpResponseMessage nil) = await Call(HttpMethod.Post, "/v1/regions", m_admin, noOwner);
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await Error(nil), Is.EqualTo("owner_required"));
            Assert.That(Rows("SELECT id FROM region_definitions WHERE name = @n", ("@n", v.Name)), Is.Empty, "nothing was written");

            Guid id = await Create(v);
            (status, _, HttpResponseMessage takeAway) = await Call(HttpMethod.Put, "/v1/regions/" + id, m_admin, new { ownerId = Guid.Empty });
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await Error(takeAway), Is.EqualTo("owner_required"));
            Assert.That(Rows("SELECT ownerId FROM region_definitions WHERE id = @id", ("@id", id.ToString())).Single()["ownerId"], Is.EqualTo(Owner.ToString()), "the owner is still there");

            // A row that has none anyway (written by SQL, or before this rule): read as it is, never served as region XML and never started.
            Sql("UPDATE region_definitions SET ownerId = '00000000-0000-0000-0000-000000000000' WHERE id = @id", ("@id", id.ToString()));
            string token = await RegionToken(id);

            (status, JsonElement json, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + v.HttpPort + "?host=" + v.Host, m_reader);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "the JSON read shows what is stored");
            Assert.That(json.GetProperty("regions")[0].GetProperty("ownerId").GetGuid(), Is.EqualTo(Guid.Empty));

            (status, JsonElement refused, HttpResponseMessage response) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + v.HttpPort + "?format=regionxml&host=" + v.Host, m_reader);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), "a handled refusal, not a 500");
            Assert.That(await Error(response), Is.EqualTo("definition_invalid"));
            Assert.That(refused.GetProperty("message").GetString(), Does.Contain(id.ToString("D")).And.Contain("no owner").And.Not.Contain(v.Name));

            Assert.That(await Task.Run(() => AdminApiLoader(v.HttpPort, token).LoadRegions()), Is.Null, "the loader refuses it: no account is made for it");

            ConfigSource source = new ConfigSource();
            IConfig startup = source.AddConfig("Startup");
            startup.Set("regionload_webserver_url", m_url + "/v1/regions/by-port/" + v.HttpPort + "?format=regionxml");
            startup.Set("regionload_webserver_header", "Authorization: Bearer " + token);
            RegionLoaderWebServer web = new RegionLoaderWebServer();
            web.SetIniConfigSource(source);
            Assert.That(await Task.Run(() => web.LoadRegions()), Is.Null, "the toolkit's loader gets the refusal too");
        }

        [Test]
        public async Task AStoredNameTheXmlWriterCannotHoldSpoilsItsOwnPortOnlyAndIsAHandledAnswerNotA500()
        {
            Fresh bad = NewValues();
            Fresh good = NewValues();
            Guid badId = await Create(bad);
            Guid goodId = await Create(good);

            // Names the API refuses but SQL, an older release or the toolkit's own table could hold: U+FFFF stops the XML writer; a leading $ would be replaced by an environment variable.
            foreach (string stored in new[] { "Bad\uFFFFName", "Bad\u202EName", "$HOME", "Bad\u200BName" })
            {
                Sql("UPDATE region_definitions SET name = @n WHERE id = @id", ("@n", stored), ("@id", badId.ToString()));

                (HttpStatusCode status, JsonElement body, HttpResponseMessage response) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + bad.HttpPort + "?format=regionxml&host=" + bad.Host, m_reader);
                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), stored);
                Assert.That(await Error(response), Is.EqualTo("definition_invalid"));
                Assert.That(body.GetProperty("message").GetString(), Does.Contain(badId.ToString("D")));

                (status, _, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + good.HttpPort + "?format=regionxml&host=" + good.Host, m_reader);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "the other port is not spoiled");
                (status, _, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + bad.HttpPort + "?host=" + bad.Host, m_reader);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "the JSON read of the same port still works");
                (status, _, _) = await Call(HttpMethod.Get, "/v1/regions/" + badId, m_reader);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
                (status, _, _) = await Call(HttpMethod.Get, "/v1/regions?name=Bad", m_reader);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "search lists it");
                string badToken = await RegionToken(badId);
                Assert.That(await Task.Run(() => AdminApiLoader(bad.HttpPort, badToken, bad.Host).LoadRegions()), Is.Null, "the loader refuses it too");
            }

            // It is the caller's to fix: a PUT with a good name makes it servable again.
            (HttpStatusCode fixedStatus, _, _) = await Call(HttpMethod.Put, "/v1/regions/" + badId, m_admin, new { name = "Fixed " + bad.Name.Substring(2) });
            Assert.That(fixedStatus, Is.EqualTo(HttpStatusCode.OK));
            (HttpStatusCode served, _, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + bad.HttpPort + "?format=regionxml&host=" + bad.Host, m_reader);
            Assert.That(served, Is.EqualTo(HttpStatusCode.OK));
            _ = goodId;
        }

        [Test]
        public async Task NamesWithNonCharactersBidirectionalOrZeroWidthCharactersOrALeadingDollarAreRefusedAtCreateAndUpdate()
        {
            Fresh v = NewValues();
            Guid id = await Create(v);
            foreach (string name in new[] { "Bad\uFFFFName", "Bad\uFFFEName", "Bad\uFDD0Name", "Bad\u202EName", "Bad\u2066Name", "Bad\u200BName", "Bad\uFEFFName", "$HOME", "\u00A0Lead" })
            {
                (HttpStatusCode status, _, _) = await Call(HttpMethod.Post, "/v1/regions", m_admin, Body(NewValues(), name: name));
                Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), "create " + name.Length + " chars");
                (status, _, _) = await Call(HttpMethod.Put, "/v1/regions/" + id, m_admin, new { name });
                Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), "update " + name.Length + " chars");
            }

            Assert.That(Rows("SELECT name FROM region_definitions WHERE id = @id", ("@id", id.ToString())).Single()["name"], Is.EqualTo(v.Name), "nothing changed");
        }

        [Test]
        public async Task NamesThatDifferOnlyByAccentsCaseOrACombiningMarkAreTheSameNameAndAPlainOneOfAnotherScriptIsNot()
        {
            string stem = Guid.NewGuid().ToString("N").Substring(0, 8);
            Guid first = await Create(NewValues(), name: "Cafe " + stem);

            foreach (string variant in new[] { "Caf\u00E9 " + stem, "CAF\u00C9 " + stem, "Cafe\u0301 " + stem, "cafe " + stem.ToUpperInvariant() })
            {
                (HttpStatusCode status, _, HttpResponseMessage response) = await Call(HttpMethod.Post, "/v1/regions", m_admin, Body(NewValues(), name: variant));
                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), variant);
                Assert.That(await Error(response), Is.EqualTo("name_taken"), variant);
            }

            Guid other = await Create(NewValues(), name: "Caf\u00E9 other " + stem);
            Assert.That(other, Is.Not.EqualTo(first));

            // The same on update: a rename to another's name in other letters is refused.
            (HttpStatusCode renamed, _, HttpResponseMessage clash) = await Call(HttpMethod.Put, "/v1/regions/" + other, m_admin, new { name = "CAFE " + stem });
            Assert.That(renamed, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(await Error(clash), Is.EqualTo("name_taken"));
        }

        [Test]
        public async Task AnUpdateAndACreateAtOnceCannotBothTakeTheSameLocationNameOrEndpoint()
        {
            for (int round = 0; round < 8; round++)
            {
                Fresh mine = NewValues();
                Guid existing = await Create(mine);
                Fresh wanted = NewValues();
                (string Key, object Patch, Func<Fresh, object> Create)[] pairs =
                {
                    ("location_taken", new { locationX = wanted.X, locationY = wanted.Y }, f => Body(f, x: wanted.X, y: wanted.Y)),
                    ("name_taken", new { name = wanted.Name }, f => Body(f, name: wanted.Name)),
                    ("port_taken", new { externalHost = wanted.Host, internalPort = wanted.UdpPort }, f => Body(f, host: wanted.Host, port: wanted.UdpPort)),
                };

                foreach ((string key, object patch, Func<Fresh, object> create) in pairs)
                {
                    Guid movable = await Create(NewValues());
                    var update = Call(HttpMethod.Put, "/v1/regions/" + movable, m_admin, patch);
                    var made = Call(HttpMethod.Post, "/v1/regions", m_admin, create(NewValues()));
                    var results = await Task.WhenAll(update, made);
                    if (results[1].Status == HttpStatusCode.Created)
                        m_created.Add(results[1].Body.GetProperty("id").GetGuid());

                    Assert.That(results.Select(r => (int)r.Status).Count(c => c is 200 or 201), Is.EqualTo(1), key + " in round " + round + ": one wins");
                    HttpResponseMessage loser = results.Single(r => (int)r.Status == 409).Response;
                    Assert.That(await Error(loser), Is.EqualTo(key));

                    // Put the winner's place back for the next pair.
                    await Call(HttpMethod.Delete, "/v1/regions/" + movable, m_admin);
                    if (results[1].Status == HttpStatusCode.Created)
                        await Call(HttpMethod.Delete, "/v1/regions/" + results[1].Body.GetProperty("id").GetGuid(), m_admin);
                }

                _ = existing;
            }
        }

        [Test]
        public async Task AMessageThatCannotBeReadStillGivesTheRightConflictBecauseTheTableIsAskedWhichKeyIsHeld()
        {
            // The server's wording of a duplicate-key error is not a contract (another language, another server): when it cannot be parsed the unique fields are asked for.
            MySQLRegionDefinitions blind = new MySQLRegionDefinitions(HalcyonDatabase.CoreConnectionString) { DuplicateKeyParser = (number, message) => null };
            Fresh v = NewValues();
            Guid held = await Create(v);

            RegionDefinition Make(Fresh f, Guid? id = null, string name = null, uint? x = null, uint? y = null, string host = null, int? port = null) =>
                new RegionDefinition(id ?? Guid.NewGuid(), name ?? f.Name, x ?? f.X, y ?? f.Y, "0.0.0.0", port ?? f.UdpPort, host ?? f.Host, f.HttpPort, false, Owner, 0, 0, false, 0, 0, "", true, default, default);

            Assert.That(blind.Create(Make(NewValues(), id: held)).Outcome, Is.EqualTo(RegionOutcome.IdTaken));
            Assert.That(blind.Create(Make(NewValues(), name: v.Name)).Outcome, Is.EqualTo(RegionOutcome.NameTaken));
            Assert.That(blind.Create(Make(NewValues(), name: v.Name.ToUpperInvariant())).Outcome, Is.EqualTo(RegionOutcome.NameTaken), "the table's collation decides, as it did");
            Assert.That(blind.Create(Make(NewValues(), x: v.X, y: v.Y)).Outcome, Is.EqualTo(RegionOutcome.LocationTaken));
            Assert.That(blind.Create(Make(NewValues(), host: v.Host, port: v.UdpPort)).Outcome, Is.EqualTo(RegionOutcome.EndpointTaken));

            Fresh other = NewValues();
            Guid mine = await Create(other);
            Assert.That(blind.Update(mine, new RegionPatch(Name: v.Name)).Outcome, Is.EqualTo(RegionOutcome.NameTaken));
            Assert.That(blind.Update(mine, new RegionPatch(LocationX: v.X, LocationY: v.Y)).Outcome, Is.EqualTo(RegionOutcome.LocationTaken));
            Assert.That(blind.Update(mine, new RegionPatch(ExternalHost: v.Host, InternalPort: v.UdpPort)).Outcome, Is.EqualTo(RegionOutcome.EndpointTaken));
            Assert.That(blind.Update(mine, new RegionPatch(Name: other.Name)).Outcome, Is.EqualTo(RegionOutcome.Done), "a definition does not collide with itself");
            Assert.That(blind.Update(Guid.NewGuid(), new RegionPatch(Name: "No Such Region")).Outcome, Is.EqualTo(RegionOutcome.NotFound));

            // And through the routes, whose store parses the message: the same codes (the default parser still reads this server's wording).
            (HttpStatusCode status, _, HttpResponseMessage response) = await Call(HttpMethod.Post, "/v1/regions", m_admin, Body(NewValues(), name: v.Name));
            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(await Error(response), Is.EqualTo("name_taken"));
        }

        [Test]
        public async Task ARegionTokenReadsTheDefinitionsOfItsOwnPortAndHostAndNotAnotherHostsOnTheSamePortNumber()
        {
            Fresh a = NewValues();
            Guid idA = await Create(a);
            Guid idB = await Create(NewValues(), httpPort: a.HttpPort);                              // another host, the same port number
            Guid idSame = await Create(NewValues(), httpPort: a.HttpPort, host: a.Host);              // a second region of the same process, made later
            string token = await RegionToken(idA);

            (HttpStatusCode status, JsonElement own, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + a.HttpPort, token);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(own.GetProperty("regions").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()), Is.EquivalentTo(new[] { idA, idSame }),
                "its host and port: the second region of its own process, and not the other host's");

            (status, _, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + a.HttpPort + "?host=" + a.Host, token);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "repeating its own host is fine");
            (status, _, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + a.HttpPort + "?host=" + Rows("SELECT externalHost FROM region_definitions WHERE id = @id", ("@id", idB.ToString())).Single()["externalHost"], token);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), "another host's definition is not its to read, however it asks");

            using HttpRequestMessage xml = new HttpRequestMessage(HttpMethod.Get, "/v1/regions/by-port/" + a.HttpPort + "?format=regionxml");
            xml.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using HttpResponseMessage response = await m_http.SendAsync(xml);
            string text = await response.Content.ReadAsStringAsync();
            Assert.That(text, Does.Contain(idA.ToString("D")).And.Contain(idSame.ToString("D")).And.Not.Contain(idB.ToString("D")));

            (_, JsonElement everyone, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + a.HttpPort, m_reader);
            Assert.That(everyone.GetProperty("regions").GetArrayLength(), Is.EqualTo(3), "regions:read reads every host's");
        }

        [Test]
        public async Task ARegionTokenMayHaveAnExpiryInDaysAndDeletingItsDefinitionDoesNotRevokeIt()
        {
            Fresh v = NewValues();
            Guid id = await Create(v);

            (HttpStatusCode status, JsonElement bad, _) = await Call(HttpMethod.Post, "/v1/regions/" + id + "/tokens", m_admin, new { expiresInDays = 0 });
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), bad.ToString());
            (status, _, _) = await Call(HttpMethod.Post, "/v1/regions/" + id + "/tokens", m_admin, new { expiresInDays = 3651 });
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            (status, _, _) = await Call(HttpMethod.Post, "/v1/regions/" + id + "/tokens", m_admin, new { expiresInDays = 5, expiresAt = DateTimeOffset.UtcNow.AddDays(5) });
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), "one of the two, not both");

            (status, JsonElement dated, _) = await Call(HttpMethod.Post, "/v1/regions/" + id + "/tokens", m_admin, new { expiresInDays = 30 });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), dated.ToString());
            Assert.That(dated.GetProperty("details").GetProperty("expiresAt").GetDateTimeOffset(), Is.EqualTo(DateTimeOffset.UtcNow.AddDays(30)).Within(TimeSpan.FromMinutes(2)));

            (status, JsonElement forever, _) = await Call(HttpMethod.Post, "/v1/regions/" + id + "/tokens", m_admin);
            Assert.That(forever.GetProperty("details").GetProperty("expiresAt").ValueKind, Is.EqualTo(JsonValueKind.Null), "no expiry by default");
            string token = forever.GetProperty("token").GetString();

            // Deleting the definition revokes nothing: the token is still a valid token, and finds nothing for its port. Revoke it with its identifier or revoke-all of its maker.
            (status, _, _) = await Call(HttpMethod.Delete, "/v1/regions/" + id, m_admin);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            (status, _, _) = await Call(HttpMethod.Get, "/v1/auth/whoami", token);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "still valid");
            (status, _, _) = await Call(HttpMethod.Get, "/v1/regions/by-port/" + v.HttpPort, token);
            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));

            // ... and a definition created again with the same id re-attaches what is filed under it: nothing here knows of stored content, which belongs to the id.
            Guid again = await Create(NewValues(), id: id);
            Assert.That(again, Is.EqualTo(id));
        }

        // ---- the hosting, the audit and the secrets ----

        [Test]
        public async Task TheRegionsGroupIsServedWithTheOtherCoreDatabaseGroupsByTheSharedHostingCallback()
        {
            using HttpResponseMessage capabilities = await m_http.GetAsync("/v1/capabilities");
            JsonElement groups = JsonDocument.Parse(await capabilities.Content.ReadAsStringAsync()).RootElement.GetProperty("groups");

            Assert.That(groups.EnumerateArray().Select(e => e.GetString()), Is.SupersetOf(new[] { "auth", "tokens", "role-templates", "users", "scopes", "regions" }));
            Assert.That(AdminApiHosting.AccessGroups(null, "", null), Is.Empty, "no core database, no region routes");
        }

        [Test]
        public async Task EveryChangeIsOneAuditLineNamingTheCallerAndTheDefinitionByIdAndNeverAValue()
        {
            Fresh v = NewValues();
            Guid id = await Create(v);
            await Call(HttpMethod.Put, "/v1/regions/" + id, m_admin, new { enabled = false, outsideIp = "203.0.113.77" });
            await Call(HttpMethod.Post, "/v1/regions", m_admin, Body(NewValues(), name: v.Name));
            string token = await RegionToken(id);
            await Call(HttpMethod.Delete, "/v1/regions/" + id, m_admin);

            string[] lines = m_log.Text().Split('\n').Where(l => l.Contains("[ADMIN API]") && l.Contains("target " + id.ToString("D"))).ToArray();
            string text = string.Join("\n", lines);
            Assert.That(text, Does.Contain(" op region.create target " + id.ToString("D") + " scope - via - outcome created"));
            Assert.That(text, Does.Contain(" op region.update target " + id.ToString("D") + " scope - via - outcome updated"));
            Assert.That(text, Does.Contain(" op region.token target " + id.ToString("D")));
            Assert.That(text, Does.Contain(" op region.delete target " + id.ToString("D") + " scope - via - outcome deleted"));
            Assert.That(m_log.Text(), Does.Contain("op region.create target ").And.Contain("outcome refused: name in use"));
            Assert.That(text, Does.Contain("user " + Maker.ToString("D") + " token "));

            string everything = m_log.Text();
            Assert.That(everything, Does.Not.Contain(v.Name).And.Not.Contain(v.Host).And.Not.Contain("203.0.113.77"), "no name, address or value in a log line");
            Assert.That(everything, Does.Not.Contain(token).And.Not.Contain(m_admin).And.Not.Contain(m_reader), "no token");
        }

        [Test]
        public async Task ANameWithCharactersThatNeedEscapingSurvivesTheRoundTripAndTheXml()
        {
            string name = "A&B <\"C\"> 'D'";
            Fresh v = NewValues();
            Guid id = await Create(v, name: name);

            (_, JsonElement read, _) = await Call(HttpMethod.Get, "/v1/regions/" + id, m_reader);
            Assert.That(read.GetProperty("name").GetString(), Is.EqualTo(name));

            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "/v1/regions/by-port/" + v.HttpPort + "?format=regionxml&host=" + v.Host);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", m_reader);
            using HttpResponseMessage response = await m_http.SendAsync(request);
            System.Xml.XmlDocument xml = new System.Xml.XmlDocument();
            xml.LoadXml(await response.Content.ReadAsStringAsync());
            Assert.That(((System.Xml.XmlElement)xml.DocumentElement.FirstChild.FirstChild).GetAttribute("sim_name"), Is.EqualTo(name));
        }
    }
}
