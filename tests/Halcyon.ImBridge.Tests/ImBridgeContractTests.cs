using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using Halcyon.ImBridge.Data;
using Halcyon.ImBridge.Grid;
using Halcyon.ImBridge.Messaging;
using Halcyon.ImBridge.Offline;
using Halcyon.ServiceHost;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// The bridge's wire contract (brief 41 stage 1 item 4; ADR 0029 point 5). The host's health, token (with a rotation), path and exempt-route contracts against the real
    /// service are inherited from <see cref="ServiceContractTests{TSettings}"/>, including the host's probes of the two self-authenticated routes: a wrong secret gets the host's
    /// 401 byte for byte whatever the body is, so the credential is checked before the body is read. What is here is the service's own: its two operator routes pinned by golden
    /// files, the two offline routes' answers, and that the secret reaches no log. The service runs in process over a fake database and a fake grid; there is no XMPP stream
    /// (what would have been written to it is recorded).
    /// </summary>
    [TestFixture]
    public class ImBridgeContractTests : ServiceContractTests<ImBridgeSettings>
    {
        internal const string Secret = "offline-hook-secret-0123456789-abcdefghij";
        private static readonly Guid Alice = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
        private static readonly Guid Bob = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");

        private static FakeGrid s_grid;
        private static FakeImStore s_store;
        private static ConcurrentQueue<XElement> s_sent;
        private static volatile bool s_streamUp;

        [OneTimeSetUp]
        public void MakeTheWorld()
        {
            s_grid = new FakeGrid();
            s_store = new FakeImStore();
            s_store.AddActiveLink(Alice, "a-abc12345");
            s_store.Accounts[Alice] = new AccountInfo(Alice, "Alice", "Liddell", false);
        }

        [OneTimeTearDown]
        public void RemoveTheWorld()
        {
            s_grid.Dispose();
        }

        [SetUp]
        public void ResetTheStream()
        {
            s_sent = new ConcurrentQueue<XElement>();
            s_streamUp = true;
        }

        internal static ImBridgeSettings Valid()
        {
            return new ImBridgeSettings
            {
                Token = "im-bridge-contract-test-token-01",
                CoreConnectionString = "Server=never-opened;Database=none;",
                OfflineSecret = Secret,
                GridKey = "grid-key-for-the-contract-tests",
                ServiceAvatarId = Guid.NewGuid().ToString(),
                XmppDomain = "example.test",
                XmppServerHost = "xmpp.example.test",
                XmppComponentSecret = "component-secret-for-the-tests",
                UserServerUrl = "http://127.0.0.1:1",
                GridServerUrl = "http://127.0.0.1:1",
            };
        }

        internal static ImBridgeRuntime Runtime(ImBridgeSettings settings)
        {
            GridClient grid = new GridClient(s_grid.Url, s_grid.Url, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1));
            BridgeMessenger messenger = new BridgeMessenger(settings, s_store, grid, stanza =>
            {
                if (!s_streamUp)
                    return Task.FromResult(false);
                s_sent.Enqueue(stanza);
                return Task.FromResult(true);
            }, TimeProvider.System);
            return new ImBridgeRuntime(settings, s_store, grid, null, messenger, new OfflineUpstream(settings));
        }

        protected override ServiceDefinition<ImBridgeSettings> Definition { get { return ImBridgeService.CreateDefinition(Runtime); } }

        protected override string ServiceRoute { get { return "/im/v1/status"; } }

        protected override ImBridgeSettings ValidSettings()
        {
            return Valid();
        }

        internal static string TextIm(Guid from, string fromName, Guid to, string text, int dialog = 0)
        {
            return "<?xml version=\"1.0\" encoding=\"utf-8\"?><GridInstantMessage xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><fromAgentID>" + from + "</fromAgentID><fromAgentName>" + fromName
                + "</fromAgentName><toAgentID>" + to + "</toAgentID><dialog>" + dialog + "</dialog><fromGroup>false</fromGroup><message>" + System.Security.SecurityElement.Escape(text)
                + "</message><imSessionID>" + Guid.NewGuid() + "</imSessionID><offline>1</offline></GridInstantMessage>";
        }

        protected override IEnumerable<ExemptProbe> ExemptProbes()
        {
            // A dialog the bridge does not relay: it is understood, goes nowhere and is answered false, without touching the database or the grid.
            string save = TextIm(Bob, "Bob Builder", Alice, "x", dialog: 41);
            yield return new ExemptProbe("POST", ImBridgeSettings.HookPrefix + Secret + "/SaveMessage/", 200, save, ImBridgeSettings.HookPrefix + Secret + "X/SaveMessage/") { ContentType = "text/xml" };
            yield return new ExemptProbe("POST", ImBridgeSettings.HookPrefix + Secret + "/RetrieveMessages/", 200, "<UUID><Guid>" + Alice + "</Guid></UUID>", ImBridgeSettings.HookPrefix + "x" + Secret + "/RetrieveMessages/") { ContentType = "text/xml" };
        }

        private async Task<(int Status, string Body, string ContentType)> Post(string path, string body, string token = null)
        {
            using (HttpClient client = new HttpClient())
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + path) { Content = new StringContent(body, Encoding.UTF8, "text/xml") })
            {
                if (token != null)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using (HttpResponseMessage response = await client.SendAsync(request))
                    return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(), response.Content.Headers.ContentType?.MediaType);
            }
        }

        private async Task<string> Get(string path)
        {
            using (HttpClient client = new HttpClient())
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + path))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServiceToken);
                using (HttpResponseMessage response = await client.SendAsync(request))
                {
                    Assert.That((int)response.StatusCode, Is.EqualTo(200), path);
                    return await response.Content.ReadAsStringAsync();
                }
            }
        }

        [Test]
        public async Task TheStatusAndStreamRoutesAreTheGoldenShapesAndNeitherLooksAtTheXmppServerOrTheDatabase()
        {
            string status = await Get("/im/v1/status");
            Assert.That(status, Is.EqualTo("{\"service\":\"im-bridge\",\"contract\":1}"));
            GoldenJson.Assert(status, "status");

            string stream = await Get("/im/v1/stream");
            Assert.That(stream, Is.EqualTo("{\"connected\":false}"), "no stream in this process: an operator's answer, never a health check");
            GoldenJson.Assert(stream, "stream");
        }

        [Test]
        public void TheOnlyRouteDeclaredExemptIsTheOfflineHookPrefixForPostAndNothingElse()
        {
            Assert.That(App.TokenExemptions, Has.Count.EqualTo(1));
            Assert.That(App.TokenExemptions[0].Template, Does.Contain("/offline-hook/"));
            Assert.That(App.TokenExemptions[0].Template, Does.Not.Contain(Secret), "a template goes to the start-up log: the secret is a route parameter, never in it");
            Assert.That(App.TokenExemptions[0].Methods, Is.EqualTo(new[] { "POST" }));
            Assert.That(App.TokenExemptions[0].Mode, Is.EqualTo(TokenExemptionMode.SelfAuthenticated));
        }

        [Test]
        public async Task AWrongSecretNoSecretAndTheBearerTokenInsteadOfTheSecretAreAllTheSameBytesAsAnUnknownPath()
        {
            Uri uri = new Uri(BaseUrl);
            RawAnswer unknown = await RawHttp.Send(uri, "POST", "/nothing/here", "x", "Content-Type: text/xml");
            Assert.That(unknown.Status, Is.EqualTo(401));

            foreach (string target in new[]
            {
                ImBridgeSettings.HookPrefix + "wrong-secret/SaveMessage/",
                ImBridgeSettings.HookPrefix + Secret.Substring(0, Secret.Length - 1) + "/SaveMessage/",   // a prefix of the secret
                ImBridgeSettings.HookPrefix + Secret + "x/SaveMessage/",                                    // the secret and more
                ImBridgeSettings.HookPrefix + "wrong-secret/RetrieveMessages/",
                ImBridgeSettings.HookPrefix + new string('a', 3000) + "/SaveMessage/",
            })
            {
                RawAnswer refused = await RawHttp.Send(uri, "POST", target, TextIm(Bob, "Bob Builder", Alice, "x"), "Content-Type: text/xml");
                Assert.That(refused.Status, Is.EqualTo(401), target.Length > 100 ? "a very long secret" : target);
                Assert.That(refused.Body, Is.EqualTo(unknown.Body), "byte for byte the host's 401");

                RawAnswer withToken = await RawHttp.Send(uri, "POST", target, TextIm(Bob, "Bob Builder", Alice, "x"), "Content-Type: text/xml", "Authorization: Bearer " + ServiceToken);
                Assert.That(withToken.Status, Is.EqualTo(401), "the Bearer token is not a credential for the hook");
                Assert.That(withToken.Body, Is.EqualTo(unknown.Body));
            }
        }

        [Test]
        public async Task APathThatIsNotARouteOfTheHookIsTheSameBytesToo()
        {
            Uri uri = new Uri(BaseUrl);
            RawAnswer unknown = await RawHttp.Send(uri, "POST", "/nothing/here", "x", "Content-Type: text/xml");

            // No secret segment, an encoded character in it, another method name under the prefix: none of these is a route, so none gets past the host's guard.
            foreach (string target in new[] { ImBridgeSettings.HookPrefix + "/SaveMessage/", ImBridgeSettings.HookPrefix + "%73ecret/SaveMessage/", ImBridgeSettings.HookPrefix + Secret + "/Other/", ImBridgeSettings.HookPrefix + Secret })
            {
                RawAnswer refused = await RawHttp.Send(uri, "POST", target, "x", "Content-Type: text/xml");
                Assert.That(refused.Status, Is.EqualTo(401), target);
                Assert.That(refused.Body, Is.EqualTo(unknown.Body), target);
            }
        }

        [Test]
        public async Task TheSecretIsCheckedBeforeTheBodyIsReadSoABrokenBodyIs401ToAStrangerAnd400ToARegion()
        {
            Assert.That((await Post(ImBridgeSettings.HookPrefix + "wrong/SaveMessage/", "<broken")).Status, Is.EqualTo(401));
            Assert.That((await Post(ImBridgeSettings.HookPrefix + Secret + "/SaveMessage/", "<broken")).Status, Is.EqualTo(400));
        }

        [Test]
        public async Task AnImForALinkedAvatarIsSentToThePhoneAndAnsweredTrueAndAnythingElseIsFalse()
        {
            var linked = await Post(ImBridgeSettings.HookPrefix + Secret + "/SaveMessage/", TextIm(Bob, "Bob Builder", Alice, "are you there?"));
            Assert.That(linked.Status, Is.EqualTo(200));
            Assert.That(linked.ContentType, Is.EqualTo("text/xml"));
            Assert.That(linked.Body, Does.Contain("<boolean>true</boolean>"));
            Assert.That(s_sent.Select(s => s.Name.LocalName), Is.EqualTo(new[] { "presence", "message" }));
            Assert.That(s_sent.Last().Element("body")?.Value, Is.EqualTo("are you there?"));

            var unlinked = await Post(ImBridgeSettings.HookPrefix + Secret + "/SaveMessage/", TextIm(Alice, "Alice Liddell", Bob, "hello"));
            Assert.That(unlinked.Body, Does.Contain("<boolean>false</boolean>"), "no link: the region's own behaviour applies");
            var typing = await Post(ImBridgeSettings.HookPrefix + Secret + "/SaveMessage/", TextIm(Bob, "Bob Builder", Alice, "", dialog: 41));
            Assert.That(typing.Body, Does.Contain("<boolean>false</boolean>"));
        }

        [Test]
        public async Task WhenTheStreamIsDownSaveMessageIsFalseSoTheSenderSeesTheRegionsOwnMessageNotSavedAndNothingWorse()
        {
            s_streamUp = false;

            var reply = await Post(ImBridgeSettings.HookPrefix + Secret + "/SaveMessage/", TextIm(Bob, "Bob Builder", Alice, "x"));

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(reply.Body, Does.Contain("<boolean>false</boolean>"));
        }

        [Test]
        public async Task RetrieveMessagesWithNoUpstreamIsTheEmptyList()
        {
            var reply = await Post(ImBridgeSettings.HookPrefix + Secret + "/RetrieveMessages/", "<UUID><Guid>" + Alice + "</Guid></UUID>");

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(reply.ContentType, Is.EqualTo("text/xml"));
            Assert.That(XElement.Parse(reply.Body).Name.LocalName, Is.EqualTo("ArrayOfGridInstantMessage"));
            Assert.That(XElement.Parse(reply.Body).HasElements, Is.False);
        }

        [Test]
        public async Task ABodyOverTheLimitIsAnEntityTooLargeBeforeTheRouteRunsEvenWithTheRightSecret()
        {
            var reply = await Post(ImBridgeSettings.HookPrefix + Secret + "/SaveMessage/", new string('x', GridImXml.MaxBodyBytes + 10));

            Assert.That(reply.Status, Is.EqualTo(413));
        }

        [Test]
        public async Task NeitherTheSecretNorAWrongGuessNorABodyReachesTheLog()
        {
            using (LogCapture log = new LogCapture())
            {
                await Post(ImBridgeSettings.HookPrefix + Secret + "/SaveMessage/", TextIm(Bob, "Bob Builder", Alice, "secret-body-for-the-log-test"));
                await Post(ImBridgeSettings.HookPrefix + "a-wrong-guess-for-the-log-test/SaveMessage/", TextIm(Bob, "Bob Builder", Alice, "another-secret-body"));
                await Post(ImBridgeSettings.HookPrefix + Secret + "/SaveMessage/", "<broken secret-body-xyz");
                await Post(ImBridgeSettings.HookPrefix + "a-wrong-guess-for-the-log-test/RetrieveMessages/", "x");

                string everything = log.Text();
                Assert.That(everything, Does.Not.Contain(Secret));
                Assert.That(everything, Does.Not.Contain("a-wrong-guess-for-the-log-test"));
                Assert.That(everything, Does.Not.Contain("secret-body"));
                Assert.That(everything, Does.Not.Contain("Bob Builder"));
            }
        }
    }
}
