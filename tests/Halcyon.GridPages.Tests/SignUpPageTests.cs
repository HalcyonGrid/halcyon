using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Halcyon.ServiceHost;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>
    /// <c>/signup</c> in the grid pages (ADR 0051 decisions 1.2 and 4, brief 123 item C1 stage 1): a page that says what the account service's <c>signup/options</c> says, behind the form token. With the account service
    /// unreachable, answering 404, or not configured at all, every way of being unable to ask is the one plain page, "sign-up is closed", with <c>200</c>. A form page carries the headers of ADR 4.7, sets
    /// the form cookie and holds the form token; a <c>POST</c> that cannot prove its form is refused with one plain page whatever was wrong, and changes nothing.
    /// </summary>
    [TestFixture]
    public class SignUpPageTests
    {
        private const string FormType = "application/x-www-form-urlencoded";
        private const string ClosedSentence = "Sign-up is closed.";

        private FakeAccountService m_service;
        private TempFolder m_folder;
        private ServiceApp m_app;
        private string m_url;

        [SetUp]
        public void Make()
        {
            m_service = new FakeAccountService();
            m_folder = new TempFolder();
        }

        [TearDown]
        public async Task Remove()
        {
            m_app?.Dispose();
            await m_service.DisposeAsync();
            m_folder.Dispose();
        }

        private void Start(Action<GridPagesSettings> adjust = null, bool withService = true)
        {
            GridPagesSettings settings = new GridPagesSettings
            {
                Token = "grid-pages-signup-test-token-01",
                ContentDir = m_folder.Path,
                GridName = "Sign-up Grid",
                ListenAddress = "127.0.0.1",
                Port = 0,
            };
            if (withService)
            {
                settings.AccountServiceUrl = m_service.BaseUrl;
                settings.AccountServiceToken = FakeAccountService.Token;
            }
            adjust?.Invoke(settings);
            m_app = ServiceProgram.CreateApp(GridPagesService.CreateDefinition(_ => (null, null)), settings);
            m_app.Start();
            m_url = m_app.Addresses.First().Replace("[::]", "127.0.0.1").TrimEnd('/');
        }

        private HttpClient Client()
        {
            return new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false });
        }

        private async Task<HttpResponseMessage> Get(string path = "/signup", HttpMethod method = null)
        {
            using (HttpClient client = Client())
                return await client.SendAsync(new HttpRequestMessage(method ?? HttpMethod.Get, m_url + path));
        }

        private async Task<HttpResponseMessage> Post(string body, string cookie = null, string origin = "same", string fetchSite = null, string contentType = FormType)
        {
            using (HttpClient client = Client())
            {
                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_url + "/signup") { Content = new StringContent(body, Encoding.UTF8, FormType) };
                request.Content.Headers.Remove("Content-Type");
                request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
                if (cookie != null)
                    request.Headers.TryAddWithoutValidation("Cookie", cookie);
                if (origin == "same")
                    request.Headers.TryAddWithoutValidation("Origin", m_url);
                else if (origin != null)
                    request.Headers.TryAddWithoutValidation("Origin", origin);
                if (fetchSite != null)
                    request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", fetchSite);
                return await client.SendAsync(request);
            }
        }

        private static string Header(HttpResponseMessage response, string name)
        {
            return response.Headers.TryGetValues(name, out IEnumerable<string> values) ? String.Join(",", values)
                : response.Content.Headers.TryGetValues(name, out IEnumerable<string> contentValues) ? String.Join(",", contentValues) : null;
        }

        private static string SetCookie(HttpResponseMessage response)
        {
            return response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string> values) ? String.Join("\n", values) : null;
        }

        /// <summary>The form page, its cookie (<c>name=value</c>) and its form token field.</summary>
        private async Task<(string Cookie, string Field, string Html)> OpenTheForm(string cookieName = "halcyon_form")
        {
            using (HttpResponseMessage page = await Get())
            {
                string html = await page.Content.ReadAsStringAsync();
                string setCookie = SetCookie(page);
                Assert.That(setCookie, Is.Not.Null, "the form page sets the form cookie");
                Match cookie = Regex.Match(setCookie, "(" + Regex.Escape(cookieName) + "=[A-Za-z0-9_-]+)");
                Match field = Regex.Match(html, "<input type=\"hidden\" name=\"form_token\" value=\"([A-Za-z0-9_-]+)\">");
                Assert.That(cookie.Success, Is.True, setCookie);
                Assert.That(field.Success, Is.True, "the form holds the form token as a hidden field");
                return (cookie.Groups[1].Value, field.Groups[1].Value, html);
            }
        }

        // Closed

        [Test]
        public async Task WithNoAccountServiceConfiguredThePageSaysClosedWith200SetsNoCookieAndCallsNothing()
        {
            Start(withService: false);

            using (HttpResponseMessage page = await Get())
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                Assert.That(await page.Content.ReadAsStringAsync(), Does.Contain(ClosedSentence));
                Assert.That(SetCookie(page), Is.Null);
            }
            Assert.That(m_service.Calls, Is.Empty);
        }

        [TestCase(404, "")]
        [TestCase(401, "{\"error\":\"unauthorized\"}")]
        [TestCase(500, "")]
        [TestCase(200, "garbage")]
        [TestCase(200, "{\"outcome\":\"ok\",\"modes\":[]}")]
        public async Task AnAccountServiceThatAnswersNoModesInAnyWayIsClosedWith200(int status, string reply)
        {
            m_service.Status = status;
            m_service.Reply = reply;
            Start();

            using (HttpResponseMessage page = await Get())
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                string html = await page.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain(ClosedSentence));
                Assert.That(html, Does.Not.Contain("<form"));
                Assert.That(SetCookie(page), Is.Null);
            }
        }

        [Test]
        public async Task AnAccountServiceNothingListensOnIsClosedWith200()
        {
            Start(settings => settings.AccountServiceUrl = "http://127.0.0.1:" + Halcyon.IntegrationTests.ChildProcess.FreeTcpPort());

            using (HttpResponseMessage page = await Get())
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                Assert.That(await page.Content.ReadAsStringAsync(), Does.Contain(ClosedSentence));
            }
        }

        [Test]
        public async Task TheClosedPageIsTheSameWhateverTheReasonSoItSaysNothingOfTheCause()
        {
            Start(withService: false);
            string noService;
            using (HttpResponseMessage page = await Get())
                noService = await page.Content.ReadAsStringAsync();
            m_app.Dispose();
            m_service.Status = 404;
            Start();

            using (HttpResponseMessage page = await Get())
                Assert.That(await page.Content.ReadAsStringAsync(), Is.EqualTo(noService));
        }

        [Test]
        public async Task AnAccountServiceThatNeverAnswersMakesTheClosedPageAfterTheTimeout()
        {
            m_service.Hang = true;
            Start();

            using (HttpResponseMessage page = await Get())
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                Assert.That(await page.Content.ReadAsStringAsync(), Does.Contain(ClosedSentence));
            }
            Assert.That(m_service.Calls, Has.Count.EqualTo(1), "no retry");
        }

        // The form page

        [Test]
        public async Task WithAModeInForceTheFormPageSetsTheFormCookieAndHoldsTheFormToken()
        {
            Start();

            (string cookie, string field, string html) = await OpenTheForm();

            Assert.That(field.Length, Is.GreaterThanOrEqualTo(32));
            Assert.That(html, Does.Contain("<form method=\"post\" action=\"signup\">"), "a relative action, so it works wherever a proxy serves the process");
            Assert.That(html, Does.Not.Contain(ClosedSentence));
            Assert.That(m_service.Calls.Single().Authorization, Is.EqualTo("Bearer " + FakeAccountService.Token));
        }

        [Test]
        public async Task OnAPlainHttpGridTheCookieHasNoHostPrefixAndNoSecure()
        {
            Start();

            using (HttpResponseMessage page = await Get())
            {
                string setCookie = SetCookie(page);
                Assert.That(setCookie, Does.StartWith("halcyon_form="));
                Assert.That(setCookie, Does.Contain("httponly").IgnoreCase.And.Contain("samesite=strict").IgnoreCase.And.Contain("path=/").IgnoreCase);
                Assert.That(setCookie, Does.Not.Contain("secure").IgnoreCase);
                Assert.That(setCookie, Does.Not.Contain("domain=").IgnoreCase, "a cookie of the pages' host only");
            }
        }

        [Test]
        public async Task OnAnHttpsGridTheCookieIsHostPrefixedSecureHttpOnlyAndSameSiteStrict()
        {
            Start(settings => settings.PublicUrl = "https://grid.example");

            using (HttpResponseMessage page = await Get())
            {
                string setCookie = SetCookie(page);
                Assert.That(setCookie, Does.StartWith("__Host-halcyon_form="));
                Assert.That(setCookie, Does.Contain("secure").IgnoreCase.And.Contain("httponly").IgnoreCase.And.Contain("samesite=strict").IgnoreCase.And.Contain("path=/").IgnoreCase);
                Assert.That(setCookie, Does.Not.Contain("domain=").IgnoreCase, "__Host- forbids a Domain");
            }
        }

        [TestCase("/signup")]
        public async Task EveryFormPageCarriesTheHeadersOfTheDesignAndNoScript(string path)
        {
            Start();

            using (HttpResponseMessage page = await Get(path))
            {
                Assert.That(Header(page, "Cache-Control"), Is.EqualTo("no-store"));
                Assert.That(Header(page, "X-Content-Type-Options"), Is.EqualTo("nosniff"));
                Assert.That(Header(page, "Referrer-Policy"), Is.EqualTo("no-referrer"));
                Assert.That(Header(page, "X-Frame-Options"), Is.EqualTo("DENY"));
                Assert.That(Header(page, "Content-Security-Policy"),
                    Is.EqualTo("default-src 'none'; style-src 'unsafe-inline'; img-src data:; form-action 'self'; frame-ancestors 'none'; base-uri 'none'"));
                Assert.That(page.Content.Headers.ContentType.ToString(), Is.EqualTo("text/html; charset=utf-8"));
                Assert.That(await page.Content.ReadAsStringAsync(), Does.Not.Contain("<script").IgnoreCase);
                Assert.That(Header(page, "Access-Control-Allow-Origin"), Is.Null);
            }
        }

        [Test]
        public async Task TheClosedPageCarriesTheSameHeaders()
        {
            Start(withService: false);

            using (HttpResponseMessage page = await Get())
            {
                Assert.That(Header(page, "Cache-Control"), Is.EqualTo("no-store"));
                Assert.That(Header(page, "Referrer-Policy"), Is.EqualTo("no-referrer"));
                Assert.That(Header(page, "X-Frame-Options"), Is.EqualTo("DENY"));
                Assert.That(Header(page, "X-Content-Type-Options"), Is.EqualTo("nosniff"));
            }
        }

        [Test]
        public async Task AGetChangesNothingAndReadsNothingFromTheQueryString()
        {
            Start();

            using (HttpResponseMessage page = await Get("/signup?first=%3Cscript%3Ealert(1)%3C/script%3E&last=x&code=abcd-efgh&form_token=zzz"))
            {
                string html = await page.Content.ReadAsStringAsync();
                Assert.That(html, Does.Not.Contain("alert(1)"));
                Assert.That(html, Does.Not.Contain("abcd-efgh"));
                Assert.That(html, Does.Not.Contain("zzz"));
            }
            Assert.That(m_service.Calls.Select(c => c.Path).Distinct(), Is.EqualTo(new[] { "/account-service/v1/signup/options" }), "only the question 'what is open?' is ever asked by a GET");
        }

        [Test]
        public async Task HeadAnswersLikeGetWithNoBodyAndNoCookie()
        {
            Start();

            using (HttpResponseMessage head = await Get("/signup", HttpMethod.Head))
            {
                Assert.That((int)head.StatusCode, Is.EqualTo(200));
                Assert.That(await head.Content.ReadAsStringAsync(), Is.Empty);
                Assert.That(SetCookie(head), Is.Null);
                Assert.That(Header(head, "Cache-Control"), Is.EqualTo("no-store"));
            }
        }

        // The post

        [Test]
        public async Task APostWithTheCookieTheFieldAndTheSameOriginIsNotRefused()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage post = await Post("form_token=" + field, cookie))
            {
                Assert.That((int)post.StatusCode, Is.EqualTo(200));
                Assert.That(await post.Content.ReadAsStringAsync(), Does.Not.Contain(FormRefusal.Sentence));
            }
        }

        [Test]
        public async Task EveryWayAFormTokenCanBeWrongIsRefusedWithTheSameStatusAndThePageAndNothingIsAsked()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();
            (string otherCookie, string otherField, _) = await OpenTheForm();
            int callsAfterOpening = m_service.Calls.Count;

            List<(string Way, HttpResponseMessage Answer)> refused = new List<(string, HttpResponseMessage)>
            {
                ("no cookie", await Post("form_token=" + field)),
                ("no field", await Post("x=1", cookie)),
                ("an empty field", await Post("form_token=", cookie)),
                ("a wrong field", await Post("form_token=" + field.Substring(1), cookie)),
                ("another browser's cookie", await Post("form_token=" + field, otherCookie)),
                ("another browser's field", await Post("form_token=" + otherField, cookie)),
                ("the field twice, one good", await Post("form_token=wrong&form_token=" + field, cookie)),
                ("an origin of another site", await Post("form_token=" + field, cookie, origin: "https://evil.example")),
                ("an origin that is null", await Post("form_token=" + field, cookie, origin: "null")),
                ("no origin", await Post("form_token=" + field, cookie, origin: null)),
                ("a fetch from another site", await Post("form_token=" + field, cookie, fetchSite: "cross-site")),
                ("a fetch from a sibling site", await Post("form_token=" + field, cookie, fetchSite: "same-site")),
            };

            try
            {
                string first = await refused[0].Answer.Content.ReadAsStringAsync();
                foreach ((string way, HttpResponseMessage answer) in refused)
                {
                    Assert.That((int)answer.StatusCode, Is.EqualTo(400), way);
                    Assert.That(await answer.Content.ReadAsStringAsync(), Is.EqualTo(first), way + " got a different page");
                    Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain(FormRefusal.Sentence), way);
                    Assert.That(SetCookie(answer), Is.Null, way + " set a cookie");
                    Assert.That(Header(answer, "Cache-Control"), Is.EqualTo("no-store"), way);
                }
                Assert.That(m_service.Calls, Has.Count.EqualTo(callsAfterOpening), "a refused post asks the account service for nothing");
            }
            finally
            {
                foreach ((string _, HttpResponseMessage answer) in refused)
                    answer.Dispose();
            }
        }

        [Test]
        public async Task ASameOriginFetchHeaderIsAccepted()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage post = await Post("form_token=" + field, cookie, fetchSite: "same-origin"))
                Assert.That((int)post.StatusCode, Is.EqualTo(200));
        }

        [Test]
        public async Task TheFieldOfOneFormIsNotGoodForAnotherSoTheCookieAloneProvesNothing()
        {
            Start();
            (string cookie, _, _) = await OpenTheForm();
            string cookieValue = cookie.Substring(cookie.IndexOf('=') + 1);
            string forAnotherForm = new FormTokens(FakeAccountService.Token, TimeProvider.System).FieldFor("password-reset", cookieValue);

            using (HttpResponseMessage post = await Post("form_token=" + forAnotherForm, cookie))
                Assert.That((int)post.StatusCode, Is.EqualTo(400));
        }

        [Test]
        public async Task AFormWithNoAccountServiceTokenOrNoModeRefusesEveryPostToo()
        {
            Start(withService: false);

            using (HttpResponseMessage post = await Post("form_token=abc", "halcyon_form=abc"))
                Assert.That((int)post.StatusCode, Is.EqualTo(400), "there is no form to post to, and the refusal is the same plain page");
        }

        [Test]
        public async Task TheRefusalPageEchoesNothingThePostSaid()
        {
            Start();

            using (HttpResponseMessage post = await Post("first=%3Cscript%3Ealert(1)%3C%2Fscript%3E&code=SECRET-CODE&form_token=nope"))
            {
                string html = await post.Content.ReadAsStringAsync();
                Assert.That(html, Does.Not.Contain("script"));
                Assert.That(html, Does.Not.Contain("SECRET-CODE"));
                Assert.That(html, Does.Not.Contain("nope"));
            }
        }

        [Test]
        public async Task ABodyOverTheBoundOrOfAnotherTypeIsRefusedByTheHostBeforeThePageSeesIt()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage big = await Post("form_token=" + field + "&pad=" + new string('x', 20 * 1024), cookie))
                Assert.That((int)big.StatusCode, Is.EqualTo(413));
            using (HttpResponseMessage json = await Post("{\"form_token\":\"" + field + "\"}", cookie, contentType: "application/json"))
                Assert.That((int)json.StatusCode, Is.EqualTo(415));
        }

        // The routes the host lets through

        [Test]
        public void SignUpIsAPublicFormOnAnExactPathAndTheSixOldPathsAreStillPublicPages()
        {
            Start();

            TokenExemptRoute form = m_app.TokenExemptions.Single(r => r.Mode == TokenExemptionMode.PublicForm);
            Assert.That((form.Path, form.IsPrefix, form.Methods), Is.EqualTo(("/signup", false, new[] { "GET", "HEAD", "POST" })));
            Assert.That(m_app.TokenExemptions.Where(r => r.Mode == TokenExemptionMode.Public).Select(r => r.Path).OrderBy(p => p),
                Is.EqualTo(new[] { "/about", "/destinations", "/help", "/splash", "/status", "/terms" }));
        }
    }

    /// <summary>The grid pages' wire contract for the new path: the host's near-miss and method tests, and a post with no form token changes nothing.</summary>
    [TestFixture]
    public class SignUpHostContractTests : ServiceContractTests<GridPagesSettings>
    {
        private static TempFolder s_content;

        [OneTimeSetUp]
        public void MakeContent()
        {
            s_content = new TempFolder();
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
            return new GridPagesSettings
            {
                Token = "grid-pages-signup-contract-token",
                ContentDir = s_content.Path,
                AccountServiceToken = FakeAccountService.Token,
                AccountServiceUrl = "http://127.0.0.1:1",
            };
        }

        protected override IEnumerable<ExemptProbe> ExemptProbes()
        {
            foreach (string route in new[] { "/splash", "/terms", "/about", "/help", "/destinations", "/status", "/signup" })
                yield return new ExemptProbe("GET", route);
            yield return new ExemptProbe("HEAD", "/signup");
            yield return new ExemptProbe("POST", "/signup", 400, "x=1") { ContentType = "application/x-www-form-urlencoded", NoTokenFormBody = "x=1", NoTokenFormStatus = 400 };
        }
    }
}
