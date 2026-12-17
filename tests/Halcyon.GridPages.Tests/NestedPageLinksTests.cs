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
    /// The links and redirects of the pages below the top level (<c>/account/sign-in</c>, <c>/signup/status</c>, <c>/account/password</c>, the account page's forms) and of every page asked for with a trailing slash (brief 123 item C7).
    /// The pages write their links relative, so that they work wherever a proxy serves the process, and each is resolved here as a browser resolves it, against the address that was asked for: it must land on a real page of the
    /// pages, whatever the page's depth and with or without the slash. <c>PageLayout.Up</c> and <c>PageLayout.Document</c> are the one rule.
    /// </summary>
    [TestFixture]
    public class NestedPageLinksTests
    {
        private const string FormType = "application/x-www-form-urlencoded";

        /// <summary>Every path a link or a form target of the pages may lead to.</summary>
        private static readonly string[] Pages =
        {
            "/splash", "/terms", "/about", "/help", "/status", "/destinations", "/signup", "/signup/status", "/password-reset", "/account", "/account/sign-in", "/account/sign-out", "/account/password", "/account/terms",
            "/account/invites", "/account/invites/revoke", "/account/invites/clear", "/account/two-factor/begin", "/account/two-factor/confirm", "/account/two-factor/off", "/account/two-factor/recovery-codes",
            "/account/two-factor/forget", "/account/two-factor/forget-all",
        };

        private FakeAccountService m_service;
        private TempFolder m_folder;
        private ServiceApp m_app;
        private string m_url;
        private string m_session;
        private string m_anti;

        [SetUp]
        public void Make()
        {
            m_service = new FakeAccountService { SignInOn = true, Reply = "{\"outcome\":\"ok\",\"modes\":[\"open\",\"approval\"],\"terms\":true,\"ask_note\":true}" };
            m_folder = new TempFolder();
            GridPagesSettings settings = new GridPagesSettings
            {
                Token = "grid-pages-nested-test-token-001",
                ContentDir = m_folder.Path,
                GridName = "Nested Grid",
                ListenAddress = "127.0.0.1",
                Port = 0,
                AccountServiceUrl = m_service.BaseUrl,
                AccountServiceToken = FakeAccountService.Token,
            };
            m_app = ServiceProgram.CreateApp(GridPagesService.CreateDefinition(_ => (null, null)), settings);
            m_app.Start();
            m_url = m_app.Addresses.First().Replace("[::]", "127.0.0.1").TrimEnd('/');
            (m_session, m_anti) = m_service.NewSession();
        }

        [TearDown]
        public async Task Remove()
        {
            m_app?.Dispose();
            await m_service.DisposeAsync();
            m_folder.Dispose();
        }

        private string Cookie => "halcyon_session=" + m_session;

        private static HttpClient Client()
        {
            return new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false });
        }

        private async Task<HttpResponseMessage> Send(HttpMethod method, string path, string body = null, string cookie = null)
        {
            using (HttpClient client = Client())
            using (HttpRequestMessage request = new HttpRequestMessage(method, m_url + path))
            {
                if (body != null)
                {
                    request.Content = new StringContent(body, Encoding.UTF8, FormType);
                    request.Headers.TryAddWithoutValidation("Origin", m_url);
                }
                if (cookie != null)
                    request.Headers.TryAddWithoutValidation("Cookie", cookie);
                return await client.SendAsync(request);
            }
        }

        /// <summary>The path a browser would go to for a link or a redirect, from the address that was asked for.</summary>
        private string Resolve(string asked, string target)
        {
            return new Uri(new Uri(m_url + asked), target).AbsolutePath;
        }

        private static IEnumerable<(string Kind, string Target)> Targets(string html)
        {
            foreach (Match match in Regex.Matches(html, "(href|action)=\"([^\"]*)\""))
            {
                string target = System.Net.WebUtility.HtmlDecode(match.Groups[2].Value);
                if (target.Length > 0 && !Regex.IsMatch(target, "^[a-zA-Z][a-zA-Z0-9+.\\-]*:"))
                    yield return (match.Groups[1].Value, target);
            }
        }

        /// <summary>Every link and form target of a page leads to a page of the pages, and every link a browser may follow is a page that is there.</summary>
        private async Task AssertEveryTargetLeadsToAPage(string asked, string html, string cookie)
        {
            List<(string Kind, string Target)> targets = Targets(html).ToList();
            Assert.That(targets, Is.Not.Empty, asked);
            foreach ((string kind, string target) in targets)
            {
                string path = Resolve(asked, target);
                Assert.That(Pages, Does.Contain(path), asked + " has a " + kind + " to " + target + ", which is " + path);
                if (kind == "href")
                {
                    using (HttpResponseMessage page = await Send(HttpMethod.Get, path, cookie: cookie))
                        Assert.That((int)page.StatusCode, Is.Not.EqualTo(404), asked + " links to " + target + ", which is " + path);
                }
            }
        }

        private static string Form(string field, string extra) => "form_token=" + field + extra;

        private async Task<(string Cookie, string Field)> TheFormTokenOf(string path)
        {
            using (HttpResponseMessage page = await Send(HttpMethod.Get, path))
            {
                string html = await page.Content.ReadAsStringAsync();
                Match cookie = Regex.Match(string.Join("\n", page.Headers.GetValues("Set-Cookie")), "(halcyon_form=[A-Za-z0-9_-]+)");
                Match field = Regex.Match(html, "name=\"form_token\" value=\"([A-Za-z0-9_-]+)\"");
                Assert.That(cookie.Success && field.Success, Is.True, path);
                return (cookie.Groups[1].Value, field.Groups[1].Value);
            }
        }

        [TestCase("/account/sign-in", false)]
        [TestCase("/account/sign-in/", false)]
        [TestCase("/signup", false)]
        [TestCase("/signup/", false)]
        [TestCase("/signup/status", false)]
        [TestCase("/signup/status/", false)]
        [TestCase("/password-reset", false)]
        [TestCase("/password-reset/", false)]
        [TestCase("/account", true)]
        [TestCase("/account/", true)]
        [TestCase("/account/sign-in?next=%2Fterms", false)]
        [TestCase("/terms", false)]
        [TestCase("/terms/", false)]
        [TestCase("/nothing-here", false)]
        [TestCase("/account/nothing-here", false)]
        public async Task EveryLinkAndFormTargetOfAPageLeadsToAPageWhateverItsDepthAndWithOrWithoutATrailingSlash(string asked, bool signedIn)
        {
            string cookie = signedIn ? Cookie : null;
            using (HttpResponseMessage page = await Send(HttpMethod.Get, asked, cookie: cookie))
            {
                Assert.That((int)page.StatusCode, Is.AnyOf(200, 404), asked);
                string html = await page.Content.ReadAsStringAsync();
                // A path of no page is the plain 404 page: only its navigation, which climbs from the address as asked.
                await AssertEveryTargetLeadsToAPage(asked.Split('?')[0], html, cookie);
            }
        }

        [TestCase("/signup/status")]
        [TestCase("/signup/status/")]
        public async Task TheFormThatFinishesAnApprovedApplicationLeadsToTheSignUpFormAndTheTermsPage(string asked)
        {
            m_service.StatusReply = "{\"outcome\":\"approved\",\"first\":\"Alice\",\"last\":\"Jones\",\"name\":\"Alice Jones\"}";
            (string cookie, string field) = await TheFormTokenOf(asked);

            using (HttpResponseMessage answer = await Send(HttpMethod.Post, asked, Form(field, "&code=ABCDE-FGHJK-MNPQR-STVWX"), cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                string html = await answer.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain("is approved"));
                List<(string Kind, string Target)> targets = Targets(html).ToList();
                Assert.That(targets.Select(t => Resolve(asked, t.Target)), Does.Contain("/signup").And.Contain("/terms"), "the form posts to the sign-up form and links to the terms");
                await AssertEveryTargetLeadsToAPage(asked, html, null);
            }
        }

        [TestCase("/account/password")]
        [TestCase("/account/password/")]
        [TestCase("/account/invites/revoke")]
        [TestCase("/account/invites/revoke/")]
        public async Task ThePageAChangeFormAnswersWithHasLinksThatLeadToPages(string path)
        {
            using (HttpResponseMessage answer = await Send(HttpMethod.Post, path, "anti_forgery=" + Uri.EscapeDataString(m_anti) + "&password=", Cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200), "no password typed: the account page with a sentence");
                await AssertEveryTargetLeadsToAPage(path, await answer.Content.ReadAsStringAsync(), Cookie);
            }
        }

        [TestCase("/account/sign-in")]
        [TestCase("/account/sign-in/")]
        public async Task ASignInGoesBackToTheAccountPageWhetherOrNotTheFormWasAskedForWithASlash(string path)
        {
            (string cookie, string field) = await TheFormTokenOf(path);

            using (HttpResponseMessage answer = await Send(HttpMethod.Post, path, Form(field, "&name=Alice+Jones&password=" + Uri.EscapeDataString(FakeAccountService.SignInPassword) + "&next=%2Fterms"), cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(303));
                Assert.That(Resolve(path, answer.Headers.Location.OriginalString), Is.EqualTo("/terms"));
            }
        }

        [TestCase("/account/sign-in")]
        [TestCase("/account/sign-in/")]
        public async Task AVisitorWhoIsSignedInAlreadyIsSentOnFromTheFormWhetherOrNotItWasAskedForWithASlash(string path)
        {
            using (HttpResponseMessage answer = await Send(HttpMethod.Get, path + "?next=%2Fhelp", cookie: Cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(303));
                Assert.That(Resolve(path, answer.Headers.Location.OriginalString), Is.EqualTo("/help"));
            }
        }

        [TestCase("/account/password")]
        [TestCase("/account/password/")]
        [TestCase("/account/terms")]
        [TestCase("/account/terms/")]
        [TestCase("/account/invites")]
        [TestCase("/account/invites/")]
        [TestCase("/account/invites/revoke")]
        [TestCase("/account/invites/revoke/")]
        [TestCase("/account/invites/clear")]
        [TestCase("/account/invites/clear/")]
        [TestCase("/account/sign-out")]
        [TestCase("/account/sign-out/")]
        [TestCase("/account/two-factor/begin")]
        [TestCase("/account/two-factor/begin/")]
        [TestCase("/account/two-factor/forget-all")]
        [TestCase("/account/two-factor/forget-all/")]
        public async Task ALinkToAChangingAddressSendsTheVisitorToTheAccountPageWhateverItsDepthAndWithOrWithoutASlash(string path)
        {
            using (HttpResponseMessage answer = await Send(HttpMethod.Get, path, cookie: Cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(303), path);
                Assert.That(Resolve(path, answer.Headers.Location.OriginalString), Is.EqualTo("/account"), path);
            }
        }

        [TestCase("/account/sign-out")]
        [TestCase("/account/sign-out/")]
        public async Task SigningOutGoesBackToTheAccountPageWhetherOrNotTheAddressEndedInASlash(string path)
        {
            using (HttpResponseMessage answer = await Send(HttpMethod.Post, path, "anti_forgery=" + Uri.EscapeDataString(m_anti), Cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(303));
                Assert.That(Resolve(path, answer.Headers.Location.OriginalString), Is.EqualTo("/account"));
            }
        }

        [TestCase("/account/terms")]
        [TestCase("/account/terms/")]
        [TestCase("/account/invites/revoke")]
        [TestCase("/account/invites/revoke/")]
        public async Task AChangeThatIsDoneGoesBackToTheAccountPageWhateverTheDepthAndSlash(string path)
        {
            Dictionary<string, string> fields = path.Contains("terms", StringComparison.Ordinal)
                ? new Dictionary<string, string> { ["password"] = FakeAccountService.RightPassword, ["terms_version"] = "2026-12-09" }
                : new Dictionary<string, string> { ["password"] = FakeAccountService.RightPassword, ["id"] = "11111111-1111-1111-1111-111111111111" };
            string body = "anti_forgery=" + Uri.EscapeDataString(m_anti) + string.Concat(fields.Select(f => "&" + f.Key + "=" + Uri.EscapeDataString(f.Value)));

            using (HttpResponseMessage answer = await Send(HttpMethod.Post, path, body, Cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(303), path);
                Assert.That(Resolve(path, answer.Headers.Location.OriginalString), Is.EqualTo("/account"), path);
            }
        }
    }
}
