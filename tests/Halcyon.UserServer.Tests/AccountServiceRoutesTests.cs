using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// The account service routes (ADR 0051 decision 1.3, brief 123 item C1 stage 1): <c>POST /account-service/v1/&lt;name&gt;</c> on the user server's own port, JSON, behind a secret of its own that is checked from
    /// the headers before the body is read. With no token configured the paths are not there. <c>signup/options</c> says which sign-up modes are in force; the answer is pinned by a golden file.
    /// </summary>
    [TestFixture]
    public class AccountServiceRoutesTests
    {
        private const string Token = "account-service-token-0123456789-abcdefghij";
        private const string Previous = "account-service-previous-0123456789-abcdefgh";
        private const string OptionsPath = "/account-service/v1/signup/options";

        private BaseHttpServer m_server;
        private int m_port;
        private FakeGridSettings m_table;

        private void Start(string token = Token, string previous = null, IReadOnlyList<string> configured = null)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            m_port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            m_table = new FakeGridSettings();
            SignUpModesSetting modes = new SignUpModesSetting(m_table, configured ?? new[] { "invite" }, TimeSpan.Zero);
            AccountServiceRoutes routes = new AccountServiceRoutes(new AccountServiceSettings { Token = token, PreviousToken = previous }, modes);
            m_server = new BaseHttpServer((uint)m_port, IPAddress.Loopback);
            routes.Register(m_server);
            m_server.Start();
        }

        [TearDown]
        public void StopServer()
        {
            m_server?.Stop();
        }

        private sealed class Answer
        {
            public int Status;
            public string Body;
            public string ContentType;

            /// <summary>Every header of the answer but the clock's, lower-cased by name, in a fixed order: what a stranger could compare.</summary>
            public string Headers;
        }

        /// <summary>The answer's headers as one comparable text. The date is the one header that differs by the second.</summary>
        private static string HeadersOf(HttpResponseMessage answer)
        {
            return String.Join("\n", answer.Headers.Concat(answer.Content.Headers)
                .Where(h => !String.Equals(h.Key, "Date", StringComparison.OrdinalIgnoreCase))
                .Select(h => h.Key.ToLowerInvariant() + ": " + String.Join(",", h.Value))
                .OrderBy(h => h, StringComparer.Ordinal));
        }

        private async Task<Answer> Post(string path, string body, params string[] authorization)
        {
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + m_port + path)
            {
                Content = new StringContent(body ?? String.Empty, Encoding.UTF8, "application/json"),
            };
            foreach (string value in authorization)
                request.Headers.TryAddWithoutValidation("Authorization", value);
            using HttpResponseMessage answer = await http.SendAsync(request);
            return new Answer { Status = (int)answer.StatusCode, Body = await answer.Content.ReadAsStringAsync(), ContentType = answer.Content.Headers.ContentType?.MediaType, Headers = HeadersOf(answer) };
        }

        private static string Bearer(string token)
        {
            return "Bearer " + token;
        }

        [Test]
        public async Task WithNoTokenConfiguredThePathsAreNotThereAndEveryCallIsTheServersOwn404()
        {
            Start(token: String.Empty);

            Answer withToken = await Post(OptionsPath, "{}", Bearer(Token));
            Answer without = await Post(OptionsPath, "{}");
            Answer other = await Post("/account-service/v1/nothing", "{}", Bearer(Token));

            Assert.That(withToken.Status, Is.EqualTo(404));
            Assert.That(without.Status, Is.EqualTo(404));
            Assert.That(withToken.Body, Is.EqualTo(other.Body), "the same answer as any path that is not there");
        }

        [Test]
        public void RegisterSaysWhetherAnythingWasRegistered()
        {
            SignUpModesSetting modes = new SignUpModesSetting(new FakeGridSettings(), Array.Empty<string>(), TimeSpan.Zero);
            BaseHttpServer http = new BaseHttpServer(1, IPAddress.Loopback);

            Assert.That(new AccountServiceRoutes(new AccountServiceSettings(), modes).Register(http), Is.False);
            Assert.That(http.GetStreamHandlerKeys().Any(k => k.Contains("account-service")), Is.False);
            Assert.That(new AccountServiceRoutes(new AccountServiceSettings { Token = Token }, modes).Register(http), Is.True);
            Assert.That(http.GetStreamHandlerKeys().Count(k => k.Contains("account-service")), Is.EqualTo(1), "one route in stage 1: signup/options");
        }

        [Test]
        public async Task TheTokenIsCheckedBeforeTheBodyIsReadWhateverTheBodyIs()
        {
            Start();
            // Far over the 16 KiB bound; no larger than the socket buffers absorb, because a server that answers and closes without reading makes a client that is still writing see a broken pipe (the service host's contract is sized the same way).
            string huge = new string('x', OperatingSystem.IsWindows() ? 20_000 : 200_000);
            string[][] ways =
            {
                new string[0],
                new[] { Bearer("not-the-token") },
                new[] { Bearer(Token), Bearer(Token) },
                new[] { Bearer(Token), Bearer("not-the-token") },
                new[] { "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Token + ":" + Token)) },
                new[] { "Bearer " },
                new[] { Token },
                new[] { "bearer" },
            };

            List<(string Way, Answer Empty, Answer Malformed, Answer Huge)> answers = new List<(string, Answer, Answer, Answer)>();
            foreach (string[] way in ways)
            {
                answers.Add((String.Join(" | ", way), await Post(OptionsPath, "", way), await Post(OptionsPath, "{not json", way), await Post(OptionsPath, huge, way)));
            }

            Answer unknown = await Post("/no-such-path/at-all", "");
            foreach ((string way, Answer empty, Answer malformed, Answer big) in answers)
            {
                // Review L5: a refusal is the server's own 404, so a stranger cannot tell that the service is on.
                Assert.That(empty.Status, Is.EqualTo(404), way);
                Assert.That(malformed.Status, Is.EqualTo(404), way);
                Assert.That(big.Status, Is.EqualTo(404), "an oversized body is not the answer to a stranger: " + way);
                Assert.That((malformed.Body, malformed.ContentType), Is.EqualTo((empty.Body, empty.ContentType)), "a malformed body is not told from none: " + way);
                Assert.That((big.Body, big.ContentType), Is.EqualTo((empty.Body, empty.ContentType)), "a huge body is not told from none: " + way);
            }
            Assert.That(answers.Select(a => (a.Empty.Status, a.Empty.Body, a.Empty.Headers)).Distinct().Count(), Is.EqualTo(1), "every way of being refused gets the same answer");
            Assert.That((answers[0].Empty.Status, answers[0].Empty.Body, answers[0].Empty.ContentType), Is.EqualTo((unknown.Status, unknown.Body, unknown.ContentType)), "and it is the answer to any path that is not there");
        }

        [Test]
        public async Task AStrangerCannotTellThatTheServiceIsOnNotByTheStatusNotByTheBodyNotByAHeader()
        {
            Start();
            Answer unknownPath = await Post("/no-such-path/at-all", "{}");
            Answer unknownUnderTheOtherPrefix = await Post("/not-account-service/v1/signup/options", "{}", Bearer("wrong"));

            foreach (string[] way in new[] { new string[0], new[] { Bearer("wrong") }, new[] { Bearer(Token + "x") } })
            {
                Answer refused = await Post(OptionsPath, "{}", way);
                Assert.That((refused.Status, refused.Body, refused.Headers), Is.EqualTo((unknownPath.Status, unknownPath.Body, unknownPath.Headers)), String.Join(" | ", way));
                Assert.That(refused.Headers, Does.Not.Contain("www-authenticate"));
            }
            Assert.That(unknownUnderTheOtherPrefix.Headers, Is.EqualTo(unknownPath.Headers));

            using HttpClient http = new HttpClient();
            using HttpResponseMessage get = await http.GetAsync("http://127.0.0.1:" + m_port + OptionsPath);
            using HttpResponseMessage getUnknown = await http.GetAsync("http://127.0.0.1:" + m_port + "/no-such-path/at-all");
            Assert.That((int)get.StatusCode, Is.EqualTo((int)getUnknown.StatusCode));
        }

        [Test]
        public async Task TheTokenAndThePreviousTokenOfARotationBothOpenTheRoute()
        {
            Start(previous: Previous);

            Assert.That((await Post(OptionsPath, "{}", Bearer(Token))).Status, Is.EqualTo(200));
            Assert.That((await Post(OptionsPath, "{}", Bearer(Previous))).Status, Is.EqualTo(200));
            Assert.That((await Post(OptionsPath, "{}", Bearer(Previous + "x"))).Status, Is.EqualTo(404), "a wrong token is the server's own 404");
        }

        [Test]
        public async Task TheBodyIsBoundedAtTheRoutesOwnLimitAndAnOverLongOneIs413UnreadForACaller()
        {
            Start();

            Answer big = await Post(OptionsPath, "{\"pad\":\"" + new string('x', 20 * 1024) + "\"}", Bearer(Token));

            Assert.That(big.Status, Is.EqualTo(413));
        }

        [TestCase("")]
        [TestCase("{}")]
        [TestCase("  {} ")]
        [TestCase("{\"address\":\"203.0.113.7\"}")]
        public async Task SignUpOptionsAnswersTheModesInForceAsJson(string body)
        {
            Start(configured: new[] { "invite", "approval" });

            Answer answer = await Post(OptionsPath, body, Bearer(Token));

            Assert.That(answer.Status, Is.EqualTo(200));
            Assert.That(answer.ContentType, Is.EqualTo("application/json"));
            JsonElement root = JsonDocument.Parse(answer.Body).RootElement;
            Assert.That(root.GetProperty("outcome").GetString(), Is.EqualTo("ok"));
            Assert.That(root.GetProperty("modes").EnumerateArray().Select(e => e.GetString()), Is.EqualTo(new[] { "invite", "approval" }));
        }

        [Test]
        public async Task TheModesAreTheRowOfGridsettingsWhenThereIsOneAndEmptyMeansClosed()
        {
            Start(configured: new[] { "invite" });

            m_table.Plant("signup_modes", "open");
            Assert.That(JsonDocument.Parse((await Post(OptionsPath, "{}", Bearer(Token))).Body).RootElement.GetProperty("modes").EnumerateArray().Select(e => e.GetString()), Is.EqualTo(new[] { "open" }));

            m_table.Plant("signup_modes", "");
            Answer closed = await Post(OptionsPath, "{}", Bearer(Token));
            Assert.That(JsonDocument.Parse(closed.Body).RootElement.GetProperty("modes").GetArrayLength(), Is.EqualTo(0));
            Assert.That(JsonDocument.Parse(closed.Body).RootElement.GetProperty("outcome").GetString(), Is.EqualTo("ok"), "closed is an answer, not a failure");
        }

        [Test]
        public async Task AMalformedBodyWithTheTokenIsABadRequestOfAFixedClassAndNeverEchoesTheBody()
        {
            Start();

            Answer answer = await Post(OptionsPath, "{not json secret-marker", Bearer(Token));

            Assert.That(answer.Status, Is.EqualTo(400));
            Assert.That(JsonDocument.Parse(answer.Body).RootElement.GetProperty("outcome").GetString(), Is.EqualTo("bad_request"));
            Assert.That(answer.Body, Does.Not.Contain("secret-marker"));
        }

        [Test]
        public async Task TheAnswerIsPinnedByAGoldenFile()
        {
            Start(configured: new[] { "invite" });

            GoldenJson.Assert((await Post(OptionsPath, "{}", Bearer(Token))).Body, "account-service-signup-options");
        }

        [Test]
        public async Task OptionsSayWhetherANoteIsAskedForOnlyWhenApprovalIsAMode()
        {
            Start(configured: new[] { "invite" });
            JsonElement invite = JsonDocument.Parse((await Post(OptionsPath, "{}", Bearer(Token))).Body).RootElement;
            m_server.Stop();
            Start(configured: new[] { "approval" });
            JsonElement approval = JsonDocument.Parse((await Post(OptionsPath, "{}", Bearer(Token))).Body).RootElement;

            Assert.That(invite.TryGetProperty("ask_note", out _), Is.False, "the answer for the modes of stage 3 is what it was");
            Assert.That(approval.GetProperty("ask_note").GetBoolean(), Is.True);
        }

        [Test]
        public async Task OnlyAPostToTheExactPathIsAnswered()
        {
            Start();

            using HttpClient http = new HttpClient();
            HttpRequestMessage get = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + m_port + OptionsPath);
            get.Headers.Authorization = AuthenticationHeaderValue.Parse(Bearer(Token));
            using HttpResponseMessage got = await http.SendAsync(get);

            Assert.That((int)got.StatusCode, Is.EqualTo(404), "a GET is not a call");
            Assert.That((await Post(OptionsPath + "X", "{}", Bearer(Token))).Status, Is.EqualTo(404), "a longer path is not the route");
            Assert.That((await Post(OptionsPath + "/", "{}", Bearer(Token))).Status, Is.EqualTo(404));
            Assert.That((await Post("/account-service/v2/signup/options", "{}", Bearer(Token))).Status, Is.EqualTo(404), "no other version");
        }

        [Test]
        public async Task NothingOfTheTokenOrABodyIsLogged()
        {
            using LogCapture log = new LogCapture();
            Start(previous: Previous);

            await Post(OptionsPath, "{\"address\":\"198.51.100.99\",\"note\":\"typed-by-a-stranger\"}", Bearer("wrong-token-value-1234567890abc"));
            await Post(OptionsPath, "{\"address\":\"198.51.100.99\",\"note\":\"typed-by-a-stranger\"}", Bearer(Token));
            await Post(OptionsPath, "{not json typed-by-a-stranger", Bearer(Token));

            string all = String.Join("\n", log.Lines);
            Assert.That(all, Does.Not.Contain(Token));
            Assert.That(all, Does.Not.Contain(Previous));
            Assert.That(all, Does.Not.Contain("wrong-token-value-1234567890abc"));
            Assert.That(all, Does.Not.Contain("typed-by-a-stranger"));
        }
    }
}
