using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Estates;
using Halcyon.Data.MySQL;
using Halcyon.Security;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The <c>estates</c> routes of handoff brief 43 stage 3 through HTTP, with delegates that stand for the estate tables (the real data layer is tested against MySQL in the integration tests): the minimum of
    /// ADR 0033 point 2.6, one scope per route, an owner or manager must be an account, a region must be one the grid knows, and a change of owner or manager revokes the accounts' tokens.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class EstateRouteTests
    {
        private sealed class Recorder : IPrincipalInvalidator
        {
            public readonly List<(Guid User, string Reason)> Calls = new List<(Guid, string)>();

            public RevocationOutcome InvalidateUser(UUID userId, string reason)
            {
                lock (Calls) Calls.Add((userId.Guid, reason));
                return RevocationOutcome.Applied;
            }
        }

        private sealed class Fixture : IDisposable
        {
            public readonly AuthFixture Auth;
            public readonly Recorder Invalidations = new Recorder();
            private readonly IPrincipalInvalidator m_before = PrincipalInvalidation.Current;

            public readonly Dictionary<uint, (string Name, Guid Owner, List<Guid> Managers)> Estates = new Dictionary<uint, (string, Guid, List<Guid>)>();
            public readonly Dictionary<Guid, uint> Map = new Dictionary<Guid, uint>();
            public readonly HashSet<Guid> Definitions = new HashSet<Guid>();
            public readonly HashSet<Guid> Accounts = new HashSet<Guid>();
            public readonly HashSet<Guid> Running = new HashSet<Guid>();

            public Fixture()
            {
                PrincipalInvalidation.Current = Invalidations;
                EstateControl control = new EstateControl
                {
                    List = (skip, take) => Estates.OrderBy(e => e.Key).Skip(skip).Take(take).Select(e => new EstateSummary(e.Key, e.Value.Name, e.Value.Owner, Map.Count(m => m.Value == e.Key))).ToList(),
                    Find = id => Estates.TryGetValue(id, out var e) ? new EstateDetail(id, e.Name, e.Owner, e.Managers.ToList(), Map.Where(m => m.Value == id).Select(m => m.Key).ToList()) : null,
                    RegionKnown = region => Map.ContainsKey(region) || Definitions.Contains(region),
                    Assign = (region, estate) =>
                    {
                        if (!Estates.ContainsKey(estate))
                            return new EstateAssignment(false, null);
                        uint? previous = Map.TryGetValue(region, out uint was) ? was : null;
                        Map[region] = estate;
                        return new EstateAssignment(true, previous);
                    },
                    SetOwner = (estate, owner) =>
                    {
                        if (!Estates.TryGetValue(estate, out var e))
                            return null;
                        Guid before = e.Owner;
                        Estates[estate] = (e.Name, owner, e.Managers);
                        return before;
                    },
                    SetManagers = (estate, managers) =>
                    {
                        if (!Estates.TryGetValue(estate, out var e))
                            return null;
                        List<Guid> before = e.Managers.ToList();
                        Estates[estate] = (e.Name, e.Owner, managers.ToList());
                        return before;
                    },
                    RunningRegions = estate => Map.Where(m => m.Value == estate && Running.Contains(m.Key)).Select(m => m.Key).ToList(),
                    AccountExists = Accounts.Contains,
                };
                Auth = new AuthFixture(null, moreGroups: new[] { EstateRoutes.Group(control) });
            }

            public async Task<string> Token(params string[] scopes)
            {
                string admin = await Auth.TokenFor("Grid Owner");
                using HttpResponseMessage made = await Auth.Send(HttpMethod.Post, "/v1/tokens", admin, new { label = "test", scopes });
                Assert.That(made.StatusCode, Is.EqualTo(HttpStatusCode.Created), await made.Content.ReadAsStringAsync());
                return JsonDocument.Parse(await made.Content.ReadAsStringAsync()).RootElement.GetProperty("token").GetString();
            }

            public async Task<(HttpStatusCode Status, JsonElement Body)> Call(HttpMethod method, string path, string token, object json = null)
            {
                using HttpRequestMessage request = AuthFixture.With(method, path, token, json);
                using HttpResponseMessage response = await Auth.Http.SendAsync(request);
                string text = await response.Content.ReadAsStringAsync();
                return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
            }

            public void Dispose()
            {
                PrincipalInvalidation.Current = m_before;
                Auth.Dispose();
            }
        }

        [Test]
        public async Task EstatesAreListedAndShownWithEstatesReadAndNeverWithTheirOtherSettings()
        {
            using Fixture f = new Fixture();
            Guid owner = Guid.NewGuid();
            Guid manager = Guid.NewGuid();
            Guid region = Guid.NewGuid();
            f.Estates[7] = ("Seven", owner, new List<Guid> { manager });
            f.Estates[9] = ("Nine", owner, new List<Guid>());
            f.Map[region] = 7;
            string reader = await f.Token("estates:read");

            (HttpStatusCode list, JsonElement listBody) = await f.Call(HttpMethod.Get, "/v1/estates", reader);
            Assert.That(list, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(listBody.GetProperty("estates").EnumerateArray().Select(e => (e.GetProperty("id").GetUInt32(), e.GetProperty("name").GetString(), e.GetProperty("regions").GetInt32())),
                Is.EqualTo(new[] { (7u, "Seven", 1), (9u, "Nine", 0) }));

            (HttpStatusCode one, JsonElement oneBody) = await f.Call(HttpMethod.Get, "/v1/estates/7", reader);
            Assert.That(one, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((oneBody.GetProperty("name").GetString(), oneBody.GetProperty("ownerId").GetString()), Is.EqualTo(("Seven", owner.ToString("D"))));
            Assert.That(oneBody.GetProperty("managers").EnumerateArray().Select(m => m.GetString()), Is.EqualTo(new[] { manager.ToString("D") }));
            Assert.That(oneBody.GetProperty("regions").EnumerateArray().Select(m => m.GetString()), Is.EqualTo(new[] { region.ToString("D") }));

            (HttpStatusCode none, JsonElement noneBody) = await f.Call(HttpMethod.Get, "/v1/estates/8", reader);
            Assert.That((none, noneBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.NotFound, "estate_not_found")));
            foreach (string bad in new[] { "0", "07", "-1", "+7", " 7", "7x", "99999999999", "abc", "1.5" })
                Assert.That((await f.Call(HttpMethod.Get, "/v1/estates/" + Uri.EscapeDataString(bad), reader)).Status, Is.EqualTo(HttpStatusCode.NotFound), bad);
            Assert.That((await f.Call(HttpMethod.Get, "/v1/estates?limit=0", reader)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.Call(HttpMethod.Get, "/v1/estates?limit=201", reader)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            (_, JsonElement page) = await f.Call(HttpMethod.Get, "/v1/estates?offset=0&limit=1", reader);
            Assert.That((page.GetProperty("estates").GetArrayLength(), page.GetProperty("next").GetInt32()), Is.EqualTo((1, 1)), "a full page says where the next starts");
            (_, JsonElement last) = await f.Call(HttpMethod.Get, "/v1/estates?offset=1&limit=5", reader);
            Assert.That((last.GetProperty("estates").GetArrayLength(), last.GetProperty("next").ValueKind), Is.EqualTo((1, JsonValueKind.Null)), "a short page is the end");
        }

        [Test]
        public async Task ARegionIsPutInAnEstateReplacingItsOldOneAndOnlyARegionTheGridKnowsAndOnlyAnExistingEstate()
        {
            using Fixture f = new Fixture();
            Guid owner = Guid.NewGuid();
            f.Estates[7] = ("Seven", owner, new List<Guid>());
            f.Estates[9] = ("Nine", owner, new List<Guid>());
            Guid defined = Guid.NewGuid();
            Guid running = Guid.NewGuid();
            f.Definitions.Add(defined);
            f.Map[running] = 7;
            string writer = await f.Token("estates:write", "estates:read");

            (HttpStatusCode first, JsonElement firstBody) = await f.Call(HttpMethod.Put, "/v1/estates/9/regions/" + defined, writer);
            Assert.That(first, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((firstBody.GetProperty("estateId").GetUInt32(), firstBody.GetProperty("regionId").GetString(), firstBody.GetProperty("previousEstateId").ValueKind), Is.EqualTo((9u, defined.ToString("D"), JsonValueKind.Null)),
                "a defined region that has never run had no estate");
            Assert.That(f.Map[defined], Is.EqualTo(9u));

            (_, JsonElement moved) = await f.Call(HttpMethod.Put, "/v1/estates/9/regions/" + running, writer);
            Assert.That((moved.GetProperty("previousEstateId").GetUInt32(), f.Map[running]), Is.EqualTo((7u, 9u)), "it left estate 7");
            (_, JsonElement again) = await f.Call(HttpMethod.Put, "/v1/estates/9/regions/" + running, writer);
            Assert.That(again.GetProperty("previousEstateId").GetUInt32(), Is.EqualTo(9u), "idempotent: the same call again says it was already there");

            (HttpStatusCode noEstate, JsonElement noEstateBody) = await f.Call(HttpMethod.Put, "/v1/estates/12/regions/" + defined, writer);
            Assert.That((noEstate, noEstateBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.NotFound, "estate_not_found")));
            (HttpStatusCode noRegion, JsonElement noRegionBody) = await f.Call(HttpMethod.Put, "/v1/estates/9/regions/" + Guid.NewGuid(), writer);
            Assert.That((noRegion, noRegionBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.NotFound, "region_not_found")));
            Assert.That((await f.Call(HttpMethod.Put, "/v1/estates/9/regions/" + Guid.Empty, writer)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.Call(HttpMethod.Put, "/v1/estates/9/regions/not-a-uuid", writer)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(f.Map.Count, Is.EqualTo(2), "a refused request wrote nothing");
        }

        [Test]
        public async Task TheOwnerIsSetToAnExistingAccountAndBothOwnersTokensAreRevoked()
        {
            using Fixture f = new Fixture();
            Guid oldOwner = Guid.NewGuid();
            Guid newOwner = Guid.NewGuid();
            f.Estates[7] = ("Seven", oldOwner, new List<Guid>());
            f.Accounts.Add(newOwner);
            f.Accounts.Add(oldOwner);
            string writer = await f.Token("estates:write");

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Put, "/v1/estates/7/owner", writer, new { ownerId = newOwner.ToString() });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((body.GetProperty("ownerId").GetString(), body.GetProperty("previousOwnerId").GetString(), body.GetProperty("revocation").GetString()), Is.EqualTo((newOwner.ToString("D"), oldOwner.ToString("D"), "applied")));
            Assert.That(f.Estates[7].Owner, Is.EqualTo(newOwner));
            Assert.That(f.Invalidations.Calls.Select(c => c.User), Is.EquivalentTo(new[] { oldOwner, newOwner }));

            f.Invalidations.Calls.Clear();
            (_, JsonElement same) = await f.Call(HttpMethod.Put, "/v1/estates/7/owner", writer, new { ownerId = newOwner.ToString() });
            Assert.That(same.GetProperty("revocation").GetString(), Is.EqualTo("not_needed"), "already the owner: nothing changed, nothing revoked");
            Assert.That(f.Invalidations.Calls, Is.Empty);

            (HttpStatusCode noUser, JsonElement noUserBody) = await f.Call(HttpMethod.Put, "/v1/estates/7/owner", writer, new { ownerId = Guid.NewGuid().ToString() });
            Assert.That((noUser, noUserBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.NotFound, "user_not_found")));
            Assert.That((await f.Call(HttpMethod.Put, "/v1/estates/8/owner", writer, new { ownerId = newOwner.ToString() })).Body.GetProperty("error").GetString(), Is.EqualTo("estate_not_found"));
            foreach (object bad in new object[] { new { }, new { ownerId = "nope" }, new { ownerId = Guid.Empty.ToString() } })
                Assert.That((await f.Call(HttpMethod.Put, "/v1/estates/7/owner", writer, bad)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(f.Estates[7].Owner, Is.EqualTo(newOwner), "no refused request changed the owner");
        }

        [Test]
        public async Task AnOwnerOrManagersChangeIsRefusedWhileARegionOfTheEstateIsRunningBecauseItWouldWriteTheOldOnesBack()
        {
            using Fixture f = new Fixture();
            Guid oldOwner = Guid.NewGuid();
            Guid newOwner = Guid.NewGuid();
            Guid region = Guid.NewGuid();
            f.Estates[7] = ("Seven", oldOwner, new List<Guid>());
            f.Accounts.UnionWith(new[] { oldOwner, newOwner });
            f.Map[region] = 7;
            f.Running.Add(region);
            string writer = await f.Token("estates:write");

            (HttpStatusCode owner, JsonElement ownerBody) = await f.Call(HttpMethod.Put, "/v1/estates/7/owner", writer, new { ownerId = newOwner.ToString() });
            (HttpStatusCode managers, JsonElement managersBody) = await f.Call(HttpMethod.Put, "/v1/estates/7/managers", writer, new { managers = new[] { newOwner.ToString() } });

            Assert.That((owner, ownerBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.Conflict, "estate_region_running")));
            Assert.That((managers, managersBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.Conflict, "estate_region_running")));
            Assert.That(ownerBody.GetProperty("message").GetString(), Does.Contain("offline"));
            Assert.That(f.Estates[7].Owner, Is.EqualTo(oldOwner), "nothing was written");
            Assert.That(f.Estates[7].Managers, Is.Empty);
            Assert.That(f.Invalidations.Calls, Is.Empty, "nothing was revoked");

            f.Running.Clear();
            Assert.That((await f.Call(HttpMethod.Put, "/v1/estates/7/owner", writer, new { ownerId = newOwner.ToString() })).Status, Is.EqualTo(HttpStatusCode.OK), "with the region offline it goes through");
            Assert.That((await f.Call(HttpMethod.Put, "/v1/estates/9/owner", writer, new { ownerId = newOwner.ToString() })).Body.GetProperty("error").GetString(), Is.EqualTo("estate_not_found"));
        }

        [Test]
        public async Task TheManagersAreReplacedByAListOfExistingAccountsAndOnlyTheChangedOnesAreRevoked()
        {
            using Fixture f = new Fixture();
            Guid kept = Guid.NewGuid();
            Guid dropped = Guid.NewGuid();
            Guid added = Guid.NewGuid();
            f.Estates[7] = ("Seven", Guid.NewGuid(), new List<Guid> { kept, dropped });
            f.Accounts.UnionWith(new[] { kept, dropped, added });
            string writer = await f.Token("estates:write");

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Put, "/v1/estates/7/managers", writer, new { managers = new[] { kept.ToString(), added.ToString(), added.ToString() } });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("managers").EnumerateArray().Select(m => m.GetString()), Is.EqualTo(new[] { kept.ToString("D"), added.ToString("D") }), "a repeated id is one manager");
            Assert.That(body.GetProperty("added").EnumerateArray().Select(m => m.GetString()), Is.EqualTo(new[] { added.ToString("D") }));
            Assert.That(body.GetProperty("removed").EnumerateArray().Select(m => m.GetString()), Is.EqualTo(new[] { dropped.ToString("D") }));
            Assert.That(f.Invalidations.Calls.Select(c => c.User), Is.EquivalentTo(new[] { added, dropped }), "the manager who stayed is not revoked");

            (HttpStatusCode noUser, JsonElement noUserBody) = await f.Call(HttpMethod.Put, "/v1/estates/7/managers", writer, new { managers = new[] { kept.ToString(), Guid.NewGuid().ToString() } });
            Assert.That((noUser, noUserBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.NotFound, "user_not_found")));
            Assert.That(f.Estates[7].Managers, Is.EqualTo(new[] { kept, added }), "nothing changed");
            Assert.That((await f.Call(HttpMethod.Put, "/v1/estates/7/managers", writer, new { managers = Array.Empty<string>() })).Status, Is.EqualTo(HttpStatusCode.OK), "an empty list clears them");
            Assert.That((await f.Call(HttpMethod.Put, "/v1/estates/7/managers", writer, new { })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.Call(HttpMethod.Put, "/v1/estates/7/managers", writer, new { managers = new[] { "x" } })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.Call(HttpMethod.Put, "/v1/estates/7/managers", writer, new { managers = Enumerable.Range(0, 101).Select(_ => Guid.NewGuid().ToString()).ToArray() })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.Call(HttpMethod.Put, "/v1/estates/9/managers", writer, new { managers = new[] { kept.ToString() } })).Body.GetProperty("error").GetString(), Is.EqualTo("estate_not_found"));
        }

        [Test]
        public async Task EveryEstateRouteFoundFromTheEndpointMetadataRequiresExactlyItsScopeAndAReadRouteNeverNeedsAWriteScope()
        {
            using Fixture f = new Fixture();
            Guid account = Guid.NewGuid();
            f.Estates[7] = ("Seven", account, new List<Guid>());
            f.Accounts.Add(account);

            // From the metadata, so a route added to the group later is tried too, and a mis-scoped one fails: a GET reads (estates:read), everything else writes (estates:write).
            var routes = f.Auth.Api.Server.RouteEndpoints
                .Where(e => e.RoutePattern.RawText == "/v1/estates" || e.RoutePattern.RawText.StartsWith("/v1/estates/"))
                .SelectMany(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>().HttpMethods.Select(m => (Method: m, Pattern: e.RoutePattern.RawText, Scope: e.Metadata.GetMetadata<AccessRule>().Scope)))
                .ToList();
            Assert.That(routes.Count, Is.GreaterThanOrEqualTo(5), "list, show, put region, put owner, put managers");
            foreach ((string method, string pattern, string scope) in routes)
                Assert.That(scope, Is.EqualTo(method == "GET" ? "estates:read" : "estates:write"), method + " " + pattern + " is named with the wrong scope");

            string reader = await f.Token("estates:read");
            string writer = await f.Token("estates:write");
            string others = await f.Token(AdminScopes.Grantable.Where(sc => !sc.StartsWith("estates:")).ToArray());
            foreach ((string method, string pattern, string scope) in routes)
            {
                string path = pattern.Replace("{id}", "7").Replace("{regionId}", Guid.NewGuid().ToString());
                object body = pattern.EndsWith("/owner") ? new { ownerId = account.ToString() } : pattern.EndsWith("/managers") ? new { managers = new[] { account.ToString() } } : null;
                HttpMethod http = new HttpMethod(method);
                string held = scope == "estates:read" ? reader : writer;
                string wrong = scope == "estates:read" ? writer : reader;
                string where = method + " " + pattern;

                Assert.That((await f.Call(http, path, null, body)).Status, Is.EqualTo(HttpStatusCode.Unauthorized), where + ", no token");
                Assert.That((await f.Call(http, path, wrong, body)).Status, Is.EqualTo(HttpStatusCode.Forbidden), where + ", the other estates scope");
                Assert.That((await f.Call(http, path, others, body)).Status, Is.EqualTo(HttpStatusCode.Forbidden), where + ", every scope but the estates ones");
                Assert.That((await f.Call(http, path, held, body)).Status, Is.Not.EqualTo(HttpStatusCode.Forbidden), where + ", its own scope");
            }

            Assert.That(f.Estates[7].Owner, Is.EqualTo(account), "no refused request changed the estate");
        }
    }
}
