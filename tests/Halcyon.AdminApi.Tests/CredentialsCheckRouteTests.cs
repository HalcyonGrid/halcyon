using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Operations;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// <c>POST /v1/users/credentials:check</c> (ADR 0052 point 4) as the API serves it: the scope, the rate class, the shape of the request and of the answers, the address rules, the audit line, the metric, and that nothing of
    /// a request is stored. What decides the answer (the throttle, the password, the second factor) is the framework's <see cref="CredentialCheck"/>, held by the user server's tests and the integration tests; here a stand-in answers.
    /// </summary>
    [TestFixture]
    public sealed class CredentialsCheckRouteTests
    {
        private const string Path = "/v1/users/credentials:check";
        private const string Visitor = "203.0.113.7";
        private const string SecretPassword = "hunter2-the-secret-password";
        private const string SecretName = "Jane Doe";
        private const string SecretCode = "482913";

        /// <summary>The user server's side of the route, as a test steers it.</summary>
        private sealed class Probe
        {
            public readonly ConcurrentQueue<CredentialRequest> Seen = new ConcurrentQueue<CredentialRequest>();
            public volatile bool On = true;
            public Func<CredentialRequest, CredentialAnswer> Answer = request => new CredentialAnswer(CredentialResult.Refused);
            public TrustedProxies Proxies = TrustedProxies.None;

            public int Calls => Seen.Count;

            public CredentialsControl Control => new CredentialsControl
            {
                Enabled = () => On,
                Check = request =>
                {
                    Seen.Enqueue(request);
                    return Answer(request);
                },
                TrustedProxies = Proxies,
            };
        }

        /// <summary>A store that says it was asked, to hold that this route never touches the idempotency record.</summary>
        private sealed class WatchedIdempotency : IIdempotencyStore
        {
            private readonly MemoryIdempotencyStore m_inner = new MemoryIdempotencyStore();
            public int Calls;

            public Task<IdempotencyRecord> TryReserveAsync(string key, string bodyHash) { Interlocked.Increment(ref Calls); return m_inner.TryReserveAsync(key, bodyHash); }
            public Task CompleteAsync(string key, string bodyHash, int status, string body, string location) { Interlocked.Increment(ref Calls); return m_inner.CompleteAsync(key, bodyHash, status, body, location); }
            public Task ReleaseAsync(string key) { Interlocked.Increment(ref Calls); return m_inner.ReleaseAsync(key); }
            public void Dispose() { m_inner.Dispose(); }
        }

        private static AuthFixture Fixture(Probe probe, Action<AdminApiSettings> configure = null, TimeProvider clock = null, IIdempotencyStore idempotency = null)
        {
            AdminApiRouteGroup group = new AdminApiRouteGroup("users", routes => CredentialsRoutes.Map(routes, probe.Control, clock));
            return new AuthFixture(configure, moreGroups: new[] { group }, idempotencyStore: idempotency);
        }

        private static async Task<string> Account(AuthFixture auth, string name, params string[] scopes)
        {
            string[] names = name.Split(' ');
            auth.Accounts.Grant(auth.Accounts.Add(names[0], names[1], AuthFixture.Password, 0), scopes.Concat(new[] { Scopes.AuthLogin }));
            return await auth.TokenFor(name);
        }

        private static Task<string> Website(AuthFixture auth, string name = "Web Site")
        {
            return Account(auth, name, Scopes.UsersAuthenticate);
        }

        private static string Json(object body)
        {
            return JsonSerializer.Serialize(body);
        }

        private static string Good(string address = Visitor, string code = null)
        {
            return code == null
                ? Json(new { name = SecretName, password = SecretPassword, address })
                : Json(new { name = SecretName, password = SecretPassword, code, address });
        }

        private static async Task<(HttpStatusCode Status, string Text, HttpResponseMessage Response)> Post(AuthFixture auth, string token, string json, Action<HttpRequestMessage> shape = null)
        {
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, Path);
            if (token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (json != null)
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            shape?.Invoke(request);
            HttpResponseMessage response = await auth.Http.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, text, response);
        }

        private static string Result(string text)
        {
            using JsonDocument body = JsonDocument.Parse(text);
            return body.RootElement.GetProperty("result").GetString();
        }

        // ---- who may ask ----

        [Test]
        public async Task ItNeedsTheScopeAndNoOtherScopeOpensIt()
        {
            Probe probe = new Probe();
            using AuthFixture auth = Fixture(probe);
            string everythingElse = await Account(auth, "Cred Other", AdminScopes.Grantable.Where(s => s != Scopes.UsersAuthenticate).ToArray());
            string website = await Website(auth);

            Assert.That((await Post(auth, null, Good())).Status, Is.EqualTo(HttpStatusCode.Unauthorized), "no token");
            Assert.That((await Post(auth, everythingElse, Good())).Status, Is.EqualTo(HttpStatusCode.Forbidden), "users:write, users:read and every scope but users:authenticate");
            Assert.That((await Post(auth, website, Good())).Status, Is.EqualTo(HttpStatusCode.OK), "users:authenticate alone");
            Assert.That(probe.Calls, Is.EqualTo(1), "the two refused callers were never asked about anyone");
        }

        [Test]
        public async Task AServiceTokenHoldingTheScopeWorksAndOneWithoutItIsRefused()
        {
            Probe probe = new Probe();
            using AuthFixture auth = Fixture(probe);
            string admin = await auth.TokenFor("Grid Owner");

            async Task<string> ServiceToken(params string[] scopes)
            {
                using HttpResponseMessage made = await auth.Send(HttpMethod.Post, "/v1/tokens", admin, new { label = "website", scopes });
                Assert.That(made.StatusCode, Is.EqualTo(HttpStatusCode.Created), await made.Content.ReadAsStringAsync());
                return JsonDocument.Parse(await made.Content.ReadAsStringAsync()).RootElement.GetProperty("token").GetString();
            }

            string with = await ServiceToken(Scopes.UsersAuthenticate);
            string without = await ServiceToken(Scopes.UsersWrite, Scopes.UsersRead);

            Assert.That((await Post(auth, with, Good())).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Post(auth, without, Good())).Status, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        [Test]
        public async Task TheRouteIsAPostOnly()
        {
            Probe probe = new Probe();
            using AuthFixture auth = Fixture(probe);
            string website = await Website(auth);

            using HttpResponseMessage get = await auth.Send(HttpMethod.Get, Path, website);

            Assert.That(get.StatusCode, Is.EqualTo(HttpStatusCode.MethodNotAllowed));
            Assert.That(probe.Calls, Is.Zero);
        }

        // ---- the answers ----

        [Test]
        public async Task GoodAnswersTheAccountAsStoredAndNothingMore()
        {
            Probe probe = new Probe();
            Guid id = Guid.NewGuid();
            probe.Answer = request => new CredentialAnswer(CredentialResult.Good, id, "Jane", "Doe");
            using AuthFixture auth = Fixture(probe);
            string website = await Website(auth);

            (HttpStatusCode status, string text, HttpResponseMessage response) = await Post(auth, website, Good());
            using (response)
            {
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
                using JsonDocument body = JsonDocument.Parse(text);
                Assert.That(body.RootElement.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[] { "result", "userId", "firstName", "lastName" }));
                Assert.That(body.RootElement.GetProperty("result").GetString(), Is.EqualTo("good"));
                Assert.That(body.RootElement.GetProperty("userId").GetString(), Is.EqualTo(id.ToString("D")));
                Assert.That(body.RootElement.GetProperty("firstName").GetString(), Is.EqualTo("Jane"));
                Assert.That(body.RootElement.GetProperty("lastName").GetString(), Is.EqualTo("Doe"));
                Assert.That(response.Headers.CacheControl?.NoStore, Is.True, "an answer about a password is never kept by a cache");
            }
        }

        [Test]
        public async Task GoodWithARecoveryCodeSaysSoAndAnotherGoodDoesNot()
        {
            Probe probe = new Probe();
            Guid id = Guid.NewGuid();
            probe.Answer = request => new CredentialAnswer(CredentialResult.Good, id, "Jane", "Doe", RecoveryCode: request.Code == "ABCD-EFGH-IJKL-MNOP");
            using AuthFixture auth = Fixture(probe);
            string website = await Website(auth);

            string recovery = (await Post(auth, website, Good(code: "ABCD-EFGH-IJKL-MNOP"))).Text;
            string ordinary = (await Post(auth, website, Good(code: SecretCode))).Text;

            using (JsonDocument body = JsonDocument.Parse(recovery))
            {
                Assert.That(body.RootElement.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[] { "result", "userId", "firstName", "lastName", "recoveryCode" }));
                Assert.That(body.RootElement.GetProperty("recoveryCode").GetBoolean(), Is.True);
            }
            Assert.That(ordinary, Does.Not.Contain("recoveryCode"));
        }

        [Test]
        public async Task SecondFactorAndRefusedAreOneShapeEachAndRefusedIsTheSameBytesWhateverTheReason()
        {
            Probe probe = new Probe();
            using AuthFixture auth = Fixture(probe);
            string website = await Website(auth);

            probe.Answer = request => new CredentialAnswer(CredentialResult.SecondFactor, Guid.NewGuid(), "Jane", "Doe");
            (HttpStatusCode secondStatus, string second, _) = await Post(auth, website, Good());
            Assert.That(secondStatus, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(second, Is.EqualTo("{\"result\":\"second_factor\"}"), "nothing of the account is told to a caller that has not the second factor");

            // The framework says "refused" whatever the reason and whether or not the name was an account (the account id is for the audit line only).
            List<string> bodies = new List<string>();
            foreach (Guid? account in new Guid?[] { null, Guid.NewGuid(), Guid.NewGuid() })
            {
                probe.Answer = request => new CredentialAnswer(CredentialResult.Refused, account);
                (HttpStatusCode status, string text, HttpResponseMessage response) = await Post(auth, website, Good());
                using (response)
                {
                    Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
                    Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/json"));
                }
                bodies.Add(text);
            }

            Assert.That(bodies.Distinct().Single(), Is.EqualTo("{\"result\":\"refused\"}"), "byte for byte");
        }

        [Test]
        public async Task UnavailableIs503AndSaysNothingAboutTheAccount()
        {
            Probe probe = new Probe();
            probe.Answer = request => new CredentialAnswer(CredentialResult.Unavailable, Guid.NewGuid());
            using AuthFixture auth = Fixture(probe);
            string website = await Website(auth);

            (HttpStatusCode status, string text, _) = await Post(auth, website, Good());

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            using JsonDocument body = JsonDocument.Parse(text);
            Assert.That(body.RootElement.GetProperty("error").GetString(), Is.EqualTo("unavailable"));
            Assert.That(text, Does.Not.Contain("userId").And.Not.Contain(SecretName));
        }

        [Test]
        public async Task WhatTheCheckIsGivenIsWhatWasSent()
        {
            Probe probe = new Probe();
            using AuthFixture auth = Fixture(probe);
            string website = await Website(auth);

            await Post(auth, website, Good(code: SecretCode));
            await Post(auth, website, Good());
            await Post(auth, website, Json(new { name = SecretName, password = SecretPassword, code = (string)null, address = Visitor }));

            CredentialRequest[] seen = probe.Seen.ToArray();
            Assert.That(seen.Select(r => (r.Name, r.Password, r.Code, r.Address.ToString())), Is.EqualTo(new[]
            {
                (SecretName, SecretPassword, SecretCode, Visitor),
                (SecretName, SecretPassword, (string)null, Visitor),
                (SecretName, SecretPassword, (string)null, Visitor),
            }), "name as typed (the framework reads it), a missing code and a null one are the same");
        }

        // ---- the switch ----

        [Test]
        public async Task WithTheViewerThrottleOffItIs409BeforeTheBodyIsReadAndNothingIsCounted()
        {
            Probe probe = new Probe { On = false };
            using AuthFixture auth = Fixture(probe, s => s.RateLimitAuthenticatePerMinute = 1);
            string website = await Website(auth);

            // A body that would be a 400 and one that would be a check: both 409, and the one-a-minute budget is not spent.
            foreach (string json in new[] { "this is not json", Good(), "{}" })
            {
                (HttpStatusCode status, string text, _) = await Post(auth, website, json);
                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict));
                using JsonDocument body = JsonDocument.Parse(text);
                Assert.That(body.RootElement.GetProperty("error").GetString(), Is.EqualTo("password_check_off"));
                Assert.That(text, Does.Not.Contain("Doe"));
            }

            probe.On = true;
            Assert.That((await Post(auth, website, Good())).Status, Is.EqualTo(HttpStatusCode.OK), "the 409s counted nothing against the budget of one");
            Assert.That(probe.Calls, Is.EqualTo(1));
        }

        [Test]
        public async Task TheSwitchIsAskedAfterTheTokenAndTheScope()
        {
            Probe probe = new Probe { On = false };
            using AuthFixture auth = Fixture(probe);
            string everythingElse = await Account(auth, "Cred Nope", Scopes.UsersWrite);

            Assert.That((await Post(auth, null, Good())).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await Post(auth, everythingElse, Good())).Status, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        // ---- a request the route cannot use ----

        public static IEnumerable<TestCaseData> BadBodies()
        {
            yield return new TestCaseData("this is not json").SetName("not JSON");
            yield return new TestCaseData("[1,2]").SetName("a JSON array");
            yield return new TestCaseData("\"text\"").SetName("a JSON string");
            yield return new TestCaseData("null").SetName("null");
            yield return new TestCaseData("{}").SetName("an empty object");
            yield return new TestCaseData(Json(new { password = SecretPassword, address = Visitor })).SetName("name missing");
            yield return new TestCaseData(Json(new { name = SecretName, address = Visitor })).SetName("password missing");
            yield return new TestCaseData(Json(new { name = SecretName, password = SecretPassword })).SetName("address missing");
            yield return new TestCaseData(Json(new { name = 7, password = SecretPassword, address = Visitor })).SetName("name a number");
            yield return new TestCaseData(Json(new { name = SecretName, password = true, address = Visitor })).SetName("password a boolean");
            yield return new TestCaseData(Json(new { name = SecretName, password = SecretPassword, address = new[] { Visitor } })).SetName("address an array");
            yield return new TestCaseData(Json(new { name = SecretName, password = SecretPassword, address = Visitor, code = 123456 })).SetName("code a number");
            yield return new TestCaseData(Json(new { name = (string)null, password = SecretPassword, address = Visitor })).SetName("name null");
            yield return new TestCaseData(Json(new { name = SecretName, password = (string)null, address = Visitor })).SetName("password null");
            yield return new TestCaseData(Json(new { name = SecretName, password = SecretPassword, address = (string)null })).SetName("address null");
            yield return new TestCaseData(Json(new { firstName = "Jane", lastName = "Doe", password = SecretPassword, address = Visitor })).SetName("firstName and lastName, which the route does not take");
            yield return new TestCaseData(Json(new { name = SecretName, password = SecretPassword, address = Visitor, firstName = "Jane" })).SetName("name and a firstName beside it");
            yield return new TestCaseData(Json(new { name = SecretName, password = SecretPassword, address = Visitor, remember = true })).SetName("an unknown member");
        }

        [TestCaseSource(nameof(BadBodies))]
        public async Task ABodyTheRouteCannotUseIs400InvalidRequestAndNothingIsCountedOrAsked(string json)
        {
            Probe probe = new Probe();
            using AuthFixture auth = Fixture(probe, s => s.RateLimitAuthenticatePerMinute = 1);
            string website = await Website(auth);

            (HttpStatusCode status, string text, _) = await Post(auth, website, json);

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            using (JsonDocument body = JsonDocument.Parse(text))
            {
                Assert.That(body.RootElement.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[] { "error", "message" }));
                Assert.That(body.RootElement.GetProperty("error").GetString(), Is.EqualTo("invalid_request"));
            }
            Assert.That(text, Does.Not.Contain(SecretPassword).And.Not.Contain(SecretName).And.Not.Contain("Jane"), "the message names a field, never a value");
            Assert.That(probe.Calls, Is.Zero);
            Assert.That((await Post(auth, website, Good())).Status, Is.EqualTo(HttpStatusCode.OK), "a malformed request counted nothing against the budget of one");
        }

        [Test]
        public async Task AnEmptyBodyAndNoBodyAreAlso400()
        {
            Probe probe = new Probe();
            using AuthFixture auth = Fixture(probe);
            string website = await Website(auth);

            Assert.That((await Post(auth, website, null)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await Post(auth, website, String.Empty)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(probe.Calls, Is.Zero);
        }

        // ---- the visitor's address ----

        [TestCase("")]
        [TestCase(" ")]
        [TestCase("not an address")]
        [TestCase("203.0.113")]
        [TestCase("1")]
        [TestCase("127.1")]
        [TestCase("0x7f.0.0.1")]
        [TestCase("203.0.113.7 ")]
        [TestCase("203.0.113.7:443")]
        [TestCase("203.0.113.7/24")]
        [TestCase("fe80::1%eth0")]
        [TestCase("[::1]")]
        [TestCase("999.0.0.1")]
        [TestCase("0.0.0.0")]
        [TestCase("::")]
        [TestCase("224.0.0.1")]
        [TestCase("239.255.255.250")]
        [TestCase("ff02::1")]
        [TestCase("ff0e::1")]
        [TestCase("255.255.255.255")]
        [TestCase("::ffff:0.0.0.0")]
        [TestCase("::ffff:224.0.0.1")]
        [TestCase("::ffff:255.255.255.255")]
        public async Task AnAddressThatIsNoVisitorsIs400BeforeAnythingIsCountedOrLookedUp(string address)
        {
            Probe probe = new Probe();
            using AuthFixture auth = Fixture(probe, s => s.RateLimitAuthenticatePerMinute = 1);
            string website = await Website(auth);

            (HttpStatusCode status, string text, _) = await Post(auth, website, Good(address));

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), address);
            using JsonDocument body = JsonDocument.Parse(text);
            Assert.That(body.RootElement.GetProperty("error").GetString(), Is.EqualTo("invalid_request"));
            Assert.That(body.RootElement.GetProperty("message").GetString(), Does.Contain("address"));
            Assert.That(probe.Calls, Is.Zero);
            Assert.That((await Post(auth, website, Good())).Status, Is.EqualTo(HttpStatusCode.OK), "counted nothing");
        }

        [TestCase("010.0.0.1")]
        [TestCase("1.2.3.04")]
        [TestCase("203.0.113.007")]
        [TestCase("01.2.3.4")]
        [TestCase("1.02.3.4")]
        [TestCase("::ffff:010.0.0.1")]
        public async Task AnIPv4PartWithALeadingZeroIs400NamingTheFieldNeverTheValueAndNothingIsCounted(string address)
        {
            Probe probe = new Probe();
            using AuthFixture auth = Fixture(probe, s => s.RateLimitAuthenticatePerMinute = 1);
            string website = await Website(auth);

            (HttpStatusCode status, string text, _) = await Post(auth, website, Good(address));

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), address);
            using JsonDocument body = JsonDocument.Parse(text);
            Assert.That(body.RootElement.GetProperty("error").GetString(), Is.EqualTo("invalid_request"));
            Assert.That(body.RootElement.GetProperty("message").GetString(), Does.Contain("address"));
            Assert.That(text, Does.Not.Contain(address), "the value is never echoed");
            Assert.That(probe.Calls, Is.Zero);
            Assert.That((await Post(auth, website, Good())).Status, Is.EqualTo(HttpStatusCode.OK), "counted nothing");
        }

        [TestCase("0.0.0.1", "0.0.0.1")]
        [TestCase("10.0.0.1", "10.0.0.1")]
        [TestCase("100.100.100.100", "100.100.100.100")]
        [TestCase("203.0.113.0", "203.0.113.0")]
        public async Task AnIPv4PartThatIsASingleZeroOrHasNoLeadingZeroStaysAccepted(string given, string counted)
        {
            Probe probe = new Probe();
            using AuthFixture auth = Fixture(probe);
            string website = await Website(auth);

            (HttpStatusCode status, _, _) = await Post(auth, website, Good(given));

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), given);
            Assert.That(probe.Seen.Single().Address, Is.EqualTo(IPAddress.Parse(counted)));
        }

        [TestCase("203.0.113.7", "203.0.113.7")]
        [TestCase("127.0.0.1", "127.0.0.1")]
        [TestCase("10.1.2.3", "10.1.2.3")]
        [TestCase("192.168.0.20", "192.168.0.20")]
        [TestCase("172.16.5.5", "172.16.5.5")]
        [TestCase("::1", "::1")]
        [TestCase("fd00::5", "fd00::5")]
        [TestCase("2001:db8::7", "2001:db8::7")]
        [TestCase("2001:DB8:0:0:0:0:0:7", "2001:db8::7")]
        [TestCase("::ffff:203.0.113.7", "203.0.113.7")]
        public async Task LoopbackPrivateAndPublicAddressesAreAcceptedAndCountedInOneForm(string given, string counted)
        {
            Probe probe = new Probe();
            using AuthFixture auth = Fixture(probe);
            string website = await Website(auth);

            (HttpStatusCode status, _, _) = await Post(auth, website, Good(given));

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), given);
            Assert.That(probe.Seen.Single().Address, Is.EqualTo(IPAddress.Parse(counted)), "one spelling of an address, one counter");
        }

        // ---- the website's own address ----

        private static IEnumerable<string> OwnAddressWarnings(LogCapture log)
        {
            return log.Lines.Where(l => l.Contains("is the address the request came from"));
        }

        [Test]
        public async Task TheCallersOwnAddressIsAcceptedAndWarnedOfAtMostOnceAnHourPerToken()
        {
            ManualClock clock = new ManualClock(new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero));
            Probe probe = new Probe();
            using LogCapture log = new LogCapture();
            using AuthFixture auth = Fixture(probe, clock: clock);
            string first = await Website(auth, "Web One");
            string second = await Website(auth, "Web Two");

            Assert.That((await Post(auth, first, Good("127.0.0.1"))).Status, Is.EqualTo(HttpStatusCode.OK), "accepted and counted");
            Assert.That(OwnAddressWarnings(log).Count(), Is.EqualTo(1), "the first is said");

            for (int i = 0; i < 3; i++)
                await Post(auth, first, Good("127.0.0.1"));
            Assert.That(OwnAddressWarnings(log).Count(), Is.EqualTo(1), "not again within the hour");

            clock.Advance(TimeSpan.FromMinutes(59));
            await Post(auth, first, Good("127.0.0.1"));
            Assert.That(OwnAddressWarnings(log).Count(), Is.EqualTo(1), "59 minutes is not an hour");

            await Post(auth, second, Good("127.0.0.1"));
            Assert.That(OwnAddressWarnings(log).Count(), Is.EqualTo(2), "another token has its own hour");

            clock.Advance(TimeSpan.FromMinutes(2));
            await Post(auth, first, Good("127.0.0.1"));
            Assert.That(OwnAddressWarnings(log).Count(), Is.EqualTo(3), "an hour later it is said again");
            await Post(auth, first, Good("127.0.0.1"));
            Assert.That(OwnAddressWarnings(log).Count(), Is.EqualTo(3));

            Assert.That(probe.Calls, Is.EqualTo(8), "every one of them was a check");
            Assert.That(string.Join("\n", OwnAddressWarnings(log)), Does.Not.Contain("127.0.0.1"), "the line carries no address");
        }

        [Test]
        public async Task AnotherAddressThanTheCallersIsNeverWarnedOf()
        {
            Probe probe = new Probe();
            using LogCapture log = new LogCapture();
            using AuthFixture auth = Fixture(probe);
            string website = await Website(auth);

            await Post(auth, website, Good(Visitor));
            await Post(auth, website, Good("10.0.0.5"));
            await Post(auth, website, Good("::1"));

            Assert.That(OwnAddressWarnings(log), Is.Empty);
        }

        [Test]
        public async Task BehindATrustedProxyTheCallersAddressIsTheForwardedOneAndAHeaderFromAnyoneElseIsNotBelieved()
        {
            Probe behind = new Probe { Proxies = TrustedProxies.Parse("127.0.0.1") };
            using LogCapture log = new LogCapture();
            using (AuthFixture auth = Fixture(behind))
            {
                string website = await Website(auth);

                await Post(auth, website, Good("203.0.113.9"), r => r.Headers.Add("X-Forwarded-For", "203.0.113.9"));
                Assert.That(OwnAddressWarnings(log).Count(), Is.EqualTo(1), "the website's address is the one the proxy forwarded");

                await Post(auth, website, Good("127.0.0.1"), r => r.Headers.Add("X-Forwarded-For", "203.0.113.9"));
                Assert.That(OwnAddressWarnings(log).Count(), Is.EqualTo(1), "the proxy's own address is not the caller's now");
            }

            Probe alone = new Probe();
            using (AuthFixture auth = Fixture(alone))
            {
                string website = await Website(auth, "Web Plain");

                await Post(auth, website, Good("203.0.113.9"), r => r.Headers.Add("X-Forwarded-For", "203.0.113.9"));
                Assert.That(OwnAddressWarnings(log).Count(), Is.EqualTo(1), "no trusted proxy: the header is not read, so the address is not the caller's");
            }
        }

        // ---- the rate class ----

        [Test]
        public async Task EveryWellFormedCheckCountsAgainstTheAuthenticateClassWhateverItsResultAndPastItIs429()
        {
            Probe probe = new Probe();
            using AuthFixture auth = Fixture(probe, s => s.RateLimitAuthenticatePerMinute = 4);
            string website = await Website(auth);

            List<HttpStatusCode> statuses = new List<HttpStatusCode>();
            CredentialResult[] results = { CredentialResult.Good, CredentialResult.SecondFactor, CredentialResult.Refused, CredentialResult.Unavailable, CredentialResult.Good };
            HttpResponseMessage last = null;
            foreach (CredentialResult result in results)
            {
                probe.Answer = request => new CredentialAnswer(result, Guid.NewGuid(), "A", "B");
                (HttpStatusCode status, _, HttpResponseMessage response) = await Post(auth, website, Good());
                statuses.Add(status);
                last?.Dispose();
                last = response;
            }

            using (last)
            {
                Assert.That(statuses, Is.EqualTo(new[] { HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable, (HttpStatusCode)429 }));
                Assert.That(last.Headers.Contains("Retry-After"), Is.True);
            }
            Assert.That(probe.Calls, Is.EqualTo(4), "the fifth was not asked about anyone");
        }

        [Test]
        public async Task TheBudgetIsItsOwnAndAWriteOrAReadDoesNotSpendIt()
        {
            Probe probe = new Probe();
            using AuthFixture auth = Fixture(probe, s =>
            {
                s.RateLimitAuthenticatePerMinute = 2;
                s.RateLimitWritePerMinute = 1;
                s.RateLimitReadPerMinute = 1;
            });
            string website = await Website(auth);

            using (HttpResponseMessage whoami = await auth.Send(HttpMethod.Get, "/v1/auth/whoami", website))
                Assert.That(whoami.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Post(auth, website, Good())).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Post(auth, website, Good())).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Post(auth, website, Good())).Status, Is.EqualTo((HttpStatusCode)429));
        }

        [Test]
        public async Task ZeroTurnsTheCheckOffAs409BeforeTheBodyIsReadNorAnythingIsLookedUpAsWithTheViewerThrottleOff()
        {
            Probe probe = new Probe();
            using AuthFixture auth = Fixture(probe, s => s.RateLimitAuthenticatePerMinute = 0);
            string website = await Website(auth);

            (HttpStatusCode status, string text, _) = await Post(auth, website, "this is not json");
            (HttpStatusCode valid, string validText, _) = await Post(auth, website, Good());

            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), "before the body is read: a body that is no JSON is no 400");
            Assert.That(JsonDocument.Parse(text).RootElement.GetProperty("error").GetString(), Is.EqualTo("password_check_off"));
            Assert.That(valid, Is.EqualTo(HttpStatusCode.Conflict), validText);
            Assert.That(JsonDocument.Parse(validText).RootElement.GetProperty("error").GetString(), Is.EqualTo("password_check_off"));
            Assert.That(probe.Calls, Is.Zero, "nobody was asked about");
        }

        [Test]
        public async Task AClassOfOneIsStillOnAndOnlyZeroIsOff()
        {
            Probe probe = new Probe();
            using AuthFixture auth = Fixture(probe, s => s.RateLimitAuthenticatePerMinute = 1);
            string website = await Website(auth);

            Assert.That((await Post(auth, website, Good())).Status, Is.EqualTo(HttpStatusCode.OK));
        }

        // ---- no idempotency, nothing stored ----

        [Test]
        public async Task AnIdempotencyKeyIsIgnoredEveryCheckRunsAndTheRecordIsNeverTouched()
        {
            Probe probe = new Probe();
            using WatchedIdempotency record = new WatchedIdempotency();
            using AuthFixture auth = Fixture(probe, idempotency: record);
            string website = await Website(auth);

            void Key(HttpRequestMessage request) => request.Headers.Add("Idempotency-Key", "a-very-valid-key-1");
            (HttpStatusCode a, _, HttpResponseMessage first) = await Post(auth, website, Good(), Key);
            (HttpStatusCode b, _, HttpResponseMessage second) = await Post(auth, website, Good(), Key);
            (HttpStatusCode c, _, HttpResponseMessage third) = await Post(auth, website, Json(new { name = "Other Name", password = "another password", address = Visitor }), Key);
            (HttpStatusCode d, _, HttpResponseMessage badKey) = await Post(auth, website, Good(), r => r.Headers.Add("Idempotency-Key", "x"));
            (HttpStatusCode e, _, HttpResponseMessage twoKeys) = await Post(auth, website, Good(), r =>
            {
                r.Headers.Add("Idempotency-Key", "a-very-valid-key-1");
                r.Headers.Add("Idempotency-Key", "a-very-valid-key-2");
            });

            foreach (HttpResponseMessage response in new[] { first, second, third, badKey, twoKeys })
            {
                Assert.That(response.Headers.Contains("Idempotent-Replay"), Is.False);
                response.Dispose();
            }
            Assert.That(new[] { a, b, c, d, e }, Is.All.EqualTo(HttpStatusCode.OK), "a key that would be a 400 or a 422 anywhere else is no business of this route");
            Assert.That(probe.Calls, Is.EqualTo(5), "every request was a check");
            Assert.That(record.Calls, Is.Zero, "no record was reserved, completed or released");
        }

        [Test]
        public async Task NothingOfTheRequestIsInAnyLogLineAtAnyLevelNorInTheAuditLine()
        {
            Probe probe = new Probe();
            Guid id = Guid.NewGuid();
            using LogCapture log = new LogCapture();
            using AuthFixture auth = Fixture(probe);
            string website = await Website(auth);

            foreach (CredentialResult result in new[] { CredentialResult.Good, CredentialResult.SecondFactor, CredentialResult.Refused, CredentialResult.Unavailable })
            {
                probe.Answer = request => new CredentialAnswer(result, id, "Jane", "Doe");
                await Post(auth, website, Good(Visitor, SecretCode));
            }
            await Post(auth, website, Json(new { name = SecretName, password = SecretPassword, address = "garbage-address", bonus = SecretCode }));
            await Post(auth, website, "{\"name\": \"" + SecretName + "\", \"password\": \"" + SecretPassword + "\", ");
            await Post(auth, website, Good("127.0.0.1", SecretCode));

            // The API's own lines about the test's login (the address it logged in from, the listener) are not the route's.
            string everything = String.Join("\n", log.Lines.Where(l => !l.Contains("logged in from") && !l.Contains("Listening on")));
            Assert.That(everything, Does.Contain("user.credentials-check"), "the checks are audited");
            foreach (string secret in new[] { SecretPassword, SecretName, "Jane", SecretCode, Visitor, "garbage-address", "127.0.0.1" })
                Assert.That(everything, Does.Not.Contain(secret), "the log holds no \"" + secret + "\"");
        }

        // ---- the audit line ----

        private static readonly Regex AuditLine = new Regex(@"^\[ADMIN-API\] user (?<user>[0-9a-f-]{36}) token (?<token>\S+) kind (?<kind>user|service) op user\.credentials-check target (?<target>\S+) outcome (?<outcome>\S+) job -$");

        private static List<Match> Audited(LogCapture log)
        {
            return log.Lines.Select(l => AuditLine.Match(l)).Where(m => m.Success).ToList();
        }

        [Test]
        public async Task EveryCheckWritesOneAuditLineWithOutcomeAndTheAccountsIdOrADashAndNothingElse()
        {
            Probe probe = new Probe();
            Guid id = Guid.NewGuid();
            using LogCapture log = new LogCapture();
            using AuthFixture auth = Fixture(probe);
            string website = await Website(auth);

            (CredentialAnswer Answer, string Outcome, string Target)[] cases =
            {
                (new CredentialAnswer(CredentialResult.Good, id, "Jane", "Doe"), "good", id.ToString("D")),
                (new CredentialAnswer(CredentialResult.Good, id, "Jane", "Doe", RecoveryCode: true), "good-recovery-code", id.ToString("D")),
                (new CredentialAnswer(CredentialResult.SecondFactor, id, "Jane", "Doe"), "second-factor", id.ToString("D")),
                (new CredentialAnswer(CredentialResult.Refused, id), "refused", id.ToString("D")),
                (new CredentialAnswer(CredentialResult.Refused), "refused", "-"),
                (new CredentialAnswer(CredentialResult.Unavailable, id), "unavailable", id.ToString("D")),
                (new CredentialAnswer(CredentialResult.Unavailable), "unavailable", "-"),
            };
            foreach ((CredentialAnswer answer, _, _) in cases)
            {
                probe.Answer = request => answer;
                await Post(auth, website, Good());
            }

            List<Match> lines = Audited(log);
            Assert.That(lines.Select(m => (m.Groups["outcome"].Value, m.Groups["target"].Value)), Is.EqualTo(cases.Select(c => (c.Outcome, c.Target))));
            Assert.That(lines.Select(m => m.Groups["kind"].Value).Distinct().Single(), Is.EqualTo("user"));
        }

        [Test]
        public async Task AServiceTokensCheckIsAuditedUnderItsOwnTokenIdAndKind()
        {
            Probe probe = new Probe();
            using LogCapture log = new LogCapture();
            using AuthFixture auth = Fixture(probe);
            string admin = await auth.TokenFor("Grid Owner");
            using HttpResponseMessage made = await auth.Send(HttpMethod.Post, "/v1/tokens", admin, new { label = "website", scopes = new[] { Scopes.UsersAuthenticate } });
            using JsonDocument token = JsonDocument.Parse(await made.Content.ReadAsStringAsync());

            await Post(auth, token.RootElement.GetProperty("token").GetString(), Good());

            Match line = Audited(log).Single();
            Assert.That(line.Groups["kind"].Value, Is.EqualTo("service"));
            Assert.That(line.Groups["token"].Value, Is.Not.EqualTo("-"), "the token that asked is named by its identifier, never by the token itself");
            Assert.That(String.Join("\n", log.Lines), Does.Not.Contain(token.RootElement.GetProperty("token").GetString()));
        }

        [Test]
        public async Task ARefusalOfTheApiItselfIsNotAnAnswerAboutAnAccountAndIsNotAudited()
        {
            Probe probe = new Probe();
            using LogCapture log = new LogCapture();
            using AuthFixture auth = Fixture(probe, s => s.RateLimitAuthenticatePerMinute = 1);
            string website = await Website(auth);

            await Post(auth, website, Good());
            await Post(auth, website, Good());
            await Post(auth, website, "nonsense");

            Assert.That(Audited(log), Has.Count.EqualTo(1), "the one check; the 429 and the 400 are about no account");
        }

        // ---- the metric ----

        [Test]
        public async Task EveryCheckIsCountedByItsOutcomeInTheLoginMeterAndNothingElseIsAnAttribute()
        {
            Probe probe = new Probe();
            List<(string Outcome, long Value, string[] Keys)> counted = new List<(string, long, string[])>();
            using MeterListener listener = new MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == LoginMetrics.MeterName && instrument.Name == "halcyon.credentials.checks")
                    l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
            {
                string outcome = null;
                List<string> keys = new List<string>();
                foreach (KeyValuePair<string, object> tag in tags)
                {
                    keys.Add(tag.Key);
                    if (tag.Key == "halcyon.outcome")
                        outcome = (string)tag.Value;
                }
                lock (counted)
                    counted.Add((outcome, value, keys.ToArray()));
            });
            listener.Start();
            using AuthFixture auth = Fixture(probe);
            string website = await Website(auth);

            foreach (CredentialResult result in new[] { CredentialResult.Good, CredentialResult.SecondFactor, CredentialResult.Refused, CredentialResult.Unavailable })
            {
                probe.Answer = request => new CredentialAnswer(result, Guid.NewGuid(), "Jane", "Doe", RecoveryCode: result == CredentialResult.Good);
                await Post(auth, website, Good());
            }
            await Post(auth, website, "not json");

            lock (counted)
            {
                Assert.That(counted.Select(c => c.Outcome), Is.EqualTo(new[] { "good", "second_factor", "refused", "unavailable" }), "a recovery code is still good; a malformed request is no check");
                Assert.That(counted.Select(c => c.Value), Is.All.EqualTo(1));
                Assert.That(counted.SelectMany(c => c.Keys).Distinct(), Is.EqualTo(new[] { "halcyon.outcome" }));
            }
        }

        // ---- the documents ----

        [Test]
        public async Task TheRouteIsInTheOpenApiDocumentWithItsScopeAndItsAnswers()
        {
            Probe probe = new Probe();
            using AuthFixture auth = Fixture(probe);

            using HttpResponseMessage response = await auth.Http.GetAsync("/v1/openapi.json");
            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

            JsonElement operation = document.RootElement.GetProperty("paths").GetProperty(Path).GetProperty("post");
            Assert.That(operation.GetProperty("operationId").GetString(), Is.EqualTo("checkCredentials"));
            Assert.That(operation.GetProperty("security").ToString(), Does.Contain(Scopes.UsersAuthenticate));
            string[] statuses = operation.GetProperty("responses").EnumerateObject().Select(p => p.Name).ToArray();
            Assert.That(statuses, Is.SupersetOf(new[] { "200", "400", "401", "403", "409", "429", "503" }));
        }
    }
}
