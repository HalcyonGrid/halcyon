using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Regions;
using Halcyon.AdminApi.Tokens;
using Microsoft.AspNetCore.Builder;
using NUnit.Framework;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The region definition routes of <c>/v1/regions</c> (handoff brief 11 stage 2) that need no database: what each route needs to be reached, what is refused before anything
    /// is read (a body or id that is not valid, a caller without the scope, a region token on another port), the OpenAPI document and the docs, the region XML against the website
    /// toolkit's document, and the rules as plain functions. The routes against MySQL are <c>AdminApiRegionRoutesTests</c> in the integration tests.
    /// </summary>
    [TestFixture]
    public sealed class RegionRoutesTests
    {
        // Nothing here reaches the database: a request refused before the handler's work never opens a connection (one that did would be a 500, not what is asserted).
        private static IEnumerable<AdminApiRouteGroup> Groups()
        {
            return new[] { RegionRoutes.Group(new MySQLRegionDefinitions("Server=127.0.0.1;Port=1;Database=none;Uid=none;Pwd=none;ConnectionTimeout=1")) };
        }

        private static readonly Guid Someone = Guid.NewGuid();

        /// <summary>Every region route: the method, the path as a client writes it, the scope it needs (by-port also takes <c>region:self</c>).</summary>
        public static readonly (string Method, string Path, string Scope)[] Routes =
        {
            ("POST", "/v1/regions", Scopes.RegionsWrite),
            ("GET", "/v1/regions", Scopes.RegionsRead),
            ("GET", "/v1/regions/by-port/{port}", Scopes.RegionsRead),
            ("GET", "/v1/regions/{id}", Scopes.RegionsRead),
            ("PUT", "/v1/regions/{id}", Scopes.RegionsWrite),
            ("DELETE", "/v1/regions/{id}", Scopes.RegionsWrite),
            ("POST", "/v1/regions/{id}/tokens", Scopes.TokensAdmin),
        };

        private static string Concrete(string path)
        {
            return path.Replace("{id}", Someone.ToString()).Replace("{port}", "9000");
        }

        private static object BodyFor(string method)
        {
            return method == "GET" || method == "DELETE" ? null : new { };
        }

        private static async Task<(AuthFixture Auth, string Reader, string Writer, string Maker, string None)> Fixture()
        {
            AuthFixture auth = new AuthFixture(moreGroups: Groups());
            auth.Accounts.Grant(auth.Accounts.Add("Rdr", "Only", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.RegionsRead, Scopes.TokensAdmin);
            auth.Accounts.Grant(auth.Accounts.Add("Wtr", "Only", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.RegionsWrite, Scopes.RegionsRead);
            auth.Accounts.Grant(auth.Accounts.Add("Mkr", "Only", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.TokensAdmin);
            auth.Accounts.Grant(auth.Accounts.Add("Non", "Only", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.UsersRead, Scopes.AccessWrite);
            return (auth, await auth.TokenFor("Rdr Only"), await auth.TokenFor("Wtr Only"), await auth.TokenFor("Mkr Only"), await auth.TokenFor("Non Only"));
        }

        private static async Task<string> RegionToken(AuthFixture auth, int port, string host = "region-a.example.org")
        {
            IssuedToken issued = await auth.Store.CreateAsync(new NewPrincipal
            {
                Kind = PrincipalKind.Region,
                UserId = Guid.NewGuid(),
                UserName = "maker",
                Scopes = new[] { Scopes.RegionSelf },
                Label = "region",
                RegionPort = port,
                RegionHost = host,
            });
            return issued.Token;
        }

        [Test]
        public async Task EveryRouteIsRefusedWithoutItsScope()
        {
            (AuthFixture auth, string reader, string writer, _, string neither) = await Fixture();
            using (auth)
            {
                foreach ((string method, string path, string scope) in Routes)
                {
                    string concrete = Concrete(path);
                    using (HttpResponseMessage none = await auth.Send(new HttpMethod(method), concrete, null))
                        Assert.That(none.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), method + " " + path + " with no token");
                    using (HttpResponseMessage wrong = await auth.Send(new HttpMethod(method), concrete, neither, BodyFor(method)))
                        Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), method + " " + path + " without " + scope);
                }

                // A reader cannot write; a writer (who also reads here) cannot make a token without tokens:admin.
                foreach ((string method, string path) in new[] { ("POST", "/v1/regions"), ("PUT", "/v1/regions/{id}"), ("DELETE", "/v1/regions/{id}") })
                {
                    using HttpResponseMessage response = await auth.Send(new HttpMethod(method), Concrete(path), reader, BodyFor(method));
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), method + " " + path + " with regions:read only");
                }

                using (HttpResponseMessage response = await auth.Send(HttpMethod.Post, Concrete("/v1/regions/{id}/tokens"), writer, new { }))
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "making a region token needs tokens:admin");

                // regions:write alone reads nothing: the scopes are separate.
                using (HttpResponseMessage response = await auth.Send(HttpMethod.Get, "/v1/regions", await WriteOnly(auth)))
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "regions:write does not read");
            }
        }

        private static async Task<string> WriteOnly(AuthFixture auth)
        {
            auth.Accounts.Grant(auth.Accounts.Add("Wo", "Only", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.RegionsWrite);
            return await auth.TokenFor("Wo Only");
        }

        [Test]
        public async Task ARegionTokenReadsItsOwnPortAndNoOtherAndNothingElse()
        {
            (AuthFixture auth, _, _, _, _) = await Fixture();
            using (auth)
            {
                string token = await RegionToken(auth, 9100);

                // Another port, and every other route, are refused before the database is looked at (it is unreachable here: a read would be a 500).
                using (HttpResponseMessage other = await auth.Send(HttpMethod.Get, "/v1/regions/by-port/9101", token))
                {
                    Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                    Assert.That(await ApiServerFixture.ReadError(other), Is.EqualTo(("forbidden", "The token does not allow this.")), "the answer names no scope and no port");
                }

                foreach ((string method, string path, string _) in Routes.Where(r => !r.Path.Contains("by-port")))
                {
                    using HttpResponseMessage response = await auth.Send(new HttpMethod(method), Concrete(path), token, BodyFor(method));
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), method + " " + path + " is not for a region token");
                }

                foreach (string path in new[] { "/v1/users", "/v1/tokens", "/v1/scopes/regions:read/holders" })
                {
                    using HttpResponseMessage response = await auth.Send(HttpMethod.Get, path, token);
                    Assert.That(response.StatusCode, Is.AnyOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound), path);
                }

                // Its own port on another host: refused (the token is for one process, a port and a host), before anything is read; its own host in other letters is the same host
                // as far as the check goes (it only repeats what the token says), and is not refused here.
                using (HttpResponseMessage otherHost = await auth.Send(HttpMethod.Get, "/v1/regions/by-port/9100?host=elsewhere.example.org", token))
                    Assert.That(otherHost.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "?host= cannot widen a region token to another host's definition");
            }
        }

        [Test]
        public async Task OnlyARegionTokenHoldsRegionSelfAndItHoldsNothingElseAndNamesItsPortAndHost()
        {
            using AuthFixture auth = new AuthFixture();
            NewPrincipal Make(PrincipalKind kind = PrincipalKind.Region, int? port = 9100, string host = "h", string[] scopes = null) => new NewPrincipal
            {
                Kind = kind, UserId = Guid.NewGuid(), Scopes = scopes ?? new[] { Scopes.RegionSelf }, Label = "r", RegionPort = port, RegionHost = host,
            };

            Assert.That((await auth.Store.CreateAsync(Make())).Token, Is.Not.Null, "the one valid shape");

            (string Reason, NewPrincipal Principal)[] refused =
            {
                ("a region token with no port", Make(port: null)),
                ("a region token with port 0", Make(port: 0)),
                ("a region token with port 65536", Make(port: 65536)),
                ("a region token with no host", Make(host: null)),
                ("a region token with an empty host", Make(host: "")),
                ("a region token with no scope", Make(scopes: Array.Empty<string>())),
                ("a region token with another scope as well", Make(scopes: new[] { Scopes.RegionSelf, Scopes.RegionsRead })),
                ("a region token with another scope instead", Make(scopes: new[] { Scopes.RegionsRead })),
                ("a service token holding region:self", Make(PrincipalKind.Service, port: null, host: null)),
                ("a user token holding region:self", Make(PrincipalKind.User, port: null, host: null, scopes: new[] { Scopes.RegionsRead, Scopes.RegionSelf })),
                ("a service token with a port", Make(PrincipalKind.Service, host: null, scopes: new[] { Scopes.RegionsRead })),
                ("a user token with a host", Make(PrincipalKind.User, port: null, scopes: new[] { Scopes.RegionsRead })),
            };

            foreach ((string reason, NewPrincipal principal) in refused)
            {
                Assert.Throws<ArgumentException>(() => auth.Store.CreateAsync(principal).GetAwaiter().GetResult(), reason);
            }
        }

        [Test]
        public async Task WhoamiOfARegionTokenShowsWhatItIsAndNothingOfWhoMadeIt()
        {
            using AuthFixture auth = new AuthFixture();
            string token = await RegionToken(auth, 9100);

            using HttpResponseMessage response = await auth.Send(HttpMethod.Get, "/v1/auth/whoami", token);
            string text = await response.Content.ReadAsStringAsync();

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), text);
            using JsonDocument body = JsonDocument.Parse(text);
            Assert.That(body.RootElement.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "tokenId", "kind", "scopes", "regionPort", "issuedAt", "expiresAt" }));
            Assert.That(body.RootElement.GetProperty("kind").GetString(), Is.EqualTo("region"));
            Assert.That(body.RootElement.GetProperty("regionPort").GetInt32(), Is.EqualTo(9100));
            Assert.That(body.RootElement.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()), Is.EqualTo(new[] { Scopes.RegionSelf }));
            Assert.That(text, Does.Not.Contain("maker").And.Not.Contain("userId").And.Not.Contain("userName").And.Not.Contain("origin").And.Not.Contain("label"), "the administrator who made the token is not shown");

            // A login's whoami is as it was.
            using HttpResponseMessage login = await auth.Send(HttpMethod.Get, "/v1/auth/whoami", await auth.TokenFor("Grid Owner"));
            Assert.That(await login.Content.ReadAsStringAsync(), Does.Contain("userName").And.Contain("origin"));
        }

        [Test]
        public async Task ARegionDefinitionNeedsAnOwnerToCreateAndNeverLosesItOnUpdate()
        {
            (AuthFixture auth, _, _, _, _) = await Fixture();
            using (auth)
            {
                auth.Accounts.Grant(auth.Accounts.Add("Own", "Both", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.RegionsWrite, Scopes.RegionsRead);
                string token = await auth.TokenFor("Own Both");
                object[] noOwner =
                {
                    new { name = "Valid Name", locationX = 1000, locationY = 1000, internalPort = 9000, externalHost = "sim.example.org" },
                    new { name = "Valid Name", locationX = 1000, locationY = 1000, internalPort = 9000, externalHost = "sim.example.org", ownerId = Guid.Empty },
                    new { name = "Valid Name", locationX = 1000, locationY = 1000, internalPort = 9000, externalHost = "sim.example.org", ownerId = (Guid?)null },
                };

                foreach (object body in noOwner)
                {
                    using HttpResponseMessage response = await auth.Send(HttpMethod.Post, "/v1/regions", token, body);
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), JsonSerializer.Serialize(body));
                    Assert.That((await ApiServerFixture.ReadError(response)).Error, Is.EqualTo("owner_required"), JsonSerializer.Serialize(body));
                }

                using HttpResponseMessage update = await auth.Send(HttpMethod.Put, "/v1/regions/" + Someone, token, new { ownerId = Guid.Empty });
                Assert.That(update.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That((await ApiServerFixture.ReadError(update)).Error, Is.EqualTo("owner_required"), "an update cannot take the owner away");
            }
        }

        [Test]
        public async Task ABodyOrAnIdThatIsNotValidIsRefusedBeforeAnythingIsReadAndNoValueIsEchoed()
        {
            (AuthFixture auth, _, _, string maker, _) = await Fixture();
            using (auth)
            {
                auth.Accounts.Grant(auth.Accounts.Add("Rwt", "Both", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.RegionsRead, Scopes.RegionsWrite, Scopes.TokensAdmin);
                string both = await auth.TokenFor("Rwt Both");
                object Region(object name = null, object x = null, object y = null, object port = null, object host = null) =>
                    new Dictionary<string, object> { ["name"] = name ?? "Valid Name", ["locationX"] = x ?? 1000, ["locationY"] = y ?? 1000, ["internalPort"] = port ?? 9000, ["externalHost"] = host ?? "sim.example.org" };

                Dictionary<string, object> With(object region, string key, object value)
                {
                    Dictionary<string, object> copy = new Dictionary<string, object>((Dictionary<string, object>)region) { [key] = value };
                    return copy;
                }

                (string Method, string Path, object Body, string Reason)[] refused =
                {
                    ("POST", "/v1/regions", new { name = "Only A Name" }, "the required fields missing"),
                    ("POST", "/v1/regions", Region(name: "X"), "a one-letter name"),
                    ("POST", "/v1/regions", Region(name: new string('n', 33)), "a name of 33 characters"),
                    ("POST", "/v1/regions", Region(name: " Leading"), "a space at the start of a name"),
                    ("POST", "/v1/regions", Region(name: "Tab\tName"), "a control character in a name"),
                    ("POST", "/v1/regions", Region(x: 1048576), "a coordinate out of range"),
                    ("POST", "/v1/regions", Region(port: 0), "port 0"),
                    ("POST", "/v1/regions", Region(port: 65536), "port 65536"),
                    ("POST", "/v1/regions", Region(host: "bad host!"), "a space and a bang in a host"),
                    ("POST", "/v1/regions", With(Region(), "internalAddress", "999.1.1.1"), "an address that is not one"),
                    ("POST", "/v1/regions", With(Region(), "internalAddress", "1"), "a short IPv4 address"),
                    ("POST", "/v1/regions", With(Region(), "httpPort", 70000), "an http port out of range"),
                    ("POST", "/v1/regions", With(Region(), "nonphysicalPrimMax", 1000001), "a limit out of range"),
                    ("POST", "/v1/regions", With(Region(), "primLimit", 1000001), "a prim limit out of range"),
                    ("PUT", "/v1/regions/" + Someone, new { primLimit = -1 }, "a negative prim limit"),
                    ("POST", "/v1/regions", With(Region(), "objectCapacity", 5000), "objectCapacity, which limited nothing and is removed"),
                    ("PUT", "/v1/regions/" + Someone, new { objectCapacity = 5000 }, "objectCapacity on an update"),
                    ("POST", "/v1/regions", With(Region(), "product", 5), "a product out of range"),
                    ("POST", "/v1/regions", With(Region(), "access", 2), "an access out of range"),
                    ("POST", "/v1/regions", With(Region(), "outsideIp", "not an ip"), "an outside address that is neither an address nor a name"),
                    ("POST", "/v1/regions", With(Region(), "outsideIp", "2001:db8::1"), "an IPv6 outside address"),
                    ("PUT", "/v1/regions/" + Someone, new { outsideIp = "2001:db8::1" }, "an IPv6 outside address"),
                    ("PUT", "/v1/regions/" + Someone, new { outsideIp = "region-host.example.org.region-host.example.org.region-host.example.org" }, "an outside name over 64 characters"),
                    ("POST", "/v1/regions", With(Region(), "id", Guid.Empty), "the nil id"),
                    ("POST", "/v1/regions", With(Region(), "estateId", 1), "an estate, which a definition has not"),
                    ("POST", "/v1/regions", With(Region(), "status", "online"), "a status, which enabled replaces"),
                    ("POST", "/v1/regions", With(Region(), "godLevel", 250), "a field nobody knows"),
                    ("PUT", "/v1/regions/" + Someone, new { }, "no field to change"),
                    ("PUT", "/v1/regions/" + Someone, new { name = "X" }, "a one-letter name"),
                    ("PUT", "/v1/regions/" + Someone, new { id = Guid.NewGuid() }, "an id, which cannot change"),
                    ("PUT", "/v1/regions/not-a-guid", new { enabled = false }, "an id that is not one"),
                    ("PUT", "/v1/regions/" + Guid.Empty, new { enabled = false }, "the nil id"),
                    ("DELETE", "/v1/regions/not-a-guid", null, "an id that is not one"),
                    ("GET", "/v1/regions/not-a-guid", null, "an id that is not one"),
                    ("GET", "/v1/regions?limit=0", null, "a page of none"),
                    ("GET", "/v1/regions?limit=201", null, "a page past the largest"),
                    ("GET", "/v1/regions?offset=-1", null, "a negative offset"),
                    ("GET", "/v1/regions?offset=100001", null, "an offset past the cap"),
                    ("GET", "/v1/regions?name=", null, "an empty name"),
                    ("GET", "/v1/regions/by-port/abc", null, "a port that is not a number"),
                    ("GET", "/v1/regions/by-port/0", null, "port 0"),
                    ("GET", "/v1/regions/by-port/65536", null, "port 65536"),
                    ("GET", "/v1/regions/by-port/-5", null, "a negative port"),
                    ("GET", "/v1/regions/by-port/9000?format=pdf", null, "an unknown format"),
                    ("GET", "/v1/regions/by-port/9000?host=bad%20host", null, "a host with a space"),
                    ("POST", "/v1/regions/not-a-guid/tokens", new { }, "an id that is not one"),
                    ("POST", "/v1/regions/" + Guid.Empty + "/tokens", new { }, "the nil id"),
                };

                foreach ((string method, string path, object body, string reason) in refused)
                {
                    // Every case holds every scope it could need, so what is refused is the request and not the caller.
                    using HttpResponseMessage response = await auth.Send(new HttpMethod(method), path, both, body);
                    string text = await response.Content.ReadAsStringAsync();
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), method + " " + path + ": " + reason + ": " + text);
                    Assert.That(text, Does.Not.Contain("Only A Name").And.Not.Contain("bad host").And.Not.Contain("Leading").And.Not.Contain("999.1.1.1").And.Not.Contain("not an ip").And.Not.Contain("2001:db8").And.Not.Contain("region-host.example"), "an answer repeats no value of the request");
                }

                // A maker that does not hold regions:read gives away what it does not hold, before anything is read.
                using HttpResponseMessage cannotHold = await auth.Send(HttpMethod.Post, "/v1/regions/" + Someone + "/tokens", maker, new { });
                Assert.That(cannotHold.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "a maker without regions:read gives away what it does not hold");
                Assert.That((await ApiServerFixture.ReadError(cannotHold)).Error, Is.EqualTo("scope_not_held"));
            }
        }

        [Test]
        public async Task TheRegionRoutesAreOneGroupAndOpenApiDescribesEachWithItsErrors()
        {
            using AuthFixture auth = new AuthFixture(moreGroups: Groups());

            Assert.That(Groups().Select(g => g.Name), Is.EqualTo(new[] { "regions" }));

            using JsonDocument document = await OpenApiTests.FetchDocument(auth.Api);
            JsonElement paths = document.RootElement.GetProperty("paths");
            foreach ((string method, string route, _) in Routes)
            {
                Assert.That(paths.TryGetProperty(route, out JsonElement path), Is.True, route);
                Assert.That(path.TryGetProperty(method.ToLowerInvariant(), out JsonElement operation), Is.True, method + " " + route);
                Assert.That(operation.TryGetProperty("operationId", out JsonElement id) && id.GetString().Length > 0, Is.True, method + " " + route + " has a name");
                Assert.That(operation.GetProperty("responses").TryGetProperty("500", out _), Is.True, method + " " + route + " declares its error answers");
                Assert.That(operation.GetProperty("responses").TryGetProperty("403", out _), Is.True, method + " " + route + " says it can be refused");
            }
        }

        [Test]
        public void ARouteThatTakesAnyOfSeveralScopesNeedsAtLeastTwoKnownOnes()
        {
            // The scopes a route names are checked when it is mapped: a typo or a single scope is a programming error, found at start-up.
            using AuthFixture auth = new AuthFixture();
            Assert.Throws<ArgumentException>(() => AccessRules.RequireAnyScope(NullBuilder.Instance, Scopes.RegionsRead));
            Assert.Throws<ArgumentException>(() => AccessRules.RequireAnyScope(NullBuilder.Instance, Scopes.RegionsRead, "regions:reed"));
        }

        private sealed class NullBuilder : IEndpointConventionBuilder
        {
            public static readonly NullBuilder Instance = new NullBuilder();

            public void Add(Action<EndpointBuilder> convention) { }

            public void Finally(Action<EndpointBuilder> finallyConvention) { }
        }

        [Test]
        public void TheDocsListEveryRouteItsScopeAndTheNewErrorCodes()
        {
            string docs = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "docs", "admin-api.md"));

            foreach ((string method, string path, string scope) in Routes)
            {
                string prefix = "| `" + method + " " + path;
                string row = docs.Split('\n').FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal) && l.Length > prefix.Length && "`[? ".Contains(l[prefix.Length]));
                Assert.That(row, Is.Not.Null, "docs/admin-api.md has no row for " + method + " " + path);
                Assert.That(row, Does.Contain("`" + scope + "`"), "the row of " + method + " " + path + " names its scope");
            }

            foreach (string code in new[] { "region_not_found", "region_exists", "location_taken", "port_taken", "owner_required", "definition_invalid" })
                Assert.That(docs, Does.Contain("`" + code + "`"), code);
        }

        private static DirectoryInfo RepositoryRoot()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            return directory;
        }

        // ---- the region XML ----

        // The website toolkit's document, tests/Fixtures/website-toolkit-region.xml, which RegionLoaderWebServerTests loads too: one file, no inline copy. The fixture is SYNTHETIC (its
        // attributes, their order and formats are what the toolkit's documented format and the simulator's loader read, with made-up ids and names), not a capture of a real toolkit's answer.
        private const string RegionId = "11111111-2222-3333-4444-555555555555";
        private const string OwnerId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";

        private static readonly string s_websiteDocument = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "tests", "Fixtures", "website-toolkit-region.xml")).TrimEnd('\r', '\n');

        private static RegionDefinition Welcome(string name = "Welcome Island")
        {
            return new RegionDefinition(Guid.Parse(RegionId), name, 1000, 1001, "0.0.0.0", 9002, "sim.example.org", 9002, false, Guid.Parse(OwnerId), 15000, 0, false, 0, 0, String.Empty, true,
                DateTime.UtcNow, DateTime.UtcNow);
        }

        [Test]
        public void TheRegionXmlCarriesTheCountUnderTheOldNameOnlyBecauseItIsTheToolkitsDocument()
        {
            // The document is the toolkit's, pinned byte for byte below; the toolkit and every reader of it know the count as nonphysical_prim_max, and a simulator reads that name
            // as the count when prim_limit is absent (brief 65), so the new name is not added to it. object_capacity is written as the toolkit writes it, a constant: nothing stores it.
            string xml = RegionXml.Build(new[] { Welcome() });
            Assert.That(xml, Does.Contain("nonphysical_prim_max=\"15000\""));
            Assert.That(xml, Does.Not.Contain("prim_limit"));
            Assert.That(xml, Does.Contain("object_capacity=\"0\""));
        }

        [Test]
        public void TheViewGivesTheCountAsPrimLimitAndAsTheOldFieldAndHasNoObjectCapacity()
        {
            using JsonDocument view = JsonDocument.Parse(JsonSerializer.Serialize(RegionView.Of(Welcome()), new JsonSerializerOptions(JsonSerializerDefaults.Web)));

            Assert.That(view.RootElement.GetProperty("primLimit").GetInt32(), Is.EqualTo(15000));
            Assert.That(view.RootElement.GetProperty("nonphysicalPrimMax").GetInt32(), Is.EqualTo(15000), "the old name, for clients written against it");
            Assert.That(view.RootElement.TryGetProperty("objectCapacity", out _), Is.False);
        }

        [Test]
        public void ARequestThatSendsBothNamesOfTheCountUsesTheNewOne()
        {
            UpdateRegionRequest Request(int? old, int? current) =>
                new UpdateRegionRequest(null, null, null, null, null, null, null, null, null, old, current, null, null, null, null, null, null);

            Assert.That(RegionRoutes.PrimLimitOf(Request(15000, 20000)), Is.EqualTo(20000));
            Assert.That(RegionRoutes.PrimLimitOf(Request(15000, null)), Is.EqualTo(15000));
            Assert.That(RegionRoutes.PrimLimitOf(Request(null, 0)), Is.Zero, "an explicit 0 is the default count, and wins");
            Assert.That(RegionRoutes.PrimLimitOf(Request(15000, 0)), Is.Zero);
            Assert.That(RegionRoutes.PrimLimitOf(Request(null, null)), Is.Null);
        }

        [Test]
        public void TheRegionXmlIsTheDocumentTheWebsiteToolkitServesByteForByte()
        {
            Assert.That(RegionXml.Build(new[] { Welcome() }), Is.EqualTo(s_websiteDocument));
        }

        [Test]
        public void TheRegionXmlHasOneRootForEachDefinitionAndFormatsTheOtherValuesAsTheToolkitDoes()
        {
            RegionDefinition second = Welcome("Second") with
            {
                Id = Guid.Parse("22222222-2222-3333-4444-555555555555"), LocationX = 1002, AllowAlternatePorts = true, ClampPrimSize = true, Product = 3, Access = 1, OutsideIp = "203.0.113.9", InternalAddress = "10.0.0.5",
            };

            XmlDocument document = new XmlDocument();
            document.LoadXml(RegionXml.Build(new[] { Welcome(), second }));

            Assert.That(document.DocumentElement.Name, Is.EqualTo("Regions"));
            Assert.That(document.DocumentElement.ChildNodes.Count, Is.EqualTo(2));
            XmlElement config = (XmlElement)document.DocumentElement.ChildNodes[1].FirstChild;
            Assert.That(config.GetAttribute("sim_UUID"), Is.EqualTo("22222222-2222-3333-4444-555555555555"));
            Assert.That(config.GetAttribute("allow_alternate_ports"), Is.EqualTo("true"), "lower case, as the toolkit writes it");
            Assert.That(config.GetAttribute("clamp_prim_size"), Is.EqualTo("true"));
            Assert.That(config.GetAttribute("region_product"), Is.EqualTo("3"));
            Assert.That(config.GetAttribute("region_access"), Is.EqualTo("1"));
            Assert.That(config.GetAttribute("outside_ip"), Is.EqualTo("203.0.113.9"));
            Assert.That(config.GetAttribute("internal_ip_address"), Is.EqualTo("10.0.0.5"));
        }

        [Test]
        public void TheRegionXmlNeverCarriesAMasterAvatarsNamesOrAPassword()
        {
            string xml = RegionXml.Build(new[] { Welcome() });

            Assert.That(xml, Does.Not.Contain("master_avatar_first").And.Not.Contain("master_avatar_last").And.Not.Contain("master_avatar_pass").And.Not.Contain("password").And.Not.Contain("\"test\""));
        }

        [Test]
        public void ADefinitionThatCannotBeServedIsNamedByItsProblemAndNeverByItsValue()
        {
            Assert.That(RegionXml.Problem(Welcome()), Is.Null);
            Assert.That(RegionXml.Problem(Welcome() with { OwnerId = Guid.Empty }), Does.Contain("no owner"));
            foreach (string bad in new[] { "Bad\uFFFFName", "Bad\uFFFEName", "Bad\u202EName", "Bad\u200BName", "$HOME", "A", "Bell\u0007Name", "Pri\uE000vate" })
            {
                string problem = RegionXml.Problem(Welcome(bad));
                Assert.That(problem, Is.Not.Null, bad);
                Assert.That(bad.Length < 3 || problem.Contains(bad, StringComparison.Ordinal), Is.EqualTo(bad.Length < 3), "the sentence repeats no value");
            }
        }

        [Test]
        public void TheXmlWriterWouldThrowOnANonCharacterWhichIsWhyTheRoutesCheckFirst()
        {
            // The reason for RegionXml.Problem: a stored name with U+FFFF makes the writer throw, which an unguarded route turned into a 500 for the whole port.
            Assert.Throws<ArgumentException>(() => RegionXml.Build(new[] { Welcome("Bad\uFFFFName") }));
        }

        [Test]
        public void ANameWithXmlCharactersIsEscapedAndReadsBack()
        {
            string name = "A&B <\"C\"> 'D'";
            XmlDocument document = new XmlDocument();
            document.LoadXml(RegionXml.Build(new[] { Welcome(name) }));

            Assert.That(((XmlElement)document.DocumentElement.FirstChild.FirstChild).GetAttribute("sim_name"), Is.EqualTo(name));
        }

        [Test]
        public void NoDefinitionsIsAnEmptyRegionsDocument()
        {
            XmlDocument document = new XmlDocument();
            document.LoadXml(RegionXml.Build(Array.Empty<RegionDefinition>()));

            Assert.That(document.DocumentElement.Name, Is.EqualTo("Regions"));
            Assert.That(document.DocumentElement.ChildNodes.Count, Is.EqualTo(0));
        }

        // ---- the rules, as functions ----

        [TestCase("Welcome Island", true)]
        [TestCase("Ab", true)]
        [TestCase("A", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        [TestCase(" Leading", false)]
        [TestCase("Trailing ", false)]
        [TestCase("Tab\there", false)]
        [TestCase("New\nline", false)]
        [TestCase("Emoji \U0001F600", true, TestName = "a character outside the BMP is a character (core upgrade 19, brief 62)")]
        [TestCase("\U0001F600", false, TestName = "one emoji is one character: too short")]
        [TestCase("Bad\uFFFFName", false, TestName = "a non-character U+FFFF")]
        [TestCase("Bad\uFFFENName", false, TestName = "a non-character U+FFFE")]
        [TestCase("Bad\uFDD0Name", false, TestName = "a non-character U+FDD0")]
        [TestCase("Bad\uFDEFName", false, TestName = "a non-character U+FDEF")]
        [TestCase("Bad\u202EName", false, TestName = "a right-to-left override")]
        [TestCase("Bad\u202AName", false, TestName = "a left-to-right embedding")]
        [TestCase("Bad\u2066Name", false, TestName = "a bidirectional isolate")]
        [TestCase("Bad\u200BName", false, TestName = "a zero-width space")]
        [TestCase("Bad\u200DName", false, TestName = "a zero-width joiner")]
        [TestCase("Bad\u2060Name", false, TestName = "a word joiner")]
        [TestCase("Bad\uFEFFName", false, TestName = "a byte order mark")]
        [TestCase("Bad\u00ADName", false, TestName = "a soft hyphen")]
        [TestCase("Pri\uE000vate", false, TestName = "a private-use character")]
        [TestCase("Bad\u2028Name", false, TestName = "a line separator")]
        [TestCase("Bad\u2029Name", false, TestName = "a paragraph separator")]
        [TestCase("Bad\u0085Name", false, TestName = "a next-line control")]
        [TestCase("$HOME", false, TestName = "a leading dollar sign, which the configuration reader replaces by an environment variable")]
        [TestCase("Cost $5 Island", true, TestName = "a dollar sign that does not start the name")]
        [TestCase("\u00A0Lead", false, TestName = "a no-break space at the start")]
        [TestCase("Trail\u3000", false, TestName = "an ideographic space at the end")]
        [TestCase("Caf\u00E9 d\u2019Or", true, TestName = "accents and a typographic apostrophe")]
        [TestCase("\u6771\u4EAC Island", true, TestName = "letters of another script")]
        [TestCase("North-West (1) & Co.", true, TestName = "punctuation")]
        [TestCase("Café d'Or - (north)", true)]
        [TestCase("12345678901234567890123456789012", true)]
        [TestCase("123456789012345678901234567890123", false)]
        public void ANameIs2To32CharactersWithNoControlCharacterNothingOutsideTheBmpAndNoSpaceAtEitherEnd(string name, bool valid)
        {
            Assert.That(RegionDefinitionRules.IsValidName(name), Is.EqualTo(valid));
        }

        [TestCase("0.0.0.0", true)]
        [TestCase("127.0.0.1", true)]
        [TestCase("10.1.2.3", true)]
        [TestCase("::", true)]
        [TestCase("fe80::1", true)]
        [TestCase("1", false)]
        [TestCase("1.2.3", false)]
        [TestCase("256.1.1.1", false)]
        [TestCase("host.example.org", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void AnInternalAddressIsAnIpv4OrIpv6AddressInTextForm(string address, bool valid)
        {
            Assert.That(RegionDefinitionRules.IsValidAddress(address), Is.EqualTo(valid));
        }

        [TestCase("sim.example.org", true)]
        [TestCase("203.0.113.9", true)]
        [TestCase("SYSTEMIP", true)]
        [TestCase("region-a", true)]
        [TestCase("with space", false)]
        [TestCase("bang!", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void AnExternalHostIsLettersDigitsDotsDashesUnderscoresAndColons(string host, bool valid)
        {
            Assert.That(RegionDefinitionRules.IsValidExternalHost(host), Is.EqualTo(valid));
        }

        [TestCase(1, true)]
        [TestCase(65535, true)]
        [TestCase(0, false)]
        [TestCase(65536, false)]
        [TestCase(-1, false)]
        public void APortIs1To65535(int port, bool valid)
        {
            Assert.That(RegionDefinitionRules.IsValidPort(port), Is.EqualTo(valid));
        }

        [Test]
        public void TheOutsideAddressMayBeEmptyAnIPv4AddressOrADnsNameButNotIPv6()
        {
            Assert.That(RegionDefinitionRules.IsValidOutsideIp(String.Empty), Is.True);
            Assert.That(RegionDefinitionRules.IsValidOutsideIp("203.0.113.9"), Is.True);
            Assert.That(RegionDefinitionRules.IsValidOutsideIp("region-host.example.org"), Is.True);
            Assert.That(RegionDefinitionRules.IsValidOutsideIp("not an ip"), Is.False);
            Assert.That(RegionDefinitionRules.IsValidOutsideIp("2001:db8::1"), Is.False);
            Assert.That(RegionDefinitionRules.IsValidOutsideIp(null), Is.False);
        }

        [Test]
        public void ADuplicateKeyErrorNamesItsKeyFromTheEndOfTheMessageSoAValueCannotSteerIt()
        {
            // MySQL writes "Duplicate entry '<value>' for key '<table>.<key>'": a region named after another key must not be read as that key.
            Assert.That(MySQLRegionDefinitions.Taken(1062, DuplicateEntry("UQ_location", "region_definitions.UQ_name")), Is.EqualTo(RegionOutcome.NameTaken));
            Assert.That(MySQLRegionDefinitions.Taken(1062, DuplicateEntry("x' for key 'region_definitions.PRIMARY", "region_definitions.UQ_endpoint")), Is.EqualTo(RegionOutcome.EndpointTaken));
            Assert.That(MySQLRegionDefinitions.Taken(1062, DuplicateEntry("1000-1000", "UQ_location")), Is.EqualTo(RegionOutcome.LocationTaken), "MariaDB writes the key without the table");
            Assert.That(MySQLRegionDefinitions.Taken(1062, DuplicateEntry("abc", "region_definitions.PRIMARY")), Is.EqualTo(RegionOutcome.IdTaken));
            Assert.That(MySQLRegionDefinitions.Taken(1062, DuplicateEntry("abc", "region_definitions.something_else")), Is.Null);
            Assert.That(MySQLRegionDefinitions.Taken(1213, DuplicateEntry("abc", "region_definitions.UQ_name")), Is.Null, "only a duplicate-key error is one");
        }

        private static string DuplicateEntry(string value, string key)
        {
            return "Duplicate entry '" + value + "' for key '" + key + "'";
        }
    }
}
