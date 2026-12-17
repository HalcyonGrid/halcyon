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
        private const string OpenOnly = "{\"outcome\":\"ok\",\"modes\":[\"open\"]}";
        private const string TypedCode = "ABCDE-FGHJK-MNPQR-STVWX";

        private FakeAccountService m_service;
        private TempFolder m_folder;
        private ServiceApp m_app;
        private string m_url;

        [SetUp]
        public void Make()
        {
            m_service = new FakeAccountService();
            m_service.Reply = OpenOnly;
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
                Assert.That(Header(page, "Referrer-Policy"), Is.EqualTo("same-origin"));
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
                Assert.That(Header(page, "Referrer-Policy"), Is.EqualTo("same-origin"));
                Assert.That(Header(page, "X-Frame-Options"), Is.EqualTo("DENY"));
                Assert.That(Header(page, "X-Content-Type-Options"), Is.EqualTo("nosniff"));
            }
        }

        [Test]
        public async Task AGetChangesNothingAndReadsNothingFromTheQueryString()
        {
            Start();

            using (HttpResponseMessage page = await Get("/signup?name=%3Cscript%3Ealert(1)%3C/script%3E&last=x&code=abcd-efgh&form_token=zzz"))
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

        // The form's fields and sentences (ADR 4.3, 4.4)

        private static readonly string[] CollectedFields = { "form_token", "name", "password", "password2" };

        private static string[] InputNames(string html)
        {
            return Regex.Matches(html, "<input [^>]*name=\"([a-z0-9_]+)\"").Select(m => m.Groups[1].Value).ToArray();
        }

        private async Task<(HttpResponseMessage Answer, string Html)> SubmitSignUp(string first = "Alice", string last = "Jones", string password = "a-good-password", string password2 = null, string extra = "", string forwardedFor = null)
        {
            (string cookie, string field, _) = await OpenTheForm();
            string body = "form_token=" + field + "&name=" + Uri.EscapeDataString(last.Length == 0 ? first : first + " " + last)
                + "&password=" + Uri.EscapeDataString(password) + "&password2=" + Uri.EscapeDataString(password2 ?? password) + extra;
            HttpResponseMessage answer = await Post(body, cookie);
            return (answer, await answer.Content.ReadAsStringAsync());
        }

        [Test]
        public async Task TheFormCollectsTheNameAndThePasswordTwiceAndNothingElse()
        {
            Start();

            (_, _, string html) = await OpenTheForm();

            Assert.That(InputNames(html), Is.EquivalentTo(CollectedFields), "no email address, no date of birth, no real name, no code when no mode asks for one");
            Assert.That(Regex.IsMatch(html, "<input [^>]*name=\"password\"[^>]*type=\"password\"|<input [^>]*type=\"password\"[^>]*name=\"password\""), Is.True);
            Assert.That(Regex.IsMatch(html, "<input [^>]*name=\"password2\"[^>]*type=\"password\"|<input [^>]*type=\"password\"[^>]*name=\"password2\""), Is.True);
            foreach (string name in new[] { "name", "password", "password2" })
                Assert.That(html, Does.Contain("<label for=\"" + name + "\">"), name + " has a label");
            Assert.That(html, Does.Contain("autocomplete=\"new-password\""), "a password manager is told it is a new password");
            Assert.That(html, Does.Contain("<button type=\"submit\">"));
        }

        // The terms box (ADR 0051 decision 8.3, brief 123 item C2)

        private const string TermsOptions = "{\"outcome\":\"ok\",\"modes\":[\"open\"],\"terms\":true}";
        private const string TermsSentence = "To make an account you need to agree to the terms.";

        [Test]
        public async Task WhenSignUpAsksForTheTermsTheFormHasABoxWithALinkToThePageAndNothingElseChanges()
        {
            m_service.Reply = TermsOptions;
            Start();

            (_, _, string html) = await OpenTheForm();

            Assert.That(InputNames(html), Is.EquivalentTo(CollectedFields.Concat(new[] { "agree_to_terms" })));
            Assert.That(Regex.IsMatch(html, "<input [^>]*name=\"agree_to_terms\"[^>]*type=\"checkbox\"|<input [^>]*type=\"checkbox\"[^>]*name=\"agree_to_terms\""), Is.True);
            Assert.That(Regex.IsMatch(html, "<input [^>]*name=\"agree_to_terms\"[^>]*checked"), Is.False, "never ticked for the visitor: the tick is the agreement");
            Assert.That(html, Does.Contain("<label for=\"agree_to_terms\">"));
            Assert.That(html, Does.Contain("<a href=\"terms\">"), "a link to the terms page, which sits beside /signup");
            Assert.That(html, Does.Not.Contain("<script").IgnoreCase);
        }

        [TestCase("{\"outcome\":\"ok\",\"modes\":[\"open\"]}")]
        [TestCase("{\"outcome\":\"ok\",\"modes\":[\"open\"],\"terms\":false}")]
        [TestCase("{\"outcome\":\"ok\",\"modes\":[\"open\"],\"terms\":\"yes\"}")]
        public async Task WithNoTermsKeyOrANonTrueOneTheFormHasNoBox(string reply)
        {
            m_service.Reply = reply;
            Start();

            (_, _, string html) = await OpenTheForm();

            Assert.That(InputNames(html), Is.EquivalentTo(CollectedFields));
            Assert.That(html, Does.Not.Contain("agree_to_terms"));
        }

        [Test]
        public async Task ATickedBoxIsForwardedAsTrueAndAnUntickedOneIsNotForwardedAtAll()
        {
            m_service.Reply = TermsOptions;
            m_service.CreateReply = "{\"outcome\":\"created\",\"first\":\"Alice\",\"last\":\"Jones\",\"name\":\"Alice Jones\"}";
            Start();

            (HttpResponseMessage ticked, _) = await SubmitSignUp(extra: "&agree_to_terms=1");
            ticked.Dispose();
            (HttpResponseMessage unticked, _) = await SubmitSignUp(extra: "");
            unticked.Dispose();

            System.Text.Json.JsonElement first = System.Text.Json.JsonDocument.Parse(m_service.CreateCalls[0].Body).RootElement;
            System.Text.Json.JsonElement second = System.Text.Json.JsonDocument.Parse(m_service.CreateCalls[1].Body).RootElement;
            Assert.That(first.GetProperty("agree_to_terms").ValueKind, Is.EqualTo(System.Text.Json.JsonValueKind.True));
            Assert.That(second.TryGetProperty("agree_to_terms", out _), Is.False, "the account service decides what a missing box means");
        }

        [TestCase("on")]
        [TestCase("true")]
        [TestCase("")]
        [TestCase("0")]
        public async Task OnlyTheBoxTheFormMakesIsAnAgreementSoAnyOtherValueIsNotOne(string value)
        {
            m_service.Reply = TermsOptions;
            m_service.CreateReply = "{\"outcome\":\"terms_required\"}";
            Start();

            (HttpResponseMessage answer, string html) = await SubmitSignUp(extra: "&agree_to_terms=" + value);

            using (answer)
            {
                Assert.That(html, Does.Contain(TermsSentence));
                Assert.That(System.Text.Json.JsonDocument.Parse(m_service.CreateCalls.Single().Body).RootElement.TryGetProperty("agree_to_terms", out _), Is.False);
            }
        }

        [Test]
        public async Task TermsRequiredShowsTheFormAgainWithOneSentenceAndFillsNothingIn()
        {
            m_service.Reply = TermsOptions;
            m_service.CreateReply = "{\"outcome\":\"terms_required\"}";
            Start();

            (HttpResponseMessage answer, string html) = await SubmitSignUp(first: "Alice", password: "typed-password-1");

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain(TermsSentence));
                Assert.That(InputNames(html), Is.EquivalentTo(CollectedFields.Concat(new[] { "agree_to_terms" })), "the form again, to try once more");
                Assert.That(html, Does.Not.Contain("typed-password-1"));
                Assert.That(html, Does.Not.Contain("value=\"Alice\""));
            }
        }

        [Test]
        public async Task TheBoxSentOnceIsTheOnlyWayItComesAndTwoOfThemIsNotAFormThisPageMade()
        {
            m_service.Reply = TermsOptions;
            Start();

            (HttpResponseMessage answer, _) = await SubmitSignUp(extra: "&agree_to_terms=1&agree_to_terms=1");

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));
                Assert.That(m_service.CreateCalls, Is.Empty);
            }
        }

        [Test]
        public async Task TheLastNameMayBeLeftEmptyAndTheFormSaysSo()
        {
            Start();

            (_, _, string html) = await OpenTheForm();

            Assert.That(Regex.IsMatch(html, "<input [^>]*name=\"last\"[^>]*required"), Is.False, "the last name is not required: an account with a first name alone is a single-name account");
            Assert.That(html, Does.Contain("single name").IgnoreCase);
        }

        [Test]
        public async Task AGoodPostAsksTheAccountServiceOnceWithTheCallersAddressAndTheNameAndShowsTheNameAsStored()
        {
            m_service.CreateReply = "{\"outcome\":\"created\",\"first\":\"Alice\",\"last\":\"Jones\",\"name\":\"Alice Jones\"}";
            Start();

            (HttpResponseMessage answer, string html) = await SubmitSignUp();

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain("Alice Jones"));
                Assert.That(html, Does.Contain("log in").IgnoreCase);
                Assert.That(html, Does.Not.Contain("a-good-password"));
                Assert.That(Header(answer, "Cache-Control"), Is.EqualTo("no-store"));
            }
            AccountServiceCall call = m_service.CreateCalls.Single();
            Assert.That(call.Authorization, Is.EqualTo("Bearer " + FakeAccountService.Token));
            System.Text.Json.JsonElement body = System.Text.Json.JsonDocument.Parse(call.Body).RootElement;
            Assert.That((body.GetProperty("first").GetString(), body.GetProperty("last").GetString(), body.GetProperty("password").GetString()), Is.EqualTo(("Alice", "Jones", "a-good-password")));
            Assert.That(body.GetProperty("address").GetString(), Is.EqualTo("127.0.0.1"), "the browser's address, here the TCP peer: no proxy is trusted");
        }

        // Every field is bounded before it is forwarded (review N4)

        private const string NameSentence = "The name must be one word, or a first and a last name with a space or a dot between them, each of 1 to 32 letters, marks or digits.";
        private const string PasswordSentence = "The password must be 8 to 128 characters, with no control character.";
        private const string CodeSentence = "That invitation code is not valid.";

        [Test]
        public async Task AFieldPastItsBoundIsTheFormsOwnErrorNotA503AndTheAccountServiceIsNotAskedOrWarned()
        {
            // The service refuses a request body over 16 KiB with a 413, which the page used to turn into the generic "not available" 503 and a once-a-minute warning, so a stranger could trigger that line at will.
            using Halcyon.ServiceHost.Tests.Contract.LogCapture log = new Halcyon.ServiceHost.Tests.Contract.LogCapture();
            m_service.CreateStatus = 413;
            Start();

            foreach (string value in new[] { new string('a', 65), new string('b', 10000) })
            {
                (HttpResponseMessage first, string firstHtml) = await SubmitSignUp(first: value);
                (HttpResponseMessage last, string lastHtml) = await SubmitSignUp(last: value);
                foreach ((HttpResponseMessage answer, string html, string sentence) in new[] { (first, firstHtml, NameSentence), (last, lastHtml, NameSentence) })
                {
                    using (answer)
                    {
                        Assert.That((int)answer.StatusCode, Is.EqualTo(200), sentence);
                        Assert.That(html, Does.Contain(sentence));
                        Assert.That(html, Does.Not.Contain(value), "what was typed is not echoed");
                    }
                }
            }

            (HttpResponseMessage password, string passwordHtml) = await SubmitSignUp(password: new string('p', 257), password2: new string('p', 257));
            (HttpResponseMessage again, string againHtml) = await SubmitSignUp(password: "a-good-password", password2: new string('q', 257));
            (HttpResponseMessage code, string codeHtml) = await SubmitSignUp(extra: "&code=" + new string('c', 257));
            foreach ((HttpResponseMessage answer, string html, string sentence) in new[] { (password, passwordHtml, PasswordSentence), (again, againHtml, PasswordSentence), (code, codeHtml, CodeSentence) })
            {
                using (answer)
                {
                    Assert.That((int)answer.StatusCode, Is.EqualTo(200), sentence);
                    Assert.That(html, Does.Contain(sentence));
                    Assert.That(html, Does.Not.Contain("pppppppp").And.Not.Contain("qqqqqqqq").And.Not.Contain("cccccccc"), "what was typed is not echoed");
                }
            }

            Assert.That(m_service.CreateCalls, Is.Empty, "nothing over a bound is forwarded");
            Assert.That(log.Text(), Does.Not.Contain("could not be asked"));
        }

        [Test]
        public async Task AFieldAtItsBoundIsForwardedAsTyped()
        {
            Start();
            string name = new string('a', 64);
            string password = new string('p', 256);

            (HttpResponseMessage answer, _) = await SubmitSignUp(first: name, last: name, password: password, extra: "&code=" + new string('c', 256));

            using (answer)
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
            System.Text.Json.JsonElement body = System.Text.Json.JsonDocument.Parse(m_service.CreateCalls.Single().Body).RootElement;
            Assert.That((body.GetProperty("first").GetString().Length, body.GetProperty("last").GetString().Length, body.GetProperty("password").GetString().Length, body.GetProperty("code").GetString().Length), Is.EqualTo((64, 64, 256, 256)));
        }

        // The cookie and https (review N6)

        [Test]
        public void WithAnAccountServiceAndNoHttpsPublicUrlStartUpWarnsOnceAndNamesTheKeysNotTheirValues()
        {
            using Halcyon.ServiceHost.Tests.Contract.LogCapture log = new Halcyon.ServiceHost.Tests.Contract.LogCapture();

            Start(settings => settings.PublicUrl = "http://grid.example.test");

            string[] warnings = log.Lines(log4net.Core.Level.Warn).Where(l => l.Contains("public_url") && l.Contains("account_service_url")).ToArray();
            Assert.That(warnings, Has.Length.EqualTo(1));
            Assert.That(warnings[0], Does.Contain("https").And.Contain("[GridPages]"));
            Assert.That(log.Text(), Does.Not.Contain(FakeAccountService.Token).And.Not.Contain("grid.example.test").And.Not.Contain(m_service.BaseUrl), "the keys are named, never their values");
        }

        [Test]
        public void WithAnAccountServiceAndNoPublicUrlAtAllStartUpWarnsToo()
        {
            using Halcyon.ServiceHost.Tests.Contract.LogCapture log = new Halcyon.ServiceHost.Tests.Contract.LogCapture();

            Start();

            Assert.That(log.Lines(log4net.Core.Level.Warn).Count(l => l.Contains("public_url") && l.Contains("account_service_url")), Is.EqualTo(1));
        }

        [Test]
        public void WithAnHttpsPublicUrlOrNoAccountServiceStartUpDoesNotWarnAboutIt()
        {
            using Halcyon.ServiceHost.Tests.Contract.LogCapture log = new Halcyon.ServiceHost.Tests.Contract.LogCapture();

            Start(settings => settings.PublicUrl = "https://grid.example.test");
            m_app.Dispose();
            Start(settings => settings.PublicUrl = "http://grid.example.test", withService: false);

            Assert.That(log.Lines(log4net.Core.Level.Warn).Count(l => l.Contains("public_url") && l.Contains("account_service_url")), Is.EqualTo(0));
        }

        [Test]
        public async Task ABehindAProxyTheAddressIsTheClientTheProxyNamedAndOnlyThenFromATrustedProxy()
        {
            m_service.CreateReply = "{\"outcome\":\"created\",\"first\":\"Alice\",\"last\":\"Jones\",\"name\":\"Alice Jones\"}";
            Start(settings => settings.TrustedProxies = Halcyon.Framework.TrustedProxies.Parse("127.0.0.1"));
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpClient client = Client())
            {
                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_url + "/signup")
                {
                    Content = new StringContent("form_token=" + field + "&name=Alice+Jones&password=a-good-password&password2=a-good-password", Encoding.UTF8, FormType),
                };
                request.Headers.TryAddWithoutValidation("Cookie", cookie);
                request.Headers.TryAddWithoutValidation("Origin", m_url);
                request.Headers.TryAddWithoutValidation("X-Forwarded-For", "203.0.113.9");
                using (await client.SendAsync(request))
                {
                }
            }

            Assert.That(System.Text.Json.JsonDocument.Parse(m_service.CreateCalls.Single().Body).RootElement.GetProperty("address").GetString(), Is.EqualTo("203.0.113.9"));
        }

        [TestCase("name_unavailable", "That name is not available.")]
        [TestCase("bad_first_name", "The name must be one word, or a first and a last name with a space or a dot between them, each of 1 to 32 letters, marks or digits.")]
        [TestCase("bad_last_name", "The name must be one word, or a first and a last name with a space or a dot between them, each of 1 to 32 letters, marks or digits.")]
        [TestCase("bad_password", "The password must be 8 to 128 characters, with no control character.")]
        [TestCase("busy", "Sign-up is busy. Try again later.")]
        [TestCase("closed", "Sign-up is closed.")]
        public async Task EachClassOfRefusalIsOneSentenceAndTheFormIsShownAgainWithAFreshToken(string outcome, string sentence)
        {
            m_service.CreateReply = "{\"outcome\":\"" + outcome + "\"}";
            Start();

            (HttpResponseMessage answer, string html) = await SubmitSignUp(password: "typed-password-1");

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain(sentence));
                Assert.That(html, Does.Not.Contain("typed-password-1"), "a password is never printed back");
                Assert.That(Header(answer, "Cache-Control"), Is.EqualTo("no-store"));
                if (outcome != "closed")
                {
                    Assert.That(InputNames(html), Is.EquivalentTo(CollectedFields), "the form again, to try once more");
                    Assert.That(SetCookie(answer), Does.Contain("halcyon_form="), "with a fresh cookie and field");
                }
            }
        }

        [TestCase("{\"outcome\":\"error\"}", 500)]
        [TestCase("{\"outcome\":\"bad_request\"}", 400)]
        [TestCase("{\"outcome\":\"something_new\"}", 200)]
        [TestCase("garbage", 200)]
        [TestCase("", 404)]
        public async Task AnAccountServiceThatFailsOrSaysSomethingUnknownIsOneSentenceAndNeverACause(string reply, int status)
        {
            m_service.CreateReply = reply;
            m_service.CreateStatus = status;
            Start();

            (HttpResponseMessage answer, string html) = await SubmitSignUp();

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(503));
                Assert.That(html, Does.Contain("Sign-up is not available right now. Try again later."));
                Assert.That(html, Does.Not.Contain("something_new").And.Not.Contain("garbage"));
            }
            Assert.That(m_service.CreateCalls, Has.Count.EqualTo(1), "a post is never retried");
        }

        [Test]
        public async Task AnAccountServiceThatNeverAnswersTheCreateIsTheSameSentenceAfterTheTimeout()
        {
            Start();
            (string cookie, string field, _) = await OpenTheForm();
            m_service.Hang = true;

            using (HttpResponseMessage answer = await Post("form_token=" + field + "&name=Alice+Jones&password=a-good-password&password2=a-good-password", cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(503));
                Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain("Sign-up is not available right now. Try again later."));
            }
        }

        [Test]
        public async Task TwoPasswordsThatDifferAreRefusedByThePageAndNobodyIsAsked()
        {
            Start();

            (HttpResponseMessage answer, string html) = await SubmitSignUp(password: "typed-password-1", password2: "typed-password-2");

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain("The two passwords are not the same."));
                Assert.That(html, Does.Not.Contain("typed-password"));
            }
            Assert.That(m_service.CreateCalls, Is.Empty);
        }

        [Test]
        public async Task AValueTypedIsNeverEchoedUnescapedAndAPasswordNeverAtAll()
        {
            m_service.CreateReply = "{\"outcome\":\"bad_first_name\"}";
            Start();

            (HttpResponseMessage answer, string html) = await SubmitSignUp(first: "<script>alert(1)</script>", last: "\"><img/src=x/onerror=alert(2)>", password: "p<script>alert(3)");

            using (answer)
            {
                Assert.That(html, Does.Not.Contain("<script").IgnoreCase);
                Assert.That(html, Does.Not.Contain("<img"));
                Assert.That(html, Does.Not.Contain("alert(3)"));
                Assert.That(html, Does.Not.Contain("onerror=alert(2)>"));
            }
        }

        [Test]
        public async Task ANameTheServiceAnswersIsEscapedOnTheSuccessPage()
        {
            m_service.CreateReply = "{\"outcome\":\"created\",\"first\":\"<script>alert(1)</script>\",\"last\":\"x\",\"name\":\"<script>alert(1)</script> x\"}";
            Start();

            (HttpResponseMessage answer, string html) = await SubmitSignUp();

            using (answer)
                Assert.That(html, Does.Not.Contain("<script").IgnoreCase);
        }

        [Test]
        public async Task APostWithTheNameInTheQueryStringReadsNothingFromIt()
        {
            m_service.CreateReply = "{\"outcome\":\"bad_first_name\"}";
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpClient client = Client())
            {
                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_url + "/signup?name=FromQuery&password=FromQuery1")
                {
                    Content = new StringContent("form_token=" + field, Encoding.UTF8, FormType),
                };
                request.Headers.TryAddWithoutValidation("Cookie", cookie);
                request.Headers.TryAddWithoutValidation("Origin", m_url);
                using (await client.SendAsync(request))
                {
                }
            }

            Assert.That(m_service.CreateCalls.Select(c => c.Body), Has.None.Contain("FromQuery"), "the first name and the password were not in the form, so they were not read from anywhere");
        }

        [Test]
        public async Task AFieldSentTwiceIsRefusedWithThePlainPageAndNobodyIsAsked()
        {
            Start();

            (HttpResponseMessage answer, string html) = await SubmitSignUp(extra: "&name=Mallory");

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));
                Assert.That(html, Does.Contain(FormRefusal.Sentence));
            }
            Assert.That(m_service.CreateCalls, Is.Empty);
        }

        // The routes the host lets through

        [Test]
        public void SignUpIsAPublicFormOnAnExactPathAndTheSixOldPathsAreStillPublicPages()
        {
            Start();

            TokenExemptRoute form = m_app.TokenExemptions.Single(r => r.Mode == TokenExemptionMode.PublicForm && r.Path == "/signup");
            Assert.That((form.Path, form.IsPrefix, form.Methods), Is.EqualTo(("/signup", false, new[] { "GET", "HEAD", "POST" })));
            Assert.That(m_app.TokenExemptions.Where(r => r.Mode == TokenExemptionMode.Public).Select(r => r.Path).OrderBy(p => p),
                Is.EqualTo(new[] { "/about", "/destinations", "/help", "/splash", "/status", "/terms" }));
        }
        // The invitation code (ADR 0051 decision 5, brief 123 item C1 stage 3)

        private static string[] CodeFields { get { return new[] { "form_token", "code", "name", "password", "password2" }; } }

        [TestCase("{\"outcome\":\"ok\",\"modes\":[\"invite\"]}", true, true)]
        [TestCase("{\"outcome\":\"ok\",\"modes\":[\"invite\",\"open\"]}", true, false)]
        [TestCase("{\"outcome\":\"ok\",\"modes\":[\"open\"]}", false, false)]
        public async Task TheFormAsksForACodeOnlyWhenInviteIsAModeAndRequiresItOnlyWhenInviteIsTheOnlyWay(string reply, bool shown, bool required)
        {
            m_service.Reply = reply;
            Start();

            (_, _, string html) = await OpenTheForm();

            Assert.That(InputNames(html), Is.EquivalentTo(shown ? CodeFields : CollectedFields));
            if (shown)
            {
                Match input = Regex.Match(html, "<input [^>]*name=\"code\"[^>]*>");
                Assert.That(input.Value, Does.Contain("type=\"text\"").And.Contain("autocomplete=\"off\"").And.Contain("spellcheck=\"false\""));
                Assert.That(input.Value.Contains(" required"), Is.EqualTo(required));
                Assert.That(html, Does.Contain("<label for=\"code\">"));
                Assert.That(Regex.IsMatch(input.Value, "value="), Is.False, "the code field is never filled in");
            }
        }

        [Test]
        public async Task ACodeIsPostedAsTypedToTheAccountServiceAndNothingElseIsDoneWithIt()
        {
            m_service.Reply = "{\"outcome\":\"ok\",\"modes\":[\"invite\"]}";
            m_service.CreateReply = "{\"outcome\":\"created\",\"first\":\"Alice\",\"last\":\"Jones\",\"name\":\"Alice Jones\"}";
            Start();

            (HttpResponseMessage answer, string html) = await SubmitSignUp(extra: "&code=" + Uri.EscapeDataString(" " + TypedCode.ToLowerInvariant() + " "));

            using (answer)
            {
                Assert.That(html, Does.Not.Contain("ABCDE").IgnoreCase, "a code is not printed back");
                Assert.That(answer.Headers.Location, Is.Null, "no redirect: a code is never in a URL");
            }
            AccountServiceCall call = m_service.CreateCalls.Single();
            Assert.That(call.Path, Does.Not.Contain("ABCDE").IgnoreCase);
            System.Text.Json.JsonElement body = System.Text.Json.JsonDocument.Parse(call.Body).RootElement;
            Assert.That(body.GetProperty("code").GetString(), Is.EqualTo(" " + TypedCode.ToLowerInvariant() + " "), "sent as typed: the service normalises");
        }

        [Test]
        public async Task APostWithNoCodeSendsNoCodeProperty()
        {
            m_service.CreateReply = "{\"outcome\":\"created\",\"first\":\"Alice\",\"last\":\"Jones\",\"name\":\"Alice Jones\"}";
            Start();

            (HttpResponseMessage answer, _) = await SubmitSignUp();
            answer.Dispose();

            Assert.That(System.Text.Json.JsonDocument.Parse(m_service.CreateCalls.Single().Body).RootElement.TryGetProperty("code", out _), Is.False);
        }

        [Test]
        public async Task ABadCodeIsOneSentenceAndTheFormIsShownAgainEmptyWithAFreshToken()
        {
            m_service.Reply = "{\"outcome\":\"ok\",\"modes\":[\"invite\"]}";
            m_service.CreateReply = "{\"outcome\":\"bad_code\"}";
            Start();

            (HttpResponseMessage answer, string html) = await SubmitSignUp(extra: "&code=" + TypedCode, password: "typed-password-1");

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain("That invitation code is not valid."));
                Assert.That(html, Does.Not.Contain("ABCDE").And.Not.Contain("typed-password-1").And.Not.Contain("Alice"), "nothing typed is printed back");
                Assert.That(InputNames(html), Is.EquivalentTo(CodeFields), "the form again, with the code field");
                Assert.That(SetCookie(answer), Does.Contain("halcyon_form="));
                Assert.That(Header(answer, "Cache-Control"), Is.EqualTo("no-store"));
            }
        }

        [Test]
        public async Task ACodeIsNeverEchoedWhateverElseTheServiceRefuses()
        {
            m_service.Reply = "{\"outcome\":\"ok\",\"modes\":[\"invite\"]}";
            m_service.CreateReply = "{\"outcome\":\"bad_first_name\"}";
            Start();

            (HttpResponseMessage answer, string html) = await SubmitSignUp(extra: "&code=%22%3E%3Cscript%3Ealert(9)%3C%2Fscript%3E" + TypedCode);

            using (answer)
            {
                Assert.That(html, Does.Not.Contain("alert(9)").And.Not.Contain("ABCDE"));
            }
        }

        [Test]
        public async Task ACodeFieldSentTwiceIsRefusedWithThePlainPageAndNobodyIsAsked()
        {
            m_service.Reply = "{\"outcome\":\"ok\",\"modes\":[\"invite\"]}";
            Start();

            (HttpResponseMessage answer, string html) = await SubmitSignUp(extra: "&code=" + TypedCode + "&code=" + TypedCode);

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(400));
                Assert.That(html, Does.Not.Contain("ABCDE"));
            }
            Assert.That(m_service.CreateCalls, Is.Empty);
        }

        [Test]
        public async Task ACodeInTheQueryStringIsNotRead()
        {
            m_service.Reply = "{\"outcome\":\"ok\",\"modes\":[\"invite\"]}";
            Start();
            (string cookie, string field, _) = await OpenTheForm();

            using (HttpClient client = Client())
            {
                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_url + "/signup?code=" + TypedCode)
                {
                    Content = new StringContent("form_token=" + field + "&name=Alice+Jones&password=a-good-password&password2=a-good-password", Encoding.UTF8, FormType),
                };
                request.Headers.TryAddWithoutValidation("Cookie", cookie);
                request.Headers.TryAddWithoutValidation("Origin", m_url);
                using (await client.SendAsync(request))
                {
                }
            }

            Assert.That(System.Text.Json.JsonDocument.Parse(m_service.CreateCalls.Single().Body).RootElement.TryGetProperty("code", out _), Is.False);
        }


        // One Name field, read as the viewer's login reads it (brief 123 item C7)

        [Test]
        public async Task TheFormHasOneNameFieldAndNoFirstOrLastField()
        {
            Start();

            (_, _, string html) = await OpenTheForm();

            Assert.That(InputNames(html), Is.EquivalentTo(CollectedFields));
            Assert.That(html, Does.Not.Contain("name=\"first\"").And.Not.Contain("name=\"last\"").And.Not.Contain("First name").And.Not.Contain("Last name"));
            Assert.That(html, Does.Contain("<label for=\"name\">Name</label>"));
        }

        private async Task<(HttpResponseMessage Answer, string Html)> SubmitName(string typed)
        {
            (string cookie, string field, _) = await OpenTheForm();
            HttpResponseMessage answer = await Post("form_token=" + field + "&name=" + Uri.EscapeDataString(typed) + "&password=a-good-password&password2=a-good-password", cookie);
            return (answer, await answer.Content.ReadAsStringAsync());
        }

        [TestCase("Alice Jones", "Alice", "Jones")]
        [TestCase("alice.jones", "alice", "jones")]
        [TestCase("  Alice   Jones  ", "Alice", "Jones")]
        [TestCase("Carol", "Carol", "Resident")]
        [TestCase("First_Last", "First_Last", "Resident")]
        public async Task ANameTypedInTheOneFieldReachesTheAccountServiceAsFirstAndLastAsTheLoginReadsIt(string typed, string first, string last)
        {
            m_service.CreateReply = "{\"outcome\":\"created\",\"first\":\"x\",\"last\":\"y\",\"name\":\"x y\"}";
            Start();

            (HttpResponseMessage answer, _) = await SubmitName(typed);

            using (answer)
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
            System.Text.Json.JsonElement body = System.Text.Json.JsonDocument.Parse(m_service.CreateCalls.Single().Body).RootElement;
            Assert.That((body.GetProperty("first").GetString(), body.GetProperty("last").GetString()), Is.EqualTo((first, last)));
        }

        [TestCase("a@b")]
        [TestCase("alice@grid.example")]
        [TestCase("Alice Jones Smith")]
        [TestCase("")]
        [TestCase("   ")]
        public async Task WhatIsNoNameGetsTheNameSentenceAndNobodyIsAsked(string typed)
        {
            Start();

            (HttpResponseMessage answer, string html) = await SubmitName(typed);

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain(NameSentence));
                Assert.That(html, Does.Not.Contain("The first name").And.Not.Contain("The last name"), "the sentence speaks of the name, not of a part of it");
            }
            Assert.That(m_service.CreateCalls, Is.Empty);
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

        // The pages answer a path that matches no endpoint with a 404 (owner decision of 2026-12-16).
        protected override bool UnknownPathsAre404 { get { return true; } }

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
            foreach (string route in new[] { "/splash", "/terms", "/about", "/help", "/destinations", "/status", "/signup", "/signup/status", "/password-reset" })
                yield return new ExemptProbe("GET", route);
            yield return new ExemptProbe("HEAD", "/password-reset");
            yield return new ExemptProbe("POST", "/password-reset", 400, "x=1") { ContentType = "application/x-www-form-urlencoded", NoTokenFormBody = "x=1", NoTokenFormStatus = 400 };
            yield return new ExemptProbe("GET", "/account/sign-in");
            yield return new ExemptProbe("HEAD", "/account/sign-in");
            yield return new ExemptProbe("POST", "/account/sign-in", 400, "x=1") { ContentType = "application/x-www-form-urlencoded", NoTokenFormBody = "x=1", NoTokenFormStatus = 400 };
            yield return new ExemptProbe("HEAD", "/signup");
            yield return new ExemptProbe("POST", "/signup", 400, "x=1") { ContentType = "application/x-www-form-urlencoded", NoTokenFormBody = "x=1", NoTokenFormStatus = 400 };
            yield return new ExemptProbe("HEAD", "/signup/status");
            yield return new ExemptProbe("POST", "/signup/status", 400, "x=1") { ContentType = "application/x-www-form-urlencoded", NoTokenFormBody = "x=1", NoTokenFormStatus = 400 };

            // The browser session's pages, with an account service nothing listens on: every visitor is the plain page, the viewer's post is refused and a sign-out with no proof changes nothing.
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
    }
}
