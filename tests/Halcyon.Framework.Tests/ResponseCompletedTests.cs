using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using Halcyon.Framework.Servers.HttpServer;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// A handler can learn whether its answer was written (<c>OSHttpResponse.Completed</c>, handoff brief 20 session B item 4): the offline messages capability deletes the messages it
    /// claimed only when the answer that carried them went out, and gives them back when it did not.
    /// </summary>
    [TestFixture]
    public class ResponseCompletedTests
    {
        private BaseHttpServer m_server;
        private string m_base;
        private readonly ManualResetEventSlim m_called = new ManualResetEventSlim();
        private int m_calls;
        private bool m_ok;

        private static uint FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            uint port = (uint)((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        [SetUp]
        public void StartServer()
        {
            uint port = FreePort();
            m_server = new BaseHttpServer(port, IPAddress.Loopback);
            m_base = "http://127.0.0.1:" + port;
            m_calls = 0;
            m_called.Reset();
        }

        [TearDown]
        public void StopServer()
        {
            m_server.Stop();
        }

        private string Answer(string text, OSHttpResponse response)
        {
            response.Completed = ok =>
            {
                m_ok = ok;
                Interlocked.Increment(ref m_calls);
                m_called.Set();
            };
            return text;
        }

        [Test]
        public void TheHookIsToldTheAnswerWentOutOnceItDid()
        {
            m_server.AddStreamHandler(new RestStreamHandler("GET", "/small/", (body, path, param, request, response) => Answer("<ok/>", response)));
            m_server.Start();

            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            using (HttpResponseMessage response = client.GetAsync(m_base + "/small/").GetAwaiter().GetResult())
                Assert.That(response.Content.ReadAsStringAsync().GetAwaiter().GetResult(), Is.EqualTo("<ok/>"));

            Assert.That(m_called.Wait(TimeSpan.FromSeconds(10)), Is.True, "the hook was called");
            Assert.That(m_ok, Is.True);
            Thread.Sleep(300);
            Assert.That(m_calls, Is.EqualTo(1), "once");
        }

        [Test]
        public void TheHookIsToldTheAnswerDidNotGoOutWhenTheClientWentAwayFirst()
        {
            string big = new string('x', 64 * 1024 * 1024);
            m_server.AddStreamHandler(new RestStreamHandler("GET", "/big/", (body, path, param, request, response) => Answer(big, response)));
            m_server.Start();

            // Read the headers, then drop the connection without reading the 64 MiB body.
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
            {
                HttpResponseMessage response = client.GetAsync(m_base + "/big/", HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
                response.Dispose();
            }

            Assert.That(m_called.Wait(TimeSpan.FromSeconds(30)), Is.True, "the hook was called");
            Assert.That(m_ok, Is.False, "the client was gone before the answer was written");
        }

        [Test]
        public void AHandlerThatSetsNoHookIsAnsweredAsBefore()
        {
            m_server.AddStreamHandler(new RestStreamHandler("GET", "/plain/", (body, path, param, request, response) => "<plain/>"));
            m_server.Start();

            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
                Assert.That(client.GetStringAsync(m_base + "/plain/").GetAwaiter().GetResult(), Is.EqualTo("<plain/>"));
        }
    }
}
