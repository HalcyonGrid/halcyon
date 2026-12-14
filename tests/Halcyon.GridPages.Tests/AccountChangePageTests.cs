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
    /// The account page's forms that change something, and the guards on them (ADR 0051 decision 11, brief 123 item C4 stage 3): change the password, accept the terms, make, revoke and clear an invitation code. Each is
    /// a <c>POST</c> with the session's anti-forgery value in the form (compared in fixed time), from this site's own origin, with <b>the password asked again</b>; a request that fails one of those changes nothing and gets
    /// the page back. The pages never say who the resident is in a call: the session value goes to the account service and the account service finds the account. The account service is a stand-in that applies a change
    /// only for a live session and the right password.
    /// </summary>
    [TestFixture]
    public class AccountChangePageTests
    {
        private const string FormType = "application/x-www-form-urlencoded";
        private const string Https = "https://grid.example";
        private const string NewPassword = "a brand new password";

        private FakeAccountService m_service;
        private TempFolder m_folder;
        private ServiceApp m_app;
        private string m_url;
        private string m_publicUrl;
        private string m_session;
        private string m_anti;

        /// <summary>One form of the account page: where it posts and the fields of a good post (the anti-forgery value is added).</summary>
        private sealed record Form(string Name, string Path, string Route, Func<Dictionary<string, string>> Good);

        private static readonly Form[] Forms =
        {
            new Form("password", "/account/password", "account/password", () => new Dictionary<string, string> { ["password"] = FakeAccountService.RightPassword, ["new_password"] = NewPassword, ["new_password2"] = NewPassword }),
            new Form("terms", "/account/terms", "account/terms", () => new Dictionary<string, string> { ["password"] = FakeAccountService.RightPassword, ["terms_version"] = "2026-12-09" }),
            new Form("make", "/account/invites", "account/invites", () => new Dictionary<string, string> { ["password"] = FakeAccountService.RightPassword, ["lifetime"] = "168", ["label"] = "a friend" }),
            new Form("revoke", "/account/invites/revoke", "account/invites", () => new Dictionary<string, string> { ["password"] = FakeAccountService.RightPassword, ["id"] = "11111111-1111-1111-1111-111111111111" }),
            new Form("clear", "/account/invites/clear", "account/invites", () => new Dictionary<string, string> { ["password"] = FakeAccountService.RightPassword, ["id"] = "22222222-2222-2222-2222-222222222222" }),
        };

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

        private void Start(string publicUrl = Https)
        {
            m_publicUrl = publicUrl;
            GridPagesSettings settings = new GridPagesSettings
            {
                Token = "grid-pages-session-test-token-01",
                ContentDir = m_folder.Path,
                GridName = "Change Grid",
                ListenAddress = "127.0.0.1",
                Port = 0,
                PublicUrl = publicUrl,
                AccountServiceUrl = m_service.BaseUrl,
                AccountServiceToken = FakeAccountService.Token,
            };
            m_app = ServiceProgram.CreateApp(GridPagesService.CreateDefinition(_ => (null, null)), settings);
            m_app.Start();
            m_url = m_app.Addresses.First().Replace("[::]", "127.0.0.1").TrimEnd('/');
            (m_session, m_anti) = m_service.NewSession();
        }

        private string Cookie => "halcyon_session=" + m_session;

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

        /// <summary>A form post: the fields in order, the cookie, an origin ("same", a value or null for none) and optionally a <c>Sec-Fetch-Site</c>.</summary>
        private async Task<HttpResponseMessage> Post(string path, IEnumerable<KeyValuePair<string, string>> fields, string cookie, string origin = "same", string fetchSite = null)
        {
            using (HttpClient client = Client())
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_url + path) { Content = new FormUrlEncodedContent(fields) })
            {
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

        private List<KeyValuePair<string, string>> Fields(Form form, Action<Dictionary<string, string>> adjust = null, bool antiForgery = true)
        {
            Dictionary<string, string> good = form.Good();
            adjust?.Invoke(good);
            List<KeyValuePair<string, string>> fields = new List<KeyValuePair<string, string>>();
            if (antiForgery)
                fields.Add(new KeyValuePair<string, string>("anti_forgery", m_anti));
            fields.AddRange(good);
            return fields;
        }

        /// <summary>The way back to the account page, relative to the form's own address: one level up from <c>/account/password</c>, two from <c>/account/invites/revoke</c>.</summary>
        private static string UpToTheAccountPage(Form form)
        {
            return form.Path.Count(c => c == '/') == 3 ? "../../account" : "../account";
        }

        private static string[] SetCookies(HttpResponseMessage response)
        {
            return response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string> values) ? values.ToArray() : Array.Empty<string>();
        }

        private static string Header(HttpResponseMessage response, string name)
        {
            return response.Headers.TryGetValues(name, out IEnumerable<string> values) ? String.Join(",", values)
                : response.Content.Headers.TryGetValues(name, out IEnumerable<string> contentValues) ? String.Join(",", contentValues) : null;
        }

        private static JsonElement BodyOf(AccountServiceCall call)
        {
            return JsonDocument.Parse(call.Body).RootElement.Clone();
        }

        // The table: every changing form, every way to get it wrong

        public static IEnumerable<TestCaseData> EveryForm()
        {
            foreach (Form form in Forms)
                yield return new TestCaseData(form.Name);
        }

        [TestCaseSource(nameof(EveryForm))]
        public async Task EveryWayToGetAChangingFormWrongChangesNothingAndGivesTheSamePageBack(string name)
        {
            Start();
            Form form = Forms.Single(f => f.Name == name);

            // (what is wrong, the post, the status that comes back, a sentence the page must carry)
            (string What, Func<Task<HttpResponseMessage>> Send, int Status, string Sentence)[] attempts =
            {
                ("no anti-forgery value", () => Post(form.Path, Fields(form, antiForgery: false), Cookie), 400, "could not be checked"),
                ("a wrong anti-forgery value", () => Post(form.Path, Fields(form).Select(f => f.Key == "anti_forgery" ? KeyValuePair.Create(f.Key, new string('Q', 43)) : f).ToList(), Cookie), 400, "could not be checked"),
                ("another session's anti-forgery value", () => Post(form.Path, Fields(form).Select(f => f.Key == "anti_forgery" ? KeyValuePair.Create(f.Key, m_service.NewSession().AntiForgery) : f).ToList(), Cookie), 400, "could not be checked"),
                ("the anti-forgery value twice", () => Post(form.Path, Fields(form).Prepend(KeyValuePair.Create("anti_forgery", m_anti)).ToList(), Cookie), 400, "could not be checked"),
                ("another origin", () => Post(form.Path, Fields(form), Cookie, origin: "https://evil.example"), 400, "could not be checked"),
                ("no origin", () => Post(form.Path, Fields(form), Cookie, origin: null), 400, "could not be checked"),
                ("a cross-site fetch", () => Post(form.Path, Fields(form), Cookie, fetchSite: "cross-site"), 400, "could not be checked"),
                ("no password", () => Post(form.Path, Fields(form, f => f.Remove("password")), Cookie), 200, "password"),
                ("an empty password", () => Post(form.Path, Fields(form, f => f["password"] = String.Empty), Cookie), 200, "password"),
                ("a wrong password", () => Post(form.Path, Fields(form, f => f["password"] = "a wrong password"), Cookie), 200, "not right"),
            };

            foreach ((string what, Func<Task<HttpResponseMessage>> send, int status, string sentence) in attempts)
            {
                using (HttpResponseMessage answer = await send())
                {
                    string html = await answer.Content.ReadAsStringAsync();
                    Assert.That((int)answer.StatusCode, Is.EqualTo(status), what);
                    Assert.That(html, Does.Contain(sentence), what);
                    Assert.That(html, Does.Not.Contain("a wrong password").And.Not.Contain(NewPassword), what + ": no password is ever repeated");
                    Assert.That(SetCookies(answer), Is.Empty, what + ": the session stands");
                    Assert.That(Header(answer, "Cache-Control"), Is.EqualTo("no-store"), what);
                    if (status == 200)
                        Assert.That(html, Does.Contain("Your account").And.Contain("Alice Jones"), what + ": the account page comes back");
                }

                Assert.That(m_service.Changes, Is.Empty, "nothing was changed by: " + what);
                Assert.That(m_service.IsAlive(m_session), Is.True, what);
            }
        }

        [TestCaseSource(nameof(EveryForm))]
        public async Task ARefusedFormIsNeverForwardedAndAWrongPasswordIsTheOnlyOneThatIs(string name)
        {
            Start();
            Form form = Forms.Single(f => f.Name == name);

            (await Post(form.Path, Fields(form, antiForgery: false), Cookie)).Dispose();
            (await Post(form.Path, Fields(form), Cookie, origin: "https://evil.example")).Dispose();
            (await Post(form.Path, Fields(form, f => f.Remove("password")), Cookie)).Dispose();
            (await Post(form.Path, Fields(form, f => f["password"] = String.Empty), Cookie)).Dispose();
            Assert.That(m_service.ChangeTries, Is.Empty, "a post that fails before the password is typed costs the account service nothing");

            (await Post(form.Path, Fields(form, f => f["password"] = "a wrong password"), Cookie)).Dispose();

            Assert.That(m_service.ChangeTries, Has.Count.EqualTo(1), "a wrong password is asked of the account service, which counts it as a login's");
            Assert.That(m_service.Changes, Is.Empty);
        }

        [TestCaseSource(nameof(EveryForm))]
        public async Task AVisitorWithNoSessionGetsThePlainPageAndNothingIsAsked(string name)
        {
            Start();
            Form form = Forms.Single(f => f.Name == name);

            foreach (string cookie in new[] { null, "halcyon_session=" + new string('Q', 43), "halcyon_session=short", "other=1" })
            {
                using (HttpResponseMessage answer = await Post(form.Path, Fields(form), cookie))
                {
                    string html = await answer.Content.ReadAsStringAsync();
                    Assert.That((int)answer.StatusCode, Is.EqualTo(200), cookie);
                    Assert.That(html, Does.Contain("viewer"));
                    Assert.That(html, Does.Not.Contain("<form"), "no form, and none that asks for a password");
                }
            }

            Assert.That(m_service.ChangeTries, Is.Empty);
            Assert.That(m_service.Changes, Is.Empty);
        }

        [TestCaseSource(nameof(EveryForm))]
        public async Task AGetToAChangingAddressChangesNothingAndSendsTheVisitorToTheAccountPage(string name)
        {
            Start();
            Form form = Forms.Single(f => f.Name == name);

            using (HttpResponseMessage answer = await Get(form.Path + "?password=" + FakeAccountService.RightPassword + "&anti_forgery=" + m_anti, Cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(303));
                Assert.That(answer.Headers.Location?.OriginalString, Is.EqualTo(UpToTheAccountPage(form)));
                Assert.That(SetCookies(answer), Is.Empty);
            }

            Assert.That(m_service.ChangeTries, Is.Empty);
            Assert.That(m_service.Changes, Is.Empty);
        }

        // Each form, done right

        [Test]
        public async Task ChangingThePasswordSendsTheSessionTheAddressAndBothPasswordsAndNoAccountAndEndsThePagesSession()
        {
            Start();
            Form form = Forms[0];

            using (HttpResponseMessage answer = await Post(form.Path, Fields(form), Cookie))
            {
                string html = await answer.Content.ReadAsStringAsync();
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain("password was changed"));
                string[] cookies = SetCookies(answer);
                Assert.That(cookies, Has.Length.EqualTo(1));
                Assert.That(cookies[0], Does.StartWith("halcyon_session=;").And.Contain("Max-Age=0"), "every browser session ended, this one too, so the cookie goes");
                Assert.That(html, Does.Not.Contain(NewPassword).And.Not.Contain(FakeAccountService.RightPassword));
            }

            AccountServiceCall call = m_service.ChangeTries.Single();
            Assert.That(call.Path, Is.EqualTo("/account-service/v1/account/password"));
            JsonElement body = BodyOf(call);
            Assert.That(body.GetProperty("session").GetString(), Is.EqualTo(m_session));
            Assert.That(body.GetProperty("password").GetString(), Is.EqualTo(FakeAccountService.RightPassword));
            Assert.That(body.GetProperty("new_password").GetString(), Is.EqualTo(NewPassword));
            Assert.That(body.TryGetProperty("address", out JsonElement address), Is.True, "the throttle counts the visitor's address");
            Assert.That(address.GetString(), Is.EqualTo("127.0.0.1"));
            foreach (string name in new[] { "user_id", "account", "id", "user", "anti_forgery", "new_password2" })
                Assert.That(body.TryGetProperty(name, out _), Is.False, "the call names no account and carries nothing the service does not use: " + name);
            Assert.That(m_service.Changes, Is.EqualTo(new[] { "account/password/password" }));
            Assert.That(m_service.IsAlive(m_session), Is.False);
        }

        [Test]
        public async Task TwoNewPasswordsThatDifferAreRefusedByThePageBeforeAnyCall()
        {
            Start();
            Form form = Forms[0];

            using (HttpResponseMessage answer = await Post(form.Path, Fields(form, f => f["new_password2"] = "something else entirely"), Cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(await answer.Content.ReadAsStringAsync(), Does.Contain("not the same"));
            }

            Assert.That(m_service.ChangeTries, Is.Empty);
        }

        [Test]
        public async Task AcceptingTheTermsAsksThePasswordAndRedirectsToTheAccountPage()
        {
            Start();
            Form form = Forms[1];

            using (HttpResponseMessage answer = await Post(form.Path, Fields(form), Cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(303));
                Assert.That(answer.Headers.Location?.OriginalString, Is.EqualTo("../account"));
                Assert.That(SetCookies(answer), Is.Empty, "the session goes on");
            }

            Assert.That(m_service.Changes, Is.EqualTo(new[] { "account/terms/accept" }));
            JsonElement body = BodyOf(m_service.ChangeTries.Single());
            Assert.That(body.GetProperty("action").GetString(), Is.EqualTo("accept"));
            Assert.That(body.GetProperty("session").GetString(), Is.EqualTo(m_session));
            Assert.That(body.TryGetProperty("user_id", out _), Is.False);
            Assert.That(body.GetProperty("version").GetString(), Is.EqualTo("2026-12-09"), "the account service is told which version the resident saw");
        }

        [Test]
        public async Task TheTermsFormCarriesTheVersionItShowsAndNothingAcceptsAnotherOne()
        {
            Start();

            string page = await (await Get("/account", Cookie)).Content.ReadAsStringAsync();
            Assert.That(page, Does.Match("<input type=\"hidden\" name=\"terms_version\" value=\"2026-12-09\">"));

            // The operator raised the version while the form was open: the service says stale, the page says so, nothing is accepted, and the page shows the new version.
            Form form = Forms[1];
            m_service.TermsVersion = "2027-01-01";
            using (HttpResponseMessage answer = await Post(form.Path, Fields(form), Cookie))
            {
                string html = await answer.Content.ReadAsStringAsync();
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(html.ToLowerInvariant(), Does.Contain("terms changed"));
                Assert.That(html, Does.Contain("2027-01-01"));
                Assert.That(html, Does.Not.Contain("stale"));
            }
            Assert.That(m_service.Changes, Is.Empty);
        }

        [TestCase("long")]
        [TestCase("none")]
        public async Task ATermsPostWithNoVersionOrALongOneIsStaleAndAsksNobody(string how)
        {
            Start();
            Form form = Forms[1];
            List<KeyValuePair<string, string>> fields = Fields(form, good =>
            {
                if (how == "none")
                    good.Remove("terms_version");
                else
                    good["terms_version"] = new string('9', 300);
            });

            using (HttpResponseMessage answer = await Post(form.Path, fields, Cookie))
                Assert.That((await answer.Content.ReadAsStringAsync()).ToLowerInvariant(), Does.Contain("terms changed"));

            Assert.That(m_service.ChangeTries, Is.Empty, "a post that does not say which version it saw is not sent on");
        }

        [Test]
        public async Task MakingACodeShowsItOnceOnTheAnswerAndNowhereAfter()
        {
            Start();
            Form form = Forms[2];

            using (HttpResponseMessage answer = await Post(form.Path, Fields(form), Cookie))
            {
                string html = await answer.Content.ReadAsStringAsync();
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain(FakeAccountService.MadeCode), "shown once, when it is made");
                Assert.That(Header(answer, "Cache-Control"), Is.EqualTo("no-store"));
                Assert.That(SetCookies(answer), Is.Empty);
            }

            using (HttpResponseMessage page = await Get("/account", Cookie))
                Assert.That(await page.Content.ReadAsStringAsync(), Does.Not.Contain(FakeAccountService.MadeCode).And.Not.Contain("ABCDEFGHJKMNPQRSTVWX"), "the list holds labels and states only");

            JsonElement body = BodyOf(m_service.ChangeTries.Single());
            Assert.That((body.GetProperty("action").GetString(), body.GetProperty("lifetime_hours").GetInt32(), body.GetProperty("label").GetString()), Is.EqualTo(("make", 168, "a friend")));
            Assert.That(body.TryGetProperty("no_expiry", out _), Is.False);
        }

        [Test]
        public async Task ACodeWithNoEndIsAskedForByNoExpiryAndNotByANumber()
        {
            Start();
            Form form = Forms[2];

            (await Post(form.Path, Fields(form, f => f["lifetime"] = "none"), Cookie)).Dispose();

            JsonElement body = BodyOf(m_service.ChangeTries.Single());
            Assert.That(body.GetProperty("no_expiry").GetBoolean(), Is.True);
            Assert.That(body.TryGetProperty("lifetime_hours", out _), Is.False);
        }

        [TestCase("soon")]
        [TestCase("-5")]
        [TestCase("0")]
        [TestCase("99999999999")]
        [TestCase("1.5")]
        [TestCase("")]
        public async Task ALifetimeThatIsNotAWholeNumberOfHoursOrNoneIsRefusedByThePageBeforeAnyCall(string lifetime)
        {
            Start();
            Form form = Forms[2];

            using (HttpResponseMessage answer = await Post(form.Path, Fields(form, f => f["lifetime"] = lifetime), Cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));
                Assert.That(await answer.Content.ReadAsStringAsync(), Does.Not.Contain(FakeAccountService.MadeCode));
            }

            Assert.That(m_service.ChangeTries, Is.Empty);
        }

        [TestCase(1)]
        [TestCase(2)]
        public async Task RevokingAndClearingACodeAskThePasswordAndRedirect(int which)
        {
            Start();
            Form form = Forms[2 + which];

            using (HttpResponseMessage answer = await Post(form.Path, Fields(form), Cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(303));
                Assert.That(answer.Headers.Location?.OriginalString, Is.EqualTo("../../account"), "relative to /account/invites/, so it is two levels up");
            }

            JsonElement body = BodyOf(m_service.ChangeTries.Single());
            Assert.That(body.GetProperty("action").GetString(), Is.EqualTo(which == 1 ? "revoke" : "clear"));
            Assert.That(body.GetProperty("id").GetString(), Is.EqualTo(form.Good()["id"]));
            Assert.That(body.GetProperty("session").GetString(), Is.EqualTo(m_session));
            Assert.That(m_service.Changes, Has.Count.EqualTo(1));
        }

        [TestCase("revoke", "not-a-guid")]
        [TestCase("revoke", "")]
        [TestCase("clear", "11111111-1111-1111-1111-11111111111G")]
        public async Task ACodeIdThatIsNotAnIdIsRefusedByThePageBeforeAnyCall(string which, string id)
        {
            Start();
            Form form = Forms.Single(f => f.Name == which);

            using (HttpResponseMessage answer = await Post(form.Path, Fields(form, f => f["id"] = id), Cookie))
                Assert.That((int)answer.StatusCode, Is.EqualTo(200));

            Assert.That(m_service.ChangeTries, Is.Empty);
        }

        [TestCase("bad_password", "not right")]
        [TestCase("busy", "busy")]
        public async Task AnAnswerOfTheAccountServiceBecomesOneSentenceOnTheAccountPageForEveryForm(string outcome, string sentence)
        {
            Start();
            m_service.ChangeOutcome = outcome;

            foreach (Form form in Forms)
            {
                using (HttpResponseMessage answer = await Post(form.Path, Fields(form), Cookie))
                {
                    string html = await answer.Content.ReadAsStringAsync();
                    Assert.That((int)answer.StatusCode, Is.EqualTo(200), form.Name);
                    Assert.That(html, Does.Contain(sentence).And.Contain("Your account"), form.Name);
                }
            }

            Assert.That(m_service.Changes, Is.Empty);
        }

        [TestCase("bad_new_password", "8 to 128")]
        [TestCase("limit", "most")]
        [TestCase("too_new", "old enough")]
        [TestCase("disabled", "not available")]
        [TestCase("bad_lifetime", "lifetime")]
        [TestCase("bad_label", "label")]
        [TestCase("not_found", "no longer")]
        [TestCase("still_usable", "still")]
        [TestCase("ended", "already ended")]
        [TestCase("no_terms", "no terms")]
        public async Task EveryOutcomeOfTheChangeRoutesHasASentenceAndNeverTheWordItself(string outcome, string sentence)
        {
            Start();
            m_service.ChangeOutcome = outcome;

            foreach (Form form in Forms)
            {
                using (HttpResponseMessage answer = await Post(form.Path, Fields(form), Cookie))
                {
                    string html = await answer.Content.ReadAsStringAsync();
                    if ((int)answer.StatusCode == 303)
                        continue;
                    if (outcome.Contains('_'))
                        Assert.That(html, Does.Not.Contain(outcome), form.Name + ": the contract's words are not shown");
                    Assert.That(html, Does.Contain("Your account"), form.Name);
                    if (form.Name == "password" && outcome == "bad_new_password" || form.Name == "make" && outcome is "limit" or "too_new" or "bad_lifetime" or "bad_label"
                        || form.Name == "terms" && outcome == "no_terms" || form.Name == "revoke" && outcome == "ended" || form.Name == "clear" && outcome == "still_usable"
                        || outcome == "not_found" || outcome == "disabled")
                    {
                        Assert.That(html.ToLowerInvariant(), Does.Contain(sentence), form.Name + " " + outcome);
                    }
                }
            }
        }

        [Test]
        public async Task AnAccountServiceThatCannotBeAskedIsOneSentenceAndNeverSaysWhy()
        {
            Start();
            m_service.AccountStatus = 500;
            Form form = Forms[1];

            using (HttpResponseMessage answer = await Post(form.Path, Fields(form), Cookie))
            {
                string html = await answer.Content.ReadAsStringAsync();
                Assert.That((int)answer.StatusCode, Is.EqualTo(503));
                Assert.That(html, Does.Contain("try again").IgnoreCase);
                Assert.That(html, Does.Not.Contain("500").And.Not.Contain("account-service"));
            }
        }

        [Test]
        public async Task ThePostsAreAnsweredWithTheHeadersOfEveryAccountPage()
        {
            Start();

            foreach (Form form in Forms)
            {
                using (HttpResponseMessage answer = await Post(form.Path, Fields(form, f => f["password"] = "a wrong password"), Cookie))
                {
                    Assert.That(Header(answer, "Cache-Control"), Is.EqualTo("no-store"), form.Name);
                    Assert.That(Header(answer, "X-Frame-Options"), Is.EqualTo("DENY"), form.Name);
                    Assert.That(Header(answer, "Referrer-Policy"), Is.EqualTo("same-origin"), form.Name);
                    Assert.That(Header(answer, "Content-Security-Policy"), Does.Contain("frame-ancestors 'none'").And.Contain("form-action 'self'"), form.Name);
                }
            }
        }

        // The page itself

        [Test]
        public async Task TheAccountPageHoldsEveryFormEachWithTheAntiForgeryValueAndAPasswordFieldThatIsNeverFilled()
        {
            Start();

            using (HttpResponseMessage page = await Get("/account", Cookie))
            {
                string html = await page.Content.ReadAsStringAsync();
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                foreach (string action in new[] { "account/sign-out", "account/password", "account/terms", "account/invites", "account/invites/revoke", "account/invites/clear" })
                {
                    Match form = Regex.Match(html, "<form method=\"post\" action=\"" + Regex.Escape(action) + "\">(.*?)</form>", RegexOptions.Singleline);
                    Assert.That(form.Success, Is.True, action);
                    Assert.That(form.Groups[1].Value, Does.Contain("name=\"anti_forgery\" value=\"" + m_anti + "\""), action + " carries the session's anti-forgery value");
                    if (action != "account/sign-out")
                        Assert.That(Regex.IsMatch(form.Groups[1].Value, "<input[^>]*type=\"password\"[^>]*name=\"password\"[^>]*>"), Is.True, action + " asks the password");
                }
                Assert.That(Regex.IsMatch(html, "type=\"password\"[^>]*value="), Is.False, "a password field is never filled in");
                Assert.That(html, Does.Not.Contain("<script").IgnoreCase.And.Not.Contain("javascript:"));
                Assert.That(html, Does.Not.Contain("onclick").IgnoreCase);
            }
        }

        [Test]
        public async Task TheTermsSectionShowsTheVersionTheHistoryAndAFormToAcceptOnlyWhileTheCurrentOneIsNot()
        {
            Start();

            string notAccepted = await (await Get("/account", Cookie)).Content.ReadAsStringAsync();
            m_service.TermsAccepted = true;
            string accepted = await (await Get("/account", Cookie)).Content.ReadAsStringAsync();

            Assert.That(notAccepted, Does.Contain("2026-12-09").And.Contain("2025-01-01").And.Contain("sign-up"));
            Assert.That(notAccepted, Does.Contain("action=\"account/terms\""));
            Assert.That(accepted, Does.Contain("2025-01-01"));
            Assert.That(accepted, Does.Not.Contain("action=\"account/terms\""), "nothing to accept");
        }

        [Test]
        public async Task WithNoTermsInForceThereIsNoTermsSection()
        {
            Start();
            m_service.TermsVersion = null;

            string html = await (await Get("/account", Cookie)).Content.ReadAsStringAsync();

            Assert.That(html, Does.Not.Contain("action=\"account/terms\"").And.Not.Contain("2025-01-01"));
        }

        [Test]
        public async Task TheCodesSectionListsLabelsStatesAndEndsAndHowManyMayBeHeldAndNoCode()
        {
            Start();

            string html = await (await Get("/account", Cookie)).Content.ReadAsStringAsync();

            Assert.That(html, Does.Contain("for my sister").And.Contain("old one"));
            Assert.That(html.ToLowerInvariant(), Does.Contain("live").And.Contain("revoked"));
            Assert.That(html, Does.Contain("2027-01-"), "the end of the live code, as a date");
            Assert.That(html, Does.Contain("action=\"account/invites\"").And.Contain("action=\"account/invites/revoke\"").And.Contain("action=\"account/invites/clear\""));
            Assert.That(html, Does.Not.Contain("11111111-1111-1111-1111-111111111111").Or.Contain("name=\"id\""), "an id is only ever the hidden field of a form");
        }

        [Test]
        public async Task WithResidentCodesOffThereIsNoCodesSectionAndNoFormForThem()
        {
            Start();
            m_service.InvitesAllowed = false;

            string html = await (await Get("/account", Cookie)).Content.ReadAsStringAsync();

            Assert.That(html, Does.Not.Contain("action=\"account/invites").And.Not.Contain("for my sister"));
            Assert.That(html, Does.Contain("action=\"account/password\"").And.Contain("action=\"account/sign-out\""));
        }

        [Test]
        public async Task ThePageHoldsNoAccountIdNoAddressNoEmailAndNoHash()
        {
            Start();

            string html = await (await Get("/account", Cookie)).Content.ReadAsStringAsync();

            Assert.That(html, Does.Not.Contain(m_service.SessionAccount));
            Assert.That(html, Does.Not.Contain(m_session), "the session value is in the cookie only");
            Assert.That(Regex.IsMatch(html, "[0-9a-f]{64}"), Is.False, "no hash");
            Assert.That(Regex.IsMatch(html, "[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\\.[a-z]{2,}"), Is.False, "no email address");
            Assert.That(Regex.IsMatch(html, "\\b\\d{1,3}(\\.\\d{1,3}){3}\\b"), Is.False, "no address");
        }

        [Test]
        public async Task AnAccountServiceThatFailsOnTheTermsAndTheCodesLeavesTheNameThePasswordFormAndSignOut()
        {
            Start();
            m_service.AccountStatus = 500;

            using (HttpResponseMessage page = await Get("/account", Cookie))
            {
                string html = await page.Content.ReadAsStringAsync();
                Assert.That((int)page.StatusCode, Is.EqualTo(200));
                Assert.That(html, Does.Contain("Alice Jones").And.Contain("action=\"account/sign-out\"").And.Contain("action=\"account/password\""));
                Assert.That(html, Does.Not.Contain("action=\"account/invites\"").And.Not.Contain("500"));
            }
        }

        [Test]
        public async Task OnAPlainHttpGridTheFormsAreTheSameAndTheOriginCheckStillHolds()
        {
            Start("http://grid.example");
            Form form = Forms[1];

            using (HttpResponseMessage wrong = await Post(form.Path, Fields(form), Cookie, origin: "https://grid.example"))
                Assert.That((int)wrong.StatusCode, Is.EqualTo(400), "the scheme is part of the origin");
            using (HttpResponseMessage right = await Post(form.Path, Fields(form), Cookie))
                Assert.That((int)right.StatusCode, Is.EqualTo(303));
        }

        [Test]
        public async Task TheChangingPathsAreExemptFromTheHostsTokenAsTheSessionKindSoAVisitorWithNoCookieIsNeverRefusedWithA401()
        {
            Start();

            foreach (Form form in Forms)
            {
                using (HttpResponseMessage answer = await Post(form.Path, Fields(form), cookie: null))
                    Assert.That((int)answer.StatusCode, Is.EqualTo(200), form.Name);
            }
        }
    }
}
