using System;
using System.Collections;
using System.Collections.Specialized;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Framework.Servers.HttpServer;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// Handoff brief 64 stage a, items 3 and 4, on the real HTTP server and a raw socket: a guarded handler answers 401 from the headers alone, before the body is read (the test sends headers that
    /// declare a huge body and never sends it: a server that tried to read it would hang until the test gives up), an over-bound body is 413 with nothing read, and a handler that throws never gives
    /// the caller a stack trace.
    /// </summary>
    [TestFixture]
    public class InterregionHttpGuardTests
    {
        private const string Key = "a-real-grid-key";

        private BaseHttpServer m_server;
        private int m_port;
        private int m_called;
        private string m_lastBody;

        [SetUp]
        public void StartServer()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            m_port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            m_called = 0;
            m_lastBody = null;
            m_server = new BaseHttpServer((uint)m_port, IPAddress.Loopback);
        }

        [TearDown]
        public void StopServer()
        {
            m_server.Stop();
        }

        private HttpHandlerGuard Guard(long max)
        {
            return new HttpHandlerGuard { Authorize = headers => Util.CheckHttpAuthorization(Key, headers), MaxRequestBytes = max };
        }

        private Hashtable Record(Hashtable request)
        {
            m_called++;
            m_lastBody = (string)request["body"];
            return new Hashtable { { "int_response_code", 200 }, { "str_response_string", "handled" }, { "content_type", "text/plain" } };
        }

        /// <summary>Sends the head of a request (and the body when there is one), then reads the answer for at most five seconds. -1 for no answer.</summary>
        private async Task<(int Status, string Body)> Raw(string head, string body, string extraHeader)
        {
            using (TcpClient client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, m_port);
                NetworkStream stream = client.GetStream();
                string request = head + "\r\nHost: 127.0.0.1\r\n" + extraHeader + "Connection: close\r\n\r\n" + (body ?? String.Empty);
                byte[] bytes = Encoding.UTF8.GetBytes(request);
                await stream.WriteAsync(bytes, 0, bytes.Length);

                using (System.Threading.CancellationTokenSource limit = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5)))
                {
                    MemoryStream answer = new MemoryStream();
                    byte[] buffer = new byte[4096];
                    try
                    {
                        while (true)
                        {
                            int n = await stream.ReadAsync(buffer, 0, buffer.Length, limit.Token);
                            if (n == 0)
                                break;
                            answer.Write(buffer, 0, n);
                            // Enough of the head to know the status; a 401 or 413 arrives complete at once.
                            string text = Encoding.UTF8.GetString(answer.ToArray());
                            int end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                            if (end >= 0 && Complete(text, end))
                                break;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        if (answer.Length == 0)
                            return (-1, null);
                    }

                    string all = Encoding.UTF8.GetString(answer.ToArray());
                    if (all.Length == 0)
                        return (-1, null);
                    int status = int.Parse(all.Substring(9, 3));
                    int bodyStart = all.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
                    return (status, all.Substring(bodyStart));
                }
            }
        }

        private static bool Complete(string text, int headEnd)
        {
            int at = text.IndexOf("Content-Length:", StringComparison.OrdinalIgnoreCase);
            if (at < 0)
                return false;
            int lineEnd = text.IndexOf("\r\n", at, StringComparison.Ordinal);
            int length = int.Parse(text.Substring(at + 15, lineEnd - at - 15).Trim());
            return text.Length - (headEnd + 4) >= length;
        }

        private static string AuthHeader()
        {
            return "Authorization: " + Util.GenerateHttpAuthorization(Key) + "\r\n";
        }

        // ---- the generic HTTP handlers (/agent/, /object/) ------------------------------------------------------------------------------

        [Test]
        public async Task AGuardedHandlerRefusesAMissingHeaderBeforeTheBodyIsReadAndNeverCallsTheHandler()
        {
            m_server.AddHTTPHandler("/guarded/", Record, Guard(1024));
            m_server.Start();

            // 100 MB declared, none sent: only an answer that does not wait for the body can come back.
            (int status, string body) = await Raw("POST /guarded/x HTTP/1.1", null, "Content-Type: text/html\r\nContent-Length: 104857600\r\n");

            Assert.That(status, Is.EqualTo(401));
            Assert.That(m_called, Is.EqualTo(0));
        }

        [Test]
        public async Task AGuardedHandlerRefusesAWrongKeyBeforeTheBodyIsRead()
        {
            m_server.AddHTTPHandler("/guarded/", Record, Guard(1024));
            m_server.Start();

            (int status, _) = await Raw("PUT /guarded/x HTTP/1.1", null,
                "Content-Type: text/html\r\nContent-Length: 104857600\r\nAuthorization: " + Util.GenerateHttpAuthorization("another-key") + "\r\n");

            Assert.That(status, Is.EqualTo(401));
            Assert.That(m_called, Is.EqualTo(0));
        }

        [Test]
        public async Task AnOverBoundBodyIsRefusedAs413WithoutBeingRead()
        {
            m_server.AddHTTPHandler("/guarded/", Record, Guard(1024));
            m_server.Start();

            (int status, _) = await Raw("POST /guarded/x HTTP/1.1", null, AuthHeader() + "Content-Type: text/html\r\nContent-Length: 1025\r\n");

            Assert.That(status, Is.EqualTo(413));
            Assert.That(m_called, Is.EqualTo(0));
        }

        [Test]
        public async Task ABodyWithinTheBoundAndTheRightKeyReachesTheHandler()
        {
            m_server.AddHTTPHandler("/guarded/", Record, Guard(1024));
            m_server.Start();

            (int status, string body) = await Raw("POST /guarded/x HTTP/1.1", "{\"a\":1}", AuthHeader() + "Content-Type: text/html\r\nContent-Length: 7\r\n");

            Assert.That(status, Is.EqualTo(200));
            Assert.That(body, Is.EqualTo("handled"));
            Assert.That(m_called, Is.EqualTo(1));
            Assert.That(m_lastBody, Is.EqualTo("{\"a\":1}"));
        }

        [Test]
        public async Task AnUnguardedHandlerIsUntouched()
        {
            m_server.AddHTTPHandler("/open/", Record);
            m_server.Start();

            (int status, _) = await Raw("POST /open/x HTTP/1.1", "hello", "Content-Type: text/html\r\nContent-Length: 5\r\n");

            Assert.That(status, Is.EqualTo(200));
            Assert.That(m_lastBody, Is.EqualTo("hello"));
        }

        // ---- the XML-RPC stream handler -------------------------------------------------------------------------------------------------

        private static string Call(string method)
        {
            return XmlRpcWire.Serialize(new XmlRpcRequest(method, new ArrayList { new Hashtable { { "first", "Test" } } }));
        }

        private XmlRpcResponse Count(XmlRpcRequest request, IPEndPoint remote)
        {
            m_called++;
            XmlRpcResponse response = new XmlRpcResponse();
            response.Value = new Hashtable { { "ok", "yes" } };
            return response;
        }

        private XmlRpcResponse Throw(XmlRpcRequest request, IPEndPoint remote)
        {
            throw new InvalidOperationException("secret-detail-from-the-handler");
        }

        [Test]
        public async Task AnXmlRpcHandlerWithAGuardRefusesAMissingHeaderBeforeTheBodyIsRead()
        {
            m_server.AddStreamHandler(new XmlRpcStreamHandler("POST", "/xmlrpc/guarded", Count)
            {
                Authorize = headers => Util.CheckHttpAuthorization(Key, headers),
                MaxRequestBytes = 4096,
            });
            m_server.Start();

            (int status, _) = await Raw("POST /xmlrpc/guarded HTTP/1.1", null, "Content-Type: text/xml\r\nContent-Length: 104857600\r\n");

            Assert.That(status, Is.EqualTo(401));
            Assert.That(m_called, Is.EqualTo(0));
        }

        [Test]
        public async Task AnXmlRpcHandlerWithABoundRefusesAnOverBoundBodyUnread()
        {
            m_server.AddStreamHandler(new XmlRpcStreamHandler("POST", "/xmlrpc/guarded", Count)
            {
                Authorize = headers => Util.CheckHttpAuthorization(Key, headers),
                MaxRequestBytes = 4096,
            });
            m_server.Start();

            (int status, _) = await Raw("POST /xmlrpc/guarded HTTP/1.1", null, AuthHeader() + "Content-Type: text/xml\r\nContent-Length: 4097\r\n");

            Assert.That(status, Is.EqualTo(413));
            Assert.That(m_called, Is.EqualTo(0));
        }

        [Test]
        public async Task AnXmlRpcHandlerWithTheRightKeyAndABodyWithinTheBoundIsCalled()
        {
            m_server.AddStreamHandler(new XmlRpcStreamHandler("POST", "/xmlrpc/guarded", Count)
            {
                Authorize = headers => Util.CheckHttpAuthorization(Key, headers),
                MaxRequestBytes = 4096,
            });
            m_server.Start();
            string body = Call("guarded");

            (int status, string answer) = await Raw("POST /xmlrpc/guarded HTTP/1.1", body, AuthHeader() + "Content-Type: text/xml\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n");

            Assert.That(status, Is.EqualTo(200));
            Assert.That(answer, Does.Contain("yes"));
            Assert.That(m_called, Is.EqualTo(1));
        }

        [Test]
        public async Task AnXmlRpcHandlerThatThrowsGivesTheCallerAFixedMessageAndNoStackTrace()
        {
            m_server.AddStreamHandler(new XmlRpcStreamHandler("POST", "/xmlrpc/boom", Throw));
            m_server.Start();
            string body = Call("boom");

            (int status, string answer) = await Raw("POST /xmlrpc/boom HTTP/1.1", body, "Content-Type: text/xml\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n");

            Assert.That(status, Is.EqualTo(200));
            AssertNoLeak(answer);
        }

        [Test]
        public async Task ABodyDispatchedXmlRpcMethodThatThrowsGivesTheCallerAFixedMessageAndNoStackTrace()
        {
            m_server.AddXmlRPCHandler("boom", Throw);
            m_server.Start();
            string body = Call("boom");

            (int status, string answer) = await Raw("POST / HTTP/1.1", body, "Content-Type: text/xml\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n");

            Assert.That(status, Is.EqualTo(200));
            AssertNoLeak(answer);
        }

        private static void AssertNoLeak(string answer)
        {
            Assert.That(answer, Does.Contain("faultCode"), "the caller still gets a fault");
            Assert.That(answer, Does.Not.Contain("secret-detail-from-the-handler"));
            Assert.That(answer, Does.Not.Contain(" at "), "no stack frame");
            Assert.That(answer, Does.Not.Contain("InvalidOperationException"));
            Assert.That(answer, Does.Not.Contain(".cs"));
            Assert.That(answer, Does.Not.Contain("Halcyon."));
        }

        [Test]
        public async Task TheBodyDispatchedXmlRpcEntryRefusesABodyOverItsBoundUnread()
        {
            m_server.AddXmlRPCHandler("counted", Count);
            m_server.MaxXmlRpcRequestBytes = 4096;
            m_server.Start();

            (int status, _) = await Raw("POST / HTTP/1.1", null, "Content-Type: text/xml\r\nContent-Length: 104857600\r\n");

            Assert.That(status, Is.EqualTo(413));
            Assert.That(m_called, Is.EqualTo(0));
        }

        [Test]
        public async Task TheBodyDispatchedXmlRpcEntryTakesABodyWithinItsBound()
        {
            m_server.AddXmlRPCHandler("counted", Count);
            m_server.MaxXmlRpcRequestBytes = 4096;
            m_server.Start();
            string body = Call("counted");

            (int status, string answer) = await Raw("POST / HTTP/1.1", body, "Content-Type: text/xml\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n");

            Assert.That(status, Is.EqualTo(200));
            Assert.That(answer, Does.Contain("yes"));
            Assert.That(m_called, Is.EqualTo(1));
        }

        // ---- LLSD content types (review of brief 64a: the route took any path and read the body unbounded, with no guard) -----------------

        private static LibreMetaverse.StructuredData.OSD LlsdHandler(string path, LibreMetaverse.StructuredData.OSD request, IPEndPoint remote)
        {
            return new LibreMetaverse.StructuredData.OSDMap { { "handled", LibreMetaverse.StructuredData.OSD.FromString("llsd-yes") } };
        }

        [TestCase("application/llsd+xml")]
        [TestCase("application/xml+llsd")]
        [TestCase("application/llsd+json")]
        public async Task AnLlsdContentTypeToAGuardedPathMeetsTheGuardFirst(string contentType)
        {
            m_server.AddHTTPHandler("/agent/", Record, Guard(1024));
            m_server.Start();

            // 40 MB declared, none sent: only an answer that does not wait for the body can come back.
            (int status, _) = await Raw("POST /agent/x HTTP/1.1", null, "Content-Type: " + contentType + "\r\nContent-Length: 41943040\r\n");

            Assert.That(status, Is.EqualTo(401));
            Assert.That(m_called, Is.EqualTo(0));
        }

        [TestCase("application/llsd+xml")]
        [TestCase("application/xml+llsd")]
        [TestCase("application/llsd+json")]
        public async Task AnLlsdContentTypeToAPathWithNoHandlerIsRefusedWithoutReadingTheBody(string contentType)
        {
            m_server.Start();

            (int status, _) = await Raw("POST /zzz HTTP/1.1", null, "Content-Type: " + contentType + "\r\nContent-Length: 41943040\r\n");

            Assert.That(status, Is.EqualTo(404).Or.EqualTo(413));
        }

        [Test]
        public async Task AnLlsdHandlersBodyIsBoundedAndAnOverBoundBodyIs413Unread()
        {
            m_server.AddLLSDHandler("/MAP/llsd", LlsdHandler);
            m_server.MaxLlsdRequestBytes = 4096;
            m_server.Start();

            (int status, _) = await Raw("POST /MAP/llsd HTTP/1.1", null, "Content-Type: application/llsd+xml\r\nContent-Length: 41943040\r\n");

            Assert.That(status, Is.EqualTo(413));
        }

        [Test]
        public async Task AnLlsdHandlerStillAnswersABodyWithinItsBound()
        {
            m_server.AddLLSDHandler("/MAP/llsd", LlsdHandler);
            m_server.MaxLlsdRequestBytes = 4096;
            m_server.Start();
            string body = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><llsd><map><key>a</key><integer>1</integer></map></llsd>";

            (int status, string answer) = await Raw("POST /MAP/llsd HTTP/1.1", body, "Content-Type: application/llsd+xml\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n");

            Assert.That(status, Is.EqualTo(200));
            Assert.That(answer, Does.Contain("llsd-yes"));
        }

        [Test]
        public void TheBodyReadersHaveBoundsByDefault()
        {
            // A server nobody configured (the grid, user and messaging servers) still never reads a body without a bound.
            Assert.That(m_server.MaxXmlRpcRequestBytes, Is.EqualTo(1024 * 1024));
            Assert.That(m_server.MaxLlsdRequestBytes, Is.EqualTo(1024 * 1024));
        }

        [Test]
        public async Task AnUnconfiguredServerRefusesAnOversizeXmlRpcBodyUnread()
        {
            m_server.AddXmlRPCHandler("counted", Count);
            m_server.Start();

            (int status, _) = await Raw("POST / HTTP/1.1", null, "Content-Type: text/xml\r\nContent-Length: 104857600\r\n");

            Assert.That(status, Is.EqualTo(413));
            Assert.That(m_called, Is.EqualTo(0));
        }

        [Test]
        public async Task AnXmlRpcStreamHandlerNobodyBoundedStillRefusesAnOversizeBodyUnread()
        {
            // The grid, user and messaging servers register their methods at /xmlrpc/<method> with no bound of their own.
            m_server.AddStreamHandler(new XmlRpcStreamHandler("POST", "/xmlrpc/unbounded", Count));
            m_server.Start();

            (int status, _) = await Raw("POST /xmlrpc/unbounded HTTP/1.1", null, "Content-Type: text/xml\r\nContent-Length: 104857600\r\n");

            Assert.That(status, Is.EqualTo(413));
            Assert.That(m_called, Is.EqualTo(0));
        }

        // ---- the debug-level body dump (review of brief 64a: it read and logged the body before the guard looked at the key) -------------

        private const string BodyMarker = "BODY-MARKER-expect-user-grid-key-0123";

        private static string BodyWithMarker(string method)
        {
            return XmlRpcWire.Serialize(new XmlRpcRequest(method, new ArrayList { new Hashtable { { "first", BodyMarker } } }));
        }

        [TestCase(3)]
        [TestCase(5)]
        [TestCase(6)]
        public async Task TheDebugBodyDumpNeverLogsTheBodyOfAGuardedXmlRpcHandler(int level)
        {
            m_server.DebugLevel = level;
            m_server.AddStreamHandler(new XmlRpcStreamHandler("POST", "/xmlrpc/guarded", Count)
            {
                Authorize = headers => Util.CheckHttpAuthorization(Key, headers),
                MaxRequestBytes = 4096,
            });
            m_server.Start();
            string body = BodyWithMarker("guarded");

            using (Health.LogCapture log = new Health.LogCapture(log4net.Core.Level.All))
            {
                (int status, _) = await Raw("POST /xmlrpc/guarded HTTP/1.1", body, AuthHeader() + "Content-Type: text/xml\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n");

                Assert.That(status, Is.EqualTo(200), "the handler is still called");
                Assert.That(m_called, Is.EqualTo(1));
                foreach (log4net.Core.LoggingEvent e in log.Events)
                    Assert.That(e.RenderedMessage, Does.Not.Contain(BodyMarker));
            }
        }

        [TestCase(5)]
        [TestCase(6)]
        public async Task TheDebugBodyDumpNeverLogsTheBodyOfAGuardedHttpHandler(int level)
        {
            m_server.DebugLevel = level;
            m_server.AddHTTPHandler("/guarded/", Record, Guard(4096));
            m_server.Start();
            string body = "{\"expect\":\"" + BodyMarker + "\"}";

            using (Health.LogCapture log = new Health.LogCapture(log4net.Core.Level.All))
            {
                (int status, _) = await Raw("POST /guarded/x HTTP/1.1", body, AuthHeader() + "Content-Type: application/json\r\nContent-Length: " + body.Length + "\r\n");

                Assert.That(status, Is.EqualTo(200));
                Assert.That(m_lastBody, Is.EqualTo(body));
                foreach (log4net.Core.LoggingEvent e in log.Events)
                    Assert.That(e.RenderedMessage, Does.Not.Contain(BodyMarker));
            }
        }

        [Test]
        public async Task AnUnguardedRequestAtDebugLevelFiveIsStillAnswered()
        {
            m_server.DebugLevel = 5;
            m_server.AddStreamHandler(new XmlRpcStreamHandler("POST", "/xmlrpc/open", Count));
            m_server.Start();
            string body = Call("open");

            (int status, _) = await Raw("POST /xmlrpc/open HTTP/1.1", body, "Content-Type: text/xml\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n");

            Assert.That(status, Is.EqualTo(200));
            Assert.That(m_called, Is.EqualTo(1));
        }

        [Test]
        public void TheBodyDumpTextOmitsAGuardedBodyAndKeepsAnUnguardedOne()
        {
            byte[] bytes = Encoding.UTF8.GetBytes("<x>" + BodyMarker + "</x>");

            string guarded = BaseHttpServer.BodyDumpText(new MemoryStream(bytes), bytes.Length, true, 6);
            string unguarded = BaseHttpServer.BodyDumpText(new MemoryStream(bytes), bytes.Length, false, 6);

            Assert.That(guarded, Does.Not.Contain(BodyMarker));
            Assert.That(guarded, Does.Contain("guarded handler"));
            Assert.That(unguarded, Does.Contain(BodyMarker), "the same body, unguarded, is dumped: the guard flag is what decides");
        }

        [Test]
        public void TheBodyDumpTextNeverReadsAnOversizeOrUnknownLengthBody()
        {
            MemoryStream big = new MemoryStream(new byte[1024 * 1024]);

            Assert.That(BaseHttpServer.BodyDumpText(big, big.Length, false, 6), Does.Contain("not logged"));
            Assert.That(big.Position, Is.EqualTo(0), "nothing was read");
            Assert.That(BaseHttpServer.BodyDumpText(new MemoryStream(new byte[10]), -1, false, 6), Does.Contain("not logged"));
        }

        // ---- XML-RPC requests with a DOCTYPE ---------------------------------------------------------------------------------------------

        // The brief's "whether XmlRpcWire.DeserializeRequest disables DTDs is unchecked": it does (XmlRpcCore's reader prohibits a DOCTYPE, so an entity bomb is an XmlException and a 404, never expanded).
        // Nothing needed fixing; this pins it, so a later library update that parsed one would fail here.
        [Test]
        public void AnXmlRpcRequestThatDeclaresADoctypeIsRefusedAsInvalidXml()
        {
            string body = "<?xml version=\"1.0\"?><!DOCTYPE lolz [<!ENTITY lol \"lol\"><!ENTITY lol2 \"&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;\">]>"
                + "<methodCall><methodName>&lol2;</methodName><params/></methodCall>";

            Assert.Throws<System.Xml.XmlException>(() => XmlRpcWire.DeserializeRequest(body));
        }
    }
}
