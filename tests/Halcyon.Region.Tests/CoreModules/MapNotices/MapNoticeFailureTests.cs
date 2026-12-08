using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Region.CoreModules.World.MapNotices;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.ServiceHost.Tests.Contract;
using log4net.Core;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules.MapNotices
{
    /// <summary>
    /// Handoff brief 123 item M1, failures never touch the region: 429 is retried after its <c>Retry-After</c> and then backs off within a bound; 403 and 400 are logged once for each cause and the
    /// region goes on (the key is never in the log); 413 is split or dropped and logged; 500, 502 and 503 back off and retry later within a bound; an unreachable service is a line at debug and the next
    /// change sends again. A service whose certificate the system does not trust is unreachable.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class MapNoticeFailureTests : MapNoticeFixture
    {
        private int m_answers;

        /// <summary>The service answers the start with 204 and then the given statuses in turn (the last one for good), and counts what it was asked.</summary>
        private void AnswerAfterTheStart(params MapServiceStandIn.Answer[] answers)
        {
            m_answers = 0;
            Service.OnUpdate = seen =>
            {
                int n = Interlocked.Increment(ref m_answers);
                if (n == 1)
                    return new MapServiceStandIn.Answer();
                return answers[Math.Min(n - 2, answers.Length - 1)];
            };
        }

        private static MapServiceStandIn.Answer Status(int status, string retryAfter = null)
        {
            return new MapServiceStandIn.Answer { Status = status, RetryAfter = retryAfter };
        }

        private static string Joined(MapServiceStandIn.Seen update)
        {
            return string.Join(",", update.Changes);
        }

        // ---- 429

        [Test]
        public async Task A429IsRetriedAfterTheTimeItsRetryAfterNames()
        {
            AnswerAfterTheStart(Status(429, "3"), Status(204));
            await StartOnline();

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(3);
            Assert.That(updates.Select(Joined), Is.EqualTo(new[] { "RegionStart", "TerrainElevation", "TerrainElevation" }), "the same notice again");
            Assert.That(RetryWaits.ToArray(), Is.EqualTo(new[] { TimeSpan.FromSeconds(3) }));
        }

        [Test]
        public async Task A429WithoutARetryAfterWaitsOneSecond()
        {
            AnswerAfterTheStart(Status(429), Status(204));
            await StartOnline();

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);

            await Service.WaitForUpdates(3);
            Assert.That(RetryWaits.ToArray(), Is.EqualTo(new[] { TimeSpan.FromSeconds(1) }));
        }

        [Test]
        public async Task ARepeated429BacksOffAndNeverWaitsMoreThanTheBound()
        {
            AnswerAfterTheStart(Status(429, "1"), Status(429, "1"), Status(429, "1"), Status(429, "1"), Status(429, "1"), Status(429, "1"), Status(204));
            await StartOnline();

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);

            await Service.WaitForUpdates(8);
            TimeSpan[] waits = RetryWaits.ToArray();
            Assert.That(waits, Has.Length.EqualTo(6));
            Assert.That(waits, Is.Ordered, "never shorter than before");
            Assert.That(waits.Last(), Is.GreaterThan(waits.First()), "longer as it goes on");
            Assert.That(waits.Max(), Is.LessThanOrEqualTo(TimeSpan.FromSeconds(60)));
        }

        [Test]
        public async Task ARetryAfterBeyondTheBoundIsCut()
        {
            AnswerAfterTheStart(Status(429, "86400"), Status(204));
            await StartOnline();

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);

            await Service.WaitForUpdates(3);
            Assert.That(RetryWaits.ToArray(), Is.EqualTo(new[] { TimeSpan.FromSeconds(60) }));
        }

        [Test]
        public async Task AChangeMadeWhileARetryWaitsJoinsTheRetry()
        {
            TaskCompletionSource wait = new TaskCompletionSource();
            Shared.RetryDelay = (time, cancel) => wait.Task;
            AnswerAfterTheStart(Status(429, "1"), Status(204));
            await StartOnline();
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            await Service.WaitForUpdates(2);

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainTextureChange);
            await Task.Delay(DebounceMs * 3);
            Assert.That(Service.Updates, Has.Length.EqualTo(2), "the region waits as the service asked: nothing goes before the retry");
            wait.SetResult();

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(3);
            Assert.That(Joined(updates[2]), Is.EqualTo("TerrainElevation,TerrainTexture"));
        }

        // ---- 500, 502, 503

        [TestCase(500)]
        [TestCase(502)]
        [TestCase(503)]
        public async Task AServerErrorIsRetriedLaterAndTheRegionIsNotTouched(int status)
        {
            AnswerAfterTheStart(Status(status), Status(status), Status(204));
            await StartOnline();

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainTextureChange);

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(4);
            Assert.That(updates.Select(Joined), Is.EqualTo(new[] { "RegionStart", "TerrainTexture", "TerrainTexture", "TerrainTexture" }));
            TimeSpan[] waits = RetryWaits.ToArray();
            Assert.That(waits, Has.Length.EqualTo(2));
            Assert.That(waits, Is.Ordered);
            Assert.That(waits[1], Is.GreaterThan(waits[0]), "backs off");
            Assert.That(waits.Min(), Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(1)));
            Assert.That(waits.Max(), Is.LessThanOrEqualTo(TimeSpan.FromMinutes(5)));
        }

        [Test]
        public async Task ARetryThatNeverSucceedsStopsAtTheBoundAndTheNextChangeSendsAgain()
        {
            AnswerAfterTheStart(Status(503));
            await StartOnline();
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainTextureChange);

            await Service.WaitForUpdates(1 + 1 + MapNoticeSender.MaxRetries);
            await Quiet();
            Assert.That(Service.Updates, Has.Length.EqualTo(1 + 1 + MapNoticeSender.MaxRetries), "the start, the notice and the retries, and no more");
            Assert.That(RetryWaits, Has.Count.EqualTo(MapNoticeSender.MaxRetries));
            int sent = Service.Updates.Length;

            Service.OnUpdate = seen => new MapServiceStandIn.Answer();   // the service is back
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(sent + 1);
            Assert.That(Joined(updates.Last()), Is.EqualTo("TerrainElevation,TerrainTexture"), "what was not delivered goes with the next change");
        }

        [Test]
        public async Task AFailedStartIsSentAgainWhenTheServiceComesBack()
        {
            Service.OnUpdate = seen => Status(503);
            Start(Scene);
            Scene.EventManager.TriggerRegionOnline();
            await Service.WaitForUpdates(2);
            Service.OnUpdate = seen => new MapServiceStandIn.Answer();

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(3);
            await Quiet();
            Assert.That(Joined(Service.Updates.Last()), Is.EqualTo("RegionStart"));
            int total = Service.Updates.Length;
            await Quiet();
            Assert.That(Service.Updates, Has.Length.EqualTo(total), "and then it stops");
        }

        // ---- 403 and 400, once for each cause

        [Test]
        public async Task A403IsLoggedOnceTheRegionGoesOnAndTheKeyIsNeverInTheLog()
        {
            using LogCapture log = new LogCapture();
            AnswerAfterTheStart(Status(403));
            await StartOnline();

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            await Service.WaitForUpdates(2);
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainTextureChange);
            await Service.WaitForUpdates(3);
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainTextureChange);
            await Service.WaitForUpdates(4);

            Assert.That(RetryWaits, Is.Empty, "a refused key is not retried: it will be refused again");
            IReadOnlyList<string> errors = log.Lines(Level.Error);
            Assert.That(errors, Has.Count.EqualTo(1), "once, however many notices were refused");
            Assert.That(errors[0], Does.Contain("[MapNotices] key"));
            Assert.That(log.Text(), Does.Not.Contain(MapServiceStandIn.Key));
            Assert.That(Scene.MapTileTaintCount, Is.GreaterThan(0), "the region is untouched: it went on counting taints");
        }

        [Test]
        public async Task A400IsLoggedOnceAndNotRetried()
        {
            using LogCapture log = new LogCapture();
            AnswerAfterTheStart(Status(400));
            await StartOnline();

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            await Service.WaitForUpdates(2);
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainTextureChange);
            await Service.WaitForUpdates(3);
            await Quiet();

            Assert.That(Service.Updates, Has.Length.EqualTo(3));
            Assert.That(RetryWaits, Is.Empty);
            Assert.That(log.Lines(Level.Warn), Has.Count.EqualTo(1));
            Assert.That(log.Text(), Does.Not.Contain(MapServiceStandIn.Key));
        }

        [Test]
        public async Task ACauseIsLoggedAgainAfterTheServiceHasAnsweredWell()
        {
            using LogCapture log = new LogCapture();
            List<int> script = new List<int> { 204, 403, 204, 403 };
            int n = 0;
            Service.OnUpdate = seen => Status(script[Math.Min(Interlocked.Increment(ref n) - 1, script.Count - 1)]);
            await StartOnline();

            for (int i = 0; i < 3; i++)
            {
                Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
                await Service.WaitForUpdates(2 + i);
            }

            await Task.Delay(300);
            Assert.That(log.Lines(Level.Error), Has.Count.EqualTo(2), "refused, then fine, then refused: two different stories");
        }

        // ---- 413

        [Test]
        public async Task A413OfASeveralCategoryNoticeIsSplitIntoOneRequestForEach()
        {
            Service.OnUpdate = seen => seen.Changes.Length > 1 ? Status(413) : Status(204);
            await StartOnline();

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainTextureChange);
            Scene.MarkMapTileTainted(WorldMapTaintReason.EnvironmentChange);

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(5);
            Assert.That(updates.Skip(1).Select(Joined), Is.EqualTo(new[] { "TerrainElevation,TerrainTexture,Environment", "TerrainElevation", "TerrainTexture", "Environment" }));
        }

        [Test]
        public async Task A413OfASingleCategoryIsDroppedAndLoggedOnce()
        {
            using LogCapture log = new LogCapture();
            AnswerAfterTheStart(Status(413));
            await StartOnline();

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            await Service.WaitForUpdates(2);
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            await Service.WaitForUpdates(3);
            await Quiet();

            Assert.That(Service.Updates, Has.Length.EqualTo(3), "not sent again");
            Assert.That(log.Lines(Level.Warn), Has.Count.EqualTo(1));
        }

        // ---- an unreachable service

        [Test]
        public async Task AnUnreachableServiceIsLoggedAtDebugAndTheNextChangeSendsAgain()
        {
            using LogCapture log = new LogCapture();
            int calls = 0;
            Service.OnUpdate = seen => Interlocked.Increment(ref calls) <= 1 ? new MapServiceStandIn.Answer() : (Volatile.Read(ref calls) <= 2 + MapNoticeSender.MaxRetries ? new MapServiceStandIn.Answer { Hang = true } : new MapServiceStandIn.Answer());
            await StartOnline(settings => settings.Timeout = TimeSpan.FromMilliseconds(200));   // a service that does not answer is a service that cannot be reached

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            await Service.WaitForUpdates(2 + MapNoticeSender.MaxRetries, null, 20000);
            await Task.Delay(1000);

            Assert.That(log.Lines(Level.Warn), Is.Empty);
            Assert.That(log.Lines(Level.Error), Is.Empty);
            Assert.That(log.Lines(Level.Debug).Any(l => l.Contains("map service")), Is.True, "said at debug");

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainTextureChange);
            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(3 + MapNoticeSender.MaxRetries);
            Assert.That(Joined(updates.Last()), Is.EqualTo("TerrainElevation,TerrainTexture"));
        }

        [Test]
        public async Task ANoticeToAnAddressNothingListensOnLeavesTheRegionAlone()
        {
            int closed;
            using (MapServiceStandIn probe = new MapServiceStandIn())
                closed = probe.Port;
            using LogCapture log = new LogCapture();
            Start(Scene, Config("http://127.0.0.1:" + closed, MapServiceStandIn.Key));

            Scene.EventManager.TriggerRegionOnline();
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            await Task.Delay(DebounceMs * 4);

            Assert.That(log.Lines(Level.Warn), Is.Empty);
            Assert.That(log.Lines(Level.Error), Is.Empty);
            Assert.That(log.Text(), Does.Not.Contain(MapServiceStandIn.Key));
        }

        // ---- the certificate

        [Test]
        public async Task AServiceWithACertificateTheSystemDoesNotTrustIsNotSpokenTo()
        {
            using X509Certificate2 certificate = SelfSigned();
            int served = 0;
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task acceptor = Task.Run(async () =>
            {
                while (true)
                {
                    TcpClient client;
                    try { client = await listener.AcceptTcpClientAsync(); } catch (Exception) { return; }
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            using (client)
                            using (SslStream tls = new SslStream(client.GetStream(), false))
                            {
                                await tls.AuthenticateAsServerAsync(certificate);
                                byte[] buffer = new byte[4096];
                                int read = await tls.ReadAsync(buffer);
                                if (read > 0)
                                    Interlocked.Increment(ref served);
                                await tls.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nContent-Length: 0\r\n\r\n"));
                            }
                        }
                        catch (Exception)
                        {
                        }
                    });
                }
            });
            try
            {
                Start(Scene, Config("https://127.0.0.1:" + port, MapServiceStandIn.Key));
                Scene.EventManager.TriggerRegionOnline();
                await Task.Delay(DebounceMs * 6);

                Assert.That(Volatile.Read(ref served), Is.Zero, "the handshake was refused by the client: not a byte of the key went out");
            }
            finally
            {
                listener.Stop();
            }
        }

        [Test]
        public void TheSharedClientHasNoCertificateCallbackAndFollowsNoRedirect()
        {
            MapNoticeShared fresh = new MapNoticeShared();

            SocketsHttpHandler handler = fresh.Handler;
            Assert.That(handler.SslOptions.RemoteCertificateValidationCallback, Is.Null, "the runtime's own validation: the same rule as OutsideCertificateCheck, no second validator");
            Assert.That(handler.AllowAutoRedirect, Is.False, "the key is never sent to an address the service redirects to");
        }

        private static X509Certificate2 SelfSigned()
        {
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            CertificateRequest request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256);
            using X509Certificate2 made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
        }
    }
}
