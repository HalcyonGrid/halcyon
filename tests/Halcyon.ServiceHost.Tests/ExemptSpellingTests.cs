using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Halcyon.ServiceHost.Tests.Contract;
using Microsoft.AspNetCore.Builder;
using log4net.Core;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// An exemption follows what the router decided (docs/service-host.md, "Routes that need no token"): a request that routing matched to an endpoint a declared exemption describes is exempt
    /// whatever case or trailing slash the visitor typed, and a request routed to a token-protected endpoint is refused in every one of those spellings. The requests are written on the wire
    /// by hand (<see cref="RawHttp"/>), so the target reaches the host exactly as written.
    /// </summary>
    [TestFixture]
    public class ExemptSpellingTests
    {
        private static readonly string[] TermsSpellings = { "/terms", "/Terms", "/TERMS", "/terms/", "/Terms/", "/TERMS/" };

        [Test]
        public async Task AnExactExemptRouteIsReachedWithNoTokenInEverySpellingRoutingAccepts()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptions))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                foreach (string target in TermsSpellings)
                {
                    foreach (string method in new[] { "GET", "HEAD" })
                    {
                        RawAnswer answer = await RawHttp.Send(uri, method, target);
                        Assert.That(answer.Status, Is.EqualTo(200), method + " " + target + " (" + answer.Body + ")");
                        if (method == "GET")
                            Assert.That(answer.Body, Is.EqualTo("terms"), target);
                    }
                }
            }
        }

        [Test]
        public async Task AFixedPrefixExemptionFollowsTheEndpointUnderItInEverySpelling()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptions))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                foreach (string target in new[] { "/pages/about", "/Pages/about", "/PAGES/about", "/pages/about/", "/PAGES/about/" })
                {
                    RawAnswer answer = await RawHttp.Send(uri, "GET", target);
                    Assert.That(answer.Status, Is.EqualTo(200), target + " (" + answer.Body + ")");
                    Assert.That(answer.Body, Is.EqualTo("page about"), target);
                }

                // The self-authenticated hook under its prefix: the route's own check of the secret still decides, and a wrong secret is the host's 401 bytes.
                foreach (string target in new[] { "/hook/" + TestService.HookSecret + "/save/", "/Hook/" + TestService.HookSecret + "/save/", "/HOOK/" + TestService.HookSecret + "/save", "/hook/" + TestService.HookSecret + "/Save" })
                {
                    RawAnswer saved = await RawHttp.Send(uri, "POST", target, "{}", "Content-Type: application/json");
                    Assert.That(saved.Status, Is.EqualTo(200), target + " (" + saved.Body + ")");
                    RawAnswer wrong = await RawHttp.Send(uri, "POST", target.Replace(TestService.HookSecret, TestService.HookSecret + "x"), "{}", "Content-Type: application/json");
                    Assert.That(wrong.Status, Is.EqualTo(401), target);
                }
            }
        }

        [Test]
        public async Task ATokenProtectedRouteStaysRefusedInEverySpellingAndIsOpenedByTheToken()
        {
            foreach (Action<ServiceAppBuilder> extra in new Action<ServiceAppBuilder>[] { TestService.DeclareExemptions, TestService.DeclareExemptionsAndUnknownPaths })
            {
                using (ServiceApp app = TestService.Start(extra))
                {
                    Uri uri = new Uri(TestService.BaseUrl(app));
                    RawAnswer baseline = await RawHttp.Send(uri, "GET", "/test/ok");
                    Assert.That(baseline.Status, Is.EqualTo(401));

                    foreach (string target in new[] { "/test/ok/", "/Test/Ok", "/TEST/OK", "/TEST/OK/", "/test/OK/", "/test/items/5", "/Test/Items/5/" })
                    {
                        foreach (string method in new[] { "GET", "HEAD" })
                        {
                            RawAnswer answer = await RawHttp.Send(uri, method, target);
                            Assert.That(answer.Status, Is.EqualTo(401), method + " " + target);
                            if (method == "GET")
                            {
                                Assert.That(answer.Body, Is.EqualTo(baseline.Body), target);
                                Assert.That(answer.Headers, Is.EqualTo(baseline.Headers), target);
                            }
                        }
                    }

                    RawAnswer opened = await RawHttp.Send(uri, "GET", "/TEST/OK/", null, "Authorization: Bearer " + TestSettings.GoodToken);
                    Assert.That(opened.Status, Is.EqualTo(200), "the same route, in another spelling, with the token");
                }
            }
        }

        [Test]
        public async Task AnExemptionNeverReachesAnEndpointItDoesNotDescribe()
        {
            // Only /terms is exempt. /terms/x and /termsx are other paths; /test/ok is another route; a sibling prefix is not under /pages/.
            using (ServiceApp app = TestService.Start(builder =>
            {
                builder.ExemptFromToken(TokenExemptRoute.Exact("/terms", TokenExemptionMode.Public, "GET", "HEAD"));
                builder.MapRoutes(routes =>
                {
                    routes.MapGet("/terms", () => Microsoft.AspNetCore.Http.Results.Text("terms"));
                    routes.MapGet("/terms/{id}", (string id) => Microsoft.AspNetCore.Http.Results.Text("a term"));
                    routes.MapGet("/{name}", (string name) => Microsoft.AspNetCore.Http.Results.Text("a name"));
                    routes.MapGet("/pagesX/{name}", (string name) => Microsoft.AspNetCore.Http.Results.Text("a sibling"));
                });
            }))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                foreach (string target in new[] { "/terms/x", "/Terms/X/", "/termsx", "/TERMSX", "/anything", "/Anything/", "/pagesX/a" })
                {
                    RawAnswer answer = await RawHttp.Send(uri, "GET", target);
                    Assert.That(answer.Status, Is.EqualTo(401), target + " (" + answer.Body + ")");
                }

                Assert.That((await RawHttp.Send(uri, "GET", "/terms/")).Status, Is.EqualTo(200), "the one it describes");
            }
        }

        [Test]
        public async Task AMethodTheRouteDoesNotListIsRefusedInEverySpelling()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptions))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                foreach (string target in TermsSpellings)
                {
                    foreach (string method in new[] { "POST", "PUT", "DELETE", "OPTIONS", "get" })
                    {
                        RawAnswer answer = await RawHttp.Send(uri, method, target, method == "POST" ? "{}" : null);
                        Assert.That(answer.Status, Is.EqualTo(401), method + " " + target);
                    }
                }
            }
        }

        [TestCase("//terms")]
        [TestCase("/terms//")]
        [TestCase("/terms;x")]
        [TestCase("/terms%2e")]
        [TestCase("/terms%2E/")]
        [TestCase("/terms%3Fx")]
        [TestCase("/terms%2F")]
        [TestCase("/terms/../test/ok")]
        [TestCase("/./test/ok")]
        [TestCase("/pages/../test/ok")]
        [TestCase("/pages/%2e%2e/test/ok")]
        [TestCase("/pages//about")]
        [TestCase("/pages/a%2Fb")]
        [TestCase("/pages/..%2Fterms")]
        [TestCase("/pages/a%5Cb")]
        [TestCase("/pages/caf%C3%A9")]
        [TestCase("/Pages//about/")]
        public async Task APathThatIsNotCleanIsRefusedAsBefore(string target)
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptions))
            {
                RawAnswer answer = await RawHttp.Send(new Uri(TestService.BaseUrl(app)), "GET", target);
                Assert.That(answer.Status, Is.Not.EqualTo(200), target);
                Assert.That(answer.Body, Does.Not.Contain("terms").And.Not.Contain("page about").And.Not.Contain("ok"), target);
                if (answer.Status != 400)
                    Assert.That(answer.Status, Is.EqualTo(401), target);
            }
        }

        [Test]
        public async Task ARefusedSpellingIsCountedAndLoggedAsAnyRefusalIsAndAnExemptOneIsNot()
        {
            using (LogCapture log = new LogCapture())
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptions))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                foreach (string target in TermsSpellings)
                    Assert.That((await RawHttp.Send(uri, "GET", target)).Status, Is.EqualTo(200));
                Assert.That(log.Text(), Does.Not.Contain("token (or"), "an exempt spelling is not a refusal");

                Assert.That((await RawHttp.Send(uri, "GET", "/TEST/OK/")).Status, Is.EqualTo(401));
                Assert.That(log.Lines(Level.Warn).Count(line => line.Contains("refused because the token")), Is.EqualTo(1), log.Text());
            }
        }
    }

    /// <summary>
    /// A service that declares that a request matching no endpoint is a <c>404</c> (<see cref="ServiceAppBuilder.AnswerUnknownPaths"/>, the grid pages' declaration), and one that does not: the
    /// default keeps the <c>401</c> for every unknown path, so a stranger cannot tell which routes a private service has.
    /// </summary>
    [TestFixture]
    public class UnknownPathTests
    {
        private static readonly string[] UnroutedTargets =
        {
            "/favicon.ico", "/robots.txt", "/nothing/here", "/", "/typo", "/terms.", "/terms/x", "/pages/a/b", "/hook/x", "/health", "/health/", "/test", "/x/../typo", "/..%2fterms",
            "/%2e%2e/x", "/a%20b", "/caf%C3%A9", "//terms", "/terms//", "/terms;x",
        };

        [Test]
        public async Task APathThatMatchesNoEndpointIsA404WithNoTokenAskedWhateverTheMethodAndTheToken()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptionsAndUnknownPaths))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                RawAnswer first = await RawHttp.Send(uri, "GET", "/favicon.ico");
                Assert.That(first.Status, Is.EqualTo(404));
                Assert.That(first.Body, Is.EqualTo(TestService.NothingHere));

                foreach (string target in UnroutedTargets)
                {
                    foreach (string method in new[] { "GET", "HEAD", "POST", "PUT", "DELETE", "OPTIONS" })
                    {
                        RawAnswer answer = await RawHttp.Send(uri, method, target, method == "POST" || method == "PUT" ? "x" : null);
                        // Kestrel itself refuses a target it cannot read (a 400) before the pipeline; nothing else is anything but the 404.
                        if (answer.Status == 400)
                            continue;
                        Assert.That(answer.Status, Is.EqualTo(404), method + " " + target);
                        if (method != "HEAD")
                            Assert.That(answer.Body, Is.EqualTo(TestService.NothingHere), method + " " + target);
                        Assert.That(answer.Headers, Does.Contain("cache-control: public, max-age=60"));
                    }

                    // A wrong token and the right one change nothing: the answer does not depend on credentials.
                    Assert.That((await RawHttp.Send(uri, "GET", target, null, "Authorization: Bearer wrong-wrong-wrong-wrong")).Status, Is.AnyOf(404, 400), target);
                    Assert.That((await RawHttp.Send(uri, "GET", target, null, "Authorization: Bearer " + TestSettings.GoodToken)).Status, Is.AnyOf(404, 400), target);
                }
            }
        }

        [Test]
        public async Task TheNotFoundAnswerCountsNoRefusalAndLogsNoTokenWarning()
        {
            using (LogCapture log = new LogCapture())
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptionsAndUnknownPaths))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                for (int i = 0; i < 20; i++)
                    Assert.That((await RawHttp.Send(uri, "GET", "/favicon.ico")).Status, Is.EqualTo(404));

                Assert.That(log.Lines(Level.Warn).Where(line => line.Contains("token")), Is.Empty, log.Text());
                Assert.That(log.Lines(Level.Error), Is.Empty, log.Text());
                Assert.That(log.Text(), Does.Not.Contain("favicon"), "a request's path is never logged");
                Assert.That(log.Lines(Level.Info).Count(line => line.Contains("matches no endpoint")), Is.EqualTo(1), "said once, at start-up");
            }
        }

        [Test]
        public async Task APathThatMatchesAnEndpointTheTokenProtectsIsStillThe401InEverySpellingAndForEveryMethod()
        {
            using (LogCapture log = new LogCapture())
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptionsAndUnknownPaths))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                foreach (string target in new[] { "/test/ok", "/test/ok/", "/Test/Ok", "/TEST/OK/", "/test/items/1", "/Test/Items/1/", "/health/live/", "/Health/Live", "/health/READY", "/test/echo" })
                {
                    foreach (string method in new[] { "GET", "HEAD", "POST", "PUT", "DELETE" })
                    {
                        RawAnswer answer = await RawHttp.Send(uri, method, target, method == "POST" || method == "PUT" ? "x" : null);
                        Assert.That(answer.Status, Is.EqualTo(401), method + " " + target + " (" + answer.Body + ")");
                    }
                }

                // A known path and a method it does not take is routing's 405 endpoint, not an unknown path: refused, never a 404.
                Assert.That((await RawHttp.Send(uri, "POST", "/terms", "x")).Status, Is.EqualTo(401));
                Assert.That((await RawHttp.Send(uri, "DELETE", "/pages/about")).Status, Is.EqualTo(401));

                Assert.That(log.Lines(Level.Warn).Count(line => line.Contains("refused because the token")), Is.EqualTo(1), "those are refusals, and are logged as such");
            }
        }

        [Test]
        public async Task TheHealthPathsAndTheExemptRoutesAreUnchanged()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptionsAndUnknownPaths))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                foreach (string health in new[] { "/health/live", "/health/startup", "/health/ready" })
                    Assert.That((await RawHttp.Send(uri, "GET", health)).Status, Is.AnyOf(200, 503), health);
                Assert.That((await RawHttp.Send(uri, "GET", "/Terms/")).Status, Is.EqualTo(200));
                Assert.That((await RawHttp.Send(uri, "GET", "/pages/about")).Status, Is.EqualTo(200));
                Assert.That((await RawHttp.Send(uri, "GET", "/test/ok", null, "Authorization: Bearer " + TestSettings.GoodToken)).Status, Is.EqualTo(200));
            }
        }

        [Test]
        public async Task WithoutTheDeclarationAnUnknownPathIsRefusedAsBeforeAndTheTokenWarningIsLogged()
        {
            using (LogCapture log = new LogCapture())
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptions))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                foreach (string target in UnroutedTargets)
                {
                    RawAnswer answer = await RawHttp.Send(uri, "GET", target);
                    if (answer.Status != 400)
                        Assert.That(answer.Status, Is.EqualTo(401), target);
                }

                Assert.That(log.Lines(Level.Warn).Count(line => line.Contains("refused because the token")), Is.EqualTo(1), log.Text());
                Assert.That(log.Text(), Does.Not.Contain("matches no endpoint"));
            }
        }

        [Test]
        public void TheDeclarationIsMadeOnceAndNeedsAnAnswer()
        {
            Assert.Throws<ArgumentNullException>(() => TestService.Start(builder => builder.AnswerUnknownPaths(null)));
            Assert.Throws<InvalidOperationException>(() => TestService.Start(builder =>
            {
                TestService.DeclareUnknownPaths(builder);
                TestService.DeclareUnknownPaths(builder);
            }));
        }

        [Test]
        public async Task AnExceptionInTheAnswerIsTheFixed500LikeAnyOther()
        {
            using (ServiceApp app = TestService.Start(builder => builder.AnswerUnknownPaths(_ => throw new InvalidOperationException("the secret in the message"))))
            using (HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false }))
            using (HttpResponseMessage response = await client.GetAsync(TestService.BaseUrl(app) + "/nothing"))
            {
                Assert.That((int)response.StatusCode, Is.EqualTo(500));
                Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("{\"error\":\"internal_error\"}"));
            }
        }
    }

    /// <summary>The path, exemption and token contracts of <see cref="ServiceContractTests{TSettings}"/>, run on a test service that answers unknown paths 404 (as the grid pages do) and declares exempt routes.</summary>
    public class UnknownPathHttpContractTests : ServiceContractTests<TestSettings>
    {
        protected override ServiceDefinition<TestSettings> Definition { get { return TestService.Definition(TestService.DeclareExemptionsAndUnknownPaths); } }

        protected override string ServiceRoute { get { return "/test/ok"; } }

        protected override bool UnknownPathsAre404 { get { return true; } }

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
