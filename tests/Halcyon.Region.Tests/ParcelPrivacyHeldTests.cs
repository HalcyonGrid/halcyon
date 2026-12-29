using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// ADR 0049 point 4, "the held rider of ADR 0048": a held avatar is a root, seated, and its zone is its seat's. It is hidden from the viewers that may not see it from the acceptance on (the full update ADR 0048 sends
    /// to the other viewers goes through the rule), it sees only what its zone allows, and the takeover by its own viewer changes nothing for a viewer outside. The vehicle's seat is on a closed parcel over the west
    /// 64 m of the region.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ParcelPrivacyHeldTests
    {
        private PrivacyWorld m_world;
        private Scene m_scene;
        private MockClientAPI m_client;
        private ScenePresence m_rider;
        private SceneObjectGroup m_vehicle;
        private SceneObjectPart m_seat;
        private ulong m_sender;
        private PrivacyWorld.Avatar m_outside, m_inside;

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            m_world = new PrivacyWorld();
            m_scene = m_world.Scene;
            m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            SimpleRegionInfo west = new SimpleRegionInfo(999, 1000, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1");
            m_sender = west.RegionHandle;
            m_scene.SurroundingRegions.Registered = new RegisteredRegions(() => new List<SimpleRegionInfo> { west });

            m_seat = SceneUtil.RandomSOP("sled", 1);
            m_seat.Shape.PCode = (byte)PCode.Prim;
            m_seat.GroupPosition = new Vector3(60f, 128f, 30f);   // on the closed parcel
            m_vehicle = new SceneObjectGroup(m_seat);
            m_scene.AddNewSceneObject(m_vehicle, false);
            m_vehicle.AvatarsToExpect = 1;

            m_outside = m_world.AddAvatar(new Vector3(100f, 128f, 30f), "Olga Outside");
            m_inside = m_world.AddAvatar(new Vector3(50f, 128f, 30f), "Ina Inside");
            Introduce(m_outside, m_inside);

            m_client = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = m_scene };
            m_rider = ControlsTestKit.Present(m_scene, m_client, child: true);
        }

        [TearDown]
        public void TearDown()
        {
            m_world.Dispose();
        }

        private static void Introduce(PrivacyWorld.Avatar a, PrivacyWorld.Avatar b)
        {
            a.Presence.SceneView.SendPresenceToUs(b.Presence);
            b.Presence.SceneView.SendPresenceToUs(a.Presence);
        }

        private ChildAgentUpdate2Response Accept(uint epoch)
        {
            AgentData data = ControlsTestKit.CrossingUpdate(m_client.AgentId, m_sender, epoch, AgentLocomotionFlags.Crossing, controlFlags: 0);
            data.Position = new Vector3(60f, 128f, 31f);
            data.Velocity = new Vector3(5f, 0f, 0f);
            data.SatOnGroup = m_vehicle.UUID;
            data.SatOnPrim = m_seat.UUID;
            data.SatOnPrimOffset = new Vector3(0f, 0f, 0.5f);
            data.SerializedAttachments = null;
            data.AgentDataCreatedOn = m_rider.CrossingClock();
            return m_scene.IncomingChildAgentDataUpdate2(data);
        }

        private static void WaitFor(Func<bool> condition)
        {
            for (int i = 0; i < 200 && !condition(); i++)
                Thread.Sleep(10);
        }

        [Test]
        public void AHeldAvatarOnAClosedParcelIsHiddenFromTheViewersOutsideFromTheAcceptanceOn()
        {
            Assert.That(Accept(5), Is.EqualTo(ChildAgentUpdate2Response.Ok));

            Assert.That(m_rider.IsHeld, Is.True);
            Assert.That(m_rider.Privacy.Zone, Is.EqualTo(m_world.Land.GetLandObject(60f, 128f).landData.GlobalID), "a held avatar's zone is its seat's");
            Assert.That(m_outside.Viewer.AvatarDataSentOf(m_client.AgentId), Is.EqualTo(0), "no full update reaches the viewer outside");
            Assert.That(m_outside.Viewer.WireOf(m_rider.LocalId), Is.Empty);
            lock (m_outside.Viewer.AppearancesSent)
                Assert.That(m_outside.Viewer.AppearancesSent, Does.Not.Contain(m_client.AgentId));
            Assert.That(m_inside.Viewer.AvatarDataSent, Has.Some.Matches<(UUID Avatar, uint LocalId, uint ParentId)>(a => a.Avatar == m_client.AgentId && a.ParentId == m_seat.LocalId), "the viewer on the parcel is sent it, seated");
        }

        [Test]
        public void ANeverShownHeldAvatarsTerseUpdatesAndLaterMovesStayHiddenAndOnlyLeavingTheParcelShowsIt()
        {
            Accept(5);

            m_rider.SendTerseUpdateToAllClients();
            Assert.That(m_outside.Viewer.WireOf(m_rider.LocalId), Is.Empty);

            m_seat.GroupPosition = new Vector3(100f, 140f, 30f);   // the vehicle drives out of the closed parcel
            m_rider.RefreshPrivacy();

            Assert.That(m_outside.Viewer.AvatarDataSentOf(m_client.AgentId), Is.EqualTo(1), "shown whole when it leaves the closed parcel");
            Assert.That(m_inside.Viewer.KillMessages.Any(k => k.LocalIds.Contains(m_rider.LocalId)), Is.True, "and the viewer inside loses it");
        }

        [Test]
        public void TheTakeoverChangesNothingForAViewerOutsideAndTheViewerIsSentOnlyWhatItsZoneAllows()
        {
            Accept(5);
            uint rootId = m_rider.LocalId;
            int wire = m_outside.Viewer.Wire.Count;

            m_client.RaiseCompleteMovement();   // the viewer takes the avatar over
            WaitFor(() => m_client.AvatarDataSentOf(m_client.AgentId) > 0);
            WaitFor(() => m_client.AvatarDataSentOf(m_inside.Id) > 0);
            Thread.Sleep(100);

            Assert.That(m_rider.IsHeld, Is.False);
            Assert.That(m_rider.LocalId, Is.EqualTo(rootId));
            Assert.That(m_outside.Viewer.Wire.Count, Is.EqualTo(wire), "nothing is sent to a viewer outside at the takeover: no kill, no show");
            Assert.That(m_client.AvatarDataSentOf(m_outside.Id), Is.EqualTo(0), "the avatar's viewer is not sent the avatars outside the parcel");
            Assert.That(m_client.AvatarDataSentOf(m_inside.Id), Is.EqualTo(1), "it is sent the avatar on its parcel");
        }

        [Test]
        public void AHoldOnAClosedParcelTellsTheNeighboursTheZoneAtOnceSoThatTheRegionLeftHidesTheRider()
        {
            List<AgentPosition> told = new List<AgentPosition>();
            m_scene.OutgoingChildAgentUpdateForTest = (update, presence) =>
            {
                if (presence.UUID == m_client.AgentId)
                    told.Add(update);
            };

            Accept(5);

            Assert.That(told.Count, Is.EqualTo(1));
            Assert.That(told[0].ParcelPrivacy?.Zone, Is.EqualTo(m_world.Land.GetLandObject(60f, 128f).landData.GlobalID));
        }

        [Test]
        public void TheTakeoverOnAClosedParcelHidesTheAvatarsTheViewerSawFromNextDoor()
        {
            m_rider.SceneView.SendPresenceToUs(m_outside.Presence);
            Assert.That(m_client.AvatarDataSentOf(m_outside.Id), Is.EqualTo(1), "the setup: the open child agent is shown the avatar outside the parcel");
            Accept(5);

            m_client.RaiseCompleteMovement();
            WaitFor(() => m_client.AvatarDataSentOf(m_inside.Id) > 0);
            Thread.Sleep(100);

            Assert.That(m_client.WireOf(m_outside.LocalId).Last().Kind, Is.EqualTo("Kill"), "the avatar on the closed parcel does not go on drawing the one outside");
            Assert.That(m_client.WireOf(m_inside.LocalId).Last().Kind, Is.Not.EqualTo("Kill"));
        }
    }
}
