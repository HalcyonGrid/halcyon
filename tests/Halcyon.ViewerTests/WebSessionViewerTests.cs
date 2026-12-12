using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Halcyon.Framework;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The signed-in built-in browser, from a headless viewer's side (ADR 0051 decision 10, brief 123 item C4 stage 2). A second copy of the user server has <c>[WebSession] enabled</c>; the grid pages run as a process of
    /// their own and ask it. The viewer logs in; the login answer carries <c>openid_url</c> and <c>openid_token</c>; the test posts the token as the viewer does (the raw string as the whole body, the form content type,
    /// from an HTTP stack that has no browser's headers), reads the cookie the way the viewer's own parser does (the name up to the first <c>=</c>, the value up to the first <c>;</c>) and fetches <c>/account</c> with
    /// it; after the viewer logs out the same cookie gets the plain page. The pages' address is <c>localhost</c> on plain http (the grid's region is on <c>127.0.0.1</c>, so no region is on the pages' host).
    /// LibreMetaverse's login does not keep these two fields, so they are read from the raw login answer, as the other raw-answer tests do.
    /// </summary>
    [TestFixture]
    public class WebSessionViewerTests
    {
        private const string AccountServiceToken = "viewer-tests-account-service-token-0123456789";

        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private string m_loginUri;
        private string m_pages;

        [OneTimeSetUp]
        public async Task StartTheCopiesThatHaveTheBrowserSession()
        {
            // The pages' host is a name of its own: another fixture of this run (the TLS tests) registers a region on sim.localhost, which is under "localhost", and the user server then rightly
            // withholds the sign-in token (no region may be on the pages' host or under it, ADR 0051 decision 10.8). The name resolves to the loopback address as the TLS tests' names do.
            const string PagesHost = "pages.localhost";
            if (!TestProxy.ResolvesToLoopback(PagesHost))
                Assert.Ignore(PagesHost + " does not resolve to the loopback address on this machine: add it to /etc/hosts or use a resolver that follows RFC 6761.");
            int pagesPort = ChildProcess.FreeTcpPort();
            m_pages = "http://" + PagesHost + ":" + pagesPort;
            int userPort = 0;
            m_loginUri = await World.StartOtherUserServer(new Dictionary<string, string>
            {
                ["HALCYON__ACCOUNTSERVICE__TOKEN"] = AccountServiceToken,
                ["HALCYON__WEBSESSION__ENABLED"] = "true",
                ["HALCYON__WEBSESSION__ALLOW_PLAIN_HTTP"] = "true",
                ["HALCYON__GRIDPAGES__PUBLIC_URL"] = m_pages,
            });
            userPort = new Uri(m_loginUri).Port;
            await World.StartGridPages(pagesPort, m_pages, "http://127.0.0.1:" + userPort, AccountServiceToken);
        }

        private static HttpClient Browser()
        {
            return new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
        }

        /// <summary>What the viewer's <c>parseRawCookie</c> does: the name to the first <c>=</c>, the value to the first <c>;</c>, and no cookie when no <c>;</c> follows the value.</summary>
        private static (string Name, string Value) ParseAsTheViewerDoes(string raw)
        {
            int equals = raw.IndexOf('=');
            Assert.That(equals, Is.GreaterThan(0), raw);
            int semicolon = raw.IndexOf(';', equals);
            Assert.That(semicolon, Is.GreaterThan(equals), "the viewer drops a cookie with no ';' after its value: " + raw);
            return (raw.Substring(0, equals), raw.Substring(equals + 1, semicolon - equals - 1));
        }

        private async Task<string> Account(string cookieHeader)
        {
            using (HttpClient browser = Browser())
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, m_pages + "/account"))
            {
                if (cookieHeader != null)
                    request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
                using (HttpResponseMessage page = await browser.SendAsync(request))
                {
                    Assert.That((int)page.StatusCode, Is.EqualTo(200));
                    return await page.Content.ReadAsStringAsync();
                }
            }
        }

        [Test]
        public async Task ALoggedInViewerPostsItsTokenGetsTheCookieAndTheAccountPageIsSignedInUntilItLogsOut()
        {
            ViewerAccount account = await World.CreateAccount();
            string plain = await Account(null);
            Assert.That(plain, Does.Not.Contain(account.First));

            string cookie;
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account, loginUri: m_loginUri))
            {
                Hashtable answer = viewer.LoginResponse;
                string url = (string)answer["openid_url"];
                string token = (string)answer["openid_token"];
                Assert.That(url, Is.EqualTo(m_pages + "/session"), viewer.RawLoginResponse);
                Assert.That(token, Does.Match("^token=[A-Za-z0-9_-]{43}$"));

                // The viewer's post: the raw token string as the whole body and the form content type.
                string setCookie;
                using (HttpClient viewerHttp = Browser())
                using (HttpRequestMessage post = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(token, Encoding.ASCII) })
                {
                    post.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-www-form-urlencoded");
                    using (HttpResponseMessage response = await viewerHttp.SendAsync(post))
                    {
                        Assert.That((int)response.StatusCode, Is.EqualTo(200));
                        Assert.That(response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string> values), Is.True, "the viewer reads one Set-Cookie header");
                        setCookie = values.Single();
                    }
                }

                // Plain http grid: no Secure in what the pages send, and nothing else changed.
                Assert.That(setCookie, Does.Match("^halcyon_session=[A-Za-z0-9_-]{43}; Path=/; HttpOnly; SameSite=Strict$"), setCookie);
                (string name, string value) = ParseAsTheViewerDoes(setCookie);
                Assert.That(name, Is.EqualTo("halcyon_session"));
                cookie = name + "=" + value;

                string signedIn = await Account(cookie);
                Assert.That(signedIn, Does.Contain(account.First), "the account page shows the resident's name");
                Assert.That(signedIn, Is.Not.EqualTo(plain));

                // The token was single use: the same post again gets no cookie, and ends the session the first made.
                using (HttpClient viewerHttp = Browser())
                using (HttpRequestMessage again = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(token, Encoding.ASCII) })
                {
                    again.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-www-form-urlencoded");
                    using (HttpResponseMessage response = await viewerHttp.SendAsync(again))
                    {
                        Assert.That((int)response.StatusCode, Is.EqualTo(400));
                        Assert.That(response.Headers.Contains("Set-Cookie"), Is.False);
                    }
                }
                Assert.That(await Account(cookie), Is.EqualTo(plain), "a replayed token ends the session it made");
            }

            Assert.That(await Account(cookie), Is.EqualTo(plain), "after logout the page is the plain one");
        }

        [Test]
        public async Task AfterTheViewerLogsOutTheCookieOfItsSessionGetsThePlainPage()
        {
            ViewerAccount account = await World.CreateAccount();
            string cookie;
            string plain = await Account(null);
            ViewerSession viewer = await ViewerSession.LogIn(World, account, loginUri: m_loginUri);
            try
            {
                string url = (string)viewer.LoginResponse["openid_url"];
                string token = (string)viewer.LoginResponse["openid_token"];
                using (HttpClient viewerHttp = Browser())
                using (HttpRequestMessage post = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(token, Encoding.ASCII) })
                {
                    post.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-www-form-urlencoded");
                    using (HttpResponseMessage response = await viewerHttp.SendAsync(post))
                    {
                        (string name, string value) = ParseAsTheViewerDoes(response.Headers.GetValues("Set-Cookie").Single());
                        cookie = name + "=" + value;
                    }
                }
                Assert.That(await Account(cookie), Does.Contain(account.First));
            }
            finally
            {
                await viewer.DisposeAsync();
            }

            // The region tells the login service the agent is gone; the next page asks and finds no session.
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            string after = await Account(cookie);
            while (after != plain && DateTime.UtcNow < deadline)
            {
                await Task.Delay(250);
                after = await Account(cookie);
            }
            Assert.That(after, Is.EqualTo(plain), "after logout the page is the plain one");
        }
    }
}
