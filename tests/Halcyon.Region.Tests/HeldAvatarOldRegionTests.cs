using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Clients;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A region of the previous minor and the held avatar route (ADR 0048 point 12, ADR 0047): a region's HTTP server with no <c>POST /agent2/</c> route stands in for a 10.0.x region (a region sets
    /// <c>MaxXmlRpcRequestBytes</c> to <c>InterregionBounds.XmlRpcControlBytes</c>, 1 MiB, and the request falls through to the XML-RPC handler: not always a 404 or a 405).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class HeldAvatarOldRegionTests
    {
        private Scene _scene;
        private BaseHttpServer _server;

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _server = (BaseHttpServer)_scene.CommsManager.HttpServer;
            _server.MaxXmlRpcRequestBytes = InterregionBounds.XmlRpcControlBytes;   // as RegionApplicationBase sets it in 10.0.2
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        private SimpleRegionInfo TheOldRegion()
        {
            return new SimpleRegionInfo(_scene.RegionInfo.RegionLocX, _scene.RegionInfo.RegionLocY, new IPEndPoint(IPAddress.Loopback, 9100), "127.0.0.1") { HttpPort = _server.Port };
        }

        private static HeldRiderEntry Entry(int padBytes)
        {
            UUID id = UUID.Random();
            UUID session = UUID.Random();
            AgentData state = ControlsTestKit.CrossingUpdate(id, Util.RegionHandleFromLocation(999, 1000), 5, AgentLocomotionFlags.Crossing, 0);
            state.SessionID = session;
            state.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            state.SerializedAttachments = padBytes > 0 ? new List<byte[]> { new byte[padBytes] } : null;   // the attachments an avatar wears
            state.AttachmentTransitStartedTimestamps = padBytes > 0 ? new List<long> { 0 } : null;
            return new HeldRiderEntry
            {
                AgentId = id, SessionId = session, SeatPart = UUID.Zero, State = state, TimeLeft = TimeSpan.FromSeconds(20),
                Circuit = new AgentCircuitData { AgentID = id, SessionID = session, SecureSessionID = UUID.Random(), CircuitCode = 5, FirstName = "W", LastName = "T", CapsPath = "caps", child = false },
            };
        }

        [Test]
        public async Task ASmallEntryToARegionWithNoRouteIsReadAsNoRoute()
        {
            HeldAvatarReply reply = await new RegionClient("key").DoHeldAvatarAsync(TheOldRegion(), Entry(0));
            TestContext.WriteLine("status " + reply.Status);
            Assert.That(reply.HasNoRoute, Is.True, "compatibility row 187: 404 or 405");
        }

        [Test]
        public async Task AnEntryOverAMebibyteToARegionWithNoRouteIsReadAsNoRoute()
        {
            HeldAvatarReply reply = await new RegionClient("key").DoHeldAvatarAsync(TheOldRegion(), Entry(1536 * 1024));
            TestContext.WriteLine("status " + reply.Status);
            Assert.That(reply.HasNoRoute, Is.True, "compatibility row 187: 404 or 405, remembered for 60 s; anything else is offered again every 5 s");
        }

        [Test]
        public async Task ARegionThatDoesNotAnswerLikeTheRouteIsNeverSentTheEntryItself()
        {
            // The managed HttpListener of a region of the previous minor answers 100 Continue before any handler looks, so the entry cannot be held back by Expect: a region that does not say it is the route
            // is sent an empty probe, and the entry only after it has answered as the route does. A raw listener stands in: 404, no header, and it counts the bytes of bodies it is sent.
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            long bodyBytes = 0;
            Task serving = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        using TcpClient client = await listener.AcceptTcpClientAsync();
                        using NetworkStream stream = client.GetStream();
                        byte[] buffer = new byte[65536];
                        StringBuilder head = new StringBuilder();
                        int headEnd = -1;
                        long total = 0;
                        while (headEnd < 0)
                        {
                            int n = await stream.ReadAsync(buffer, 0, buffer.Length);
                            if (n == 0)
                                break;
                            total += n;
                            head.Append(Encoding.ASCII.GetString(buffer, 0, n));
                            headEnd = head.ToString().IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        }
                        if (headEnd >= 0)
                        {
                            System.Threading.Interlocked.Add(ref bodyBytes, total - (headEnd + 4));
                            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n"));   // as the managed listener does, before any handler
                            while (true)
                            {
                                Task<int> more = stream.ReadAsync(buffer, 0, buffer.Length);
                                if (await Task.WhenAny(more, Task.Delay(700)) != more || more.Result == 0)
                                    break;
                                System.Threading.Interlocked.Add(ref bodyBytes, more.Result);
                            }
                        }
                        byte[] answer = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(answer);
                    }
                }
                catch (Exception)
                {
                }
            });
            try
            {
                SimpleRegionInfo old = new SimpleRegionInfo(_scene.RegionInfo.RegionLocX, _scene.RegionInfo.RegionLocY, new IPEndPoint(IPAddress.Loopback, 9100), "127.0.0.1") { HttpPort = (uint)((IPEndPoint)listener.LocalEndpoint).Port };

                HeldAvatarReply reply = await new RegionClient("key").DoHeldAvatarAsync(old, Entry(1536 * 1024));
                await Task.Delay(1500);   // HttpClient waits a second for 100 Continue and then sends the body anyway

                Assert.That(reply.HasNoRoute, Is.True);
                Assert.That(System.Threading.Interlocked.Read(ref bodyBytes), Is.LessThan(1000), "none of the entry was sent to a region that did not answer as the route does");
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
