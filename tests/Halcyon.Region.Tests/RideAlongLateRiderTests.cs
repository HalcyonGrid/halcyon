using System;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Physics;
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
    /// A rider whose viewer is late goes with its ride (ADR 0050 point 12, handoff brief 63d-c stage C7): a provisional root (ADR 0045) whose crossing is committed, and a held standing avatar (ADR 0048 point 3), on a ride
    /// that crosses on, go with it by the call of ADR 0048 point 12 right after the object, with the ride's fields (45 to 48) in the state, are put on the ride in the region entered and held there; one whose crossing is
    /// not committed stays, kept inside; an entry the region entered does not take leaves the avatar as ADR 0048 leaves a held avatar that is not taken, and the ride arrives all the same. Two real regions in one process
    /// joined by the local comms, real characters, the physics stepped by the test.
    /// </summary>
    [TestFixture]
    public class RideAlongLateRiderTests : RideAlongRig
    {
        private LocalInterregionComms m_local;
        private RideAlongDepartureTests.Wire m_wire;
        private RecordingEventQueue m_queue;
        private bool m_committed;
        private readonly List<HeldRiderEntry> m_entries = new List<HeldRiderEntry>();
        private readonly List<ScenePresence> m_riders = new List<ScenePresence>();
        private Func<SimpleRegionInfo, HeldRiderEntry, Task<HeldAvatarReply>> m_inner;
        private uint m_neighbourFrame = 1;
        private long m_neighbourClock = 1000000;

        [SetUp]
        public void SetUpTheCrossing()
        {
            m_riders.Clear();
            m_entries.Clear();
            m_committed = true;
            m_inner = null;
            m_neighbourFrame = 1;
            m_neighbourClock = 1000000;
        }

        /// <summary>The two regions joined, the deck made: its root at 253, 8 m long (249 to 257), shoved over the line by <see cref="Shove"/>.</summary>
        private void Arrange()
        {
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new SerializationEngine());
            WithNeighbourToTheEast();
            MakeTheDeck();

            m_local = new LocalInterregionComms();
            m_local.Init(Scene);
            m_local.Init(Neighbour.Scene);
            m_wire = new RideAlongDepartureTests.Wire(m_local);
            Scene.SetInterregionCommsForTest(m_wire);
            Neighbour.Scene.SetInterregionCommsForTest(m_local);
            ((TestCommunicationsManager)Neighbour.Scene.CommsManager).Profiles.Set(Deck.OwnerID, 0);
            Neighbour.Scene.m_physicalPrim = true;
            Neighbour.Scene.m_strictAccessControl = false;
            ((JoltScene)Neighbour.Scene.PhysicsScene).CharacterClock = () => (ulong)Interlocked.Read(ref m_neighbourClock);

            // the region entered knows the region left as a neighbour, holds its copy, and makes the stand-in of a held avatar the test way
            SimpleRegionInfo west = new SimpleRegionInfo(1000, 1000, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1");
            Neighbour.Scene.SurroundingRegions.Registered = new RegisteredRegions(() => new List<SimpleRegionInfo> { west });
            Neighbour.Scene.AccessCopies.Set(Holder.Handle, Scene.BuildAccessSnapshot(1, 0));
            Neighbour.Scene.HeldPresenceFactory = (entry, standIn) => PresentStandIn(Neighbour.Scene, standIn, entry);

            m_queue = new RecordingEventQueue();
            Scene.RegisterModuleInterface<IEventQueue>(m_queue);
            Scene.RiderQuerySender = (handle, agent, session, hops) => Task.FromResult((200, m_committed ? RiderAnswer.NotHere.ToBody() : RiderAnswer.HeldHere.ToBody()));
            Scene.HeldAvatarSender = (target, entry) =>
            {
                lock (m_entries)
                    m_entries.Add(entry);
                lock (m_wire.Order)
                    m_wire.Order.Add("held " + entry.AgentId);
                return m_inner != null ? m_inner(target, entry) : m_local.SendHeldAvatar(target, entry);
            };
        }

        private static ScenePresence PresentStandIn(Scene scene, HeldClient standIn, HeldRiderEntry entry)
        {
            ScenePresence presence = new ScenePresence(scene, 256f, standIn) { UUID = entry.AgentId, LocalId = 1000u + (uint)Random.Shared.Next(0, 100000), IsChildAgent = true };
            typeof(ScenePresence).GetField("m_sceneView", BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(presence, new Halcyon.Region.CoreModules.Agent.SceneView.SceneView(presence, false));
            typeof(ScenePresence).GetField("m_connection", BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(presence, new Halcyon.Region.Framework.Connection.AvatarConnection(entry.Circuit, Halcyon.Region.Framework.Connection.EstablishedBy.ChildAgent));
            scene.SceneContents.AddScenePresence(presence);
            return presence;
        }

        private void StepNeighbour(int frames)
        {
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                ((JoltScene)Neighbour.Scene.PhysicsScene).QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(physics =>
                {
                    for (int i = 0; i < frames; i++)
                    {
                        Interlocked.Add(ref m_neighbourClock, JoltScene.TIMESTEP);
                        physics.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, m_neighbourFrame++, false);
                    }
                    done.Set();
                }));
                Assert.That(done.Wait(30000), Is.True, "the neighbour's physics steps did not run");
            }
        }

        /// <summary>A provisional root of this region that stands on the deck: the crossing of a viewer that has not arrived, accepted with the ride's fields (ADR 0050 point 6).</summary>
        private ScenePresence ProvisionalOnTheDeck(float east, float north = 0f)
        {
            Vector3 world = new Vector3(253f + east, Y + north, DeckTop + 1.25f);
            Vector3 place = PlaceOn(Deck, world);
            ScenePresence rider = Arrive(Deck.UUID, place, world);
            Assert.That(rider.IsProvisionalRoot, Is.True, "the setup: a provisional root");
            Seconds(1.5f);
            rider.UpdateRide();
            Assert.That(rider.RidingGroupId, Is.EqualTo(Deck.UUID), "the setup: it stands on the deck and rides it");
            m_riders.Add(rider);
            return rider;
        }

        /// <summary>A held standing avatar that stands on the deck: an avatar on foot that came in as a held avatar with its ride's fields, so that it stands on the ride here.</summary>
        private ScenePresence HeldOnTheDeck(float east, float north = 0f)
        {
            Vector3 world = new Vector3(253f + east, Y + north, DeckTop + 1.25f);
            Presence = ControlsTestKit.Present(Scene, Client, child: true);
            Presence.RideClock = Scene.GetScenePresence(Client.AgentId).RideClock;
            AgentData update = ControlsTestKit.CrossingUpdate(Client.AgentId, 999UL << 40 | 1000UL << 8, 3);
            update.Position = world;
            update.Velocity = Vector3.Zero;
            update.AgentDataCreatedOn = 1000000UL;
            update.Size = new Vector3(0f, 0f, 1.56f);
            update.SerializedAttachments = null;
            update.StandingOnGroup = Deck.UUID;
            update.StandingOffset = PlaceOn(Deck, world);
            Presence.CrossingClock = () => 1000000UL;
            Assert.That(Scene.IncomingChildAgentDataUpdate2(update, standingEntry: true), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(Presence.IsHeld, Is.True, "the setup: a held avatar");
            Assert.That(Presence.PhysicsActor, Is.Not.Null);
            Seconds(1.5f);
            Presence.UpdateRide();
            Assert.That(Presence.RidingGroupId, Is.EqualTo(Deck.UUID), "the setup: it stands on the deck and rides it");
            m_riders.Add(Presence);
            return Presence;
        }

        private void Shove(float metres)
        {
            Vector3 by = new Vector3(metres, 0f, 0f);
            JoltPrim body = Deck.RootPart.PhysActor;
            body.Position = body.Position + by;
            foreach (ScenePresence rider in m_riders)
                rider.PhysicsActor.Position = rider.PhysicsActor.Position + by;
            Step(2);
        }

        private Vector3 RootAt { get { return Deck.RootPart.PhysActor.Position; } }

        private void Cross()
        {
            Deck.TimeReceived = Util.GetLongTickCount();
            Deck.SetAbsolutePosition(RootAt, false);
            Assert.That(SpinWait.SpinUntil(() => !Deck.InTransit, 60000), Is.True, "the crossing did not end");
        }

        private ScenePresence Crossed(ScenePresence rider)
        {
            return Neighbour.Scene.GetScenePresence(rider.UUID);
        }

        private SceneObjectGroup DeckThere { get { return Neighbour.Scene.GetSceneObjectPart(Deck.UUID)?.ParentGroup; } }

        // ---- a rider that goes with the ride

        [TestCase(true, 1f)]
        [TestCase(false, 1f)]
        [TestCase(true, -3.5f)]
        public void ARiderWhoseViewerIsLateGoesWithTheRideByTheCallOfAnAvatarOnFootRightAfterTheObjectWithTheRideFieldsAndIsHeldOnTheRideThere(bool provisional, float east)
        {
            Arrange();
            ScenePresence rider = provisional ? ProvisionalOnTheDeck(east) : HeldOnTheDeck(east);
            Drive(Deck, new Vector3(4f, 0f, 0f));
            Seconds(0.3f);
            Shove(2.8f);
            Vector3 place = PlaceOn(Deck, rider.PhysicsActor.Position);
            Vector3 floor = rider.PhysicsActor.CrossingFloorVelocity;
            bool suspendedAtTheObject = false;
            m_wire.AtTheObject = () => suspendedAtTheObject = rider.PhysicsActor.IsSuspended;

            Cross();

            Assert.That(suspendedAtTheObject, Is.True, "suspended with the ride, in the same step");
            Assert.That(m_wire.Order, Is.EqualTo(new[] { "object", "held " + rider.UUID }), "the object first, then the avatar by the held avatar's call: no avatar transit, no avatar update");
            Assert.That(m_wire.Agents, Is.Empty);
            HeldRiderEntry entry = m_entries[0];
            Assert.That(entry.SeatPart, Is.EqualTo(UUID.Zero), "an avatar on foot: no seat");
            Assert.That(entry.State.StandingOnGroup, Is.EqualTo(Deck.UUID), "field 45");
            Assert.That(entry.State.StandingOffset.X, Is.EqualTo(place.X).Within(0.1f), "field 46");
            Assert.That(entry.State.StandingOffset.Y, Is.EqualTo(place.Y).Within(0.1f));
            Assert.That(entry.State.StandingOffset.Z, Is.EqualTo(place.Z).Within(0.1f));
            Assert.That(entry.State.FloorVelocity.X, Is.GreaterThan(1f).And.EqualTo(floor.X).Within(0.6f), "field 48: what the floor under its feet moved at");
            Assert.That(entry.State.Velocity.X, Is.GreaterThan(1f), "the velocity it had");

            ScenePresence there = Crossed(rider);
            Assert.That(there, Is.Not.Null);
            Assert.That(there.IsHeld, Is.True, "held in the region entered");
            Assert.That(there.IsChildAgent, Is.False);
            Assert.That(DeckThere, Is.Not.Null, "the ride is there");
            Assert.That(there.RidingGroupId, Is.EqualTo(Deck.UUID), "and rides it");
            Vector3 expected = DeckThere.RootPart.PhysActor.Position + place * DeckThere.RootPart.PhysActor.Rotation;
            Assert.That(there.PhysicsActor.Position.X, Is.EqualTo(expected.X).Within(0.1f), "put on the ride where it stood on it");
            Assert.That(there.PhysicsActor.Position.Y, Is.EqualTo(expected.Y).Within(0.1f));
            Assert.That(rider.PassedOn || (rider.IsHeld == false && rider.IsChildAgent), Is.True, "this region keeps the viewer's circuit and a pointer, not a root");
            Assert.That(rider.RideAlongInProgress, Is.Null, "its part of the ride-along is over");

            // held there: the region does not clamp it inside while its ride keeps it within the reach, and it goes on standing on the ride
            for (int i = 0; i < 5; i++)
            {
                StepNeighbour(6);
                there.Update();
            }
            Assert.That(there.RidingGroupId, Is.EqualTo(Deck.UUID), "still riding");
            Vector3 now = DeckThere.RootPart.PhysActor.Position + place * DeckThere.RootPart.PhysActor.Rotation;
            Assert.That(there.PhysicsActor.Position.X, Is.EqualTo(now.X).Within(0.5f), "held where it stands on the ride, not put inside the region");
            Assert.That(there.PhysicsActor.Position.Y, Is.EqualTo(now.Y).Within(0.5f));
        }

        // ---- a rider that does not

        [Test]
        public void AProvisionalRootWhoseCrossingIsNotCommittedStaysKeptInsideAndTheRideArrives()
        {
            Arrange();
            m_committed = false;
            ScenePresence rider = ProvisionalOnTheDeck(1f);
            Shove(3.5f);

            Cross();

            Assert.That(m_entries, Is.Empty, "the region left may still take the avatar back: nothing is sent");
            Assert.That(DeckThere, Is.Not.Null, "the ride arrived");
            Assert.That(Crossed(rider)?.IsHeld ?? false, Is.False);
            Assert.That(rider.IsProvisionalRoot, Is.True, "it is still here");
            Assert.That(rider.PassedOn, Is.False);
            Assert.That(rider.PhysicsActor, Is.Not.Null);
            Assert.That(rider.PhysicsActor.IsSuspended, Is.False, "resumed");
            Step(3);
            rider.Update();
            Assert.That(rider.PhysicsActor.Position.X, Is.LessThan(256f), "kept inside");
            Assert.That(rider.RideAlongInProgress, Is.Null);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AnEntryTheRegionEnteredDoesNotTakeLeavesTheRiderAsAHeldAvatarThatIsNotTakenIsAndTheRideArrives(bool provisional)
        {
            Arrange();
            ScenePresence rider = provisional ? ProvisionalOnTheDeck(1f) : HeldOnTheDeck(1f);
            Shove(3.5f);
            m_inner = (target, entry) => Task.FromResult(new HeldAvatarReply { Status = 503 });

            Cross();

            Assert.That(m_entries, Has.Count.EqualTo(1), "it was offered");
            Assert.That(DeckThere, Is.Not.Null, "the ride arrived all the same");
            Assert.That(Crossed(rider)?.IsHeld ?? false, Is.False, "nothing is held there");
            Assert.That(rider.PassedOn, Is.False, "and nothing was passed on");
            Assert.That(provisional ? rider.IsProvisionalRoot : rider.IsHeld, Is.True, "it is what it was");
            Assert.That(rider.PhysicsActor, Is.Not.Null);
            Assert.That(rider.PhysicsActor.IsSuspended, Is.False, "resumed");
            Step(3);
            rider.Update();
            Assert.That(rider.PhysicsActor.Position.X, Is.LessThan(256f), "kept inside");
            Assert.That(rider.RideAlongInProgress, Is.Null);
        }

        [Test]
        public void ARideTheRegionEnteredRefusesTakesNoLateRiderWithItAndRestoresThemTogether()
        {
            Arrange();
            ScenePresence rider = HeldOnTheDeck(1f);
            Shove(3.5f);
            m_wire.RefuseObject = true;

            Cross();
            Step(2);

            Assert.That(m_entries, Is.Empty, "no avatar is sent after an object that was not taken");
            Assert.That(RootAt.X, Is.LessThan(256f), "the ride is put back inside");
            Assert.That(rider.PhysicsActor.IsSuspended, Is.False, "and the rider resumed with it");
            Assert.That(rider.IsHeld, Is.True);
        }
    }
}
