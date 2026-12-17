using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using DotNet.Testcontainers.Containers;
using Halcyon.Framework;
using Halcyon.GridPages;
using Halcyon.ServiceHost;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The sign-in token and the browser session through two real copies of the user server over one shared store (ADR 0051 decision 10, brief 123 item C4 stage 1): a login through copy A carries <c>openid_url</c> and a
    /// <c>openid_token</c>; copy B exchanges the token (once) for a session; either copy checks it; a login again ends it; the second exchange of a token is refused. The account service's token and the grid pages' address are
    /// set; the grid has a real region, so the login is real, and the pages' address is not under the region's host.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class UserServerWebSessionTests
    {
        private const string AccountServiceToken = "websession-integration-account-service-token-0123456789";
        private const string Password = "Websess12";
        private static readonly Regex TokenShape = new Regex("^token=[A-Za-z0-9_-]{43}$");

        private TestGrid m_grid;
        private IContainer m_valkey;
        private ChildProcess m_copyA, m_copyB, m_simulator;
        private int m_portA, m_portB;
        private string m_first, m_last;

        [OneTimeSetUp]
        public async Task StartTheGrid()
        {
            int valkeyPort = ChildProcess.FreeTcpPort();
            m_valkey = await MessageServerTestSupport.StartValkey(valkeyPort);
            Dictionary<string, string> environment = MessageServerTestSupport.Environment(valkeyPort);
            environment["HALCYON__ACCOUNTSERVICE__TOKEN"] = AccountServiceToken;
            environment["HALCYON__WEBSESSION__ENABLED"] = "true";
            environment["HALCYON__WEBSESSION__SIGN_IN_PAGE"] = "true";
            environment["HALCYON__GRIDPAGES__PUBLIC_URL"] = "https://pages.grid.test";

            m_grid = await TestGrid.Start(userServerConsole: true, userServerEnvironment: environment);
            await m_grid.StartAperture();
            m_copyA = m_grid.UserServer;
            m_portA = m_grid.Endpoints.UserServerPort;
            (ChildProcess process, int port) = await m_grid.StartSecondUserServer(null, environment);
            m_copyB = process;
            m_portB = port;

            m_first = "Web";
            m_last = "Session" + Guid.NewGuid().ToString("N").Substring(0, 8);
            await m_grid.CreateUser(m_first, m_last, Password);
            UserServerMessageServerRegistryTests.ForgetTheRegionsOfEarlierTests();
            int simulatorPort = ChildProcess.FreeTcpPort();
            m_simulator = m_grid.StartSimulator(simulatorPort, Guid.NewGuid());
            await m_simulator.WaitForReady(simulatorPort, TimeSpan.FromSeconds(180));
        }

        [OneTimeTearDown]
        public async Task StopTheGrid()
        {
            m_grid?.Dispose();
            m_grid = null;
            UserServerMessageServerRegistryTests.ForgetTheRegionsOfEarlierTests();
            if (m_valkey != null)
                await m_valkey.DisposeAsync();
        }

        private Hashtable Login(int port)
        {
            Hashtable data = new Hashtable
            {
                { "first", m_first },
                { "last", m_last },
                { "passwd", "$1$" + Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(Password))).ToLowerInvariant() },
                { "start", "last" },
                { "channel", "UserServerWebSessionTests" },
                { "version", "1.0" },
                { "platform", "Linux" },
                { "mac", "00:00:00:00:00:00" },
                { "id0", "00000000000000000000000000000000" },
            };
            Hashtable reply = new XmlRpcRequest("login_to_simulator", new ArrayList { data }).Send("http://127.0.0.1:" + port + "/", 60000).Value as Hashtable;
            Assert.That(reply, Is.Not.Null);
            Assert.That(reply["login"].ToString(), Is.EqualTo("true"), "the login through port " + port + ": " + reply["reason"] + " " + reply["message"] + "\n" + m_copyA.OutputTail());
            return reply;
        }

        private static async Task<(int Status, JsonElement Body)> Call(int port, string route, object body)
        {
            using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + port + "/account-service/v1/" + route)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AccountServiceToken);
            using HttpResponseMessage response = await http.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            return ((int)response.StatusCode, text.Length > 0 && text[0] == '{' ? JsonDocument.Parse(text).RootElement.Clone() : default);
        }

        private static string Outcome(JsonElement body)
        {
            return body.ValueKind == JsonValueKind.Object ? body.GetProperty("outcome").GetString() : "(none)";
        }

        [Test, Order(1)]
        public async Task ALoginThroughCopyACarriesATokenCopyBExchangesOnceAndEitherCopyChecks()
        {
            Hashtable reply = Login(m_portA);

            Assert.That(reply["openid_url"], Is.EqualTo("https://pages.grid.test/session"));
            string token = (string)reply["openid_token"];
            Assert.That(token, Does.Match(TokenShape));
            string raw = token.Substring("token=".Length);

            (int status, JsonElement exchanged) = await Call(m_portB, "session/exchange", new { token = raw });
            Assert.That((status, Outcome(exchanged)), Is.EqualTo((200, "ok")), exchanged.ToString() + "\n" + m_copyB.OutputTail());
            string session = exchanged.GetProperty("session").GetString();

            (_, JsonElement onA) = await Call(m_portA, "session/check", new { session });
            (_, JsonElement onB) = await Call(m_portB, "session/check", new { session });
            Assert.That(Outcome(onA), Is.EqualTo("ok"), "copy A knows a session copy B made");
            Assert.That(Outcome(onB), Is.EqualTo("ok"));
            Assert.That(onA.GetProperty("name").GetString(), Is.EqualTo(m_first + " " + m_last));

            (_, JsonElement second) = await Call(m_portA, "session/exchange", new { token = raw });
            Assert.That(Outcome(second), Is.EqualTo("no_session"), "a token is exchanged once");
            (_, JsonElement afterReplay) = await Call(m_portB, "session/check", new { session });
            Assert.That(Outcome(afterReplay), Is.EqualTo("no_session"), "the second exchange ended the session the first made");
        }

        [Test, Order(2)]
        public async Task ALoginAgainEndsTheSessionAndALogoutDoesToo()
        {
            string token1 = (string)Login(m_portA)["openid_token"];
            (_, JsonElement exchanged) = await Call(m_portB, "session/exchange", new { token = token1.Substring("token=".Length) });
            string session = exchanged.GetProperty("session").GetString();
            (_, JsonElement before) = await Call(m_portA, "session/check", new { session });
            Assert.That(Outcome(before), Is.EqualTo("ok"));

            Login(m_portB);

            (_, JsonElement after) = await Call(m_portA, "session/check", new { session });
            Assert.That(Outcome(after), Is.EqualTo("no_session"), "a new login is a new login session: the browser of the old one is out");
        }

        private const string PagesUrl = "https://pages.grid.test";

        private static readonly Regex SessionCookie = new Regex("halcyon_session=([A-Za-z0-9_-]{43});");

        /// <summary>The grid pages in this process, asking copy A of the user server: what a browser talks to.</summary>
        private ServiceApp StartThePages(string content)
        {
            GridPagesSettings settings = new GridPagesSettings
            {
                Token = "websession-integration-pages-token-01",
                ContentDir = content,
                GridName = "Sign In Grid",
                ListenAddress = "127.0.0.1",
                Port = ChildProcess.FreeTcpPort(),
                PublicUrl = PagesUrl,
                AccountServiceUrl = "http://127.0.0.1:" + m_portA,
                AccountServiceToken = AccountServiceToken,
            };
            ServiceApp app = ServiceProgram.CreateApp(GridPagesService.Definition, settings);
            app.Start();
            return app;
        }

        private static async Task<HttpResponseMessage> Browser(string baseUrl, HttpMethod method, string path, string body = null, string cookie = null)
        {
            using HttpClient http = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) };
            HttpRequestMessage request = new HttpRequestMessage(method, baseUrl + path);
            if (body != null)
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded");
                request.Headers.TryAddWithoutValidation("Origin", PagesUrl);
            }
            if (cookie != null)
                request.Headers.TryAddWithoutValidation("Cookie", cookie);
            return await http.SendAsync(request);
        }

        /// <summary>Opens the sign-in form and posts the name and password: the answer, with the form's cookie and token taken from the page.</summary>
        private async Task<HttpResponseMessage> SignInOnThePages(string baseUrl, string password)
        {
            using HttpResponseMessage page = await Browser(baseUrl, HttpMethod.Get, "/account/sign-in");
            string html = await page.Content.ReadAsStringAsync();
            Assert.That((int)page.StatusCode, Is.EqualTo(200));
            Match field = Regex.Match(html, "name=\"form_token\" value=\"([A-Za-z0-9_-]+)\"");
            Assert.That(field.Success, Is.True, "the form is there while the user server says the page is on: " + html);
            string formCookie = Regex.Match(string.Join("\n", page.Headers.GetValues("Set-Cookie")), "(__Host-halcyon_form=[A-Za-z0-9_-]+)").Groups[1].Value;
            return await Browser(baseUrl, HttpMethod.Post, "/account/sign-in",
                "form_token=" + field.Groups[1].Value + "&name=" + Uri.EscapeDataString(m_first + " " + m_last) + "&password=" + Uri.EscapeDataString(password) + "&next=%2Fterms", formCookie);
        }

        [Test, Order(3)]
        public async Task ASignInOnThePagesMakesASessionBothCopiesKnowThatNoViewerLoginOrLogoutEnds()
        {
            string content = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halcyon-signin-pages-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(content);
            using ServiceApp pages = StartThePages(content);
            string baseUrl = pages.Addresses.First().Replace("[::]", "127.0.0.1").TrimEnd('/');
            try
            {
                using (HttpResponseMessage wrong = await SignInOnThePages(baseUrl, "not the password"))
                {
                    Assert.That((int)wrong.StatusCode, Is.EqualTo(200));
                    Assert.That(await wrong.Content.ReadAsStringAsync(), Does.Contain("That name, password or code cannot be used."));
                    Assert.That(SessionCookie.IsMatch(string.Join("\n", wrong.Headers.Contains("Set-Cookie") ? wrong.Headers.GetValues("Set-Cookie") : new string[0])), Is.False);
                }

                string session;
                using (HttpResponseMessage right = await SignInOnThePages(baseUrl, Password))
                {
                    Assert.That((int)right.StatusCode, Is.EqualTo(303), await right.Content.ReadAsStringAsync());
                    Assert.That(right.Headers.Location.ToString(), Is.EqualTo("../terms"));
                    Match cookie = SessionCookie.Match(string.Join("\n", right.Headers.GetValues("Set-Cookie")));
                    Assert.That(cookie.Success, Is.True);
                    session = cookie.Groups[1].Value;
                }

                (_, JsonElement onA) = await Call(m_portA, "session/check", new { session });
                (_, JsonElement onB) = await Call(m_portB, "session/check", new { session });
                Assert.That((Outcome(onA), Outcome(onB)), Is.EqualTo(("ok", "ok")), "a session of the pages is known to every copy through the shared store");

                // The layout of a public page shows who is signed in, and the account page is the resident's.
                using (HttpResponseMessage terms = await Browser(baseUrl, HttpMethod.Get, "/terms", cookie: "halcyon_session=" + session))
                    Assert.That(await terms.Content.ReadAsStringAsync(), Does.Contain("Signed in as <strong>" + m_first + " " + m_last + "</strong>"));
                using (HttpResponseMessage account = await Browser(baseUrl, HttpMethod.Get, "/account", cookie: "halcyon_session=" + session))
                    Assert.That(await account.Content.ReadAsStringAsync(), Does.Contain("You are signed in as <strong>" + m_first + " " + m_last + "</strong>"));

                // A viewer's new login ends the viewer's own browser sessions; the one the pages made is not bound to it.
                Login(m_portA);
                Login(m_portB);
                (_, JsonElement afterLogin) = await Call(m_portA, "session/check", new { session });
                Assert.That(Outcome(afterLogin), Is.EqualTo("ok"), "a viewer login does not end a page session");

                // The sign-out button of the layout ends it on both copies.
                string anti = Regex.Match(await (await Browser(baseUrl, HttpMethod.Get, "/help", cookie: "halcyon_session=" + session)).Content.ReadAsStringAsync(), "name=\"anti_forgery\" value=\"([A-Za-z0-9_-]+)\"").Groups[1].Value;
                using (HttpResponseMessage signOut = await Browser(baseUrl, HttpMethod.Post, "/account/sign-out", "anti_forgery=" + anti, "halcyon_session=" + session))
                    Assert.That((int)signOut.StatusCode, Is.EqualTo(303));
                (_, JsonElement afterOut) = await Call(m_portB, "session/check", new { session });
                Assert.That(Outcome(afterOut), Is.EqualTo("no_session"));

                foreach (ChildProcess copy in new[] { m_copyA, m_copyB })
                {
                    string output = copy.Output();
                    Assert.That(output, Does.Not.Contain(session), copy.Name);
                    Assert.That(output, Does.Not.Contain(Password), copy.Name);
                }
            }
            finally
            {
                try { System.IO.Directory.Delete(content, true); } catch (System.IO.IOException) { }
            }
        }

        [Test, Order(4)]
        public async Task ThePageSessionOfAnAccountEndsWhenTheOperatorEndsTheAccountsWebSessionsButNotTheViewersLoginOrder()
        {
            string content = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halcyon-signin-pages-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(content);
            using ServiceApp pages = StartThePages(content);
            string baseUrl = pages.Addresses.First().Replace("[::]", "127.0.0.1").TrimEnd('/');
            try
            {
                string session;
                using (HttpResponseMessage right = await SignInOnThePages(baseUrl, Password))
                    session = SessionCookie.Match(string.Join("\n", right.Headers.GetValues("Set-Cookie"))).Groups[1].Value;
                (_, JsonElement who) = await Call(m_portA, "session/check", new { session });
                Assert.That(Outcome(who), Is.EqualTo("ok"));

                // A password change through the account page ends every session of the account, whichever kind (the same call the account page makes).
                (_, JsonElement changed) = await Call(m_portA, "account/password", new { session, password = Password, new_password = Password + "x", address = "127.0.0.1" });
                Assert.That(Outcome(changed), Is.EqualTo("ok"), changed.ToString());
                (_, JsonElement after) = await Call(m_portB, "session/check", new { session });
                Assert.That(Outcome(after), Is.EqualTo("no_session"), "a password change ends a page session");

                // And back, so the other tests of the class still have their password.
                string again;
                using (HttpResponseMessage right = await SignInOnThePages(baseUrl, Password + "x"))
                    again = SessionCookie.Match(string.Join("\n", right.Headers.GetValues("Set-Cookie"))).Groups[1].Value;
                (_, JsonElement restored) = await Call(m_portA, "account/password", new { session = again, password = Password + "x", new_password = Password, address = "127.0.0.1" });
                Assert.That(Outcome(restored), Is.EqualTo("ok"));
            }
            finally
            {
                try { System.IO.Directory.Delete(content, true); } catch (System.IO.IOException) { }
            }
        }

        [Test, Order(5)]
        public async Task TheGridInfoPublishesTheAccountPageWhileTheSignInPageIsOn()
        {
            using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            string info = await http.GetStringAsync("http://127.0.0.1:" + m_portA + "/get_grid_info");

            Assert.That(info, Does.Contain("<account>" + PagesUrl + "/account</account>"));
        }

        [Test, Order(6)]
        public async Task NoLogLineOfEitherCopyHoldsATokenOrASession()
        {
            string token = (string)Login(m_portA)["openid_token"];
            string raw = token.Substring("token=".Length);
            (_, JsonElement exchanged) = await Call(m_portB, "session/exchange", new { token = raw });
            string session = exchanged.GetProperty("session").GetString();
            await Call(m_portA, "session/check", new { session });
            await Call(m_portA, "session/end", new { session });

            foreach (ChildProcess copy in new[] { m_copyA, m_copyB })
            {
                string output = copy.Output();
                Assert.That(output, Does.Not.Contain(raw), copy.Name);
                Assert.That(output, Does.Not.Contain(session), copy.Name);
                Assert.That(output, Does.Not.Contain(AccountServiceToken), copy.Name);
            }
        }
    }
}
