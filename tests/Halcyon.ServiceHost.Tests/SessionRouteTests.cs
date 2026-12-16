using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// The fourth kind of exempt route (ADR 0051 decision 10.7, brief 123 item C4 stage 2): <see cref="TokenExemptionMode.Session"/>, a page for a visitor who holds a session cookie. The host takes no
    /// credential from a visitor of this kind and checks none: the cookie is the route's. What the host promises is that a visitor with no cookie, an unknown one or a malformed one is never refused with the
    /// host's <c>401</c> and never gets an error, so the route's own "open this in your viewer" page (<c>200</c>) is what such a visitor sees, and the same bytes whichever of the three it was. A <c>POST</c> is
    /// bounded like a form's (one content type, 16 KiB) before the route reads a byte; everything near the path is still the one <c>401</c>.
    /// </summary>
    [TestFixture]
    public class SessionRouteTests
    {
        private const string FormType = "application/x-www-form-urlencoded";

        [SetUp]
        public void ResetTheCounter()
        {
            TestService.SessionChanges = 0;
        }

        // What a declaration may say

        [Test]
        public void ASessionRouteTakesGetHeadAndPostAndNothingElse()
        {
            Assert.That(TokenExemptRoute.Exact("/page", TokenExemptionMode.Session, "GET", "HEAD", "POST").Methods, Is.EqualTo(new[] { "GET", "HEAD", "POST" }));
            Assert.That(TokenExemptRoute.Exact("/page", TokenExemptionMode.Session, "POST").Template, Is.EqualTo("POST /page"));

            foreach (string method in new[] { "PUT", "PATCH", "DELETE", "OPTIONS", "TRACE", "get", "" })
                Assert.Throws<ArgumentException>(() => TokenExemptRoute.Exact("/page", TokenExemptionMode.Session, method), method);
            Assert.Throws<ArgumentException>(() => TokenExemptRoute.Exact("/page", TokenExemptionMode.Session, "GET", "GET"));
        }

        [TestCase("/health/live", false)]
        [TestCase("/v1", false)]
        [TestCase("/v1/", true)]
        [TestCase("/admin", false)]
        public void ASessionRouteThatOverlapsAReservedNameStillStopsTheService(string path, bool prefix)
        {
            TokenExemptRoute route = prefix
                ? TokenExemptRoute.Prefix(path, TokenExemptionMode.Session, "GET", "POST")
                : TokenExemptRoute.Exact(path, TokenExemptionMode.Session, "GET", "POST");

            TokenExemptionException e = Assert.Throws<TokenExemptionException>(() => TestService.Start(builder => builder.ExemptFromToken(route)));
            Assert.That(e.Message, Does.Contain("reserved"));
        }

        [Test]
        public void ASessionRouteAndAFormThatCouldMatchOnePathAreRefused()
        {
            Assert.Throws<TokenExemptionException>(() => TestService.Start(builder => builder.ExemptFromToken(
                TokenExemptRoute.Exact("/page", TokenExemptionMode.Session, "GET", "POST"), TokenExemptRoute.Exact("/PAGE", TokenExemptionMode.PublicForm, "GET", "POST"))));
        }

        [Test]
        public void TheStartUpLogNamesASessionRouteAsOne()
        {
            Assert.That(TokenExemptions.Describe(TestService.SessionExemptions()), Is.EqualTo("GET,HEAD,POST /session-page (session)"));
        }

        // A visitor with no usable cookie is not refused

        [Test]
        public async Task AVisitorWithNoCookieAnUnknownOneOrAMalformedOneGetsTheRoutesOwnPage200NeverTheHostsRefusal()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareSession))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                RawAnswer none = await RawHttp.Send(uri, "GET", "/session-page");
                Assert.That(none.Status, Is.EqualTo(200));
                Assert.That(none.Body, Does.Contain("open this in your viewer"));

                foreach (string cookie in new[]
                {
                    "halcyon_session=" + new string('Q', 43), "halcyon_session", "halcyon_session=", ";;;", "=", "halcyon_session=" + new string('Z', 4000), "halcyon_session=%00%ff", "other=1",
                })
                {
                    foreach (string method in new[] { "GET", "HEAD" })
                    {
                        RawAnswer answer = await RawHttp.Send(uri, method, "/session-page", "Cookie: " + cookie);
                        Assert.That(answer.Status, Is.EqualTo(200), method + " " + cookie.Substring(0, Math.Min(30, cookie.Length)));
                        if (method == "GET")
                            Assert.That(answer.Body, Is.EqualTo(none.Body), "the page does not say which of the three the cookie was");
                    }
                }
            }
        }

        [Test]
        public async Task TheGoodCookieReachesTheRouteAndTheHostTouchesNothingAboutIt()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareSession))
            using (HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false, UseCookies = false }))
            {
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, TestService.BaseUrl(app) + "/session-page"))
                {
                    request.Headers.TryAddWithoutValidation("Cookie", "halcyon_session=" + TestService.GoodSession);
                    using (HttpResponseMessage answer = await client.SendAsync(request))
                    {
                        Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                        Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain("signed in"));
                        Assert.That(answer.Headers.Contains("Set-Cookie"), Is.False, "the host sets no cookie of its own");
                    }
                }
            }
        }

        // The post is bounded before the route reads a byte

        [Test]
        public async Task APostWithTheGoodCookieAndFieldChangesOnceAndOneWithoutEitherChangesNothing()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareSession))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                string good = "Cookie: halcyon_session=" + TestService.GoodSession;

                RawAnswer noCookie = await RawHttp.Send(uri, "POST", "/session-page", TestService.GoodAntiForgery, "Content-Type: " + FormType);
                RawAnswer noField = await RawHttp.Send(uri, "POST", "/session-page", "x=1", "Content-Type: " + FormType, good);
                Assert.That(noCookie.Status, Is.EqualTo(400));
                Assert.That(noField.Status, Is.EqualTo(400));
                Assert.That(TestService.SessionChanges, Is.EqualTo(0));

                RawAnswer both = await RawHttp.Send(uri, "POST", "/session-page", TestService.GoodAntiForgery, "Content-Type: " + FormType, good);
                Assert.That(both.Status, Is.EqualTo(200));
                Assert.That(TestService.SessionChanges, Is.EqualTo(1));
            }
        }

        [Test]
        public async Task ABodyOfExactly16KiBIsReadAndOneByteMoreIs413WithTheRouteNeverRun()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareSession))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                string good = "Cookie: halcyon_session=" + TestService.GoodSession;
                int bound = TokenExemptRoute.MaximumFormBytes;
                string atTheBound = TestService.GoodAntiForgery + "&pad=" + new string('x', bound - TestService.GoodAntiForgery.Length - 5);
                Assert.That(Encoding.UTF8.GetByteCount(atTheBound), Is.EqualTo(bound));

                RawAnswer fits = await RawHttp.Send(uri, "POST", "/session-page", atTheBound, "Content-Type: " + FormType, good);
                RawAnswer over = await RawHttp.Send(uri, "POST", "/session-page", atTheBound + "x", "Content-Type: " + FormType, good);

                Assert.That(fits.Status, Is.EqualTo(200));
                Assert.That(over.Status, Is.EqualTo(413));
                Assert.That(TestService.SessionChanges, Is.EqualTo(1), "the over-long post was refused before the route read it");
            }
        }

        [TestCase("application/json")]
        [TestCase("text/plain")]
        [TestCase("multipart/form-data; boundary=x")]
        [TestCase("")]
        public async Task APostWhoseContentTypeIsNotTheFormOneIs415AndNeverReachesTheRoute(string type)
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareSession))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                List<string> headers = new List<string> { "Cookie: halcyon_session=" + TestService.GoodSession };
                if (type.Length > 0)
                    headers.Add("Content-Type: " + type);

                RawAnswer answer = await RawHttp.Send(uri, "POST", "/session-page", TestService.GoodAntiForgery, headers.ToArray());

                Assert.That(answer.Status, Is.EqualTo(415));
                Assert.That(TestService.SessionChanges, Is.EqualTo(0));
            }
        }

        [Test]
        public async Task TheSessionPageIsNotAnOpeningForOtherPathsOrOtherMethods()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareSession))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                RawAnswer baseline = await RawHttp.Send(uri, "GET", "/nothing/here");

                foreach (string target in new[] { "/session-page.", "/session-pagex", "//session-page", "/session-page//" })
                {
                    RawAnswer answer = await RawHttp.Send(uri, "GET", target, "Cookie: halcyon_session=" + TestService.GoodSession);
                    Assert.That(answer.Status, Is.EqualTo(401), target);
                    Assert.That(answer.Body, Is.EqualTo(baseline.Body), target);
                }

                // Another case and a trailing slash are the same route to the router, so the same page (an exemption follows the router).
                foreach (string target in new[] { "/session-page/", "/Session-Page", "/SESSION-PAGE/" })
                {
                    RawAnswer answer = await RawHttp.Send(uri, "GET", target, null, "Cookie: halcyon_session=" + TestService.GoodSession);
                    Assert.That(answer.Status, Is.EqualTo(200), target);
                    Assert.That(answer.Body, Is.EqualTo("<p>signed in</p>"), target);
                }
                foreach (string method in new[] { "PUT", "DELETE", "PATCH" })
                    Assert.That((await RawHttp.Send(uri, method, "/session-page")).Status, Is.EqualTo(401), method);
            }
        }
    }

    /// <summary>The contract every service gets, run on a test service that declares a session route: the near-misses, the other methods, the post with no proof, and a visitor with no usable cookie.</summary>
    public class SessionHttpContractTests : ServiceContractTests<TestSettings>
    {
        protected override ServiceDefinition<TestSettings> Definition { get { return TestService.Definition(TestService.DeclareSession); } }

        protected override string ServiceRoute { get { return "/test/ok"; } }

        protected override TestSettings ValidSettings()
        {
            return new TestSettings();
        }

        protected override IEnumerable<ExemptProbe> ExemptProbes()
        {
            return new[]
            {
                new ExemptProbe("GET", "/session-page"),
                new ExemptProbe("HEAD", "/session-page"),
                new ExemptProbe("POST", "/session-page", 400, "x=1") { ContentType = "application/x-www-form-urlencoded", NoTokenFormBody = "x=1", NoTokenFormStatus = 400 },
            };
        }
    }
}
