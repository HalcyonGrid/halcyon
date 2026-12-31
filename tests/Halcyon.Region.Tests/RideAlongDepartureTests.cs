using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.AvatarTransit;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A ride and its standing riders cross together, and what happens to each when something is refused (ADR 0050 points 6 and 7): two real regions in one process joined by the local comms,
    /// the transit controller of the region left with the avatar transit it really runs (the viewer's circuit is the one thing a test replaces), real characters, the physics stepped by the test. The wire between the regions
    /// records what is sent and in what order, and can refuse the object or hold a rider back.
    /// </summary>
    [TestFixture]
    public class RideAlongDepartureTests : RideAlongRig
    {
        private LocalInterregionComms m_local;
        private Wire m_wire;
        private RecordingEventQueue m_queue;
        private AvatarTransitController m_controller;
        private int m_begun;
        private readonly List<ScenePresence> m_riders = new List<ScenePresence>();

        /// <summary>The way out of the region left: the local comms, with a record of what goes over it and in what order.</summary>
        internal sealed class Wire : IInterregionCommsOut
        {
            private readonly LocalInterregionComms m_inner;
            public readonly List<string> Order = new List<string>();
            public readonly List<AgentData> Agents = new List<AgentData>();
            /// <summary>The region entered turns the object away (the object's message fails).</summary>
            public bool RefuseObject;
            /// <summary>The region entered cannot be reached (the neighbour is down): the object's message throws, as a failed call does.</summary>
            public bool ObjectThrows;
            /// <summary>What the region entered said to the object.</summary>
            public bool? ObjectTaken;
            /// <summary>Run as the object is about to be sent: what the region left looks like at that moment.</summary>
            public Action AtTheObject;

            public Wire(LocalInterregionComms inner)
            {
                m_inner = inner;
            }

            public bool SendCreateObject(ulong regionHandle, SceneObjectGroup sog, List<UUID> avatars, bool isLocalCall, Vector3 posInOtherRegion, bool isAttachment, HeldRiderCarriage heldRiders = null)
            {
                lock (Order)
                    Order.Add("object");
                AtTheObject?.Invoke();
                if (ObjectThrows)
                    throw new System.Net.Http.HttpRequestException("the region entered is down");
                if (RefuseObject)
                    return false;
                ObjectTaken = m_inner.SendCreateObject(regionHandle, sog, avatars, isLocalCall, posInOtherRegion, isAttachment, heldRiders);
                return ObjectTaken.Value;
            }

            public ChildAgentUpdate2Response SendChildAgentUpdate2(SimpleRegionInfo regionInfo, AgentData data)
            {
                lock (Order)
                {
                    Order.Add("agent " + data.AgentID);
                    Agents.Add(data);
                }
                return m_inner.SendChildAgentUpdate2(regionInfo, data);
            }

            public bool SendCreateChildAgent(ulong regionHandle, AgentCircuitData aCircuit, bool authorize, out string reason) { return m_inner.SendCreateChildAgent(regionHandle, aCircuit, authorize, out reason); }
            public bool SendChildAgentUpdate(ulong regionHandle, AgentData data) { return m_inner.SendChildAgentUpdate(regionHandle, data); }
            public Task<(int Status, string Word)> SendForwardedControls(SimpleRegionInfo regionInfo, UUID agentId, ControlsForwardMessage message) { return m_inner.SendForwardedControls(regionInfo, agentId, message); }
            public Task<(int Status, string Word)> SendForwardedScriptEvents(SimpleRegionInfo regionInfo, UUID objectId, ScriptEventsForwardMessage message) { return m_inner.SendForwardedScriptEvents(regionInfo, objectId, message); }
            public Task<(int Status, string Word)> SendCrossingMessage(CrossingMessageKind kind, SimpleRegionInfo regionInfo, UUID agentId, ulong senderHandle, ulong chain, uint epoch) { return m_inner.SendCrossingMessage(kind, regionInfo, agentId, senderHandle, chain, epoch); }
            public bool SendChildAgentUpdate(ulong regionHandle, AgentPosition data) { return m_inner.SendChildAgentUpdate(regionHandle, data); }
            public bool SendReleaseAgent(ulong regionHandle, UUID id, string uri) { return m_inner.SendReleaseAgent(regionHandle, id, uri); }
            public bool SendCloseAgent(ulong regionHandle, UUID id) { return m_inner.SendCloseAgent(regionHandle, id); }
            public Task<bool> SendCloseAgentAsync(SimpleRegionInfo regionInfo, UUID id) { return m_inner.SendCloseAgentAsync(regionInfo, id); }
            public Task<Tuple<bool, string>> SendCreateRemoteChildAgentAsync(SimpleRegionInfo regionInfo, AgentCircuitData aCircuit) { return m_inner.SendCreateRemoteChildAgentAsync(regionInfo, aCircuit); }
            public bool SendUpdateEstateInfo(UUID regionID) { return m_inner.SendUpdateEstateInfo(regionID); }
            public Task<(int Status, string Body)> SendRiderQuery(SimpleRegionInfo regionInfo, UUID agentId, UUID sessionId, int hops) { return m_inner.SendRiderQuery(regionInfo, agentId, sessionId, hops); }
            public Task<HeldAvatarReply> SendHeldAvatar(SimpleRegionInfo regionInfo, HeldRiderEntry entry) { return m_inner.SendHeldAvatar(regionInfo, entry); }
        }

        [SetUp]
        public void SetUpTheCrossing()
        {
            m_riders.Clear();
            m_begun = 0;
        }

        // ---- the arrangement

        /// <summary>
        /// The two regions joined, the deck made and shoved over the line: its root 4 m on, at 257, so that a rider that stood 1 m east of it is at 258 (2 m outside) and one that stood 1.5 m west of it at 255.5 (inside).
        /// Each rider has the child presence in the region entered that its message needs. <paramref name="beforeTheCopy"/> arranges the region entered before the holder takes its copy.
        /// </summary>
        private void Arrange(Action<AccessCopyWorld> beforeTheCopy = null, bool linked = false, Quaternion? rotation = null)
        {
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new SerializationEngine());
            WithNeighbourToTheEast(beforeTheCopy);
            if (linked)
                Deck = MakeDeck(new Vector3(253f, Y, DeckTop), new Vector3(1f, 1f, 0.5f), rotation, childOffset: new Vector3(3f, 0f, 0f), childSize: new Vector3(8f, 6f, 0.5f));
            else
                MakeTheDeck(rotation: rotation);

            m_local = new LocalInterregionComms();
            m_local.Init(Scene);
            m_local.Init(Neighbour.Scene);
            m_wire = new Wire(m_local);
            Scene.SetInterregionCommsForTest(m_wire);
            Neighbour.Scene.SetInterregionCommsForTest(m_local);
            ((TestCommunicationsManager)Neighbour.Scene.CommsManager).Profiles.Set(Deck.OwnerID, 0);

            m_queue = new RecordingEventQueue();
            Scene.RegisterModuleInterface<IEventQueue>(m_queue);
            m_controller = (AvatarTransitController)typeof(Scene).GetField("m_transitController", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(Scene);
            m_controller.OnTransitStateChanged += TheCircuit;
            m_queue.OnCrossRegion = agent => m_controller.HandleReleaseAgent(agent);   // the region entered says the viewer arrived

            Scene.EventManager.OnGroupBeginInTransit += group => Interlocked.Increment(ref m_begun);
        }

        /// <summary>What the avatar's connection does at each stage of its transit (the part of it that touches the viewer's circuit is not run).</summary>
        private Task TheCircuit(ScenePresence sp, TransitStage stage, IEnumerable<uint> rideOnPrims, Action physicsSuspended)
        {
            if (stage == TransitStage.SendBegin)
            {
                sp.PhysicsActor?.Suspend();
                physicsSuspended?.Invoke();
            }
            else if (stage == TransitStage.SendError)
                sp.ResumePhysicsAfterFailedTransit();
            return Task.CompletedTask;
        }

        private ScenePresence Rider(float east, float north = 0f, MockClientAPI client = null)
        {
            client = client ?? new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene };
            ScenePresence rider = StandOnTheDeck(east, north, client);
            // the avatar's presence in the region entered, as its connections have made it
            rider.RemotePresences.SetInitialPresences(new[] { new RemotePresenceInfo { CapsPath = "caps-east-" + client.AgentId, RegionInfo = Neighbour.Scene.RegionInfo } });
            Assert.That(rider.RemotePresences.HasPresenceOnRegion(Neighbour.Handle), Is.True, "the setup");
            // the child presence this avatar has in the region entered, where its message is taken
            ControlsTestKit.Present(Neighbour.Scene, new MockClientAPI { AgentId = client.AgentId, SessionId = client.SessionId, Scene = Neighbour.Scene }, child: true);
            m_riders.Add(rider);
            return rider;
        }

        /// <summary>The ride and everyone on it carried <paramref name="metres"/> east by the physics, as its motion would.</summary>
        private void Shove(float metres, bool north = false)
        {
            Vector3 by = north ? new Vector3(0f, metres, 0f) : new Vector3(metres, 0f, 0f);
            JoltPrim body = Deck.RootPart.PhysActor;
            body.Position = body.Position + by;
            foreach (ScenePresence rider in m_riders)
                rider.PhysicsActor.Position = rider.PhysicsActor.Position + by;
            Step(2);
        }

        private Vector3 RootAt { get { return Deck.RootPart.PhysActor.Position; } }

        /// <summary>The ride's root is asked to be where it is: past the line, so its crossing begins; waits until it is over.</summary>
        private void Cross()
        {
            Deck.TimeReceived = Util.GetLongTickCount();   // an object that has just been made does not wait out a region's rez time
            Deck.SetAbsolutePosition(RootAt, false);
            Assert.That(SpinWait.SpinUntil(() => !Deck.InTransit, 60000), Is.True, "the crossing did not end");
            foreach (ScenePresence rider in m_riders)
                Assert.That(SpinWait.SpinUntil(() => !Scene.AvatarIsInTransit(rider.UUID), 60000), Is.True, "a rider's transit did not end");
        }

        private ScenePresence Crossed(ScenePresence rider)
        {
            return Neighbour.Scene.GetScenePresence(rider.UUID);
        }

        // ---- the ride-along

        [TestCase(false, 0f)]
        [TestCase(true, 0f)]
        [TestCase(false, 90f)]
        public void ARiderGoesAlongTheObjectFirstTheRiderAfterItWithTheRideFieldsAndNoSeat(bool linked, float turnDegrees)
        {
            Arrange(linked: linked, rotation: turnDegrees == 0f ? (Quaternion?)null : Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(turnDegrees * Math.PI / 180.0)));
            ScenePresence rider = Rider(east: linked ? 4f : 1f, north: turnDegrees == 0f ? 0f : 0f);
            Shove(4f);
            Vector3 expected = PlaceOn(Deck, rider.PhysicsActor.Position);

            Cross();

            Assert.That(m_wire.Order, Is.EqualTo(new[] { "object", "agent " + rider.UUID }), "the object first, the rider after the object's result");
            AgentData sent = m_wire.Agents[0];
            Assert.That(sent.StandingOnGroup, Is.EqualTo(Deck.UUID), "field 45");
            Assert.That(sent.StandingOffset.X, Is.EqualTo(expected.X).Within(0.05f), "field 46: its place in the frame of the ride's root, turned with the ride");
            Assert.That(sent.StandingOffset.Y, Is.EqualTo(expected.Y).Within(0.05f));
            Assert.That(sent.StandingOffset.Z, Is.EqualTo(expected.Z).Within(0.05f));
            Assert.That(sent.SatOnGroup, Is.EqualTo(UUID.Zero), "it is not seated");
            Assert.That(sent.SatOnPrim, Is.EqualTo(UUID.Zero));
            Assert.That(sent.AuthorityEpoch, Is.Not.EqualTo(0u), "an ordinary avatar crossing: it takes the next epoch");
            Assert.That(sent.LocomotionFlags & AgentLocomotionFlags.Crossing, Is.EqualTo(AgentLocomotionFlags.Crossing));
            Assert.That(m_wire.ObjectTaken, Is.True, "the region entered took the object");
            Assert.That(Neighbour.Scene.GetSceneObjectPart(Deck.UUID), Is.Not.Null, "the ride is in the region entered");
            Assert.That(Crossed(rider), Is.Not.Null, "and so is the rider");
            Assert.That(m_queue.Crossed, Has.Count.EqualTo(1), "its viewer was told to cross");
            Assert.That(rider.IsChildAgent, Is.True, "the region left keeps a child of it");
            Assert.That(rider.CrossingsStartedByPosition, Is.EqualTo(0), "the ride's own crossing started none of its own");
            Assert.That(rider.RideAlongInProgress, Is.Null, "and its part of the ride-along is over");
        }

        /// <summary>
        /// The place a rider is recorded at when the ride's own motion begins its crossing (ADR 0050 point 6 item 3). The crossing begins in the step's own sync of the ride's body, on the physics thread, before the same
        /// step's sync of the characters: what the scene has read of the rider then is the step before, which at 20 m/s is 0.33 m behind the deck. The place is read from the point of the deck the character follows, which
        /// is the place at the step of the deck.
        /// </summary>
        [TestCase(2f)]
        [TestCase(10f)]
        [TestCase(20f)]
        public void TheRidesOwnMotionBeginsTheCrossingAndTheRiderIsRecordedAtItsPlaceOnTheDeck(float speed)
        {
            Arrange();
            ScenePresence rider = Rider(east: 1f);
            Vector3 atRest = PlaceOn(Deck, rider.PhysicsActor.Position);
            Deck.TimeReceived = Util.GetLongTickCount();   // an object that has just been made does not wait out a region's rez time
            Drive(Deck, new Vector3(speed, 0f, 0f));

            for (int i = 0; i < 400 && Volatile.Read(ref m_begun) == 0; i++)
                Step();
            Assert.That(Volatile.Read(ref m_begun), Is.EqualTo(1), "the setup: the ride's own motion began its crossing");   // counted, not looked for: a crossing can be over between two steps
            Assert.That(SpinWait.SpinUntil(() => !Deck.InTransit, 60000), Is.True, "the crossing did not end");
            Assert.That(SpinWait.SpinUntil(() => !Scene.AvatarIsInTransit(rider.UUID), 60000), Is.True, "the rider's transit did not end");

            Assert.That(m_wire.Agents, Has.Count.EqualTo(1), "the rider went along");
            Vector3 sent = m_wire.Agents[0].StandingOffset;
            Assert.That(sent.X, Is.EqualTo(atRest.X).Within(0.05f), "its place on the deck is where it stood on it, not a step of the deck behind (" + speed + " m/s)");
            Assert.That(sent.Y, Is.EqualTo(atRest.Y).Within(0.05f));
            Assert.That(sent.Z, Is.EqualTo(atRest.Z).Within(0.05f));
        }

        [Test]
        public void ARiderOnARideThatReachedTheLineIsFoundByTheCrossing()
        {
            Arrange();
            ScenePresence rider = Rider(east: 1f);
            Shove(4f);

            Assert.That(rider.PhysicsActor.Position.X, Is.GreaterThan(256f), "the setup: 2 m outside the region");
            Assert.That(Collect(), Has.Count.EqualTo(1));
        }

        [Test]
        public void TheRideAndItsRidersAreSuspendedBeforeTheObjectIsSent()
        {
            Arrange();
            ScenePresence rider = Rider(east: 1f);
            Shove(4f);
            bool suspendedAtTheObject = false;
            m_wire.AtTheObject = () => suspendedAtTheObject = rider.PhysicsActor.IsSuspended;

            Cross();

            Assert.That(suspendedAtTheObject, Is.True, "nobody walks on a ride that is suspended, and nobody stands on one that has gone");
        }

        [Test]
        public void TwoRidersGoAlongAndTheOneRefusedByTheCopyDoesNotButCrossesByItsOwnPositionAndIsBounced()
        {
            MockClientAPI bannedClient = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene };
            Arrange(east => east.Band.landData.SetAccessEntry(bannedClient.AgentId, AccessList.Ban, default(DateTime)));
            ScenePresence allowed = Rider(east: 0f, north: -1.5f);
            ScenePresence refused = Rider(east: 1f, north: 1.5f, client: bannedClient);
            Shove(4f);

            Cross();

            Assert.That(m_wire.Order[0], Is.EqualTo("object"));
            Assert.That(m_wire.Agents, Has.Some.Matches<AgentData>(a => a.AgentID == allowed.UUID && a.StandingOnGroup == Deck.UUID), "the other rider goes with the ride");
            Assert.That(Crossed(allowed), Is.Not.Null);
            Assert.That(refused.IsChildAgent, Is.False, "the refused rider is still a root here");
            Assert.That(refused.PhysicsActor.IsSuspended, Is.False, "and its physics runs");
            Assert.That(Crossed(refused)?.IsChildAgent ?? true, Is.True, "it never became a root in the region entered");
        }

        [Test]
        public void ARiderTheGateRefusesAfterTheCopyAllowedIsLeftBehindInsideTheEdgeWithItsOwnVelocityDroppedAndTheRideArrivesWithTheOthers()
        {
            MockClientAPI bannedClient = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene };
            Arrange();
            ScenePresence allowed = Rider(east: 0f, north: -1.5f);
            ScenePresence refused = Rider(east: 1f, north: 1.5f, client: bannedClient);
            Drive(Deck, new Vector3(4f, 0f, 0f));
            Seconds(0.3f);
            Shove(3f);
            long now = 20000;
            Scene.AccessCopies.Clock = () => now;
            HoldTheNeighboursCopy();   // the copy says allowed
            Neighbour.Band.landData.SetAccessEntry(bannedClient.AgentId, AccessList.Ban, default(DateTime));   // and the ban is set after it: the push is held back

            Cross();

            Assert.That(m_wire.Agents, Has.Some.Matches<AgentData>(a => a.AgentID == refused.UUID), "the copy allowed it, so it went");
            Assert.That(Crossed(allowed), Is.Not.Null, "the ride arrived with the other rider");
            Assert.That(Neighbour.Scene.GetSceneObjectPart(Deck.UUID), Is.Not.Null);
            Assert.That(refused.IsChildAgent, Is.False, "the refused rider is a root here");
            Assert.That(refused.PhysicsActor.IsSuspended, Is.False, "resumed");
            Assert.That(refused.PhysicsActor.Position.X, Is.LessThan(256f), "put back inside the edge, where it stood");
            Assert.That(refused.PhysicsActor.Position.X, Is.GreaterThan(254f));
            Step(2);
            Assert.That(new Vector2(refused.PhysicsActor.CrossingOwnVelocity.X, refused.PhysicsActor.CrossingOwnVelocity.Y).Length(), Is.LessThan(0.2f), "its own velocity dropped: a move back is not a motion");
            Assert.That(Scene.RideRefusals.IsRefused(refused.UUID, Neighbour.Handle), Is.True, "the region left remembers the refusal");
            now += AccessCopy.RefusalMemorySeconds * 1000L;
            Assert.That(Scene.RideRefusals.IsRefused(refused.UUID, Neighbour.Handle), Is.False, "for ten seconds");
        }

        [Test]
        public void ARiderTheGateRefusesWhoStoodInsideTheRegionKeepsItsPlaceAndItsOwnVelocity()
        {
            MockClientAPI bannedClient = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene };
            Arrange();
            ScenePresence refused = Rider(east: -1.5f, client: bannedClient);
            Drive(Deck, new Vector3(4f, 0f, 0f));
            Seconds(0.3f);
            Shove(3f);
            float where = refused.PhysicsActor.Position.X;
            Assert.That(where, Is.LessThan(256f), "the setup: it stands inside the region");
            Neighbour.Band.landData.SetAccessEntry(bannedClient.AgentId, AccessList.Ban, default(DateTime));

            Cross();

            Assert.That(refused.PhysicsActor.IsSuspended, Is.False);
            Assert.That(refused.PhysicsActor.Position.X, Is.EqualTo(where).Within(0.05f), "left where it stood: nothing moved it");
            Assert.That(Scene.RideRefusals.IsRefused(refused.UUID, Neighbour.Handle), Is.True);
        }

        // ---- the refusals of the ride

        [Test]
        public void ARideTheRegionEnteredRefusesSendsNoRiderMessageAndRestoresTheRideAndItsRidersTogether()
        {
            Arrange();
            ScenePresence rider = Rider(east: 1f);
            Shove(4f);
            Vector3 before = rider.PhysicsActor.Position - RootAt;
            m_wire.RefuseObject = true;

            Cross();
            Step(2);

            Assert.That(m_wire.Order, Is.EqualTo(new[] { "object" }), "no rider's message is sent: each waits for the object's result");
            Assert.That(RootAt.X, Is.LessThan(256f), "the ride is put back inside");
            Vector3 after = rider.PhysicsActor.Position - RootAt;
            Assert.That(after.X, Is.EqualTo(before.X).Within(0.1f), "and the rider is where it was on it");
            Assert.That(after.Y, Is.EqualTo(before.Y).Within(0.1f));
            Assert.That(rider.PhysicsActor.IsSuspended, Is.False, "resumed");
            Assert.That(rider.RideAlongInProgress, Is.Null);
            Assert.That(rider.IsChildAgent, Is.False);
            Assert.That(rider.CrossingsStartedByPosition, Is.EqualTo(0));
        }

        [Test]
        public void TheRegionEnteredBeingDownAtTheObjectRestoresTheRideAndItsRidersAndEveryRidersTransitEnds()
        {
            Arrange();
            ScenePresence rider = Rider(east: 1f);
            ScenePresence other = Rider(east: 0f, north: -1.5f);
            Shove(4f);
            Vector3 before = rider.PhysicsActor.Position - RootAt;
            m_wire.RefuseObject = true;   // the call to the region entered finds no one there: the interregion layer answers false, as it does for a neighbour that is down

            Cross();   // the ride's crossing and every rider's transit end
            Step(2);

            Assert.That(m_wire.Agents, Is.Empty, "no rider's message is sent");
            Assert.That(Neighbour.Scene.GetSceneObjectPart(Deck.UUID), Is.Null);
            Assert.That(RootAt.X, Is.LessThan(256f), "the ride is put back inside");
            Vector3 after = rider.PhysicsActor.Position - RootAt;
            Assert.That(after.X, Is.EqualTo(before.X).Within(0.1f), "its rider is where it was on it");
            foreach (ScenePresence each in new[] { rider, other })
            {
                Assert.That(each.PhysicsActor.IsSuspended, Is.False, "resumed");
                Assert.That(each.RideAlongInProgress, Is.Null, "and the lock is gone");
                Assert.That(each.IsChildAgent, Is.False);
            }
        }

        [Test]
        public void TheObjectsCallToTheRegionEnteredThrowingFreesEveryRiderAndSendsNoRiderMessage()
        {
            Arrange();
            ScenePresence rider = Rider(east: 1f);
            ScenePresence other = Rider(east: 0f, north: -1.5f);
            Shove(4f);
            m_wire.ObjectThrows = true;   // an exception out of the call itself, not an answer

            Cross();
            Step(2);

            Assert.That(m_wire.Agents, Is.Empty, "no rider's message is sent");
            foreach (ScenePresence each in new[] { rider, other })
            {
                Assert.That(each.PhysicsActor.IsSuspended, Is.False, "resumed");
                Assert.That(each.RideAlongInProgress, Is.Null, "and the lock is gone");
                Assert.That(each.IsChildAgent, Is.False);
            }
        }

        [Test]
        public void TwoStandingAndTwoSeatedRidersOneStandingRefusedByTheCopyAndOneSeatedWithoutAccessRefuseTheObjectAndNoStandingRidersCrossingStarts()
        {
            UUID refusedSitter = UUID.Random();
            MockClientAPI bannedClient = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene };
            Arrange(east =>
            {
                east.Blacklist(refusedSitter);   // under StrictAccessControl the region entered turns the object away for a sitter it would not let in
                east.Band.landData.SetAccessEntry(bannedClient.AgentId, AccessList.Ban, default(DateTime));
            });
            ScenePresence allowed = Rider(east: 0f, north: -1.5f);
            ScenePresence banned = Rider(east: 1f, north: 1.5f, client: bannedClient);
            foreach (UUID id in new[] { UUID.Random(), refusedSitter })
            {
                ScenePresence sitter = ControlsTestKit.Present(Scene, new MockClientAPI { AgentId = id, SessionId = UUID.Random(), Scene = Scene }, child: false);
                Establish(sitter);
                Deck.AddSeatedAvatar(Deck.RootPart.UUID, sitter, false);
            }
            Shove(4f);

            Cross();
            Step(2);

            Assert.That(m_wire.Agents, Is.Empty, "no standing rider's crossing starts, and the banned one was not taken");
            Assert.That(Neighbour.Scene.GetSceneObjectPart(Deck.UUID), Is.Null, "the ride was refused");
            Assert.That(allowed.PhysicsActor.IsSuspended, Is.False, "the rider that was taken is resumed with the ride");
            Assert.That(allowed.RideAlongInProgress, Is.Null);
            Assert.That(banned.PhysicsActor.IsSuspended, Is.False);
            Assert.That(RootAt.X, Is.LessThan(256f));
        }

        [Test]
        public void ARideRefusedBeforeItIsSentBecauseASitterCannotLeaveMovesItsRidersByItsDisplacementAndStartsNoRiderCrossing()
        {
            Arrange();
            ScenePresence rider = Rider(east: 1f);
            ScenePresence sitter = ControlsTestKit.Present(Scene, new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene }, child: false);
            sitter.AgentInRegion = AgentInRegionFlags.None;   // not yet established here: it cannot leave
            Deck.AddSeatedAvatar(Deck.RootPart.UUID, sitter, false);
            Shove(4f);
            Vector3 before = rider.PhysicsActor.Position - RootAt;

            Deck.SetAbsolutePosition(RootAt, false);
            Step(2);

            Assert.That(m_begun, Is.EqualTo(0), "nothing was suspended: no transit began");
            Assert.That(Deck.ForcedBackCount, Is.EqualTo(1));
            Assert.That(RootAt.X, Is.LessThan(256f), "the ride is put back inside");
            Vector3 after = rider.PhysicsActor.Position - RootAt;
            Assert.That(after.X, Is.EqualTo(before.X).Within(0.1f), "its riders by the same displacement");
            Assert.That(rider.PhysicsActor.IsSuspended, Is.False);
            Assert.That(m_wire.Order, Is.Empty, "no rider's crossing starts");
        }

        [Test]
        public void ARideRefusedBeforeItIsSentBecauseNoRegionIsThereMovesItsRidersByItsDisplacement()
        {
            Arrange();
            ScenePresence rider = Rider(east: 1f);
            Shove(4f, north: true);   // over the north line, where no region is
            Vector3 north = RootAt;
            Shove(0f);
            JoltPrim body = Deck.RootPart.PhysActor;
            body.Position = new Vector3(253f, 257f, DeckTop);
            rider.PhysicsActor.Position = new Vector3(254f, 257f, DeckTop + 1.25f);
            Step(2);
            Vector3 before = rider.PhysicsActor.Position - RootAt;

            Deck.SetAbsolutePosition(RootAt, false);
            Step(2);

            Assert.That(Deck.ForcedBackCount, Is.EqualTo(1));
            Assert.That(RootAt.Y, Is.LessThan(256f), "put back inside");
            Vector3 after = rider.PhysicsActor.Position - RootAt;
            Assert.That(after.X, Is.EqualTo(before.X).Within(0.1f));
            Assert.That(after.Y, Is.EqualTo(before.Y).Within(0.1f));
            Assert.That(m_begun, Is.EqualTo(0));
        }

        [Test]
        public void ARideThatIsToBeReturnedAtTheEdgeMovesItsRidersByItsDisplacement()
        {
            Arrange();
            ScenePresence rider = Rider(east: 1f);
            Deck.RootPart.AddFlag(PrimFlags.ReturnAtEdge);
            Shove(4f);
            Vector3 before = rider.PhysicsActor.Position - RootAt;

            Deck.SetAbsolutePosition(RootAt, false);
            Step(2);

            Assert.That(Deck.ForcedBackCount, Is.EqualTo(1));
            Assert.That(RootAt.X, Is.LessThan(256f));
            Assert.That((rider.PhysicsActor.Position - RootAt).X, Is.EqualTo(before.X).Within(0.1f));
            Assert.That(m_begun, Is.EqualTo(0));
        }

        [Test]
        public void ASitterTheRegionEnteredWouldRefuseRefusesTheObjectAndNoStandingRidersCrossingStarts()
        {
            UUID sitterId = UUID.Random();
            Arrange(east => east.Blacklist(sitterId));   // under StrictAccessControl the region entered turns the object away for a sitter it would not let in
            ScenePresence rider = Rider(east: 1f);
            ScenePresence sitter = ControlsTestKit.Present(Scene, new MockClientAPI { AgentId = sitterId, SessionId = UUID.Random(), Scene = Scene }, child: false);
            Establish(sitter);
            Deck.AddSeatedAvatar(Deck.RootPart.UUID, sitter, false);
            Shove(4f);

            Cross();
            Step(2);

            Assert.That(m_wire.Agents, Is.Empty, "no rider's crossing starts");
            Assert.That(Neighbour.Scene.GetSceneObjectPart(Deck.UUID), Is.Null, "the ride was refused");
            Assert.That(rider.PhysicsActor.IsSuspended, Is.False);
            Assert.That(RootAt.X, Is.LessThan(256f));
        }

        // ---- who is not taken

        [Test]
        public void ARiderAlreadyInATransitOfItsOwnIsNotTakenAndTheRideDoesNotWaitForIt()
        {
            Arrange();
            ScenePresence rider = Rider(east: 1f);
            ScenePresence other = Rider(east: 0f, north: -1.5f);
            Shove(4f);
            ControlsTestKit.PutInTransit(Scene, rider.UUID);

            Deck.TimeReceived = Util.GetLongTickCount();
            Deck.SetAbsolutePosition(RootAt, false);
            Assert.That(SpinWait.SpinUntil(() => !Deck.InTransit, 60000), Is.True);
            Assert.That(SpinWait.SpinUntil(() => !Scene.AvatarIsInTransit(other.UUID), 60000), Is.True);

            Assert.That(m_wire.Agents, Has.None.Matches<AgentData>(a => a.AgentID == rider.UUID), "the first transit wins: the ride sends no message for it");
            Assert.That(rider.PhysicsActor.IsSuspended, Is.False, "and does not suspend it");
            Assert.That(Neighbour.Scene.GetSceneObjectPart(Deck.UUID), Is.Not.Null, "the ride went on");
            Assert.That(Crossed(other), Is.Not.Null, "with the other rider");
        }

        /// <summary>
        /// A rider recorded and suspended with its ride whose own transit (a teleport, say) begins before the ride's riders are begun is let go of by the ride: but the character is that other transit's
        /// now, and neither the ride's letting go nor the ride's own end resumes it; that transit's end does.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void ARiderWhoseOwnTransitBeginsAfterItWasRecordedIsLetGoWithoutBeingResumedByTheRide(bool objectRefused)
        {
            Arrange();
            ScenePresence rider = Rider(east: 1f);
            Shove(4f);
            Scene.EventManager.OnGroupBeginInTransit += group => ControlsTestKit.PutInTransit(Scene, rider.UUID);   // the ride's riders are recorded and suspended; its own transit begins before they are begun
            m_wire.RefuseObject = objectRefused;

            Deck.TimeReceived = Util.GetLongTickCount();
            Deck.SetAbsolutePosition(RootAt, false);
            Assert.That(SpinWait.SpinUntil(() => !Deck.InTransit, 60000), Is.True, "the crossing did not end");
            Step(3);

            Assert.That(m_wire.Agents, Has.None.Matches<AgentData>(a => a.AgentID == rider.UUID), "the ride sends no message for it: its transit is another's");
            Assert.That(rider.PhysicsActor.IsSuspended, Is.True, "the character is the other transit's: it is not resumed by the ride's letting go, nor by the ride's end (" + (objectRefused ? "refused" : "taken") + ")");
            Assert.That(rider.RideAlongInProgress, Is.Null, "and its part of the ride-along is over");
        }

        [Test]
        public void TowardsARegionWithNoCopyNobodyRidesAlongAndTheRideCrossesAsIn10_0()
        {
            Arrange();
            ScenePresence rider = Rider(east: 1f);
            Shove(4f);
            Scene.AccessCopies.Drop(Neighbour.Handle);   // a neighbour of the previous minor has no /region2/access: nothing is held of it

            Deck.TimeReceived = Util.GetLongTickCount();
            Deck.SetAbsolutePosition(RootAt, false);
            Assert.That(SpinWait.SpinUntil(() => !Deck.InTransit, 60000), Is.True);

            Assert.That(m_wire.Order, Is.EqualTo(new[] { "object" }), "the ride crosses alone");
            Assert.That(rider.PhysicsActor.IsSuspended, Is.False);
            Assert.That(rider.RideAlongInProgress, Is.Null);
            Assert.That(m_wire.ObjectTaken, Is.True, "the region entered took the object");
            Assert.That(Neighbour.Scene.GetSceneObjectPart(Deck.UUID), Is.Not.Null);
        }

        // ---- the rider outside when its permission ends

        [Test]
        public void ABanPushedWhileTheRiderIsOutsideEndsTheRideAlongInThatStepAndItCrossesByItsOwnPosition()
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene };
            Arrange();
            ScenePresence rider = StandOnTheDeck(1f, 0f, client);
            m_riders.Add(rider);
            Shove(4f);
            rider.Update();
            Assert.That(rider.CrossingsStartedByPosition, Is.EqualTo(0), "the setup: 2 m outside and allowed, it starts none");

            Neighbour.Band.landData.SetAccessEntry(client.AgentId, AccessList.Ban, default(DateTime));
            Scene.AccessCopies.Set(Neighbour.Handle, Neighbour.Scene.BuildAccessSnapshot(-1, 0, sequence: 2));   // the push arrives
            rider.Update();

            Assert.That(rider.RideAlongEnded, Is.True);
            Assert.That(rider.CrossingsStartedByPosition, Is.EqualTo(1), "its own position rule applies from that step");
        }

        [Test]
        public void ACopyThatExpiresWhileTheRiderIsOutsideEndsTheRideAlongInThatStep()
        {
            Arrange();
            ScenePresence rider = Rider(east: 1f);
            long now = 20000;
            Scene.AccessCopies.Clock = () => now;
            HoldTheNeighboursCopy();
            Shove(4f);
            rider.Update();
            Assert.That(rider.CrossingsStartedByPosition, Is.EqualTo(0), "the setup");

            now += AccessCopy.ExpirySeconds * 1000L + 1;
            rider.Update();

            Assert.That(rider.CrossingsStartedByPosition, Is.EqualTo(1), "no copy is refused");
        }
    }
}
