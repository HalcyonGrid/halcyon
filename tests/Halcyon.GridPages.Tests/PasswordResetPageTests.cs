using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Halcyon.ServiceHost;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>
    /// <c>/password-reset</c> in the grid pages (ADR 0051 decision 9, brief 123 item C3 stage 2): the page where a resident who has an operator's code sets a new password. It learns "off" from the <c>404</c> of
    /// <c>password-reset/redeem</c> (stage 1 made no options route) by asking that route with a body that has no fields, which the user server answers with a bad request and does nothing. The page follows the sign-up
    /// form: the form token, the hardened headers, no script, nothing a visitor typed is echoed, one fixed sentence for every refusal, and no retry of a post.
    /// </summary>
    [TestFixture]
    public class PasswordResetPageTests
    {
        private const string FormType = "application/x-www-form-urlencoded";
        private const string ClosedSentence = "Password reset is closed.";
        private const string RefusedSentence = "That name and code cannot be used.";
        private const string PasswordSentence = "The password must be 8 to 128 characters, with no control character.";
        private const string MismatchSentence = "The two passwords are not the same.";
        private const string BusySentence = "Password reset is busy. Try again later.";
        private const string UnavailableSentence = "Password reset is not available right now. Try again later.";
        private const string NewPassword = "a brand new password 123";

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
                Token = "grid-pages-reset-test-token-01",
                ContentDir = m_folder.Path,
                GridName = "Reset Grid",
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

        private async Task<HttpResponseMessage> Get(string path = "/password-reset", HttpMethod method = null)
        {
            using (HttpClient client = Client())
                return await client.SendAsync(new HttpRequestMessage(method ?? HttpMethod.Get, m_url + path));
        }

        private async Task<HttpResponseMessage> Post(string body, string cookie = null, string origin = "same", string fetchSite = null, Action<HttpRequestMessage> adjust = null)
        {
            using (HttpClient client = Client())
            {
                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_url + "/password-reset") { Content = new StringContent(body, Encoding.UTF8, FormType) };
                if (cookie != null)
                    request.Headers.TryAddWithoutValidation("Cookie", cookie);
                if (origin == "same")
                    request.Headers.TryAddWithoutValidation("Origin", m_url);
                else if (origin != null)
                    request.Headers.TryAddWithoutValidation("Origin", origin);
                if (fetchSite != null)
                    request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", fetchSite);
                adjust?.Invoke(request);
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

        private static string Form(string field, string first = "Alice", string last = "Jones", string code = "ABCDE-FGHJK-MNPQR-STVWX", string password = NewPassword, string again = null)
        {
            return "form_token=" + field + "&name=" + Uri.EscapeDataString(last.Length == 0 ? first : first + " " + last) + "&code=" + Uri.EscapeDataString(code)
                + "&password=" + Uri.EscapeDataString(password) + "&password2=" + Uri.EscapeDataString(again ?? password);
        }

        /// <summary>The page with its fresh token taken out, so that two answers can be compared byte for byte.</summary>
        private static string WithoutToken(string html)
        {
            return Regex.Replace(html, "(name=\"form_token\" value=\")[A-Za-z0-9_-]+", "$1TOKEN");
        }

        // Off

        [Test]
        public async Task WithNoAccountServiceConfiguredThePageSaysClosedWith200SetsNoCookieAndCallsNothing()
        {
            Start(withService: false);

            using (HttpResponseMessage page = await Get())
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                string html = await page.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain(ClosedSentence));
                Assert.That(html, Does.Not.Contain("<form"));
                Assert.That(SetCookie(page), Is.Null);
            }
            Assert.That(m_service.Calls, Is.Empty);
        }

        [Test]
        public async Task WithTheFeatureOffTheUserServerHasNoRouteAndThe404MakesTheClosedPageWith200()
        {
            m_service.PasswordResetEnabled = false;
            Start();

            using (HttpResponseMessage page = await Get())
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                string html = await page.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain(ClosedSentence));
                Assert.That(html, Does.Not.Contain("<form"));
                Assert.That(SetCookie(page), Is.Null);
                Assert.That(Header(page, "Cache-Control"), Is.EqualTo("no-store"));
            }
        }

        [TestCase(401, "{\"error\":\"unauthorized\"}")]
        [TestCase(500, "")]
        [TestCase(503, "{\"outcome\":\"unavailable\"}")]
        [TestCase(200, "{\"outcome\":\"ok\"}")]
        [TestCase(200, "garbage")]
        public async Task AnAnswerThatIsNotTheBadRequestOfAFeatureThatIsOnIsTheClosedPageWith200AndNoForm(int status, string reply)
        {
            // The page's question is a redeem with no fields: the user server answers a feature that is on with a bad request, and anything else is no yes.
            m_service.EmptyQuestionStatus = status;
            m_service.EmptyQuestionReply = reply;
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
        public async Task AnAccountServiceNothingListensOnIsTheClosedPage()
        {
            Start(settings => settings.AccountServiceUrl = "http://127.0.0.1:" + Halcyon.IntegrationTests.ChildProcess.FreeTcpPort());

            using (HttpResponseMessage page = await Get())
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                Assert.That(await page.Content.ReadAsStringAsync(), Does.Contain(ClosedSentence));
            }
        }

        [Test]
        public async Task AnAccountServiceThatNeverAnswersIsTheClosedPageAfterTheTimeoutWithOneCall()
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

        [Test]
        public async Task TheClosedPageIsTheSameWhateverTheReasonSoItSaysNothingOfTheCause()
        {
            Start(withService: false);
            string noService;
            using (HttpResponseMessage page = await Get())
                noService = await page.Content.ReadAsStringAsync();
            m_app.Dispose();
            m_service.PasswordResetEnabled = false;
            Start();

            using (HttpResponseMessage page = await Get())
                Assert.That(await page.Content.ReadAsStringAsync(), Is.EqualTo(noService));
        }

        // The form page

        [Test]
        public async Task WithTheFeatureOnTheFormPageSetsTheFormCookieAndHoldsTheFormTokenAndTheFields()
        {
            Start();

            (_, string field, string html) = await OpenTheForm();

            Assert.That(field.Length, Is.GreaterThanOrEqualTo(32));
            Assert.That(html, Does.Contain("<form method=\"post\" action=\"password-reset\">"), "a relative action, so it works wherever a proxy serves the process");
            foreach (string name in new[] { "name", "code", "password", "password2" })
                Assert.That(html, Does.Contain("name=\"" + name + "\""), name);
            Assert.That(html, Does.Contain("type=\"password\"").And.Contain("autocomplete=\"new-password\""));
            Assert.That(html, Does.Not.Contain(ClosedSentence));
            Assert.That(html, Does.Not.Contain("<script").IgnoreCase);
        }

        [Test]
        public async Task TheFormTellsTheResidentWhereTheCodeComesFromAndThatTheOperatorNeverSeesThePassword()
        {
            Start();

            (_, _, string html) = await OpenTheForm();

            Assert.That(html, Does.Contain("operator"));
            Assert.That(html, Does.Contain("never see").IgnoreCase.Or.Contain("never sees").IgnoreCase);
        }

        [Test]
        public async Task TheGetAsksTheAccountServiceOnlyTheQuestionAndSendsNoFieldAtAll()
        {
            Start();

            using (HttpResponseMessage page = await Get("/password-reset?first=Alice&code=ABCDE&new_password=zzzzzzzz&form_token=zzz"))
            {
                string html = await page.Content.ReadAsStringAsync();
                Assert.That(html, Does.Not.Contain("ABCDE"));
                Assert.That(html, Does.Not.Contain("Alice"));
                Assert.That(html, Does.Not.Contain("zzz"));
            }

            AccountServiceCall call = m_service.Calls.Single();
            Assert.That(call.Path, Is.EqualTo("/account-service/v1/password-reset/redeem"));
            Assert.That(call.Authorization, Is.EqualTo("Bearer " + FakeAccountService.Token));
            Assert.That(JsonDocument.Parse(call.Body).RootElement.EnumerateObject().Any(), Is.False, "the question is a body with no fields, which the user server answers and does nothing about");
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
                Assert.That(setCookie, Does.Contain("secure").IgnoreCase.And.Contain("httponly").IgnoreCase.And.Contain("samesite=strict").IgnoreCase);
                Assert.That(setCookie, Does.Not.Contain("domain=").IgnoreCase);
            }
        }

        [Test]
        public async Task TheFormPageAndTheClosedPageCarryTheHeadersOfTheDesign()
        {
            Start();
            using (HttpResponseMessage page = await Get())
                AssertHardened(page);
            m_app.Dispose();
            Start(withService: false);
            using (HttpResponseMessage page = await Get())
                AssertHardened(page);
        }

        private static void AssertHardened(HttpResponseMessage page)
        {
            Assert.That(Header(page, "Cache-Control"), Is.EqualTo("no-store"));
            Assert.That(Header(page, "X-Content-Type-Options"), Is.EqualTo("nosniff"));
            Assert.That(Header(page, "Referrer-Policy"), Is.EqualTo("same-origin"));
            Assert.That(Header(page, "X-Frame-Options"), Is.EqualTo("DENY"));
            Assert.That(Header(page, "Content-Security-Policy"),
                Is.EqualTo("default-src 'none'; style-src 'unsafe-inline'; img-src data:; form-action 'self'; frame-ancestors 'none'; base-uri 'none'"));
            Assert.That(page.Content.Headers.ContentType.ToString(), Is.EqualTo("text/html; charset=utf-8"));
        }

        [Test]
        public async Task HeadAnswers200WithNoBodyNoCookieAndAsksNobody()
        {
            Start();

            using (HttpResponseMessage head = await Get("/password-reset", HttpMethod.Head))
            {
                Assert.That((int)head.StatusCode, Is.EqualTo(200));
                Assert.That(await head.Content.ReadAsStringAsync(), Is.Empty);
                Assert.That(SetCookie(head), Is.Null);
                Assert.That(Header(head, "Cache-Control"), Is.EqualTo("no-store"));
            }
            Assert.That(m_service.Calls, Is.Empty);
        }

        // The form token and where a post came from

        [Test]
        public async Task EveryWayAFormTokenCanBeWrongIsRefusedWithTheSameStatusAndPageAndNobodyIsAsked()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();
            (string otherCookie, string otherField, _) = await OpenTheForm();
            string forAnotherForm = new FormTokens(FakeAccountService.Token, TimeProvider.System).FieldFor("signup", cookie.Substring(cookie.IndexOf('=') + 1));
            int calls = m_service.Calls.Count;

            List<(string Way, HttpResponseMessage Answer)> refused = new List<(string, HttpResponseMessage)>
            {
                ("no cookie", await Post(Form(field))),
                ("no field", await Post("first=Alice", cookie)),
                ("a wrong field", await Post(Form(field.Substring(1)), cookie)),
                ("another browser's cookie", await Post(Form(field), otherCookie)),
                ("another browser's field", await Post(Form(otherField), cookie)),
                ("the sign-up form's field", await Post(Form(forAnotherForm), cookie)),
                ("the field twice, one good", await Post("form_token=wrong&" + Form(field), cookie)),
                ("an origin of another site", await Post(Form(field), cookie, origin: "https://evil.example")),
                ("an origin that is null", await Post(Form(field), cookie, origin: "null")),
                ("no origin", await Post(Form(field), cookie, origin: null)),
                ("a fetch from another site", await Post(Form(field), cookie, fetchSite: "cross-site")),
                ("a fetch from a sibling site", await Post(Form(field), cookie, fetchSite: "same-site")),
                ("a name sent twice", await Post(Form(field) + "&name=Bob", cookie)),
            };

            try
            {
                string first = await refused[0].Answer.Content.ReadAsStringAsync();
                foreach ((string way, HttpResponseMessage answer) in refused)
                {
                    Assert.That((int)answer.StatusCode, Is.EqualTo(400), way);
                    Assert.That(await answer.Content.ReadAsStringAsync(), Is.EqualTo(first), way + " got a different page");
                    Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain(FormRefusal.Sentence), way);
                    Assert.That(SetCookie(answer), Is.Null, way);
                    AssertHardened(answer);
                }
                Assert.That(m_service.Calls, Has.Count.EqualTo(calls), "a refused post asks the account service for nothing");
            }
            finally
            {
                foreach ((string _, HttpResponseMessage answer) in refused)
                    answer.Dispose();
            }
        }

        [Test]
        public async Task TheRefusalPageEchoesNothingThePostSaid()
        {
            Start();

            using (HttpResponseMessage post = await Post("first=%3Cscript%3Ealert(1)%3C%2Fscript%3E&code=SECRET-CODE&password=SECRET-PASSWORD&form_token=nope"))
            {
                string html = await post.Content.ReadAsStringAsync();
                Assert.That(html, Does.Not.Contain("script"));
                Assert.That(html, Does.Not.Contain("SECRET"));
                Assert.That(html, Does.Not.Contain("nope"));
            }
        }

        [Test]
        public async Task AFormWithNoAccountServiceRefusesEveryPostToo()
        {
            Start(withService: false);

            using (HttpResponseMessage post = await Post("form_token=abc", "halcyon_form=abc"))
                Assert.That((int)post.StatusCode, Is.EqualTo(400));
        }

        // The reset

        [Test]
        public async Task ARightPostGoesToTheRedeemRouteWithTheFieldsTheBrowsersAddressAndTheBearerTokenAndIsNotRetried()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage post = await Post(Form(field, "Alice", "Jones", "abcde fghjk-mnpqr-stvwx"), cookie))
                Assert.That((int)post.StatusCode, Is.EqualTo(200));

            AccountServiceCall call = m_service.RedeemCalls.Last();
            Assert.That(m_service.RedeemCalls.Count(c => c.Body.Contains("new_password", StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(call.Authorization, Is.EqualTo("Bearer " + FakeAccountService.Token));
            Dictionary<string, string> sent = JsonSerializer.Deserialize<Dictionary<string, string>>(call.Body);
            Assert.That(sent["first"], Is.EqualTo("Alice"));
            Assert.That(sent["last"], Is.EqualTo("Jones"));
            Assert.That(sent["code"], Is.EqualTo("abcde fghjk-mnpqr-stvwx"), "the code goes as typed: the service reads it in any case");
            Assert.That(sent["new_password"], Is.EqualTo(NewPassword));
            Assert.That(sent["address"], Is.EqualTo("127.0.0.1"));
            Assert.That(sent.Keys, Is.EquivalentTo(new[] { "first", "last", "code", "new_password", "address" }), "the password typed twice goes once");
        }

        [Test]
        public async Task ASuccessPageSaysToLogInEchoesNothingAndSetsNoCookie()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage post = await Post(Form(field, "Alice", "Jones", "ABCDE-FGHJK-MNPQR-STVWX"), cookie))
            {
                Assert.That((int)post.StatusCode, Is.EqualTo(200));
                string html = await post.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain("Your password is changed."));
                Assert.That(html, Does.Contain("log in").IgnoreCase);
                Assert.That(html, Does.Not.Contain("Alice").And.Not.Contain("Jones").And.Not.Contain("ABCDE").And.Not.Contain(NewPassword));
                Assert.That(html, Does.Not.Contain("<form"));
                Assert.That(SetCookie(post), Is.Null);
                AssertHardened(post);
            }
        }

        [Test]
        public async Task ARefusedTryIsOneSentenceWhateverTheReasonAndTheFormComesBackWithAFreshTokenAndNothingFilledIn()
        {
            Start();
            m_service.RedeemOutcome = "refused";
            (string cookie, string field, _) = await OpenTheForm();

            string unknownName;
            using (HttpResponseMessage post = await Post(Form(field, "Nobody", "Home", "AAAAA-AAAAA-AAAAA-AAAAA"), cookie))
            {
                Assert.That((int)post.StatusCode, Is.EqualTo(200));
                unknownName = await post.Content.ReadAsStringAsync();
                Assert.That(unknownName, Does.Contain(RefusedSentence));
                Assert.That(unknownName, Does.Contain("<form"));
                Assert.That(SetCookie(post), Does.StartWith("halcyon_form="));
                Assert.That(unknownName, Does.Not.Contain("Nobody").And.Not.Contain("Home").And.Not.Contain("AAAAA").And.Not.Contain(NewPassword));
            }

            string wrongCode;
            using (HttpResponseMessage post = await Post(Form(field, "Alice", "Jones", "BBBBB-BBBBB-BBBBB-BBBBB"), cookie))
                wrongCode = await post.Content.ReadAsStringAsync();

            Assert.That(WithoutToken(wrongCode), Is.EqualTo(WithoutToken(unknownName)), "an unknown name and a wrong code are the same page");
        }

        [Test]
        public async Task ABadNewPasswordNamesThePasswordRuleAndNothingElse()
        {
            Start();
            m_service.RedeemOutcome = "bad_new_password";
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage post = await Post(Form(field, password: "short", again: "short"), cookie))
            {
                string html = await post.Content.ReadAsStringAsync();
                Assert.That((int)post.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain(PasswordSentence));
                Assert.That(html, Does.Contain("<form"));
                Assert.That(html, Does.Not.Contain("short"));
            }
        }

        [Test]
        public async Task ABusyAnswerIsOneSentenceAndTheFormComesBack()
        {
            Start();
            m_service.RedeemOutcome = "busy";
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage post = await Post(Form(field), cookie))
            {
                Assert.That((int)post.StatusCode, Is.EqualTo(200));
                string html = await post.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain(BusySentence));
                Assert.That(html, Does.Contain("<form"));
            }
        }

        [Test]
        public async Task AFeatureTurnedOffBetweenTheFormAndThePostIsTheClosedPage()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();
            m_service.PasswordResetEnabled = false;

            using (HttpResponseMessage post = await Post(Form(field), cookie))
            {
                Assert.That((int)post.StatusCode, Is.EqualTo(200));
                string html = await post.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain(ClosedSentence));
                Assert.That(html, Does.Not.Contain("<form"));
            }
        }

        [TestCase("unavailable", 503)]
        [TestCase("error", 500)]
        [TestCase("bad_request", 400)]
        [TestCase("something_new", 200)]
        public async Task AnyOtherAnswerIsOne503SentenceThatNeverSaysWhy(string outcome, int status)
        {
            Start();
            m_service.RedeemOutcome = outcome;
            m_service.RedeemStatus = status;
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage post = await Post(Form(field), cookie))
            {
                Assert.That((int)post.StatusCode, Is.EqualTo(503));
                string html = await post.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain(UnavailableSentence));
                Assert.That(html, Does.Not.Contain(outcome));
            }
        }

        [Test]
        public async Task AnAccountServiceThatNeverAnswersAPostIsOne503AfterTheTimeoutAndIsNotRetried()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();
            m_service.Hang = true;

            using (HttpResponseMessage post = await Post(Form(field), cookie))
            {
                Assert.That((int)post.StatusCode, Is.EqualTo(503));
                Assert.That(await post.Content.ReadAsStringAsync(), Does.Contain(UnavailableSentence));
            }
            Assert.That(m_service.RedeemCalls.Count(c => c.Body.Contains("new_password", StringComparison.Ordinal)), Is.EqualTo(1));
        }

        [Test]
        public async Task TwoPasswordsThatDifferAreRefusedHereAndNobodyIsAsked()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();
            int calls = m_service.Calls.Count;

            using (HttpResponseMessage post = await Post(Form(field, password: NewPassword, again: NewPassword + "x"), cookie))
            {
                string html = await post.Content.ReadAsStringAsync();
                Assert.That((int)post.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain(MismatchSentence));
                Assert.That(html, Does.Contain("<form"));
                Assert.That(html, Does.Not.Contain(NewPassword));
            }
            Assert.That(m_service.Calls, Has.Count.EqualTo(calls));
        }

        [Test]
        public async Task AFieldPastItsBoundIsRefusedWithAFixedSentenceAndNobodyIsAsked()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();
            int calls = m_service.Calls.Count;
            string huge = new string('x', 1000);

            foreach ((string body, string sentence) in new[]
            {
                (Form(field, first: huge), RefusedSentence),
                (Form(field, last: huge), RefusedSentence),
                (Form(field, code: huge), RefusedSentence),
                (Form(field, password: huge), PasswordSentence),
            })
            {
                using (HttpResponseMessage post = await Post(body, cookie))
                {
                    string html = await post.Content.ReadAsStringAsync();
                    Assert.That(html, Does.Contain(sentence));
                    Assert.That(html, Does.Not.Contain("xxxxxxxxxx"));
                }
            }
            Assert.That(m_service.Calls, Has.Count.EqualTo(calls));
        }

        [Test]
        public async Task NothingATypedIsEverEchoedAfterAnyOutcome()
        {
            const string Script = "<script>alert(1)</script>";
            Start();
            foreach (string outcome in new[] { "ok", "refused", "bad_new_password", "busy", "unavailable", "error" })
            {
                m_service.RedeemOutcome = outcome;
                m_service.RedeemStatus = outcome == "unavailable" ? 503 : outcome == "error" ? 500 : 200;
                (string cookie, string field, _) = await OpenTheForm();

                using (HttpResponseMessage post = await Post(Form(field, Script, "Last" + Script, "CODE" + Script, "pw" + Script + "12345"), cookie))
                {
                    string html = await post.Content.ReadAsStringAsync();
                    Assert.That(html, Does.Not.Contain("<script").IgnoreCase, outcome);
                    Assert.That(html, Does.Not.Contain("alert(1)"), outcome);
                }
            }
        }

        [Test]
        public async Task TheAddressSentIsTheVisitorsAndAForgedForwardedHeaderFromAStrangerIsNotBelieved()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage post = await Post(Form(field), cookie, adjust: request => request.Headers.TryAddWithoutValidation("X-Forwarded-For", "203.0.113.77")))
                Assert.That((int)post.StatusCode, Is.EqualTo(200));

            Assert.That(JsonDocument.Parse(m_service.RedeemCalls.Last().Body).RootElement.GetProperty("address").GetString(), Is.EqualTo("127.0.0.1"));
        }

        [Test]
        public async Task ABodyOverTheBoundOrOfAnotherTypeIsRefusedByTheHostBeforeThePageSeesIt()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage big = await Post(Form(field) + "&pad=" + new string('x', 20 * 1024), cookie))
                Assert.That((int)big.StatusCode, Is.EqualTo(413));
            using (HttpResponseMessage typed = await Post(Form(field), cookie, adjust: request => request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json")))
                Assert.That((int)typed.StatusCode, Is.AnyOf(400, 415));
        }

        [Test]
        public async Task TheMethodsAreGetHeadAndPostOnly()
        {
            Start();

            using (HttpClient client = Client())
            using (HttpResponseMessage put = await client.SendAsync(new HttpRequestMessage(HttpMethod.Put, m_url + "/password-reset")))
                Assert.That((int)put.StatusCode, Is.AnyOf(401, 404, 405));
        }

        // One Name field, read as the viewer's login reads it (brief 123 item C7)

        [Test]
        public async Task TheFormAsksForTheNameInOneFieldAndHasNoFirstOrLastField()
        {
            Start();

            (_, _, string html) = await OpenTheForm();

            Assert.That(Regex.Matches(html, "<input [^>]*name=\"([a-z0-9_]+)\"").Select(m => m.Groups[1].Value).ToArray(), Is.EquivalentTo(new[] { "form_token", "name", "code", "password", "password2" }));
            Assert.That(html, Does.Contain("<label for=\"name\">Name</label>"));
            Assert.That(html, Does.Not.Contain("First name").And.Not.Contain("Last name"));
        }

        [TestCase("Alice Jones", "Alice", "Jones")]
        [TestCase("alice.jones", "alice", "jones")]
        [TestCase("  Alice   Jones  ", "Alice", "Jones")]
        [TestCase("Carol", "Carol", "Resident")]
        [TestCase("First_Last", "First_Last", "Resident")]
        public async Task ANameTypedInTheOneFieldReachesTheAccountServiceAsFirstAndLastAsTheLoginReadsIt(string typed, string first, string last)
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpResponseMessage post = await Post("form_token=" + field + "&name=" + Uri.EscapeDataString(typed) + "&code=ABCDE-FGHJK-MNPQR-STVWX&password=" + Uri.EscapeDataString(NewPassword) + "&password2=" + Uri.EscapeDataString(NewPassword), cookie))
                Assert.That((int)post.StatusCode, Is.EqualTo(200));

            Dictionary<string, string> sent = JsonSerializer.Deserialize<Dictionary<string, string>>(m_service.RedeemCalls.Last().Body);
            Assert.That((sent["first"], sent["last"]), Is.EqualTo((first, last)));
        }

        [TestCase("a@b")]
        [TestCase("Alice Jones Smith")]
        [TestCase("")]
        [TestCase("   ")]
        public async Task WhatIsNoNameGetsTheSentenceOfAnyNameThatCannotBeUsedAndNobodyIsAsked(string typed)
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();
            int before = m_service.RedeemCalls.Count;

            using (HttpResponseMessage post = await Post("form_token=" + field + "&name=" + Uri.EscapeDataString(typed) + "&code=ABCDE-FGHJK-MNPQR-STVWX&password=" + Uri.EscapeDataString(NewPassword) + "&password2=" + Uri.EscapeDataString(NewPassword), cookie))
            {
                Assert.That((int)post.StatusCode, Is.EqualTo(200));
                Assert.That(await post.Content.ReadAsStringAsync(), Does.Contain(RefusedSentence));
            }
            Assert.That(m_service.RedeemCalls.Count, Is.EqualTo(before), "nobody was asked");
        }
    }
}
