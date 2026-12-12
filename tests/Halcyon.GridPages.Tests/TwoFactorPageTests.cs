using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Halcyon.ServiceHost;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>
    /// The account page of two-factor login (ADR 0051 decisions 11 and 12, brief 123 item C5 stage 3): turning it on (the password first, the key shown once, a code from the new key to confirm, the recovery codes shown once),
    /// turning it off and making new recovery codes (the password and a code, a recovery code taking a code's place), the remembered computers (viewer name and days only; forget one or all with the password), and the code the
    /// password form asks of an account that has it on. Every form is a <c>POST</c> with the session's anti-forgery value from this site's origin; the pages carry no account and keep nothing. The account service is a stand-in.
    /// </summary>
    [TestFixture]
    public class TwoFactorPageTests
    {
        private const string Https = "https://grid.example";

        private FakeAccountService m_service;
        private TempFolder m_folder;
        private ServiceApp m_app;
        private string m_url;
        private string m_session;
        private string m_anti;

        private const string Begin = "/account/two-factor/begin";
        private const string Confirm = "/account/two-factor/confirm";
        private const string Off = "/account/two-factor/off";
        private const string Recovery = "/account/two-factor/recovery-codes";
        private const string Forget = "/account/two-factor/forget";
        private const string ForgetAll = "/account/two-factor/forget-all";

        [SetUp]
        public void Make()
        {
            m_service = new FakeAccountService { TwoFactorEnabled = true };
            m_folder = new TempFolder();
        }

        [TearDown]
        public async Task Remove()
        {
            m_app?.Dispose();
            await m_service.DisposeAsync();
            m_folder.Dispose();
        }

        private void Start(bool enabled = true)
        {
            m_service.TwoFactorEnabled = enabled;
            GridPagesSettings settings = new GridPagesSettings
            {
                Token = "grid-pages-session-test-token-01",
                ContentDir = m_folder.Path,
                GridName = "Two Grid",
                ListenAddress = "127.0.0.1",
                Port = 0,
                PublicUrl = Https,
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

        private async Task<HttpResponseMessage> Post(string path, IEnumerable<KeyValuePair<string, string>> fields, string cookie, string origin = "same", string fetchSite = null)
        {
            using (HttpClient client = Client())
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_url + path) { Content = new FormUrlEncodedContent(fields) })
            {
                if (cookie != null)
                    request.Headers.TryAddWithoutValidation("Cookie", cookie);
                if (origin == "same")
                    request.Headers.TryAddWithoutValidation("Origin", Https);
                else if (origin != null)
                    request.Headers.TryAddWithoutValidation("Origin", origin);
                if (fetchSite != null)
                    request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", fetchSite);
                return await client.SendAsync(request);
            }
        }

        private List<KeyValuePair<string, string>> Fields(params (string Name, string Value)[] fields)
        {
            List<KeyValuePair<string, string>> list = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("anti_forgery", m_anti) };
            list.AddRange(fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)));
            return list;
        }

        private static (string, string) Password => ("password", FakeAccountService.RightPassword);

        private async Task<string> Page(string path = "/account")
        {
            using (HttpResponseMessage answer = await Get(path, Cookie))
                return await answer.Content.ReadAsStringAsync();
        }

        private async Task<(int Status, string Html, HttpResponseMessage Raw)> PostPage(string path, params (string Name, string Value)[] fields)
        {
            HttpResponseMessage answer = await Post(path, Fields(fields), Cookie);
            return ((int)answer.StatusCode, await answer.Content.ReadAsStringAsync(), answer);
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

        private static string Group(string text)
        {
            return String.Join(" ", Enumerable.Range(0, (text.Length + 3) / 4).Select(i => text.Substring(i * 4, Math.Min(4, text.Length - i * 4))));
        }

        /// <summary>The recovery codes a page shows: sixteen characters of base 32 in groups of four.</summary>
        private static string[] RecoveryCodesIn(string html)
        {
            return Regex.Matches(html, "[A-Z2-7]{4} [A-Z2-7]{4} [A-Z2-7]{4} [A-Z2-7]{4}").Select(m => m.Value.Replace(" ", "")).ToArray();
        }

        // The switch: with [TwoFactor] off the pages are what they were

        [Test]
        public async Task WithTheSwitchOffThePageHasNoTwoFactorSectionAndThePasswordFormHasNoCodeBox()
        {
            Start(enabled: false);

            string html = await Page();

            Assert.That(html, Does.Not.Contain("two-factor").And.Not.Contain("Two-factor").And.Not.Contain("authenticator"));
            Assert.That(html, Does.Not.Contain("name=\"code\""));
            Assert.That(html, Does.Contain("Change your password").And.Contain("Alice Jones"));
        }

        [Test]
        public async Task WithTheSwitchOffAPostToATwoFactorPathChangesNothingAndTheAccountServiceIsNeverGivenAChange()
        {
            Start(enabled: false);

            foreach (string path in new[] { Begin, Confirm, Off, Recovery, Forget, ForgetAll })
            {
                (int status, string html, HttpResponseMessage raw) = await PostPage(path, Password, ("code", FakeAccountService.RightCode), ("id", "aaaaaaaa-0000-0000-0000-000000000001"));
                raw.Dispose();
                Assert.That(status, Is.EqualTo(200), path);
                Assert.That(html, Does.Not.Contain("authenticator"), path);
            }

            Assert.That(m_service.Changes, Is.Empty);
        }

        [Test]
        public async Task AnAccountServiceThatCannotAnswerAboutItGivesOneLineNoFormAndTheCodeBoxStaysOnThePasswordForm()
        {
            Start();
            m_service.AccountStatus = 500;
            // The terms and the codes lists are answered 500 too: the page is what the account service lets it be, and it never reads "cannot answer" as "off".
            string html = await Page();

            Assert.That(html, Does.Contain("could not be read right now"));
            Assert.That(html, Does.Not.Contain("action=\"account/two-factor/"));
        }

        [Test]
        public async Task TheAccountPageOfAnAccountWithItOffOffersToTurnItOnAndShowsNoKey()
        {
            Start();

            string html = await Page();

            Assert.That(html, Does.Contain("Two-factor login").And.Contain("action=\"account/two-factor/begin\""));
            Assert.That(html, Does.Contain("name=\"password\""));
            Assert.That(html, Does.Not.Contain("otpauth").And.Not.Contain("<svg").And.Not.Contain("<img"));
        }

        // Turning on

        [Test]
        public async Task TurningItOnAsksThePasswordBeforeTheKeyIsShown()
        {
            Start();

            foreach (var fields in new[] { new (string, string)[0], new[] { ("password", String.Empty) }, new[] { ("password", "a wrong password") } })
            {
                (int status, string html, HttpResponseMessage raw) = await PostPage(Begin, fields);
                raw.Dispose();
                Assert.That(status, Is.EqualTo(200));
                Assert.That(html, Does.Not.Contain("otpauth").And.Not.Contain("add to my authenticator app").And.Not.Contain("Turn on two-factor login</h1>"), "no key without the right password");
                Assert.That(html, Does.Not.Contain("a wrong password"));
            }

            Assert.That(m_service.LastSecret, Is.Null, "the service was never asked to make a key");
            Assert.That(m_service.TwoFactorState, Is.EqualTo("off"));
        }

        [Test]
        public async Task TheKeyIsShownOnceAsTextInGroupsOfFourAndAsALinkAndThePageIsNoStore()
        {
            Start();

            (int status, string html, HttpResponseMessage raw) = await PostPage(Begin, Password);
            using (raw)
            {
                Assert.That(status, Is.EqualTo(200));
                Assert.That(Header(raw, "Cache-Control"), Is.EqualTo("no-store"));
                Assert.That(Header(raw, "Content-Security-Policy"), Is.EqualTo(PageSecurity.Policy), "the policy is unchanged");
                Assert.That(SetCookies(raw), Is.Empty);
            }

            string secret = m_service.LastSecret;
            Assert.That(secret, Has.Length.EqualTo(32));
            Assert.That(html, Does.Contain(Group(secret)), "as text in groups of four");
            Assert.That(html, Does.Contain("otpauth://totp/Two%20Grid:Alice%20Jones?secret=" + secret + "&amp;issuer=Two%20Grid"));
            Assert.That(html, Does.Contain("action=\"../../account/two-factor/confirm\"").And.Contain("name=\"code\"").And.Contain("name=\"anti_forgery\""));
            Assert.That(html, Does.Not.Contain("<script").And.Not.Contain("<img").And.Not.Contain("<svg"), "no QR code: its library is not added");
            Assert.That(m_service.TwoFactorState, Is.EqualTo("pending"));
        }

        [Test]
        public async Task AReloadAsksAgainAndMakesANewKeyAndALinkNeverShowsOne()
        {
            Start();
            (_, string first, HttpResponseMessage raw) = await PostPage(Begin, Password);
            raw.Dispose();
            string firstSecret = m_service.LastSecret;

            // A link to the address, or the account page afterwards, carries no key.
            using (HttpResponseMessage link = await Get(Begin, Cookie))
            {
                Assert.That((int)link.StatusCode, Is.EqualTo(303));
                Assert.That(link.Headers.Location?.OriginalString, Is.EqualTo("../../account"));
                Assert.That(await link.Content.ReadAsStringAsync(), Is.Empty);
            }
            string later = await Page();
            Assert.That(later, Does.Not.Contain(Group(firstSecret)).And.Not.Contain(firstSecret).And.Not.Contain("otpauth"));

            // The same post without the password shows nothing, and with it a new key.
            (_, string refused, HttpResponseMessage raw2) = await PostPage(Begin);
            raw2.Dispose();
            Assert.That(refused, Does.Not.Contain(Group(firstSecret)));
            (_, string second, HttpResponseMessage raw3) = await PostPage(Begin, Password);
            raw3.Dispose();
            Assert.That(m_service.LastSecret, Is.Not.EqualTo(firstSecret));
            Assert.That(second, Does.Contain(Group(m_service.LastSecret)).And.Not.Contain(Group(firstSecret)));
            Assert.That(first, Does.Contain(Group(firstSecret)));
        }

        [Test]
        public async Task AKeyBegunAndNotConfirmedShowsOnTheAccountPageAsAnUnfinishedStepWithACodeBoxAndNoKey()
        {
            Start();
            (_, _, HttpResponseMessage raw) = await PostPage(Begin, Password);
            raw.Dispose();

            string html = await Page();

            Assert.That(html, Does.Contain("not finished").And.Contain("action=\"account/two-factor/confirm\"").And.Contain("action=\"account/two-factor/begin\""));
            Assert.That(html, Does.Not.Contain(m_service.LastSecret));
        }

        [Test]
        public async Task ConfirmingWithAWrongCodeLeavesItOffAndConfirmingWithARightOneShowsTenRecoveryCodesOnce()
        {
            Start();
            (_, _, HttpResponseMessage raw) = await PostPage(Begin, Password);
            raw.Dispose();

            (int status, string html, HttpResponseMessage wrong) = await PostPage(Confirm, ("code", "999999"));
            using (wrong)
            {
                Assert.That(status, Is.EqualTo(200));
                Assert.That(html, Does.Contain("not right"));
                Assert.That(html, Does.Not.Contain("999999"), "what was typed is not echoed");
                Assert.That(RecoveryCodesIn(html), Is.Empty);
            }
            Assert.That(m_service.TwoFactorState, Is.EqualTo("pending"), "a wrong code leaves it off");

            (status, html, HttpResponseMessage right) = await PostPage(Confirm, ("code", FakeAccountService.RightCode));
            using (right)
            {
                Assert.That(status, Is.EqualTo(200));
                Assert.That(Header(right, "Cache-Control"), Is.EqualTo("no-store"));
                Assert.That(RecoveryCodesIn(html), Is.EquivalentTo(m_service.RecoveryCodes).And.Length.EqualTo(10));
                Assert.That(html, Does.Contain("only time"));
            }
            Assert.That(m_service.TwoFactorState, Is.EqualTo("on"));

            string later = await Page();
            Assert.That(RecoveryCodesIn(later), Is.Empty, "shown once");
            Assert.That(later, Does.Contain("10 recovery codes"));
            foreach (string code in m_service.RecoveryCodes)
                Assert.That(later.Replace(" ", ""), Does.Not.Contain(code));
        }

        [Test]
        public async Task RecoveryCodesThatNoKeyCanCheckAnyMoreAreSaidToBeLostAndNotCountedAsLeft()
        {
            Start();
            m_service.TwoFactorState = "on";
            m_service.RecoveryCodesLost = 7;

            string page = await Page();

            Assert.That(page, Does.Contain("7 of your recovery codes can no longer be used"));
            Assert.That(page, Does.Contain("make new recovery codes"));
            Assert.That(page, Does.Not.Contain("recovery codes left"), "they are not counted as left");
        }

        [Test]
        public async Task TheRecoveryCodesPageAfterConfirmingSaysTheOtherBrowsersAreSignedOut()
        {
            Start();
            await PostPage(Begin, ("password", FakeAccountService.RightPassword));

            (_, string html, HttpResponseMessage right) = await PostPage(Confirm, ("code", FakeAccountService.RightCode));
            using (right)
                Assert.That(html, Does.Contain("signs your other browsers out"));
        }

        [Test]
        public async Task ConfirmingNeedsNoPasswordButNeedsACodeAndTheCodeIsForwardedWithTheSessionAndTheAddress()
        {
            Start();
            (_, _, HttpResponseMessage raw) = await PostPage(Begin, Password);
            raw.Dispose();

            (_, string html, HttpResponseMessage none) = await PostPage(Confirm);
            none.Dispose();
            Assert.That(html, Does.Contain("code"), "a page that asks for the code, with no call");
            Assert.That(m_service.ChangeTries.Count(c => c.Body.Contains("\"action\":\"confirm\"")), Is.EqualTo(0));

            (_, _, HttpResponseMessage good) = await PostPage(Confirm, ("code", " 123 456 "));
            good.Dispose();
            JsonElement body = JsonDocument.Parse(m_service.ChangeTries.Last().Body).RootElement;
            Assert.That(body.GetProperty("action").GetString(), Is.EqualTo("confirm"));
            Assert.That(body.GetProperty("session").GetString(), Is.EqualTo(m_session));
            Assert.That(body.GetProperty("address").GetString(), Is.EqualTo("127.0.0.1"));
            Assert.That(body.GetProperty("code").GetString().Replace(" ", ""), Is.EqualTo("123456"));
            foreach (string name in new[] { "user_id", "account", "anti_forgery" })
                Assert.That(body.TryGetProperty(name, out _), Is.False, name);
        }

        [Test]
        public async Task ALockedAnswerSaysHowLongToWaitInMinutes()
        {
            Start();
            (_, _, HttpResponseMessage raw) = await PostPage(Begin, Password);
            raw.Dispose();
            m_service.LockedSeconds = 1800;

            (_, string html, HttpResponseMessage locked) = await PostPage(Confirm, ("code", FakeAccountService.RightCode));
            locked.Dispose();

            Assert.That(html, Does.Contain("Too many wrong codes").And.Contain("30 minutes"));
            Assert.That(m_service.TwoFactorState, Is.EqualTo("pending"));
        }

        // Turning off, and new recovery codes

        private async Task TurnItOn()
        {
            (_, _, HttpResponseMessage a) = await PostPage(Begin, Password);
            a.Dispose();
            (_, _, HttpResponseMessage b) = await PostPage(Confirm, ("code", FakeAccountService.RightCode));
            b.Dispose();
            Assert.That(m_service.TwoFactorState, Is.EqualTo("on"));
        }

        [Test]
        public async Task TurningItOffNeedsThePasswordAndACodeAndARecoveryCodeDoesForACode()
        {
            Start();
            await TurnItOn();
            m_service.TwoFactorState = "on";

            foreach (var fields in new[]
            {
                new (string, string)[0],
                new[] { ("code", FakeAccountService.RightCode) },
                new[] { Password },
                new[] { Password, ("code", String.Empty) },
                new[] { ("password", "a wrong password"), ("code", FakeAccountService.RightCode) },
                new[] { Password, ("code", "999999") },
            })
            {
                (int status, string html, HttpResponseMessage raw) = await PostPage(Off, fields);
                raw.Dispose();
                Assert.That(status, Is.EqualTo(200));
                Assert.That(html, Does.Contain("Alice Jones"), "the account page comes back");
                Assert.That(html, Does.Not.Contain("a wrong password").And.Not.Contain("999999"));
                Assert.That(m_service.TwoFactorState, Is.EqualTo("on"), "nothing changed");
            }

            string recovery = m_service.RecoveryCodes[3];
            (int ok, _, HttpResponseMessage done) = await PostPage(Off, Password, ("code", recovery));
            using (done)
            {
                Assert.That(ok, Is.EqualTo(303));
                Assert.That(done.Headers.Location?.OriginalString, Is.EqualTo("../../account"));
            }
            Assert.That(m_service.TwoFactorState, Is.EqualTo("off"));
        }

        [Test]
        public async Task TheDisguisedPrimCaseAPostToTurnItOffWithNoPasswordAndNoCodeChangesNothing()
        {
            Start();
            await TurnItOn();
            int tries = m_service.ChangeTries.Count;

            // A valid session and a valid anti-forgery value, as a page on a prim face could be made to send: only a typed password and a code change this.
            (int status, string html, HttpResponseMessage raw) = await PostPage(Off);
            raw.Dispose();

            Assert.That(status, Is.EqualTo(200));
            Assert.That(html, Does.Contain("password"));
            Assert.That(m_service.TwoFactorState, Is.EqualTo("on"));
            Assert.That(m_service.ChangeTries.Count, Is.EqualTo(tries), "nothing was even asked of the account service");
            Assert.That(m_service.IsAlive(m_session), Is.True);
        }

        [Test]
        public async Task NewRecoveryCodesNeedThePasswordAndACodeAndAreShownOnceAndReplaceTheOld()
        {
            Start();
            await TurnItOn();
            string[] old = m_service.RecoveryCodes.ToArray();

            (_, string refused, HttpResponseMessage r1) = await PostPage(Recovery, Password);
            r1.Dispose();
            Assert.That(RecoveryCodesIn(refused), Is.Empty);
            Assert.That(m_service.RecoveryCodes, Is.EquivalentTo(old), "no code, nothing changed");

            (_, string bad, HttpResponseMessage r2) = await PostPage(Recovery, Password, ("code", "999999"));
            r2.Dispose();
            Assert.That(RecoveryCodesIn(bad), Is.Empty);
            Assert.That(m_service.RecoveryCodes, Is.EquivalentTo(old));

            (int status, string html, HttpResponseMessage good) = await PostPage(Recovery, Password, ("code", old[0]));
            using (good)
            {
                Assert.That(status, Is.EqualTo(200));
                Assert.That(Header(good, "Cache-Control"), Is.EqualTo("no-store"));
                Assert.That(RecoveryCodesIn(html), Is.EquivalentTo(m_service.RecoveryCodes).And.Length.EqualTo(10));
                Assert.That(RecoveryCodesIn(html), Is.Not.EquivalentTo(old));
            }
            Assert.That(RecoveryCodesIn(await Page()), Is.Empty, "shown once");
        }

        // The remembered computers

        [Test]
        public async Task TheComputersListShowsTheViewerNameAndDaysAndNothingElse()
        {
            Start();
            await TurnItOn();

            string html = await Page();

            Assert.That(html, Does.Contain("Firestorm-Release 7.2.5").And.Contain("Second Life Release 7.1"));
            Assert.That(html, Does.Contain("2027-01-15").And.Contain("2027-01-25"), "the day it was remembered and the day it was last used");
            Assert.That(html, Does.Not.Contain("1899999900").And.Not.Contain("1802592000"), "no raw time");
            Assert.That(html, Does.Not.Match("\\d{2}:\\d{2}:\\d{2}"), "days only, no time of day");
            Assert.That(html, Does.Not.Contain("mac").And.Not.Contain("hash"));
        }

        [Test]
        public async Task ForgettingOneComputerNeedsThePasswordAndSendsItsIdAndForgettingAllNeedsThePassword()
        {
            Start();
            await TurnItOn();
            const string id = "aaaaaaaa-0000-0000-0000-000000000001";

            (_, string html, HttpResponseMessage r1) = await PostPage(Forget, ("id", id));
            r1.Dispose();
            Assert.That(html, Does.Contain("password"));
            (_, _, HttpResponseMessage r2) = await PostPage(ForgetAll);
            r2.Dispose();
            (_, _, HttpResponseMessage r3) = await PostPage(Forget, ("password", "a wrong password"), ("id", id));
            r3.Dispose();
            Assert.That(m_service.Changes.Where(c => c.Contains("forget")), Is.Empty);

            (_, _, HttpResponseMessage r4) = await PostPage(Forget, Password, ("id", "not an id"));
            r4.Dispose();
            Assert.That(m_service.Changes.Where(c => c.Contains("forget")), Is.Empty, "a thing that is no id is not forwarded");

            (int status, _, HttpResponseMessage one) = await PostPage(Forget, Password, ("id", id));
            using (one)
            {
                Assert.That(status, Is.EqualTo(303));
                Assert.That(one.Headers.Location?.OriginalString, Is.EqualTo("../../account"));
            }
            (int all, _, HttpResponseMessage r5) = await PostPage(ForgetAll, Password);
            using (r5)
                Assert.That(all, Is.EqualTo(303));
            Assert.That(m_service.Changes.Where(c => c.Contains("forget")), Is.EqualTo(new[] { "account/two-factor/forget/" + id, "account/two-factor/forget_all" }));
        }

        // The password form

        [Test]
        public async Task ThePasswordFormAsksACodeOnlyWhenItIsOnAndForwardsIt()
        {
            Start();
            string offPage = await Page();
            Assert.That(Regex.Match(offPage, "<form[^>]*account/password.*?</form>", RegexOptions.Singleline).Value, Does.Not.Contain("name=\"code\""));

            await TurnItOn();
            string onPage = await Page();
            Assert.That(Regex.Match(onPage, "<form[^>]*account/password.*?</form>", RegexOptions.Singleline).Value, Does.Contain("name=\"code\""));

            // No code: the account service says one is needed, and the page says so with nothing changed.
            (int status, string html, HttpResponseMessage none) = await PostPage("/account/password", Password, ("new_password", "a brand new password"), ("new_password2", "a brand new password"));
            none.Dispose();
            Assert.That(status, Is.EqualTo(200));
            Assert.That(html, Does.Contain("code from your authenticator"));
            Assert.That(m_service.Changes.Where(c => c.StartsWith("account/password")), Is.Empty);

            (_, string wrong, HttpResponseMessage bad) = await PostPage("/account/password", Password, ("code", "999999"), ("new_password", "a brand new password"), ("new_password2", "a brand new password"));
            bad.Dispose();
            Assert.That(wrong, Does.Contain("not right").And.Not.Contain("999999"));
            Assert.That(m_service.Changes.Where(c => c.StartsWith("account/password")), Is.Empty);

            (int ok, string done, HttpResponseMessage good) = await PostPage("/account/password", Password, ("code", FakeAccountService.RightCode), ("new_password", "a brand new password"), ("new_password2", "a brand new password"));
            using (good)
            {
                Assert.That(ok, Is.EqualTo(200));
                Assert.That(done, Does.Contain("password was changed"));
                Assert.That(SetCookies(good).Single(), Does.StartWith("halcyon_session=;"), "every browser signed out, this one too");
            }
            JsonElement body = JsonDocument.Parse(m_service.ChangeTries.Last().Body).RootElement;
            Assert.That(body.GetProperty("code").GetString(), Is.EqualTo(FakeAccountService.RightCode));
        }

        // The guards, for every new form

        public static IEnumerable<TestCaseData> EveryForm()
        {
            foreach (string path in new[] { Begin, Confirm, Off, Recovery, Forget, ForgetAll })
                yield return new TestCaseData(path);
        }

        private (string, string)[] GoodFields(string path)
        {
            return path == Confirm ? new[] { ("code", FakeAccountService.RightCode) }
                : path == Off || path == Recovery ? new[] { Password, ("code", FakeAccountService.RightCode) }
                : path == Forget ? new[] { Password, ("id", "aaaaaaaa-0000-0000-0000-000000000001") }
                : new[] { Password };
        }

        [TestCaseSource(nameof(EveryForm))]
        public async Task EveryWayToGetATwoFactorFormWrongChangesNothingAndGivesTheSamePageBack(string path)
        {
            Start();
            await TurnItOn();
            m_service.TwoFactorState = path == Confirm ? "pending" : "on";
            int tries = m_service.ChangeTries.Count;
            int changes = m_service.Changes.Count;

            (string What, Func<Task<HttpResponseMessage>> Send, int Status)[] attempts =
            {
                ("no anti-forgery value", () => Post(path, GoodFields(path).Select(f => KeyValuePair.Create(f.Item1, f.Item2)).ToList(), Cookie), 400),
                ("a wrong anti-forgery value", () => Post(path, Fields(GoodFields(path)).Select(f => f.Key == "anti_forgery" ? KeyValuePair.Create(f.Key, new string('Q', 43)) : f).ToList(), Cookie), 400),
                ("the anti-forgery value twice", () => Post(path, Fields(GoodFields(path)).Prepend(KeyValuePair.Create("anti_forgery", m_anti)).ToList(), Cookie), 400),
                ("another origin", () => Post(path, Fields(GoodFields(path)), Cookie, origin: "https://evil.example"), 400),
                ("no origin", () => Post(path, Fields(GoodFields(path)), Cookie, origin: null), 400),
                ("a cross-site fetch", () => Post(path, Fields(GoodFields(path)), Cookie, fetchSite: "cross-site"), 400),
                ("no session", () => Post(path, Fields(GoodFields(path)), null), 200),
                ("a made-up session", () => Post(path, Fields(GoodFields(path)), "halcyon_session=" + new string('Q', 43)), 200),
            };

            foreach ((string what, Func<Task<HttpResponseMessage>> send, int status) in attempts)
            {
                using (HttpResponseMessage answer = await send())
                {
                    string html = await answer.Content.ReadAsStringAsync();
                    Assert.That((int)answer.StatusCode, Is.EqualTo(status), what);
                    Assert.That(Header(answer, "Cache-Control"), Is.EqualTo("no-store"), what);
                    Assert.That(SetCookies(answer), Is.Empty, what);
                    Assert.That(html, Does.Not.Contain("otpauth"), what);
                    Assert.That(RecoveryCodesIn(html), Is.Empty, what);
                }
            }

            Assert.That(m_service.ChangeTries.Count, Is.EqualTo(tries), "nothing was asked of the account service");
            Assert.That(m_service.Changes.Count, Is.EqualTo(changes));
            Assert.That(m_service.IsAlive(m_session), Is.True);
        }

        [TestCaseSource(nameof(EveryForm))]
        public async Task AGetToATwoFactorAddressChangesNothingAndGoesToTheAccountPage(string path)
        {
            Start();
            await TurnItOn();
            int tries = m_service.ChangeTries.Count;

            using (HttpResponseMessage answer = await Get(path + "?password=" + FakeAccountService.RightPassword + "&code=" + FakeAccountService.RightCode + "&anti_forgery=" + m_anti, Cookie))
            {
                Assert.That((int)answer.StatusCode, Is.EqualTo(303));
                Assert.That(answer.Headers.Location?.OriginalString, Is.EqualTo("../../account"));
                Assert.That(SetCookies(answer), Is.Empty);
                Assert.That(await answer.Content.ReadAsStringAsync(), Is.Empty);
            }

            Assert.That(m_service.ChangeTries.Count, Is.EqualTo(tries));
        }

        [TestCase("{\"outcome\":\"ok\",\"secret\":\"<script>alert(1)</script>\",\"digits\":6,\"period\":30}")]
        [TestCase("{\"outcome\":\"ok\",\"secret\":\"abc def\",\"digits\":6,\"period\":30}")]
        [TestCase("{\"outcome\":\"ok\",\"digits\":6,\"period\":30}")]
        [TestCase("{\"outcome\":\"unavailable\"}")]
        [TestCase("{\"outcome\":\"something_new\"}")]
        [TestCase("not json")]
        public async Task AKeyThatIsNotInTheFormatOfOneIsNoAnswerAndNothingOfItIsPrinted(string reply)
        {
            Start();
            m_service.TwoFactorOverride = reply;

            (int status, string html, HttpResponseMessage raw) = await PostPage(Begin, Password);
            raw.Dispose();

            Assert.That(status, Is.EqualTo(503));
            Assert.That(html, Does.Not.Contain("<script>alert").And.Not.Contain("abc def").And.Not.Contain("otpauth"));
        }

        [TestCase("{\"outcome\":\"ok\",\"recovery_codes\":[\"<b>x</b>\"]}")]
        [TestCase("{\"outcome\":\"ok\",\"recovery_codes\":[]}")]
        [TestCase("{\"outcome\":\"ok\"}")]
        public async Task RecoveryCodesThatAreNotInTheFormatOfOnesAreNoAnswer(string reply)
        {
            Start();
            m_service.TwoFactorOverride = reply;

            (int status, string html, HttpResponseMessage raw) = await PostPage(Confirm, ("code", FakeAccountService.RightCode));
            raw.Dispose();

            Assert.That(status, Is.EqualTo(503));
            Assert.That(html, Does.Not.Contain("<b>x</b>"));
        }

        [Test]
        public async Task AnAccountServiceThatCannotBeAskedIsNeverReadAsOffAndTheKeyIsNotMadeUp()
        {
            Start();
            m_service.AccountStatus = 500;

            (int status, string html, HttpResponseMessage raw) = await PostPage(Begin, Password);
            raw.Dispose();

            Assert.That(status, Is.EqualTo(503));
            Assert.That(html, Does.Contain("could not be done right now").And.Not.Contain("otpauth"));
        }
    }

    /// <summary>The text of the key and of its link (ADR 0051 decision 12.4): the grouping, and the <c>otpauth</c> address of the Key URI format with both names escaped.</summary>
    [TestFixture]
    public class TwoFactorLinkTests
    {
        [Test]
        public void TheKeyIsShownInGroupsOfFour()
        {
            Assert.That(TwoFactorPages.Groups("ABCDEFGHIJKLMNOP"), Is.EqualTo("ABCD EFGH IJKL MNOP"));
            Assert.That(TwoFactorPages.Groups("ABCDEFGHIJ"), Is.EqualTo("ABCD EFGH IJ"));
        }

        [Test]
        public void AKeyIsPrintedOnlyIfItIsBase32AndOfAReasonableLength()
        {
            Assert.That(TwoFactorPages.IsBase32("JBSWY3DPEHPK3PXP"), Is.True);
            Assert.That(TwoFactorPages.IsBase32("jbswy3dpehpk3pxp"), Is.False);
            Assert.That(TwoFactorPages.IsBase32("abc def"), Is.False);
            Assert.That(TwoFactorPages.IsBase32("<script>alert(1)</script>"), Is.False);
            Assert.That(TwoFactorPages.IsBase32(String.Empty), Is.False);
            Assert.That(TwoFactorPages.IsBase32(new string('A', 129)), Is.False);
        }

        [Test]
        public void TheLinkIsTheKeyUriWithTheGridAndTheNameEscaped()
        {
            Assert.That(TwoFactorPages.OtpAuthUri("Two Grid", "Alice Jones", "JBSWY3DPEHPK3PXP"),
                Is.EqualTo("otpauth://totp/Two%20Grid:Alice%20Jones?secret=JBSWY3DPEHPK3PXP&issuer=Two%20Grid"));
        }

        [Test]
        public void AnythingThatCouldEndAPartOfTheAddressIsPercentEncodedAndNonAsciiIsUtf8()
        {
            string link = TwoFactorPages.OtpAuthUri("A&B: <Grid>?", "Zoë #1/2", "JBSWY3DPEHPK3PXP");

            Assert.That(link, Is.EqualTo("otpauth://totp/A%26B%3A%20%3CGrid%3E%3F:Zo%C3%AB%20%231%2F2?secret=JBSWY3DPEHPK3PXP&issuer=A%26B%3A%20%3CGrid%3E%3F"));
            Assert.That(link.Count(c => c == ':'), Is.EqualTo(2), "the scheme's and the label's, and no other colon");
            Assert.That(link.Count(c => c == '?'), Is.EqualTo(1));
            Assert.That(link.Count(c => c == '&'), Is.EqualTo(1));
        }
    }
}
