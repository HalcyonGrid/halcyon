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
using OpenSim.Data.MySQL;
using OpenSim.Framework.Communications;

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

        private static async Task<string> RegionToken(AuthFixture auth, int port)
        {
            IssuedToken issued = await auth.Store.CreateAsync(new NewPrincipal
            {
                Kind = PrincipalKind.Region,
                UserId = Guid.NewGuid(),
                UserName = "maker",
                Scopes = new[] { Scopes.RegionSelf },
                Label = "region",
                RegionPort = port,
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

                // A region token with no port is no region token at all.
                string portless = (await auth.Store.CreateAsync(new NewPrincipal { Kind = PrincipalKind.Region, UserId = Guid.NewGuid(), Scopes = new[] { Scopes.RegionSelf }, Label = "x" })).Token;
                using (HttpResponseMessage response = await auth.Send(HttpMethod.Get, "/v1/regions/by-port/9100", portless))
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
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
                    ("POST", "/v1/regions", Region(name: "Emoji \U0001F600 Land"), "a character outside the BMP"),
                    ("POST", "/v1/regions", Region(x: 1048576), "a coordinate out of range"),
                    ("POST", "/v1/regions", Region(port: 0), "port 0"),
                    ("POST", "/v1/regions", Region(port: 65536), "port 65536"),
                    ("POST", "/v1/regions", Region(host: "bad host!"), "a space and a bang in a host"),
                    ("POST", "/v1/regions", With(Region(), "internalAddress", "999.1.1.1"), "an address that is not one"),
                    ("POST", "/v1/regions", With(Region(), "internalAddress", "1"), "a short IPv4 address"),
                    ("POST", "/v1/regions", With(Region(), "httpPort", 70000), "an http port out of range"),
                    ("POST", "/v1/regions", With(Region(), "nonphysicalPrimMax", 1000001), "a limit out of range"),
                    ("POST", "/v1/regions", With(Region(), "product", 5), "a product out of range"),
                    ("POST", "/v1/regions", With(Region(), "access", 2), "an access out of range"),
                    ("POST", "/v1/regions", With(Region(), "outsideIp", "not-an-ip"), "an outside address that is not one"),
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
                    Assert.That(text, Does.Not.Contain("Only A Name").And.Not.Contain("bad host").And.Not.Contain("Leading").And.Not.Contain("999.1.1.1").And.Not.Contain("not-an-ip"), "an answer repeats no value of the request");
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

            foreach (string code in new[] { "region_not_found", "region_exists", "location_taken", "port_taken" })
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

        // The website toolkit's document as RegionLoaderWebServerTests pins it (its attributes, in its order, with its formats), without the made-up future attribute.
        private const string RegionId = "11111111-2222-3333-4444-555555555555";
        private const string OwnerId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";

        private static readonly string s_websiteDocument =
            "<Regions><Root><Config " +
            "sim_UUID=\"" + RegionId + "\" " +
            "sim_name=\"Welcome Island\" " +
            "sim_location_x=\"1000\" " +
            "sim_location_y=\"1001\" " +
            "internal_ip_address=\"0.0.0.0\" " +
            "internal_ip_port=\"9002\" " +
            "allow_alternate_ports=\"false\" " +
            "external_host_name=\"sim.example.org\" " +
            "master_avatar_uuid=\"" + OwnerId + "\" " +
            "lastmap_uuid=\"00000000-0000-0000-0000-000000000000\" " +
            "lastmap_refresh=\"0\" " +
            "nonphysical_prim_max=\"15000\" " +
            "physical_prim_max=\"0\" " +
            "clamp_prim_size=\"false\" " +
            "object_capacity=\"0\" " +
            "region_product=\"0\" " +
            "region_access=\"0\" " +
            "outside_ip=\"\" " +
            "/></Root></Regions>";

        private static RegionDefinition Welcome(string name = "Welcome Island")
        {
            return new RegionDefinition(Guid.Parse(RegionId), name, 1000, 1001, "0.0.0.0", 9002, "sim.example.org", 9002, false, Guid.Parse(OwnerId), 15000, 0, false, 0, 0, 0, String.Empty, true,
                DateTime.UtcNow, DateTime.UtcNow);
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
        public void ADefinitionWithNoOwnerCarriesTheMasterAvatarNamesTheSimulatorWouldOtherwiseAskFor()
        {
            XmlDocument document = new XmlDocument();
            document.LoadXml(RegionXml.Build(new[] { Welcome() with { OwnerId = Guid.Empty } }));
            XmlElement config = (XmlElement)document.DocumentElement.FirstChild.FirstChild;

            Assert.That(config.GetAttribute("master_avatar_uuid"), Is.EqualTo("00000000-0000-0000-0000-000000000000"));
            Assert.That(config.HasAttribute("master_avatar_first") && config.HasAttribute("master_avatar_last") && config.HasAttribute("master_avatar_pass"), Is.True);

            document.LoadXml(RegionXml.Build(new[] { Welcome() }));
            Assert.That(((XmlElement)document.DocumentElement.FirstChild.FirstChild).HasAttribute("master_avatar_first"), Is.False, "the toolkit's document, which has an owner, is not changed");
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
        [TestCase("Emoji \U0001F600", false)]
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
        public void TheOutsideAddressMayBeEmptyOrAnAddress()
        {
            Assert.That(RegionDefinitionRules.IsValidOutsideIp(String.Empty), Is.True);
            Assert.That(RegionDefinitionRules.IsValidOutsideIp("203.0.113.9"), Is.True);
            Assert.That(RegionDefinitionRules.IsValidOutsideIp("not-an-ip"), Is.False);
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
