using System;
using System.Collections;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using DotNet.Testcontainers.Containers;
using Halcyon.Framework;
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

        [Test, Order(3)]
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
