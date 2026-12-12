using System;
using System.Collections;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using NUnit.Framework;
using Halcyon.Framework.Servers.HttpServer;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The runtime's managed <c>HttpListener</c> (Unix) starts accepting inside the constructor of its endpoint listener, before the set it keeps
    /// accepted connections in exists, so a connection already waiting when the port opens makes <c>Start</c> throw an ArgumentNullException from
    /// <c>Monitor.Enter(null)</c>. Seen once in a full integration run, where a readiness poll was already connecting (brief 123 item L2). The server
    /// starts the listener again, a bounded number of times, and a start that never works still throws.
    /// </summary>
    [TestFixture]
    public class BaseHttpServerStartRaceTests
    {
        private sealed class Racing : BaseHttpServer
        {
            private readonly Func<int, Exception> m_failure;

            public Racing(uint port, Func<int, Exception> failure) : base(port, IPAddress.Loopback)
            {
                m_failure = failure;
            }

            public int Attempts;

            protected override void StartListener(HttpListener listener)
            {
                int attempt = Interlocked.Increment(ref Attempts);
                Exception failure = m_failure?.Invoke(attempt);
                if (failure != null)
                {
                    // What the runtime leaves behind: the listener is closed by its own Start and the socket it bound is not released.
                    throw failure;
                }
                base.StartListener(listener);
            }
        }

        private static uint FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            uint port = (uint)((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static string Get(uint port, string path)
        {
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
                return client.GetStringAsync("http://127.0.0.1:" + port + path).GetAwaiter().GetResult();
        }

        private static void AddPing(BaseHttpServer server)
        {
            server.AddHTTPHandler("/ping", request => new Hashtable { { "int_response_code", 200 }, { "str_response_string", "pong" }, { "content_type", "text/plain" } });
        }

        [Test]
        public void ARaceInTheRuntimesStartIsRetriedAndTheServerServes()
        {
            uint port = FreePort();
            Racing server = new Racing(port, attempt => attempt <= 2 ? new ArgumentNullException("obj") : null);
            AddPing(server);

            server.Start();
            try
            {
                Assert.That(server.Attempts, Is.EqualTo(3), "two failed starts, then the one that worked");
                Assert.That(Get(port, "/ping"), Is.EqualTo("pong"));
            }
            finally
            {
                server.Stop();
            }
        }

        [Test]
        public void AStartThatNeverWorksIsTriedAFixedNumberOfTimesAndThenThrown()
        {
            Racing server = new Racing(FreePort(), attempt => new ArgumentNullException("obj"));

            Assert.Throws<ArgumentNullException>(() => server.Start());

            Assert.That(server.Attempts, Is.EqualTo(5));
        }

        [Test]
        public void AnotherFailureIsNotRetried()
        {
            Racing server = new Racing(FreePort(), attempt => new InvalidOperationException("no"));

            Assert.Throws<InvalidOperationException>(() => server.Start());

            Assert.That(server.Attempts, Is.EqualTo(1));
        }

        [Test]
        public void APortThatIsInUseIsNotRetried()
        {
            using (TcpListener holder = new TcpListener(IPAddress.Loopback, 0))
            {
                holder.Start();
                Racing server = new Racing((uint)((IPEndPoint)holder.LocalEndpoint).Port, null);

                Assert.Throws<HttpListenerException>(() => server.Start());

                Assert.That(server.Attempts, Is.EqualTo(1), "a port held by something else is the operator's to fix, at once");
            }
        }

        [Test]
        public void ARefusalAfterTheRaceIsRetriedBecauseTheEarlierAttemptStillHoldsThePort()
        {
            Racing server = new Racing(FreePort(), attempt =>
                attempt == 1 ? new ArgumentNullException("obj") :
                attempt == 2 ? new HttpListenerException(98, "Address already in use") : null);

            server.Start();
            try
            {
                Assert.That(server.Attempts, Is.EqualTo(3));
            }
            finally
            {
                server.Stop();
            }
        }

        /// <summary>
        /// The real thing: a client connects in a tight loop while the server starts, over and over, until the runtime's race has fired once (it fires
        /// about one start in a thousand on a quiet machine) or the bound is reached. No start may throw. Before the retry, the run ended with the
        /// exception of the report.
        /// </summary>
        [Test]
        public void ARealConnectionWaitingWhenThePortOpensDoesNotStopTheServerStarting()
        {
            Stopwatch clock = Stopwatch.StartNew();
            int raced = 0;
            int started = 0;
            for (int i = 0; i < 3000 && raced == 0 && clock.Elapsed < TimeSpan.FromSeconds(40); i++)
            {
                uint port = FreePort();
                using CancellationTokenSource stop = new CancellationTokenSource();
                Thread client = new Thread(() =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        try
                        {
                            using Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                            socket.Connect(new IPEndPoint(IPAddress.Loopback, (int)port));
                            Thread.Sleep(1);
                        }
                        catch (SocketException)
                        {
                        }
                    }
                }) { IsBackground = true };
                client.Start();
                Thread.Sleep(i % 3);

                Racing server = new Racing(port, null);
                try
                {
                    server.Start();
                    started++;
                    if (server.Attempts > 1)
                        raced++;
                }
                finally
                {
                    stop.Cancel();
                    client.Join();
                    server.Stop();
                }
            }

            TestContext.Out.WriteLine("starts " + started + ", races survived " + raced + ", " + clock.Elapsed);
            Assert.That(started, Is.GreaterThan(0));
        }
    }
}
