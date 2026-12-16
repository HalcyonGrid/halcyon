using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Halcyon.ServiceHost;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>
    /// The grid pages process's wire contract (brief 39 decision 2). The host's health, token, path and exempt-route contracts against the real
    /// service are inherited from <see cref="ServiceContractTests{TSettings}"/>; what is here is the service's own: the public routes and their
    /// headers, the service route's JSON document pinned by its golden file, and what a stranger cannot make it do.
    /// </summary>
    [TestFixture]
    public class GridPagesContractTests : ServiceContractTests<GridPagesSettings>
    {
        private static readonly string[] HtmlRoutes = { "/splash", "/terms", "/about", "/help", "/destinations", "/status" };

        private static TempFolder s_content;

        [OneTimeSetUp]
        public void MakeContent()
        {
            s_content = new TempFolder();
            s_content.Write("splash.html", "<p>The splash from a file</p>");
            s_content.Write("about.html", "<!doctype html><html><head><title>About</title></head><body><p>An about page written whole</p></body></html>");
            s_content.Write("x", "SECRET-FILE-CONTENT");
            s_content.Write("status-message.txt", "Maintenance <soon>");
        }

        [OneTimeTearDown]
        public void RemoveContent()
        {
            s_content?.Dispose();
        }

        protected override ServiceDefinition<GridPagesSettings> Definition { get { return GridPagesService.CreateDefinition(_ => (null, null)); } }

        protected override string ServiceRoute { get { return "/gridpages/v1/service"; } }

        protected override GridPagesSettings ValidSettings()
        {
            return new GridPagesSettings { Token = "grid-pages-contract-test-token", ContentDir = s_content.Path, GridName = "Contract Grid" };
        }

        protected override IEnumerable<ExemptProbe> ExemptProbes()
        {
            foreach (string route in HtmlRoutes)
                yield return new ExemptProbe("GET", route);

            // The form (brief 123 item C1 stage 1): a public form on one exact path, and a post with no form token that changes nothing.
            yield return new ExemptProbe("GET", "/signup");
            yield return new ExemptProbe("HEAD", "/signup");
            yield return new ExemptProbe("POST", "/signup", 400, "x=1") { ContentType = "application/x-www-form-urlencoded", NoTokenFormBody = "x=1", NoTokenFormStatus = 400 };
            yield return new ExemptProbe("GET", "/signup/status");
            yield return new ExemptProbe("HEAD", "/signup/status");
            yield return new ExemptProbe("POST", "/signup/status", 400, "x=1") { ContentType = "application/x-www-form-urlencoded", NoTokenFormBody = "x=1", NoTokenFormStatus = 400 };
            // Password reset (item C3 stage 2): a public form like the sign-up form, and a post with no form token changes nothing.
            yield return new ExemptProbe("GET", "/password-reset");
            yield return new ExemptProbe("HEAD", "/password-reset");
            yield return new ExemptProbe("POST", "/password-reset", 400, "x=1") { ContentType = "application/x-www-form-urlencoded", NoTokenFormBody = "x=1", NoTokenFormStatus = 400 };
            // The sign-in page (brief 123 item C6): a public form like the sign-up form, and a post with no form token changes nothing.
            yield return new ExemptProbe("GET", "/account/sign-in");
            yield return new ExemptProbe("HEAD", "/account/sign-in");
            yield return new ExemptProbe("POST", "/account/sign-in", 400, "x=1") { ContentType = "application/x-www-form-urlencoded", NoTokenFormBody = "x=1", NoTokenFormStatus = 400 };

            // The browser session (brief 123 item C4 stage 2): pages for a visitor who holds a cookie. A visitor with none is the plain page (200), the viewer's post with no good token is a 400 that sets nothing,
            // and a sign-out with no proof changes nothing.
            yield return new ExemptProbe("GET", "/session");
            yield return new ExemptProbe("HEAD", "/session");
            yield return new ExemptProbe("POST", "/session", 400, "x=1") { ContentType = "application/x-www-form-urlencoded", NoTokenFormBody = "x=1", NoTokenFormStatus = 400 };
            yield return new ExemptProbe("GET", "/account");
            yield return new ExemptProbe("HEAD", "/account");
            yield return new ExemptProbe("GET", "/account/sign-out", 303);
            yield return new ExemptProbe("HEAD", "/account/sign-out", 303);
            yield return new ExemptProbe("POST", "/account/sign-out", 400, "x=1") { ContentType = "application/x-www-form-urlencoded", NoTokenFormBody = "x=1", NoTokenFormStatus = 400 };
            // The account page's forms that change something (item C4 stage 3): a link changes nothing and goes to the account page, and a post from nobody is refused.
            foreach (string path in new[] { "/account/password", "/account/terms", "/account/invites", "/account/invites/revoke", "/account/invites/clear", "/account/two-factor/begin", "/account/two-factor/confirm", "/account/two-factor/off", "/account/two-factor/recovery-codes", "/account/two-factor/forget", "/account/two-factor/forget-all" })
            {
                yield return new ExemptProbe("GET", path, 303);
                yield return new ExemptProbe("HEAD", path, 303);
                yield return new ExemptProbe("POST", path, 400, "x=1") { ContentType = "application/x-www-form-urlencoded", NoTokenFormBody = "x=1", NoTokenFormStatus = 400 };
            }
        }

        private static async Task<HttpResponseMessage> Get(string url, HttpMethod method = null)
        {
            using (HttpClient client = new HttpClient(new HttpClientHandler { UseCookies = false }))
            using (HttpRequestMessage request = new HttpRequestMessage(method ?? HttpMethod.Get, url))
                return await client.SendAsync(request);
        }

        [Test]
        public async Task EveryPageRouteAnswers200AsHtmlWithNoCookieNoCorsAndTheHardeningHeaders()
        {
            foreach (string route in HtmlRoutes)
            {
                using (HttpResponseMessage response = await Get(BaseUrl + route))
                {
                    Assert.That((int)response.StatusCode, Is.EqualTo(200), route);
                    Assert.That(response.Content.Headers.ContentType.ToString(), Is.EqualTo("text/html; charset=utf-8"), route);
                    Assert.That(Header(response, "X-Content-Type-Options"), Is.EqualTo("nosniff"), route);
                    Assert.That(Header(response, "Cache-Control"), Is.EqualTo(route == "/status" ? "public, max-age=5" : "public, max-age=60"), route);
                    Assert.That(response.Headers.Contains("Set-Cookie"), Is.False, route);
                    Assert.That(response.Headers.Contains("Access-Control-Allow-Origin"), Is.False, route);
                    Assert.That(response.Headers.Location, Is.Null, route);
                    string body = await response.Content.ReadAsStringAsync();
                    if (route != "/about")
                        Assert.That(body, Does.Contain("Contract Grid"), route + " (the about page is the file the fixture wrote whole)");
                }
            }
        }

        [Test]
        public async Task TheBuiltInLayoutCarriesARestrictivePolicyAndAFileWrittenWholeDoesNot()
        {
            using (HttpResponseMessage splash = await Get(BaseUrl + "/splash"))
            {
                Assert.That(Header(splash, "Content-Security-Policy"), Is.EqualTo("default-src 'none'; style-src 'unsafe-inline'; img-src data:"));
                Assert.That(await splash.Content.ReadAsStringAsync(), Does.Contain("The splash from a file"));
            }

            using (HttpResponseMessage about = await Get(BaseUrl + "/about"))
            {
                Assert.That(about.Headers.Contains("Content-Security-Policy"), Is.False, "the operator's own full document is served as written");
                Assert.That(await about.Content.ReadAsStringAsync(), Is.EqualTo("<!doctype html><html><head><title>About</title></head><body><p>An about page written whole</p></body></html>"));
            }
        }

        [Test]
        public async Task HeadAnswersLikeGetAndSendsNoBody()
        {
            foreach (string route in HtmlRoutes)
            {
                using (HttpResponseMessage get = await Get(BaseUrl + route))
                using (HttpResponseMessage head = await Get(BaseUrl + route, HttpMethod.Head))
                {
                    Assert.That((int)head.StatusCode, Is.EqualTo(200), route);
                    Assert.That(head.Content.Headers.ContentType.ToString(), Is.EqualTo(get.Content.Headers.ContentType.ToString()), route);
                    Assert.That(await head.Content.ReadAsStringAsync(), Is.Empty, route);
                }
            }
        }

        [Test]
        public async Task NothingARequestSuppliesIsReflectedOrReadAsAFile()
        {
            using (HttpResponseMessage response = await Get(BaseUrl + "/splash?name=%3Cscript%3Ealert(1)%3C/script%3E&file=x"))
            {
                string body = await response.Content.ReadAsStringAsync();
                Assert.That(body, Does.Not.Contain("alert(1)"));
                Assert.That(body, Does.Not.Contain("SECRET-FILE-CONTENT"));
            }
        }

        [Test]
        public async Task APathThatIsNotOneOfTheNamedRoutesIsTheHostsOne401AndNoFileIsRead()
        {
            Uri uri = new Uri(BaseUrl);
            RawAnswer baseline = await RawHttp.Send(uri, "GET", "/nothing/here");

            foreach (string target in new[] { "/splash/../x", "/splash/x", "//splash", "/%2e%2e/x", "/splash%2f..%2fx", "/x", "/" + new string('a', 5000), "/splash.html", "/status-message", "/status-message.txt", "/pages/splash" })
            {
                RawAnswer answer = await RawHttp.Send(uri, "GET", target);
                Assert.That(answer.Status, Is.EqualTo(401), target.Length > 60 ? "a very long path" : target);
                Assert.That(answer.Body, Is.EqualTo(baseline.Body));
                Assert.That(answer.Text, Does.Not.Contain("SECRET-FILE-CONTENT"));
            }
        }

        [Test]
        public async Task OnlyGetAndHeadReachAPublicRoute()
        {
            Uri uri = new Uri(BaseUrl);
            RawAnswer baseline = await RawHttp.Send(uri, "GET", "/nothing/here");

            foreach (string method in new[] { "POST", "PUT", "DELETE", "PATCH", "OPTIONS" })
            {
                RawAnswer answer = await RawHttp.Send(uri, method, "/splash", method == "OPTIONS" ? null : "{}");
                Assert.That(answer.Status, Is.EqualTo(401), method);
                Assert.That(answer.Body, Is.EqualTo(baseline.Body));
            }
        }

        [Test]
        public async Task TheTokenRouteSaysWhoAnswersAndWhichContractItSpeaks()
        {
            using (HttpClient client = new HttpClient())
            {
                client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ServiceToken);
                string body = await client.GetStringAsync(BaseUrl + ServiceRoute);

                Assert.That(body, Is.EqualTo("{\"service\":\"grid-pages\",\"contract\":1}"));
                GoldenJson.Assert(body, "service");
            }
        }

        [Test]
        public async Task TheStatusPageHasExactlyTheDocumentedPartsWhenNothingIsCounted()
        {
            using (HttpResponseMessage response = await Get(BaseUrl + "/status"))
            {
                Assert.That(response.Content.Headers.ContentType.ToString(), Is.EqualTo("text/html; charset=utf-8"));
                Assert.That(Header(response, "Cache-Control"), Is.EqualTo("public, max-age=5"));
                Assert.That(Header(response, "X-Content-Type-Options"), Is.EqualTo("nosniff"));
                Assert.That(Header(response, "Content-Security-Policy"), Is.EqualTo(PageLayout.ContentSecurityPolicy));

                string page = await response.Content.ReadAsStringAsync();
                Assert.That(page, Does.Contain("<h1>Grid status</h1>\n" + PageDefaults.StatusLine("up") + PageDefaults.MessageLine("Maintenance <soon>")),
                    "the heading, the overall word, then the file's message escaped (the file's text is `Maintenance <soon>`)");
                Assert.That(page, Does.Contain("Maintenance &lt;soon&gt;"));
                Assert.That(page, Does.Not.Contain("Maintenance <soon>"));
                Assert.That(page, Does.Not.Contain("<table"), "no service is configured, so no service table");
                Assert.That(page, Does.Not.Contain(PageDefaults.RegionsLabel), "nothing is counted without a database");
                Assert.That(page, Does.Not.Contain(PageDefaults.AgentsLabel));
                Assert.That(page, Does.Match("<p class=\"note\">Checked at \\d{4}-\\d\\d-\\d\\dT\\d\\d:\\d\\d:\\d\\dZ\\.</p>"));
            }
        }

        [Test]
        public async Task NoJsonStatusOrPageListRouteExistsSoBothPathsAreTheHostsOne401ForGetAndHead()
        {
            Uri uri = new Uri(BaseUrl);
            RawAnswer baseline = await RawHttp.Send(uri, "GET", "/nothing/here");

            // The paths are built from their last segment so that a search for the old routes finds only code that still serves them.
            foreach (string route in new[] { "status", "pages" }.Select(leaf => "/gridpages/v1/" + leaf))
                foreach (string method in new[] { "GET", "HEAD" })
                {
                    RawAnswer answer = await RawHttp.Send(uri, method, route);
                    Assert.That(answer.Status, Is.EqualTo(401), method + " " + route);
                    if (method == "GET")
                        Assert.That(answer.Body, Is.EqualTo(baseline.Body), route + " answers like any path that is not exempt");
                }
        }

        [Test]
        public void TheHtmlPathsAreAContractAndAreDeclaredExemptExactlyOnceEach()
        {
            string[] expected = HtmlRoutes.OrderBy(p => p).ToArray();
            TokenExemptRoute[] pages = App.TokenExemptions.Where(r => r.Mode == TokenExemptionMode.Public).ToArray();

            Assert.That(pages.Select(r => r.Path).OrderBy(p => p), Is.EqualTo(expected));
            Assert.That(pages.All(r => !r.IsPrefix), Is.True, "exact paths, public, and no prefix");
            Assert.That(pages.All(r => r.Methods.SequenceEqual(new[] { "GET", "HEAD" })), Is.True);
        }

        [Test]
        public void TheOnlyOtherExemptRoutesAreTheFourPublicFormsAndTheSessionPagesOnExactPaths()
        {
            TokenExemptRoute[] others = App.TokenExemptions.Where(r => r.Mode != TokenExemptionMode.Public).ToArray();

            Assert.That(others.Select(r => (r.Path, r.IsPrefix, r.Mode)), Is.EquivalentTo(new[]
            {
                ("/signup", false, TokenExemptionMode.PublicForm), ("/signup/status", false, TokenExemptionMode.PublicForm), ("/password-reset", false, TokenExemptionMode.PublicForm), ("/account/sign-in", false, TokenExemptionMode.PublicForm),
                ("/session", false, TokenExemptionMode.Session), ("/account", false, TokenExemptionMode.Session), ("/account/sign-out", false, TokenExemptionMode.Session),
                ("/account/password", false, TokenExemptionMode.Session), ("/account/terms", false, TokenExemptionMode.Session), ("/account/invites", false, TokenExemptionMode.Session),
                ("/account/invites/revoke", false, TokenExemptionMode.Session), ("/account/invites/clear", false, TokenExemptionMode.Session),
                ("/account/two-factor/begin", false, TokenExemptionMode.Session), ("/account/two-factor/confirm", false, TokenExemptionMode.Session), ("/account/two-factor/off", false, TokenExemptionMode.Session),
                ("/account/two-factor/recovery-codes", false, TokenExemptionMode.Session), ("/account/two-factor/forget", false, TokenExemptionMode.Session), ("/account/two-factor/forget-all", false, TokenExemptionMode.Session),
            }));
        }

        private static string Header(HttpResponseMessage response, string name)
        {
            return response.Headers.TryGetValues(name, out IEnumerable<string> values) ? String.Join(",", values)
                : response.Content.Headers.TryGetValues(name, out IEnumerable<string> contentValues) ? String.Join(",", contentValues) : null;
        }
    }
}
