using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using NUnit.Framework;
using Halcyon.Framework.Servers.HttpServer;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// An answer that has no body (to HEAD, or a 204 or 304) is sent without one even when its handler returned text: HttpListener on Windows throws on the write and,
    /// before this was handled, the client waited for its own timeout (a cancelled object crossing is answered 204 "No Content" by a region).
    /// </summary>
    [TestFixture]
    public class BodylessAnswerTests
    {
        private BaseHttpServer m_server;
        private HttpClient m_client;
        private string m_base;

        private sealed class Answer : IStreamedRequestHandler
        {
            private readonly string m_method;
            private readonly string m_path;
            private readonly int m_status;

            public Answer(string method, string path, int status)
            {
                m_method = method;
                m_path = path;
                m_status = status;
            }

            public string Name { get { return "Answer"; } }
            public string Description { get { return "Answer " + m_path; } }
            public string ContentType { get { return "text/plain"; } }
            public string HttpMethod { get { return m_method; } }
            public string Path { get { return m_path; } }

            public byte[] Handle(string path, System.IO.Stream request, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                httpResponse.StatusCode = m_status;
                return System.Text.Encoding.ASCII.GetBytes("No Content");
            }
        }

        [SetUp]
        public void StartServer()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            uint port = (uint)((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            m_server = new BaseHttpServer(port, IPAddress.Loopback);
            m_server.AddStreamHandler(new Answer("GET", "/no-content", 204));
            m_server.AddStreamHandler(new Answer("GET", "/not-modified", 304));
            m_server.AddStreamHandler(new Answer("GET", "/ok", 200));
            m_server.AddStreamHandler(new Answer("HEAD", "/ok", 200));
            m_server.Start();

            m_base = "http://127.0.0.1:" + port;
            m_client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        }

        [TearDown]
        public void StopServer()
        {
            m_client.Dispose();
            m_server.Stop();
        }

        [TestCase("/no-content", 204)]
        [TestCase("/not-modified", 304)]
        public void ANoContentOrNotModifiedAnswerIsSentAtOnceWithNoBody(string path, int status)
        {
            using (HttpResponseMessage response = m_client.GetAsync(m_base + path).GetAwaiter().GetResult())
            {
                Assert.That((int)response.StatusCode, Is.EqualTo(status));
                Assert.That(response.Content.ReadAsStringAsync().Result, Is.Empty);
            }
        }

        [Test]
        public void AHeadAnswerHasTheLengthOfTheBodyAGetGetsAndNoBody()
        {
            using (HttpResponseMessage get = m_client.GetAsync(m_base + "/ok").GetAwaiter().GetResult())
            using (HttpRequestMessage headRequest = new HttpRequestMessage(HttpMethod.Head, m_base + "/ok"))
            using (HttpResponseMessage head = m_client.SendAsync(headRequest).GetAwaiter().GetResult())
            {
                Assert.That(get.Content.ReadAsStringAsync().Result, Is.EqualTo("No Content"));
                Assert.That(head.Content.Headers.ContentLength, Is.EqualTo(10));
                Assert.That(head.Content.ReadAsStringAsync().Result, Is.Empty);
            }
        }
    }
}
