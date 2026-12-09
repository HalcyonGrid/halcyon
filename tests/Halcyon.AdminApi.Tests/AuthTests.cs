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
using Halcyon.Framework;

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

        private static IEnumerable<string> TokenScopesOf(JsonElement details)
        {
            return details.GetProperty("scopes").EnumerateArray().Select(s => s.GetString());
        }

        [Test]
        public async Task Login_IssuesATokenWithTheScopesTheAccountWasGrantedAndTheSessionLifetimes()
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
            Assert.That(TokenScopesOf(details), Is.EquivalentTo(Scopes.AccountGrantable.Where(s => s != Scopes.AuthLogin)),
                "exactly what the account was granted, less auth:login, which is checked and not carried");
            Assert.That(details.GetProperty("idleTimeoutSeconds").GetInt32(), Is.EqualTo(3600));
            Assert.That(details.GetProperty("expiresAt").GetDateTimeOffset() - details.GetProperty("issuedAt").GetDateTimeOffset(), Is.EqualTo(TimeSpan.FromHours(12)));
            Assert.That(details.ToString(), Does.Not.Contain(token), "the details never repeat the token");
            Assert.That(details.TryGetProperty("godLevel", out _), Is.False, "a token carries no god level (ADR 0036)");

            using HttpResponseMessage me = await auth.Send(HttpMethod.Get, "/v1/auth/whoami", token);
            Assert.That(me.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using JsonDocument who = await Json(me);
            Assert.That(who.RootElement.GetProperty("userName").GetString(), Is.EqualTo("Grid Owner"));
            Assert.That(who.RootElement.TryGetProperty("godLevel", out _), Is.False, "whoami lost godLevel");
            Assert.That(TokenScopesOf(who.RootElement), Does.Not.Contain(Scopes.AuthLogin), "whoami does not list auth:login");
            Assert.That(who.RootElement.ToString(), Does.Not.Contain(token));
        }

        [Test]
        public async Task Login_AnAccountWithNoGrantCannotLogIn()
        {
            using AuthFixture auth = new AuthFixture();
            auth.Accounts.Add("Never", "Granted", AuthFixture.Password, 0);

            using HttpResponseMessage response = await auth.PostLogin("Never Granted", AuthFixture.Password);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "deny by default");
            (string error, string _) = await ApiServerFixture.ReadError(response);
            Assert.That(error, Is.EqualTo("invalid_credentials"));
        }

        [TestCase(250)]
        [TestCase(255)]
        public async Task Login_GodLevelAloneGivesNothing(int godLevel)
        {
            // Brief 44: god level is an in-world power. An account of any god level with no grant cannot log in.
            using AuthFixture auth = new AuthFixture();
            auth.Accounts.Add("God", "Almighty", AuthFixture.Password, godLevel);

            using HttpResponseMessage response = await auth.PostLogin("God Almighty", AuthFixture.Password);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        [Test]
        public async Task Login_AnAccountHoldingEveryScopeButAuthLoginCannotLogInAndGrantingItBackRestoresTheSameScopes()
        {
            using AuthFixture auth = new AuthFixture();
            UserProfileData holder = auth.Accounts.Add("Almost", "There", AuthFixture.Password, 0);
            auth.Accounts.Grant(holder, Scopes.AccountGrantable.Where(s => s != Scopes.AuthLogin));

            using HttpResponseMessage refused = await auth.PostLogin("Almost There", AuthFixture.Password);
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "whatever else it holds");

            auth.Accounts.Grant(holder, Scopes.AuthLogin);
            using HttpResponseMessage response = await auth.PostLogin("Almost There", AuthFixture.Password);
            using JsonDocument body = await Json(response);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(TokenScopesOf(body.RootElement.GetProperty("details")), Is.EquivalentTo(Scopes.AccountGrantable.Where(s => s != Scopes.AuthLogin)),
                "exactly what it held, no more");
        }

        [Test]
        public async Task Login_AnAccountHoldingOnlyAuthLoginGetsATokenThatCanOnlyWhoAmIAndLogOut()
        {
            using AuthFixture auth = new AuthFixture();
            UserProfileData prepared = auth.Accounts.Add("Not", "Yet", AuthFixture.Password, 0);
            auth.Accounts.Grant(prepared, Scopes.AuthLogin);

            string token = await auth.TokenFor("Not Yet");

            using HttpResponseMessage me = await auth.Send(HttpMethod.Get, "/v1/auth/whoami", token);
            using JsonDocument who = await Json(me);
            Assert.That(me.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(TokenScopesOf(who.RootElement), Is.Empty);
            Assert.That((await auth.Send(HttpMethod.Get, "/v1/tokens", token)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await auth.Send(HttpMethod.Post, "/v1/auth/logout", token)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task Login_GodLevelZeroGivenAdministratorGetsEveryScopeButTheTwoConsoleOnes()
        {
            using AuthFixture auth = new AuthFixture();
            UserProfileData operatorAccount = auth.Accounts.Add("Website", "Operator", AuthFixture.Password, 0);
            ApplyPlan plan = auth.Accounts.Apply(operatorAccount, Scopes.BuiltInTemplates.Single(t => t.Name == "administrator"));

            using HttpResponseMessage response = await auth.PostLogin("Website Operator", AuthFixture.Password);
            using JsonDocument body = await Json(response);

            Assert.That(plan.Skipped, Is.Empty);
            JsonElement details = body.RootElement.GetProperty("details");
            Assert.That(TokenScopesOf(details), Is.EquivalentTo(Scopes.AccountGrantable.Where(s => s != Scopes.AuthLogin)));
        }

        [Test]
        public async Task Login_ObserverGivesExactlyItsScopesLessAuthLogin()
        {
            using AuthFixture auth = new AuthFixture();
            UserProfileData watcher = auth.Accounts.Add("Just", "Watching", AuthFixture.Password, 0);
            auth.Accounts.Apply(watcher, Scopes.BuiltInTemplates.Single(t => t.Name == "observer"));

            using HttpResponseMessage response = await auth.PostLogin("Just Watching", AuthFixture.Password);
            using JsonDocument body = await Json(response);

            Assert.That(TokenScopesOf(body.RootElement.GetProperty("details")), Is.EquivalentTo(new[] { Scopes.RegionsRead, Scopes.UsersRead, Scopes.AccessRead, Scopes.DiagnosticsRead, Scopes.JobsRead, Scopes.ContentRead, Scopes.EstatesRead, Scopes.SignUpRead }));
        }

        [Test]
        public async Task Login_ApplyingTwoTemplatesGivesTheUnionAndApplyingAgainChangesNothing()
        {
            using AuthFixture auth = new AuthFixture();
            UserProfileData person = auth.Accounts.Add("Two", "Roles", AuthFixture.Password, 0);
            RoleTemplate observer = Scopes.BuiltInTemplates.Single(t => t.Name == "observer");
            RoleTemplate tokensOnly = new RoleTemplate("tokens-only", "", new[] { Scopes.AuthLogin, Scopes.TokensAdmin }, false);

            auth.Accounts.Apply(person, observer);
            ApplyPlan second = auth.Accounts.Apply(person, tokensOnly);
            ApplyPlan again = auth.Accounts.Apply(person, tokensOnly);

            Assert.That(second.ToGrant, Is.EqualTo(new[] { Scopes.TokensAdmin }));
            Assert.That(second.AlreadyHeld, Is.EqualTo(new[] { Scopes.AuthLogin }));
            Assert.That(again.ToGrant, Is.Empty, "safe to repeat: it grants what is missing");
            using HttpResponseMessage response = await auth.PostLogin("Two Roles", AuthFixture.Password);
            using JsonDocument body = await Json(response);
            Assert.That(TokenScopesOf(body.RootElement.GetProperty("details")),
                Is.EquivalentTo(new[] { Scopes.RegionsRead, Scopes.UsersRead, Scopes.AccessRead, Scopes.DiagnosticsRead, Scopes.JobsRead, Scopes.ContentRead, Scopes.EstatesRead, Scopes.SignUpRead, Scopes.TokensAdmin }));
        }

        [Test]
        public void ApplyingATemplateNeverRemovesAndSkipsWhatAnAccountMayNotHold()
        {
            RoleTemplate stale = new RoleTemplate("stale", "", new[] { Scopes.RegionsRead, "scopes:from-the-future", Scopes.RegionSelf }, false);

            ApplyPlan plan = AdminScopes.PlanApply(new[] { Scopes.TokensAdmin }, stale);

            Assert.That(plan.ToGrant, Is.EqualTo(new[] { Scopes.RegionsRead }));
            Assert.That(plan.Skipped, Is.EquivalentTo(new[] { "scopes:from-the-future", Scopes.RegionSelf }), "a stored template that names a scope the code does not know: skipped and reported");
            Assert.That(plan.AlreadyHeld, Is.Empty);
        }

        [Test]
        public async Task Login_AGrantedScopeTheCodeDoesNotKnowIsIgnoredAndNamedInTheLog()
        {
            using AuthFixture auth = new AuthFixture();
            UserProfileData person = auth.Accounts.Add("Old", "Grant", AuthFixture.Password, 0);
            auth.Accounts.Grant(person, Scopes.AuthLogin, Scopes.RegionsRead, "widgets:frobnicate", Scopes.RegionSelf, "bad name\r\nforged line");
            using LogCapture log = new LogCapture();

            using HttpResponseMessage response = await auth.PostLogin("Old Grant", AuthFixture.Password);
            using JsonDocument body = await Json(response);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(TokenScopesOf(body.RootElement.GetProperty("details")), Is.EqualTo(new[] { Scopes.RegionsRead }), "region:self and unknown names are never in a login");
            Assert.That(log.Lines, Has.Some.Contains("widgets:frobnicate"));
            Assert.That(log.Lines, Has.None.Contains("forged line"), "a name that is not made of a scope's characters is not written out");
        }

        [Test]
        public async Task Login_AGrantRowThatStillNamesARemovedConsoleScopeIsIgnoredAndNamedOnceAndTheRestIsKept()
        {
            // Brief 43 stage 5: core upgrade 15 deletes the grants of console:execute and console:read; a row that survives (written by hand, or by a copy of the old code) grants nothing.
            using AuthFixture auth = new AuthFixture();
            UserProfileData person = auth.Accounts.Add("Old", "Console", AuthFixture.Password, 0);
            auth.Accounts.Grant(person, Scopes.AuthLogin, Scopes.RegionsRead, "console:execute", "console:read");
            using LogCapture log = new LogCapture();

            for (int i = 0; i < 2; i++)
            {
                using HttpResponseMessage response = await auth.PostLogin("Old Console", AuthFixture.Password);
                using JsonDocument body = await Json(response);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(TokenScopesOf(body.RootElement.GetProperty("details")), Is.EqualTo(new[] { Scopes.RegionsRead }), "a removed scope is never in a login");
            }

            Assert.That(log.Lines.Count(l => l.Contains("console:execute") && l.Contains("ignored")), Is.EqualTo(1), "named once, not on every login");
            Assert.That(log.Lines.Count(l => l.Contains("console:read") && l.Contains("ignored")), Is.EqualTo(1));
        }

        [Test]
        public async Task Login_CarriesTheEstateRolesButTheyGrantNoScope()
        {
            using AuthFixture auth = new AuthFixture();
            UserProfileData manager = auth.Accounts.Add("Estate", "Manager", AuthFixture.Password, 0);
            auth.Accounts.Apply(manager, Scopes.BuiltInTemplates.Single(t => t.Name == "observer"));
            auth.Accounts.EstateRoles[manager.ID.Guid] = new[] { new EstateRole(101, "owner"), new EstateRole(102, "manager") };

            using HttpResponseMessage response = await auth.PostLogin("Estate Manager", AuthFixture.Password);
            using JsonDocument body = await Json(response);
            JsonElement details = body.RootElement.GetProperty("details");

            Assert.That(TokenScopesOf(details), Is.EquivalentTo(Scopes.Observer.Where(s => s != Scopes.AuthLogin)),
                "an estate role adds nothing to what the account was granted");
            Assert.That(details.GetProperty("estateRoles").GetArrayLength(), Is.EqualTo(2));

            UserProfileData onlyOwner = auth.Accounts.Add("Only", "Owner", AuthFixture.Password, 0);
            auth.Accounts.EstateRoles[onlyOwner.ID.Guid] = new[] { new EstateRole(103, "owner") };
            using HttpResponseMessage refused = await auth.PostLogin("Only Owner", AuthFixture.Password);
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "an estate role is no way in");
        }

        [Test]
        public void TheBuiltInTemplatesAreWhatTheDecisionSays()
        {
            RoleTemplate administrator = Scopes.BuiltInTemplates.Single(t => t.Name == "administrator");
            RoleTemplate observer = Scopes.BuiltInTemplates.Single(t => t.Name == "observer");

            Assert.That(Scopes.BuiltInTemplates, Has.Count.EqualTo(2));
            Assert.That(administrator.BuiltIn && observer.BuiltIn, Is.True);
            Assert.That(administrator.Scopes, Is.EquivalentTo(Scopes.AccountGrantable),
                "administrator applied equals what an account may hold");
            Assert.That(administrator.Scopes, Does.Contain(Scopes.AuthLogin).And.Contain(Scopes.AccessRead).And.Contain(Scopes.AccessWrite));
            Assert.That(observer.Scopes, Is.EquivalentTo(new[] { Scopes.AuthLogin, Scopes.RegionsRead, Scopes.UsersRead, Scopes.AccessRead, Scopes.DiagnosticsRead, Scopes.JobsRead, Scopes.ContentRead, Scopes.EstatesRead, Scopes.SignUpRead }));
            Assert.That(Scopes.Grantable, Does.Not.Contain(Scopes.AuthLogin), "no service token can be given auth:login");
            Assert.That(Scopes.AccountGrantable, Is.EquivalentTo(Scopes.Grantable.Concat(new[] { Scopes.AuthLogin })));
            Assert.That(Scopes.Grantable, Does.Not.Contain(Scopes.RegionSelf), "never from a login or a service token");
            Assert.That(Scopes.AccountGrantable, Does.Not.Contain(Scopes.RegionSelf));
            Assert.That(administrator.Scopes, Does.Not.Contain(Scopes.RegionSelf));
        }

        [TestCase("ab", true)]
        [TestCase("website-owner", true)]
        [TestCase("a", false)]
        [TestCase("Upper", false)]
        [TestCase("with space", false)]
        [TestCase("under_score", false)]
        [TestCase("administrator", false)]
        [TestCase("observer", false)]
        [TestCase("this-name-is-much-too-long-for-a-template", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void ACustomTemplateNameIsLowerCaseLettersDigitsAndDashesAndNotABuiltIns(string name, bool valid)
        {
            Assert.That(AdminScopes.IsValidCustomTemplateName(name), Is.EqualTo(valid));
        }

        private static System.IO.DirectoryInfo RepositoryRoot()
        {
            System.IO.DirectoryInfo directory = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !System.IO.File.Exists(System.IO.Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            return directory;
        }

        [Test]
        public void NoGodLevelIsInTheAdminApi()
        {
            // Brief 44, "No god level in the API": nothing under src/Halcyon.AdminApi reads or names a god level except a comment that says it is gone.
            List<string> found = new List<string>();
            string root = System.IO.Path.Combine(RepositoryRoot().FullName, "src", "Halcyon.AdminApi");
            foreach (string file in System.IO.Directory.EnumerateFiles(root, "*.cs", System.IO.SearchOption.AllDirectories))
            {
                if (file.Contains(System.IO.Path.DirectorySeparatorChar + "obj" + System.IO.Path.DirectorySeparatorChar))
                    continue;
                foreach ((string line, int number) in System.IO.File.ReadAllLines(file).Select((l, i) => (l, i + 1)))
                {
                    string code = line.TrimStart();
                    bool comment = code.StartsWith("//", StringComparison.Ordinal) || code.StartsWith("*", StringComparison.Ordinal) || code.StartsWith("/*", StringComparison.Ordinal);
                    // The removed setting is the one thing code may still name: it is read only to warn that it is gone.
                    string scrubbed = line.Replace("RemovedAdminMinGodLevel", String.Empty).Replace("admin_min_god_level", String.Empty);
                    if (!comment && (scrubbed.Contains("godlevel", StringComparison.OrdinalIgnoreCase) || scrubbed.Contains("god_level", StringComparison.OrdinalIgnoreCase)))
                        found.Add(System.IO.Path.GetFileName(file) + ":" + number);
                }
            }

            Assert.That(found, Is.Empty, "code in the admin API mentions god level");
        }

        [Test]
        public void TheDocsTemplateTableIsTheCodesBuiltInTemplates()
        {
            string docs = System.IO.File.ReadAllText(System.IO.Path.Combine(RepositoryRoot().FullName, "docs", "admin-api.md"));

            // The rows under "What a login gets": the template's name, then the scopes in backticks in the second column, in order.
            string section = docs.Substring(docs.IndexOf("### What a login gets", StringComparison.Ordinal));
            section = section.Substring(0, section.IndexOf("\n###", 5, StringComparison.Ordinal));
            List<(string Name, string[] Scopes)> rows = section.Split('\n')
                .Where(l => l.StartsWith("| `", StringComparison.Ordinal))
                .Select(l => (
                    System.Text.RegularExpressions.Regex.Match(l, "^\\| `([a-z0-9-]+)`").Groups[1].Value,
                    System.Text.RegularExpressions.Regex.Matches(l.Substring(l.IndexOf('|', 2)), "`([a-z:]+)`").Select(m => m.Groups[1].Value).ToArray()))
                .ToList();

            Assert.That(rows.Select(r => r.Name), Is.EqualTo(Scopes.BuiltInTemplates.Select(t => t.Name)));
            foreach ((string name, string[] scopes) in rows)
                Assert.That(scopes, Is.EqualTo(Scopes.BuiltInTemplates.Single(t => t.Name == name).Scopes), "docs/admin-api.md \"What a login gets\" and the built-in template " + name + " must say the same");
        }

        [Test]
        public async Task Login_EveryFailureGivesTheSameAnswerAfterTheSameDelay()
        {
            using AuthFixture auth = new AuthFixture();
            auth.Accounts.Add("Plain", "Resident", AuthFixture.Password, 0);
            auth.Accounts.Add("Powerful", "God", AuthFixture.Password, 250);
            UserProfileData almost = auth.Accounts.Add("Almost", "There", AuthFixture.Password, 0);
            auth.Accounts.Grant(almost, Scopes.AccountGrantable.Where(sc => sc != Scopes.AuthLogin));
            UserProfileData blocked = auth.Accounts.Add("Blocked", "Admin", AuthFixture.Password, 250);
            auth.Accounts.Grant(blocked, Scopes.AccountGrantable);
            auth.Accounts.Block(blocked);

            (string Name, string Password, string Why)[] failures =
            {
                ("Nobody Here", AuthFixture.Password, "unknown name"),
                ("Grid Owner", "wrong password", "wrong password"),
                ("Grid Owner", "$1$zz", "a malformed secret"),
                ("Plain Resident", AuthFixture.Password, "no grant at all"),
                ("Powerful God", AuthFixture.Password, "god level 250 and no grant"),
                ("Almost There", AuthFixture.Password, "every scope but auth:login"),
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

        [Test]
        public async Task Login_AnAddressAtItsShareOfTheGateIsBusyAndTheGateKeepsNoCountOfItAfterwards()
        {
            // The per-address share (owner decision 2026-11-18): the same address as the throttle, so behind a trusted proxy the client, not the proxy.
            using AuthFixture auth = new AuthFixture(limits: AuthFixture.NoSlowing(100, 1000));
            auth.Login.FailureFloor = TimeSpan.Zero;
            auth.Login.TrustedProxies = TrustedProxies.Parse("127.0.0.1");
            LoginGate gate = new LoginGate(8, 1);
            auth.Login.Gate = gate;
            IPAddress client = IPAddress.Parse("203.0.113.7");

            using (gate.TryEnter(client, out _))
            {
                AdminLogin.Outcome over = await auth.Login.LoginAsync("Grid Owner", AuthFixture.Password, client, auth.Store);
                Assert.That(over.Busy, Is.True, "the same answer as a full gate");
                Assert.That(over.ByAddress, Is.True, "and told apart in the log and in the outcome");
                Assert.That(over.Throttled, Is.False);

                Assert.That(await LoginFrom(auth, "Grid Owner", AuthFixture.Password, "203.0.113.7"), Is.EqualTo(HttpStatusCode.ServiceUnavailable), "the client behind the proxy is over its share");
                Assert.That(await LoginFrom(auth, "Grid Owner", AuthFixture.Password, "203.0.113.8"), Is.EqualTo(HttpStatusCode.OK), "another client behind the same proxy is let in");
                Assert.That(await LoginFrom(auth, "Grid Owner", AuthFixture.Password, "198.51.100.1, 203.0.113.7"), Is.EqualTo(HttpStatusCode.ServiceUnavailable), "a client cannot pick its address through a proxy that appends");
                Assert.That(gate.InUse, Is.EqualTo(1), "only the held slot");
            }

            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/v1/auth/login") { Content = System.Net.Http.Json.JsonContent.Create(new { name = "Grid Owner", password = AuthFixture.Password }) };
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", "203.0.113.7");
            using (gate.TryEnter(client, out _))
            {
                using HttpResponseMessage busy = await auth.Http.SendAsync(request);
                Assert.That(busy.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
                Assert.That(busy.Headers.RetryAfter?.Delta, Is.EqualTo(TimeSpan.FromSeconds(1)), "the Retry-After the full gate gives");
                (string error, string _) = await ApiServerFixture.ReadError(busy);
                Assert.That(error, Is.EqualTo(ApiError.Unavailable));
            }

            // Every path gave its slot back: success, a wrong password, a throttled attempt.
            Assert.That(await LoginFrom(auth, "Grid Owner", AuthFixture.Password, "203.0.113.7"), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await LoginFrom(auth, "Grid Owner", "wrong", "203.0.113.7"), Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(gate.InUse, Is.EqualTo(0));
            Assert.That(gate.AddressesHolding, Is.EqualTo(0));
        }

        [Test]
        public async Task Login_AHeaderFromAPeerThatIsNoProxyDoesNotChooseTheAddressTheGateCounts()
        {
            using AuthFixture auth = new AuthFixture(limits: AuthFixture.NoSlowing(100, 1000));
            auth.Login.FailureFloor = TimeSpan.Zero;
            LoginGate gate = new LoginGate(8, 1);
            auth.Login.Gate = gate;

            using (gate.TryEnter(IPAddress.Parse("203.0.113.7"), out _))
            {
                Assert.That(await LoginFrom(auth, "Grid Owner", AuthFixture.Password, "203.0.113.7"), Is.EqualTo(HttpStatusCode.OK),
                    "no proxy is trusted, so the header names nobody and the connection's own address is not the one held");
            }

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

        private static async Task<HttpStatusCode> LoginFrom(AuthFixture auth, string name, string password, params string[] forwardedFor)
        {
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/v1/auth/login") { Content = System.Net.Http.Json.JsonContent.Create(new { name, password }) };
            if (forwardedFor.Length > 0)
                request.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor);
            using HttpResponseMessage response = await auth.Http.SendAsync(request);
            return response.StatusCode;
        }

        [Test]
        public async Task Login_BehindATrustedProxyTheThrottleCountsTheClientNotTheProxy()
        {
            using AuthFixture auth = new AuthFixture(limits: AuthFixture.NoSlowing(100, 2));
            auth.Login.TrustedProxies = TrustedProxies.Parse("127.0.0.1");

            Assert.That(await LoginFrom(auth, "A One", "x", "203.0.113.7"), Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await LoginFrom(auth, "B Two", "x", "203.0.113.7"), Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await LoginFrom(auth, "Grid Owner", AuthFixture.Password, "203.0.113.7"), Is.EqualTo(HttpStatusCode.TooManyRequests), "that client has used its two failures");
            Assert.That(await LoginFrom(auth, "Grid Owner", AuthFixture.Password, "203.0.113.8"), Is.EqualTo(HttpStatusCode.OK), "another client behind the same proxy is untouched");
        }

        [Test]
        public async Task Login_AClientCannotPickItsAddressThroughAProxyThatAppends()
        {
            using AuthFixture auth = new AuthFixture(limits: AuthFixture.NoSlowing(100, 2));
            auth.Login.TrustedProxies = TrustedProxies.Parse("127.0.0.1");

            // The client writes a fresh address each time; the proxy appends the real one (203.0.113.7), which is the rightmost and counts.
            Assert.That(await LoginFrom(auth, "A One", "x", "198.51.100.1, 203.0.113.7"), Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await LoginFrom(auth, "B Two", "x", "198.51.100.2, 203.0.113.7"), Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await LoginFrom(auth, "Grid Owner", AuthFixture.Password, "198.51.100.3, 203.0.113.7"), Is.EqualTo(HttpStatusCode.TooManyRequests));
        }

        [Test]
        public async Task Login_AHeaderFromAPeerThatIsNotAProxyIsIgnored()
        {
            foreach (string proxies in new[] { "192.0.2.1", "" })
            {
                using AuthFixture auth = new AuthFixture(limits: AuthFixture.NoSlowing(100, 2));
                auth.Login.TrustedProxies = TrustedProxies.Parse(proxies);

                Assert.That(await LoginFrom(auth, "A One", "x", "203.0.113.7"), Is.EqualTo(HttpStatusCode.Unauthorized));
                Assert.That(await LoginFrom(auth, "B Two", "x", "203.0.113.8"), Is.EqualTo(HttpStatusCode.Unauthorized));
                Assert.That(await LoginFrom(auth, "Grid Owner", AuthFixture.Password, "203.0.113.9"), Is.EqualTo(HttpStatusCode.TooManyRequests),
                    "the connection's own address counts, whatever the header says (trusted_proxies [" + proxies + "])");
            }
        }

        [Test]
        public async Task Login_ATrustedProxyThatSendsNoUsableHeaderIsOneUnknownAddress()
        {
            using AuthFixture auth = new AuthFixture(limits: AuthFixture.NoSlowing(100, 2));
            auth.Login.TrustedProxies = TrustedProxies.Parse("127.0.0.1");

            Assert.That(await LoginFrom(auth, "A One", "x"), Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await LoginFrom(auth, "B Two", "x", "unknown"), Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await LoginFrom(auth, "Grid Owner", AuthFixture.Password, "not an address"), Is.EqualTo(HttpStatusCode.TooManyRequests), "all of them count together, as one address");
            Assert.That(await LoginFrom(auth, "Grid Owner", AuthFixture.Password, "203.0.113.8"), Is.EqualTo(HttpStatusCode.OK), "a call that does name its client is not in that bucket");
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
            string leaked = await CreateService(auth, admin, ServiceToken("leaks", Scopes.DiagnosticsRead));

            foreach (string path in new[] { "/v1/tokens/" + leaked, "/v1/auth/whoami/" + leaked, "/v1/x/" + leaked + "/y" })
            {
                string another = await CreateService(auth, admin, ServiceToken("again " + path.Length, Scopes.DiagnosticsRead));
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
            string victim = await CreateService(auth, admin, ServiceToken("victim", Scopes.DiagnosticsRead));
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

            using HttpResponseMessage created = await auth.Send(HttpMethod.Post, "/v1/tokens", admin, ServiceToken("grid manager", Scopes.ProcessControl));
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
            Assert.That(who.RootElement.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()), Is.EqualTo(new[] { Scopes.ProcessControl }));
        }

        [Test]
        public async Task Tokens_AServiceTokenWithoutTokensAdminCannotCreateListOrRevoke()
        {
            using AuthFixture auth = new AuthFixture();
            string admin = await auth.TokenFor("Grid Owner");
            string service = await CreateService(auth, admin, ServiceToken("grid manager", Scopes.ProcessControl, Scopes.DiagnosticsRead));

            HttpResponseMessage[] answers =
            {
                await auth.Send(HttpMethod.Post, "/v1/tokens", service, ServiceToken("again", Scopes.ProcessControl)),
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
            string delegated = await CreateService(auth, admin, ServiceToken("token desk", Scopes.TokensAdmin, Scopes.DiagnosticsRead));

            using HttpResponseMessage escalate = await auth.Send(HttpMethod.Post, "/v1/tokens", delegated, ServiceToken("more", Scopes.ProcessControl));
            Assert.That(escalate.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            (string error, string _) = await ApiServerFixture.ReadError(escalate);
            Assert.That(error, Is.EqualTo("scope_not_held"));

            using HttpResponseMessage mixed = await auth.Send(HttpMethod.Post, "/v1/tokens", delegated, ServiceToken("mixed", Scopes.DiagnosticsRead, Scopes.UsersWrite));
            Assert.That(mixed.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "one scope too many refuses the lot");

            Assert.That(await CreateService(auth, delegated, ServiceToken("less", Scopes.DiagnosticsRead)), Is.Not.Null, "a subset of its own is fine");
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
                ServiceToken("", Scopes.DiagnosticsRead),
                new { label = "past", scopes = new[] { Scopes.DiagnosticsRead }, expiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) },
                new { label = "too soon", scopes = new[] { Scopes.DiagnosticsRead }, expiresAt = DateTimeOffset.UtcNow.AddSeconds(10) },
                new { label = "too far", scopes = new[] { Scopes.DiagnosticsRead }, expiresAt = DateTimeOffset.UtcNow.AddYears(11) },
            };

            foreach (object body in bad)
            {
                using HttpResponseMessage response = await auth.Send(HttpMethod.Post, "/v1/tokens", admin, body);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), JsonSerializer.Serialize(body));
            }

            DateTimeOffset expiry = DateTimeOffset.UtcNow.AddDays(30);
            using HttpResponseMessage capped = await auth.Send(HttpMethod.Post, "/v1/tokens", admin,
                new { label = "a month", scopes = new[] { Scopes.DiagnosticsRead }, expiresAt = expiry });
            Assert.That(capped.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            using JsonDocument json = await Json(capped);
            Assert.That(json.RootElement.GetProperty("details").GetProperty("expiresAt").GetDateTimeOffset(), Is.EqualTo(expiry).Within(TimeSpan.FromSeconds(5)));
        }

        [Test]
        public async Task Tokens_TheListShowsLabelsScopesAndLastUseButNeverAToken()
        {
            using AuthFixture auth = new AuthFixture();
            string admin = await auth.TokenFor("Grid Owner");
            string service = await CreateService(auth, admin, ServiceToken("grid manager", Scopes.ProcessControl));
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
            using HttpResponseMessage created = await auth.Send(HttpMethod.Post, "/v1/tokens", admin, ServiceToken("grid manager", Scopes.ProcessControl));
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
            UserProfileData second = auth.Accounts.Add("Second", "Admin", AuthFixture.Password, 0);
            auth.Accounts.Grant(second, Scopes.AccountGrantable);
            string admin = await auth.TokenFor("Grid Owner");
            string other = await auth.TokenFor("Second Admin");
            string service = await CreateService(auth, other, ServiceToken("made by the second", Scopes.DiagnosticsRead));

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

            using HttpResponseMessage raced = await auth.Send(HttpMethod.Post, "/v1/tokens", admin, ServiceToken("raced", Scopes.DiagnosticsRead));

            Assert.That(raced.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await raced.Content.ReadAsStringAsync(), Does.Not.Contain(auth.Store.LastCreated.Token));
            Assert.That(await auth.Store.FindAsync(auth.Store.LastCreated.Principal.TokenId), Is.Null, "the token made in the race was revoked");
        }

        // ---- the permission-change hook (item 4) ----

        [Test]
        public async Task RemovingAScopeRevokesEveryTokenAndTheNextLoginSeesTheNewSet()
        {
            using AuthFixture auth = new AuthFixture();
            UserProfileData person = auth.Accounts.Add("Soon", "Admin", AuthFixture.Password, 0);
            auth.Accounts.Grant(person, Scopes.AccountGrantable);
            string login = await auth.TokenFor("Soon Admin");
            string service = await CreateService(auth, login, ServiceToken("made before", Scopes.DiagnosticsRead));

            IPrincipalInvalidator before = PrincipalInvalidation.Current;
            PrincipalInvalidation.Current = new TokenStorePrincipalInvalidator(auth.Store);
            try
            {
                using LogCapture log = new LogCapture();
                auth.Accounts.Remove(person, Scopes.DiagnosticsRead);   // stored first, then the hook, as the removal does
                PrincipalInvalidation.User(person.ID, "scope removed");
                Assert.That(log.Lines, Has.Some.Contains("Revoked the tokens of " + person.ID));
            }
            finally
            {
                PrincipalInvalidation.Current = before;
            }

            Assert.That((await auth.Send(HttpMethod.Get, "/v1/auth/whoami", login)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await auth.Send(HttpMethod.Get, "/v1/auth/whoami", service)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "the service token it made goes too");

            await Task.Delay(5);
            using HttpResponseMessage again = await auth.PostLogin("Soon Admin", AuthFixture.Password);
            using JsonDocument body = await Json(again);
            Assert.That(TokenScopesOf(body.RootElement.GetProperty("details")),
                Is.EquivalentTo(Scopes.AccountGrantable.Where(s => s != Scopes.AuthLogin && s != Scopes.DiagnosticsRead)));
        }

        [Test]
        public async Task AGrantRevokesNothingAndTheOldTokenKeepsWhatItWasIssuedWith()
        {
            // ADR 0036 point 5: a grant is not a permission removed. The account logs in again to use the new scope; a website's token does not break.
            using AuthFixture auth = new AuthFixture();
            UserProfileData person = auth.Accounts.Add("Gains", "Scope", AuthFixture.Password, 0);
            auth.Accounts.Grant(person, Scopes.AuthLogin, Scopes.RegionsRead);
            string login = await auth.TokenFor("Gains Scope");

            auth.Accounts.Grant(person, Scopes.UsersRead);   // nothing calls the hook: only a removal does

            using HttpResponseMessage old = await auth.Send(HttpMethod.Get, "/v1/auth/whoami", login);
            using JsonDocument who = await Json(old);
            Assert.That(old.StatusCode, Is.EqualTo(HttpStatusCode.OK), "the old token still works");
            Assert.That(TokenScopesOf(who.RootElement), Is.EqualTo(new[] { Scopes.RegionsRead }), "without the new scope");
            using HttpResponseMessage fresh = await auth.PostLogin("Gains Scope", AuthFixture.Password);
            using JsonDocument body = await Json(fresh);
            Assert.That(TokenScopesOf(body.RootElement.GetProperty("details")), Is.EquivalentTo(new[] { Scopes.RegionsRead, Scopes.UsersRead }), "a new login has it");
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
                string service = await CreateService(auth, admin, ServiceToken("grid manager", Scopes.ProcessControl));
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
