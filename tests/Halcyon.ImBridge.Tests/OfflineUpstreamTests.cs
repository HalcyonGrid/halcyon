using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Halcyon.ImBridge.Data;
using Halcyon.ServiceHost;
using NUnit.Framework;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// The <c>legacy</c> offline upstream (brief 41 decision 5): the website toolkit's page, which speaks the region's XML protocol. <c>SaveMessage</c> and <c>RetrieveMessages</c> are
    /// POSTed on <b>unchanged</b> (the same bytes, <c>text/xml</c>, the path appended to the configured address) and the page's answer is the answer; the bridge adds a phone copy for
    /// an IM it can take, and never stores a body of its own. A page that does not answer leaves the bridge to answer for itself.
    /// </summary>
    [TestFixture]
    public class OfflineUpstreamTests
    {
        private static readonly Guid Alice = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
        private static readonly Guid Bob = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");
        private static readonly string Secret = ImBridgeContractTests.Secret;

        internal sealed class Page : IDisposable
        {
            private readonly HttpListener m_listener = new HttpListener();
            public ConcurrentQueue<(string Path, string ContentType, byte[] Body)> Requests { get; } = new ConcurrentQueue<(string, string, byte[])>();
            public byte[] SaveReply = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><boolean>true</boolean>");

            /// <summary>When set, the reply to the n-th <c>SaveMessage</c> (counted from 1) instead of <see cref="SaveReply"/>.</summary>
            public Func<int, byte[]> SaveReplyForCall;
            private int m_saves;
            public byte[] RetrieveReply = Encoding.UTF8.GetBytes("<ArrayOfGridInstantMessage><GridInstantMessage><message>from the page</message></GridInstantMessage></ArrayOfGridInstantMessage>");
            public int Port { get; } = FakeGrid.FreePort();

            public Page()
            {
                m_listener.Prefixes.Add("http://127.0.0.1:" + Port + "/");
                m_listener.Start();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        while (true)
                        {
                            HttpListenerContext context = await m_listener.GetContextAsync();
                            using (MemoryStream body = new MemoryStream())
                            {
                                await context.Request.InputStream.CopyToAsync(body);
                                Requests.Enqueue((context.Request.Url.AbsolutePath, context.Request.ContentType, body.ToArray()));
                            }
                            bool save = context.Request.Url.AbsolutePath.EndsWith("/SaveMessage/");
                            byte[] reply = save ? (SaveReplyForCall?.Invoke(Interlocked.Increment(ref m_saves)) ?? SaveReply) : RetrieveReply;
                            context.Response.ContentType = "text/xml";
                            await context.Response.OutputStream.WriteAsync(reply);
                            context.Response.Close();
                        }
                    }
                    catch (Exception e) when (e is HttpListenerException || e is ObjectDisposedException || e is InvalidOperationException)
                    {
                    }
                });
            }

            public void Dispose()
            {
                m_listener.Close();
            }
        }

        private FakeGrid m_grid;
        private FakeImStore m_store;
        private System.Collections.Generic.List<System.Xml.Linq.XElement> m_sent;

        [SetUp]
        public void SetUp()
        {
            m_grid = new FakeGrid();
            m_store = new FakeImStore();
            m_store.AddActiveLink(Alice, "a-abc12345");
            m_store.Accounts[Alice] = new AccountInfo(Alice, "Alice", "Liddell", false);
            m_sent = new System.Collections.Generic.List<XElement>();
        }

        [TearDown]
        public void TearDown()
        {
            m_grid.Dispose();
        }

        private ServiceApp Start(string upstream, string url)
        {
            ImBridgeSettings settings = ImBridgeContractTests.Valid();
            settings.ListenAddress = "127.0.0.1";
            settings.Port = 0;
            settings.OfflineUpstream = upstream;
            settings.OfflineUpstreamUrl = url;
            Assert.That(settings.Problems(), Is.Empty);

            ServiceApp app = ServiceProgram.CreateApp(ImBridgeService.CreateDefinition(s =>
            {
                Halcyon.ImBridge.Grid.GridClient grid = new Halcyon.ImBridge.Grid.GridClient(m_grid.Url, m_grid.Url, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1));
                var messenger = new Halcyon.ImBridge.Messaging.BridgeMessenger(s, m_store, grid, stanza =>
                {
                    lock (m_sent)
                        m_sent.Add(stanza);
                    return Task.FromResult(true);
                }, TimeProvider.System);
                return new ImBridgeRuntime(s, m_store, grid, null, messenger, new Halcyon.ImBridge.Offline.OfflineUpstream(s));
            }), settings);
            app.Start();
            return app;
        }

        private static string Url(ServiceApp app, string path)
        {
            return app.Addresses.First().Replace("[::]", "127.0.0.1").Replace("0.0.0.0", "127.0.0.1").TrimEnd('/') + path;
        }

        private static async Task<(int Status, byte[] Body, string ContentType)> Post(string url, byte[] body)
        {
            using (HttpClient client = new HttpClient())
            using (ByteArrayContent content = new ByteArrayContent(body))
            {
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/xml");
                using (HttpResponseMessage response = await client.PostAsync(url, content))
                    return ((int)response.StatusCode, await response.Content.ReadAsByteArrayAsync(), response.Content.Headers.ContentType?.MediaType);
            }
        }

        [Test]
        public async Task SaveMessageIsForwardedUnchangedAndThePagesAnswerIsTheAnswer()
        {
            using (Page page = new Page())
            using (ServiceApp app = Start("legacy", "http://127.0.0.1:" + page.Port + "/toolkit/offline"))
            {
                page.SaveReply = Encoding.UTF8.GetBytes("<boolean>false</boolean>");
                byte[] body = Encoding.UTF8.GetBytes(ImBridgeContractTests.TextIm(Bob, "Bob Builder", Guid.Parse("cccccccc-0000-0000-0000-00000000000c"), "for someone with no phone & <more>"));

                var reply = await Post(Url(app, ImBridgeSettings.HookPrefix + Secret + "/SaveMessage/"), body);

                var seen = page.Requests.Single();
                Assert.That(seen.Path, Is.EqualTo("/toolkit/offline/SaveMessage/"));
                Assert.That(seen.ContentType, Does.StartWith("text/xml"));
                Assert.That(seen.Body, Is.EqualTo(body), "the same bytes");
                Assert.That(Encoding.UTF8.GetString(reply.Body), Is.EqualTo("<boolean>false</boolean>"), "the page's answer, not the bridge's");
                Assert.That(m_sent, Is.Empty, "nobody to send a copy to");
            }
        }

        [Test]
        public async Task AnImForALinkedAvatarGoesToThePhoneAndOnToThePageAndTheAnswerIsStillThePages()
        {
            using (Page page = new Page())
            using (ServiceApp app = Start("legacy", "http://127.0.0.1:" + page.Port))
            {
                byte[] body = Encoding.UTF8.GetBytes(ImBridgeContractTests.TextIm(Bob, "Bob Builder", Alice, "both"));

                var reply = await Post(Url(app, ImBridgeSettings.HookPrefix + Secret + "/SaveMessage/"), body);

                Assert.That(page.Requests.Single().Body, Is.EqualTo(body));
                Assert.That(Encoding.UTF8.GetString(reply.Body), Does.Contain("<boolean>true</boolean>"));
                lock (m_sent)
                    Assert.That(m_sent.Last().Element("body")?.Value, Is.EqualTo("both"));
            }
        }

        [Test]
        public async Task ABodyTheBridgeCannotReadIsStillPassedOnForThePageToJudge()
        {
            using (Page page = new Page())
            using (ServiceApp app = Start("legacy", "http://127.0.0.1:" + page.Port))
            {
                byte[] body = Encoding.UTF8.GetBytes("<not-an-im/>");

                await Post(Url(app, ImBridgeSettings.HookPrefix + Secret + "/SaveMessage/"), body);

                Assert.That(page.Requests.Single().Body, Is.EqualTo(body));
            }
        }

        [Test]
        public async Task RetrieveMessagesIsForwardedUnchangedAndTheListComesBackAsItCame()
        {
            using (Page page = new Page())
            using (ServiceApp app = Start("legacy", "http://127.0.0.1:" + page.Port))
            {
                byte[] body = Encoding.UTF8.GetBytes("<UUID><Guid>" + Alice + "</Guid></UUID>");

                var reply = await Post(Url(app, ImBridgeSettings.HookPrefix + Secret + "/RetrieveMessages/"), body);

                Assert.That(page.Requests.Single().Path, Is.EqualTo("/RetrieveMessages/"));
                Assert.That(page.Requests.Single().Body, Is.EqualTo(body));
                Assert.That(reply.Body, Is.EqualTo(page.RetrieveReply));
                Assert.That(reply.ContentType, Is.EqualTo("text/xml"));
            }
        }

        [Test]
        public async Task AnUpstreamThatIsNotThereLeavesTheBridgeAnsweringForItselfSaveByThePhoneCopyAndRetrieveWithAGatewayError()
        {
            using (ServiceApp app = Start("legacy", "http://127.0.0.1:" + FakeGrid.FreePort()))
            {
                var linked = await Post(Url(app, ImBridgeSettings.HookPrefix + Secret + "/SaveMessage/"), Encoding.UTF8.GetBytes(ImBridgeContractTests.TextIm(Bob, "Bob Builder", Alice, "x")));
                Assert.That(Encoding.UTF8.GetString(linked.Body), Does.Contain("<boolean>true</boolean>"), "the phone got it");

                var other = await Post(Url(app, ImBridgeSettings.HookPrefix + Secret + "/SaveMessage/"), Encoding.UTF8.GetBytes(ImBridgeContractTests.TextIm(Alice, "Alice Liddell", Bob, "x")));
                Assert.That(Encoding.UTF8.GetString(other.Body), Does.Contain("<boolean>false</boolean>"));

                var retrieve = await Post(Url(app, ImBridgeSettings.HookPrefix + Secret + "/RetrieveMessages/"), Encoding.UTF8.GetBytes("<UUID><Guid>" + Alice + "</Guid></UUID>"));
                Assert.That(retrieve.Status, Is.EqualTo(502));
            }
        }
    }
}
