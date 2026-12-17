using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Halcyon.ServiceHost;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>
    /// <c>/account/sign-in</c> and the sign-in line of the layout (ADR 0051, the note of 2026-12-15, brief 123 item C6). A form with a name and a password, protected as the other public forms are; a second step for an account with
    /// two-factor login; one sentence for every refusal; one cookie and a <c>303</c> to a page of the pages' own for a good sign-in; and, in the layout, "Sign in" or "Signed in as" only while the user server says the page is on.
    /// The account service is a stand-in that keeps sessions and steps as the user server does.
    /// </summary>
    [TestFixture]
    public class SignInPageTests
    {
        private const string FormType = "application/x-www-form-urlencoded";
        private const string Closed = "Signing in on this page is closed.";
        private const string Refused = "That name, password or code cannot be used.";
        private const string Unavailable = "Signing in is not available right now. Try again later.";
        private const string Password = FakeAccountService.SignInPassword;

        private FakeAccountService m_service;
        private TempFolder m_folder;
        private ServiceApp m_app;
        private string m_url;

        [SetUp]
        public void Make()
        {
            m_service = new FakeAccountService { SignInOn = true };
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
                Token = "grid-pages-signin-test-token-001",
                ContentDir = m_folder.Path,
                GridName = "Sign In Grid",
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

        private static HttpClient Client()
        {
            return new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false });
        }

        private async Task<HttpResponseMessage> Get(string path, string cookie = null, HttpMethod method = null)
        {
            using (HttpClient client = Client())
            using (HttpRequestMessage request = new HttpRequestMessage(method ?? HttpMethod.Get, m_url + path))
            {
                if (cookie != null)
                    request.Headers.TryAddWithoutValidation("Cookie", cookie);
                return await client.SendAsync(request);
            }
        }

        private async Task<HttpResponseMessage> Post(string body, string cookie = null, string origin = "same", string fetchSite = null, string path = "/account/sign-in")
        {
            using (HttpClient client = Client())
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_url + path) { Content = new StringContent(body, Encoding.UTF8, FormType) })
            {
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

        private static string[] SetCookies(HttpResponseMessage response)
        {
            return response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string> values) ? values.ToArray() : Array.Empty<string>();
        }

        private static (string Cookie, string Field, string Html) Read(HttpResponseMessage page, string html)
        {
            string setCookie = String.Join("\n", SetCookies(page));
            Match cookie = Regex.Match(setCookie, "(halcyon_form=[A-Za-z0-9_-]+)");
            Match field = Regex.Match(html, "<input type=\"hidden\" name=\"form_token\" value=\"([A-Za-z0-9_-]+)\">");
            Assert.That(cookie.Success, Is.True, setCookie);
            Assert.That(field.Success, Is.True, "the form holds the form token as a hidden field");
            return (cookie.Groups[1].Value, field.Groups[1].Value, html);
        }

        /// <summary>The token field of a second form: its cookie is the one the browser already holds (the step is bound to it), so only the field is read.</summary>
        private static string FieldIn(string html)
        {
            Match field = Regex.Match(html, "<input type=\"hidden\" name=\"form_token\" value=\"([A-Za-z0-9_-]+)\">");
            Assert.That(field.Success, Is.True, "the form holds the form token as a hidden field");
            return field.Groups[1].Value;
        }

        private async Task<(string Cookie, string Field, string Html)> OpenTheForm(string path = "/account/sign-in")
        {
            using (HttpResponseMessage page = await Get(path))
                return Read(page, await page.Content.ReadAsStringAsync());
        }

        private static string Form(string field, string first = "Alice", string last = "Jones", string password = Password, string next = null)
        {
            return "form_token=" + field + "&name=" + Uri.EscapeDataString(last.Length == 0 ? first : first + " " + last) + "&password=" + Uri.EscapeDataString(password)
                + (next == null ? String.Empty : "&next=" + Uri.EscapeDataString(next));
        }

        private static string CodeForm(string field, string step, string code, string next = null)
        {
            return "form_token=" + field + "&step=" + step + "&code=" + Uri.EscapeDataString(code) + (next == null ? String.Empty : "&next=" + Uri.EscapeDataString(next));
        }

        private static string WithoutToken(string html)
        {
            return Regex.Replace(Regex.Replace(html, "(name=\"form_token\" value=\")[A-Za-z0-9_-]+", "$1TOKEN"), "(name=\"step\" value=\")[A-Za-z0-9_-]+", "$1STEP");
        }

        private static string SessionOf(HttpResponseMessage response)
        {
            Match match = Regex.Match(String.Join("\n", SetCookies(response)), "(?:__Host-)?halcyon_session=([A-Za-z0-9_-]{43});");
            return match.Success ? match.Groups[1].Value : null;
        }

        // Off

        [Test]
        public async Task WithNoAccountServiceConfiguredThePageSaysClosedWith200SetsNoCookieAndCallsNothing()
        {
            Start(withService: false);

            using (HttpResponseMessage page = await Get("/account/sign-in"))
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                string html = await page.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain(Closed));
                Assert.That(html, Does.Not.Contain("<form"));
                Assert.That(SetCookies(page), Is.Empty);
            }
            Assert.That(m_service.AllCalls, Is.Empty);
        }

        [Test]
        public async Task WithTheSwitchOffTheUserServerSaysSoAndThePageIsClosedWithNoFormAndNoCookie()
        {
            m_service.SignInOn = false;
            Start();

            using (HttpResponseMessage page = await Get("/account/sign-in"))
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                string html = await page.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain(Closed));
                Assert.That(html, Does.Not.Contain("<form"));
                Assert.That(SetCookies(page), Is.Empty);
            }
        }

        [Test]
        public async Task AUserServerWithNoSuchRouteIsTheSameClosedPageAsASwitchThatIsOff()
        {
            m_service.SignInOn = false;
            Start();
            string off;
            using (HttpResponseMessage page = await Get("/account/sign-in"))
                off = await page.Content.ReadAsStringAsync();
            m_app.Dispose();
            m_service.SignInRoutes = false;
            Start();

            using (HttpResponseMessage page = await Get("/account/sign-in"))
                Assert.That(await page.Content.ReadAsStringAsync(), Is.EqualTo(off));
        }

        [TestCase(500, "")]
        [TestCase(401, "{\"error\":\"unauthorized\"}")]
        public async Task AFailureToAskIsTheClosedPageAndNeverTheForm(int status, string reply)
        {
            m_service.SignInStatus = status;
            Start();

            using (HttpResponseMessage page = await Get("/account/sign-in"))
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                Assert.That(await page.Content.ReadAsStringAsync(), Does.Contain(Closed));
            }
            Assert.That(reply, Is.Not.Null);
        }

        [Test]
        public async Task APostWithTheSwitchOffChangesNothingAndSaysClosed()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();
            m_service.SignInOn = false;

            using (HttpResponseMessage answer = await Post(Form(field), cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain(Closed));
                Assert.That(SessionOf(answer), Is.Null);
            }
        }

        // The form

        [Test]
        public async Task TheFormHasANameAndAPasswordAndNoRememberMeAndSetsTheFormCookieAndToken()
        {
            Start();

            using (HttpResponseMessage page = await Get("/account/sign-in"))
            {
                string html = await page.Content.ReadAsStringAsync();
                (string cookie, string field, _) = Read(page, html);
                Assert.That(cookie, Does.StartWith("halcyon_form="));
                Assert.That(field.Length, Is.GreaterThanOrEqualTo(32));
                Assert.That(html, Does.Contain("<form method=\"post\" action=\"../account/sign-in\">"), "a relative action that climbs to the pages' root and back down, so it works wherever a proxy serves the process");
                foreach (string name in new[] { "name", "password" })
                    Assert.That(html, Does.Contain("name=\"" + name + "\""), name);
                Assert.That(html, Does.Contain("type=\"password\"").And.Contain("autocomplete=\"current-password\""));
                Assert.That(html, Does.Not.Contain("remember").IgnoreCase);
                Assert.That(html, Does.Not.Contain("<script").IgnoreCase);
                Assert.That(html, Does.Not.Contain(Closed));
                Assert.That(Regex.Matches(html, "<input type=\"hidden\" name=\"next\" value=\"/account\">").Count, Is.EqualTo(1), "the default way on is the account page");
            }
        }

        [Test]
        public async Task TheFormTellsTheResidentToTypeThePasswordOnlyWhereTheAddressIsTheGridsOwn()
        {
            Start();

            (_, _, string html) = await OpenTheForm();

            Assert.That(html, Does.Contain("address in the browser is this grid's own"));
            Assert.That(html, Does.Contain("never on anything you are shown inside the virtual world"));
        }

        [Test]
        public async Task TheFormPageCarriesTheHeadersOfTheDesignAndOnAnHttpsGridTheHostCookie()
        {
            Start(settings => settings.PublicUrl = "https://grid.example");

            using (HttpResponseMessage page = await Get("/account/sign-in"))
            {
                Assert.That(Header(page, "Cache-Control"), Is.EqualTo("no-store"));
                Assert.That(Header(page, "X-Content-Type-Options"), Is.EqualTo("nosniff"));
                Assert.That(Header(page, "Referrer-Policy"), Is.EqualTo("same-origin"));
                Assert.That(Header(page, "X-Frame-Options"), Is.EqualTo("DENY"));
                Assert.That(Header(page, "Content-Security-Policy"), Is.EqualTo(PageSecurity.Policy));
                string setCookie = SetCookies(page).Single();
                Assert.That(setCookie, Does.StartWith("__Host-halcyon_form="));
                Assert.That(setCookie, Does.Contain("secure").IgnoreCase.And.Contain("httponly").IgnoreCase.And.Contain("samesite=strict").IgnoreCase);
            }
        }

        [Test]
        public async Task AHeadAsksNobodyAndSetsNothing()
        {
            Start();
            int before = m_service.AllCalls.Count;

            using (HttpResponseMessage head = await Get("/account/sign-in", method: HttpMethod.Head))
            {
                Assert.That((int)head.StatusCode, Is.EqualTo(200));
                Assert.That(SetCookies(head), Is.Empty);
            }
            Assert.That(m_service.AllCalls.Count, Is.EqualTo(before));
        }

        [Test]
        public async Task AGetReadsNothingFromTheQueryStringButTheReturnPageAndEchoesNothing()
        {
            Start();

            using (HttpResponseMessage page = await Get("/account/sign-in?first=Mallory&password=hunter2hunter2&form_token=zzz&step=yyy&code=123456"))
            {
                string html = await page.Content.ReadAsStringAsync();
                Assert.That(html, Does.Not.Contain("Mallory").And.Not.Contain("hunter2").And.Not.Contain("zzz").And.Not.Contain("yyy").And.Not.Contain("123456"));
                Assert.That(m_service.Calls, Is.Empty, "a GET with no cookie asks the user server nothing about anyone");
            }
        }

        // The first step

        [Test]
        public async Task TheRightNameAndPasswordSetExactlyOneSessionCookieAndRedirectToTheAccountPage()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage answer = await Post(Form(field), cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(303));
                Assert.That(Header(answer, "Location"), Is.EqualTo("../account"));
                string[] cookies = SetCookies(answer);
                Assert.That(cookies, Has.Length.EqualTo(1), "one cookie, and it is the session's");
                Assert.That(cookies[0], Does.StartWith("halcyon_session=").And.Contain("; Path=/").And.Contain("HttpOnly").And.Contain("SameSite=Strict"));
                Assert.That(cookies[0], Does.Contain("; Secure; "), "as the viewer's own cookie is when public_url is not an http address");
                Assert.That(Header(answer, "Cache-Control"), Is.EqualTo("no-store"));
                Assert.That(m_service.IsAlive(SessionOf(answer)), Is.True);
                Assert.That(await answer.Content.ReadAsStringAsync(), Is.Empty);
            }
        }

        [Test]
        public async Task OnAnHttpsGridAPageSessionsCookieIsHostPrefixedSecureAndHostOnly()
        {
            Start(settings => settings.PublicUrl = "https://grid.example");
            using (HttpResponseMessage page = await Get("/account/sign-in"))
            {
                (string cookie, string field, _) = Read(page, await page.Content.ReadAsStringAsync());
                using (HttpResponseMessage answer = await Post(Form(field), cookie.Replace("halcyon_form", "__Host-halcyon_form"), origin: "https://grid.example"))
                {
                    string set = SetCookies(answer).Single();
                    Assert.That(set, Does.StartWith("__Host-halcyon_session=").And.Contain("; Path=/; Secure; HttpOnly; SameSite=Strict"), "the prefix: no sibling sub-domain can plant it (review L6 of item C6)");
                    Assert.That(set, Does.Not.Contain("Domain"));
                    Assert.That(m_service.IsAlive(SessionOf(answer)), Is.True);
                }
            }
        }

        [Test]
        public async Task OnAnHttpGridAPageSessionsCookieKeepsThePlainNameBecauseThePrefixCannotBeHadThere()
        {
            Start(settings => settings.PublicUrl = "http://grid.example");
            (string cookie, string field, _) = await OpenTheForm();
            using (HttpResponseMessage answer = await Post(Form(field), cookie, origin: "http://grid.example"))
            {
                string set = SetCookies(answer).Single();
                Assert.That(set, Does.StartWith("halcyon_session=").And.Not.Contain("Secure"));
            }
        }

        [Test]
        public void TheViewersTokenSessionKeepsTheExactCookieTheViewerParsesWhateverThePageDoes()
        {
            Assert.That(SessionCookie.Header(new string('A', 43), true), Is.EqualTo("halcyon_session=" + new string('A', 43) + "; Path=/; Secure; HttpOnly; SameSite=Strict"));
        }

        [Test]
        public async Task ARequestWithBothCookiesIsReadByTheHostPrefixedOneAndThePlainOneIsIgnoredWhateverItHolds()
        {
            Start();
            string mine = m_service.NewSession().Session;
            string planted = m_service.NewSession().Session;
            string unknown = new string('E', 43);

            async Task<bool> SignedIn(string cookies)
            {
                using (HttpResponseMessage page = await Get("/help", cookies))
                    return (await page.Content.ReadAsStringAsync()).Contains("Signed in as");
            }

            Assert.That(await SignedIn("__Host-halcyon_session=" + mine), Is.True, "the page's own cookie is read");
            Assert.That(await SignedIn("halcyon_session=" + mine), Is.True, "and the viewer's plain one still is, when it is the only one");
            Assert.That(await SignedIn("__Host-halcyon_session=" + mine + "; halcyon_session=" + unknown), Is.True, "both: the prefixed one wins");
            Assert.That(await SignedIn("halcyon_session=" + planted + "; __Host-halcyon_session=" + unknown), Is.False, "a plain cookie that a sibling host planted does not take over from the prefixed one, even a good one, even when the prefixed one is not");
            Assert.That(await SignedIn("__Host-halcyon_session=" + unknown + "; halcyon_session=" + mine), Is.False, "the prefixed cookie decides: the plain one is no way round it");
            Assert.That(await SignedIn("__Host-halcyon_session=" + mine + "; __Host-halcyon_session=" + mine), Is.False, "the prefixed name twice is no session, as the plain name twice is");
            Assert.That(await SignedIn("__Host-halcyon_session=short; halcyon_session=" + mine), Is.False, "a prefixed cookie of the wrong shape is no session and the plain one is not read instead");
            Assert.That(await SignedIn("halcyon_session=" + mine + "; halcyon_session=" + mine), Is.False, "the plain name twice is no session");
        }

        [Test]
        public async Task SigningOutEndsTheSessionThatWasReadAndClearsWhicheverCookieIsSet()
        {
            Start();
            string session = m_service.NewSession().Session;
            string anti = Regex.Match(await GetBody("/help", "__Host-halcyon_session=" + session), "name=\"anti_forgery\" value=\"([A-Za-z0-9_-]+)\"").Groups[1].Value;

            using (HttpResponseMessage answer = await Post("anti_forgery=" + anti, "__Host-halcyon_session=" + session, path: "/account/sign-out"))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(303));
                string set = SetCookies(answer).Single();
                Assert.That(set, Does.StartWith("__Host-halcyon_session=;").And.Contain("Max-Age=0").And.Contain("; Secure; HttpOnly"));
            }
            Assert.That(m_service.IsAlive(session), Is.False);

            string both = m_service.NewSession().Session;
            string anti2 = Regex.Match(await GetBody("/help", "__Host-halcyon_session=" + both), "name=\"anti_forgery\" value=\"([A-Za-z0-9_-]+)\"").Groups[1].Value;
            using (HttpResponseMessage answer = await Post("anti_forgery=" + anti2, "__Host-halcyon_session=" + both + "; halcyon_session=" + new string('F', 43), path: "/account/sign-out"))
            {
                string[] set = SetCookies(answer);
                Assert.That(set, Has.Length.EqualTo(2), "both names are cleared when the request carried both");
                Assert.That(set.Any(c => c.StartsWith("__Host-halcyon_session=;")), Is.True);
                Assert.That(set.Any(c => c.StartsWith("halcyon_session=;")), Is.True);
            }
            Assert.That(m_service.IsAlive(both), Is.False);
        }

        private async Task<string> GetBody(string path, string cookie)
        {
            using (HttpResponseMessage page = await Get(path, cookie))
                return await page.Content.ReadAsStringAsync();
        }

        [Test]
        public async Task ANewSessionIsMadeForEverySignInWhateverCookieTheBrowserHeld()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();
            (string cookie2, string field2, _) = await OpenTheForm();
            string held = m_service.NewSession().Session;

            using (HttpResponseMessage first = await Post(Form(field), cookie + "; halcyon_session=" + held))
            using (HttpResponseMessage second = await Post(Form(field2), cookie2))
            {
                Assert.That(SessionOf(first), Is.Not.EqualTo(held), "no fixation: the value is the user server's, never the browser's");
                Assert.That(SessionOf(first), Is.Not.EqualTo(SessionOf(second)));
            }
        }

        [Test]
        public async Task EveryRefusalIsTheSameSentenceInTheSamePageWithNothingTypedEchoed()
        {
            Start();
            List<string> pages = new List<string>();
            foreach ((string first, string last, string password) in new[] { ("Alice", "Jones", "wrong password"), ("Nobody", "Here", Password), ("Alice", "Other", Password), ("", "", ""), (new string('a', 70), "Jones", Password) })
            {
                (string cookie, string field, _) = await OpenTheForm();
                using (HttpResponseMessage answer = await Post(Form(field, first, last, password), cookie))
                {
                    Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                    Assert.That(SessionOf(answer), Is.Null);
                    string html = await answer.Content.ReadAsStringAsync();
                    Assert.That(html, Does.Contain(Refused));
                    Assert.That(html, Does.Not.Contain("wrong password").And.Not.Contain("Nobody"));
                    pages.Add(WithoutToken(html));
                }
            }

            Assert.That(pages.Distinct().Count(), Is.EqualTo(1), "a visitor cannot tell one reason from another");
        }

        [Test]
        public async Task AFieldPastItsBoundIsRefusedWithTheSentenceAndTheUserServerIsNotAsked()
        {
            Start();
            foreach ((string first, string last, string password) in new[] { ("Alice", "Jones", new string('x', 300)), (new string('a', 65), "Jones", Password), ("Alice", new string('b', 65), Password), ("", "", Password), ("Alice", "Jones Smith", Password) })
            {
                (string cookie, string field, _) = await OpenTheForm();
                using (HttpResponseMessage answer = await Post(Form(field, first, last, password), cookie))
                {
                    Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                    Assert.That(SessionOf(answer), Is.Null);
                    Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain(Refused));
                }
            }

            {
                (string cookie, string field, _) = await OpenTheForm();
                string step = new string('A', 43);
                using (HttpResponseMessage answer = await Post(CodeForm(field, step, new string('1', 65)), cookie))
                {
                    Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                    Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain(Refused));
                }
            }

            Assert.That(m_service.SessionCalls("sign-in"), Is.Empty, "the user server was not asked for a value no resident types");
            Assert.That(m_service.SessionCalls("sign-in-code"), Is.Empty);
        }

        [Test]
        public async Task ASingleNameSignsInAsOneWord()
        {
            m_service.SignInAccount = ("Carol", String.Empty);
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage answer = await Post(Form(field, "Carol", String.Empty), cookie))
                Assert.That((int)answer.StatusCode, Is.EqualTo(303));
        }

        [Test]
        public async Task ThePasswordIsSentToTheAccountServiceAndNowhereElse()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage answer = await Post(Form(field, password: "secret-to-find 1"), cookie))
            {
                Assert.That(await answer.Content.ReadAsStringAsync(), Does.Not.Contain("secret-to-find"));
                Assert.That(String.Join("\n", answer.Headers.SelectMany(h => h.Value)), Does.Not.Contain("secret-to-find"));
            }

            AccountServiceCall call = m_service.SessionCalls("sign-in").Single();
            Assert.That(call.Authorization, Is.EqualTo("Bearer " + FakeAccountService.Token));
            Assert.That(call.Body, Does.Contain("secret-to-find 1").And.Contain("\"address\""));
        }

        [Test]
        public async Task AFailureToGetAnAnswerIsAnUnavailablePageWithNoCookie()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();
            m_service.SignInOverride = "garbage";

            using (HttpResponseMessage answer = await Post(Form(field), cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(503));
                Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain(Unavailable));
                Assert.That(SetCookies(answer), Is.Empty);
            }
        }

        [TestCase("{\"outcome\":\"ok\",\"session\":\"short\",\"anti_forgery\":\"short\"}")]
        [TestCase("{\"outcome\":\"ok\"}")]
        [TestCase("{\"outcome\":\"second_factor\",\"step\":\"not-a-step\"}")]
        [TestCase("{\"outcome\":\"welcome\"}")]
        public async Task AnAnswerThatIsNotWhatTheContractSaysIsNeverASessionOrAStep(string reply)
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();
            m_service.SignInOverride = reply;

            using (HttpResponseMessage answer = await Post(Form(field), cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(503));
                Assert.That(SetCookies(answer), Is.Empty);
            }
        }

        // The form is protected as the others are

        [Test]
        public async Task APostWithNoFormCookieOrTokenChangesNothingAndIsAskedOfNobody()
        {
            Start();

            using (HttpResponseMessage answer = await Post("first=Alice&last=Jones&password=" + Password))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));
                Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain(FormRefusal.Sentence));
                Assert.That(SetCookies(answer), Is.Empty);
            }
            Assert.That(m_service.SessionCalls("sign-in"), Is.Empty);
        }

        [Test]
        public async Task APostFromAnotherSiteOrWithAnOtherTokenIsRefusedWithTheOneSentence()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            foreach (HttpResponseMessage answer in new[]
            {
                await Post(Form(field), cookie, origin: "https://evil.example"),
                await Post(Form(field), cookie, origin: null),
                await Post(Form(field), cookie, origin: "null"),
                await Post(Form(field), cookie, fetchSite: "cross-site"),
                await Post(Form("AAAA" + field.Substring(4)), cookie),
                await Post(Form(field), "halcyon_form=" + new string('A', 43)),
            })
            {
                using (answer)
                {
                    Assert.That((int)answer.StatusCode, Is.EqualTo(400));
                    Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain(FormRefusal.Sentence));
                    Assert.That(SessionOf(answer), Is.Null);
                }
            }
            Assert.That(m_service.SessionCalls("sign-in"), Is.Empty);
        }

        [Test]
        public async Task ATokenMadeForAnotherFormIsNotThisFormsToken()
        {
            Start();
            FormTokens tokens = new FormTokens(FakeAccountService.Token, TimeProvider.System);
            FormIssue issue = tokens.Issue("signup");

            using (HttpResponseMessage answer = await Post(Form(issue.Field), "halcyon_form=" + issue.Cookie))
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));
            Assert.That(m_service.SessionCalls("sign-in"), Is.Empty);
        }

        [Test]
        public async Task AFieldSentTwiceIsNotTheFormThisPageMade()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage answer = await Post(Form(field) + "&password=another", cookie))
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));
            Assert.That(m_service.SessionCalls("sign-in"), Is.Empty);
        }

        // The second step

        [Test]
        public async Task AnAccountWithTwoFactorGetsTheCodeFormWithAStepAndNeverTheirPasswordAndTheCodeSignsIn()
        {
            m_service.SignInSecondFactor = true;
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            string step, cookie2, field2;
            using (HttpResponseMessage answer = await Post(Form(field), cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(SessionOf(answer), Is.Null, "no session until the code");
                string html = await answer.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain("name=\"code\"").And.Contain("autocomplete=\"one-time-code\""));
                Assert.That(html, Does.Not.Contain(Password).And.Not.Contain("name=\"password\""), "the second form holds no password");
                Assert.That(html, Does.Not.Contain(Refused), "the first answer is no refusal");
                Assert.That(SetCookies(answer), Is.Empty, "the second form keeps the browser's own form cookie: the step is bound to it");
                cookie2 = cookie;
                field2 = FieldIn(html);
                step = Regex.Match(html, "name=\"step\" value=\"([A-Za-z0-9_-]{43})\"").Groups[1].Value;
                Assert.That(step, Is.Not.Empty);
            }

            using (HttpResponseMessage signedIn = await Post(CodeForm(field2, step, FakeAccountService.RightCode), cookie2))
            {
                Assert.That((int)signedIn.StatusCode, Is.EqualTo(303));
                Assert.That(m_service.IsAlive(SessionOf(signedIn)), Is.True);
            }
        }

        [Test]
        public async Task AWrongCodeShowsTheCodeFormAgainWithTheOneSentenceAndTheThirdWrongCodeStartsOver()
        {
            m_service.SignInSecondFactor = true;
            Start();
            (string cookie, string field, _) = await OpenTheForm();
            string html;
            using (HttpResponseMessage answer = await Post(Form(field), cookie))
            {
                html = await answer.Content.ReadAsStringAsync();
                field = FieldIn(html);
            }

            for (int tries = 0; tries < 2; tries++)
            {
                string step = Regex.Match(html, "name=\"step\" value=\"([A-Za-z0-9_-]{43})\"").Groups[1].Value;
                using (HttpResponseMessage wrong = await Post(CodeForm(field, step, "000000"), cookie))
                {
                    Assert.That((int)wrong.StatusCode, Is.EqualTo(200));
                    html = await wrong.Content.ReadAsStringAsync();
                    Assert.That(html, Does.Contain(Refused).And.Contain("name=\"code\""));
                    Assert.That(SessionOf(wrong), Is.Null);
                    field = FieldIn(html);
                }
            }

            string last = Regex.Match(html, "name=\"step\" value=\"([A-Za-z0-9_-]{43})\"").Groups[1].Value;
            using (HttpResponseMessage third = await Post(CodeForm(field, last, "000000"), cookie))
            {
                string again = await third.Content.ReadAsStringAsync();
                Assert.That(again, Does.Contain(Refused).And.Contain("name=\"password\""), "the chain is over: the first form again");
                Assert.That(again, Does.Not.Contain("name=\"step\""));
            }
        }

        [Test]
        public async Task AStepCarriedToAnotherBrowserIsRefusedAndItsBindingIsTheHashOfTheFormCookieAndNotTheCookie()
        {
            m_service.SignInSecondFactor = true;
            Start();
            (string cookie, string field, _) = await OpenTheForm();
            string step;
            using (HttpResponseMessage answer = await Post(Form(field), cookie))
                step = Regex.Match(await answer.Content.ReadAsStringAsync(), "name=\"step\" value=\"([A-Za-z0-9_-]{43})\"").Groups[1].Value;

            string bound = JsonDocumentOf(m_service.SessionCalls("sign-in").Single().Body, "bind");
            Assert.That(bound, Is.EqualTo(SignInEndpoints.Binding(cookie.Substring("halcyon_form=".Length))));
            Assert.That(bound, Does.Not.Contain(cookie.Substring("halcyon_form=".Length)));

            // Another browser: its own form (cookie and token), the right code, and the first browser's step.
            (string other, string otherField, _) = await OpenTheForm();
            using (HttpResponseMessage answer = await Post(CodeForm(otherField, step, FakeAccountService.RightCode), other))
            {
                string html = await answer.Content.ReadAsStringAsync();
                Assert.That(SessionOf(answer), Is.Null, "the right code does not help with a step that was given to another browser");
                Assert.That(html, Does.Contain(Refused).And.Contain("name=\"password\""));
            }

            // The step is spent by the try: the first browser cannot use it either, and starts again.
            string fresh;
            (string cookie2, string field2, _) = await OpenTheForm();
            using (HttpResponseMessage answer = await Post(Form(field2), cookie2))
                fresh = Regex.Match(await answer.Content.ReadAsStringAsync(), "name=\"step\" value=\"([A-Za-z0-9_-]{43})\"").Groups[1].Value;
            using (HttpResponseMessage answer = await Post(CodeForm(field2, fresh, FakeAccountService.RightCode), cookie2))
                Assert.That((int)answer.StatusCode, Is.EqualTo(303), "the browser that was given a step takes it");
        }

        private static string JsonDocumentOf(string body, string name)
        {
            using (System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(body))
                return document.RootElement.GetProperty(name).GetString();
        }

        [Test]
        public async Task AStepThatIsMadeUpOrUsedIsTheOneSentenceAndTheFirstForm()
        {
            m_service.SignInSecondFactor = true;
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage answer = await Post(CodeForm(field, new string('A', 43), FakeAccountService.RightCode), cookie))
            {
                string html = await answer.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain(Refused).And.Contain("name=\"password\""));
                Assert.That(SessionOf(answer), Is.Null);
            }
        }

        // Where it leads

        [Test]
        public async Task TheReturnPageIsCarriedInTheFormAndTheSignInGoesThere()
        {
            Start();
            using (HttpResponseMessage page = await Get("/account/sign-in?next=%2Fterms"))
            {
                string html = await page.Content.ReadAsStringAsync();
                (string cookie, string field, _) = Read(page, html);
                Assert.That(html, Does.Contain("<input type=\"hidden\" name=\"next\" value=\"/terms\">"));

                using (HttpResponseMessage answer = await Post(Form(field, next: "/terms"), cookie))
                {
                    Assert.That((int)answer.StatusCode, Is.EqualTo(303));
                    Assert.That(Header(answer, "Location"), Is.EqualTo("../terms"));
                }
            }
        }

        [TestCase("/splash", "../splash")]
        [TestCase("/terms", "../terms")]
        [TestCase("/about", "../about")]
        [TestCase("/help", "../help")]
        [TestCase("/destinations", "../destinations")]
        [TestCase("/status", "../status")]
        [TestCase("/signup", "../signup")]
        [TestCase("/password-reset", "../password-reset")]
        [TestCase("/account", "../account")]
        public async Task EveryPageOfTheirOwnIsAReturnPage(string next, string location)
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage answer = await Post(Form(field, next: next), cookie))
                Assert.That(Header(answer, "Location"), Is.EqualTo(location));
        }

        [TestCase("//evil.example/")]
        [TestCase("//evil.example")]
        [TestCase("/\\evil.example")]
        [TestCase("/\\\\evil.example")]
        [TestCase("https://evil.example/")]
        [TestCase("http://evil.example")]
        [TestCase("evil.example")]
        [TestCase("javascript:alert(1)")]
        [TestCase("data:text/html,<script>alert(1)</script>")]
        [TestCase("/terms?x=1")]
        [TestCase("/terms#x")]
        [TestCase("/terms/")]
        [TestCase("/Terms")]
        [TestCase("/terms%0d%0aSet-Cookie:x=y")]
        [TestCase("/terms\r\nSet-Cookie: x=y")]
        [TestCase("/terms\t")]
        [TestCase(" /terms")]
        [TestCase("/%2e%2e/evil")]
        [TestCase("/account/../evil")]
        [TestCase("/account/sign-out")]
        [TestCase("/account/password")]
        [TestCase("/session")]
        [TestCase("/gridpages/v1/service")]
        [TestCase("\" onfocus=\"alert(1)")]
        [TestCase("")]
        public async Task AnythingElseAsAReturnPageIsTheAccountPageAndIsNeverPrintedOrRedirectedTo(string next)
        {
            Start();
            string query = Uri.EscapeDataString(next);
            using (HttpResponseMessage page = await Get("/account/sign-in?next=" + query))
            {
                string html = await page.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain("<input type=\"hidden\" name=\"next\" value=\"/account\">"));
                if (next.Length > 0)
                    Assert.That(html.Replace("href=\"../terms\"", "href=\"\""), Does.Not.Contain(next.Trim()).And.Not.Contain(WebUtilityEncode(next)), "what was sent is not printed (the layout's own link to the terms page is not it)");
                (string cookie, string field, _) = Read(page, html);

                using (HttpResponseMessage answer = await Post(Form(field, next: next), cookie))
                {
                    Assert.That((int)answer.StatusCode, Is.EqualTo(303));
                    Assert.That(Header(answer, "Location"), Is.EqualTo("../account"));
                }
            }
        }

        private static string WebUtilityEncode(string text)
        {
            return System.Net.WebUtility.HtmlEncode(text);
        }

        [Test]
        public async Task AReturnPageGivenTwiceIsTheAccountPageInTheQueryAndARefusedFormInThePost()
        {
            Start();
            using (HttpResponseMessage page = await Get("/account/sign-in?next=%2Fterms&next=%2Fhelp"))
                Assert.That(await page.Content.ReadAsStringAsync(), Does.Contain("name=\"next\" value=\"/account\""));

            (string cookie, string field, _) = await OpenTheForm();
            using (HttpResponseMessage answer = await Post(Form(field, next: "/terms") + "&next=" + Uri.EscapeDataString("/help"), cookie))
                Assert.That((int)answer.StatusCode, Is.EqualTo(400), "a field sent twice is not the form this page made");
            Assert.That(m_service.SessionCalls("sign-in"), Is.Empty);
        }

        [Test]
        public async Task AReturnPageThatIsLeftOutIsTheAccountPage()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage answer = await Post(Form(field), cookie))
                Assert.That(Header(answer, "Location"), Is.EqualTo("../account"));
        }

        // A visitor who is signed in already

        [Test]
        public async Task AVisitorWithAGoodSessionOfEitherKindIsTakenStraightToThePageAskedForAndGetsNoForm()
        {
            Start();
            (string session, _) = m_service.NewSession();

            using (HttpResponseMessage answer = await Get("/account/sign-in?next=%2Fhelp", "halcyon_session=" + session))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(303));
                Assert.That(Header(answer, "Location"), Is.EqualTo("../help"));
                Assert.That(SetCookies(answer), Is.Empty);
            }
            using (HttpResponseMessage answer = await Get("/account/sign-in", "halcyon_session=" + session))
                Assert.That(Header(answer, "Location"), Is.EqualTo("../account"));
        }

        [Test]
        public async Task ACookieThatIsNoSessionGetsTheForm()
        {
            Start();

            using (HttpResponseMessage answer = await Get("/account/sign-in", "halcyon_session=" + new string('A', 43)))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain("name=\"password\""));
            }
        }

        // The layout

        [Test]
        public async Task EveryPublicPageHasTheSignInLinkWithItsOwnReturnPageAndStaysCacheable()
        {
            Start();

            foreach (string page in new[] { "splash", "terms", "about", "help", "destinations", "status" })
            {
                using (HttpResponseMessage answer = await Get("/" + page))
                {
                    string html = await answer.Content.ReadAsStringAsync();
                    Assert.That(html, Does.Contain("<a href=\"account/sign-in?next=%2F" + page + "\">Sign in</a>"), page);
                    Assert.That(Header(answer, "Cache-Control"), Does.StartWith("public, max-age="), page);
                    Assert.That(Header(answer, "Vary"), Is.EqualTo("Cookie"), page + ": what a cache stores for one cookie is not for another");
                    Assert.That(html, Does.Not.Contain("Signed in as"));
                }
            }
        }

        [Test]
        public async Task APublicPageWithNoCookieCostsNoSessionCheckAndTheSwitchIsAskedAtMostOnceInTheWindow()
        {
            Start();

            for (int i = 0; i < 4; i++)
            {
                using (HttpResponseMessage answer = await Get("/terms"))
                    Assert.That((int)answer.StatusCode, Is.EqualTo(200));
            }

            Assert.That(m_service.SessionCalls("check"), Is.Empty);
            Assert.That(m_service.OptionsCalls, Has.Count.EqualTo(1), "one question about nobody for the window, not one for each page");
            Assert.That(m_service.OptionsCalls[0].Body, Is.EqualTo("{}"), "and it holds nothing about a visitor");
        }

        [Test]
        public async Task ACookieOfTheWrongShapeCostsNoCheckAndGetsTheLink()
        {
            Start();

            using (HttpResponseMessage answer = await Get("/terms", "halcyon_session=short"))
                Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain(">Sign in</a>"));
            Assert.That(m_service.SessionCalls("check"), Is.Empty);
        }

        [Test]
        public async Task ACookieThatIsNoSessionCostsOneCheckAndGetsTheLinkAndTheSamePageForEveryVisitor()
        {
            Start();
            string anonymous;
            using (HttpResponseMessage answer = await Get("/terms"))
                anonymous = await answer.Content.ReadAsStringAsync();

            using (HttpResponseMessage answer = await Get("/terms", "halcyon_session=" + new string('B', 43)))
            {
                Assert.That(await answer.Content.ReadAsStringAsync(), Is.EqualTo(anonymous));
                Assert.That(Header(answer, "Cache-Control"), Does.StartWith("public, max-age="));
            }
            Assert.That(m_service.SessionCalls("check"), Has.Count.EqualTo(1));
        }

        [Test]
        public async Task AVisitorWithAGoodSessionSeesTheirNameAndTheSignOutButtonAndThePageIsNotStored()
        {
            m_service.SessionName = "<b>Alice</b> Jones";
            Start();
            (string session, string anti) = m_service.NewSession();

            foreach (string page in new[] { "/terms", "/status", "/signup" })
            {
                using (HttpResponseMessage answer = await Get(page, "halcyon_session=" + session))
                {
                    string html = await answer.Content.ReadAsStringAsync();
                    Assert.That(html, Does.Contain("Signed in as <strong>&lt;b&gt;Alice&lt;/b&gt; Jones</strong>"), page + ": the name is escaped");
                    Assert.That(html, Does.Contain("<form method=\"post\" action=\"account/sign-out\">"));
                    Assert.That(html, Does.Contain("name=\"anti_forgery\" value=\"" + anti + "\""));
                    Assert.That(html, Does.Not.Contain(">Sign in</a>"));
                    Assert.That(Header(answer, "Cache-Control"), Is.EqualTo("no-store"), page);
                }
            }
        }

        [Test]
        public async Task TheSignOutButtonOfTheLayoutSignsOutAPageSession()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();
            string session;
            using (HttpResponseMessage answer = await Post(Form(field), cookie))
                session = SessionOf(answer);
            string anti;
            using (HttpResponseMessage page = await Get("/help", "halcyon_session=" + session))
                anti = Regex.Match(await page.Content.ReadAsStringAsync(), "name=\"anti_forgery\" value=\"([A-Za-z0-9_-]+)\"").Groups[1].Value;

            using (HttpResponseMessage answer = await Post("anti_forgery=" + anti, "halcyon_session=" + session, path: "/account/sign-out"))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(303));
                Assert.That(SetCookies(answer).Single(), Does.StartWith("halcyon_session=;"));
            }
            Assert.That(m_service.IsAlive(session), Is.False);
        }

        [Test]
        public async Task TheSignUpAndPasswordResetPagesHaveTheLinkToo()
        {
            Start();
            foreach (string path in new[] { "/signup", "/password-reset" })
            {
                using (HttpResponseMessage answer = await Get(path))
                    Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain("<a href=\"account/sign-in?next=%2F" + path.TrimStart('/') + "\">Sign in</a>"), path);
            }
        }

        [Test]
        public async Task TheLinkOfAPageBelowTheRootGoesUpToTheForm()
        {
            Start();
            using (HttpResponseMessage answer = await Get("/signup/status"))
                Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain("<a href=\"../account/sign-in\">Sign in</a>"));
        }

        [Test]
        public async Task TheSignInFormItselfHasNoSignInLink()
        {
            Start();
            (_, _, string html) = await OpenTheForm();

            Assert.That(html, Does.Not.Contain(">Sign in</a>"));
        }

        [Test]
        public async Task WithTheSwitchOffNoPageHasALinkAVaryHeaderOrAnyCallAndThePlainPageIsAsItWas()
        {
            m_service.SignInOn = false;
            Start();

            foreach (string page in new[] { "/splash", "/terms", "/help", "/status", "/destinations" })
            {
                using (HttpResponseMessage answer = await Get(page, "halcyon_session=" + new string('C', 43)))
                {
                    string html = await answer.Content.ReadAsStringAsync();
                    Assert.That(html, Does.Not.Contain("account/sign-in").And.Not.Contain("Signed in").And.Not.Contain(">Sign in</a>"), page);
                    Assert.That(html, Does.Contain("<main>\n<"), page + ": the layout is what it was");
                    Assert.That(Header(answer, "Vary"), Is.Null, page);
                    Assert.That(Header(answer, "Cache-Control"), Does.StartWith("public, max-age="), page);
                }
            }
            Assert.That(m_service.SessionCalls("check"), Is.Empty, "with the switch off a cookie costs no check on a public page");

            using (HttpResponseMessage plain = await Get("/account"))
            {
                string html = await plain.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain("<p>This page is for residents who are signed in. Log in to the grid with your viewer and open this page in the viewer's built-in browser.</p>"));
                Assert.That(html, Does.Not.Contain("account/sign-in"));
            }
        }

        [Test]
        public async Task TheSameWordsOnThePublicPagesWithTheSwitchOffAsWithNoSignInRoutesAtAll()
        {
            m_service.SignInOn = false;
            Start();
            string off;
            using (HttpResponseMessage answer = await Get("/terms"))
                off = await answer.Content.ReadAsStringAsync();
            m_app.Dispose();
            m_service.SignInRoutes = false;
            Start();

            using (HttpResponseMessage answer = await Get("/terms"))
                Assert.That(await answer.Content.ReadAsStringAsync(), Is.EqualTo(off));
        }

        [Test]
        public async Task ThePlainAccountPagePointsAtTheFormWithTheSwitchOnForEveryVisitorWithNoSessionAlike()
        {
            Start();
            string noCookie;
            using (HttpResponseMessage answer = await Get("/account"))
            {
                noCookie = await answer.Content.ReadAsStringAsync();
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(noCookie, Does.Contain("<a href=\"account/sign-in?next=%2Faccount\">Sign in</a>"));
                Assert.That(noCookie, Does.Not.Contain("open this page in the viewer"));
                Assert.That(Header(answer, "Cache-Control"), Is.EqualTo("no-store"));
            }

            using (HttpResponseMessage answer = await Get("/account", "halcyon_session=" + new string('D', 43)))
                Assert.That(await answer.Content.ReadAsStringAsync(), Is.EqualTo(noCookie), "the same bytes whatever the reason");
        }

        [Test]
        public async Task ASessionOfEitherKindHasTheSameAccountPage()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();
            string session;
            using (HttpResponseMessage answer = await Post(Form(field), cookie))
                session = SessionOf(answer);

            using (HttpResponseMessage account = await Get("/account", "halcyon_session=" + session))
                Assert.That(await account.Content.ReadAsStringAsync(), Does.Contain("You are signed in as <strong>Alice Jones</strong>"));
        }

        // One Name field, read as the viewer's login reads it (brief 123 item C7)

        [Test]
        public async Task TheFormAsksForTheNameInOneFieldAndHasNoFirstOrLastField()
        {
            Start();

            (_, _, string html) = await OpenTheForm();

            string[] names = Regex.Matches(html, "<input [^>]*name=\"([a-z0-9_]+)\"").Select(m => m.Groups[1].Value).ToArray();
            Assert.That(names, Is.EquivalentTo(new[] { "form_token", "next", "name", "password" }));
            Assert.That(html, Does.Contain("<label for=\"name\">Name</label>"));
            Assert.That(html, Does.Not.Contain("First name").And.Not.Contain("Last name"));
        }

        [TestCase("Alice Jones", "Alice", "Jones")]
        [TestCase("alice.jones", "alice", "jones")]
        [TestCase("  Alice   Jones  ", "Alice", "Jones")]
        [TestCase("Alice.Jones", "Alice", "Jones")]
        [TestCase("Carol", "Carol", "Resident")]
        [TestCase("  carol ", "carol", "Resident")]
        [TestCase("First_Last", "First_Last", "Resident")]
        public async Task ANameTypedInTheOneFieldReachesTheUserServerAsFirstAndLastAsTheLoginReadsIt(string typed, string first, string last)
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage answer = await Post("form_token=" + field + "&name=" + Uri.EscapeDataString(typed) + "&password=" + Uri.EscapeDataString(Password), cookie))
                Assert.That((int)answer.StatusCode, Is.AnyOf(200, 303));

            System.Text.Json.JsonElement body = System.Text.Json.JsonDocument.Parse(m_service.SessionCalls("sign-in").Single().Body).RootElement;
            Assert.That((body.GetProperty("first").GetString(), body.GetProperty("last").GetString()), Is.EqualTo((first, last)));
        }

        [Test]
        public async Task ACarolTypedAsOneWordSignsInAndTheOldFirstAndLastFieldsAreNoLongerRead()
        {
            m_service.SignInAccount = ("Carol", "Resident");
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage old = await Post("form_token=" + field + "&first=Carol&last=&password=" + Uri.EscapeDataString(Password), cookie))
            {
                Assert.That((int)old.StatusCode, Is.EqualTo(200));
                Assert.That(await old.Content.ReadAsStringAsync(), Does.Contain(Refused), "the fields of an older form are read as no name");
            }
            Assert.That(m_service.SessionCalls("sign-in"), Is.Empty);
            (string cookie2, string field2, _) = await OpenTheForm();
            using (HttpResponseMessage answer = await Post("form_token=" + field2 + "&name=Carol&password=" + Uri.EscapeDataString(Password), cookie2))
                Assert.That((int)answer.StatusCode, Is.EqualTo(303));
        }

        [TestCase("a@b")]
        [TestCase("alice@grid.example")]
        [TestCase("Alice Jones Smith")]
        [TestCase("Alice Jones.Smith Jr")]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase(".Jones")]
        public async Task WhatIsNoNameGetsTheOneSentenceAsAnyWrongNameDoesAndTheUserServerIsNotAsked(string typed)
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();
            string refused;
            using (HttpResponseMessage answer = await Post("form_token=" + field + "&name=" + Uri.EscapeDataString(typed) + "&password=" + Uri.EscapeDataString(Password), cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(SessionOf(answer), Is.Null);
                refused = await answer.Content.ReadAsStringAsync();
                Assert.That(refused, Does.Contain(Refused));
            }
            (string cookie2, string field2, _) = await OpenTheForm();
            using (HttpResponseMessage wrong = await Post(Form(field2, password: "wrong password"), cookie2))
                Assert.That(WithoutToken(refused), Is.EqualTo(WithoutToken(await wrong.Content.ReadAsStringAsync())), "the same page as a wrong password");

            Assert.That(m_service.SessionCalls("sign-in").Count, Is.EqualTo(1), "only the wrong password was asked");
        }

        [Test]
        public async Task ANameWithAnUnderscoreIsNeverSplitThereAndANameTheUserServerDoesNotKnowIsRefusedAsAnyWrongOneIs()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage answer = await Post("form_token=" + field + "&name=Alice_Jones&password=" + Uri.EscapeDataString(Password), cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain(Refused));
            }
            System.Text.Json.JsonElement body = System.Text.Json.JsonDocument.Parse(m_service.SessionCalls("sign-in").Single().Body).RootElement;
            Assert.That((body.GetProperty("first").GetString(), body.GetProperty("last").GetString()), Is.EqualTo(("Alice_Jones", "Resident")), "Firestorm takes an underscore as a separator only on Second Life");
        }
    }
}
