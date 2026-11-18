using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Halcyon.Framework.Servers;
using Halcyon.Grid.Framework;
using Halcyon.Grid.UserServer.Modules;

namespace Halcyon.UserServer.Tests
{
    /// <summary>A messaging server stand-in: an HTTP listener on a free loopback port that records what it is sent and answers as told.</summary>
    internal sealed class FakeMessagingServer : IDisposable
    {
        public enum Mode { Ok, BadXml, Hang }

        private readonly HttpListener m_listener = new HttpListener();
        private readonly CancellationTokenSource m_stop = new CancellationTokenSource();
        public readonly ConcurrentQueue<string> Requests = new ConcurrentQueue<string>();
        public readonly int Port;
        public Mode Behaviour = Mode.Ok;

        public FakeMessagingServer()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            m_listener.Prefixes.Add("http://127.0.0.1:" + Port + "/");
            m_listener.Start();
            Task.Run(Loop);
        }

        public string Uri { get { return "http://127.0.0.1:" + Port; } }

        private async Task Loop()
        {
            while (!m_stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try { context = await m_listener.GetContextAsync(); }
                catch { return; }
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using var reader = new System.IO.StreamReader(context.Request.InputStream, Encoding.UTF8);
                        string body = await reader.ReadToEndAsync();
                        Requests.Enqueue(context.Request.Url.AbsolutePath + " " + body);
                        if (Behaviour == Mode.Hang)
                            await Task.Delay(TimeSpan.FromSeconds(30), m_stop.Token);
                        byte[] answer = Encoding.UTF8.GetBytes(Behaviour == Mode.BadXml
                            ? "<<< this is not xml"
                            : "<?xml version=\"1.0\"?><methodResponse><params><param><value><struct></struct></value></param></params></methodResponse>");
                        context.Response.ContentType = "text/xml";
                        await context.Response.OutputStream.WriteAsync(answer);
                        context.Response.Close();
                    }
                    catch { }
                });
            }
        }

        public bool Got(string path) { return Requests.Any(r => r.StartsWith(path + " ")); }

        public int Count(string path) { return Requests.Count(r => r.StartsWith(path + " ")); }

        public void Dispose()
        {
            m_stop.Cancel();
            try { m_listener.Close(); } catch { }
        }
    }

    internal sealed class FakeCore : IGridServiceCore
    {
        public T Get<T>() { throw new NotSupportedException(); }
        public void RegisterInterface<T>(T iface) { }
        public bool TryGet<T>(out T iface) { iface = default; return false; }
        public Halcyon.Framework.Servers.HttpServer.BaseHttpServer GetHttpServer() { return null; }
    }

    /// <summary>The user server's notice loop against messaging servers that misbehave (brief 35 review, item 1): it must outlive every one of them.</summary>
    [TestFixture]
    public sealed class MessageServersConnectorTests
    {
        private MemoryMessageServerStore m_store;
        private MessageServerRegistry m_registry;
        private MessageServersConnector m_connector;

        [SetUp]
        public void StartTheRealLoop()
        {
            m_store = new MemoryMessageServerStore();
            m_registry = new MessageServerRegistry(m_store, TimeSpan.FromMinutes(3), TimeSpan.Zero);
            m_connector = new MessageServersConnector(m_registry);
            m_connector.Initialize(new FakeCore());
        }

        private static MessageServerInfo Hostile(string uri)
        {
            return new MessageServerInfo { URI = uri, sendkey = "send-secret", recvkey = "recv-secret" };
        }

        private static async Task<bool> Eventually(Func<bool> condition, TimeSpan within)
        {
            DateTime deadline = DateTime.UtcNow + within;
            while (DateTime.UtcNow < deadline)
            {
                if (condition())
                    return true;
                await Task.Delay(50);
            }
            return condition();
        }

        private static void Notify(MessageServersConnector connector)
        {
            connector.TellMessageServersAboutRegionShutdown(LibreMetaverse.UUID.Random());
        }

        [Test]
        public async Task ARegisteredAddressThatCannotBeCalledDoesNotKillTheLoopOrTheProcess()
        {
            // As persisted by a version that accepted it: a path with a colon, which the old URL builder turned into a port that is not one.
            m_store.Put(Hostile("http://127.0.0.1/x:y"), TimeSpan.FromMinutes(3));
            using FakeMessagingServer good = new FakeMessagingServer();
            Assert.That(m_registry.Register(Hostile(good.Uri)), Is.EqualTo(RegistryOutcome.Done));

            Notify(m_connector);
            Notify(m_connector);

            Assert.That(await Eventually(() => good.Count("/xmlrpc/process_region_shutdown") == 2, TimeSpan.FromSeconds(10)), Is.True,
                "both notices reached the good server: the loop survived the bad address");
        }

        [Test]
        public async Task AReplyThatIsNotXmlIsAFailedSendAndTheLoopGoesOn()
        {
            using FakeMessagingServer broken = new FakeMessagingServer { Behaviour = FakeMessagingServer.Mode.BadXml };
            using FakeMessagingServer good = new FakeMessagingServer();
            Assert.That(m_registry.Register(Hostile(broken.Uri)), Is.EqualTo(RegistryOutcome.Done));
            await Task.Delay(20);
            Assert.That(m_registry.Register(Hostile(good.Uri)), Is.EqualTo(RegistryOutcome.Done));

            Notify(m_connector);
            Notify(m_connector);

            Assert.That(await Eventually(() => good.Count("/xmlrpc/process_region_shutdown") == 2, TimeSpan.FromSeconds(10)), Is.True);
            Assert.That(broken.Count("/xmlrpc/process_region_shutdown"), Is.GreaterThanOrEqualTo(1), "the broken one was tried");
        }

        [Test]
        public async Task AServerThatNeverAnswersCostsOneTimeoutAndThenTheOthersAreTold()
        {
            using FakeMessagingServer hung = new FakeMessagingServer { Behaviour = FakeMessagingServer.Mode.Hang };
            using FakeMessagingServer good = new FakeMessagingServer();
            Assert.That(m_registry.Register(Hostile(hung.Uri)), Is.EqualTo(RegistryOutcome.Done));
            await Task.Delay(20);
            Assert.That(m_registry.Register(Hostile(good.Uri)), Is.EqualTo(RegistryOutcome.Done));

            Notify(m_connector);

            Assert.That(await Eventually(() => good.Got("/xmlrpc/process_region_shutdown"), TimeSpan.FromSeconds(15)), Is.True, "within the 6 second timeout of the hung one, plus a margin");
        }

        [Test]
        public async Task TheNoticeQueueIsBoundedAndTheOldestAreDroppedWithOneLogLine()
        {
            using FakeMessagingServer hung = new FakeMessagingServer { Behaviour = FakeMessagingServer.Mode.Hang };
            Assert.That(m_registry.Register(Hostile(hung.Uri)), Is.EqualTo(RegistryOutcome.Done));
            using LogCapture log = new LogCapture();

            Notify(m_connector);
            Assert.That(await Eventually(() => hung.Requests.Count == 1, TimeSpan.FromSeconds(5)), Is.True, "the loop is busy with the first notice");
            for (int i = 0; i < 1500; i++)
                Notify(m_connector);

            Assert.That(m_connector.PendingNotices, Is.EqualTo(1000));
            Assert.That(log.Warnings.Count(w => w.Contains("notices") && w.Contains("dropped")), Is.EqualTo(1), "one line for the whole overflow: " + string.Join("\n", log.Warnings));
        }

        [TestCase("http://127.0.0.1/x:y")]
        [TestCase("http://msg.example:8006/a:b/c")]
        [TestCase("http://msg.example:8006/?q=1")]
        [TestCase("http://msg.example:8006/#frag")]
        [TestCase("http://msg.example:8006/a?b")]
        public void AnAddressWhoseCallUrlIsNotAValidHttpOrHttpsOneIsRefused(string uri)
        {
            Assert.That(MessageServerRules.CheckUri(uri), Is.Not.Null);
        }

        [TestCase("http://127.0.0.1:8006")]
        [TestCase("http://msg.example:8006")]
        [TestCase("https://msg.example")]
        [TestCase("https://msg.example:8006/base")]
        [TestCase("http://[::1]:8006")]
        public void TheAddressesRealMessagingServersRegisterAreStillAccepted(string uri)
        {
            Assert.That(MessageServerRules.CheckUri(uri), Is.Null);
            Assert.That(System.Uri.TryCreate(MessageServerRules.CallUri(uri, "login_to_simulator"), UriKind.Absolute, out Uri call), Is.True);
            Assert.That(call.Scheme, Is.EqualTo(new Uri(uri).Scheme));
        }

        [Test]
        public void ARegisteredHttpsServerIsCalledOverHttpsAndByTheNameItRegistered()
        {
            Assert.That(MessageServerRules.CallUri("https://localhost:8006", "login_to_simulator"), Is.EqualTo("https://localhost:8006/xmlrpc/login_to_simulator"),
                "no downgrade to http, and no rewrite of the host to an address (a certificate is for the name)");
            Assert.That(MessageServerRules.CallUri("http://msg.example:8006/", "process_region_shutdown"), Is.EqualTo("http://msg.example:8006/xmlrpc/process_region_shutdown"));
            Assert.That(MessageServerRules.CallUri("https://msg.example/base/", "logout_of_simulator"), Is.EqualTo("https://msg.example/base/xmlrpc/logout_of_simulator"));
        }
    }
}
