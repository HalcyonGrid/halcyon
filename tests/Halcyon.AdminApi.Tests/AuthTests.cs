using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Tokens;
using Halcyon.Security;
using LibreMetaverse;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;
using OpenSim.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// Brief 10 stage 3: logging in, the bearer token, scopes per route, and the security cases of ADR 0019's consequences
    /// (expired, revoked, not-valid-before and wrong-scope tokens refused; tokens never in logs; logins throttled).
    /// </summary>
    [TestFixture]
    public class AuthTests
    {
        private static async Task<JsonDocument> Json(HttpResponseMessage response)
        {
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        }

        /// <summary>Status, body and every header but Date: what must be the same for every refusal.</summary>
        private static async Task<string> Shape(HttpResponseMessage response)
        {
            IEnumerable<string> headers = response.Headers.Concat(response.Content.Headers)
                .Where(h => !String.Equals(h.Key, "Date", StringComparison.OrdinalIgnoreCase))
                .OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase)
                .Select(h => h.Key + ": " + String.Join(",", h.Value));
            return (int)response.StatusCode + "\n" + String.Join("\n", headers) + "\n\n" + await response.Content.ReadAsStringAsync();
        }

        // ---- login ----

        [Test]
        public async Task Login_IssuesATokenWithTheAdministratorScopesAndTheSessionLifetimes()
        {
            using AuthFixture auth = new AuthFixture();

            using HttpResponseMessage response = await auth.PostLogin("Grid Owner", AuthFixture.Password);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Headers.CacheControl.NoStore, Is.True, "a token is never cached");
            using JsonDocument body = await Json(response);
            string token = body.RootElement.GetProperty("token").GetString();
            Assert.That(token, Has.Length.EqualTo(TokenRules.TokenLength));
            Assert.That(body.RootElement.GetProperty("tokenType").GetString(), Is.EqualTo("Bearer"));
            JsonElement details = body.RootElement.GetProperty("details");
            Assert.That(details.GetProperty("userId").GetGuid(), Is.EqualTo(auth.Admin.ID.Guid));
            Assert.That(details.GetProperty("kind").GetString(), Is.EqualTo("user"));
            Assert.That(details.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()), Is.EquivalentTo(Scopes.Administrator));
            Assert.That(details.GetProperty("idleTimeoutSeconds").GetInt32(), Is.EqualTo(3600));
            Assert.That(details.GetProperty("expiresAt").GetDateTimeOffset() - details.GetProperty("issuedAt").GetDateTimeOffset(), Is.EqualTo(TimeSpan.FromHours(12)));
            Assert.That(details.ToString(), Does.Not.Contain(token), "the details never repeat the token");

            using HttpResponseMessage me = await auth.Send(HttpMethod.Get, "/v1/auth/whoami", token);
            Assert.That(me.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using JsonDocument who = await Json(me);
            Assert.That(who.RootElement.GetProperty("userName").GetString(), Is.EqualTo("Grid Owner"));
            Assert.That(who.RootElement.GetProperty("godLevel").GetInt32(), Is.EqualTo(255));
            Assert.That(who.RootElement.ToString(), Does.Not.Contain(token));
        }

        [Test]
        public async Task Login_CarriesTheEstateRolesButTheyGrantNoScope()
        {
            using AuthFixture auth = new AuthFixture(s => s.AdminMinGodLevel = 200);
            UserProfileData manager = auth.Accounts.Add("Estate", "Manager", AuthFixture.Password, 200);
            auth.Accounts.EstateRoles[manager.ID.Guid] = new[] { new EstateRole(101, "owner"), new EstateRole(102, "manager") };

            using HttpResponseMessage response = await auth.PostLogin("Estate Manager", AuthFixture.Password);
            using JsonDocument body = await Json(response);
            JsonElement details = body.RootElement.GetProperty("details");

            Assert.That(details.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()), Is.EquivalentTo(Scopes.Observer),
                "below 250 when the operator lets such accounts in: looking, not changing");
            Assert.That(details.GetProperty("estateRoles").GetArrayLength(), Is.EqualTo(2));
        }

        [Test]
        public void TheScopeTableIsWhatTheDocsSay()
        {
            Assert.That(Scopes.ForLogin(249, 250, Array.Empty<EstateRole>()), Is.Empty);
            Assert.That(Scopes.ForLogin(250, 250, Array.Empty<EstateRole>()), Is.EqualTo(Scopes.Administrator));
            Assert.That(Scopes.ForLogin(255, 250, Array.Empty<EstateRole>()), Is.EqualTo(Scopes.Administrator));
            Assert.That(Scopes.ForLogin(200, 200, new[] { new EstateRole(1, "owner") }), Is.EqualTo(Scopes.Observer));
            Assert.That(Scopes.ForLogin(199, 200, new[] { new EstateRole(1, "owner") }), Is.Empty, "an estate role is no way in");
            Assert.That(Scopes.Administrator, Does.Not.Contain(Scopes.RegionSelf), "never from a login");
            Assert.That(Scopes.Observer.All(s => Scopes.Administrator.Contains(s)), Is.True);
            Assert.That(Scopes.LoginTable.Select(r => r.Grants), Is.EqualTo(new[] { (IReadOnlyList<string>)Array.Empty<string>(), Scopes.Administrator, Scopes.Observer }));
        }

        [Test]
        public void TheConsoleIsForAdministratorsWhateverTheMinimumGodLevelIs()
        {
            // Review of brief 10 stage 4, F1: the console shows what an operator at the terminal sees.
            Assert.That(Scopes.Observer, Does.Not.Contain(Scopes.ConsoleRead));
            Assert.That(Scopes.Observer, Does.Not.Contain(Scopes.ConsoleExecute));
            Assert.That(Scopes.ForLogin(100, 100, Array.Empty<EstateRole>()), Does.Not.Contain(Scopes.ConsoleRead));
            Assert.That(Scopes.ForLogin(249, 1, Array.Empty<EstateRole>()), Does.Not.Contain(Scopes.ConsoleRead));
            Assert.That(Scopes.ForLogin(250, 1, Array.Empty<EstateRole>()), Does.Contain(Scopes.ConsoleRead));
        }

        [Test]
        public void TheDocsScopeTableIsTheCodesScopeTable()
        {
            System.IO.DirectoryInfo directory = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !System.IO.File.Exists(System.IO.Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            string docs = System.IO.File.ReadAllText(System.IO.Path.Combine(directory.FullName, "docs", "admin-api.md"));

            // The rows under "What a login gets": the scopes in backticks in each row's second column, in order.
            string section = docs.Substring(docs.IndexOf("### What a login gets", StringComparison.Ordinal));
            section = section.Substring(0, section.IndexOf("\n###", 5, StringComparison.Ordinal));
            List<string[]> rows = section.Split('\n')
                .Where(l => l.StartsWith("| ", StringComparison.Ordinal) && !l.StartsWith("| Account", StringComparison.Ordinal) && !l.StartsWith("| ---", StringComparison.Ordinal))
                .Select(l => System.Text.RegularExpressions.Regex.Matches(l.Substring(l.IndexOf('|', 2)), "`([a-z:]+)`").Select(m => m.Groups[1].Value).ToArray())
                .ToList();

            Assert.That(rows.Select(r => (IEnumerable<string>)r), Is.EqualTo(Scopes.LoginTable.Select(r => (IEnumerable<string>)r.Grants)),
                "docs/admin-api.md \"What a login gets\" and Scopes.LoginTable must say the same");
        }

        [Test]
        public async Task Login_EveryFailureGivesTheSameAnswerAfterTheSameDelay()
        {
            using AuthFixture auth = new AuthFixture();
            UserProfileData low = auth.Accounts.Add("Plain", "Resident", AuthFixture.Password, 0);
            UserProfileData blocked = auth.Accounts.Add("Blocked", "Admin", AuthFixture.Password, 250);
            auth.Accounts.Block(blocked);

            (string Name, string Password, string Why)[] failures =
            {
                ("Nobody Here", AuthFixture.Password, "unknown name"),
                ("Grid Owner", "wrong password", "wrong password"),
                ("Grid Owner", "$1$zz", "a malformed secret"),
                ("Plain Resident", AuthFixture.Password, "god level too low"),
                ("Blocked Admin", AuthFixture.Password, "blocked"),
                ("OneWord", AuthFixture.Password, "not First Last"),
            };

            string expected = null;
            foreach ((string name, string password, string why) in failures)
            {
                Stopwatch timer = Stopwatch.StartNew();
                using HttpResponseMessage response = await auth.PostLogin(name, password);
                TimeSpan took = timer.Elapsed;

                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), why);
                Assert.That(took, Is.GreaterThanOrEqualTo(auth.Login.FailureFloor - TimeSpan.FromMilliseconds(20)), why + ": the constant delay");
                string shape = await Shape(response);
                expected ??= shape;
                Assert.That(shape, Is.EqualTo(expected), why);
            }

            (string error, string _) = await ApiServerFixture.ReadError(await auth.PostLogin("Nobody Here", "x"));
            Assert.That(error, Is.EqualTo("invalid_credentials"));
        }

        [Test]
        public async Task Login_EveryFailurePathTakesTheSameFloorNotJustWrongCredentials()
        {
            // Review F8: the floor was on refused credentials only; a malformed body, a missing field, a throttled login and a store that
            // is down answered at once, which also let a throttled caller hammer the store at full speed. None sleeps twice.
            using AuthFixture auth = new AuthFixture(limits: AuthFixture.NoSlowing(1, 100));
            TimeSpan floor = auth.Login.FailureFloor;

            async Task<TimeSpan> Time(Func<Task<HttpResponseMessage>> request, HttpStatusCode expected, string why)
            {
                Stopwatch timer = Stopwatch.StartNew();
                using HttpResponseMessage response = await request();
                TimeSpan took = timer.Elapsed;
                Assert.That(response.StatusCode, Is.EqualTo(expected), why);
                Assert.That(took, Is.GreaterThanOrEqualTo(floor - TimeSpan.FromMilliseconds(20)), why + ": at least the floor");
                Assert.That(took, Is.LessThan(floor + floor + TimeSpan.FromMilliseconds(400)), why + ": the floor once, not twice");
                return took;
            }

            await Time(() => auth.Http.PostAsync("/v1/auth/login", System.Net.Http.Json.JsonContent.Create(new { name = "Grid Owner" })), HttpStatusCode.BadRequest, "a missing password");
            await Time(() => auth.Http.PostAsync("/v1/auth/login", System.Net.Http.Json.JsonContent.Create(new { name = "", password = "x" })), HttpStatusCode.BadRequest, "an empty name");
            await Time(() => auth.PostLogin("Grid Owner", "wrong"), HttpStatusCode.Unauthorized, "a wrong password");
            await Time(() => auth.PostLogin("Grid Owner", AuthFixture.Password), HttpStatusCode.TooManyRequests, "throttled, right password");
            await Time(() => auth.PostLogin("Grid Owner", "wrong"), HttpStatusCode.TooManyRequests, "throttled, wrong password");

            auth.Store.Down = true;
            await Time(() => auth.PostLogin("Someone Else", "x"), HttpStatusCode.ServiceUnavailable, "the store is down");
        }

        [Test]
        public async Task Login_WhenEveryCheckingSlotIsTakenIsToldBusyAndIsNotCountedAsAFailure()
        {
            // Review F10: past the bound a login is refused at once (503, try again), whatever its password, and costs the caller nothing.
            using AuthFixture auth = new AuthFixture(limits: AuthFixture.NoSlowing(1, 100));
            auth.Login.Gate = new LoginGate(1);
            TimeSpan floor = auth.Login.FailureFloor;

            using (auth.Login.Gate.TryEnter())
            {
                foreach (string password in new[] { AuthFixture.Password, "wrong" })
                {
                    Stopwatch timer = Stopwatch.StartNew();
                    using HttpResponseMessage busy = await auth.PostLogin("Grid Owner", password);
                    Assert.That(busy.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable), password);
                    Assert.That(busy.Headers.RetryAfter?.Delta, Is.EqualTo(TimeSpan.FromSeconds(1)));
                    (string error, string _) = await ApiServerFixture.ReadError(busy);
                    Assert.That(error, Is.EqualTo(ApiError.Unavailable));
                    Assert.That(timer.Elapsed, Is.GreaterThanOrEqualTo(floor - TimeSpan.FromMilliseconds(20)), "held to the floor like every non-success answer");
                }
            }

            // The refusals above made no attempt count: the limit here is one attempt per name and address.
            Assert.That(await auth.TokenFor("Grid Owner"), Is.Not.Null);
            Assert.That(auth.Login.Gate.InUse, Is.EqualTo(0), "and every slot was given back");
        }

        [Test]
        public async Task Login_NoMoreChecksRunAtOnceThanTheBoundAndTheRestAreToldBusyWithoutWaiting()
        {
            using AuthFixture auth = new AuthFixture(limits: AuthFixture.NoSlowing(100, 1000));
            auth.Login.FailureFloor = TimeSpan.Zero;
            LoginGate gate = new LoginGate(2);
            ManualResetEventSlim release = new ManualResetEventSlim(false);
            int checking = 0;
            AdminAccounts blocking = new AdminAccounts(
                (first, last) => auth.Admin,
                id => auth.Admin,
                (profile, password) =>
                {
                    Interlocked.Increment(ref checking);
                    release.Wait();
                    return PasswordOutcome.Rejected;
                },
                () => { },
                _ => null);
            AdminLogin login = new AdminLogin(blocking, new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" }) { Gate = gate, Limits = AuthFixture.NoSlowing(100, 1000) };

            Task<AdminLogin.Outcome>[] attempts = Enumerable.Range(0, 6)
                .Select(i => login.LoginAsync("Grid Owner", "guess " + i, IPAddress.Parse("203.0.113." + (i + 1)), auth.Store))
                .ToArray();

            // Four of the six come back at once, busy; two are inside the check, held up.
            await Task.WhenAny(Task.Delay(5000), Task.Run(async () =>
            {
                while (attempts.Count(a => a.IsCompleted) < 4 || Volatile.Read(ref checking) < 2)
                    await Task.Delay(10);
            }));
            Assert.That(attempts.Count(a => a.IsCompleted && a.Result.Busy), Is.EqualTo(4));
            Assert.That(Volatile.Read(ref checking), Is.EqualTo(2), "no more than the bound were checking at once");
            Assert.That(gate.InUse, Is.EqualTo(2));

            release.Set();
            AdminLogin.Outcome[] all = await Task.WhenAll(attempts);

            Assert.That(all.Count(o => o.Busy), Is.EqualTo(4));
            Assert.That(all.Count(o => !o.Busy && o.Issued == null && !o.Throttled), Is.EqualTo(2), "the two that were checked were refused as wrong");
            Assert.That(gate.InUse, Is.EqualTo(0));
        }

        private static readonly IPAddress Attacker = IPAddress.Parse("203.0.113.7");
        private static readonly IPAddress OwnersHome = IPAddress.Parse("198.51.100.20");

        [Test]
        public async Task Login_ABruteForcerFromOneAddressIsStoppedAtTheLimit()
        {
            using AuthFixture auth = new AuthFixture(limits: AuthFixture.NoSlowing(3, 100));

            for (int i = 0; i < 3; i++)
            {
                using HttpResponseMessage wrong = await auth.PostLogin("grid  OWNER", "guess " + i);
                Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            }

            // The same address and name: refused whatever the password, so a guess cannot be told right.
            using HttpResponseMessage throttled = await auth.PostLogin("Grid Owner", AuthFixture.Password);
            Assert.That(throttled.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
            Assert.That(throttled.Headers.RetryAfter?.Delta, Is.Not.Null.And.GreaterThan(TimeSpan.Zero));
            (string error, string _) = await ApiServerFixture.ReadError(throttled);
            Assert.That(error, Is.EqualTo(ApiError.TooManyRequests));

            using HttpResponseMessage unknownName = await auth.PostLogin("Nobody Here", "x");
            Assert.That(unknownName.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "another name from the same address still gets an answer");
        }

        [Test]
        public async Task Login_AnAttackerFailingForAnAccountsNameCannotStopTheOwnerAtAnotherAddress()
        {
            // Review F1: names are public, so what an anonymous caller does to a name must not lock its owner out.
            using AuthFixture auth = new AuthFixture(limits: AuthFixture.NoSlowing(3, 100));
            auth.Login.FailureFloor = TimeSpan.Zero;

            for (int i = 0; i < 20; i++)
                await auth.Login.LoginAsync("Grid Owner", "guess " + i, Attacker, auth.Store);

            AdminLogin.Outcome attacker = await auth.Login.LoginAsync("Grid Owner", AuthFixture.Password, Attacker, auth.Store);
            Assert.That(attacker.Throttled, Is.True, "the attacker's own address is stopped, even with the right password");

            AdminLogin.Outcome owner = await auth.Login.LoginAsync("Grid Owner", AuthFixture.Password, OwnersHome, auth.Store);
            Assert.That(owner.Issued, Is.Not.Null, "the owner at another address logs in");
            Assert.That(owner.Throttled, Is.False);
        }

        [Test]
        public async Task Login_SpellingTheNameAsTheDatabaseReadsItDoesNotGiveFreshGuesses()
        {
            // Review F3: the user table is accent and case insensitive, so these are one account and one counter.
            using AuthFixture auth = new AuthFixture(limits: AuthFixture.NoSlowing(3, 100));
            auth.Login.FailureFloor = TimeSpan.Zero;

            string[] spellings = { "Grid Owner", "Gr\u00edd \u00d3wner", "GR\u00ccD \u00d6WNER", "grid  owner" };
            foreach (string spelling in spellings.Take(3))
                Assert.That((await auth.Login.LoginAsync(spelling, "guess", Attacker, auth.Store)).Throttled, Is.False, spelling);

            AdminLogin.Outcome fourth = await auth.Login.LoginAsync(spellings[3], AuthFixture.Password, Attacker, auth.Store);
            Assert.That(fourth.Throttled, Is.True, "three guesses were all that address got at this account, in any spelling");
        }

        [Test]
        public async Task Login_AnUnknownNameIsCountedBySpellingOnly()
        {
            using AuthFixture auth = new AuthFixture(limits: AuthFixture.NoSlowing(2, 100));
            auth.Login.FailureFloor = TimeSpan.Zero;

            await auth.Login.LoginAsync("Nobody Here", "x", Attacker, auth.Store);
            await auth.Login.LoginAsync("nobody   HERE", "x", Attacker, auth.Store);
            Assert.That((await auth.Login.LoginAsync("NOBODY here", "x", Attacker, auth.Store)).Throttled, Is.True);
            Assert.That((await auth.Login.LoginAsync("Nobody There", "x", Attacker, auth.Store)).Throttled, Is.False, "another unknown name has its own count");
        }

        [Test]
        public async Task Login_TheOwnersRightPasswordIsNeverRefusedByWhatOthersDidToTheName()
        {
            // Review F1: failures against a name from many addresses (a distributed guesser) never refuse a correct password.
            using AuthFixture auth = new AuthFixture(limits: AuthFixture.NoSlowing(3, 100));
            auth.Login.FailureFloor = TimeSpan.Zero;

            for (int i = 0; i < 40; i++)
            {
                IPAddress botnet = IPAddress.Parse("203.0.113." + (i + 10));
                for (int guess = 0; guess < 3; guess++)
                    await auth.Login.LoginAsync("Grid Owner", "guess " + i + "/" + guess, botnet, auth.Store);
            }

            AdminLogin.Outcome owner = await auth.Login.LoginAsync("Grid Owner", AuthFixture.Password, OwnersHome, auth.Store);
            Assert.That(owner.Throttled, Is.False);
            Assert.That(owner.Issued, Is.Not.Null);
        }

        [Test]
        public async Task Login_FailuresAgainstANameSlowTheAnswerToAFailedLoginAndNeverARightPassword()
        {
            // Review F1: the name's failures from everywhere hold back the answer to a failure (bounded); a right password is not held.
            using AuthFixture auth = new AuthFixture(limits: new ThrottleLimits(100, 1000, TimeSpan.FromMinutes(15))
            {
                DelayAfterNameFailures = 2,
                DelayStep = TimeSpan.FromMilliseconds(300),
                DelayMax = TimeSpan.FromMilliseconds(600),
            });
            auth.Login.FailureFloor = TimeSpan.Zero;

            Stopwatch timer = Stopwatch.StartNew();
            for (int i = 0; i < 2; i++)
                await auth.Login.LoginAsync("Grid Owner", "guess", IPAddress.Parse("203.0.113." + (i + 1)), auth.Store);
            Assert.That(timer.Elapsed, Is.LessThan(TimeSpan.FromMilliseconds(300)), "the first failures are free");

            timer.Restart();
            AdminLogin.Outcome slowed = await auth.Login.LoginAsync("Grid Owner", "guess", IPAddress.Parse("203.0.113.9"), auth.Store);
            Assert.That(slowed.Issued, Is.Null);
            Assert.That(timer.Elapsed, Is.GreaterThanOrEqualTo(TimeSpan.FromMilliseconds(280)), "the third failure is held back");

            for (int i = 0; i < 6; i++)
                await auth.Login.LoginAsync("Grid Owner", "guess", IPAddress.Parse("203.0.113." + (i + 20)), auth.Store);
            timer.Restart();
            await auth.Login.LoginAsync("Grid Owner", "guess", IPAddress.Parse("203.0.113.99"), auth.Store);
            Assert.That(timer.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)), "bounded by the maximum");

            timer.Restart();
            AdminLogin.Outcome owner = await auth.Login.LoginAsync("Grid Owner", AuthFixture.Password, OwnersHome, auth.Store);
            Assert.That(owner.Issued, Is.Not.Null, "a right password is let through whatever was done to the name");
            Assert.That(timer.Elapsed, Is.LessThan(TimeSpan.FromMilliseconds(500)), "and not held back");
        }

        [Test]
        public async Task Login_IsThrottledByAddress()
        {
            using AuthFixture auth = new AuthFixture(limits: AuthFixture.NoSlowing(100, 2));

            (await auth.PostLogin("A One", "x")).Dispose();
            (await auth.PostLogin("B Two", "x")).Dispose();

            using HttpResponseMessage third = await auth.PostLogin("Grid Owner", AuthFixture.Password);
            Assert.That(third.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
        }

        [Test]
        public async Task Login_ASuccessForgetsThePairsFailures()
        {
            using AuthFixture auth = new AuthFixture(limits: AuthFixture.NoSlowing(3, 100));

            (await auth.PostLogin("Grid Owner", "wrong")).Dispose();
            (await auth.PostLogin("Grid Owner", "wrong")).Dispose();
            await auth.TokenFor("Grid Owner");
            (await auth.PostLogin("Grid Owner", "wrong")).Dispose();
            (await auth.PostLogin("Grid Owner", "wrong")).Dispose();

            Assert.That(await auth.TokenFor("Grid Owner"), Is.Not.Null);
        }

        [Test]
        public async Task Login_RefusesBodiesItCannotUse()
        {
            using AuthFixture auth = new AuthFixture();

            foreach (object body in new object[] { new { name = "Grid Owner" }, new { name = "", password = "x" }, new { name = new string('n', 129), password = "x" } })
            {
                using HttpResponseMessage response = await auth.Http.PostAsync("/v1/auth/login", System.Net.Http.Json.JsonContent.Create(body));
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), JsonSerializer.Serialize(body));
            }

            using HttpResponseMessage extra = await auth.Http.PostAsync("/v1/auth/login", System.Net.Http.Json.JsonContent.Create(new { name = "Grid Owner", password = AuthFixture.Password, godLevel = 255 }));
            Assert.That(extra.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "a field the route does not know is refused, not ignored");
        }

        [Test]
        public async Task Login_WithTheStoreDownIsRefusedClosed()
        {
            using AuthFixture auth = new AuthFixture();
            auth.Store.Down = true;

            using HttpResponseMessage response = await auth.PostLogin("Grid Owner", AuthFixture.Password);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            (string error, string _) = await ApiServerFixture.ReadError(response);
            Assert.That(error, Is.EqualTo(ApiError.Unavailable));
        }

        [Test]
        public async Task Login_ARevokeAllWhileTheAccountIsReadRefusesTheNewToken()
        {
            // Review M2 at the route: the hook fires (god level lowered) between the floor and the issue.
            using AuthFixture auth = new AuthFixture();
            DateTimeOffset floor = await auth.Store.NowAsync();
            await auth.Store.RevokeAllAsync(auth.Admin.ID.Guid);
            IssuedToken raced = await auth.Store.CreateAsync(new NewPrincipal
            {
                Kind = PrincipalKind.User,
                UserId = auth.Admin.ID.Guid,
                Scopes = Scopes.Administrator,
                IdleTimeout = TimeSpan.FromHours(1),
                Lifetime = TimeSpan.FromHours(12),
                HydratedAt = floor,
            });

            using HttpResponseMessage me = await auth.Send(HttpMethod.Get, "/v1/auth/whoami", raced.Token);
            Assert.That(me.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        [Test]
        public async Task Login_ThatRacedAPermissionChangeOfItsOwnAccountIsRefusedNotGivenADeadToken()
        {
            // Review F9: a permission change lands between the password check and the issue; the token is born revoked. The login says
            // so (503, try again) instead of answering 200 with a token that is refused at its first use.
            using AuthFixture auth = new AuthFixture();
            Guid admin = auth.Admin.ID.Guid;
            auth.Store.AfterCreate = () => auth.Store.RevokeAllAsync(admin).GetAwaiter().GetResult();

            using HttpResponseMessage response = await auth.PostLogin("Grid Owner", AuthFixture.Password);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(response.Headers.RetryAfter?.Delta, Is.EqualTo(TimeSpan.FromSeconds(1)));
            (string error, string _) = await ApiServerFixture.ReadError(response);
            Assert.That(error, Is.EqualTo(ApiError.Unavailable));
            Assert.That(await response.Content.ReadAsStringAsync(), Does.Not.Contain(auth.Store.LastCreated.Token));
            Assert.That((await auth.Store.ValidateAsync(auth.Store.LastCreated.Token)).IsValid, Is.False);
            Assert.That(await auth.Store.FindAsync(auth.Store.LastCreated.Principal.TokenId), Is.Null, "and it is not left behind in the store");

            // The next login sees the new state and succeeds.
            auth.Store.AfterCreate = null;
            await Task.Delay(5);
            Assert.That(await auth.TokenFor("Grid Owner"), Is.Not.Null);
        }

        // ---- the bearer token ----

        [Test]
        public async Task EveryRefusalOfATokenGivesTheSameBytes()
        {
            // Malformed, unknown, revoked one by one, revoked by marker, expired, no header, another scheme, two headers.
            using AuthFixture auth = new AuthFixture();
            string revokedOne = await auth.TokenFor("Grid Owner");
            await auth.Send(HttpMethod.Post, "/v1/auth/logout", revokedOne);
            string revokedAll = await auth.TokenFor("Grid Owner");
            await auth.Store.RevokeAllAsync(auth.Admin.ID.Guid);
            await Task.Delay(5);
            string expired = await auth.TokenFor("Grid Owner");
            auth.Store.Refuse[expired] = TokenRefusal.Expired;
            string unknown = TokenRules.NewToken(auth.Admin.ID.Guid);

            List<Func<HttpRequestMessage>> requests = new List<Func<HttpRequestMessage>>
            {
                () => AuthFixture.With(HttpMethod.Get, "/v1/auth/whoami", "not-a-token"),
                () => AuthFixture.With(HttpMethod.Get, "/v1/auth/whoami", new string('A', 4096)),
                () => AuthFixture.With(HttpMethod.Get, "/v1/auth/whoami", unknown),
                () => AuthFixture.With(HttpMethod.Get, "/v1/auth/whoami", revokedOne),
                () => AuthFixture.With(HttpMethod.Get, "/v1/auth/whoami", revokedAll),
                () => AuthFixture.With(HttpMethod.Get, "/v1/auth/whoami", expired),
                () => AuthFixture.With(HttpMethod.Get, "/v1/auth/whoami", null),
                () =>
                {
                    HttpRequestMessage basic = AuthFixture.With(HttpMethod.Get, "/v1/auth/whoami", null);
                    basic.Headers.Authorization = new AuthenticationHeaderValue("Basic", "R3JpZCBPd25lcjpwYXNz");
                    return basic;
                },
                () =>
                {
                    HttpRequestMessage two = AuthFixture.With(HttpMethod.Get, "/v1/auth/whoami", null);
                    two.Headers.TryAddWithoutValidation("Authorization", new[] { "Bearer " + unknown, "Bearer " + expired });
                    return two;
                },
            };

            string expected = null;
            for (int i = 0; i < requests.Count; i++)
            {
                using HttpRequestMessage request = requests[i]();
                using HttpResponseMessage response = await auth.Http.SendAsync(request);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "case " + i);
                Assert.That(response.Headers.WwwAuthenticate.ToString(), Is.EqualTo("Bearer"), "case " + i);
                string shape = await Shape(response);
                expected ??= shape;
                Assert.That(shape, Is.EqualTo(expected), "case " + i);
            }

            // And on a route with a scope, the same.
            using HttpResponseMessage onTokens = await auth.Send(HttpMethod.Get, "/v1/tokens", expired);
            Assert.That(await Shape(onTokens), Is.EqualTo(expected));
        }

        [Test]
        public async Task TheBearerSchemeIsCaseInsensitive()
        {
            using AuthFixture auth = new AuthFixture();
            string token = await auth.TokenFor("Grid Owner");

            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "/v1/auth/whoami");
            request.Headers.TryAddWithoutValidation("Authorization", "bearer " + token);
            using HttpResponseMessage response = await auth.Http.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task ATokenInTheQueryStringIsRefusedAndRevoked()
        {
            using AuthFixture auth = new AuthFixture();
            string token = await auth.TokenFor("Grid Owner");

            foreach (string path in new[] { "/v1/auth/whoami?access_token=" + token, "/v1/auth/whoami?x=" + token, "/v1/health?token=anything" })
            {
                using HttpResponseMessage response = await auth.Send(HttpMethod.Get, path, token);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), path);
                (string error, string message) = await ApiServerFixture.ReadError(response);
                Assert.That(error, Is.EqualTo("token_in_query"), path);
                Assert.That(message, Does.Not.Contain(token));
            }

            using HttpResponseMessage after = await auth.Send(HttpMethod.Get, "/v1/auth/whoami", token);
            Assert.That(after.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "it was in a URL, so it was revoked");
        }

        [Test]
        public async Task ATokenInTheUrlPathIsRefusedAndRevokedAsOneInTheQueryIs()
        {
            // Review F11: DELETE /v1/tokens/<the token> (a client that sent the token where the identifier goes) answered 404 and left
            // the token in the URL, and so in proxy and browser logs.
            using AuthFixture auth = new AuthFixture();
            string admin = await auth.TokenFor("Grid Owner");
            string leaked = await CreateService(auth, admin, ServiceToken("leaks", Scopes.ConsoleRead));

            foreach (string path in new[] { "/v1/tokens/" + leaked, "/v1/auth/whoami/" + leaked, "/v1/x/" + leaked + "/y" })
            {
                string another = await CreateService(auth, admin, ServiceToken("again " + path.Length, Scopes.ConsoleRead));
                using HttpResponseMessage response = await auth.Send(HttpMethod.Delete, path, admin);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), path);
                (string error, string message) = await ApiServerFixture.ReadError(response);
                Assert.That(error, Is.EqualTo("token_in_query"), path);
                Assert.That(message, Does.Not.Contain(leaked));
                Assert.That((await auth.Send(HttpMethod.Get, "/v1/auth/whoami", another)).StatusCode, Is.EqualTo(HttpStatusCode.OK), "a token that was not in the URL is untouched");
            }

            Assert.That((await auth.Send(HttpMethod.Get, "/v1/auth/whoami", leaked)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "revoked");
            Assert.That((await auth.Send(HttpMethod.Get, "/v1/auth/whoami", admin)).StatusCode, Is.EqualTo(HttpStatusCode.OK), "the caller's own bearer token is not the one in the URL");

            // The identifier is not a token and still works in the path.
            string victim = await CreateService(auth, admin, ServiceToken("victim", Scopes.ConsoleRead));
            string id = (await auth.Store.ValidateAsync(victim)).Principal.TokenId;
            Assert.That((await auth.Send(HttpMethod.Delete, "/v1/tokens/" + id, admin)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task TheTokenGuardLooksUpAtMostAFewValuesPerRequest()
        {
            // Review F11: a request line of 8 KiB holds about 120 token-shaped values; each used to cost a store round trip.
            using AuthFixture auth = new AuthFixture();
            string many = String.Join("&", Enumerable.Range(0, 100).Select(i => "v" + i + "=" + TokenRules.NewToken(Guid.NewGuid())));
            int before = auth.Store.ValidateCalls;

            using HttpResponseMessage response = await auth.Send(HttpMethod.Get, "/v1/health?" + many, null);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "still refused");
            Assert.That(auth.Store.ValidateCalls - before, Is.LessThanOrEqualTo(4), "but only a few were looked up");
        }

        [Test]
        public async Task Logout_RevokesTheTokenItCarries()
        {
            using AuthFixture auth = new AuthFixture();
            string token = await auth.TokenFor("Grid Owner");
            string other = await auth.TokenFor("Grid Owner");

            using HttpResponseMessage logout = await auth.Send(HttpMethod.Post, "/v1/auth/logout", token);
            Assert.That(logout.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using JsonDocument body = await Json(logout);
            Assert.That(body.RootElement.GetProperty("revoked").GetBoolean(), Is.True);

            Assert.That((await auth.Send(HttpMethod.Get, "/v1/auth/whoami", token)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await auth.Send(HttpMethod.Get, "/v1/auth/whoami", other)).StatusCode, Is.EqualTo(HttpStatusCode.OK), "only that one");
        }

        [Test]
        public async Task WithTheStoreDownATokenIsRefusedClosed()
        {
            using AuthFixture auth = new AuthFixture();
            string token = await auth.TokenFor("Grid Owner");
            auth.Store.Down = true;

            foreach (string path in new[] { "/v1/auth/whoami", "/v1/tokens" })
            {
                using HttpResponseMessage response = await auth.Send(HttpMethod.Get, path, token);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable), path);
            }
        }

        // ---- tokens ----

        private static object ServiceToken(string label, params string[] scopes)
        {
            return new { label, scopes };
        }

        private static async Task<string> CreateService(AuthFixture auth, string creator, object body)
        {
            using HttpResponseMessage response = await auth.Send(HttpMethod.Post, "/v1/tokens", creator, body);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created), await response.Content.ReadAsStringAsync());
            using JsonDocument json = await Json(response);
            return json.RootElement.GetProperty("token").GetString();
        }

        [Test]
        public async Task Tokens_AnAdministratorCreatesAServiceTokenThatHoldsOnlyItsScopes()
        {
            using AuthFixture auth = new AuthFixture();
            string admin = await auth.TokenFor("Grid Owner");

            using HttpResponseMessage created = await auth.Send(HttpMethod.Post, "/v1/tokens", admin, ServiceToken("grid manager", Scopes.ConsoleExecute));
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            using JsonDocument body = await Json(created);
            string service = body.RootElement.GetProperty("token").GetString();
            JsonElement details = body.RootElement.GetProperty("details");
            Assert.That(details.GetProperty("kind").GetString(), Is.EqualTo("service"));
            Assert.That(details.GetProperty("userId").GetGuid(), Is.EqualTo(auth.Admin.ID.Guid), "the creator's id");
            Assert.That(details.GetProperty("expiresAt").ValueKind, Is.EqualTo(JsonValueKind.Null), "no expiry unless asked");
            Assert.That(details.GetProperty("idleTimeoutSeconds").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(created.Headers.Location.ToString(), Is.EqualTo("/v1/tokens/" + details.GetProperty("tokenId").GetString()));

            using HttpResponseMessage me = await auth.Send(HttpMethod.Get, "/v1/auth/whoami", service);
            using JsonDocument who = await Json(me);
            Assert.That(who.RootElement.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()), Is.EqualTo(new[] { Scopes.ConsoleExecute }));
        }

        [Test]
        public async Task Tokens_AServiceTokenWithoutTokensAdminCannotCreateListOrRevoke()
        {
            using AuthFixture auth = new AuthFixture();
            string admin = await auth.TokenFor("Grid Owner");
            string service = await CreateService(auth, admin, ServiceToken("grid manager", Scopes.ConsoleExecute, Scopes.ConsoleRead));

            HttpResponseMessage[] answers =
            {
                await auth.Send(HttpMethod.Post, "/v1/tokens", service, ServiceToken("again", Scopes.ConsoleExecute)),
                await auth.Send(HttpMethod.Get, "/v1/tokens", service),
                await auth.Send(HttpMethod.Delete, "/v1/tokens/" + new string('0', 32), service),
                await auth.Send(HttpMethod.Post, "/v1/tokens/revoke-all?user=" + auth.Admin.ID.Guid, service),
            };

            foreach (HttpResponseMessage answer in answers)
            {
                Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), answer.RequestMessage.RequestUri.ToString());
                (string error, string _) = await ApiServerFixture.ReadError(answer);
                Assert.That(error, Is.EqualTo(ApiError.Forbidden));
                answer.Dispose();
            }
        }

        [Test]
        public async Task Tokens_NoTokenCanGiveAScopeItDoesNotHold()
        {
            using AuthFixture auth = new AuthFixture();
            string admin = await auth.TokenFor("Grid Owner");
            string delegated = await CreateService(auth, admin, ServiceToken("token desk", Scopes.TokensAdmin, Scopes.ConsoleRead));

            using HttpResponseMessage escalate = await auth.Send(HttpMethod.Post, "/v1/tokens", delegated, ServiceToken("more", Scopes.ConsoleExecute));
            Assert.That(escalate.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            (string error, string _) = await ApiServerFixture.ReadError(escalate);
            Assert.That(error, Is.EqualTo("scope_not_held"));

            using HttpResponseMessage mixed = await auth.Send(HttpMethod.Post, "/v1/tokens", delegated, ServiceToken("mixed", Scopes.ConsoleRead, Scopes.UsersWrite));
            Assert.That(mixed.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "one scope too many refuses the lot");

            Assert.That(await CreateService(auth, delegated, ServiceToken("less", Scopes.ConsoleRead)), Is.Not.Null, "a subset of its own is fine");
        }

        [Test]
        public async Task Tokens_RefusesScopesAndExpiriesItCannotGive()
        {
            using AuthFixture auth = new AuthFixture();
            string admin = await auth.TokenFor("Grid Owner");

            object[] bad =
            {
                ServiceToken("region", Scopes.RegionSelf),
                ServiceToken("unknown", "console:everything"),
                ServiceToken("none"),
                ServiceToken("", Scopes.ConsoleRead),
                new { label = "past", scopes = new[] { Scopes.ConsoleRead }, expiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) },
                new { label = "too soon", scopes = new[] { Scopes.ConsoleRead }, expiresAt = DateTimeOffset.UtcNow.AddSeconds(10) },
                new { label = "too far", scopes = new[] { Scopes.ConsoleRead }, expiresAt = DateTimeOffset.UtcNow.AddYears(11) },
            };

            foreach (object body in bad)
            {
                using HttpResponseMessage response = await auth.Send(HttpMethod.Post, "/v1/tokens", admin, body);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), JsonSerializer.Serialize(body));
            }

            DateTimeOffset expiry = DateTimeOffset.UtcNow.AddDays(30);
            using HttpResponseMessage capped = await auth.Send(HttpMethod.Post, "/v1/tokens", admin,
                new { label = "a month", scopes = new[] { Scopes.ConsoleRead }, expiresAt = expiry });
            Assert.That(capped.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            using JsonDocument json = await Json(capped);
            Assert.That(json.RootElement.GetProperty("details").GetProperty("expiresAt").GetDateTimeOffset(), Is.EqualTo(expiry).Within(TimeSpan.FromSeconds(5)));
        }

        [Test]
        public async Task Tokens_TheListShowsLabelsScopesAndLastUseButNeverAToken()
        {
            using AuthFixture auth = new AuthFixture();
            string admin = await auth.TokenFor("Grid Owner");
            string service = await CreateService(auth, admin, ServiceToken("grid manager", Scopes.ConsoleExecute));
            await auth.Send(HttpMethod.Get, "/v1/auth/whoami", service);

            using HttpResponseMessage list = await auth.Send(HttpMethod.Get, "/v1/tokens", admin);
            Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            string text = await list.Content.ReadAsStringAsync();
            Assert.That(text, Does.Not.Contain(admin).And.Not.Contain(service));
            using JsonDocument body = JsonDocument.Parse(text);
            JsonElement[] tokens = body.RootElement.GetProperty("tokens").EnumerateArray().ToArray();
            Assert.That(tokens.Select(t => t.GetProperty("label").GetString()), Is.EquivalentTo(new[] { "login", "grid manager" }));
            Assert.That(tokens.Single(t => t.GetProperty("label").GetString() == "grid manager").GetProperty("lastUsedAt").ValueKind, Is.Not.EqualTo(JsonValueKind.Null));

            using HttpResponseMessage other = await auth.Send(HttpMethod.Get, "/v1/tokens?user=" + Guid.NewGuid(), admin);
            using JsonDocument none = await Json(other);
            Assert.That(none.RootElement.GetProperty("tokens").GetArrayLength(), Is.EqualTo(0));
            Assert.That((await auth.Send(HttpMethod.Get, "/v1/tokens?user=nobody", admin)).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task Tokens_DeleteRevokesOneByIdentifier()
        {
            using AuthFixture auth = new AuthFixture();
            string admin = await auth.TokenFor("Grid Owner");
            using HttpResponseMessage created = await auth.Send(HttpMethod.Post, "/v1/tokens", admin, ServiceToken("grid manager", Scopes.ConsoleExecute));
            using JsonDocument body = await Json(created);
            string service = body.RootElement.GetProperty("token").GetString();
            string id = body.RootElement.GetProperty("details").GetProperty("tokenId").GetString();

            using HttpResponseMessage deleted = await auth.Send(HttpMethod.Delete, "/v1/tokens/" + id, admin);
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await auth.Send(HttpMethod.Get, "/v1/auth/whoami", service)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await auth.Send(HttpMethod.Delete, "/v1/tokens/" + id, admin)).StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "already gone");
            Assert.That((await auth.Send(HttpMethod.Delete, "/v1/tokens/" + service, admin)).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest),
                "a token is not its identifier, and one in the path is refused like one in the query (review F11; it used to answer 404 and leave the token in the URL)");
        }

        [Test]
        public async Task Tokens_RevokeAllOfACreatorEndsTheServiceTokensTheyMade()
        {
            using AuthFixture auth = new AuthFixture();
            UserProfileData second = auth.Accounts.Add("Second", "Admin", AuthFixture.Password, 250);
            string admin = await auth.TokenFor("Grid Owner");
            string other = await auth.TokenFor("Second Admin");
            string service = await CreateService(auth, other, ServiceToken("made by the second", Scopes.ConsoleRead));

            using HttpResponseMessage revoked = await auth.Send(HttpMethod.Post, "/v1/tokens/revoke-all?user=" + second.ID.Guid, admin);
            Assert.That(revoked.StatusCode, Is.EqualTo(HttpStatusCode.OK));

            Assert.That((await auth.Send(HttpMethod.Get, "/v1/auth/whoami", other)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await auth.Send(HttpMethod.Get, "/v1/auth/whoami", service)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "the service token carries its creator's id");
            Assert.That((await auth.Send(HttpMethod.Get, "/v1/auth/whoami", admin)).StatusCode, Is.EqualTo(HttpStatusCode.OK), "another user's are untouched");
            await Task.Delay(5);
            Assert.That(await auth.TokenFor("Second Admin"), Is.Not.Null, "a login afterwards works");

            Assert.That((await auth.Send(HttpMethod.Post, "/v1/tokens/revoke-all", admin)).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "user is required");
        }

        [Test]
        public async Task Tokens_ACreatorRevokedWhileCreatingGetsNoServiceToken()
        {
            // The creator's token passes the check, then is revoked (a permission change) before the new token exists.
            using AuthFixture auth = new AuthFixture();
            string admin = await auth.TokenFor("Grid Owner");
            auth.Store.AfterCreate = () => auth.Store.Refuse[admin] = TokenRefusal.Revoked;

            using HttpResponseMessage raced = await auth.Send(HttpMethod.Post, "/v1/tokens", admin, ServiceToken("raced", Scopes.ConsoleRead));

            Assert.That(raced.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await raced.Content.ReadAsStringAsync(), Does.Not.Contain(auth.Store.LastCreated.Token));
            Assert.That(await auth.Store.FindAsync(auth.Store.LastCreated.Principal.TokenId), Is.Null, "the token made in the race was revoked");
        }

        // ---- the permission-change hook (item 4) ----

        [Test]
        public async Task APermissionChangeRevokesEveryTokenAndTheNextLoginSeesTheNewLevel()
        {
            using AuthFixture auth = new AuthFixture(s => s.AdminMinGodLevel = 200);
            UserProfileData demoted = auth.Accounts.Add("Soon", "Admin", AuthFixture.Password, 250);
            string login = await auth.TokenFor("Soon Admin");
            string service = await CreateService(auth, login, ServiceToken("made before", Scopes.ConsoleRead));

            IPrincipalInvalidator before = PrincipalInvalidation.Current;
            PrincipalInvalidation.Current = new TokenStorePrincipalInvalidator(auth.Store);
            try
            {
                using LogCapture log = new LogCapture();
                demoted.GodLevel = 200;   // stored first, then the hook, as UserProfileManager.UpdateUserProfile does
                PrincipalInvalidation.User(demoted.ID, "god level changed from 250 to 200");
                Assert.That(log.Lines, Has.Some.Contains("Revoked the tokens of " + demoted.ID));
            }
            finally
            {
                PrincipalInvalidation.Current = before;
            }

            Assert.That((await auth.Send(HttpMethod.Get, "/v1/auth/whoami", login)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await auth.Send(HttpMethod.Get, "/v1/auth/whoami", service)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

            await Task.Delay(5);
            using HttpResponseMessage again = await auth.PostLogin("Soon Admin", AuthFixture.Password);
            using JsonDocument body = await Json(again);
            Assert.That(body.RootElement.GetProperty("details").GetProperty("scopes").EnumerateArray().Select(s => s.GetString()), Is.EquivalentTo(Scopes.Observer));
        }

        [Test]
        public async Task AHookWithTheStoreDownSaysSoAndDoesNotThrow()
        {
            using AuthFixture auth = new AuthFixture();
            auth.Store.Down = true;
            using LogCapture log = new LogCapture();

            new TokenStorePrincipalInvalidator(auth.Store).InvalidateUser(auth.Admin.ID, "estate manager removed");

            Assert.That(log.Lines, Has.Some.Contains("cannot be reached").And.Contains("revoke-all?user=" + auth.Admin.ID));
            await Task.CompletedTask;
        }

        // ---- deny by default ----

        [Test]
        public void ARouteThatDeclaresNoAccessRuleStopsTheServerStarting()
        {
            AdminApiRouteGroup careless = new AdminApiRouteGroup("users", group => group.MapGet("/everything", () => TypedResults.Ok("all")));

            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => new ApiServerFixture(groups: new[] { careless }).Dispose());
            Assert.That(e.Message, Does.Contain("/v1/users/everything"));
        }

        // ---- secrecy ----

        [Test]
        public async Task Logs_NeverHoldATokenAPasswordOrAHash()
        {
            using LogCapture log = new LogCapture();
            List<string> secrets = new List<string> { AuthFixture.Password, "guess-7d1f-hunter2" };
            using (AuthFixture auth = new AuthFixture())
            {
                secrets.Add(auth.Admin.PasswordHash2);
                secrets.Add(auth.Admin.PasswordHash);
                string admin = await auth.TokenFor("Grid Owner");
                (await auth.PostLogin("Grid Owner", "guess-7d1f-hunter2")).Dispose();
                (await auth.PostLogin("Nobody Here", AuthFixture.Password)).Dispose();
                string service = await CreateService(auth, admin, ServiceToken("grid manager", Scopes.ConsoleExecute));
                (await auth.Send(HttpMethod.Get, "/v1/auth/whoami", service)).Dispose();
                (await auth.Send(HttpMethod.Get, "/v1/auth/whoami?access_token=" + service, null)).Dispose();
                (await auth.Send(HttpMethod.Get, "/v1/tokens", admin)).Dispose();
                (await auth.Send(HttpMethod.Get, "/v1/auth/whoami", TokenRules.NewToken(Guid.NewGuid()))).Dispose();
                (await auth.Send(HttpMethod.Post, "/v1/auth/logout", admin)).Dispose();
                auth.Store.Down = true;
                (await auth.Send(HttpMethod.Get, "/v1/auth/whoami", admin)).Dispose();
                (await auth.PostLogin("Grid Owner", AuthFixture.Password)).Dispose();
                secrets.Add(admin);
                secrets.Add(service);
                secrets.Add(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(admin))));
                secrets.Add(LoginSecret.Md5Hex(AuthFixture.Password));
            }

            string all = String.Join("\n", log.Lines);
            Assert.That(log.Lines, Has.Some.Contains("logged in"), "the capture saw the logins");
            foreach (string secret in secrets.Where(s => !String.IsNullOrEmpty(s)))
            {
                Assert.That(all, Does.Not.Contain(secret));
                if (secret.Length > 16)
                    Assert.That(all, Does.Not.Contain(secret.Substring(secret.Length - 16)), "not even a part");
            }
            Assert.That(all, Does.Not.Contain("Nobody Here"), "a name that is not an account is not logged");
            Assert.That(all, Does.Not.Contain("Grid Owner").And.Not.Contain("Grid").And.Not.Contain("Owner"), "nor is the name of one that is (its id is)");
        }
    }
}
