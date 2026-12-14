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
    /// Why a form post is refused (ADR 0051 decision 4.6 and 4.7). The visitor is told one sentence whatever was wrong; the operator, who needs to know which check failed, gets one line at Info naming it, with
    /// nothing the visitor sent (no header, cookie or field value), and a flood of refused posts cannot fill the log (one line per form and reason a minute).
    /// <para>
    /// The guard tests at the top exist because of a bug the other tests could not see: they set the <c>Origin</c> by hand, as a browser does not always do. A browser sends the real <c>Origin</c> on a same-origin
    /// form post unless the page's referrer policy is one under which the Fetch standard sends <c>Origin: null</c>.
    /// </para>
    /// </summary>
    [TestFixture]
    public class FormRefusalTests
    {
        private const string FormType = "application/x-www-form-urlencoded";
        private const string Https = "https://grid.example";
        private const string Marker = "form post was refused";

        private FakeAccountService m_service;
        private TempFolder m_folder;
        private ServiceApp m_app;
        private string m_url;
        private string m_publicUrl = String.Empty;
        private string m_session;
        private string m_anti;

        [SetUp]
        public void Make()
        {
            m_service = new FakeAccountService();
            m_service.Reply = "{\"outcome\":\"ok\",\"modes\":[\"open\",\"approval\"]}";
            m_folder = new TempFolder();
        }

        [TearDown]
        public async Task Remove()
        {
            m_app?.Dispose();
            await m_service.DisposeAsync();
            m_folder.Dispose();
        }

        private void Start(string publicUrl = "", Action<GridPagesSettings> adjust = null)
        {
            m_publicUrl = publicUrl;
            GridPagesSettings settings = new GridPagesSettings
            {
                Token = "grid-pages-refusal-test-token-1",
                ContentDir = m_folder.Path,
                GridName = "Refusal Grid",
                ListenAddress = "127.0.0.1",
                Port = 0,
                PublicUrl = publicUrl,
                AccountServiceUrl = m_service.BaseUrl,
                AccountServiceToken = FakeAccountService.Token,
            };
            adjust?.Invoke(settings);
            m_app = ServiceProgram.CreateApp(GridPagesService.CreateDefinition(_ => (null, null)), settings);
            m_app.Start();
            m_url = m_app.Addresses.First().Replace("[::]", "127.0.0.1").TrimEnd('/');
            (m_session, m_anti) = m_service.NewSession();
        }

        private string Own => m_publicUrl.Length > 0 ? m_publicUrl : m_url;

        private static HttpClient Client()
        {
            return new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false });
        }

        private async Task<HttpResponseMessage> Get(string path, string cookie = null)
        {
            using (HttpClient client = Client())
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, m_url + path))
            {
                if (cookie != null)
                    request.Headers.TryAddWithoutValidation("Cookie", cookie);
                return await client.SendAsync(request);
            }
        }

        private async Task<HttpResponseMessage> Post(string path, string body, string cookie, string origin = "same", string fetchSite = null)
        {
            using (HttpClient client = Client())
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_url + path) { Content = new StringContent(body, Encoding.UTF8, FormType) })
            {
                if (cookie != null)
                    request.Headers.TryAddWithoutValidation("Cookie", cookie);
                if (origin == "same")
                    request.Headers.TryAddWithoutValidation("Origin", Own);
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

        /// <summary>A form page's cookie (<c>name=value</c>) and its form token field.</summary>
        private async Task<(string Cookie, string Field)> OpenTheForm(string path)
        {
            using (HttpResponseMessage page = await Get(path))
            {
                string html = await page.Content.ReadAsStringAsync();
                string setCookie = page.Headers.TryGetValues("Set-Cookie", out IEnumerable<string> values) ? String.Join("\n", values) : null;
                Assert.That(setCookie, Is.Not.Null, path + " sets the form cookie");
                Match cookie = Regex.Match(setCookie, "((?:__Host-)?halcyon_form=[A-Za-z0-9_-]+)");
                Match field = Regex.Match(html, "<input type=\"hidden\" name=\"form_token\" value=\"([A-Za-z0-9_-]+)\">");
                Assert.That(cookie.Success && field.Success, Is.True, path);
                return (cookie.Groups[1].Value, field.Groups[1].Value);
            }
        }

        private static string[] Refusals(LogCapture log)
        {
            return log.Lines(log4net.Core.Level.Info).Where(l => l.Contains(Marker)).ToArray();
        }

        // The guard: no form page may be sent with a referrer policy under which a browser sends Origin: null on a post to its own site.

        /// <summary>
        /// Whether a browser sends <c>Origin: null</c> on a form post to the page's own origin, given the page's <c>Referrer-Policy</c> header. The rule is the Fetch standard's "append a request Origin header"
        /// (https://fetch.spec.whatwg.org/#append-a-request-origin-header): for a request whose method is neither GET nor HEAD and whose mode is not "cors" (a form post is a navigation), the serialized origin is
        /// set to <c>null</c> when the request's referrer policy is <c>no-referrer</c>, whatever the destination; the policies <c>no-referrer-when-downgrade</c>, <c>strict-origin</c> and
        /// <c>strict-origin-when-cross-origin</c> null it only when an https page posts to a plain http address, and <c>same-origin</c> only when the post is cross-origin. The header's value is a list: the last
        /// token a browser recognises wins (https://w3c.github.io/webappsec-referrer-policy/#parse-referrer-policy-from-header), and no recognised token leaves the default,
        /// <c>strict-origin-when-cross-origin</c>.
        /// </summary>
        internal static bool BrowserSendsNullOriginOnASameOriginPost(string referrerPolicyHeader)
        {
            string[] known =
            {
                "no-referrer", "no-referrer-when-downgrade", "same-origin", "origin", "strict-origin", "origin-when-cross-origin", "strict-origin-when-cross-origin", "unsafe-url",
            };
            string effective = "strict-origin-when-cross-origin";
            foreach (string token in (referrerPolicyHeader ?? String.Empty).Split(','))
            {
                string value = token.Trim().ToLowerInvariant();
                if (known.Contains(value))
                    effective = value;
            }

            // A same-origin post to the same scheme: only no-referrer nulls it.
            return effective == "no-referrer";
        }

        [TestCase("no-referrer", true)]
        [TestCase("No-Referrer", true)]
        [TestCase("same-origin, no-referrer", true)]
        [TestCase("no-referrer, same-origin", false)]
        [TestCase("same-origin", false)]
        [TestCase("strict-origin", false)]
        [TestCase("strict-origin-when-cross-origin", false)]
        [TestCase("origin", false)]
        [TestCase("unsafe-url", false)]
        [TestCase("no-referrer, a-policy-no-browser-knows", true)]
        [TestCase("a-policy-no-browser-knows", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void TheGuardKnowsWhichReferrerPoliciesMakeABrowserSendOriginNull(string header, bool nulled)
        {
            Assert.That(BrowserSendsNullOriginOnASameOriginPost(header), Is.EqualTo(nulled));
        }

        [Test]
        public void TheHeadersEveryFormPageIsGivenCarryAPolicyUnderWhichASameOriginPostKeepsItsOrigin()
        {
            Microsoft.AspNetCore.Http.DefaultHttpContext context = new Microsoft.AspNetCore.Http.DefaultHttpContext();

            PageSecurity.Harden(context);

            string policy = context.Response.Headers["Referrer-Policy"].ToString();
            Assert.That(policy, Is.Not.Empty, "a form page states its referrer policy");
            Assert.That(BrowserSendsNullOriginOnASameOriginPost(policy), Is.False,
                "Referrer-Policy '" + policy + "' makes a browser send 'Origin: null' on a post of a form to its own site (Fetch, 'append a request Origin header'), so every real post would be refused; use same-origin");
        }

        [TestCase("/signup")]
        [TestCase("/signup/status")]
        [TestCase("/password-reset")]
        [TestCase("/account")]
        public async Task EveryFormPageIsSentWithAPolicyUnderWhichASameOriginPostKeepsItsOriginAndHasNoFormThatOverridesIt(string path)
        {
            Start();

            using (HttpResponseMessage page = await Get(path, "halcyon_session=" + m_session))
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200), path);
                string html = await page.Content.ReadAsStringAsync();
                string policy = Header(page, "Referrer-Policy");
                Assert.That(policy, Is.Not.Null.And.Not.Empty, path);
                Assert.That(BrowserSendsNullOriginOnASameOriginPost(policy), Is.False, path + ": Referrer-Policy '" + policy + "' gives 'Origin: null' on a same-origin post");
                Assert.That(html, Does.Contain("<form"), path + " is a form page");
                Assert.That(html, Does.Not.Match("(?i)<meta[^>]+name=[\"']?referrer"), path + " sets a referrer policy in the page, over the header");
                Assert.That(html, Does.Not.Match("(?i)rel=[\"']?[^\"'>]*noreferrer"), path + ": a form or link with rel=noreferrer is sent with no-referrer, and a form with it posts Origin: null");
                Assert.That(html, Does.Not.Match("(?i)referrerpolicy="), path);
            }
        }

        // The log: one line, which check failed, nothing the visitor sent.

        private async Task<HttpResponseMessage> SignUpPost(string field, string cookie, string extra = "", string origin = "same", string fetchSite = null)
        {
            return await Post("/signup", "form_token=" + field + extra, cookie, origin, fetchSite);
        }

        [Test]
        public async Task ARefusedSignUpPostIsLoggedOnceAtInfoWithTheCheckThatFailedAndTheVisitorStillSeesOneSentence()
        {
            using LogCapture log = new LogCapture();
            Start();
            (string cookie, string field) = await OpenTheForm("/signup");

            using (HttpResponseMessage post = await SignUpPost(field, cookie, origin: "null"))
            {
                Assert.That((int)post.StatusCode, Is.EqualTo(400));
                Assert.That(await post.Content.ReadAsStringAsync(), Does.Contain(FormRefusal.Sentence));
            }

            string[] lines = Refusals(log);
            Assert.That(lines, Has.Length.EqualTo(1));
            Assert.That(lines[0], Does.Contain("[GRID PAGES]").And.Contain("sign-up").And.Contain("origin_null"));
        }

        [Test]
        public async Task EveryWayASignUpPostCanBeRefusedIsLoggedWithItsOwnReasonAndNoValueTheVisitorSent()
        {
            using LogCapture log = new LogCapture();
            Start();
            (string cookie, string field) = await OpenTheForm("/signup");
            (string otherCookie, _) = await OpenTheForm("/signup");
            string secretCookieValue = cookie.Substring(cookie.IndexOf('=') + 1);

            (string Reason, Func<Task<HttpResponseMessage>> Send)[] ways =
            {
                ("no_form_cookie", () => SignUpPost(field, null)),
                ("form_token_mismatch", () => SignUpPost("wrongwrongwrong", cookie)),
                ("form_token_mismatch", () => Post("/signup", "x=1", cookie)),
                ("form_token_mismatch", () => SignUpPost(field, otherCookie)),
                ("origin_missing", () => SignUpPost(field, cookie, origin: null)),
                ("origin_null", () => SignUpPost(field, cookie, origin: "null")),
                ("origin_other_site", () => SignUpPost(field, cookie, origin: "https://evil.example")),
                ("origin_malformed", () => SignUpPost(field, cookie, origin: "not an origin SECRETWORD")),
                ("fetch_site_not_same_origin", () => SignUpPost(field, cookie, fetchSite: "cross-site")),
                ("fetch_site_not_same_origin", () => SignUpPost(field, cookie, fetchSite: "same-site")),
                ("field_sent_twice", () => SignUpPost(field, cookie, "&first=a&first=b")),
            };

            foreach ((string reason, Func<Task<HttpResponseMessage>> send) in ways)
            {
                int before = Refusals(log).Length;
                using (HttpResponseMessage answer = await send())
                    Assert.That((int)answer.StatusCode, Is.EqualTo(400), reason);

                string[] lines = Refusals(log);
                if (lines.Length == before)
                {
                    // Throttled: the same reason on the same form is told once a minute, which an earlier way of this loop already used.
                    Assert.That(lines.Count(l => l.Contains(reason)), Is.EqualTo(1), reason + " is logged at least once");
                    continue;
                }

                Assert.That(lines.Length, Is.EqualTo(before + 1), reason + " is one line");
                Assert.That(lines.Last(), Does.Contain(reason));
            }

            foreach (string reason in ways.Select(w => w.Reason).Distinct())
                Assert.That(Refusals(log).Count(l => l.Contains(reason)), Is.EqualTo(1), reason);

            string all = log.Text();
            Assert.That(all, Does.Not.Contain("evil.example"));
            Assert.That(all, Does.Not.Contain("SECRETWORD"));
            Assert.That(all, Does.Not.Contain(secretCookieValue));
            Assert.That(all, Does.Not.Contain(field));
            Assert.That(all, Does.Not.Contain("wrongwrongwrong"));
            Assert.That(all, Does.Not.Contain("cross-site"));
        }

        [Test]
        public async Task APostWithNoFormKeyBecauseThePagesHaveNoAccountServiceIsLoggedAsSuch()
        {
            using LogCapture log = new LogCapture();
            Start(adjust: settings =>
            {
                settings.AccountServiceUrl = String.Empty;
                settings.AccountServiceToken = String.Empty;
            });

            using (HttpResponseMessage post = await SignUpPost("abc", "halcyon_form=abc"))
                Assert.That((int)post.StatusCode, Is.EqualTo(400));

            Assert.That(Refusals(log), Has.Length.EqualTo(1).And.All.Contain("no_form_tokens"));
        }

        [Test]
        public async Task AFloodOfTheSameRefusalIsOneLineButAnotherReasonIsAnotherLine()
        {
            using LogCapture log = new LogCapture();
            Start();
            (string cookie, string field) = await OpenTheForm("/signup");

            for (int i = 0; i < 25; i++)
            {
                using (HttpResponseMessage answer = await SignUpPost(field, cookie, origin: "null"))
                    Assert.That((int)answer.StatusCode, Is.EqualTo(400));
            }
            using (HttpResponseMessage answer = await SignUpPost(field, cookie, origin: null))
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));

            string[] lines = Refusals(log);
            Assert.That(lines.Count(l => l.Contains("origin_null")), Is.EqualTo(1));
            Assert.That(lines.Count(l => l.Contains("origin_missing")), Is.EqualTo(1));
            Assert.That(lines, Has.Length.EqualTo(2));
        }

        [Test]
        public async Task TheSameRefusalIsLoggedAgainAMinuteLater()
        {
            using LogCapture log = new LogCapture();
            FakeTime time = new FakeTime();
            Start(adjust: settings => settings.RefusalLog = new RateLimitedLog(log4net.LogManager.GetLogger(typeof(FormRefusalTests)), time));
            (string cookie, string field) = await OpenTheForm("/signup");

            using (await SignUpPost(field, cookie, origin: "null"))
            {
            }
            using (await SignUpPost(field, cookie, origin: "null"))
            {
            }
            Assert.That(Refusals(log), Has.Length.EqualTo(1));

            time.Advance(TimeSpan.FromSeconds(59));
            using (await SignUpPost(field, cookie, origin: "null"))
            {
            }
            Assert.That(Refusals(log), Has.Length.EqualTo(1), "not yet");

            time.Advance(TimeSpan.FromSeconds(2));
            using (await SignUpPost(field, cookie, origin: "null"))
            {
            }
            Assert.That(Refusals(log), Has.Length.EqualTo(2));
        }

        [Test]
        public async Task AnOriginThatIsTheHostAddressedButNotPublicUrlIsLoggedAsAnotherSiteAndSaysWhereToLook()
        {
            using LogCapture log = new LogCapture();
            Start(Https);
            (string cookie, string field) = await OpenTheForm("/signup");

            using (HttpResponseMessage answer = await SignUpPost(field, cookie, origin: m_url))
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));

            string[] lines = Refusals(log);
            Assert.That(lines, Has.Length.EqualTo(1));
            Assert.That(lines[0], Does.Contain("origin_other_site").And.Contain("public_url"));
            Assert.That(lines[0], Does.Not.Contain(m_url), "the address a visitor sent is not repeated");
        }

        [Test]
        public async Task TheStatusFormLogsItsRefusalsToo()
        {
            using LogCapture log = new LogCapture();
            Start();
            (string cookie, string field) = await OpenTheForm("/signup/status");

            using (HttpResponseMessage answer = await Post("/signup/status", "form_token=" + field + "&code=x", cookie, origin: "null"))
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));
            using (HttpResponseMessage answer = await Post("/signup/status", "form_token=nope&code=x", cookie))
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));
            using (HttpResponseMessage answer = await Post("/signup/status", "form_token=" + field + "&code=x&code=y", cookie))
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));

            string[] lines = Refusals(log);
            Assert.That(lines.Count(l => l.Contains("origin_null") && l.Contains("sign-up status")), Is.EqualTo(1));
            Assert.That(lines.Count(l => l.Contains("form_token_mismatch") && l.Contains("sign-up status")), Is.EqualTo(1));
            Assert.That(lines.Count(l => l.Contains("field_sent_twice") && l.Contains("sign-up status")), Is.EqualTo(1));
        }

        [Test]
        public async Task ThePasswordResetFormLogsItsRefusalsToo()
        {
            using LogCapture log = new LogCapture();
            Start();
            (string cookie, string field) = await OpenTheForm("/password-reset");

            using (HttpResponseMessage answer = await Post("/password-reset", "form_token=" + field, cookie, origin: "null"))
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));
            using (HttpResponseMessage answer = await Post("/password-reset", "form_token=" + field, null))
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));
            using (HttpResponseMessage answer = await Post("/password-reset", "form_token=" + field + "&first=a&first=b", cookie))
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));

            string[] lines = Refusals(log);
            Assert.That(lines.Count(l => l.Contains("origin_null") && l.Contains("password reset")), Is.EqualTo(1));
            Assert.That(lines.Count(l => l.Contains("no_form_cookie") && l.Contains("password reset")), Is.EqualTo(1));
            Assert.That(lines.Count(l => l.Contains("field_sent_twice") && l.Contains("password reset")), Is.EqualTo(1));
        }

        [Test]
        public async Task TheAccountPagesFormsLogTheirRefusalsToo()
        {
            using LogCapture log = new LogCapture();
            Start(Https);
            string cookie = "halcyon_session=" + m_session;
            string good = "anti_forgery=" + m_anti + "&password=" + FakeAccountService.RightPassword + "&new_password=a+brand+new+password&new_password2=a+brand+new+password";

            using (HttpResponseMessage answer = await Post("/account/password", good, cookie, origin: "null"))
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));
            using (HttpResponseMessage answer = await Post("/account/password", good.Replace(m_anti, "nope"), cookie))
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));
            using (HttpResponseMessage answer = await Post("/account/password", good + "&password=again", cookie))
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));
            using (HttpResponseMessage answer = await Post("/account/sign-out", "anti_forgery=" + m_anti, cookie, origin: "null"))
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));
            using (HttpResponseMessage answer = await Post("/account/sign-out", "anti_forgery=nope", cookie))
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));

            string[] lines = Refusals(log);
            Assert.That(lines.Count(l => l.Contains("origin_null") && l.Contains("account")), Is.GreaterThanOrEqualTo(1));
            Assert.That(lines.Count(l => l.Contains("anti_forgery_mismatch")), Is.GreaterThanOrEqualTo(1));
            Assert.That(lines.Count(l => l.Contains("field_sent_twice")), Is.EqualTo(1));
            Assert.That(lines.Count(l => l.Contains("sign-out") && l.Contains("origin_null")), Is.EqualTo(1));
            Assert.That(lines.Count(l => l.Contains("sign-out") && l.Contains("anti_forgery_mismatch")), Is.EqualTo(1));
            Assert.That(log.Text(), Does.Not.Contain(m_session).And.Not.Contain(m_anti).And.Not.Contain(FakeAccountService.RightPassword));
        }

        [Test]
        public async Task APostThatPassesEveryCheckIsNotLoggedAsRefused()
        {
            using LogCapture log = new LogCapture();
            Start();
            (string cookie, string field) = await OpenTheForm("/signup");

            using (HttpResponseMessage answer = await SignUpPost(field, cookie))
                Assert.That(await answer.Content.ReadAsStringAsync(), Does.Not.Contain(FormRefusal.Sentence));

            Assert.That(Refusals(log), Is.Empty);
        }
    }
}
