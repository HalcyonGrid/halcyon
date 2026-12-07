/*
 * Copyright (c) 2015, InWorldz Halcyon Developers
 * All rights reserved.
 * 
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 * 
 *   * Redistributions of source code must retain the above copyright notice, this
 *     list of conditions and the following disclaimer.
 * 
 *   * Redistributions in binary form must reproduce the above copyright notice,
 *     this list of conditions and the following disclaimer in the documentation
 *     and/or other materials provided with the distribution.
 * 
 *   * Neither the name of halcyon nor the names of its
 *     contributors may be used to endorse or promote products derived from
 *     this software without specific prior written permission.
 * 
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
 * FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
 * DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
 * CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
 * OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using Halcyon.Framework;
using System.Threading;
using Halcyon.Region.Framework.Interfaces;
using System.Collections;

namespace Halcyon.Region.Tests
{
    [TestFixture]
    public class AvatarRemotePresencesTest
    {
        private Scene mockScene;
        private Scene neighbor1left0up;
        private Scene neighbor2left0up;
        private Scene neighbor3left0up;
        private Scene neighbor2left1up;
        private Scene neighbor0left2up;
        private Scene neighbor1left2up;
        private Scene neighbor2left2up;
        private Scene neighbor3left2up;
        private ScenePresence presence;

        /// <summary>
        /// The HTTP port of the home scene (0) or of a neighbour scene (1 to 8, in the order they are made in <see cref="Setup"/>). Each
        /// scene's server takes a free port, so the tests ask the scene.
        /// </summary>
        private ushort Port(int scene)
        {
            Scene[] scenes = { mockScene, neighbor1left0up, neighbor2left0up, neighbor3left0up, neighbor2left1up,
                neighbor0left2up, neighbor1left2up, neighbor2left2up, neighbor3left2up };
            return (ushort)((Halcyon.Framework.Servers.HttpServer.BaseHttpServer)scenes[scene].CommsManager.HttpServer).Port;
        }

        [SetUp]
        public void Setup()
        {
            mockScene = SceneHelper.CreateScene(0, 1000, 1000);
            mockScene.RegisterModuleInterface<IEventQueue>(new Halcyon.Testing.MockEventQueue());
            mockScene.SurroundingRegions.Registered = SurroundingRegionManagerTests.TestGridView((int)((Halcyon.Framework.Servers.HttpServer.BaseHttpServer)mockScene.CommsManager.HttpServer).Port);

            neighbor1left0up = SceneHelper.CreateScene(0, 999, 1000);
            neighbor2left0up = SceneHelper.CreateScene(0, 998, 1000);
            neighbor3left0up = SceneHelper.CreateScene(0, 997, 1000);

            neighbor2left1up = SceneHelper.CreateScene(0, 998, 1001);

            neighbor0left2up = SceneHelper.CreateScene(0, 1000, 1002);
            neighbor1left2up = SceneHelper.CreateScene(0, 999, 1002);
            neighbor2left2up = SceneHelper.CreateScene(0, 998, 1002);
            neighbor3left2up = SceneHelper.CreateScene(0, 997, 1002);

            presence = new ScenePresence(mockScene, 256f, new MockClientAPI());

            neighbor1left0up.CommsManager.HttpServer.AddHTTPHandler("/agent/", HandleAgentStuff);
            neighbor1left0up.CommsManager.HttpServer.AddHTTPHandler("/agent2/", HandleViewerWait);
            neighbor2left0up.CommsManager.HttpServer.AddHTTPHandler("/agent/", HandleAgentStuff);
            neighbor2left0up.CommsManager.HttpServer.AddHTTPHandler("/agent2/", HandleAgentStuff);
            neighbor3left0up.CommsManager.HttpServer.AddHTTPHandler("/agent/", HandleAgentStuff);
            neighbor3left0up.CommsManager.HttpServer.AddHTTPHandler("/agent2/", HandleAgentStuff);

            neighbor2left1up.CommsManager.HttpServer.AddHTTPHandler("/agent/", HandleAgentStuff);
            neighbor2left1up.CommsManager.HttpServer.AddHTTPHandler("/agent2/", HandleAgentStuff);

            neighbor0left2up.CommsManager.HttpServer.AddHTTPHandler("/agent/", HandleAgentStuff);
            neighbor0left2up.CommsManager.HttpServer.AddHTTPHandler("/agent2/", HandleAgentStuff);
            neighbor1left2up.CommsManager.HttpServer.AddHTTPHandler("/agent/", HandleAgentStuff);
            neighbor1left2up.CommsManager.HttpServer.AddHTTPHandler("/agent2/", HandleAgentStuff);
            neighbor2left2up.CommsManager.HttpServer.AddHTTPHandler("/agent/", HandleAgentStuff);
            neighbor2left2up.CommsManager.HttpServer.AddHTTPHandler("/agent2/", HandleAgentStuff);
            neighbor3left2up.CommsManager.HttpServer.AddHTTPHandler("/agent/", HandleAgentStuff);
            neighbor3left2up.CommsManager.HttpServer.AddHTTPHandler("/agent2/", HandleAgentStuff);
        }

        private Hashtable HandleAgentStuff(Hashtable request)
        {
            Hashtable reply = new Hashtable();

            reply["str_response_string"] = "true";
            reply["int_response_code"] = 200;
            reply["content_type"] = "text/plain";

            return reply;
        }

        private ManualResetEventSlim _viewerWaitEntered;
        private ManualResetEventSlim _viewerWaitRelease;

        /// <summary>The first neighbour's wait for the viewer's connection: answers at once, or, while a test holds it, signals that it was asked, waits to be released and fails (500).</summary>
        private Hashtable HandleViewerWait(Hashtable request)
        {
            ManualResetEventSlim entered = _viewerWaitEntered, release = _viewerWaitRelease;
            if (entered == null)
                return HandleAgentStuff(request);

            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            Hashtable reply = HandleAgentStuff(request);
            reply["str_response_string"] = "false";
            reply["int_response_code"] = 500;
            return reply;
        }

        [TearDown]
        public void Teardown()
        {
            SceneHelper.TearDownScene(mockScene);
            SceneHelper.TearDownScene(neighbor1left0up);
            SceneHelper.TearDownScene(neighbor2left0up);
            SceneHelper.TearDownScene(neighbor3left0up);

            SceneHelper.TearDownScene(neighbor2left1up);

            SceneHelper.TearDownScene(neighbor0left2up);
            SceneHelper.TearDownScene(neighbor1left2up);
            SceneHelper.TearDownScene(neighbor2left2up);
            SceneHelper.TearDownScene(neighbor3left2up);
        }


        [Test]
        public void TestMakeRootAgentEventRegistration()
        {
            mockScene.EventManager.TriggerOnMakeRootAgent(presence);

            //tell the mock scene that neighbor1left is up
            SurroundingRegionManagerTests.SendCreateRegionMessage(999, 1000, Port(0), Port(1));

            Thread.Sleep(1000); //sleeps are needed here because the calls are async

            Assert.IsTrue(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(999, 1000)));


            //tell the mock scene that neighbor1 has left
            SurroundingRegionManagerTests.SendRegionDownMessage(999, 1000, Port(0), Port(1));

            Thread.Sleep(500);

            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(999, 1000)));

            mockScene.EventManager.TriggerOnMakeChildAgent(presence);
        }

        [Test]
        public void TestMakeChildAgentDeregistration()
        {
            mockScene.EventManager.TriggerOnMakeRootAgent(presence);

            mockScene.EventManager.TriggerOnMakeChildAgent(presence);

            //tell the mock scene that neighbor1left is up
            SurroundingRegionManagerTests.SendCreateRegionMessage(999, 1000, Port(0), Port(1));

            Thread.Sleep(500); //sleeps are needed here because the calls are async

            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(999, 1000)));
        }

        [Test]
        public void TestFarRegionUpDoesntNotifyPresence()
        {
            mockScene.EventManager.TriggerOnMakeRootAgent(presence);

            //tell the mock scene that neighbor1left is up
            SurroundingRegionManagerTests.SendCreateRegionMessage(997, 1000, Port(0), Port(1));

            Thread.Sleep(500); //sleeps are needed here because the calls are async

            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(999, 1000)));

            mockScene.EventManager.TriggerOnMakeChildAgent(presence);
        }

        [Test]
        public void TestDrawDistanceChangesRegionVisibility()
        {
            //tell the mock scene that all neighbors are up
            SurroundingRegionManagerTests.SendCreateRegionMessage(999, 1000, Port(0), Port(1));
            SurroundingRegionManagerTests.SendCreateRegionMessage(998, 1000, Port(0), Port(2));
            SurroundingRegionManagerTests.SendCreateRegionMessage(997, 1000, Port(0), Port(3));

            //make sure our presence has no connections to neighbors since we should be child
            var presences = presence.RemotePresences.GetRemotePresenceList();
            Assert.AreEqual(0, presences.Count);

            mockScene.EventManager.TriggerOnMakeRootAgent(presence);

            Thread.Sleep(1000);

            presences = presence.RemotePresences.GetRemotePresenceList();
            Assert.AreEqual(1, presences.Count);

            Assert.IsTrue(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(999, 1000)));
            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(998, 1000)));
            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(997, 1000)));

            presence.RemotePresences.HandleDrawDistanceChanged(512)?.Wait();
            Thread.Sleep(1000);
            presences = presence.RemotePresences.GetRemotePresenceList();
            Assert.AreEqual(2, presences.Count);

            Assert.IsTrue(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(999, 1000)));
            Assert.IsTrue(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(998, 1000)));
            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(997, 1000)));

            presence.RemotePresences.HandleDrawDistanceChanged(256)?.Wait();
            Thread.Sleep(1000);
            presences = presence.RemotePresences.GetRemotePresenceList();
            Assert.AreEqual(1, presences.Count);

            Assert.IsTrue(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(999, 1000)));
            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(998, 1000)));
            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(997, 1000)));

            mockScene.EventManager.TriggerOnMakeChildAgent(presence);
        }

        /// <summary>
        /// The presence closes while a neighbour holds the wait for the viewer's connection, and the wait then fails: the establish ends as a failure and nothing throws. The wait's
        /// error log read the presence after the close had cleared it and threw a NullReferenceException (seen in CI as "Exception caught processing an async Task").
        /// </summary>
        [Test]
        public void APresenceThatClosesDuringTheWaitForTheViewerEndsTheEstablishWithoutThrowing()
        {
            ulong handle = Util.RegionHandleFromLocation(999, 1000);
            SurroundingRegionManagerTests.SendCreateRegionMessage(999, 1000, Port(0), Port(1));
            SimpleRegionInfo neighbour = null;
            for (int i = 0; i < 100 && neighbour == null; i++)
            {
                neighbour = mockScene.SurroundingRegions.GetKnownNeighborByHandle(handle);
                if (neighbour == null)
                    Thread.Sleep(20);
            }
            Assert.That(neighbour, Is.Not.Null, "the neighbour to be known");

            _viewerWaitEntered = new ManualResetEventSlim();
            _viewerWaitRelease = new ManualResetEventSlim();
            try
            {
                Task<Tuple<EstablishPresenceResult, string>> establish = presence.RemotePresences.EstablishPresenceOnRegionLocked(neighbour, false, false);
                Assert.That(_viewerWaitEntered.Wait(TimeSpan.FromSeconds(10)), Is.True, "the neighbour to be asked to wait for the viewer");

                presence.RemotePresences.OnScenePresenceClosed();
                _viewerWaitRelease.Set();

                Assert.That(() => establish.Wait(TimeSpan.FromSeconds(20)), Throws.Nothing);
                Assert.That(establish.IsCompleted, Is.True);
                Assert.That(establish.Result.Item1, Is.Not.EqualTo(EstablishPresenceResult.Success));
                Assert.That(presence.RemotePresences.HasPresenceOnRegion(handle), Is.False);
            }
            finally
            {
                _viewerWaitRelease.Set();
                _viewerWaitEntered = null;
                _viewerWaitRelease = null;
            }
        }

        private const int HOME = 1000;
        [Test]
        public void TestRegionVisibilityConnected2of3()
        {
            //make sure our presence has no connections to neighbors since we should be child
            var presences = presence.RemotePresences.GetRemotePresenceList();
            Assert.AreEqual(0, presences.Count);

            //tell the mock scene that all neighbors are up

            // Add some neighbors (2 of 3 should be visible at long draw distance)
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 1, HOME, Port(0), Port(1));
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 2, HOME, Port(0), Port(2));
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 3, HOME, Port(0), Port(3));
            Thread.Sleep(500);

            mockScene.EventManager.TriggerOnMakeRootAgent(presence);
            Thread.Sleep(500);
            presence.RemotePresences.HandleDrawDistanceChanged(1024)?.Wait();
            Thread.Sleep(250);

            presences = presence.RemotePresences.GetRemotePresenceList();
            Assert.AreEqual(2, presences.Count);

            Assert.IsTrue(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 1, HOME)));
            Assert.IsTrue(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 2, HOME)));
            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 3, HOME)));

            // Clean up
            mockScene.EventManager.TriggerOnMakeChildAgent(presence);
        }
        [Test]
        public void TestRegionVisibilityConnected2of7()
        {
            //make sure our presence has no connections to neighbors since we should be child
            var presences = presence.RemotePresences.GetRemotePresenceList();
            Assert.AreEqual(0, presences.Count);

            //tell the mock scene that all neighbors are up

            // Add some neighbors (2 of 3 should be visible at long draw distance)
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 1, HOME, Port(0), Port(1));
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 2, HOME, Port(0), Port(2));
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 3, HOME, Port(0), Port(3));
            // Now add 4 more unconnected distant regions (3 of 4 should be visible if connected)
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 0, HOME + 2, Port(0), Port(5));
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 1, HOME + 2, Port(0), Port(6));
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 2, HOME + 2, Port(0), Port(7));
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 3, HOME + 2, Port(0), Port(8));
            Thread.Sleep(500);

            mockScene.EventManager.TriggerOnMakeRootAgent(presence);
            Thread.Sleep(500);
            presence.RemotePresences.HandleDrawDistanceChanged(1024)?.Wait();
            Thread.Sleep(250);

            presences = presence.RemotePresences.GetRemotePresenceList();
            Assert.AreEqual(2, presences.Count);

            Assert.IsTrue(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 1, HOME)));
            Assert.IsTrue(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 2, HOME)));
            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 3, HOME)));

            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 0, HOME + 2)));
            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 1, HOME + 2)));
            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 2, HOME + 2)));
            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 3, HOME + 2)));

            // Clean up
            mockScene.EventManager.TriggerOnMakeChildAgent(presence);
        }
        [Test]
        public void TestRegionVisibilityConnected6of8()
        {
            //make sure our presence has no connections to neighbors since we should be child
            var presences = presence.RemotePresences.GetRemotePresenceList();
            Assert.AreEqual(0, presences.Count);

            //tell the mock scene that all neighbors are up

            // Add some neighbors (2 of 3 should be visible at long draw distance)
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 1, HOME, Port(0), Port(1));
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 2, HOME, Port(0), Port(2));
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 3, HOME, Port(0), Port(3));
            // Now add 4 more unconnected distant regions (3 of 4 should be visible if connected)
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 0, HOME + 2, Port(0), Port(5));
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 1, HOME + 2, Port(0), Port(6));
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 2, HOME + 2, Port(0), Port(7));
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 3, HOME + 2, Port(0), Port(8));
            // Now add the connector (visible)
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 2, HOME + 1, Port(0), Port(4));
            Thread.Sleep(500);

            mockScene.EventManager.TriggerOnMakeRootAgent(presence);
            Thread.Sleep(500);
            presence.RemotePresences.HandleDrawDistanceChanged(1024)?.Wait();
            Thread.Sleep(250);

            presences = presence.RemotePresences.GetRemotePresenceList();
            Assert.AreEqual(6, presences.Count);

            Assert.IsTrue(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 1, HOME)), "Region -1,+0 failed to report a presence");
            Assert.IsTrue(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 2, HOME)), "Region -2,+0 failed to report a presence");
            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 3, HOME)), "Region -3,+0 reported a presence it should not have");

            Assert.IsTrue(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 2, HOME + 1)), "Region -2,+1 failed to report a presence");

            Assert.IsTrue(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 0, HOME + 2)), "Region +0,+2 failed to report a presence");
            Assert.IsTrue(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 1, HOME + 2)), "Region -1,+2 failed to report a presence");
            Assert.IsTrue(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 2, HOME + 2)), "Region -2,+2 failed to report a presence");
            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 3, HOME + 2)), "Region -3,+2 reported a presence it should not have");

            // Clean up
            mockScene.EventManager.TriggerOnMakeChildAgent(presence);
        }
        [Test]
        public void TestRegionVisibilityConnected2of8()
        {
            //make sure our presence has no connections to neighbors since we should be child
            var presences = presence.RemotePresences.GetRemotePresenceList();
            Assert.AreEqual(0, presences.Count);

            //tell the mock scene that all neighbors are up

            // Add some neighbors (2 of 3 should be visible at long draw distance)
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 1, HOME, Port(0), Port(1));
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 2, HOME, Port(0), Port(2));
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 3, HOME, Port(0), Port(3));
            // Now add 4 more unconnected distant regions (3 of 4 should be visible if connected)
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 0, HOME + 2, Port(0), Port(5));
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 1, HOME + 2, Port(0), Port(6));
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 2, HOME + 2, Port(0), Port(7));
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 3, HOME + 2, Port(0), Port(8));
            // Now add the connector (NOT visible)
            SurroundingRegionManagerTests.SendCreateRegionMessage(HOME - 3, HOME + 1, Port(0), Port(4));
            Thread.Sleep(500);

            mockScene.EventManager.TriggerOnMakeRootAgent(presence);
            Thread.Sleep(500);
            presence.RemotePresences.HandleDrawDistanceChanged(1024)?.Wait();
            Thread.Sleep(250);

            presences = presence.RemotePresences.GetRemotePresenceList();
            Assert.AreEqual(2, presences.Count);

            Assert.IsTrue(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 1, HOME)));
            Assert.IsTrue(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 2, HOME)));
            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 3, HOME)));

            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 3, HOME + 1)));

            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 0, HOME + 2)));
            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 1, HOME + 2)));
            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 2, HOME + 2)));
            Assert.IsFalse(presence.RemotePresences.HasPresenceOnRegion(Util.RegionHandleFromLocation(HOME - 3, HOME + 2)));

            // Clean up
            mockScene.EventManager.TriggerOnMakeChildAgent(presence);
        }
    }
}
