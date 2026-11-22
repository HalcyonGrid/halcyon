using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Handoff brief 64 stage b, item 2: two places took an address from a remote region's message and called it with the grid key: the callback address of a child agent update (the release call that
    /// tells the departing region the viewer arrived), and the hosts of the remote presences it carries. The region now calls only what it resolves itself (the grid's record) and drops what the grid
    /// does not know.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ForgedCallbackTests
    {
        private Scene _scene;
        private readonly List<HttpListener> _listeners = new List<HttpListener>();

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateScene(0, 1000, 1000);
            _scene.RegisterModuleInterface<IInterregionCommsOut>(new RESTInterregionComms());
            ((RESTInterregionComms)_scene.RequestModuleInterface<IInterregionCommsOut>()).Initialize_Unittest(_scene);
            _scene.SetModuleInterfaces();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (HttpListener listener in _listeners)
                listener.Close();
            SceneHelper.TearDownScene(_scene);
        }

        private static RegionInfo Region(uint x, uint y, string host, uint port)
        {
            return new RegionInfo { ExternalHostName = host, InternalEndPoint = new IPEndPoint(IPAddress.Loopback, 9001), HttpPort = port, RegionID = UUID.Random(), RegionLocX = x, RegionLocY = y };
        }

        /// <summary>A server that records what it is asked: method, path and Authorization header.</summary>
        private sealed class Spy
        {
            public int Port;
            public readonly List<string> Seen = new List<string>();
            public readonly ManualResetEventSlim Got = new ManualResetEventSlim();
        }

        private Spy Listen()
        {
            Spy spy = new Spy();
            for (int attempt = 0; attempt < 20; attempt++)
            {
                spy.Port = TestPorts.Free();
                HttpListener listener = new HttpListener();
                listener.Prefixes.Add("http://127.0.0.1:" + spy.Port + "/");
                listener.Prefixes.Add("http://localhost:" + spy.Port + "/");
                try
                {
                    listener.Start();
                }
                catch (HttpListenerException)
                {
                    listener.Close();
                    continue;
                }

                _listeners.Add(listener);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        while (true)
                        {
                            HttpListenerContext c = await listener.GetContextAsync();
                            lock (spy.Seen)
                                spy.Seen.Add(c.Request.HttpMethod + " " + c.Request.Url.AbsolutePath + " " + c.Request.Headers["Authorization"]);
                            spy.Got.Set();
                            c.Response.Close();
                        }
                    }
                    catch
                    {
                    }
                });
                return spy;
            }
            throw new InvalidOperationException("no free port");
        }

        [Test]
        public void ADepartingRegionNobodyKnowsIsNotCalledAtAll()
        {
            Spy named = Listen();
            ulong unknown = Util.RegionHandleFromLocation(1001, 1000);
            UUID agent = UUID.Random();

            _scene.SendReleaseAgent(unknown, agent, "http://127.0.0.1:" + named.Port + "/agent/" + agent + "/" + unknown + "/release/");

            Assert.That(named.Got.Wait(300), Is.False, "a region that is not a known neighbour and not in the grid service is not called, and the address in the message is never called");
        }

        [Test]
        public void TheReleaseIsSentToTheResolvedAddressWithTheGridKey()
        {
            Spy real = Listen();
            Spy attacker = Listen();
            RegionInfo departing = Region(1001, 1000, "127.0.0.1", (uint)real.Port);
            SurroundingRegionManagerTests.RegisterWithTestGrid((int)((Halcyon.Framework.Servers.HttpServer.BaseHttpServer)_scene.CommsManager.HttpServer).Port, departing);
            _scene.SurroundingRegions.Registered = SurroundingRegionManagerTests.TestGridView((int)((Halcyon.Framework.Servers.HttpServer.BaseHttpServer)_scene.CommsManager.HttpServer).Port);
            AnnounceToTheRegion(departing);
            UUID agent = UUID.Random();

            _scene.SendReleaseAgent(departing.RegionHandle, agent, "http://127.0.0.1:" + attacker.Port + "/agent/" + agent + "/" + departing.RegionHandle + "/release/");

            Assert.That(real.Got.Wait(5000), Is.True, "the resolved departing region is told");
            Assert.That(real.Seen[0], Is.EqualTo("DELETE /agent/" + agent + "/" + departing.RegionHandle + "/release/ " + Util.GenerateHttpAuthorization("key")));
            Assert.That(attacker.Got.Wait(300), Is.False, "the address in the message is never called");
        }

        private void AnnounceToTheRegion(RegionInfo region)
        {
            int port = (int)((Halcyon.Framework.Servers.HttpServer.BaseHttpServer)_scene.CommsManager.HttpServer).Port;
            SurroundingRegionManagerTests.SendCreateRegionMessage(region.RegionLocX, region.RegionLocY, (ushort)port, (ushort)region.HttpPort);
        }

        [Test]
        public void ARemotePresenceOnARegionTheGridDoesNotKnowIsDroppedAndAKnownOneKeepsTheGridsHost()
        {
            int port = (int)((Halcyon.Framework.Servers.HttpServer.BaseHttpServer)_scene.CommsManager.HttpServer).Port;
            RegionInfo real = Region(999, 1000, "real-neighbour.example", 9100);
            SurroundingRegionManagerTests.RegisterWithTestGrid(port, real);
            _scene.SurroundingRegions.Registered = SurroundingRegionManagerTests.TestGridView(port);
            SurroundingRegionManagerTests.SendCreateRegionMessage(999, 1000, (ushort)port, 9100);   // announces itself; the grid's record has this host
            ScenePresence presence = new ScenePresence(_scene, 256f, new MockClientAPI());

            presence.RemotePresences.SetInitialPresences(new[]
            {
                new RemotePresenceInfo { CapsPath = "caps-a", RegionInfo = Region(999, 1000, "attacker.invalid", 80) },
                new RemotePresenceInfo { CapsPath = "caps-b", RegionInfo = Region(998, 1000, "attacker.invalid", 80) },
            });

            var kept = presence.RemotePresences.GetRemotePresenceList();
            Assert.That(kept, Has.Count.EqualTo(1), "the one the grid does not know is dropped");
            Assert.That(kept[0].PresenceInfo.RegionInfo.RegionHandle, Is.EqualTo(real.RegionHandle));
            Assert.That(kept[0].PresenceInfo.RegionInfo.ExternalHostName, Is.Not.EqualTo("attacker.invalid"), "the host of the message is never kept");
            Assert.That(kept[0].PresenceInfo.CapsPath, Is.EqualTo("caps-a"));
        }
    }
}
