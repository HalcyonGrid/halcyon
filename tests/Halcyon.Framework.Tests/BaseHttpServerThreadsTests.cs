using System;
using System.Collections;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using NUnit.Framework;
using Halcyon.Framework.Servers.HttpServer;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// A server's worker threads belong to the time it listens. The pool used to be made with the server and never shut down, so every server a
    /// test built and stopped left two "HttpServer" threads running: about 4,400 of them and 14 GB by the end of the region tests, which killed the CI runner (brief 120 row B).
    /// </summary>
    [TestFixture]
    public class BaseHttpServerThreadsTests
    {
        private sealed class Probe : BaseHttpServer
        {
            public Probe(uint port) : base(port, IPAddress.Loopback) { }

            public WorkPool Pool { get { return m_Threads; } }
        }

        private static uint FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            uint port = (uint)((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static bool WaitFor(Func<bool> condition)
        {
            for (int i = 0; i < 100 && !condition(); i++)
                Thread.Sleep(50);
            return condition();
        }

        [Test]
        public void ABuiltServerThatWasNotStartedHoldsNoThreads()
        {
            Probe server = new Probe(FreePort());
            Assert.That(server.Pool, Is.Null);
        }

        [Test]
        public void StoppingTheServerEndsItsWorkerThreads()
        {
            Probe server = new Probe(FreePort());
            server.Start();
            WorkPool pool = server.Pool;
            Assert.That(pool, Is.Not.Null);
            Assert.That(pool.ThreadCount, Is.GreaterThan(0), "a started server keeps its first workers");

            server.Stop();

            Assert.That(server.Pool, Is.Null);
            Assert.That(WaitFor(() => pool.ThreadCount == 0), Is.True, "threads left after Stop: " + pool.ThreadCount);
        }

        [Test]
        public void AServerStartedAgainAfterAStopServesAndStopsCleanly()
        {
            uint port = FreePort();
            Probe server = new Probe(port);
            server.AddHTTPHandler("/ping", request => new Hashtable { { "int_response_code", 200 }, { "str_response_string", "pong" }, { "content_type", "text/plain" } });
            server.Start();
            server.Stop();

            server.Start();
            try
            {
                using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
                {
                    HttpResponseMessage response = client.GetAsync("http://127.0.0.1:" + port + "/ping").GetAwaiter().GetResult();
                    Assert.That((int)response.StatusCode, Is.EqualTo(200));
                }
            }
            finally
            {
                WorkPool pool = server.Pool;
                server.Stop();
                Assert.That(WaitFor(() => pool.ThreadCount == 0), Is.True);
            }
        }
    }
}
