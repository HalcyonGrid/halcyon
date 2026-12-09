using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Grid;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The <c>grid</c> routes and the log-off route of handoff brief 43 stage 2 through HTTP: each setting is read and written through delegates that stand for the shared data (the user server's login
    /// service, the grid server's registration row), one scope per route, a value that is not acceptable is <c>400</c> and a database that cannot take it is <c>503</c>, and nothing of a value or a message is audited.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class GridRouteTests
    {
        private sealed class Fixture : IDisposable
        {
            public readonly AuthFixture Auth;
            public int Level;
            public string Text = "Welcome";
            public IReadOnlyList<string> Regions = new[] { "Plaza/1/2/3" };
            public IReadOnlyList<string> Logins = new[] { "Start/4/5/6" };
            public bool Registration = true;
            public IReadOnlyList<string> SignUp = Array.Empty<string>();
            public string Terms;
            public IReadOnlyList<string> TermsRequire = Array.Empty<string>();
            public Exception StoreFails;
            public readonly List<(Guid User, string Message)> LoggedOff = new List<(Guid, string)>();
            public LogoffResult LogoffAnswer = LogoffResult.Done;

            public Fixture(bool gridServer)
            {
                AdminApiRouteGroup group = gridServer
                    ? GridRoutes.GridServerGroup("gridserver-9", () => Registration, enabled => { if (StoreFails != null) throw StoreFails; Registration = enabled; })
                    : GridRoutes.UserServerGroup("userserver-9",
                        new LoginSettingsControl
                        {
                            Read = () => new LoginSettingsModel(Level, Text),
                            Update = (level, text) =>
                            {
                                if (StoreFails != null)
                                    throw StoreFails;
                                if (level < 0 || (text != null && text.Length > 2048))
                                    throw new ArgumentException("no");
                                if (level != null)
                                    Level = level.Value;
                                if (text != null)
                                    Text = text;
                            },
                        },
                        new LocationListControl { Read = () => Regions, Set = list => Set(list, v => Regions = v) },
                        new LocationListControl { Read = () => Logins, Set = list => Set(list, v => Logins = v) },
                        new SignUpControl
                        {
                            Read = () => SignUp,
                            Set = modes =>
                            {
                                if (StoreFails != null)
                                    throw StoreFails;
                                SignUp = Halcyon.Framework.Communications.Services.SignUpModes.Normalise(modes);
                            },
                        },
                        new TermsControl
                        {
                            Read = () => new TermsModel(Terms, TermsRequire),
                            Set = version =>
                            {
                                if (StoreFails != null)
                                    throw StoreFails;
                                string problem = Halcyon.Framework.Communications.Services.TermsRules.VersionProblem(version);
                                if (problem != null)
                                    throw new ArgumentException(problem);
                                Terms = version;
                            },
                        });
                AdminApiRouteGroup logoff = new AdminApiRouteGroup("users", g => LogoffRoutes.Map(g, (user, message) =>
                {
                    lock (LoggedOff) LoggedOff.Add((user, message));
                    return LogoffAnswer;
                }));
                Auth = new AuthFixture(null, moreGroups: gridServer ? new[] { group } : new[] { group, logoff });
            }

            private void Set(IReadOnlyList<string> list, Action<IReadOnlyList<string>> store)
            {
                if (StoreFails != null)
                    throw StoreFails;
                if (list.Any(l => l.Contains('\n')))
                    throw new ArgumentException("no");
                store(list);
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
                Auth.Dispose();
            }
        }

        [Test]
        public async Task TheLoginSettingsAreReadWithDiagnosticsAndWrittenWithGridWriteAndNeitherScopeDoesTheOthers()
        {
            using Fixture f = new Fixture(gridServer: false);
            string reader = await f.Token("diagnostics:read");
            string writer = await f.Token("grid:write");

            (HttpStatusCode read, JsonElement body) = await f.Call(HttpMethod.Get, "/v1/grid/login", reader);
            Assert.That((read, body.GetProperty("minLevel").GetInt32(), body.GetProperty("text").GetString()), Is.EqualTo((HttpStatusCode.OK, 0, "Welcome")));
            Assert.That((await f.Call(HttpMethod.Get, "/v1/grid/login", writer)).Status, Is.EqualTo(HttpStatusCode.Forbidden), "grid:write does not read");
            Assert.That((await f.Call(HttpMethod.Put, "/v1/grid/login", reader, new { minLevel = 100 })).Status, Is.EqualTo(HttpStatusCode.Forbidden), "diagnostics:read does not write");
            Assert.That(f.Level, Is.EqualTo(0), "a refused write changed nothing");

            (HttpStatusCode put, JsonElement after) = await f.Call(HttpMethod.Put, "/v1/grid/login", writer, new { minLevel = 100, text = "Back soon" });
            Assert.That((put, after.GetProperty("minLevel").GetInt32(), after.GetProperty("text").GetString()), Is.EqualTo((HttpStatusCode.OK, 100, "Back soon")));
            Assert.That((await f.Call(HttpMethod.Put, "/v1/grid/login", writer, new { text = "Only the text" })).Body.GetProperty("minLevel").GetInt32(), Is.EqualTo(100), "the level that was not given is not touched");
        }

        [TestCase("{}")]
        [TestCase("{\"minLevel\":-1}")]
        public async Task ABadLoginBodyIsRefusedAndNothingIsStored(string raw)
        {
            using Fixture f = new Fixture(gridServer: false);
            string writer = await f.Token("grid:write");
            using HttpRequestMessage request = AuthFixture.With(HttpMethod.Put, "/v1/grid/login", writer, null);
            request.Content = new StringContent(raw, System.Text.Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await f.Auth.Http.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((f.Level, f.Text), Is.EqualTo((0, "Welcome")));
        }

        [Test]
        public async Task ALoginMessageThatTheStoreRefusesIs400AndOneItCannotStoreIs503WithNothingChanged()
        {
            using Fixture f = new Fixture(gridServer: false);
            string writer = await f.Token("grid:write");

            Assert.That((await f.Call(HttpMethod.Put, "/v1/grid/login", writer, new { text = new string('m', 2049) })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            f.StoreFails = new InvalidOperationException("database is down: secret-connection-detail");
            (HttpStatusCode down, JsonElement body) = await f.Call(HttpMethod.Put, "/v1/grid/login", writer, new { minLevel = 100 });

            Assert.That(down, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("unavailable"));
            Assert.That(body.GetProperty("message").GetString(), Does.Not.Contain("secret-connection-detail"), "an exception's text is never an answer");
            Assert.That(f.Level, Is.EqualTo(0));
        }

        [TestCase("default-regions")]
        [TestCase("default-logins")]
        public async Task ALocationListIsReadAndReplacedWholeAndABadLocationIs400(string list)
        {
            using Fixture f = new Fixture(gridServer: false);
            string reader = await f.Token("diagnostics:read");
            string writer = await f.Token("grid:write");
            string path = "/v1/grid/" + list;

            Assert.That((await f.Call(HttpMethod.Get, path, reader)).Body.GetProperty("locations").GetArrayLength(), Is.EqualTo(1));
            (HttpStatusCode put, JsonElement body) = await f.Call(HttpMethod.Put, path, writer, new { locations = new[] { "A/1/2/3", "B/4/5/6" } });
            Assert.That((put, body.GetProperty("locations").EnumerateArray().Select(e => e.GetString())), Is.EqualTo((HttpStatusCode.OK, new[] { "A/1/2/3", "B/4/5/6" })));
            Assert.That((await f.Call(HttpMethod.Put, path, writer, new { locations = Array.Empty<string>() })).Body.GetProperty("locations").GetArrayLength(), Is.EqualTo(0), "an empty list is allowed");
            Assert.That((await f.Call(HttpMethod.Put, path, writer, new { locations = new[] { "bad\nline/1/2/3" } })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.Call(HttpMethod.Put, path, writer, new { })).Status, Is.EqualTo(HttpStatusCode.BadRequest), "no list is not an empty list");
            Assert.That((await f.Call(HttpMethod.Put, path, reader, new { locations = new[] { "A/1/2/3" } })).Status, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        [Test]
        public async Task RegistrationIsReadAndSwitchedThroughTheGridServerAndOnlyWithItsScopes()
        {
            using Fixture f = new Fixture(gridServer: true);
            string reader = await f.Token("diagnostics:read");
            string writer = await f.Token("grid:write");

            Assert.That((await f.Call(HttpMethod.Get, "/v1/grid/registration", reader)).Body.GetProperty("enabled").GetBoolean(), Is.True);
            Assert.That((await f.Call(HttpMethod.Put, "/v1/grid/registration", reader, new { enabled = false })).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(f.Registration, Is.True, "a refused switch did nothing");
            Assert.That((await f.Call(HttpMethod.Put, "/v1/grid/registration", writer, new { enabled = false })).Body.GetProperty("enabled").GetBoolean(), Is.False);
            Assert.That((await f.Call(HttpMethod.Put, "/v1/grid/registration", writer, new { enabled = false })).Status, Is.EqualTo(HttpStatusCode.OK), "idempotent");
            Assert.That((await f.Call(HttpMethod.Get, "/v1/grid/registration", reader)).Body.GetProperty("enabled").GetBoolean(), Is.False);

            f.StoreFails = new InvalidOperationException("down");
            Assert.That((await f.Call(HttpMethod.Put, "/v1/grid/registration", writer, new { enabled = true })).Status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(f.Registration, Is.False, "a switch that could not be stored changed nothing");
        }

        [Test]
        public async Task LoggingAnAccountOffNeedsSessionsWriteAndTakesTheAccountByIdAndAnAlertTextMessage()
        {
            using Fixture f = new Fixture(gridServer: false);
            string logger = await f.Token("sessions:write");
            string other = await f.Token("grid:write", "users:write", "diagnostics:read");
            Guid user = Guid.NewGuid();

            Assert.That((await f.Call(HttpMethod.Post, "/v1/users/" + user + "/logoff", other, new { message = "x" })).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(f.LoggedOff, Is.Empty, "a refused request logged nobody off");

            (HttpStatusCode done, JsonElement body) = await f.Call(HttpMethod.Post, "/v1/users/" + user + "/logoff", logger, new { message = "Maintenance" });
            Assert.That((done, body.GetProperty("loggedOff").GetBoolean()), Is.EqualTo((HttpStatusCode.OK, true)));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/users/" + user + "/logoff", logger)).Status, Is.EqualTo(HttpStatusCode.OK), "the message is optional");
            Assert.That(f.LoggedOff, Is.EqualTo(new[] { (user, "Maintenance"), (user, LogoffRoutes.DefaultMessage) }));

            Assert.That((await f.Call(HttpMethod.Post, "/v1/users/not-a-uuid/logoff", logger)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/users/" + Guid.Empty + "/logoff", logger)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/users/" + user + "/logoff", logger, new { message = "two\nlines" })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            f.LogoffAnswer = LogoffResult.UserNotFound;
            Assert.That((await f.Call(HttpMethod.Post, "/v1/users/" + user + "/logoff", logger)).Body.GetProperty("error").GetString(), Is.EqualTo("user_not_found"));
            f.LogoffAnswer = LogoffResult.NoAgentRecord;
            Assert.That((await f.Call(HttpMethod.Post, "/v1/users/" + user + "/logoff", logger)).Body.GetProperty("error").GetString(), Is.EqualTo("agent_not_found"));
        }

        // ---- sign-up modes (ADR 0051 decision 14, brief 123 item C1 stage 1) ----

        [Test]
        public async Task TheSignUpModesAreReadWithDiagnosticsAndWrittenWithGridWriteAndNeitherScopeDoesTheOthers()
        {
            using Fixture f = new Fixture(gridServer: false);
            string reader = await f.Token("diagnostics:read");
            string writer = await f.Token("grid:write");

            (HttpStatusCode read, JsonElement body) = await f.Call(HttpMethod.Get, "/v1/grid/sign-up", reader);
            Assert.That((read, body.GetProperty("modes").GetArrayLength()), Is.EqualTo((HttpStatusCode.OK, 0)), "every switch is off");
            Assert.That((await f.Call(HttpMethod.Get, "/v1/grid/sign-up", writer)).Status, Is.EqualTo(HttpStatusCode.Forbidden), "grid:write does not read");
            Assert.That((await f.Call(HttpMethod.Put, "/v1/grid/sign-up", reader, new { modes = new[] { "invite" } })).Status, Is.EqualTo(HttpStatusCode.Forbidden), "diagnostics:read does not write");
            Assert.That(f.SignUp, Is.Empty, "a refused write changed nothing");

            (HttpStatusCode put, JsonElement after) = await f.Call(HttpMethod.Put, "/v1/grid/sign-up", writer, new { modes = new[] { "approval", "invite" } });
            Assert.That((put, after.GetProperty("modes").EnumerateArray().Select(e => e.GetString())), Is.EqualTo((HttpStatusCode.OK, new[] { "invite", "approval" })));
            Assert.That((await f.Call(HttpMethod.Put, "/v1/grid/sign-up", writer, new { modes = new[] { "invite", "approval" } })).Status, Is.EqualTo(HttpStatusCode.OK), "idempotent");
            Assert.That((await f.Call(HttpMethod.Get, "/v1/grid/sign-up", reader)).Body.GetProperty("modes").GetArrayLength(), Is.EqualTo(2));
        }

        [Test]
        public async Task AnEmptyListTurnsSignUpOffAndNoListAtAllIsNotAnEmptyOne()
        {
            using Fixture f = new Fixture(gridServer: false);
            string writer = await f.Token("grid:write");
            await f.Call(HttpMethod.Put, "/v1/grid/sign-up", writer, new { modes = new[] { "open" } });

            Assert.That((await f.Call(HttpMethod.Put, "/v1/grid/sign-up", writer, new { })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(f.SignUp, Is.EqualTo(new[] { "open" }), "no list changed nothing");
            Assert.That((await f.Call(HttpMethod.Put, "/v1/grid/sign-up", writer, new { modes = Array.Empty<string>() })).Body.GetProperty("modes").GetArrayLength(), Is.EqualTo(0));
            Assert.That(f.SignUp, Is.Empty);
        }

        [TestCase("anyone")]
        [TestCase("invite,anyone")]
        [TestCase("open,approval")]
        [TestCase("")]
        public async Task AnUnknownModeOrOpenWithApprovalIs400AndStoresNothing(string modes)
        {
            using Fixture f = new Fixture(gridServer: false);
            string writer = await f.Token("grid:write");
            await f.Call(HttpMethod.Put, "/v1/grid/sign-up", writer, new { modes = new[] { "invite" } });

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Put, "/v1/grid/sign-up", writer, new { modes = modes.Split(',') });

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body.GetProperty("message").GetString(), Does.Not.Contain("anyone"), "a typed word is not echoed");
            Assert.That(f.SignUp, Is.EqualTo(new[] { "invite" }), "nothing was stored");
        }

        [Test]
        public async Task ASignUpModeThatCannotBeStoredIs503WithNothingChanged()
        {
            using Fixture f = new Fixture(gridServer: false);
            string writer = await f.Token("grid:write");
            f.StoreFails = new InvalidOperationException("database is down: secret-connection-detail");

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Put, "/v1/grid/sign-up", writer, new { modes = new[] { "invite" } });

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(body.GetProperty("message").GetString(), Does.Not.Contain("secret-connection-detail"));
            Assert.That(f.SignUp, Is.Empty);
        }

        [Test]
        public async Task TheAuditLineOfASignUpChangeNamesTheRouteAndTheProcessAndNoModeAndNoToken()
        {
            using Fixture f = new Fixture(gridServer: false);
            string writer = await f.Token("grid:write");

            using Halcyon.AdminApi.Tests.LogCapture log = new Halcyon.AdminApi.Tests.LogCapture();
            await f.Call(HttpMethod.Put, "/v1/grid/sign-up", writer, new { modes = new[] { "approval" } });

            string audit = String.Join("\n", log.Lines.Where(l => l.Contains("grid.sign-up")));
            Assert.That(audit, Does.Contain("grid.sign-up").And.Contain("userserver-9"));
            Assert.That(audit, Does.Not.Contain("approval"));
            Assert.That(audit, Does.Not.Contain(writer));
        }

        // ---- the terms version (ADR 0051 decisions 8.1 and 14, brief 123 item C2) ----

        [Test]
        public async Task TheTermsVersionIsReadWithDiagnosticsAndWrittenWithGridWriteAndNeitherScopeDoesTheOthers()
        {
            using Fixture f = new Fixture(gridServer: false);
            f.TermsRequire = new[] { "signup", "login" };
            string reader = await f.Token("diagnostics:read");
            string writer = await f.Token("grid:write");

            (HttpStatusCode read, JsonElement body) = await f.Call(HttpMethod.Get, "/v1/grid/terms", reader);
            Assert.That(read, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("version").ValueKind, Is.EqualTo(JsonValueKind.Null), "none set");
            Assert.That(body.GetProperty("require").EnumerateArray().Select(e => e.GetString()), Is.EqualTo(new[] { "signup", "login" }), "where the terms are asked, as configured");
            Assert.That((await f.Call(HttpMethod.Get, "/v1/grid/terms", writer)).Status, Is.EqualTo(HttpStatusCode.Forbidden), "grid:write does not read");
            Assert.That((await f.Call(HttpMethod.Put, "/v1/grid/terms", reader, new { version = "2027-01-01" })).Status, Is.EqualTo(HttpStatusCode.Forbidden), "diagnostics:read does not write");
            Assert.That(f.Terms, Is.Null, "a refused write changed nothing");

            (HttpStatusCode put, JsonElement after) = await f.Call(HttpMethod.Put, "/v1/grid/terms", writer, new { version = "2027-01-01" });
            Assert.That((put, after.GetProperty("version").GetString()), Is.EqualTo((HttpStatusCode.OK, "2027-01-01")));
            Assert.That((await f.Call(HttpMethod.Put, "/v1/grid/terms", writer, new { version = "2027-01-01" })).Status, Is.EqualTo(HttpStatusCode.OK), "idempotent");
            Assert.That((await f.Call(HttpMethod.Get, "/v1/grid/terms", reader)).Body.GetProperty("version").GetString(), Is.EqualTo("2027-01-01"));
        }

        [TestCase("")]
        [TestCase("two words")]
        [TestCase("abcdefghijklmnopqrstuvwxyz0123456")]
        [TestCase("a/b")]
        [TestCase("caf\u00e9")]
        public async Task AVersionOutsideTheRuleIs400StoresNothingAndIsNotEchoed(string version)
        {
            using Fixture f = new Fixture(gridServer: false);
            string writer = await f.Token("grid:write");
            await f.Call(HttpMethod.Put, "/v1/grid/terms", writer, new { version = "v1" });

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Put, "/v1/grid/terms", writer, new { version });

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            if (version.Length > 0)
                Assert.That(body.GetProperty("message").GetString(), Does.Not.Contain(version), "what was typed is not echoed");
            Assert.That(f.Terms, Is.EqualTo("v1"), "nothing was stored");
        }

        [Test]
        public async Task NoVersionAtAllIs400AndChangesNothing()
        {
            using Fixture f = new Fixture(gridServer: false);
            string writer = await f.Token("grid:write");
            await f.Call(HttpMethod.Put, "/v1/grid/terms", writer, new { version = "v1" });

            Assert.That((await f.Call(HttpMethod.Put, "/v1/grid/terms", writer, new { })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.Call(HttpMethod.Put, "/v1/grid/terms", writer, new { version = (string)null })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(f.Terms, Is.EqualTo("v1"));
        }

        [Test]
        public async Task ATermsVersionThatCannotBeStoredIs503WithNothingChanged()
        {
            using Fixture f = new Fixture(gridServer: false);
            string writer = await f.Token("grid:write");
            f.StoreFails = new InvalidOperationException("database is down: secret-connection-detail");

            (HttpStatusCode status, JsonElement body) = await f.Call(HttpMethod.Put, "/v1/grid/terms", writer, new { version = "v2" });

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(body.GetProperty("message").GetString(), Does.Not.Contain("secret-connection-detail"));
            Assert.That(f.Terms, Is.Null);
        }

        [Test]
        public async Task TheAuditLineOfATermsChangeNamesTheRouteAndTheProcessAndNoVersionAndNoToken()
        {
            using Fixture f = new Fixture(gridServer: false);
            string writer = await f.Token("grid:write");

            using Halcyon.AdminApi.Tests.LogCapture log = new Halcyon.AdminApi.Tests.LogCapture();
            await f.Call(HttpMethod.Put, "/v1/grid/terms", writer, new { version = "2027-06-30" });

            string audit = String.Join("\n", log.Lines.Where(l => l.Contains("grid.terms")));
            Assert.That(audit, Does.Contain("grid.terms").And.Contain("userserver-9"));
            Assert.That(audit, Does.Not.Contain("2027-06-30"));
            Assert.That(audit, Does.Not.Contain(writer));
        }

        [Test]
        public async Task AGridServerHasNoTermsRoute()
        {
            using Fixture f = new Fixture(gridServer: true);
            string reader = await f.Token("diagnostics:read");

            Assert.That((await f.Call(HttpMethod.Get, "/v1/grid/terms", reader)).Status, Is.EqualTo(HttpStatusCode.NotFound));
        }

        // ---- the scope of every route, derived from the endpoint metadata (a new route cannot be left out) ----

        private static List<(string Method, string Pattern, string Scope)> GridRoutesOf(Fixture f)
        {
            List<(string, string, string)> routes = new List<(string, string, string)>();
            foreach (Microsoft.AspNetCore.Routing.RouteEndpoint endpoint in f.Auth.Api.Server.RouteEndpoints)
            {
                AccessRule rule = endpoint.Metadata.GetMetadata<AccessRule>();
                string pattern = endpoint.RoutePattern.RawText.TrimEnd('/');
                if (rule == null || rule.Anonymous || rule.Scope == null || !(pattern.StartsWith("/v1/grid") || pattern.EndsWith("/logoff")))
                    continue;
                foreach (string method in endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>().HttpMethods)
                    routes.Add((method, pattern, rule.Scope));
            }
            return routes;
        }

        private static string Snapshot(Fixture f)
        {
            return f.Level + "|" + f.Text + "|" + String.Join(",", f.Regions) + "|" + String.Join(",", f.Logins) + "|" + f.Registration + "|" + String.Join(",", f.SignUp) + "|" + f.Terms + "|" + f.LoggedOff.Count;
        }

        [TestCase(false, 11)]
        [TestCase(true, 2)]
        public async Task EveryGridRouteRequiresExactlyItsScopeAndNothingChangesWithAnyOtherAndARegionSelfTokenAndAnObserverAreRefused(bool gridServer, int expected)
        {
            using Fixture f = new Fixture(gridServer);
            List<(string Method, string Pattern, string Scope)> routes = GridRoutesOf(f);
            Assert.That(routes.Count, Is.EqualTo(expected), string.Join(", ", routes.Select(r => r.Method + " " + r.Pattern)) + ": login (2), the two lists (4), sign-up (2), terms (2) and the log-off (1) of the user server; registration (2) of the grid server");
            string before = Snapshot(f);

            Halcyon.AdminApi.Tokens.IssuedToken self = await f.Auth.Store.CreateAsync(new Halcyon.AdminApi.Tokens.NewPrincipal
            {
                Kind = Halcyon.AdminApi.Tokens.PrincipalKind.Region,
                UserId = Guid.NewGuid(),
                UserName = "region",
                Scopes = new[] { Halcyon.Security.AdminScopes.RegionSelf },
                RegionPort = 9000,
                RegionHost = "127.0.0.1",
                Label = "test",
                Origin = "test",
            });
            string observer = await f.Token(Halcyon.Security.AdminScopes.Observer.Where(s => s != Halcyon.Security.AdminScopes.AuthLogin).ToArray());

            foreach ((string method, string pattern, string scope) in routes)
            {
                string path = pattern.Replace("{id}", Guid.NewGuid().ToString());
                HttpMethod http = new HttpMethod(method);
                object body = method == "GET" ? null : new { };
                string where = method + " " + pattern + " (" + scope + ")";

                Assert.That((await f.Call(http, path, null, body)).Status, Is.EqualTo(HttpStatusCode.Unauthorized), where + ", no token");
                string allButOne = await f.Token(Halcyon.Security.AdminScopes.Grantable.Where(s => s != scope).ToArray());
                Assert.That((await f.Call(http, path, allButOne, body)).Status, Is.EqualTo(HttpStatusCode.Forbidden), where + ", every scope but its own");
                Assert.That(Snapshot(f), Is.EqualTo(before), where + ": a refused request changed nothing");
                Assert.That((await f.Call(http, path, self.Token, body)).Status, Is.EqualTo(HttpStatusCode.Forbidden), where + ", a region:self token");
                if (scope != "diagnostics:read")
                    Assert.That((await f.Call(http, path, observer, body)).Status, Is.EqualTo(HttpStatusCode.Forbidden), where + ", an observer");

                string only = await f.Token(scope);
                HttpStatusCode allowed = (await f.Call(http, path, only, body)).Status;
                Assert.That(allowed, Is.Not.EqualTo(HttpStatusCode.Unauthorized), where + ", its own scope alone");
                Assert.That(allowed, Is.Not.EqualTo(HttpStatusCode.Forbidden), where + ", its own scope alone");
                before = Snapshot(f); // the route that was allowed may have changed its own setting
            }
        }
    }
}
