using System;
using System.IO;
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
    /// The mark "seated by a script" crosses with the avatar (ADR scripting/0008 point 9): bit 2 of the presence flags that <c>AgentPutMessage</c> member 37 already carries. A region of 10.0.x tests bits 0 and 1
    /// only and writes the field again from zero, so it ignores the mark and drops it when the avatar crosses on (ADR 0047 point 3: every older reader's handling of a new value of an existing field was checked and is safe).
    /// The flags of the prims travel with the object in its server flags (<c>SitFlagsStorageTests</c>).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class SitFlagsCrossingTests
    {
        private const ulong Left = 1000UL << 40 | 1001UL << 8;
        private static readonly UUID SeatId = UUID.Random();
        private Scene _leaving;
        private Scene _entered;
        private MockClientAPI _arrivedClient;

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            _leaving = SceneHelper.CreateFullScene(0, 1000, 1000);
            _entered = SceneHelper.CreateFullScene(0, 1001, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_leaving);
            SceneHelper.TearDownScene(_entered);
        }

        private static SceneObjectPart Seat(Scene scene, int flags, UUID? id = null, Vector3? at = null)
        {
            SceneObjectPart part = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), at ?? new Vector3(100f, 128f, 25f), Quaternion.Identity, Vector3.Zero, false)
            {
                Name = "vehicle", UUID = id ?? SeatId, LocalId = id == null ? 4242 : (uint)Random.Shared.Next(5000, 900000),
            };
            scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            part.SetSitTarget(true, new Vector3(0f, 0f, 0.5f), Quaternion.Identity, false);
            part.SetSitFlags(flags);
            return part;
        }

        private ScenePresence Rider(bool byScript, bool seated = true)
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = _leaving };
            ScenePresence presence = ControlsTestKit.Present(_leaving, client, child: false);
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            presence.AbsolutePosition = new Vector3(100f, 128f, 30f);
            presence.AddToPhysicalScene(false);
            if (seated)
            {
                SceneObjectPart seat = Seat(_leaving, flags: 0x4);   // allow-unsit off, scripted-only
                if (byScript)
                    Assert.That(presence.SitByScript(seat), Is.SameAs(seat), "the setup");
                else
                {
                    seat.SetSitFlags(0);
                    presence.HandleAgentRequestSit(client, client.AgentId, seat.UUID, Vector3.Zero);
                }
            }
            return presence;
        }

        /// <summary>What the region left writes for the crossing, as the region entered reads it (the message is written and read again).</summary>
        private static AgentData Crossing(ScenePresence leaving, Action<AgentData> as10x0 = null)
        {
            AgentData update = ControlsTestKit.CrossingUpdate(leaving.UUID, Left, 3);
            leaving.CopyToForRootAgent(update);
            as10x0?.Invoke(update);
            using MemoryStream stream = new MemoryStream();
            ProtoBuf.Serializer.Serialize(stream, AgentPutMessage.FromAgentData(update));
            stream.Position = 0;
            return ProtoBuf.Serializer.Deserialize<AgentPutMessage>(stream).ToAgentData();
        }

        private ScenePresence Enter(AgentData update, int flagsOfTheSeatThere = 0)
        {
            if (update.SatOnPrim != UUID.Zero)
                Seat(_entered, flagsOfTheSeatThere);   // the object came with the avatar
            MockClientAPI client = _arrivedClient = new MockClientAPI { AgentId = update.AgentID, Scene = _entered };
            ScenePresence presence = ControlsTestKit.Present(_entered, client, child: true);
            update.AgentDataCreatedOn = 1_000_000UL;
            presence.CrossingClock = () => 1_000_000UL;
            Assert.That(_entered.IncomingChildAgentDataUpdate2(update), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            if (update.SatOnPrim == UUID.Zero)
                presence.MakeRootAgent(presence.AbsolutePosition);
            else
            {
                // a seated avatar is held at the acceptance (ADR 0048): the seat is made again then, and the viewer's arrival takes the avatar over
                Assert.That(presence.IsHeld, Is.True, "the setup");
                client.RaiseCompleteMovement();
            }
            return presence;
        }

        private static void StandKey(ScenePresence presence)
        {
            presence.HandleAgentUpdate(presence.ControllingClient, new AgentUpdateArgs
            {
                AgentID = presence.UUID, BodyRotation = Quaternion.Identity, HeadRotation = Quaternion.Identity, ControlFlags = (uint)AgentManager.ControlFlags.AGENT_CONTROL_STAND_UP,
                Far = 64f, CameraAtAxis = Vector3.UnitX, CameraLeftAxis = Vector3.UnitY, CameraUpAxis = Vector3.UnitZ,
            });
        }

        [Test]
        public void TheMarkIsBitTwoOfThePresenceFlagsAndTheTwoOldBitsAreWhereTheyWere()
        {
            Assert.That((int)PresenceFlags.DebugCrossings, Is.EqualTo(1));
            Assert.That((int)PresenceFlags.LimitNeighbors, Is.EqualTo(2));
            Assert.That((int)PresenceFlags.SeatedByScript, Is.EqualTo(4));
        }

        [Test]
        public void AnAvatarSeatedByAScriptWritesTheMarkAndOthersWriteTheFlagsAsBefore()
        {
            Assert.That(Crossing(Rider(byScript: true)).PresenceFlags & (ulong)PresenceFlags.SeatedByScript, Is.EqualTo((ulong)PresenceFlags.SeatedByScript));
            Assert.That(Crossing(Rider(byScript: false)).PresenceFlags, Is.EqualTo(0UL), "a viewer's sit: the field is what a 10.0.x region writes");
            Assert.That(Crossing(Rider(byScript: false, seated: false)).PresenceFlags, Is.EqualTo(0UL), "an avatar on foot too");
        }

        [Test]
        public void TheMarkIsRestoredWhenTheRegionEnteredSeatsTheArrivingAvatarAgainAndThenTheHoldApplies()
        {
            ScenePresence arrived = Enter(Crossing(Rider(byScript: true)));

            Assert.That(arrived.SeatedByScript, Is.True, "the sit-again path restored it");
            StandKey(arrived);
            Assert.That(arrived.GetPosInfo().Parent, Is.Not.Null, "the seat there holds it as the seat here did");
            Assert.That(_arrivedClient.Alerts, Is.EqualTo(new[] { "This seat holds you until its object lets you go. You can still teleport." }));
        }

        [Test]
        public void AMarkedAvatarOnASeatThatAllowsStandingStandsAsOthersDo()
        {
            ScenePresence arrived = Enter(Crossing(Rider(byScript: true)), flagsOfTheSeatThere: 0x2);

            StandKey(arrived);

            Assert.That(arrived.GetPosInfo().Parent, Is.Null);
        }

        [Test]
        public void ARegionOf10x0DropsTheMarkAndTheAvatarThatCrossesOnCanStand()
        {
            // a 10.0.x region rebuilds the field from zero when it writes it: the mark is gone in what it sends on
            ScenePresence arrived = Enter(Crossing(Rider(byScript: true), update => update.PresenceFlags = 0));

            Assert.That(arrived.SeatedByScript, Is.False);
            StandKey(arrived);
            Assert.That(arrived.GetPosInfo().Parent, Is.Null);
        }

        [Test]
        public void ARegionOf10x0ThatTestsBitsZeroAndOneOnlyReadsTheOthersFlagsWhateverBitTwoSays()
        {
            AgentData update = Crossing(Rider(byScript: true), u => u.PresenceFlags |= (ulong)PresenceFlags.DebugCrossings | (ulong)PresenceFlags.LimitNeighbors);

            // 10.0.x: DebugCrossings = (flags & 1) != 0; NeighborsRange = (flags & 2) != 0 ? 1 : 2
            Assert.That((update.PresenceFlags & 1UL) != 0, Is.True);
            Assert.That((update.PresenceFlags & 2UL) != 0, Is.True);

            ScenePresence arrived = Enter(update);
            Assert.That(arrived.ControllingClient.DebugCrossings, Is.True);
            Assert.That(arrived.ControllingClient.NeighborsRange, Is.EqualTo(1U), "the mark does not disturb the two older flags");
            Assert.That(arrived.SeatedByScript, Is.True);
        }

        [Test]
        public void AMarkWithNoSeatInTheMessageIsNotTaken()
        {
            AgentData update = Crossing(Rider(byScript: false, seated: false), u => u.PresenceFlags |= (ulong)PresenceFlags.SeatedByScript);

            ScenePresence arrived = Enter(update);

            Assert.That(arrived.SeatedByScript, Is.False, "a standing avatar has no seat to be held on");
        }

        // ---- a presence that was held and let go carries no mark into its next seating (review of the sit-flags build)

        private static AgentData RoundTrip(AgentData update)
        {
            using MemoryStream stream = new MemoryStream();
            ProtoBuf.Serializer.Serialize(stream, AgentPutMessage.FromAgentData(update));
            stream.Position = 0;
            return ProtoBuf.Serializer.Deserialize<AgentPutMessage>(stream).ToAgentData();
        }

        /// <summary>A rider seated by a script in the region left, accepted and held by the region entered (ADR 0048): the presence there (still on the viewer's circuit as a child's) and the update that held it.</summary>
        private ScenePresence HeldAtTheAcceptance(out AgentData update)
        {
            update = Crossing(Rider(byScript: true));
            Seat(_entered, 0x2);   // the object came with the avatar; its seat there allows standing, so only the mark could hold the avatar
            MockClientAPI client = _arrivedClient = new MockClientAPI { AgentId = update.AgentID, Scene = _entered };
            ScenePresence presence = ControlsTestKit.Present(_entered, client, child: true);
            update.AgentDataCreatedOn = 1_000_000UL;
            presence.CrossingClock = () => 1_000_000UL;
            Assert.That(_entered.IncomingChildAgentDataUpdate2(update), Is.EqualTo(ChildAgentUpdate2Response.Ok), "the setup");
            Assert.That(presence.IsHeld, Is.True, "the setup: held at the acceptance");
            Assert.That(presence.SeatedByScript, Is.True, "the setup: the mark came with the avatar");
            return presence;
        }

        /// <summary>The avatar, a child of the region entered again, walks in on foot and sits by its own request on a seat that does not allow standing; then its viewer asks to stand.</summary>
        private ScenePresence WalksInAndSitsByItself(ScenePresence presence, ulong from)
        {
            AgentData walk = ControlsTestKit.CrossingUpdate(presence.UUID, from, 7);
            walk.AgentDataCreatedOn = 1_000_000UL;
            Assert.That(_entered.IncomingChildAgentDataUpdate2(walk), Is.EqualTo(ChildAgentUpdate2Response.Ok), "the setup: a walk-in");
            if (presence.IsChildAgent)
                presence.MakeRootAgent(presence.AbsolutePosition);
            Assert.That(presence.IsChildAgent, Is.False, "the setup: a root on foot");
            Assert.That(presence.GetPosInfo().Parent, Is.Null, "the setup: standing");
            if (presence.PhysicsActor == null)
                presence.AddToPhysicalScene(false);

            SceneObjectPart jail = Seat(_entered, 0, UUID.Random(), new Vector3(120f, 128f, 25f));   // allow-unsit off: what holds an avatar a script seated
            presence.HandleAgentRequestSit(presence.ControllingClient, presence.UUID, jail.UUID, Vector3.Zero);
            Assert.That(presence.GetPosInfo().Parent, Is.SameAs(jail), "the setup: seated by its own request");
            return presence;
        }

        [Test]
        public void AHeldRideThatIsCancelledLeavesNoMarkOnTheChildAndALaterSitOfItsOwnIsFreeToStand()
        {
            ScenePresence arrived = HeldAtTheAcceptance(out AgentData update);

            Assert.That(arrived.UndoHeld(ControlsTestKit.Chain, 3, update.RegionHandle), Is.True, "the region left cancelled the ride");

            Assert.That(arrived.IsChildAgent, Is.True);
            Assert.That(arrived.SeatedByScript, Is.False, "a child is seated by nothing");
            WalksInAndSitsByItself(arrived, update.RegionHandle);
            StandKey(arrived);
            Assert.That(arrived.GetPosInfo().Parent, Is.Null, "an avatar that sat by its own request is never held (ADR scripting/0008 point 5)");
            Assert.That(_arrivedClient.Alerts, Is.Empty);
        }

        [Test]
        public void ALateArrivalOfACancelledRideByTheOldPathKeepsTheMark()
        {
            ScenePresence arrived = HeldAtTheAcceptance(out AgentData update);
            Assert.That(arrived.UndoHeld(ControlsTestKit.Chain, 3, update.RegionHandle), Is.True);

            // the vehicle's own arrival, by the old path, seats the avatar again (the sit request stays: ADR 0047 point 7)
            arrived.MakeRootAgent(arrived.AbsolutePosition);

            Assert.That(arrived.GetPosInfo().Parent, Is.Not.Null, "the setup: seated again");
            Assert.That(arrived.SeatedByScript, Is.True, "it was the same seating");
        }

        [Test]
        public void AHeldRideThatIsPassedOnLeavesNoMarkOnTheChild()
        {
            ScenePresence arrived = HeldAtTheAcceptance(out _);
            SceneObjectGroup vehicle = _entered.GetSceneObjectPart(SeatId).ParentGroup;
            Assert.That(arrived.TryBeginPassOn(vehicle, out HeldRiderEntry _), Is.True, "the setup");

            arrived.CompletePassOn(1002UL << 40 | 1001UL << 8);

            Assert.That(arrived.IsChildAgent, Is.True, "the setup: a child, with a pointer to where it went");
            Assert.That(arrived.SeatedByScript, Is.False);
        }

        /// <summary>
        /// A seated arrival that carries no mark: the avatar sat by its own request in the region left, or the mark was dropped by a 10.0.x region on the way (both are a message with a seat and bit 2 clear). The child
        /// that takes it has a mark of an earlier ride; the arrival's own word wins, and the avatar is free to stand (row 200's promise).
        /// </summary>
        [Test]
        public void ALaterSeatedArrivalThatCarriesNoMarkIsFreeToStandWhateverTheChildHeldBefore()
        {
            ScenePresence arrived = HeldAtTheAcceptance(out AgentData update);
            Assert.That(arrived.UndoHeld(ControlsTestKit.Chain, 3, update.RegionHandle), Is.True);

            AgentData later = RoundTrip(update);
            later.PresenceFlags = 0;
            later.AuthorityEpoch = 9;
            later.AgentDataCreatedOn = 1_000_000UL;
            _entered.GetSceneObjectPart(SeatId).SetSitFlags(0);   // the seat there does not allow standing
            Assert.That(_entered.IncomingChildAgentDataUpdate2(later), Is.EqualTo(ChildAgentUpdate2Response.Ok), "the setup");
            Assert.That(arrived.IsHeld, Is.True, "the setup: held again at the acceptance");
            _arrivedClient.RaiseCompleteMovement();

            Assert.That(arrived.SeatedByScript, Is.False);
            StandKey(arrived);
            Assert.That(arrived.GetPosInfo().Parent, Is.Null, "no mark came with it, and none is left over");
        }

        [Test]
        public void TheRegionLeftForgetsTheMark()
        {
            ScenePresence leaving = Rider(byScript: true);
            Assert.That(leaving.SeatedByScript, Is.True, "the setup");

            leaving.MakeChildAgent(Left);

            Assert.That(leaving.SeatedByScript, Is.False);
        }
    }
}
