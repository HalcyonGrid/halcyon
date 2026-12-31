using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Halcyon.ServiceHost.Tests.Contract;
using log4net.Core;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// The routes a service may exempt from the token (docs/service-host.md, "Routes that need no token"): what a declaration is allowed to say, how a request
    /// is matched against it, what the host refuses at start-up, and what an exempt route still gets from the host (the fixed 500, the logging rules, the limits).
    /// The behaviour on the wire, near-misses and the connection limiter are in <see cref="ExemptHttpContractTests"/> and <see cref="ExemptConnectionLimiterTests"/>.
    /// </summary>
    [TestFixture]
    public class TokenExemptTests
    {
        private static readonly string[] Get = { "GET" };
        private static readonly string[] GetAndHead = { "GET", "HEAD" };

        // What a declaration may say

        [TestCase("pages/")]
        [TestCase("/pages/{name}")]
        [TestCase("/pages?x")]
        [TestCase("/pages#x")]
        [TestCase("/pa%67es")]
        [TestCase("/pages;x")]
        [TestCase("/pages//x")]
        [TestCase("/pages/../x")]
        [TestCase("/pages/./x")]
        [TestCase("/pa ges")]
        [TestCase("/péges")]
        [TestCase("")]
        public void ADeclaredPathIsPlainLettersDigitsAndDashesOrItIsRefusedAtOnce(string path)
        {
            Assert.Throws<ArgumentException>(() => TokenExemptRoute.Exact(path, TokenExemptionMode.Public, Get));
        }

        [TestCase("/pages")]
        [TestCase("/")]
        [TestCase("")]
        public void APrefixEndsInASlashAndHasASegment(string prefix)
        {
            Assert.Throws<ArgumentException>(() => TokenExemptRoute.Prefix(prefix, TokenExemptionMode.Public, Get));
        }

        [Test]
        public void AnExactPathMayBeTheRootOrEndInASlash()
        {
            Assert.That(TokenExemptRoute.Exact("/", TokenExemptionMode.Public, Get).Path, Is.EqualTo("/"));
            Assert.That(TokenExemptRoute.Exact("/a/b/", TokenExemptionMode.Public, Get).Path, Is.EqualTo("/a/b/"));
        }

        [Test]
        public void APublicRouteTakesGetAndHeadOnlyAndASelfAuthenticatedOneMayAlsoTakePost()
        {
            Assert.Throws<ArgumentException>(() => TokenExemptRoute.Exact("/x", TokenExemptionMode.Public, "POST"), "a public page does not take a body");
            Assert.Throws<ArgumentException>(() => TokenExemptRoute.Exact("/x", TokenExemptionMode.Public, "GET", "POST"));
            foreach (string method in new[] { "PUT", "PATCH", "DELETE", "OPTIONS", "TRACE", "CONNECT", "get", "Get", "*", "" })
                Assert.Throws<ArgumentException>(() => TokenExemptRoute.Exact("/x", TokenExemptionMode.SelfAuthenticated, method), method);
            Assert.Throws<ArgumentException>(() => TokenExemptRoute.Exact("/x", TokenExemptionMode.Public), "no method at all");
            Assert.Throws<ArgumentException>(() => TokenExemptRoute.Exact("/x", TokenExemptionMode.Public, "GET", "GET"));
            Assert.Throws<ArgumentException>(() => TokenExemptRoute.Exact("/x", TokenExemptionMode.Public, (string[])null));
            Assert.Throws<ArgumentOutOfRangeException>(() => TokenExemptRoute.Exact("/x", (TokenExemptionMode)7, Get));

            TokenExemptRoute hook = TokenExemptRoute.Prefix("/offline/", TokenExemptionMode.SelfAuthenticated, "POST");
            Assert.That(hook.Methods, Is.EqualTo(new[] { "POST" }));
        }

        [Test]
        public void ARouteIsDescribedByItsTemplateAndNeverByARequestsPath()
        {
            Assert.That(TokenExemptRoute.Prefix("/pages/", TokenExemptionMode.Public, GetAndHead).Template, Is.EqualTo("GET,HEAD /pages/*"));
            Assert.That(TokenExemptRoute.Exact("/terms", TokenExemptionMode.Public, Get).Template, Is.EqualTo("GET /terms"));
        }

        // How a request is matched: by the endpoint routing chose (the pattern it was mapped with), the method, and a clean decoded path

        [TestCase("GET", "/terms", "/terms", true)]
        [TestCase("HEAD", "/terms", "/terms", true)]
        [TestCase("POST", "/terms", "/terms", false)]
        [TestCase("get", "/terms", "/terms", false)]
        [TestCase("GET", "/Terms", "/terms", true)]
        [TestCase("GET", "/TERMS", "/terms", true)]
        [TestCase("GET", "/terms/", "/terms", true)]
        [TestCase("GET", "/Terms/", "/terms", true)]
        [TestCase("GET", "/terms", "terms", true)]
        [TestCase("GET", "/terms", "/Terms", true)]
        [TestCase("GET", "/terms", "/terms/", true)]
        [TestCase("GET", "//terms", "/terms", false)]
        [TestCase("GET", "/terms//", "/terms", false)]
        [TestCase("GET", "/terms;x", "/terms", false)]
        [TestCase("GET", "/terms?x", "/terms", false)]
        [TestCase("GET", "/terms%3Fx", "/terms", false)]
        [TestCase("GET", "/terms%2e", "/terms", false)]
        [TestCase("GET", "/x/../terms", "/terms", false)]
        [TestCase("GET", "/./terms", "/terms", false)]
        [TestCase("GET", "", "/terms", false)]
        [TestCase("GET", null, "/terms", false)]
        [TestCase("GET", "terms", "/terms", false)]
        [TestCase("GET", "*", "/terms", false)]
        [TestCase("GET", "/terms", "/term", false)]
        [TestCase("GET", "/terms", "/termsx", false)]
        [TestCase("GET", "/terms", "/terms/x", false)]
        [TestCase("GET", "/terms", "/terms/{id}", false)]
        [TestCase("GET", "/terms", "/{name}", false)]
        [TestCase("GET", "/terms", "/{**rest}", false)]
        [TestCase("GET", "/terms", "/", false)]
        [TestCase("GET", "/terms", "", false)]
        [TestCase("GET", "/terms", null, false)]
        public void AnExactRouteDescribesTheEndpointWithItsOwnPatternWhicheverWayTheVisitorSpelledItAndNoOtherEndpoint(string method, string path, string pattern, bool expected)
        {
            Assert.That(TokenExemptRoute.Exact("/terms", TokenExemptionMode.Public, GetAndHead).Describes(pattern, method, path), Is.EqualTo(expected));
        }

        [TestCase("/pages/{name}", true)]
        [TestCase("/pages/a/b", true)]
        [TestCase("/Pages/{name}", true)]
        [TestCase("/pages/", true)]
        [TestCase("/pages/{**rest}", true)]
        [TestCase("/pages", false)]
        [TestCase("/pagesX", false)]
        [TestCase("/pagesX/a", false)]
        [TestCase("/page/a", false)]
        [TestCase("/{x}/a", false)]
        [TestCase("/{**rest}", false)]
        [TestCase("/pa{x}/a", false)]
        [TestCase("/", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void APrefixRouteDescribesTheEndpointsWhosePatternBeginsWithItAndNoOtherEndpoint(string pattern, bool expected)
        {
            // A clean request path in any case or with a trailing slash: the pattern decides.
            foreach (string path in new[] { "/pages/about", "/Pages/About", "/PAGES/ABOUT/", "/pages/a/b/" })
                Assert.That(TokenExemptRoute.Prefix("/pages/", TokenExemptionMode.Public, GetAndHead).Describes(pattern, "GET", path), Is.EqualTo(expected), pattern + " for " + path);
        }

        [TestCase("/pages/", true)]
        [TestCase("/pages/about", true)]
        [TestCase("/pages/a/b", true)]
        [TestCase("/pages/a.html", true)]
        [TestCase("/pages/a-b_c~d", true)]
        [TestCase("/pages/a/", true)]
        [TestCase("/Pages/a", true)]
        [TestCase("/PAGES/a", true)]
        [TestCase("//pages/a", false)]
        [TestCase("/pages//a", false)]
        [TestCase("/pages/a//", false)]
        [TestCase("/pages/..", false)]
        [TestCase("/pages/../health", false)]
        [TestCase("/pages/a/../../health", false)]
        [TestCase("/pages/./a", false)]
        [TestCase("/pages/.../a", false)]
        [TestCase("/pages/..%2Fhealth", false)]
        [TestCase("/pages/%2e%2e/health", false)]
        [TestCase("/pages/a%2Fb", false)]
        [TestCase("/pages/a%00", false)]
        [TestCase("/pages/a b", false)]
        [TestCase("/pages/a;b", false)]
        [TestCase("/pages/a?b", false)]
        [TestCase("/pages/a#b", false)]
        [TestCase("/pages/a\\b", false)]
        [TestCase("/pages/aé", false)]
        [TestCase("/pages/a\u0000", false)]
        [TestCase("/pages/a\r\n", false)]
        public void APrefixRouteStillRefusesAPathThatIsNotCleanWhateverEndpointRoutingChose(string path, bool expected)
        {
            Assert.That(TokenExemptRoute.Prefix("/pages/", TokenExemptionMode.Public, GetAndHead).Describes("/pages/{**rest}", "GET", path), Is.EqualTo(expected), path);
        }

        [Test]
        public void APathLongerThanTheBoundIsNeverMatched()
        {
            TokenExemptRoute prefix = TokenExemptRoute.Prefix("/pages/", TokenExemptionMode.Public, Get);
            Assert.That(prefix.Describes("/pages/{**rest}", "GET", "/pages/" + new string('a', TokenExemptRoute.MaximumPathLength - 7)), Is.True);
            Assert.That(prefix.Describes("/pages/{**rest}", "GET", "/pages/" + new string('a', TokenExemptRoute.MaximumPathLength - 6)), Is.False);
            Assert.Throws<ArgumentException>(() => TokenExemptRoute.Exact("/" + new string('a', TokenExemptRoute.MaximumPathLength), TokenExemptionMode.Public, Get));
        }

        // What the host refuses when it is built

        [TestCase("GET", "/health/live", false)]
        [TestCase("GET", "/health/ready", false)]
        [TestCase("GET", "/health/startup", false)]
        [TestCase("GET", "/health", false)]
        [TestCase("GET", "/Health/Live", false)]
        [TestCase("GET", "/health/", true)]
        [TestCase("GET", "/health/x/", true)]
        [TestCase("GET", "/HEALTH/", true)]
        [TestCase("GET", "/v1", false)]
        [TestCase("GET", "/V1/health", false)]
        [TestCase("GET", "/v1/", true)]
        [TestCase("GET", "/v1/tokens/", true)]
        [TestCase("GET", "/admin", false)]
        [TestCase("GET", "/admin/", true)]
        [TestCase("GET", "/admin/hooks/x", false)]
        public void ARouteThatCollidesWithAHealthPathTheAdminApiOrAReservedPrefixStopsTheServiceStarting(string method, string path, bool prefix)
        {
            TokenExemptRoute route = prefix ? TokenExemptRoute.Prefix(path, TokenExemptionMode.Public, method) : TokenExemptRoute.Exact(path, TokenExemptionMode.Public, method);

            TokenExemptionException e = Assert.Throws<TokenExemptionException>(() => TestService.Start(builder => builder.ExemptFromToken(route)));
            Assert.That(e.Message, Does.Contain("reserved"));
        }

        [Test]
        public void APrefixThatContainsAReservedPathCollidesToo()
        {
            // The prefix /h/ is clear of /health (a different word) but the prefix / would hold it, and is refused as a declaration; so the only way to contain a reserved
            // path is a prefix of its own segments: none exists, which is the point. A shorter reserved name under a longer prefix is checked from both sides.
            Assert.Throws<ArgumentException>(() => TokenExemptRoute.Prefix("/", TokenExemptionMode.Public, Get));
            using (TestService.Start(builder => builder.ExemptFromToken(TokenExemptRoute.Prefix("/h/", TokenExemptionMode.Public, Get), TokenExemptRoute.Exact("/healthy", TokenExemptionMode.Public, Get),
                TokenExemptRoute.Exact("/v10", TokenExemptionMode.Public, Get), TokenExemptRoute.Exact("/administrator", TokenExemptionMode.Public, Get))))
            {
            }
        }

        [Test]
        public void TwoRoutesThatCouldBothMatchOnePathAreRefused()
        {
            TokenExemptRoute[][] overlapping =
            {
                new[] { TokenExemptRoute.Exact("/a", TokenExemptionMode.Public, Get), TokenExemptRoute.Exact("/a", TokenExemptionMode.Public, Get) },
                new[] { TokenExemptRoute.Exact("/a", TokenExemptionMode.Public, Get), TokenExemptRoute.Exact("/A", TokenExemptionMode.Public, Get) },
                new[] { TokenExemptRoute.Prefix("/a/", TokenExemptionMode.Public, Get), TokenExemptRoute.Exact("/a/b", TokenExemptionMode.SelfAuthenticated, "POST") },
                new[] { TokenExemptRoute.Exact("/a/b", TokenExemptionMode.Public, Get), TokenExemptRoute.Prefix("/a/", TokenExemptionMode.SelfAuthenticated, "POST") },
                new[] { TokenExemptRoute.Prefix("/a/", TokenExemptionMode.Public, Get), TokenExemptRoute.Prefix("/a/b/", TokenExemptionMode.Public, Get) },
                new[] { TokenExemptRoute.Prefix("/a/b/", TokenExemptionMode.Public, Get), TokenExemptRoute.Prefix("/a/", TokenExemptionMode.Public, Get) },
            };

            foreach (TokenExemptRoute[] pair in overlapping)
            {
                TokenExemptionException e = Assert.Throws<TokenExemptionException>(() => TestService.Start(builder => builder.ExemptFromToken(pair)), pair[0].Template + " with " + pair[1].Template);
                Assert.That(e.Message, Does.Contain("overlap"));
            }

            // Siblings that only share letters do not overlap.
            using (TestService.Start(builder => builder.ExemptFromToken(TokenExemptRoute.Prefix("/a/", TokenExemptionMode.Public, Get), TokenExemptRoute.Prefix("/ab/", TokenExemptionMode.Public, Get),
                TokenExemptRoute.Exact("/a", TokenExemptionMode.Public, Get))))
            {
            }
        }

        [Test]
        public void ARouteIsDeclaredAtMostAHandfulOfTimes()
        {
            TokenExemptRoute[] many = Enumerable.Range(0, TokenExemptions.MaximumRoutes + 1).Select(i => TokenExemptRoute.Exact("/page" + i, TokenExemptionMode.Public, Get)).ToArray();

            Assert.Throws<TokenExemptionException>(() => TestService.Start(builder => builder.ExemptFromToken(many)));
            using (TestService.Start(builder => builder.ExemptFromToken(many.Take(TokenExemptions.MaximumRoutes).ToArray())))
            {
            }
        }

        [Test]
        public void ANullRouteIsRefusedWhenItIsDeclared()
        {
            Assert.Throws<ArgumentNullException>(() => TestService.Start(builder => builder.ExemptFromToken(new TokenExemptRoute[] { null })));
            Assert.Throws<ArgumentNullException>(() => TestService.Start(builder => builder.ExemptFromToken(null)));
        }

        [Test]
        public void ARefusedDeclarationIsOneFatalLineWithTheTemplateAndExitCodeThree()
        {
            // Through ServiceProgram.Run in process: the message names the route (a constant of the service's code), the exit code is "could not be built".
            using (LogCapture log = new LogCapture())
            {
                ServiceDefinition<TestSettings> definition = TestService.Definition(builder => builder.ExemptFromToken(TokenExemptRoute.Exact("/health/live", TokenExemptionMode.Public, "GET")));
                int code = ServiceProgram.Run(new[] { "-config=" + System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halcyon-nothing-here.toml"), "-port=0" }, definition,
                    new ServiceRunContext
                    {
                        Environment = new System.Collections.Hashtable { { "HALCYON__TESTSERVICE__TOKEN", TestSettings.GoodToken }, { "HALCYON__TESTSERVICE__LISTEN_ADDRESS", "127.0.0.1" } },
                        ConfigureLogging = false,
                        HandleCrashes = false,
                    });

                Assert.That(code, Is.EqualTo(ServiceExitCodes.StartFailed), log.Text());
                Assert.That(log.Lines(Level.Fatal), Has.Count.EqualTo(1), log.Text());
                Assert.That(log.Text(), Does.Contain("GET /health/live").And.Contain("reserved"));
                Assert.That(log.Text(), Does.Not.Contain(TestSettings.GoodToken));
            }
        }

        // The start-up log says what is public: the templates, once, and nothing else

        [Test]
        public void TheStartUpLogListsEveryExemptRouteByTemplateAndAServiceWithNoneSaysNothingOfTheKind()
        {
            using (LogCapture log = new LogCapture())
            using (ServiceApp none = TestService.Start())
            {
                Assert.That(log.Text(), Does.Not.Contain("token").And.Not.Contain("exempt"), "a service that declares nothing logs nothing new");
            }

            using (LogCapture log = new LogCapture())
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptions))
            {
                string text = log.Text();
                Assert.That(text, Does.Contain("GET,HEAD /pages/* (public)"));
                Assert.That(text, Does.Contain("GET,HEAD /terms (public)"));
                Assert.That(text, Does.Contain("POST /hook/* (self-authenticated)"));
                Assert.That(log.Lines(Level.Info).Count(line => line.Contains("/pages/*")), Is.EqualTo(1), "listed once");
                Assert.That(text, Does.Not.Contain(TestSettings.GoodToken));
                Assert.That(text, Does.Not.Contain(TestService.HookSecret), "a route's template, never a request's path or a secret");
                Assert.That(app.TokenExemptions.Select(route => route.Template), Is.EqualTo(TestService.Exemptions().Select(route => route.Template)));
            }
        }

        // What an exempt route still gets from the host

        [Test]
        public async Task AnExceptionInAnExemptRouteIsTheFixed500AndTheLogHoldsTheTemplateNeitherThePathNorTheQueryNorAHeader()
        {
            using (LogCapture log = new LogCapture())
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptions))
            using (HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false }))
            {
                string url = TestService.BaseUrl(app);
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url + "/pages/boom?session=query-secret-123&agent=0000-1111"))
                {
                    request.Headers.TryAddWithoutValidation("X-Private", "header-secret-456");
                    request.Headers.TryAddWithoutValidation("Cookie", "sid=cookie-secret-789");
                    request.Headers.TryAddWithoutValidation("Authorization", "Bearer some-other-secret-header-value-000");
                    using (HttpResponseMessage failed = await client.SendAsync(request))
                    {
                        Assert.That((int)failed.StatusCode, Is.EqualTo(500));
                        Assert.That(await failed.Content.ReadAsStringAsync(), Is.EqualTo("{\"error\":\"internal_error\"}"));
                    }
                }

                string text = log.Text();
                Assert.That(log.Lines(Level.Error), Has.Count.EqualTo(1), text);
                Assert.That(text, Does.Contain("/pages/{name}"), "the route template");
                foreach (string secret in new[] { "query-secret-123", "0000-1111", "session=", "header-secret-456", "cookie-secret-789", "some-other-secret-header-value-000", TestSettings.GoodToken, "INSERT", "private message text", "/pages/boom" })
                    Assert.That(text, Does.Not.Contain(secret), secret);
            }
        }

        [Test]
        public async Task APathUnderAPrefixThatNoEndpointServesAndAMethodTheEndpointDoesNotTakeAreTheSame401NotA404Or405()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptions))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                RawAnswer unknown = await RawHttp.Send(uri, "GET", "/nothing/here");
                Assert.That(unknown.Status, Is.EqualTo(401));

                // Clean, under the declared prefix, and no endpoint answers it: routing has no route for it, and the guard says nothing of what is there.
                foreach ((string method, string target) in new[] { ("GET", "/pages/a/b"), ("GET", "/pages/a/b/c"), ("POST", "/hook/x/other"), ("POST", "/hook/"), ("GET", "/pages/") })
                {
                    RawAnswer answer = await RawHttp.Send(uri, method, target, method == "POST" ? "{}" : null);
                    Assert.That(answer.Status, Is.EqualTo(401), method + " " + target);
                    Assert.That(answer.Body, Is.EqualTo(unknown.Body));
                    Assert.That(answer.Headers, Is.EqualTo(unknown.Headers));
                }

                // The route's own refusal is the host's 401, byte for byte: a wrong secret cannot be told from a path that is not there.
                RawAnswer wrongSecret = await RawHttp.Send(uri, "POST", "/hook/not-the-secret/save/", "{}");
                Assert.That(wrongSecret.Status, Is.EqualTo(401));
                Assert.That(wrongSecret.Body, Is.EqualTo(unknown.Body));
                Assert.That(wrongSecret.Headers, Is.EqualTo(unknown.Headers));
            }
        }

        [Test]
        public async Task TheLimitsStillApplyToAnExemptRouteABodyOverTheLimitIsRefusedAndASlowPageIsCutOffByTheRequestTimeout()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptions, settings => settings.RequestTimeout = TimeSpan.FromSeconds(1)))
            using (HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(20) })
            {
                string url = TestService.BaseUrl(app);

                using (HttpResponseMessage slow = await client.GetAsync(url + "/pages/slow"))
                    Assert.That((int)slow.StatusCode, Is.EqualTo(504), "the request timeout has a clock on a route the guard let through");

                using (HttpResponseMessage tooBig = await client.PostAsync(url + "/hook/" + TestService.HookSecret + "/save/", new StringContent(new string('a', 2 * 1024 * 1024))))
                {
                    Assert.That((int)tooBig.StatusCode, Is.EqualTo(413));
                    Assert.That(await tooBig.Content.ReadAsStringAsync(), Is.EqualTo("{\"error\":\"too_large\"}"));
                }
            }
        }
    }

    /// <summary>The contract every service gets (<see cref="ServiceContractTests{TSettings}"/>), run on a test service that declares public pages and a self-authenticated route.</summary>
    public class ExemptHttpContractTests : ServiceContractTests<TestSettings>
    {
        protected override ServiceDefinition<TestSettings> Definition { get { return TestService.Definition(TestService.DeclareExemptions); } }

        protected override string ServiceRoute { get { return "/test/ok"; } }

        protected override TestSettings ValidSettings()
        {
            return new TestSettings();
        }

        protected override System.Collections.Generic.IEnumerable<ExemptProbe> ExemptProbes()
        {
            return new[]
            {
                new ExemptProbe("GET", "/pages/about"),
                new ExemptProbe("HEAD", "/pages/about"),
                new ExemptProbe("GET", "/terms"),
                new ExemptProbe("HEAD", "/terms"),
                new ExemptProbe("POST", "/hook/" + TestService.HookSecret + "/save/", 200, "{}", "/hook/" + TestService.HookSecret + "x/save/"),
            };
        }
    }
}
