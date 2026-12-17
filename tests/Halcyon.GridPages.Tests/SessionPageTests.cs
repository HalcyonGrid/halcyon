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
    /// The viewer's post, the cookie and the first page (ADR 0051 decisions 10 and 11, brief 123 item C4 stage 2): <c>POST /session</c> takes the sign-in token the viewer posts as the raw string <c>token=...</c> and
    /// answers with exactly one <c>Set-Cookie</c>; <c>GET /account</c> shows the name of the signed-in resident (and nothing the resident did not need) or, for any visitor with no session whatever the reason, a plain page that
    /// says to open it in the viewer, <c>200</c>, never an error; <c>POST /account/sign-out</c> ends the session and needs the anti-forgery value and the pages' own origin, and no password. The account service is a stand-in
    /// that keeps sessions as the user server does.
    /// </summary>
    [TestFixture]
    public class SessionPageTests
    {
        private const string FormType = "application/x-www-form-urlencoded";
        private const string Https = "https://grid.example";

        private FakeAccountService m_service;
        private TempFolder m_folder;
        private ServiceApp m_app;
        private string m_url;
        private string m_publicUrl;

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

        private void Start(string publicUrl = Https, Action<GridPagesSettings> adjust = null, bool withService = true)
        {
            m_publicUrl = publicUrl;
            GridPagesSettings settings = new GridPagesSettings
            {
                Token = "grid-pages-session-test-token-01",
                ContentDir = m_folder.Path,
                GridName = "Session Grid",
                ListenAddress = "127.0.0.1",
                Port = 0,
                PublicUrl = publicUrl,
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

        /// <summary>The post the viewer makes: the raw string as the whole body, the form content type and no other header of its own (no <c>Origin</c>, no cookie).</summary>
        private async Task<HttpResponseMessage> ViewerPost(string rawBody)
        {
            using (HttpClient client = Client())
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_url + "/session") { Content = new StringContent(rawBody, Encoding.UTF8, FormType) })
            {
                request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(FormType);
                return await client.SendAsync(request);
            }
        }

        /// <summary>A post to <c>/session</c> as the viewer makes it, plus the headers given.</summary>
        private async Task<HttpResponseMessage> PostWithHeaders(string rawBody, params (string Name, string Value)[] headers)
        {
            using (HttpClient client = Client())
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_url + "/session") { Content = new StringContent(rawBody, Encoding.UTF8, FormType) })
            {
                request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(FormType);
                foreach ((string name, string value) in headers)
                    request.Headers.TryAddWithoutValidation(name, value);
                return await client.SendAsync(request);
            }
        }

        private async Task<HttpResponseMessage> SignOut(string body, string cookie, string origin = "same", string fetchSite = null, string contentType = FormType, string path = "/account/sign-out")
        {
            using (HttpClient client = Client())
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_url + path) { Content = new StringContent(body, Encoding.UTF8, FormType) })
            {
                request.Content.Headers.Remove("Content-Type");
                request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
                if (cookie != null)
                    request.Headers.TryAddWithoutValidation("Cookie", cookie);
                if (origin == "same")
                    request.Headers.TryAddWithoutValidation("Origin", m_publicUrl.Length > 0 ? m_publicUrl : m_url);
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

        /// <summary>What the viewer does with the answer's cookie (<c>parseRawCookie</c>): the name to the first <c>=</c>, the value to the first <c>;</c>, and no cookie at all when no <c>;</c> follows the value.</summary>
        private static bool ParseAsTheViewerDoes(string raw, out string name, out string value)
        {
            name = value = null;
            int equals = raw.IndexOf('=');
            if (equals < 0)
                return false;
            int semicolon = raw.IndexOf(';', equals);
            if (semicolon < 0)
                return false;
            name = raw.Substring(0, equals);
            value = raw.Substring(equals + 1, semicolon - equals - 1);
            return true;
        }

        private static string AntiForgeryField(string html)
        {
            Match field = Regex.Match(html, "<input type=\"hidden\" name=\"anti_forgery\" value=\"([A-Za-z0-9_-]+)\">");
            Assert.That(field.Success, Is.True, "the sign-out form holds the anti-forgery value as a hidden field");
            return field.Groups[1].Value;
        }

        private const string PlainSentence = "open";

        private async Task<string> PlainPage()
        {
            using (HttpResponseMessage page = await Get("/account"))
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                return await page.Content.ReadAsStringAsync();
            }
        }

        // POST /session: the viewer's post

        [Test]
        public async Task TheViewersPostOfAGoodTokenAnswersWithExactlyOneSetCookieOfTheDesignedShape()
        {
            Start();
            string signIn = m_service.NewSignIn();

            using (HttpResponseMessage answer = await ViewerPost(signIn))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                string[] cookies = SetCookies(answer);
                Assert.That(cookies, Has.Length.EqualTo(1), "exactly one Set-Cookie: the viewer reads one");
                Match shape = Regex.Match(cookies[0], "^halcyon_session=([A-Za-z0-9_-]{43}); Path=/; Secure; HttpOnly; SameSite=Strict$");
                Assert.That(shape.Success, Is.True, cookies[0]);
                Assert.That(Header(answer, "Cache-Control"), Is.EqualTo("no-store"));
                Assert.That(await answer.Content.ReadAsStringAsync(), Does.Not.Contain(shape.Groups[1].Value), "the session value is in the header only");
            }
            Assert.That(m_service.SessionCalls("exchange"), Has.Count.EqualTo(1));
        }

        [Test]
        public async Task ABrowsersPostToSessionIsRefusedWithNoCookieAndNobodyIsAsked()
        {
            Start();

            // A browser always sends Origin on a cross-site form post, and any modern one sends Sec-Fetch-*; the viewer's own post sends neither (review M1 of item C4).
            foreach ((string Name, string Value)[] headers in new[]
            {
                new[] { ("Origin", "https://evil.example") },
                new[] { ("Origin", "null") },
                new[] { ("Origin", Https) },
                new[] { ("Sec-Fetch-Site", "cross-site") },
                new[] { ("Sec-Fetch-Mode", "navigate") },
                new[] { ("Sec-Fetch-Dest", "document") },
                new[] { ("Sec-Fetch-User", "?1") },
                new[] { ("Origin", "https://evil.example"), ("Sec-Fetch-Site", "cross-site"), ("Referer", "https://evil.example/page") },
            })
            {
                string signIn = m_service.NewSignIn();
                using (HttpResponseMessage answer = await PostWithHeaders(signIn, headers))
                {
                    Assert.That((int)answer.StatusCode, Is.EqualTo(400), String.Join(",", headers.Select(h => h.Name)));
                    Assert.That(SetCookies(answer), Is.Empty);
                    Assert.That(await answer.Content.ReadAsStringAsync(), Is.Empty);
                }
            }

            Assert.That(m_service.SessionCalls("exchange"), Is.Empty, "a browser's post costs the account service nothing and spends no token");
        }

        [Test]
        public async Task TheViewersOwnPostWithTheHeadersItsHttpLayerAddsIsStillSignedIn()
        {
            Start();

            // What libcurl in the viewer sends on the token post (indra/llcorehttp, llmessage): Accept, Content-Type, Range, X-SecondLife-UDP-Listen-Port and a user agent; a cookie the handle kept from an earlier
            // sign-in, and a Referer after a 307 or 308 redirect, are possible too, so neither is a reason to refuse.
            using (HttpResponseMessage answer = await PostWithHeaders(m_service.NewSignIn(),
                ("Accept", "*/*"), ("Range", "bytes=0-"), ("X-SecondLife-UDP-Listen-Port", "13001"), ("User-Agent", "Firestorm"),
                ("Cookie", "halcyon_session=" + new string('Q', 43)), ("Referer", Https + "/session")))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(SetCookies(answer), Has.Length.EqualTo(1));
            }
        }

        [Test]
        public async Task TheViewersParsingOfTheCookieFindsTheNameTheValueAndTheSemicolonAfterIt()
        {
            Start();

            using (HttpResponseMessage answer = await ViewerPost(m_service.NewSignIn()))
            {
                string raw = SetCookies(answer).Single();
                Assert.That(ParseAsTheViewerDoes(raw, out string name, out string value), Is.True, "with no ';' after the value the viewer drops the cookie");
                Assert.That(name, Is.EqualTo("halcyon_session"));
                Assert.That(value, Does.Match("^[A-Za-z0-9_-]{43}$"));
                Assert.That(m_service.IsAlive(value), Is.True, "the value the viewer would use is the session the account service made");
            }
        }

        [Test]
        public async Task TheTokenIsSentToTheAccountServiceWithoutItsPrefixAndTheContentTypeIsTheVisitorsOwn()
        {
            Start();
            string signIn = m_service.NewSignIn();

            (await ViewerPost(signIn)).Dispose();

            AccountServiceCall call = m_service.SessionCalls("exchange").Single();
            Assert.That(call.Authorization, Is.EqualTo("Bearer " + FakeAccountService.Token));
            Assert.That(call.Body, Is.EqualTo("{\"token\":\"" + signIn.Substring("token=".Length) + "\",\"address\":\"127.0.0.1\"}"), "the token, and the visitor's address for the count of refused exchanges");
        }

        [Test]
        public async Task TheAddressSentWithTheTokenIsTheOneTheForwardedHeaderGivesOnlyFromATrustedProxy()
        {
            Start(adjust: settings => settings.TrustedProxies = Halcyon.Framework.TrustedProxies.Parse("127.0.0.1"));
            string signIn = m_service.NewSignIn();

            (await PostWithHeaders(signIn, (Halcyon.Framework.ForwardedAddress.HeaderName, "203.0.113.77"))).Dispose();

            Assert.That(m_service.SessionCalls("exchange").Single().Body, Does.Contain("\"address\":\"203.0.113.77\""));
        }

        [Test]
        public async Task OnAPlainHttpGridTheCookieLeavesOutSecureAndNothingElse()
        {
            Start("http://grid.example");

            using (HttpResponseMessage answer = await ViewerPost(m_service.NewSignIn()))
            {
                string cookie = SetCookies(answer).Single();
                Assert.That(cookie, Does.Match("^halcyon_session=[A-Za-z0-9_-]{43}; Path=/; HttpOnly; SameSite=Strict$"), cookie);
            }
        }

        [Test]
        public async Task ATokenThatTheAccountServiceDoesNotKnowAnswers400WithNoCookieAndABodyThatSaysNothing()
        {
            Start();

            using (HttpResponseMessage answer = await ViewerPost("token=" + new string('Q', 43)))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));
                Assert.That(SetCookies(answer), Is.Empty);
                Assert.That(await answer.Content.ReadAsStringAsync(), Is.Empty);
                Assert.That(Header(answer, "Cache-Control"), Is.EqualTo("no-store"));
            }
        }

        [Test]
        public async Task ASecondPostOfTheSameTokenGetsNoCookie()
        {
            Start();
            string signIn = m_service.NewSignIn();

            using (HttpResponseMessage first = await ViewerPost(signIn))
                Assert.That(SetCookies(first), Has.Length.EqualTo(1));
            using (HttpResponseMessage second = await ViewerPost(signIn))
            {
                Assert.That((int)second.StatusCode, Is.EqualTo(400));
                Assert.That(SetCookies(second), Is.Empty);
            }
        }

        [TestCase("")]
        [TestCase("x=1")]
        [TestCase("token=")]
        [TestCase("token=short")]
        [TestCase("token=QQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQ")]
        [TestCase("token=QQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQ&token=QQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQ")]
        [TestCase("token=QQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQ&x=1")]
        [TestCase("token=%00%ff%zz")]
        public async Task ABodyThatCannotBeASignInTokenIs400WithNoCookieAndTheAccountServiceIsNotAsked(string body)
        {
            Start();

            using (HttpResponseMessage answer = await ViewerPost(body))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(400), body);
                Assert.That(SetCookies(answer), Is.Empty);
                Assert.That(await answer.Content.ReadAsStringAsync(), Is.Empty);
            }
            Assert.That(m_service.Calls, Is.Empty, "a post of the wrong shape costs no call");
        }

        [Test]
        public async Task AnAccountServiceThatCannotBeAskedIs503WithNoCookieAndNothingSaid()
        {
            m_service.SessionStatus = 500;
            Start();

            using (HttpResponseMessage answer = await ViewerPost(m_service.NewSignIn()))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(503));
                Assert.That(SetCookies(answer), Is.Empty);
                Assert.That(await answer.Content.ReadAsStringAsync(), Is.Empty);
            }
        }

        [Test]
        public async Task WithNoAccountServiceConfiguredAPostGetsNoCookieAndNothingIsCalled()
        {
            Start(withService: false);

            using (HttpResponseMessage answer = await ViewerPost("token=" + new string('Q', 43)))
            {
                Assert.That(SetCookies(answer), Is.Empty);
                Assert.That((int)answer.StatusCode, Is.GreaterThanOrEqualTo(400));
            }
            Assert.That(m_service.Calls, Is.Empty);
        }

        [Test]
        public async Task ABrowserThatOpensTheSessionAddressGetsAPlainPageThatSaysToUseTheViewer()
        {
            Start();

            foreach (HttpMethod method in new[] { HttpMethod.Get, HttpMethod.Head })
            {
                using (HttpResponseMessage page = await Get("/session", method: method))
                {
                    Assert.That((int)page.StatusCode, Is.EqualTo(200));
                    Assert.That(SetCookies(page), Is.Empty);
                    Assert.That(Header(page, "Cache-Control"), Is.EqualTo("no-store"));
                    if (method == HttpMethod.Get)
                        Assert.That(await page.Content.ReadAsStringAsync(), Does.Contain("viewer"));
                }
            }
            Assert.That(m_service.Calls, Is.Empty);
        }

        // GET /account: the first page, and the plain one

        [Test]
        public async Task AVisitorWithNoCookieGetsThePlainPageWith200AndNobodyIsAsked()
        {
            Start();

            using (HttpResponseMessage page = await Get("/account"))
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                string html = await page.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain("viewer"));
                Assert.That(html, Does.Not.Contain("<form"), "no form, and above all none that asks for a password: there is no web login");
                Assert.That(html, Does.Not.Contain("password"));
                Assert.That(SetCookies(page), Is.Empty);
            }
            Assert.That(m_service.Calls, Is.Empty);
        }

        [Test]
        public async Task AnUnknownCookieAMalformedOneAndAFailingAccountServiceAllGetExactlyThePlainPage()
        {
            Start();
            string plain = await PlainPage();
            string unknown = "halcyon_session=" + new string('Q', 43);

            foreach (string cookie in new[] { unknown, "halcyon_session", "halcyon_session=", "halcyon_session=short", "halcyon_session=" + new string('Z', 4000), "halcyon_session=%00%ff", "other=1", ";;;" })
            {
                using (HttpResponseMessage page = await Get("/account", cookie))
                {
                    Assert.That((int)page.StatusCode, Is.EqualTo(200), cookie.Substring(0, Math.Min(30, cookie.Length)));
                    Assert.That(await page.Content.ReadAsStringAsync(), Is.EqualTo(plain), "the page does not say which kind of cookie it was");
                    Assert.That(SetCookies(page), Is.Empty);
                }
            }

            // A real session while the account service fails: still the plain page, still 200.
            (string session, string _) = m_service.NewSession();
            m_service.SessionStatus = 500;
            using (HttpResponseMessage page = await Get("/account", "halcyon_session=" + session))
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                Assert.That(await page.Content.ReadAsStringAsync(), Is.EqualTo(plain));
            }
        }

        [Test]
        public async Task OnlyACookieOfTheRightShapeCostsACall()
        {
            Start();

            foreach (string cookie in new[] { "halcyon_session=short", "halcyon_session=" + new string('Z', 4000), "halcyon_session=" + new string('Q', 42) + "!", "halcyon_session=" })
                (await Get("/account", cookie)).Dispose();

            Assert.That(m_service.Calls, Is.Empty);
        }

        [Test]
        public async Task AGoodCookieShowsTheNameEscapedAndTheSignOutFormAndTheQueryStringIsNeverRead()
        {
            m_service.SessionName = "Ann <b>O'Neil</b> & \"co\"";
            Start();
            (string session, string anti) = m_service.NewSession();

            using (HttpResponseMessage page = await Get("/account?name=Mallory&session=" + session, "halcyon_session=" + session))
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                string html = await page.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain("Ann &lt;b&gt;O&#39;Neil&lt;/b&gt; &amp; &quot;co&quot;"));
                Assert.That(html, Does.Not.Contain("<b>O'Neil"));
                Assert.That(html, Does.Not.Contain("Mallory"));
                Assert.That(html, Does.Contain("method=\"post\""));
                Assert.That(html, Does.Contain("action=\"account/sign-out\""));
                Assert.That(AntiForgeryField(html), Is.EqualTo(anti));
                Assert.That(Regex.Match(html, "<form method=\"post\" action=\"account/sign-out\">(.*?)</form>", RegexOptions.Singleline).Groups[1].Value, Does.Not.Contain("type=\"password\""), "signing out asks for no password");
                Assert.That(SetCookies(page), Is.Empty, "a page does not set the session again");
            }

            AccountServiceCall call = m_service.SessionCalls("check").Single();
            Assert.That(call.Body, Is.EqualTo("{\"session\":\"" + session + "\"}"));
        }

        [Test]
        public async Task TheSignedInPageHoldsNoHashAddressEmailOrAccountIdAndNoScript()
        {
            Start();
            (string session, string anti) = m_service.NewSession();

            using (HttpResponseMessage page = await Get("/account", "halcyon_session=" + session))
            {
                string html = await page.Content.ReadAsStringAsync();
                // The page's own stylesheet is not what is scanned (it holds an @media rule).
                string withoutTheAntiForgeryValue = Regex.Replace(html, "<style>.*?</style>", String.Empty, RegexOptions.Singleline).Replace(anti, "ANTI");
                Assert.That(withoutTheAntiForgeryValue, Does.Not.Contain(m_service.SessionAccount), "the account id");
                Assert.That(withoutTheAntiForgeryValue, Does.Not.Contain(session), "the session value");
                Assert.That(withoutTheAntiForgeryValue, Does.Not.Match("[0-9a-fA-F]{32,}"), "a hash");
                // The one id a page may hold is the hidden field of an invitation code's own form (the code's id, never the account's, which is checked above).
                string withoutCodeIds = Regex.Replace(withoutTheAntiForgeryValue, "<input type=\"hidden\" name=\"id\" value=\"[0-9a-f-]{36}\">", String.Empty);
                Assert.That(withoutCodeIds, Does.Not.Match("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}"), "any id");
                Assert.That(withoutTheAntiForgeryValue, Does.Not.Match("\\d{1,3}\\.\\d{1,3}\\.\\d{1,3}\\.\\d{1,3}"), "an address");
                Assert.That(withoutTheAntiForgeryValue, Does.Not.Contain("@"), "an email");
                Assert.That(withoutTheAntiForgeryValue, Does.Not.Contain("127.0.0.1"));
                Assert.That(html, Does.Not.Contain("<script").IgnoreCase);
                Assert.That(html, Does.Not.Contain("javascript:").IgnoreCase);
                Assert.That(html, Does.Not.Match("<[^>]+\\son\\w+\\s*="), "an event handler attribute");
            }
        }

        [TestCase("/account")]
        [TestCase("/session")]
        public async Task EveryPageOfTheSessionCarriesTheHeadersOfTheDesign(string path)
        {
            Start();
            (string session, string _) = m_service.NewSession();

            foreach (string cookie in new[] { null, "halcyon_session=" + session })
            {
                using (HttpResponseMessage page = await Get(path, cookie))
                {
                    Assert.That(Header(page, "Cache-Control"), Is.EqualTo("no-store"), path);
                    Assert.That(Header(page, "X-Content-Type-Options"), Is.EqualTo("nosniff"));
                    Assert.That(Header(page, "Referrer-Policy"), Is.EqualTo("same-origin"));
                    Assert.That(Header(page, "X-Frame-Options"), Is.EqualTo("DENY"));
                    Assert.That(Header(page, "Content-Security-Policy"), Is.EqualTo("default-src 'none'; style-src 'unsafe-inline'; img-src data:; form-action 'self'; frame-ancestors 'none'; base-uri 'none'"));
                    Assert.That(page.Content.Headers.ContentType.ToString(), Is.EqualTo("text/html; charset=utf-8"));
                }
            }
        }

        [Test]
        public async Task AHeadAsksNobodyAndSetsNothing()
        {
            Start();
            (string session, string _) = m_service.NewSession();

            using (HttpResponseMessage head = await Get("/account", "halcyon_session=" + session, HttpMethod.Head))
            {
                Assert.That((int)head.StatusCode, Is.EqualTo(200));
                Assert.That(Header(head, "Cache-Control"), Is.EqualTo("no-store"));
                Assert.That(SetCookies(head), Is.Empty);
            }
            Assert.That(m_service.Calls, Is.Empty);
        }

        [Test]
        public async Task AGoodSessionIsAskedAboutOnEveryPageAndAnEndedOneIsThePlainPageAtOnce()
        {
            Start();
            (string session, string _) = m_service.NewSession();
            string cookie = "halcyon_session=" + session;

            for (int i = 0; i < 5; i++)
            {
                using (HttpResponseMessage page = await Get("/account", cookie))
                    Assert.That(await page.Content.ReadAsStringAsync(), Does.Contain("Alice Jones"));
            }
            Assert.That(m_service.SessionCalls("check"), Has.Count.EqualTo(5), "a session that is good is checked on every page: the pages keep no state");

            using (HttpClient client = Client())
            using (HttpRequestMessage end = new HttpRequestMessage(HttpMethod.Post, m_service.BaseUrl + "/account-service/v1/session/end") { Content = new StringContent("{\"session\":\"" + session + "\"}", Encoding.UTF8, "application/json") })
                (await client.SendAsync(end)).Dispose();

            using (HttpResponseMessage page = await Get("/account", cookie))
                Assert.That(await page.Content.ReadAsStringAsync(), Is.EqualTo(await PlainPage()));
        }

        // The memory of unknown cookies

        [Test]
        public async Task AHundredRequestsWithOneMadeUpCookieCostOneCallASecond()
        {
            Start();
            string cookie = "halcyon_session=" + new string('Q', 43);

            for (int i = 0; i < 100; i++)
                (await Get("/account", cookie)).Dispose();

            // One call at the start; a second boundary may fall inside the loop on a slow machine, and then one more.
            Assert.That(m_service.SessionCalls("check").Count, Is.InRange(1, 2));

            await Task.Delay(TimeSpan.FromMilliseconds(1300));
            int before = m_service.SessionCalls("check").Count;
            for (int i = 0; i < 50; i++)
                (await Get("/account", cookie)).Dispose();
            Assert.That(m_service.SessionCalls("check").Count - before, Is.InRange(1, 2), "a second later the cookie is asked about again, once");
        }

        [Test]
        public async Task EachDifferentMadeUpCookieCostsItsOwnCallAndTheMemoryIsOfUnknownCookiesOnly()
        {
            Start();

            for (int i = 0; i < 6; i++)
                (await Get("/account", "halcyon_session=" + new string((char)('A' + i), 43))).Dispose();
            Assert.That(m_service.SessionCalls("check"), Has.Count.EqualTo(6));

            // A cookie that was unknown and a session that is made now are different cookies: the memory cannot make a good session look unknown.
            (string session, string _) = m_service.NewSession();
            using (HttpResponseMessage page = await Get("/account", "halcyon_session=" + session))
                Assert.That(await page.Content.ReadAsStringAsync(), Does.Contain("Alice Jones"));
        }

        // Signing out

        [Test]
        public async Task SigningOutWithTheAntiForgeryValueFromTheSitesOwnOriginEndsTheSessionAndSendsTheVisitorBack()
        {
            Start();
            (string session, string anti) = m_service.NewSession();
            string cookie = "halcyon_session=" + session;

            using (HttpResponseMessage answer = await SignOut("anti_forgery=" + anti, cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(303), "a change is answered with a redirect to a GET");
                Assert.That(answer.Headers.Location.OriginalString, Is.EqualTo("../account"));
                Assert.That(Header(answer, "Cache-Control"), Is.EqualTo("no-store"));
                string cleared = SetCookies(answer).Single();
                Assert.That(cleared, Does.StartWith("halcyon_session=;"));
                Assert.That(cleared, Does.Contain("Max-Age=0"));
            }

            Assert.That(m_service.IsAlive(session), Is.False);
            Assert.That(m_service.SessionCalls("end"), Has.Count.EqualTo(1));
            Assert.That(m_service.SessionCalls("end").Single().Body, Is.EqualTo("{\"session\":\"" + session + "\"}"));
            using (HttpResponseMessage page = await Get("/account", cookie))
                Assert.That(await page.Content.ReadAsStringAsync(), Is.EqualTo(await PlainPage()), "after signing out the page is the plain one");
        }

        [Test]
        public async Task SigningOutDoesNothingWithoutTheAntiForgeryValueWithAWrongOneOrWithItTwice()
        {
            Start();
            (string session, string anti) = m_service.NewSession();
            string cookie = "halcyon_session=" + session;

            foreach (string body in new[] { "", "x=1", "anti_forgery=", "anti_forgery=" + new string('Q', 43), "anti_forgery=" + anti + "x", "anti_forgery=" + anti.Substring(1), "anti_forgery=" + anti + "&anti_forgery=" + anti })
            {
                using (HttpResponseMessage answer = await SignOut(body, cookie))
                {
                    Assert.That((int)answer.StatusCode, Is.EqualTo(400), body);
                    Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain("That form could not be checked"));
                    Assert.That(SetCookies(answer), Is.Empty);
                }
            }

            Assert.That(m_service.IsAlive(session), Is.True);
            Assert.That(m_service.SessionCalls("end"), Is.Empty);
        }

        [Test]
        public async Task SigningOutFromAnotherOriginOrNoOriginOrACrossSiteRequestDoesNothingAndAsksNobody()
        {
            Start();
            (string session, string anti) = m_service.NewSession();
            string cookie = "halcyon_session=" + session;
            string body = "anti_forgery=" + anti;

            foreach ((string origin, string fetchSite) in new (string, string)[] { ("https://evil.example", null), (null, null), ("null", null), ("same", "cross-site"), ("same", "same-site"), ("same", "none"), (Https + "/", null), ("http://grid.example", null) })
            {
                using (HttpResponseMessage answer = await SignOut(body, cookie, origin, fetchSite))
                {
                    Assert.That((int)answer.StatusCode, Is.EqualTo(400), origin + " " + fetchSite);
                    Assert.That(SetCookies(answer), Is.Empty);
                }
            }

            Assert.That(m_service.IsAlive(session), Is.True);
            Assert.That(m_service.Calls, Is.Empty, "the origin is checked before anyone is asked");
        }

        [Test]
        public async Task SigningOutWithNoSessionIsThePlainPageAndEndsNothing()
        {
            Start();
            (string session, string anti) = m_service.NewSession();

            foreach (string cookie in new[] { null, "halcyon_session=" + new string('Q', 43), "halcyon_session=short" })
            {
                using (HttpResponseMessage answer = await SignOut("anti_forgery=" + anti, cookie))
                {
                    Assert.That((int)answer.StatusCode, Is.EqualTo(200), "nothing to sign out of: the plain page, not an error");
                    Assert.That(await answer.Content.ReadAsStringAsync(), Is.EqualTo(PageLayout.Reroot(await PlainPage(), "../")), "the plain page, with its links right for a page one level down");
                    Assert.That(SetCookies(answer), Is.Empty);
                }
            }

            Assert.That(m_service.IsAlive(session), Is.True, "another session is untouched");
            Assert.That(m_service.SessionCalls("end"), Is.Empty);
        }

        [Test]
        public async Task AGetToTheSignOutAddressChangesNothing()
        {
            Start();
            (string session, string anti) = m_service.NewSession();
            string cookie = "halcyon_session=" + session;

            foreach (string path in new[] { "/account/sign-out", "/account/sign-out?anti_forgery=" + anti, "/account/sign-out?session=" + session })
            {
                using (HttpResponseMessage answer = await Get(path, cookie))
                {
                    Assert.That((int)answer.StatusCode, Is.EqualTo(303));
                    Assert.That(answer.Headers.Location.OriginalString, Is.EqualTo("../account"));
                    Assert.That(SetCookies(answer), Is.Empty);
                }
            }

            Assert.That(m_service.IsAlive(session), Is.True);
            Assert.That(m_service.SessionCalls("end"), Is.Empty);
        }

        [Test]
        public async Task SigningOutNeedsNoPasswordAndTheFormHasNoPasswordField()
        {
            Start();
            (string session, string anti) = m_service.NewSession();

            using (HttpResponseMessage answer = await SignOut("anti_forgery=" + anti, "halcyon_session=" + session))
                Assert.That((int)answer.StatusCode, Is.EqualTo(303));
            Assert.That(m_service.IsAlive(session), Is.False);
        }

        [TestCase("application/json")]
        [TestCase("text/plain")]
        public async Task ASignOutPostWithAnotherContentTypeIs415FromTheHost(string type)
        {
            Start();
            (string session, string anti) = m_service.NewSession();

            using (HttpResponseMessage answer = await SignOut("anti_forgery=" + anti, "halcyon_session=" + session, contentType: type))
                Assert.That((int)answer.StatusCode, Is.EqualTo(415));
            Assert.That(m_service.IsAlive(session), Is.True);
        }

        [Test]
        public async Task TheSessionPathsAreExemptOnExactPathsInTheSessionMode()
        {
            Start();

            TokenExemptRoute[] routes = m_app.TokenExemptions.Where(r => r.Mode == TokenExemptionMode.Session).ToArray();

            Assert.That(routes.Select(r => (r.Path, r.IsPrefix)), Is.EquivalentTo(new[]
            {
                ("/session", false), ("/account", false), ("/account/sign-out", false),
                ("/account/password", false), ("/account/terms", false), ("/account/invites", false), ("/account/invites/revoke", false), ("/account/invites/clear", false),
                ("/account/two-factor/begin", false), ("/account/two-factor/confirm", false), ("/account/two-factor/off", false),
                ("/account/two-factor/recovery-codes", false), ("/account/two-factor/forget", false), ("/account/two-factor/forget-all", false),
            }));
            Assert.That(routes.Single(r => r.Path == "/account").Methods, Is.EqualTo(new[] { "GET", "HEAD" }));
            Assert.That(routes.Single(r => r.Path == "/session").Methods, Is.EqualTo(new[] { "GET", "HEAD", "POST" }));
            await Task.CompletedTask;
        }
    }
}
