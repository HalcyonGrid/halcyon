using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Framework.Servers;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Scripting.LSLHttp;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// <c>llRequestSecureURL</c> (ADR 0030 point 6, handoff brief 31): it always answered <c>URL_REQUEST_DENIED</c> in practice, because its server was the HTTPS listener that cannot
    /// work on Linux. It now works when <c>[Network] public_url</c> is <c>https</c>: the URL is on the public address, the handler is on the region's one listener under
    /// <c>/lslhttps/</c>. Without an <c>https</c> public address it answers denied, as before; <c>llRequestURL</c> is unchanged.
    /// </summary>
    [TestFixture]
    public class UrlModuleSecureUrlTests
    {
        private Scene m_scene;
        private BaseHttpServer m_server;
        private uint m_port;
        private UrlModule m_module;
        private RecordingEngine m_engine;
        private SceneObjectPart m_host;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateScene(0, 1000, 1000);
            m_server = (BaseHttpServer)m_scene.CommsManager.HttpServer;
            m_port = m_server.Port; // the scene's server took a free port
            m_server.HostName = "127.0.0.1";
            MainServer.AddHttpServer(m_server);
            MainServer.Instance = m_server;

            m_engine = new RecordingEngine();
            m_host = new SceneObjectPart();
        }

        [TearDown]
        public void TearDown()
        {
            MainServer.RemoveHttpServer(m_port);
            SceneHelper.TearDownScene(m_scene);
        }

        private void StartModule(string publicUrl)
        {
            m_server.PublicUrl = publicUrl;
            m_module = new UrlModule();
            m_module.Initialize(TomlConfigSource.Parse("[Network]\nhttp_listener_port = " + m_port + "\n", "test"));
            m_module.AddRegion(m_scene);
        }

        private string[] LastEvent()
        {
            Assert.That(m_engine.Events, Is.Not.Empty, "the script was told");
            object[] args = m_engine.Events.Last();
            return args.Select(a => a.ToString()).ToArray();
        }

        [Test]
        public void ARequestForASecureUrlIsGrantedOnThePublicAddressWhenThatIsHttps()
        {
            StartModule("https://sim.example:9443");

            UUID code = m_module.RequestSecureURL(m_engine, m_host, UUID.Random());

            string[] granted = LastEvent();
            Assert.That(granted[0], Is.EqualTo(code.ToString()));
            Assert.That(granted[1], Is.EqualTo("URL_REQUEST_GRANTED"));
            Assert.That(granted[2], Is.EqualTo("https://sim.example:9443/lslhttps/" + code + "/"));
        }

        [Test]
        public void TheSecureUrlIsServedByTheRegionsOneListenerUnderLslHttps()
        {
            StartModule("https://sim.example:9443");

            UUID code = m_module.RequestSecureURL(m_engine, m_host, UUID.Random());

            List<string> keys = m_server.GetStreamHandlerKeys();
            foreach (string method in new[] { "POST", "GET", "PUT", "DELETE" })
                Assert.That(keys, Does.Contain(method + ":/lslhttps/" + code + "/"), method);
            Assert.That(keys.Any(k => k.Contains("/lslhttp/" + code)), Is.False, "and not under the insecure path");
        }

        [Test]
        public void ARequestThroughTheProxyReachesTheScriptAndItsAnswerComesBack()
        {
            // The proxy terminates TLS and forwards the plain request to the region's listener on its own port (the scene's server is already listening): the path alone
            // selects the URL.
            StartModule("https://sim.example:9443");
            UUID itemId = UUID.Random();
            UUID code = m_module.RequestSecureURL(m_engine, m_host, itemId);
            string url = LastEvent()[2];
            Assert.That(url, Does.StartWith("https://sim.example:9443/"));

            using (HttpClient client = new HttpClient())
            {
                Task<HttpResponseMessage> call = client.GetAsync("http://127.0.0.1:" + m_port + "/lslhttps/" + code + "/path?x=1");

                DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                while (m_engine.Events.Count < 2 && DateTime.UtcNow < deadline)
                    System.Threading.Thread.Sleep(20);
                Assert.That(m_engine.Events.Count, Is.EqualTo(2), "the script got an http_request event");

                string[] request = LastEvent();
                Assert.That(request[1], Is.EqualTo("GET"));
                m_module.HttpResponse(UUID.Parse(request[0]), 200, "from the script");

                HttpResponseMessage response = call.GetAwaiter().GetResult();
                Assert.That((int)response.StatusCode, Is.EqualTo(200));
                Assert.That(response.Content.ReadAsStringAsync().GetAwaiter().GetResult(), Is.EqualTo("from the script"));
            }
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("http://sim.example:9000")]
        public void WithoutAnHttpsPublicAddressASecureUrlIsDeniedAsBefore(string publicUrl)
        {
            StartModule(publicUrl);

            UUID code = m_module.RequestSecureURL(m_engine, m_host, UUID.Random());

            string[] denied = LastEvent();
            Assert.That(denied[0], Is.EqualTo(code.ToString()));
            Assert.That(denied[1], Is.EqualTo("URL_REQUEST_DENIED"));
            Assert.That(denied[2], Is.Empty);
            Assert.That(m_server.GetStreamHandlerKeys().Any(k => k.Contains("/lslhttps/")), Is.False, "nothing is registered for a denied request");
        }

        [TestCase(null, "http://127.0.0.1:{port}/lslhttp/")]
        [TestCase("https://sim.example:9443", "http://127.0.0.1:{port}/lslhttp/")]
        public void AnOrdinaryUrlIsUnchangedByThePublicAddress(string publicUrl, string expectedStart)
        {
            StartModule(publicUrl);

            UUID code = m_module.RequestURL(m_engine, m_host, UUID.Random());

            string[] granted = LastEvent();
            Assert.That(granted[1], Is.EqualTo("URL_REQUEST_GRANTED"));
            Assert.That(granted[2], Is.EqualTo(expectedStart.Replace("{port}", m_port.ToString()) + code + "/"),
                "llRequestURL is the region's own http address, as scripts and the web services they talk to expect");
        }

        /// <summary>
        /// A prefix in <c>public_url</c> (ADR 0030 decision 2): the URL a script is given carries it in front of <c>/lslhttps/</c>, the proxy strips it, so the listener serves the path
        /// without it and <c>/lslhttps/</c> is told from the key path whatever the prefix is called.
        /// </summary>
        [TestCase("https://sim.example/east", "https://sim.example/east/lslhttps/")]
        [TestCase("https://sim.example:9443/east/west", "https://sim.example:9443/east/west/lslhttps/")]
        [TestCase("https://sim.example/lslhttps", "https://sim.example/lslhttps/lslhttps/")]
        [TestCase("https://sim.example/lslhttp", "https://sim.example/lslhttp/lslhttps/")]
        public void UnderAPrefixTheSecureUrlCarriesItAndTheStrippedRequestReachesTheScript(string publicUrl, string expectedStart)
        {
            StartModule(publicUrl);
            UUID code = m_module.RequestSecureURL(m_engine, m_host, UUID.Random());

            string granted = LastEvent()[2];
            Assert.That(granted, Is.EqualTo(expectedStart + code + "/"));

            // The proxy forwards without the prefix: /lslhttps/<key>/
            Assert.That(m_server.GetStreamHandlerKeys(), Does.Contain("GET:/lslhttps/" + code + "/"));
            using (HttpClient client = new HttpClient())
            {
                Task<HttpResponseMessage> call = client.GetAsync("http://127.0.0.1:" + m_port + "/lslhttps/" + code + "/tail");

                DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                while (m_engine.Events.Count < 2 && DateTime.UtcNow < deadline)
                    System.Threading.Thread.Sleep(20);
                Assert.That(m_engine.Events.Count, Is.EqualTo(2), "the script got the request");
                m_module.HttpResponse(UUID.Parse(LastEvent()[0]), 200, "ok");
                Assert.That((int)call.GetAwaiter().GetResult().StatusCode, Is.EqualTo(200));
            }

            m_module.ReleaseURL(granted);
            Assert.That(m_server.GetStreamHandlerKeys().Any(k => k.Contains(code.ToString())), Is.False);
        }

        [Test]
        public void UnderAPrefixAnOrdinaryUrlIsStillTheListenersOwnAndAPrefixedPathNeverReachesTheScript()
        {
            StartModule("https://sim.example/east");

            UUID plain = m_module.RequestURL(m_engine, m_host, UUID.Random());
            Assert.That(LastEvent()[2], Is.EqualTo("http://127.0.0.1:" + m_port + "/lslhttp/" + plain + "/"));

            UUID secure = m_module.RequestSecureURL(m_engine, m_host, UUID.Random());
            using (HttpClient client = new HttpClient())
            using (HttpResponseMessage response = client.GetAsync("http://127.0.0.1:" + m_port + "/east/lslhttps/" + secure + "/").GetAwaiter().GetResult())
                Assert.That((int)response.StatusCode, Is.EqualTo(404), "the prefix is the proxy's: a request that still has it is not a request for the script's URL");
        }

        [Test]
        public void ReleasingASecureUrlRemovesEveryHandlerItAdded()
        {
            StartModule("https://sim.example:9443");
            UUID code = m_module.RequestSecureURL(m_engine, m_host, UUID.Random());
            string url = LastEvent()[2];

            m_module.ReleaseURL(url);

            Assert.That(m_server.GetStreamHandlerKeys().Any(k => k.Contains("/lslhttps/" + code)), Is.False);
        }

        [Test]
        public void ReleasingAnOrdinaryUrlRemovesEveryHandlerItAdded()
        {
            StartModule(null);
            UUID code = m_module.RequestURL(m_engine, m_host, UUID.Random());
            string url = LastEvent()[2];

            m_module.ReleaseURL(url);

            Assert.That(m_server.GetStreamHandlerKeys().Any(k => k.Contains("/lslhttp/" + code)), Is.False);
        }

        /// <summary>A path after the key that contains the word "lslhttps" (or "lslhttp") must not change which URL a request belongs to.</summary>
        [TestCase(false, "/lslhttps/x")]
        [TestCase(false, "/a/lslhttps/b?q=lslhttps")]
        [TestCase(true, "/lslhttp/x")]
        [TestCase(true, "/lslhttps/x")]
        public void APathThatNamesTheOtherSchemeStillReachesTheScript(bool secure, string tail)
        {
            StartModule("https://sim.example:9443");
            UUID code = secure ? m_module.RequestSecureURL(m_engine, m_host, UUID.Random()) : m_module.RequestURL(m_engine, m_host, UUID.Random());
            string prefix = secure ? "/lslhttps/" : "/lslhttp/";

            using (HttpClient client = new HttpClient())
            {
                Task<HttpResponseMessage> call = client.GetAsync("http://127.0.0.1:" + m_port + prefix + code + tail);

                DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                while (m_engine.Events.Count < 2 && DateTime.UtcNow < deadline)
                    System.Threading.Thread.Sleep(20);
                Assert.That(m_engine.Events.Count, Is.EqualTo(2), "the script got the request");

                string[] request = LastEvent();
                m_module.HttpResponse(UUID.Parse(request[0]), 200, "ok");
                Assert.That((int)call.GetAwaiter().GetResult().StatusCode, Is.EqualTo(200));
            }
        }

        /// <summary>
        /// A script's HTTP-in handler is given every request header, and the grid's session cookie (<c>halcyon_session</c>, ADR 0051 decision 10, owner's question 4) must not be one of them: a script behind a prim
        /// that a signed-in browser is sent to would read the cookie with <c>llGetHTTPHeader</c>. Every other cookie is kept as it was sent.
        /// </summary>
        private string CookieAScriptSees(string cookieHeader, bool secure = false)
        {
            StartModule("https://sim.example:9443");
            UUID code = secure ? m_module.RequestSecureURL(m_engine, m_host, UUID.Random()) : m_module.RequestURL(m_engine, m_host, UUID.Random());
            string prefix = secure ? "/lslhttps/" : "/lslhttp/";
            using (HttpClient client = new HttpClient())
            {
                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + m_port + prefix + code + "/x");
                if (cookieHeader != null)
                    request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
                Task<HttpResponseMessage> call = client.SendAsync(request);

                DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                while (m_engine.Events.Count < 2 && DateTime.UtcNow < deadline)
                    System.Threading.Thread.Sleep(20);
                Assert.That(m_engine.Events.Count, Is.EqualTo(2), "the script got the request");

                UUID requestId = UUID.Parse(LastEvent()[0]);
                string seen = m_module.GetHttpHeader(requestId, "cookie");
                m_module.HttpResponse(requestId, 200, "ok");
                Assert.That((int)call.GetAwaiter().GetResult().StatusCode, Is.EqualTo(200));
                return seen;
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TheSessionCookieIsDroppedFromTheCookieHeaderAScriptIsGivenAndEveryOtherCookieIsKept(bool secure)
        {
            string seen = CookieAScriptSees("theme=dark; halcyon_session=" + new string('Q', 43) + "; lang=en", secure);

            Assert.That(seen, Is.EqualTo("theme=dark; lang=en"));
        }

        [TestCase("halcyon_session=AAAA; a=1; b=2", "a=1; b=2")]
        [TestCase("a=1; halcyon_session=AAAA; b=2", "a=1; b=2")]
        [TestCase("a=1; b=2; halcyon_session=AAAA", "a=1; b=2")]
        [TestCase("a=1;halcyon_session=AAAA;b=2", "a=1; b=2")]
        [TestCase("a=1; b=2", "a=1; b=2")]
        [TestCase("a=halcyon_session=AAAA; b=2", "a=halcyon_session=AAAA; b=2")]
        [TestCase("my_halcyon_session=AAAA; halcyon_session_2=BBBB", "my_halcyon_session=AAAA; halcyon_session_2=BBBB")]
        [TestCase("Halcyon_Session=AAAA; a=1", "Halcyon_Session=AAAA; a=1")]
        [TestCase("halcyon_session=AAAA; halcyon_session=BBBB; a=1", "a=1")]
        [TestCase("a=1; __Host-halcyon_session=AAAA; b=2", "a=1; b=2")]
        [TestCase("__Host-halcyon_session=AAAA; halcyon_session=BBBB; a=1", "a=1")]
        [TestCase("a=1; __host-halcyon_session=AAAA", "a=1; __host-halcyon_session=AAAA")]
        [TestCase("a=1; x__Host-halcyon_session=AAAA", "a=1; x__Host-halcyon_session=AAAA")]
        public void OnlyTheCookieNamedHalcyonSessionIsDroppedWhateverTheOthersLookLike(string sent, string expected)
        {
            Assert.That(CookieAScriptSees(sent), Is.EqualTo(expected));
        }

        [Test]
        public void ARequestWhoseOnlyCookieIsTheSessionLeavesAScriptNoCookieHeaderAtAll()
        {
            string seen = CookieAScriptSees("halcyon_session=" + new string('Q', 43));

            Assert.That(seen, Is.Empty, "llGetHTTPHeader answers an empty string for a header that is not there, as for a request with no cookie");
        }

        [Test]
        public void ARequestWithNoCookieIsAsItWasAndTheOtherHeadersAreUntouched()
        {
            Assert.That(CookieAScriptSees(null), Is.Empty);
        }

        [Test]
        public void ASecureUrlIsReleasedAsASecureUrlWhateverItsTextHolds()
        {
            StartModule("https://sim.example:9443");
            UUID secure = m_module.RequestSecureURL(m_engine, m_host, UUID.Random());
            string url = LastEvent()[2];

            m_module.ReleaseURL(url);

            Assert.That(m_server.GetStreamHandlerKeys().Any(k => k.Contains(secure.ToString())), Is.False);
        }

        [Test]
        public void ARequestForAKeyTheModuleDoesNotHoldIsAnsweredOnceWithA404AndLogsNothing()
        {
            StartModule(null);
            UUID unknown = UUID.Random();
            // A handler left over for a key the module has dropped (the window between a script's reset and the handler's removal).
            m_server.AddStreamHandler(new AsyncRequestHandler("GET", "/lslhttp/" + unknown + "/", m_module.AsyncHttpRequest, "HTTP-IN-GET", "test"));

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
            using (HttpClient client = new HttpClient())
            {
                HttpResponseMessage response = client.GetAsync("http://127.0.0.1:" + m_port + "/lslhttp/" + unknown + "/").GetAwaiter().GetResult();

                Assert.That((int)response.StatusCode, Is.EqualTo(404));
                System.Threading.Thread.Sleep(300);
                Assert.That(log.Messages.Where(m => m.Contains("http-in request failed")), Is.Empty,
                    "the 404 is the answer: nothing goes on to dereference the missing URL and send a 500 as well");
            }
        }

        [Test]
        public void TheRemovedHttpsListenerSettingsAreNotReadAnyMore()
        {
            // A configuration that still says http_listener_ssl = true gets no second listener and no secure URL from it (the obsolete-setting warning says so).
            m_server.PublicUrl = null;
            m_module = new UrlModule();
            m_module.Initialize(TomlConfigSource.Parse("[Network]\nhttp_listener_ssl = true\nhttp_listener_sslport = " + (m_port + 1) + "\n", "test"));
            m_module.AddRegion(m_scene);

            m_module.RequestSecureURL(m_engine, m_host, UUID.Random());

            Assert.That(LastEvent()[1], Is.EqualTo("URL_REQUEST_DENIED"));
        }

        /// <summary>The script engine: records the events a script is sent.</summary>
        private sealed class RecordingEngine : IScriptModule
        {
            public readonly List<object[]> Events = new List<object[]>();

            public string ScriptEngineName { get { return "recording"; } }
            public string Name { get { return "RecordingEngine"; } }
            public Type ReplaceableInterface { get { return null; } }

            public bool PostForwardedScriptEvent(UUID itemID, byte[] serializedEvent) { return true; }

            public bool PostScriptEvent(UUID itemID, string name, object[] args)
            {
                Assert.That(name, Is.EqualTo("http_request"));
                lock (Events)
                    Events.Add(args);
                return true;
            }

            public string GetAssemblyName(UUID itemID) { throw new NotImplementedException(); }
            public string GetXMLState(UUID itemID, StopScriptReason stopScriptReason) { throw new NotImplementedException(); }
            public ScriptRuntimeInformation GetScriptInformation(UUID itemId) { throw new NotImplementedException(); }
            public IDictionary<UUID, bool> GetScriptsRunning(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
            public IDictionary<UUID, bool> GetScriptsEnabled(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
            public bool PostObjectEvent(uint localId, string name, object[] args) { throw new NotImplementedException(); }
            public void DisableScriptTraces() { }
            public byte[] GetBinaryStateSnapshot(UUID uUID, StopScriptReason stopScriptReason) { throw new NotImplementedException(); }
            public Dictionary<UUID, byte[]> GetBytecodeForAssets(IEnumerable<UUID> assetIds) { throw new NotImplementedException(); }
            public void ResumeAfterDerezStop(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
            public void Initialize(IConfigSource source) { }
            public void AddRegion(Scene scene) { }
            public void RegionLoaded(Scene scene) { }
            public void RemoveRegion(Scene scene) { }
            public void PostInitialize() { }
            public void Close() { }
        }
    }
}
