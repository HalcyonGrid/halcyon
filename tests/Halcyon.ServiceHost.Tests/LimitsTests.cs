using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// The limits an operator can set (docs/service-host.md, "Limits"): header size, the time to send the headers, the time a request may
    /// take, how long an idle connection is kept, how many connections are open at once. Each has a default that is safe for an internal
    /// service behind a token, is read strictly, is bounded, and does what it says in a real listener.
    /// </summary>
    [TestFixture]
    public class LimitsTests
    {
        private static TestSettings Read(params (string Key, string Value)[] values)
        {
            ConfigSource source = new ConfigSource();
            IConfig config = source.AddConfig(TestSettings.SectionName);
            foreach ((string key, string value) in values)
                config.Set(key, value);
            TestSettings settings = new TestSettings();
            settings.ReadFrom(source);
            return settings;
        }

        // The settings

        [Test]
        public void TheDefaultsAreSafeForAnInternalServiceBehindAToken()
        {
            TestSettings settings = new TestSettings();

            Assert.That(settings.MaxRequestHeaderBytes, Is.EqualTo(32768), "Kestrel's own");
            Assert.That(settings.RequestHeaderTimeout, Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(settings.RequestTimeout, Is.EqualTo(TimeSpan.FromSeconds(60)));
            Assert.That(settings.KeepAliveTimeout, Is.EqualTo(TimeSpan.FromSeconds(120)));
            Assert.That(settings.MaxConcurrentConnections, Is.EqualTo(1000), "a cap, not Kestrel's none");
            Assert.That(settings.Problems(), Is.Empty);
        }

        [Test]
        public void EveryLimitIsReadFromItsKey()
        {
            TestSettings settings = Read(("max_request_header_bytes", "8192"), ("request_header_timeout_seconds", "5"), ("request_timeout_seconds", "15"),
                ("keep_alive_timeout_seconds", "40"), ("max_concurrent_connections", "50"));

            Assert.That(settings.Problems(), Is.Empty);
            Assert.That(settings.MaxRequestHeaderBytes, Is.EqualTo(8192));
            Assert.That(settings.RequestHeaderTimeout, Is.EqualTo(TimeSpan.FromSeconds(5)));
            Assert.That(settings.RequestTimeout, Is.EqualTo(TimeSpan.FromSeconds(15)));
            Assert.That(settings.KeepAliveTimeout, Is.EqualTo(TimeSpan.FromSeconds(40)));
            Assert.That(settings.MaxConcurrentConnections, Is.EqualTo(50));
        }

        [TestCase("max_request_header_bytes", "512")]
        [TestCase("max_request_header_bytes", "2000000")]
        [TestCase("request_header_timeout_seconds", "0")]
        [TestCase("request_header_timeout_seconds", "4000")]
        [TestCase("request_timeout_seconds", "-1")]
        [TestCase("request_timeout_seconds", "4000")]
        [TestCase("keep_alive_timeout_seconds", "0")]
        [TestCase("keep_alive_timeout_seconds", "4000")]
        [TestCase("max_concurrent_connections", "-1")]
        [TestCase("max_concurrent_connections", "1000000")]
        public void ALimitOutsideItsBoundsIsAProblemNamingTheKey(string key, string value)
        {
            string problem = Read((key, value)).Problems().Single();

            Assert.That(problem, Does.Contain("[TestService] " + key).And.Contain("from"));
        }

        [TestCase("max_request_header_bytes")]
        [TestCase("request_header_timeout_seconds")]
        [TestCase("request_timeout_seconds")]
        [TestCase("keep_alive_timeout_seconds")]
        [TestCase("max_concurrent_connections")]
        public void ALimitThatIsNotANumberIsAProblem(string key)
        {
            Assert.That(Read((key, "lots")).Problems().Single(), Does.Contain(key).And.Contain("whole number"));
        }

        // The drain and the stop

        [TestCase("shutdown_drain_seconds", "300", true)]
        [TestCase("shutdown_drain_seconds", "301", false)]
        [TestCase("shutdown_drain_seconds", "3000000", false)]
        [TestCase("shutdown_drain_seconds", "-1", false)]
        [TestCase("shutdown_timeout_seconds", "1", true)]
        [TestCase("shutdown_timeout_seconds", "120", true)]
        [TestCase("shutdown_timeout_seconds", "0", false)]
        [TestCase("shutdown_timeout_seconds", "121", false)]
        [TestCase("hosted_service_stop_timeout_seconds", "1", true)]
        [TestCase("hosted_service_stop_timeout_seconds", "120", true)]
        [TestCase("hosted_service_stop_timeout_seconds", "0", false)]
        [TestCase("hosted_service_stop_timeout_seconds", "121", false)]
        public void TheDrainAndTheStopTimeoutAreBounded(string key, string value, bool allowed)
        {
            string[] problems = Read((key, value)).Problems().ToArray();

            if (allowed)
                Assert.That(problems, Is.Empty);
            else
                Assert.That(problems.Single(), Does.Contain("[TestService] " + key).And.Contain("from"));
        }

        [Test]
        public void TheStopTimeoutDefaultsToTenSecondsAndTheDrainToNone()
        {
            TestSettings settings = new TestSettings();

            Assert.That(settings.ShutdownTimeout, Is.EqualTo(TimeSpan.FromSeconds(10)));
            Assert.That(settings.HostedServiceStopTimeout, Is.EqualTo(TimeSpan.FromSeconds(10)), "the hosted services have a budget of their own, separate from Kestrel's");
            Assert.That(settings.ShutdownDrain, Is.EqualTo(TimeSpan.Zero));
        }

        [Test]
        public void ARequestTimeoutOfZeroSwitchesItOffAndAConnectionCapOfZeroIsNoCap()
        {
            TestSettings settings = Read(("request_timeout_seconds", "0"), ("max_concurrent_connections", "0"));

            Assert.That(settings.Problems(), Is.Empty);
            Assert.That(settings.RequestTimeout, Is.EqualTo(TimeSpan.Zero));
            Assert.That(settings.MaxConcurrentConnections, Is.EqualTo(0));
        }

        // The listener

        [Test]
        public async Task AHeaderOverTheLimitIsRefusedByTheListenerAndASmallOneIsNot()
        {
            using (ServiceApp app = TestService.Start(adjust: settings => settings.MaxRequestHeaderBytes = 2048))
            using (HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false }))
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestSettings.GoodToken);

                using (HttpResponseMessage small = await client.GetAsync(TestService.BaseUrl(app) + "/test/ok"))
                    Assert.That((int)small.StatusCode, Is.EqualTo(200));

                using (HttpRequestMessage big = new HttpRequestMessage(HttpMethod.Get, TestService.BaseUrl(app) + "/test/ok"))
                {
                    big.Headers.TryAddWithoutValidation("X-Padding", new string('a', 4096));
                    using (HttpResponseMessage refused = await client.SendAsync(big))
                        Assert.That((int)refused.StatusCode, Is.EqualTo(431));
                }
            }
        }

        [Test]
        public async Task AConnectionThatDoesNotFinishItsHeadersInTimeIsClosed()
        {
            using (ServiceApp app = TestService.Start(adjust: settings => settings.RequestHeaderTimeout = TimeSpan.FromSeconds(1)))
            using (TcpClient tcp = await Connect(app))
            {
                NetworkStream stream = tcp.GetStream();
                await stream.WriteAsync(Encoding.ASCII.GetBytes("GET /health/live HTTP/1.1\r\nHost: x\r\n"));

                Stopwatch watch = Stopwatch.StartNew();
                Assert.That(await IsClosedWithin(stream, TimeSpan.FromSeconds(10)), Is.True, "a half-sent request is dropped, not held for Kestrel's default thirty seconds");
                Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(8)));
            }
        }

        [Test]
        public async Task AnIdleConnectionIsClosedAfterTheKeepAliveTimeout()
        {
            using (ServiceApp app = TestService.Start(adjust: settings => settings.KeepAliveTimeout = TimeSpan.FromSeconds(1)))
            using (TcpClient tcp = await Connect(app))
            {
                NetworkStream stream = tcp.GetStream();
                await stream.WriteAsync(Encoding.ASCII.GetBytes("GET /health/live HTTP/1.1\r\nHost: x\r\n\r\n"));
                byte[] answer = new byte[4096];
                Assert.That(await stream.ReadAsync(answer), Is.GreaterThan(0), "the request is answered");

                Assert.That(await IsClosedWithin(stream, TimeSpan.FromSeconds(10)), Is.True, "and the idle connection is then closed");
            }
        }

        [Test]
        public async Task ARequestThatTakesLongerThanTheRequestTimeoutIsCancelledAndAnswered504()
        {
            using (ServiceApp app = TestService.Start(adjust: settings => settings.RequestTimeout = TimeSpan.FromSeconds(1)))
            using (HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(30) })
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestSettings.GoodToken);

                Stopwatch watch = Stopwatch.StartNew();
                using (HttpResponseMessage response = await client.GetAsync(TestService.BaseUrl(app) + "/test/slow"))
                    Assert.That((int)response.StatusCode, Is.EqualTo(504));
                Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(15)));

                using (HttpResponseMessage fast = await client.GetAsync(TestService.BaseUrl(app) + "/test/ok"))
                    Assert.That((int)fast.StatusCode, Is.EqualTo(200), "a quick request is not affected");
            }
        }

        [TestCase("/test/long", 200, "a route that opts out with DisableRequestTimeout() is not cut at the default")]
        [TestCase("/test/own-timeout", 200, "a route with WithRequestTimeout(...) has its own clock")]
        [TestCase("/test/slow", 504, "a route that does neither has the default")]
        public async Task ARouteCanOptOutOfTheRequestTimeoutOrSetItsOwn(string route, int expected, string why)
        {
            using (ServiceApp app = TestService.Start(adjust: settings => settings.RequestTimeout = TimeSpan.FromSeconds(1)))
            using (HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(30) })
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestSettings.GoodToken);

                using (HttpResponseMessage response = await client.GetAsync(TestService.BaseUrl(app) + route))
                    Assert.That((int)response.StatusCode, Is.EqualTo(expected), why);
            }
        }

        [Test]
        public async Task OnlyTheConfiguredNumberOfConnectionsAreServedAtOnce()
        {
            using (ServiceApp app = TestService.Start(adjust: settings => settings.MaxConcurrentConnections = 2))
            {
                // Two keep-alive connections held open by callers that have shown the token: they are the ones the cap is for.
                using (TcpClient first = await Connect(app))
                using (TcpClient second = await Connect(app))
                {
                    await AssertAnswers(first, Bound, authenticated: true);
                    await AssertAnswers(second, Bound, authenticated: true);

                    // The server closes the connection that is over the limit the moment it accepts it, and on a busy machine that can be before the client's connect has returned: the connect itself is then reset. That is
                    // the refusal, seen earlier than a read would see it, and it is as good an answer as a close.
                    using (TcpClient third = await TryConnect(app))
                    {
                        if (third != null)
                        {
                            // Over the limit, with nothing to evict, the connection is closed at once, without an answer.
                            NetworkStream stream = third.GetStream();
                            try
                            {
                                await stream.WriteAsync(Encoding.ASCII.GetBytes("GET /health/live HTTP/1.1\r\nHost: x\r\n\r\n"));
                            }
                            catch (IOException)
                            {
                            }

                            Assert.That(await IsClosedWithin(stream, Bound), Is.True, "a third connection is refused while two are open");
                        }
                    }

                    first.Dispose();
                    // The server notices the close, and the next connection is served: one that comes before it has noticed is the one that is closed, and the next try is the answer. The wait is for that, up to a bound, not a
                    // count of tries (a server that is slow to notice, on a machine that is busy, is not a server that serves too many). No assertion inside the retry: NUnit records a failed Assert.That even when the exception is caught.
                    bool served = false;
                    Stopwatch waited = Stopwatch.StartNew();
                    while (!served && waited.Elapsed < Bound)
                    {
                        using (TcpClient fourth = await TryConnect(app))
                            served = fourth != null && (await Answer(fourth, TimeSpan.FromSeconds(3), alreadySent: false)).StartsWith("HTTP/1.1 200");
                        if (!served)
                            await Task.Delay(100);
                    }

                    Assert.That(served, Is.True, "a slot is free again once a connection has closed");
                }
            }
        }

        [Test]
        public async Task TheHealthProbesAndTheAuthenticatedStillGetThroughWhenIdleSocketsHaveFilledTheCap()
        {
            const int cap = 20;
            using (ServiceApp app = TestService.Start(adjust: settings => settings.MaxConcurrentConnections = cap))
            {
                List<TcpClient> idle = new List<TcpClient>();
                try
                {
                    // Anyone on the network can do this: connect and say nothing. The cap is full of them. The server takes connections in on tasks of its own, so each is waited for before the next is made: "the oldest" is the
                    // oldest the server took in, which is the first of these only when it took them in the order they were made.
                    ConnectionLimiter limiter = app.Services.GetRequiredService<ConnectionLimiter>();
                    for (int i = 0; i < cap; i++)
                    {
                        idle.Add(await Connect(app));
                        int taken = i + 1;
                        await WaitUntil(() => limiter.Open >= taken, "the server to take in connection " + taken);
                    }

                    string url = TestService.BaseUrl(app);
                    using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
                    {
                        Assert.That((int)(await client.GetAsync(url + "/health/live")).StatusCode, Is.EqualTo(200), "liveness answers with the cap full of idle sockets");
                        Assert.That((int)(await client.GetAsync(url + "/health/ready")).StatusCode, Is.EqualTo(200));
                    }

                    // The executable's own probe (the container's HEALTHCHECK) is a plain GET from a new connection as well.
                    Assert.That(Halcyon.Framework.Health.HealthCheckCommand.Probe(url + "/health/ready", TimeSpan.FromSeconds(5)), Is.True, "--health-check passes too");

                    // A caller with the token, on a new connection, is served: the idle ones make room.
                    using (TcpClient caller = await Connect(app))
                        await AssertAnswers(caller, TimeSpan.FromSeconds(10), authenticated: true);

                    // Room was made by closing idle sockets, oldest first, not by refusing anyone who has something to say.
                    int closed = 0;
                    foreach (TcpClient socket in idle)
                    {
                        if (await IsClosed(socket, TimeSpan.FromMilliseconds(300)))
                            closed++;
                    }
                    Assert.That(closed, Is.GreaterThanOrEqualTo(1), "an idle socket was closed to make room, not the newcomer refused");
                    Assert.That(await IsClosed(idle[0], TimeSpan.FromSeconds(2)), Is.True, "the oldest went first");
                }
                finally
                {
                    foreach (TcpClient socket in idle)
                        socket.Dispose();
                }
            }
        }

        [Test]
        public async Task AFloodOfIdleSocketsNeverEvictsAConnectionThatHasShownTheToken()
        {
            using (ServiceApp app = TestService.Start(adjust: settings => settings.MaxConcurrentConnections = 5))
            {
                List<TcpClient> clients = new List<TcpClient>();
                try
                {
                    TcpClient regionA = await Connect(app);
                    TcpClient regionB = await Connect(app);
                    clients.Add(regionA);
                    clients.Add(regionB);
                    await AssertAnswers(regionA, TimeSpan.FromSeconds(10), authenticated: true);
                    await AssertAnswers(regionB, TimeSpan.FromSeconds(10), authenticated: true);

                    for (int i = 0; i < 40; i++)
                        clients.Add(await Connect(app));

                    // The two regions' keep-alive connections are still served: the flood took only the places idle sockets held.
                    await AssertAnswers(regionA, TimeSpan.FromSeconds(10), authenticated: true);
                    await AssertAnswers(regionB, TimeSpan.FromSeconds(10), authenticated: true);
                }
                finally
                {
                    foreach (TcpClient client in clients)
                        client.Dispose();
                }
            }
        }

        /// <summary>How long a test waits for the server to do what it is bound to do (answer, close a connection). A bound, not a delay: every wait on it ends the moment the thing has happened.</summary>
        private static readonly TimeSpan Bound = TimeSpan.FromSeconds(60);

        private static async Task WaitUntil(Func<bool> condition, string what)
        {
            Stopwatch waited = Stopwatch.StartNew();
            while (!condition())
            {
                if (waited.Elapsed > Bound)
                    throw new TimeoutException("waited for " + what);
                await Task.Delay(2);
            }
        }

        /// <summary>A connection, or null when the server reset it while it was being made (it closes one that is over the cap as soon as it has accepted it).</summary>
        private static async Task<TcpClient> TryConnect(ServiceApp app)
        {
            try
            {
                return await Connect(app);
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset)
            {
                return null;
            }
        }

        private static async Task<TcpClient> Connect(ServiceApp app)
        {
            Uri uri = new Uri(TestService.BaseUrl(app));
            TcpClient tcp = new TcpClient();
            await tcp.ConnectAsync(uri.Host, uri.Port);
            return tcp;
        }

        private static async Task AssertAnswers(TcpClient tcp, TimeSpan timeout, bool alreadySent = false, bool authenticated = false)
        {
            Assert.That(await Answer(tcp, timeout, alreadySent, authenticated), Does.StartWith("HTTP/1.1 200"));
        }

        /// <summary>
        /// What the server answers to a request on this connection: the start of the reply, or an empty string when it closed it. A health
        /// request, or one for a route of the service with the token when <paramref name="authenticated"/>.
        /// </summary>
        private static async Task<string> Answer(TcpClient tcp, TimeSpan timeout, bool alreadySent, bool authenticated = false)
        {
            NetworkStream stream = tcp.GetStream();
            try
            {
                if (!alreadySent)
                {
                    string request = authenticated
                        ? "GET /test/ok HTTP/1.1\r\nHost: x\r\nAuthorization: Bearer " + TestSettings.GoodToken + "\r\n\r\n"
                        : "GET /health/live HTTP/1.1\r\nHost: x\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
                }
                using (CancellationTokenSource wait = new CancellationTokenSource(timeout))
                {
                    // The whole reply, so that the next request on a kept-alive connection does not find the end of this one: the headers
                    // and then the body (Content-Length), or up to the last chunk.
                    byte[] buffer = new byte[4096];
                    StringBuilder text = new StringBuilder();
                    while (true)
                    {
                        int read = await stream.ReadAsync(buffer, wait.Token);
                        if (read == 0)
                            return text.ToString();
                        text.Append(Encoding.ASCII.GetString(buffer, 0, read));

                        string so_far = text.ToString();
                        int headersEnd = so_far.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        if (headersEnd < 0)
                            continue;
                        System.Text.RegularExpressions.Match length = System.Text.RegularExpressions.Regex.Match(so_far.Substring(0, headersEnd), "Content-Length: (\\d+)",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        if (length.Success ? so_far.Length - headersEnd - 4 >= int.Parse(length.Groups[1].Value) : so_far.EndsWith("0\r\n\r\n", StringComparison.Ordinal))
                            return so_far;
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is OperationCanceledException || e is SocketException)
            {
                return String.Empty;
            }
        }

        /// <summary>True when the server has closed this connection (it says so, or the client already noticed) within the time.</summary>
        private static async Task<bool> IsClosed(TcpClient tcp, TimeSpan timeout)
        {
            try
            {
                return await IsClosedWithin(tcp.GetStream(), timeout);
            }
            catch (InvalidOperationException)
            {
                // The socket is no longer connected: the server closed it.
                return true;
            }
        }

        /// <summary>True when the server closes the connection (a read returns 0, or the connection is reset) within the time.</summary>
        private static async Task<bool> IsClosedWithin(NetworkStream stream, TimeSpan timeout)
        {
            using (CancellationTokenSource wait = new CancellationTokenSource(timeout))
            {
                byte[] buffer = new byte[4096];
                try
                {
                    // A 408 may arrive first; the close follows it.
                    while (true)
                    {
                        int read = await stream.ReadAsync(buffer, wait.Token);
                        if (read == 0)
                            return true;
                    }
                }
                catch (IOException)
                {
                    return true;
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }
        }
    }
}
