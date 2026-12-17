using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Halcyon.ServiceHost;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>
    /// <c>/signup</c> in approval mode and <c>/signup/status</c> (ADR 0051 decision 6, brief 123 item C1 stage 4): the form that asks to join (a name and a note, no password), the page that shows the application code once
    /// and says to come back, the status page behind its own form token (waiting; approved, with the rest of the form: the password twice; one sentence for everything else), and the form that finishes the account. Every
    /// page is <c>no-store</c> and carries the headers of ADR 4.7; nothing a visitor typed is echoed unescaped or logged; a <c>GET</c> reads nothing from the query.
    /// </summary>
    [TestFixture]
    public class SignUpApprovalPageTests
    {
        private const string FormType = "application/x-www-form-urlencoded";
        private const string ApprovalOnly = "{\"outcome\":\"ok\",\"modes\":[\"approval\"],\"ask_note\":true}";
        private const string InviteAndApproval = "{\"outcome\":\"ok\",\"modes\":[\"invite\",\"approval\"],\"ask_note\":true}";
        private const string Code = "ABCDE-FGHJK-MNPQR-STVWX";

        private FakeAccountService m_service;
        private TempFolder m_folder;
        private ServiceApp m_app;
        private string m_url;

        [SetUp]
        public void Make()
        {
            m_service = new FakeAccountService();
            m_service.Reply = ApprovalOnly;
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
                Token = "grid-pages-approval-test-token-01",
                ContentDir = m_folder.Path,
                GridName = "Approval Grid",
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

        private async Task<HttpResponseMessage> Get(string path, HttpMethod method = null)
        {
            using (HttpClient client = Client())
                return await client.SendAsync(new HttpRequestMessage(method ?? HttpMethod.Get, m_url + path));
        }

        private async Task<HttpResponseMessage> Post(string path, string body, string cookie = null, string origin = "same")
        {
            using (HttpClient client = Client())
            {
                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_url + path) { Content = new StringContent(body, Encoding.UTF8, FormType) };
                if (cookie != null)
                    request.Headers.TryAddWithoutValidation("Cookie", cookie);
                if (origin == "same")
                    request.Headers.TryAddWithoutValidation("Origin", m_url);
                else if (origin != null)
                    request.Headers.TryAddWithoutValidation("Origin", origin);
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

        private static string[] InputNames(string html)
        {
            return Regex.Matches(html, "<(?:input|textarea) [^>]*name=\"([a-z0-9_]+)\"").Select(m => m.Groups[1].Value).ToArray();
        }

        /// <summary>A page (a form), its cookie and its form token field.</summary>
        private async Task<(string Cookie, string Field, string Html, HttpResponseMessage Page)> Open(string path)
        {
            HttpResponseMessage page = await Get(path);
            string html = await page.Content.ReadAsStringAsync();
            string setCookie = SetCookie(page);
            Assert.That(setCookie, Is.Not.Null, path + " sets the form cookie");
            Match cookie = Regex.Match(setCookie, "(halcyon_form=[A-Za-z0-9_-]+)");
            Match field = Regex.Match(html, "<input type=\"hidden\" name=\"form_token\" value=\"([A-Za-z0-9_-]+)\">");
            Assert.That(cookie.Success && field.Success, Is.True, html);
            return (cookie.Groups[1].Value, field.Groups[1].Value, html, page);
        }

        private async Task<(HttpResponseMessage Answer, string Html)> Apply(string name = "Alice Jones", string note = "Please let me in.")
        {
            (string cookie, string field, _, HttpResponseMessage page) = await Open("/signup");
            page.Dispose();
            string body = "form_token=" + field + "&step=apply&name=" + Uri.EscapeDataString(name) + "&note=" + Uri.EscapeDataString(note);
            HttpResponseMessage answer = await Post("/signup", body, cookie);
            return (answer, await answer.Content.ReadAsStringAsync());
        }

        private async Task<(HttpResponseMessage Answer, string Html)> CheckStatus(string code = Code)
        {
            (string cookie, string field, _, HttpResponseMessage page) = await Open("/signup/status");
            page.Dispose();
            HttpResponseMessage answer = await Post("/signup/status", "form_token=" + field + "&code=" + Uri.EscapeDataString(code), cookie);
            return (answer, await answer.Content.ReadAsStringAsync());
        }

        // The form that asks to join

        [Test]
        public async Task InApprovalModeTheFormAsksForANameAndANoteAndNoPassword()
        {
            Start();

            (_, _, string html, HttpResponseMessage page) = await Open("/signup");

            using (page)
            {
                Assert.That(InputNames(html), Is.EquivalentTo(new[] { "form_token", "step", "name", "note" }), "no password, no email address, no code");
                Assert.That(Regex.IsMatch(html, "<input [^>]*name=\"step\"[^>]*value=\"apply\""), Is.True);
                Assert.That(html, Does.Contain("<label for=\"note\">"));
                Assert.That(Regex.IsMatch(html, "<textarea [^>]*name=\"note\"[^>]*maxlength=\"500\"") || Regex.IsMatch(html, "<textarea [^>]*maxlength=\"500\"[^>]*name=\"note\""), Is.True, "the page says the limit the service enforces");
                Assert.That(html, Does.Contain("signup/status"), "and a way to a decided application");
                Assert.That(html, Does.Not.Contain("type=\"password\""));
                Assert.That(Header(page, "Cache-Control"), Is.EqualTo("no-store"));
            }
        }

        [Test]
        public async Task TheNoteIsNotAskedForWhenTheServiceSaysItIsNotWanted()
        {
            m_service.Reply = "{\"outcome\":\"ok\",\"modes\":[\"approval\"],\"ask_note\":false}";
            Start();

            (_, _, string html, HttpResponseMessage page) = await Open("/signup");

            using (page)
                Assert.That(InputNames(html), Is.EquivalentTo(new[] { "form_token", "step", "name" }));
        }

        [Test]
        public async Task WithInviteAndApprovalThePageHasBothFormsAndTheCodeOneRequiresACode()
        {
            m_service.Reply = InviteAndApproval;
            Start();

            (_, _, string html, HttpResponseMessage page) = await Open("/signup");

            using (page)
            {
                Assert.That(Regex.Matches(html, "<form ").Count, Is.EqualTo(2));
                Assert.That(InputNames(html), Is.EquivalentTo(new[] { "form_token", "code", "name", "password", "password2", "form_token", "step", "name", "note" }));
                Assert.That(Regex.IsMatch(html, "<input [^>]*name=\"code\"[^>]*required"), Is.True, "a code is how the first form lets you in");
            }
        }

        [Test]
        public async Task AnApplicationPostAsksTheAccountServiceOnceWithTheNameTheNoteAndTheCallersAddress()
        {
            Start();

            (HttpResponseMessage answer, _) = await Apply("Alice Jones", "Please let me in.");

            using (answer)
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
            AccountServiceCall call = m_service.ApplyCalls.Single();
            Assert.That(call.Authorization, Is.EqualTo("Bearer " + FakeAccountService.Token));
            JsonElement body = JsonDocument.Parse(call.Body).RootElement;
            Assert.That((body.GetProperty("first").GetString(), body.GetProperty("last").GetString(), body.GetProperty("note").GetString(), body.GetProperty("address").GetString()),
                Is.EqualTo(("Alice", "Jones", "Please let me in.", "127.0.0.1")));
            Assert.That(m_service.CreateCalls, Is.Empty, "an application makes no account");
        }

        [Test]
        public async Task AnApplicationFieldPastItsBoundIsTheFormsOwnErrorAndNothingIsForwardedOrWarned()
        {
            using LogCapture log = new LogCapture();
            m_service.ApplyStatus = 413;
            Start();

            (HttpResponseMessage first, string firstHtml) = await Apply(name: new string('a', 65));
            (HttpResponseMessage last, string lastHtml) = await Apply(name: "Alice " + new string('b', 10000));
            (HttpResponseMessage note, string noteHtml) = await Apply(note: new string('n', 2001));

            foreach ((HttpResponseMessage answer, string html, string sentence) in new[]
            {
                (first, firstHtml, "The name must be one word, or a first and a last name with a space or a dot between them, each of 1 to 32 letters, marks or digits."),
                (last, lastHtml, "The name must be one word, or a first and a last name with a space or a dot between them, each of 1 to 32 letters, marks or digits."),
                (note, noteHtml, "The note is too long: 2,000 characters at most."),
            })
            {
                using (answer)
                {
                    Assert.That((int)answer.StatusCode, Is.EqualTo(200), sentence);
                    Assert.That(html, Does.Contain(sentence));
                    Assert.That(InputNames(html), Does.Contain("step").And.Contain("note"), "the form is there again");
                }
            }
            Assert.That(m_service.ApplyCalls, Is.Empty);
            Assert.That(log.Text(), Does.Not.Contain("could not be asked"));
        }

        [Test]
        public async Task AnApplicationNoteAtTheBoundIsForwardedWholeForTheServiceToCut()
        {
            Start();
            string note = new string('n', 2000);

            (HttpResponseMessage answer, _) = await Apply(note: note);

            using (answer)
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
            Assert.That(JsonDocument.Parse(m_service.ApplyCalls.Single().Body).RootElement.GetProperty("note").GetString().Length, Is.EqualTo(2000));
        }

        [Test]
        public async Task AStatusCodePastItsBoundIsTheNotApprovedSentenceAndNothingIsForwarded()
        {
            using LogCapture log = new LogCapture();
            m_service.StatusStatus = 413;
            Start();

            (HttpResponseMessage answer, string html) = await CheckStatus(new string('c', 257));

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain("That application code cannot be used."));
            }
            Assert.That(m_service.StatusCalls, Is.Empty);
            Assert.That(log.Text(), Does.Not.Contain("could not be asked"));
        }

        [Test]
        public async Task TheAppliedPageShowsTheCodeOnceSaysHowLongAndWhereToComeBackAndIsNeverStored()
        {
            Start();

            (HttpResponseMessage answer, string html) = await Apply();

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(Regex.Matches(html, Regex.Escape(Code)).Count, Is.EqualTo(1), "shown once");
                Assert.That(html, Does.Contain("14 days"));
                Assert.That(html, Does.Contain("href=\"signup/status\""));
                Assert.That(html, Does.Contain("only time").Or.Contain("will not be shown again").IgnoreCase);
                Assert.That(Header(answer, "Cache-Control"), Is.EqualTo("no-store"), "the page that shows the code is never stored");
                Assert.That(Header(answer, "Referrer-Policy"), Is.EqualTo("same-origin"));
                Assert.That(SetCookie(answer), Is.Null);
                Assert.That(html, Does.Not.Contain("<script").IgnoreCase);
            }
        }

        [Test]
        public async Task ACodeThatIsNotACodeFromTheServiceIsNotShown()
        {
            m_service.ApplyReply = "{\"outcome\":\"applied\",\"code\":\"<script>alert(1)</script>\",\"days\":14}";
            Start();

            (HttpResponseMessage answer, string html) = await Apply();

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(503));
                Assert.That(html, Does.Not.Contain("<script").IgnoreCase.And.Not.Contain("alert(1)"));
            }
        }

        [TestCase("name_unavailable", "That name is not available.")]
        [TestCase("bad_first_name", "The name must be one word, or a first and a last name with a space or a dot between them, each of 1 to 32 letters, marks or digits.")]
        [TestCase("bad_last_name", "The name must be one word, or a first and a last name with a space or a dot between them, each of 1 to 32 letters, marks or digits.")]
        [TestCase("busy", "Sign-up is busy. Try again later.")]
        [TestCase("full", "Applications are closed for now. Try again later.")]
        public async Task EachClassOfRefusalIsOneSentenceAndTheFormIsShownAgainWithAFreshToken(string outcome, string sentence)
        {
            m_service.ApplyReply = "{\"outcome\":\"" + outcome + "\"}";
            Start();

            (HttpResponseMessage answer, string html) = await Apply();

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain(sentence));
                Assert.That(InputNames(html), Does.Contain("step").And.Contain("note"), "the form is there again");
                Assert.That(SetCookie(answer), Does.Contain("halcyon_form="), "with a fresh cookie and token");
                Assert.That(html, Does.Not.Contain(Code));
            }
        }

        [Test]
        public async Task AClosedAnswerIsTheClosedPage()
        {
            m_service.ApplyReply = "{\"outcome\":\"closed\"}";
            Start();

            (HttpResponseMessage answer, string html) = await Apply();

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain("Sign-up is closed."));
            }
        }

        [TestCase("{\"outcome\":\"error\"}", 500)]
        [TestCase("{\"outcome\":\"bad_request\"}", 400)]
        [TestCase("{\"outcome\":\"something_new\"}", 200)]
        [TestCase("garbage", 200)]
        [TestCase("", 404)]
        public async Task AnAccountServiceThatFailsOrSaysSomethingUnknownIsOneSentenceAndNeverACause(string reply, int status)
        {
            m_service.ApplyReply = reply;
            m_service.ApplyStatus = status;
            Start();

            (HttpResponseMessage answer, string html) = await Apply();

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(503));
                Assert.That(html, Does.Contain("Sign-up is not available right now. Try again later."));
                Assert.That(html, Does.Not.Contain("something_new").And.Not.Contain("garbage"));
            }
        }

        [Test]
        public async Task AValueTypedIsNeverEchoedUnescaped()
        {
            m_service.ApplyReply = "{\"outcome\":\"bad_first_name\"}";
            Start();

            (HttpResponseMessage answer, string html) = await Apply("<script>alert(1)</script> \"><img/src=x/onerror=alert(2)>", "<script>alert(3)</script>");

            using (answer)
            {
                Assert.That(html, Does.Not.Contain("<script").IgnoreCase);
                Assert.That(html, Does.Not.Contain("<img"));
                Assert.That(html, Does.Not.Contain("alert(3)"));
            }
        }

        [Test]
        public async Task AnApplicationPostThatCannotProveItsFormIsRefusedAndNobodyIsAsked()
        {
            Start();
            (string cookie, string field, _, HttpResponseMessage page) = await Open("/signup");
            page.Dispose();
            int calls = m_service.Calls.Count;

            using (HttpResponseMessage noCookie = await Post("/signup", "form_token=" + field + "&step=apply&name=Alice"))
            using (HttpResponseMessage otherSite = await Post("/signup", "form_token=" + field + "&step=apply&name=Alice", cookie, origin: "https://evil.example"))
            using (HttpResponseMessage twice = await Post("/signup", "form_token=" + field + "&step=apply&step=apply&name=Alice", cookie))
            {
                foreach (HttpResponseMessage refused in new[] { noCookie, otherSite, twice })
                {
                    Assert.That((int)refused.StatusCode, Is.EqualTo(400));
                    Assert.That(await refused.Content.ReadAsStringAsync(), Does.Contain(FormRefusal.Sentence));
                }
            }
            Assert.That(m_service.Calls, Has.Count.EqualTo(calls));
        }

        [Test]
        public async Task AnApplicationPostWhileApprovalIsNotAModeIsTheServicesClosedAnswerAndNothingIsMade()
        {
            m_service.Reply = "{\"outcome\":\"ok\",\"modes\":[\"invite\"]}";
            m_service.ApplyReply = "{\"outcome\":\"closed\"}";
            Start();
            (string cookie, string field, _, HttpResponseMessage page) = await Open("/signup");
            page.Dispose();

            using (HttpResponseMessage answer = await Post("/signup", "form_token=" + field + "&step=apply&name=Alice+Jones", cookie))
                Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain("Sign-up is closed."));
        }

        [Test]
        public async Task APostWithTheNameInTheQueryStringReadsNothingFromIt()
        {
            Start();
            (string cookie, string field, _, HttpResponseMessage page) = await Open("/signup");
            page.Dispose();

            using (await Post("/signup?name=FromQuery&note=FromQuery", "form_token=" + field + "&step=apply", cookie))
            {
            }

            Assert.That(m_service.ApplyCalls.Select(c => c.Body), Has.None.Contain("FromQuery"));
        }

        // The status page

        [Test]
        public async Task TheStatusPageIsAFormForTheCodeBehindItsOwnFormToken()
        {
            Start();

            (string cookie, string field, string html, HttpResponseMessage page) = await Open("/signup/status");

            using (page)
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                Assert.That(InputNames(html), Is.EquivalentTo(new[] { "form_token", "code" }));
                Assert.That(Regex.IsMatch(html, "<input [^>]*name=\"code\"[^>]*autocomplete=\"off\""), Is.True);
                Assert.That(Regex.IsMatch(html, "<input [^>]*name=\"code\"[^>]*value="), Is.False, "never filled in");
                Assert.That(Header(page, "Cache-Control"), Is.EqualTo("no-store"));
                Assert.That(Header(page, "X-Frame-Options"), Is.EqualTo("DENY"));
                Assert.That(Header(page, "Referrer-Policy"), Is.EqualTo("same-origin"));
                Assert.That(Header(page, "Content-Security-Policy"), Does.Contain("default-src 'none'").And.Contain("form-action 'self'"));
                Assert.That(Header(page, "X-Content-Type-Options"), Is.EqualTo("nosniff"));
                Assert.That(html, Does.Not.Contain("<script").IgnoreCase);
            }
            // The field of the sign-up form is not good for the status form.
            (string signupCookie, string signupField, _, HttpResponseMessage signupPage) = await Open("/signup");
            signupPage.Dispose();
            using (HttpResponseMessage crossed = await Post("/signup/status", "form_token=" + signupField + "&code=" + Code, signupCookie))
                Assert.That((int)crossed.StatusCode, Is.EqualTo(400), "one form's token proves nothing for another");
            Assert.That(cookie, Is.Not.Empty);
            Assert.That(field, Is.Not.Empty);
        }

        [Test]
        public async Task TheStatusPageIsClosedWhileApprovalIsNotAMode()
        {
            m_service.Reply = "{\"outcome\":\"ok\",\"modes\":[\"invite\"]}";
            Start();

            using (HttpResponseMessage page = await Get("/signup/status"))
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                Assert.That(await page.Content.ReadAsStringAsync(), Does.Contain("Sign-up is closed."));
                Assert.That(SetCookie(page), Is.Null);
            }
        }

        [Test]
        public async Task WithNoAccountServiceTheStatusPageSaysClosedAndAsksNobody()
        {
            Start(withService: false);

            using (HttpResponseMessage page = await Get("/signup/status"))
            {
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                Assert.That(await page.Content.ReadAsStringAsync(), Does.Contain("Sign-up is closed."));
            }
            using (HttpResponseMessage post = await Post("/signup/status", "form_token=x&code=" + Code, "halcyon_form=x"))
                Assert.That((int)post.StatusCode, Is.EqualTo(400));
            Assert.That(m_service.Calls, Is.Empty);
        }

        [Test]
        public async Task AGetReadsNothingFromTheQueryStringAndAHeadAsksNobody()
        {
            Start();
            int before = m_service.Calls.Count;

            using (HttpResponseMessage page = await Get("/signup/status?code=" + Code))
                Assert.That(await page.Content.ReadAsStringAsync(), Does.Not.Contain(Code));
            using (HttpResponseMessage head = await Get("/signup/status", HttpMethod.Head))
            {
                Assert.That((int)head.StatusCode, Is.EqualTo(200));
                Assert.That(await head.Content.ReadAsStringAsync(), Is.Empty);
                Assert.That(SetCookie(head), Is.Null);
            }

            Assert.That(m_service.StatusCalls, Is.Empty, "the code in a query is never asked about");
            Assert.That(m_service.Calls.Count - before, Is.EqualTo(1), "the GET asked the options and nothing else; the HEAD asked nobody");
        }

        [Test]
        public async Task AStatusPostAsksTheServiceWithTheCodeAsTypedAndTheCallersAddress()
        {
            Start();

            (HttpResponseMessage answer, _) = await CheckStatus("abcde fghjk mnpqr stvwx");

            answer.Dispose();
            JsonElement body = JsonDocument.Parse(m_service.StatusCalls.Single().Body).RootElement;
            Assert.That((body.GetProperty("code").GetString(), body.GetProperty("address").GetString()), Is.EqualTo(("abcde fghjk mnpqr stvwx", "127.0.0.1")));
        }

        [Test]
        public async Task WaitingSaysSoAndShowsTheFormAgainWithoutTheCode()
        {
            m_service.StatusReply = "{\"outcome\":\"waiting\"}";
            Start();

            (HttpResponseMessage answer, string html) = await CheckStatus();

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain("still waiting"));
                Assert.That(html, Does.Not.Contain(Code));
                Assert.That(InputNames(html), Is.EquivalentTo(new[] { "form_token", "code" }));
                Assert.That(Header(answer, "Cache-Control"), Is.EqualTo("no-store"));
            }
        }

        [Test]
        public async Task NotApprovedIsOneSentenceWhateverTheReason()
        {
            m_service.StatusReply = "{\"outcome\":\"not_approved\"}";
            Start();

            (HttpResponseMessage answer, string html) = await CheckStatus();

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain("not approved").Or.Contain("cannot be used").IgnoreCase);
                Assert.That(html, Does.Not.Contain("rejected").IgnoreCase.And.Not.Contain("expired").IgnoreCase.And.Not.Contain("unknown").IgnoreCase, "it does not say which");
            }
        }

        [Test]
        public async Task ApprovedShowsTheNameAndTheRestOfTheFormTheTwoPasswords()
        {
            m_service.StatusReply = "{\"outcome\":\"approved\",\"first\":\"Alice\",\"last\":\"Jones\",\"name\":\"Alice Jones\"}";
            Start();

            (HttpResponseMessage answer, string html) = await CheckStatus();

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain("Alice Jones"));
                Assert.That(InputNames(html), Is.EquivalentTo(new[] { "form_token", "step", "code", "name", "password", "password2" }));
                Assert.That(Regex.IsMatch(html, "<input [^>]*name=\"step\"[^>]*value=\"finish\""), Is.True);
                Assert.That(Regex.IsMatch(html, "<input [^>]*name=\"password\"[^>]*type=\"password\"|<input [^>]*type=\"password\"[^>]*name=\"password\""), Is.True);
                Assert.That(html, Does.Contain("autocomplete=\"new-password\""));
                Assert.That(html, Does.Contain("action=\"../signup\""), "it finishes at the sign-up form's own address");
                Assert.That(SetCookie(answer), Does.Contain("halcyon_form="), "with a fresh cookie and the token of the sign-up form");
                Assert.That(Header(answer, "Cache-Control"), Is.EqualTo("no-store"));
            }
        }

        [Test]
        public async Task TheApprovedFormHasTheTermsBoxWhileSignUpAsksForThemAndLinksTheTermsPageFromItsOwnAddress()
        {
            m_service.Reply = "{\"outcome\":\"ok\",\"modes\":[\"approval\"],\"ask_note\":true,\"terms\":true}";
            m_service.StatusReply = "{\"outcome\":\"approved\",\"first\":\"Alice\",\"last\":\"Jones\",\"name\":\"Alice Jones\"}";
            Start();

            (HttpResponseMessage answer, string html) = await CheckStatus();

            using (answer)
            {
                Assert.That(InputNames(html), Is.EquivalentTo(new[] { "form_token", "step", "code", "name", "password", "password2", "agree_to_terms" }));
                Assert.That(html, Does.Contain("<a href=\"../terms\">"), "the form is at /signup/status, so the terms page is one level up");
            }
        }

        [Test]
        public async Task ANameTheServiceAnswersIsEscapedOnTheApprovedPageAndInItsHiddenFields()
        {
            m_service.StatusReply = "{\"outcome\":\"approved\",\"first\":\"\\\"><script>alert(1)</script>\",\"last\":\"<img src=x onerror=alert(2)>\",\"name\":\"<script>alert(1)</script> x\"}";
            Start();

            (HttpResponseMessage answer, string html) = await CheckStatus();

            using (answer)
            {
                Assert.That(html, Does.Not.Contain("<script").IgnoreCase);
                Assert.That(html, Does.Not.Contain("<img"));
            }
        }

        [Test]
        public async Task ASingleNameIsApprovedAsOneWordInTheForm()
        {
            m_service.StatusReply = "{\"outcome\":\"approved\",\"first\":\"Zoe\",\"last\":\"\",\"name\":\"Zoe\"}";
            Start();

            (HttpResponseMessage answer, string html) = await CheckStatus();

            using (answer)
                Assert.That(Regex.IsMatch(html, "<input [^>]*name=\"name\"[^>]*value=\"Zoe\""), Is.True);
        }

        [TestCase("busy", "Sign-up is busy. Try again later.")]
        [TestCase("closed", "Sign-up is closed.")]
        public async Task BusyAndClosedAreTheirOwnSentences(string outcome, string sentence)
        {
            m_service.StatusReply = "{\"outcome\":\"" + outcome + "\"}";
            Start();

            (HttpResponseMessage answer, string html) = await CheckStatus();

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain(sentence));
            }
        }

        [TestCase("{\"outcome\":\"error\"}", 500)]
        [TestCase("{\"outcome\":\"approved\"}", 200)]
        [TestCase("garbage", 200)]
        [TestCase("", 404)]
        public async Task AFailureOrAnApprovalWithNoNameIsOneSentenceAndNeverACause(string reply, int status)
        {
            m_service.StatusReply = reply;
            m_service.StatusStatus = status;
            Start();

            (HttpResponseMessage answer, string html) = await CheckStatus();

            using (answer)
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(503));
                Assert.That(html, Does.Contain("Sign-up is not available right now. Try again later."));
            }
        }

        [Test]
        public async Task AStatusPostThatCannotProveItsFormIsRefusedAndNobodyIsAsked()
        {
            Start();
            (string cookie, string field, _, HttpResponseMessage page) = await Open("/signup/status");
            page.Dispose();

            using (HttpResponseMessage noCookie = await Post("/signup/status", "form_token=" + field + "&code=" + Code))
            using (HttpResponseMessage wrongField = await Post("/signup/status", "form_token=" + field.Substring(1) + "&code=" + Code, cookie))
            using (HttpResponseMessage otherSite = await Post("/signup/status", "form_token=" + field + "&code=" + Code, cookie, origin: "https://evil.example"))
            using (HttpResponseMessage twice = await Post("/signup/status", "form_token=" + field + "&code=" + Code + "&code=" + Code, cookie))
            {
                foreach (HttpResponseMessage refused in new[] { noCookie, wrongField, otherSite, twice })
                {
                    Assert.That((int)refused.StatusCode, Is.EqualTo(400));
                    Assert.That(await refused.Content.ReadAsStringAsync(), Does.Contain(FormRefusal.Sentence));
                }
            }
            Assert.That(m_service.StatusCalls, Is.Empty);
        }

        [Test]
        public async Task ACodeTypedIsNeverEchoedUnescapedOnTheStatusPage()
        {
            m_service.StatusReply = "{\"outcome\":\"not_approved\"}";
            Start();

            (HttpResponseMessage answer, string html) = await CheckStatus("<script>alert(1)</script>");

            using (answer)
            {
                Assert.That(html, Does.Not.Contain("<script").IgnoreCase);
                Assert.That(html, Does.Not.Contain("alert(1)"));
            }
        }

        // Finishing

        [Test]
        public async Task TheFinishFormPostsTheCodeTheNameAndThePasswordToSignupCreateAndShowsTheNewAccount()
        {
            m_service.StatusReply = "{\"outcome\":\"approved\",\"first\":\"Alice\",\"last\":\"Jones\",\"name\":\"Alice Jones\"}";
            m_service.CreateReply = "{\"outcome\":\"created\",\"first\":\"Alice\",\"last\":\"Jones\",\"name\":\"Alice Jones\"}";
            Start();
            (HttpResponseMessage approvedAnswer, string approvedHtml, string cookie) = await CheckStatusKeepingTheCookie();
            approvedAnswer.Dispose();
            string field = Regex.Match(approvedHtml, "name=\"form_token\" value=\"([A-Za-z0-9_-]+)\"").Groups[1].Value;

            using (HttpResponseMessage made = await Post("/signup", "form_token=" + field + "&step=finish&code=" + Uri.EscapeDataString(Code) + "&name=Alice+Jones&password=a-good-password&password2=a-good-password", cookie))
            {
                Assert.That((int)made.StatusCode, Is.EqualTo(200));
                string html = await made.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain("Alice Jones").And.Contain("log in").IgnoreCase);
                Assert.That(html, Does.Not.Contain("a-good-password"));
            }
            JsonElement call = JsonDocument.Parse(m_service.CreateCalls.Single().Body).RootElement;
            Assert.That((call.GetProperty("first").GetString(), call.GetProperty("last").GetString(), call.GetProperty("code").GetString(), call.GetProperty("password").GetString()), Is.EqualTo(("Alice", "Jones", Code, "a-good-password")));
        }

        private async Task<(HttpResponseMessage Answer, string Html, string Cookie)> CheckStatusKeepingTheCookie()
        {
            (string statusCookie, string statusField, _, HttpResponseMessage page) = await Open("/signup/status");
            page.Dispose();
            HttpResponseMessage answer = await Post("/signup/status", "form_token=" + statusField + "&code=" + Uri.EscapeDataString(Code), statusCookie);
            string cookie = Regex.Match(SetCookie(answer), "(halcyon_form=[A-Za-z0-9_-]+)").Groups[1].Value;
            return (answer, await answer.Content.ReadAsStringAsync(), cookie);
        }

        [TestCase("bad_password", "The password must be 8 to 128 characters, with no control character.")]
        public async Task AMistypedPasswordShowsTheApprovedFormAgainWithoutAskingForTheCodeAgain(string outcome, string sentence)
        {
            m_service.StatusReply = "{\"outcome\":\"approved\",\"first\":\"Alice\",\"last\":\"Jones\",\"name\":\"Alice Jones\"}";
            m_service.CreateReply = "{\"outcome\":\"" + outcome + "\"}";
            Start();
            (HttpResponseMessage approvedAnswer, string approvedHtml, string cookie) = await CheckStatusKeepingTheCookie();
            approvedAnswer.Dispose();
            string field = Regex.Match(approvedHtml, "name=\"form_token\" value=\"([A-Za-z0-9_-]+)\"").Groups[1].Value;

            using (HttpResponseMessage again = await Post("/signup", "form_token=" + field + "&step=finish&code=" + Uri.EscapeDataString(Code) + "&name=Alice+Jones&password=short&password2=short", cookie))
            {
                string html = await again.Content.ReadAsStringAsync();
                Assert.That(html, Does.Contain(sentence));
                Assert.That(InputNames(html), Is.EquivalentTo(new[] { "form_token", "step", "code", "name", "password", "password2" }), "the approved form is there again");
                Assert.That(html, Does.Contain("Alice Jones"));
                Assert.That(html, Does.Not.Contain("short"));
            }
        }

        [Test]
        public async Task TwoPasswordsThatDifferShowTheApprovedFormAgainAndNobodyIsAskedToMakeAnAccount()
        {
            m_service.StatusReply = "{\"outcome\":\"approved\",\"first\":\"Alice\",\"last\":\"Jones\",\"name\":\"Alice Jones\"}";
            Start();
            (HttpResponseMessage approvedAnswer, string approvedHtml, string cookie) = await CheckStatusKeepingTheCookie();
            approvedAnswer.Dispose();
            string field = Regex.Match(approvedHtml, "name=\"form_token\" value=\"([A-Za-z0-9_-]+)\"").Groups[1].Value;

            using (HttpResponseMessage again = await Post("/signup", "form_token=" + field + "&step=finish&code=" + Uri.EscapeDataString(Code) + "&name=Alice+Jones&password=a-good-password&password2=another-password", cookie))
                Assert.That(await again.Content.ReadAsStringAsync(), Does.Contain("The two passwords are not the same."));
            Assert.That(m_service.CreateCalls, Is.Empty);
        }

        [Test]
        public async Task ANameTakenMeanwhileSaysSoAndThatTheApplicationIsOver()
        {
            m_service.StatusReply = "{\"outcome\":\"approved\",\"first\":\"Alice\",\"last\":\"Jones\",\"name\":\"Alice Jones\"}";
            m_service.CreateReply = "{\"outcome\":\"name_unavailable\"}";
            Start();
            (HttpResponseMessage approvedAnswer, string approvedHtml, string cookie) = await CheckStatusKeepingTheCookie();
            approvedAnswer.Dispose();
            string field = Regex.Match(approvedHtml, "name=\"form_token\" value=\"([A-Za-z0-9_-]+)\"").Groups[1].Value;

            using (HttpResponseMessage taken = await Post("/signup", "form_token=" + field + "&step=finish&code=" + Uri.EscapeDataString(Code) + "&name=Alice+Jones&password=a-good-password&password2=a-good-password", cookie))
            {
                string html = await taken.Content.ReadAsStringAsync();
                Assert.That((int)taken.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain("That name is no longer available").And.Contain("apply again").IgnoreCase);
                Assert.That(InputNames(html), Does.Contain("note").Or.Contain("name"), "and the form to apply again");
            }
        }

        [Test]
        public async Task ACodeThatNoLongerWorksAtTheFinishIsTheNotApprovedSentence()
        {
            m_service.StatusReply = "{\"outcome\":\"approved\",\"first\":\"Alice\",\"last\":\"Jones\",\"name\":\"Alice Jones\"}";
            m_service.CreateReply = "{\"outcome\":\"bad_code\"}";
            Start();
            (HttpResponseMessage approvedAnswer, string approvedHtml, string cookie) = await CheckStatusKeepingTheCookie();
            approvedAnswer.Dispose();
            string field = Regex.Match(approvedHtml, "name=\"form_token\" value=\"([A-Za-z0-9_-]+)\"").Groups[1].Value;

            using (HttpResponseMessage gone = await Post("/signup", "form_token=" + field + "&step=finish&code=" + Uri.EscapeDataString(Code) + "&name=Alice+Jones&password=a-good-password&password2=a-good-password", cookie))
                Assert.That(await gone.Content.ReadAsStringAsync(), Does.Contain("not approved").Or.Contain("cannot be used").IgnoreCase);
        }

        // The routes the host lets through

        [Test]
        public void TheStatusPageIsAPublicFormOnAnExactPathAndNoOtherPathIsOpened()
        {
            Start();

            IEnumerable<TokenExemptRoute> forms = m_app.TokenExemptions.Where(r => r.Mode == TokenExemptionMode.PublicForm);
            Assert.That(forms.Select(r => (r.Path, r.IsPrefix, string.Join(",", r.Methods))).OrderBy(r => r.Path),
                Is.EqualTo(new[] { ("/account/sign-in", false, "GET,HEAD,POST"), ("/password-reset", false, "GET,HEAD,POST"), ("/signup", false, "GET,HEAD,POST"), ("/signup/status", false, "GET,HEAD,POST") }));
            Assert.That(m_app.TokenExemptions.Where(r => r.Mode == TokenExemptionMode.Public).Select(r => r.Path).OrderBy(p => p),
                Is.EqualTo(new[] { "/about", "/destinations", "/help", "/splash", "/status", "/terms" }), "the six old paths are what they were");
        }

        // One Name field, read as the viewer's login reads it (brief 123 item C7)

        [Test]
        public async Task TheApplicationFormHasOneNameFieldAndNoFirstOrLastField()
        {
            Start();

            (_, _, string html, HttpResponseMessage page) = await Open("/signup");
            page.Dispose();

            Assert.That(InputNames(html), Is.EquivalentTo(new[] { "form_token", "step", "name", "note" }));
            Assert.That(html, Does.Contain("<label for=\"name2\">Name</label>").And.Not.Contain("First name").And.Not.Contain("Last name"));
        }

        [TestCase("Alice Jones", "Alice", "Jones")]
        [TestCase("alice.jones", "alice", "jones")]
        [TestCase("  Alice   Jones  ", "Alice", "Jones")]
        [TestCase("Carol", "Carol", "Resident")]
        public async Task AnApplicationNameTypedInTheOneFieldReachesTheAccountServiceAsFirstAndLast(string typed, string first, string last)
        {
            Start();

            (HttpResponseMessage answer, _) = await Apply(typed);

            using (answer)
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
            JsonElement body = JsonDocument.Parse(m_service.ApplyCalls.Single().Body).RootElement;
            Assert.That((body.GetProperty("first").GetString(), body.GetProperty("last").GetString()), Is.EqualTo((first, last)));
        }

        [TestCase("a@b")]
        [TestCase("Alice Jones Smith")]
        [TestCase("")]
        public async Task AnApplicationNameThatIsNoNameGetsTheNameSentenceAndNobodyIsAsked(string typed)
        {
            Start();

            (HttpResponseMessage answer, string html) = await Apply(typed);

            using (answer)
                Assert.That(html, Does.Contain("The name must be one word, or a first and a last name"));
            Assert.That(m_service.ApplyCalls, Is.Empty);
        }

        [TestCase("Alice", "Jones", "Alice Jones")]
        [TestCase("Zoe", "", "Zoe")]
        [TestCase("Zoe", "Resident", "Zoe")]
        public async Task TheApprovedFormCarriesTheNameInOneHiddenFieldAndItPostsBackAsFirstAndLast(string first, string last, string written)
        {
            m_service.StatusReply = "{\"outcome\":\"approved\",\"first\":\"" + first + "\",\"last\":\"" + last + "\",\"name\":\"" + written + "\"}";
            m_service.CreateReply = "{\"outcome\":\"created\",\"first\":\"x\",\"last\":\"y\",\"name\":\"x y\"}";
            Start();

            (HttpResponseMessage answer, string html) = await CheckStatus();
            using (answer)
            {
                Assert.That(InputNames(html), Is.EquivalentTo(new[] { "form_token", "step", "code", "name", "password", "password2" }));
                Assert.That(Regex.IsMatch(html, "<input type=\"hidden\" name=\"name\" value=\"" + written + "\">"), Is.True, html);
            }

            (string cookie, string field, _, HttpResponseMessage page) = await Open("/signup/status");
            page.Dispose();
            (string cookie2, string field2, _, HttpResponseMessage page2) = await Open("/signup");
            page2.Dispose();
            using (HttpResponseMessage made = await Post("/signup", "form_token=" + field2 + "&step=finish&code=" + Uri.EscapeDataString(Code) + "&name=" + Uri.EscapeDataString(written) + "&password=a-good-password&password2=a-good-password", cookie2))
                Assert.That((int)made.StatusCode, Is.EqualTo(200));
            JsonElement call = JsonDocument.Parse(m_service.CreateCalls.Single().Body).RootElement;
            Assert.That((call.GetProperty("first").GetString(), call.GetProperty("last").GetString()), Is.EqualTo((first, last == "" ? "Resident" : last)));
        }
    }
}
