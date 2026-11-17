using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// The connection limiter's rule when some routes need no token (docs/service-host.md, "Limits" and "Routes that need no token").
    /// <para>
    /// <b>The rule.</b> A connection is <i>proven</i> only by a request that carries the service's token to a route that checks it, or by a self-authenticated route that has compared
    /// its own credential and said so (<c>HttpContext.MarkConnectionAuthenticated</c>). A request to a public route proves nothing, whoever sends it and however often; neither does a
    /// request to a health path, nor one that is refused. When the connections open would pass the cap, the <b>oldest unproven</b> connection is closed to make room, the
    /// newcomer's own when it is the only one. So: (1) anonymous traffic to a public route is made of unproven connections and can only close other unproven connections, never
    /// a proven one; (2) a health probe is a new connection and is the newest unproven one, so it is served, as it is when the cap is full of idle sockets; (3) a public
    /// page's reader can be closed to make room under a flood, and reconnects. What the rule does not do is protect a public route from being crowded out by other anonymous
    /// traffic: that is the route's own rate limit, or the proxy's.
    /// </para>
    /// </summary>
    [TestFixture]
    public class ExemptConnectionLimiterTests
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

        private static string WithToken(string path)
        {
            return "GET " + path + " HTTP/1.1\r\nHost: x\r\nAuthorization: Bearer " + TestSettings.GoodToken + "\r\n\r\n";
        }

        private static string Anonymous(string path)
        {
            return "GET " + path + " HTTP/1.1\r\nHost: x\r\n\r\n";
        }

        private static string Hook(string secret)
        {
            return "POST /hook/" + secret + "/save/ HTTP/1.1\r\nHost: x\r\nContent-Length: 2\r\n\r\n{}";
        }

        [Test]
        public async Task AnonymousClientsHammeringAPublicRouteCannotStarveTokenHoldersOrTheHealthProbes()
        {
            const int cap = 8;
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptions, settings => settings.MaxConcurrentConnections = cap))
            {
                List<TcpClient> clients = new List<TcpClient>();
                try
                {
                    // Two callers that have shown the token, on keep-alive connections.
                    TcpClient regionA = await Connect(app);
                    TcpClient regionB = await Connect(app);
                    clients.Add(regionA);
                    clients.Add(regionB);
                    Assert.That(await Ask(regionA, WithToken("/test/ok")), Does.StartWith("HTTP/1.1 200"));
                    Assert.That(await Ask(regionB, WithToken("/test/ok")), Does.StartWith("HTTP/1.1 200"));

                    // Four times the cap of anonymous readers, each fetching a public page again and again on its own connection: the page is served, the connection is not a caller's.
                    List<TcpClient> anonymous = new List<TcpClient>();
                    for (int i = 0; i < cap * 4; i++)
                    {
                        TcpClient reader = await Connect(app);
                        anonymous.Add(reader);
                        clients.Add(reader);
                        await Ask(reader, Anonymous("/pages/about"));
                    }
                    for (int round = 0; round < 3; round++)
                    {
                        foreach (TcpClient reader in anonymous)
                            await Ask(reader, Anonymous("/pages/about"));
                    }

                    // The callers that showed the token are still served on the connections they had: the flood only ever closed anonymous ones.
                    Assert.That(await Ask(regionA, WithToken("/test/ok")), Does.StartWith("HTTP/1.1 200"), "a token holder's connection was not closed to make room");
                    Assert.That(await Ask(regionB, WithToken("/test/ok")), Does.StartWith("HTTP/1.1 200"));

                    // And the health probes, new connections as the supervisor's are, get through while the flood goes on.
                    for (int probe = 0; probe < 5; probe++)
                    {
                        using (TcpClient fresh = await Connect(app))
                            Assert.That(await Ask(fresh, Anonymous("/health/live")), Does.StartWith("HTTP/1.1 200"), "liveness answers with the cap full of anonymous readers");
                        foreach (TcpClient reader in anonymous.GetRange(0, 4))
                            await Ask(reader, Anonymous("/pages/about"));
                    }
                    using (TcpClient fresh = await Connect(app))
                        Assert.That(await Ask(fresh, WithToken("/test/ok")), Does.StartWith("HTTP/1.1 200"), "a new caller with the token is served too");
                    Assert.That(OpenSim.Framework.Health.HealthCheckCommand.Probe(TestService.BaseUrl(app) + "/health/ready", TimeSpan.FromSeconds(5)), Is.True, "--health-check passes");
                }
                finally
                {
                    foreach (TcpClient client in clients)
                        client.Dispose();
                }
            }
        }

        [Test]
        public async Task AConnectionThatOnlyEverFetchedPublicPagesIsTheOneClosedToMakeRoomNotOneThatShowedTheToken()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptions, settings => settings.MaxConcurrentConnections = 3))
            {
                using (TcpClient reader = await Connect(app))
                using (TcpClient regionA = await Connect(app))
                using (TcpClient regionB = await Connect(app))
                {
                    // The reader is the oldest and has been served a public page more than once; it has proved nothing.
                    Assert.That(await Ask(reader, Anonymous("/pages/about")), Does.StartWith("HTTP/1.1 200"));
                    Assert.That(await Ask(reader, Anonymous("/terms")), Does.StartWith("HTTP/1.1 200"));
                    Assert.That(await Ask(regionA, WithToken("/test/ok")), Does.StartWith("HTTP/1.1 200"));
                    Assert.That(await Ask(regionB, WithToken("/test/ok")), Does.StartWith("HTTP/1.1 200"));

                    using (TcpClient newcomer = await Connect(app))
                    {
                        Assert.That(await Ask(newcomer, Anonymous("/health/live")), Does.StartWith("HTTP/1.1 200"), "the newcomer is served");
                        Assert.That(await IsClosed(reader), Is.True, "the reader of public pages was closed to make room");
                        Assert.That(await Ask(regionA, WithToken("/test/ok")), Does.StartWith("HTTP/1.1 200"));
                        Assert.That(await Ask(regionB, WithToken("/test/ok")), Does.StartWith("HTTP/1.1 200"));
                    }
                }
            }
        }

        [Test]
        public async Task AHealthRequestOrARefusedRequestOrAWrongSecretProvesNothing()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptions, settings => settings.MaxConcurrentConnections = 3))
            {
                using (TcpClient probe = await Connect(app))
                using (TcpClient refused = await Connect(app))
                using (TcpClient guesser = await Connect(app))
                {
                    Assert.That(await Ask(probe, Anonymous("/health/live")), Does.StartWith("HTTP/1.1 200"));
                    Assert.That(await Ask(refused, "GET /test/ok HTTP/1.1\r\nHost: x\r\nAuthorization: Bearer wrong-token-0123456789-abcdefgh\r\n\r\n"), Does.StartWith("HTTP/1.1 401"));
                    Assert.That(await Ask(guesser, Hook("a-wrong-secret")), Does.StartWith("HTTP/1.1 401"));

                    // Three newcomers in turn, all kept open: each closes the oldest of the three that were never proven, in order.
                    using (TcpClient first = await Connect(app))
                    {
                        Assert.That(await Ask(first, Anonymous("/health/live")), Does.StartWith("HTTP/1.1 200"));
                        Assert.That(await IsClosed(probe), Is.True, "a health request proves nothing");

                        using (TcpClient second = await Connect(app))
                        {
                            Assert.That(await Ask(second, Anonymous("/health/live")), Does.StartWith("HTTP/1.1 200"));
                            Assert.That(await IsClosed(refused), Is.True, "a refused request proves nothing");

                            using (TcpClient third = await Connect(app))
                            {
                                Assert.That(await Ask(third, Anonymous("/health/live")), Does.StartWith("HTTP/1.1 200"));
                                Assert.That(await IsClosed(guesser), Is.True, "a wrong secret proves nothing");
                            }
                        }
                    }
                }
            }
        }

        [Test]
        public async Task ASelfAuthenticatedRouteThatHasCheckedItsSecretMakesItsConnectionACallersAndOnlyThen()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptions, settings => settings.MaxConcurrentConnections = 3))
            {
                using (TcpClient guesser = await Connect(app))
                using (TcpClient region = await Connect(app))
                {
                    // The guesser is the older: a wrong secret. The region's call has the right one, so its route says so.
                    Assert.That(await Ask(guesser, Hook("a-wrong-secret")), Does.StartWith("HTTP/1.1 401"));
                    Assert.That(await Ask(region, Hook(TestService.HookSecret)), Does.StartWith("HTTP/1.1 200"));

                    using (TcpClient third = await Connect(app))
                    using (TcpClient fourth = await Connect(app))
                    {
                        Assert.That(await Ask(third, Anonymous("/health/live")), Does.StartWith("HTTP/1.1 200"));
                        Assert.That(await Ask(fourth, Anonymous("/health/live")), Does.StartWith("HTTP/1.1 200"));
                        Assert.That(await IsClosed(guesser), Is.True, "the wrong secret's connection was closed to make room");
                        Assert.That(await Ask(region, Hook(TestService.HookSecret)), Does.StartWith("HTTP/1.1 200"), "the connection that showed the right secret was not");
                    }
                }
            }
        }

        [Test]
        public async Task AServiceWithNoConnectionCapAnswersAnExemptRouteAndTheMarkingIsHarmless()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptions, settings => settings.MaxConcurrentConnections = 0))
            using (TcpClient client = await Connect(app))
            {
                Assert.That(await Ask(client, Hook(TestService.HookSecret)), Does.StartWith("HTTP/1.1 200"));
                Assert.That(await Ask(client, Anonymous("/pages/about")), Does.StartWith("HTTP/1.1 200"));
            }
        }

        private static async Task<TcpClient> Connect(ServiceApp app)
        {
            Uri uri = new Uri(TestService.BaseUrl(app));
            TcpClient tcp = new TcpClient();
            await tcp.ConnectAsync(uri.Host, uri.Port);
            return tcp;
        }

        /// <summary>Sends one request on the connection and returns the start of the reply (the whole reply is read, so the next request finds the next one), or an empty string when the server closed it.</summary>
        private static async Task<string> Ask(TcpClient tcp, string request)
        {
            try
            {
                NetworkStream stream = tcp.GetStream();
                await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
                using (CancellationTokenSource wait = new CancellationTokenSource(Wait))
                {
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
                        Match length = Regex.Match(so_far.Substring(0, headersEnd), "Content-Length: (\\d+)", RegexOptions.IgnoreCase);
                        // A HEAD reply has a length and no body; none of these requests is one.
                        if (length.Success ? so_far.Length - headersEnd - 4 >= int.Parse(length.Groups[1].Value) : so_far.EndsWith("0\r\n\r\n", StringComparison.Ordinal))
                            return so_far;
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is OperationCanceledException || e is SocketException || e is InvalidOperationException)
            {
                return String.Empty;
            }
        }

        /// <summary>True when the server has closed this connection (the next read ends, or the connection is reset) within a few seconds.</summary>
        private static async Task<bool> IsClosed(TcpClient tcp)
        {
            try
            {
                using (CancellationTokenSource wait = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                {
                    byte[] buffer = new byte[16];
                    return await tcp.GetStream().ReadAsync(buffer, wait.Token) == 0;
                }
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception e) when (e is IOException || e is SocketException || e is InvalidOperationException)
            {
                return true;
            }
        }
    }
}
