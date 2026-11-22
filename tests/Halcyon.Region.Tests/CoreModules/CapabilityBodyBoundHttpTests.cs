using System;
using System.Collections;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;
using Halcyon.Framework.Servers;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The bound on a capability's request body, with the real listener (review of brief 61 stage b; <c>CapabilityBodyBoundGuardTests</c> holds that each handler sets one). The body here never ends: a handler
    /// that buffers it waits for the end and the client times out, and a handler that bounds it answers while the client is still sending.
    /// </summary>
    [TestFixture]
    public class CapabilityBodyBoundHttpTests
    {
        private Scene m_scene;
        private BaseHttpServer m_server;
        private uint m_port;
        private HttpClient m_http;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateScene(0, 1000, 1000);
            m_server = (BaseHttpServer)m_scene.CommsManager.HttpServer;
            m_port = m_server.Port;
            m_server.HostName = "127.0.0.1";
            MainServer.AddHttpServer(m_server);
            MainServer.Instance = m_server;
            m_http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        }

        [TearDown]
        public void TearDown()
        {
            m_http.Dispose();
            MainServer.RemoveHttpServer(m_port);
            SceneHelper.TearDownScene(m_scene);
        }

        /// <summary>
        /// Sends a request whose chunked body never ends and returns the status line's code the server answers with, or -1 when it is not answered within <paramref name="limit"/> (the server is still
        /// reading the body). A raw socket: an HTTP client reports the server's early close as a broken pipe instead of the answer.
        /// </summary>
        private async Task<int> SendEndless(string method, string path, TimeSpan limit)
        {
            using (System.Net.Sockets.TcpClient client = new System.Net.Sockets.TcpClient())
            using (CancellationTokenSource cts = new CancellationTokenSource(limit))
            {
                await client.ConnectAsync("127.0.0.1", (int)m_port);
                System.Net.Sockets.NetworkStream stream = client.GetStream();
                byte[] head = System.Text.Encoding.ASCII.GetBytes(method + " " + path + " HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Type: application/llsd+xml\r\nTransfer-Encoding: chunked\r\n\r\n");
                await stream.WriteAsync(head, 0, head.Length);

                Task writer = Task.Run(async () =>
                {
                    byte[] chunk = System.Text.Encoding.ASCII.GetBytes("1000\r\n" + new string('0', 4096) + "\r\n");
                    try
                    {
                        while (!cts.IsCancellationRequested)
                        {
                            await stream.WriteAsync(chunk, 0, chunk.Length);
                            await Task.Delay(1);
                        }
                    }
                    catch (Exception)
                    {
                        // the server answered and closed
                    }
                });

                byte[] buffer = new byte[256];
                int total = 0;
                try
                {
                    while (total < 12)
                    {
                        int n = await stream.ReadAsync(buffer, total, buffer.Length - total, cts.Token);
                        if (n == 0)
                            break;
                        total += n;
                    }
                }
                catch (OperationCanceledException)
                {
                    return -1;
                }
                catch (System.IO.IOException)
                {
                    return -2;
                }
                finally
                {
                    cts.Cancel();
                    await writer;
                }

                string line = System.Text.Encoding.ASCII.GetString(buffer, 0, total);   // "HTTP/1.1 413 ..."
                return line.Length >= 12 && int.TryParse(line.Substring(9, 3), out int code) ? code : -3;
            }
        }

        [Test]
        public async Task ARestHttpHandlerWithABoundAnswers413WithoutReadingAnEndlessBody()
        {
            m_server.AddStreamHandler(new RestHTTPHandler("GET", "/CAPS/bounded", request => new Hashtable { ["int_response_code"] = 200, ["str_response_string"] = "ok", ["content_type"] = "text/plain" })
                { MaxRequestBytes = RestStreamHandler.BodylessRequestBytes });

            Assert.That(await SendEndless("GET", "/CAPS/bounded", TimeSpan.FromSeconds(8)), Is.EqualTo(413));
        }

        [Test]
        public async Task ARestHttpHandlerWithABoundStillAnswersARequestWithNoBody()
        {
            m_server.AddStreamHandler(new RestHTTPHandler("GET", "/CAPS/bounded2", request => new Hashtable { ["int_response_code"] = 200, ["str_response_string"] = "ok", ["content_type"] = "text/plain" })
                { MaxRequestBytes = RestStreamHandler.BodylessRequestBytes });

            HttpResponseMessage response = await m_http.GetAsync("http://127.0.0.1:" + m_port + "/CAPS/bounded2");

            Assert.That((int)response.StatusCode, Is.EqualTo(200));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("ok"));
        }

        [Test]
        public async Task TheEventQueueDoesNotReadAnEndlessPollBody()
        {
            EventQueueGetModule module = new EventQueueGetModule();
            module.AddRegion(m_scene);
            module.RegionLoaded(m_scene);
            UUID agent = UUID.Random();
            Caps caps = new Caps(m_server, UUID.Random().ToString(), agent, "test region");
            module.OnRegisterCaps(agent, caps);
            string path = caps.CapsHandlers["EventQueueGet"].RequestHandler.Path;
            Assert.That(module.Enqueue(module.BuildEvent("Probe", new LibreMetaverse.StructuredData.OSDMap()), agent), Is.True);

            // The poll is answered at once (an event is waiting) and no more of the body is read than the 1 KiB bound.
            Assert.That(await SendEndless("POST", path, TimeSpan.FromSeconds(8)), Is.EqualTo(200));
        }

        private sealed class DeclaredRequest : OSHttpRequest
        {
            private readonly long m_declared;
            public DeclaredRequest(long declared) { m_declared = declared; }
            public override long ContentLength { get { return m_declared; } }
        }

        private sealed class StatusResponse : OSHttpResponse
        {
            private int m_status = 200;
            public override int StatusCode { get { return m_status; } set { m_status = value; } }
        }

        [Test]
        public void TheRegionConsoleCapabilityRefusesALineOver16KiBUnread()
        {
            ConsoleHandler handler = new ConsoleHandler("/CAPS/x/", "SimConsoleAsync", UUID.Random(), null, null);
            StatusResponse response = new StatusResponse();
            byte[] body = new byte[16 * 1024 + 1];

            byte[] answer = handler.Handle("/CAPS/x/", new MemoryStream(body), new DeclaredRequest(body.Length), response);

            Assert.That(response.StatusCode, Is.EqualTo(413));
            Assert.That(answer, Is.Empty);
        }
    }
}
