using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.AvatarTransit;
using Halcyon.Region.Framework.Connection;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// ADR 0049 points 1, 4 and 6 over a crossing and a teleport: once it settles, each viewer has drawn exactly the avatars its zone lets it see, whichever region shows them, and a pair that may see each other notices
    /// nothing. Two regions side by side in one process, with the real transit, the real messages between them and a presence of each resident in both, as two residents at a border have: region A in the west with a closed
    /// strip 20 m wide along the border, region B in the east, open unless a test closes land in it. Each resident's viewer has a circuit to each region, and what it draws is worked out from what both were sent.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ParcelPrivacyCrossingTests
    {
        private static readonly Vector3 s_stripInA = new Vector3(246f, 128f, 22f);
        private static readonly Vector3 s_openInA = new Vector3(200f, 128f, 22f);
        private static readonly Vector3 s_westEdgeOfB = new Vector3(3f, 128f, 22f);
        private static readonly Vector3 s_openInB = new Vector3(30f, 128f, 22f);
        private static readonly Vector3 s_eastEdgeOfA = new Vector3(253f, 128f, 22f);

        private PrivacyWorld m_a, m_b;
        private readonly List<Resident> m_residents = new List<Resident>();

        /// <summary>A resident with a presence, and a circuit of the viewer, in each region: a root in one and a child agent in the other.</summary>
        private sealed class Resident
        {
            public UUID Id;
            public PrivacyWorld.Avatar InA, InB;

            public PrivacyWorld.Avatar Root { get { return InA.Presence.IsChildAgent ? InB : InA; } }

            /// <summary>Whether this resident's viewer has the other's avatar drawn from what a region sent it: the last word about it is an avatar's full update and not a kill.</summary>
            private static bool DrawnBy(MockClientAPI circuit, UUID other)
            {
                uint[] ids;
                lock (circuit.AvatarDataSent)
                    ids = circuit.AvatarDataSent.Where(a => a.Avatar == other).Select(a => a.LocalId).Distinct().ToArray();
                bool drawn = false;
                uint under = 0;
                foreach (MockClientAPI.WireEvent sent in circuit.WireOf(ids))
                {
                    if (sent.Kind == "AvatarData")
                    {
                        drawn = true;
                        under = sent.LocalId;
                    }
                    else if (sent.Kind.StartsWith("Kill", StringComparison.Ordinal) && sent.LocalId == under)
                        drawn = false;
                }
                return drawn;
            }

            public bool Draws(Resident other)
            {
                return DrawnBy(InA.Viewer, other.Id) || DrawnBy(InB.Viewer, other.Id);
            }

            public int KillsOf(Resident other)
            {
                int kills = 0;
                foreach (MockClientAPI circuit in new[] { InA.Viewer, InB.Viewer })
                {
                    uint[] ids;
                    lock (circuit.AvatarDataSent)
                        ids = circuit.AvatarDataSent.Where(a => a.Avatar == other.Id).Select(a => a.LocalId).Distinct().ToArray();
                    kills += circuit.WireOf(ids).Count(e => e.Kind.StartsWith("Kill", StringComparison.Ordinal));
                }
                return kills;
            }

            public int FullUpdatesOf(Resident other)
            {
                return InA.Viewer.AvatarDataSentOf(other.Id) + InB.Viewer.AvatarDataSentOf(other.Id);
            }
        }

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            m_residents.Clear();
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine());
            m_a = new PrivacyWorld(1000, 1000);
            m_b = new PrivacyWorld(1001, 1000);
            LocalInterregionComms comms = new LocalInterregionComms();
            foreach (PrivacyWorld world in new[] { m_a, m_b })
            {
                Scene scene = world.Scene;
                scene.m_seeIntoRegionFromNeighbor = true;
                comms.Init(scene);
                scene.SetInterregionCommsForTest(comms);
                object service = typeof(Scene).GetField("m_sceneGridService", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(scene);
                ((SceneCommunicationService)service).UnitTest_SetCommsOut(comms);
                scene.RegisterModuleInterface<IEventQueue>(new MockEventQueue());
                ControlsTestKit.EnsureTransitController(scene);
            }
            Neighbours(m_a.Scene, InfoOf(m_b));
            Neighbours(m_b.Scene, InfoOf(m_a));
            m_a.MakeParcel(236, 0, 256, 256, seeAvs: false);
        }

        [TearDown]
        public void TearDown()
        {
            m_a.Dispose();
            m_b.Dispose();
        }

        private static SimpleRegionInfo InfoOf(PrivacyWorld world)
        {
            return new SimpleRegionInfo(world.Scene.RegionInfo.RegionLocX, world.Scene.RegionInfo.RegionLocY, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1");
        }

        private static void Neighbours(Scene scene, SimpleRegionInfo other)
        {
            scene.SurroundingRegions.Registered = new RegisteredRegions(() => new List<SimpleRegionInfo> { other });
            FieldInfo field = typeof(SurroundingRegionManager).GetField("_knownNeighbors", BindingFlags.Instance | BindingFlags.NonPublic);
            Dictionary<ulong, KnownNeighborRegion> known = (Dictionary<ulong, KnownNeighborRegion>)field.GetValue(scene.SurroundingRegions);
            lock (known)
                known[other.RegionHandle] = new KnownNeighborRegion { RegionInfo = other, LastPingReceivedOn = Util.GetLongTickCount() };
        }

        private static void Connect(PrivacyWorld.Avatar avatar, PrivacyWorld neighbour, bool root)
        {
            AvatarConnection connection = new AvatarConnection(new AgentCircuitData { AgentID = avatar.Id, CapsPath = "caps-" + avatar.Id }, EstablishedBy.Login);
            typeof(AvatarConnection).GetField("_state", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(connection, AvatarConnectionState.Established);
            typeof(ScenePresence).GetField("m_connection", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(avatar.Presence, connection);
            avatar.Presence.Appearance = new AvatarAppearance(avatar.Id, null, null, AvatarAppearance.GetDefaultVisualParams());
            if (root)
                avatar.Presence.RemotePresences.SetInitialPresences(new[] { new RemotePresenceInfo { CapsPath = "caps-" + avatar.Id, RegionInfo = InfoOf(neighbour) } });
            else
                avatar.Presence.AgentInRegion = AgentInRegionFlags.None;   // a child has not arrived
        }

        /// <summary>A resident standing in one of the regions, drawn by and drawing every resident made before it as the rule allows, with its zone told to the neighbour.</summary>
        private Resident Stand(string name, PrivacyWorld where, Vector3 position)
        {
            UUID id = UUID.Random();
            Resident resident = new Resident { Id = id };
            bool inA = ReferenceEquals(where, m_a);
            PrivacyWorld other = inA ? m_b : m_a;
            PrivacyWorld.Avatar root = where.AddAvatar(position, name, id: id);
            PrivacyWorld.Avatar child = other.AddChildAgent(name, id);
            Connect(root, other, root: true);
            Connect(child, where, root: false);
            resident.InA = inA ? root : child;
            resident.InB = inA ? child : root;
            root.Presence.SendChildAgentUpdate();
            Settle(() => child.Presence.Privacy.Zone == root.Presence.Privacy.Zone);
            foreach (Resident before in m_residents)
            {
                foreach ((PrivacyWorld.Avatar mine, PrivacyWorld.Avatar theirs) in new[] { (resident.InA, before.InA), (resident.InB, before.InB) })
                {
                    mine.Presence.SceneView.SendPresenceToUs(theirs.Presence);
                    theirs.Presence.SceneView.SendPresenceToUs(mine.Presence);
                }
            }
            m_residents.Add(resident);
            return resident;
        }

        private static bool Settle(Func<bool> condition)
        {
            return SpinWait.SpinUntil(condition, 5000);
        }

        private static Task Leave(Resident who, PrivacyWorld from, SimpleRegionInfo to, Vector3 arriveAt, TransitType how)
        {
            AvatarTransitController controller = ControllerOf(from);
            return controller.TryBeginTransit(new TransitArguments
            {
                UserId = who.Id, Type = how, DestinationRegion = to, LocationInDestination = arriveAt,
            });
        }

        private static AvatarTransitController ControllerOf(PrivacyWorld world)
        {
            return (AvatarTransitController)typeof(Scene).GetField("m_transitController", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(world.Scene);
        }

        /// <summary>The whole of a move to the other region: the region left's transit, then the viewer's arrival in the region entered, and the messages it leads to.</summary>
        private async Task Move(Resident who, PrivacyWorld to, Vector3 arriveAt, TransitType how = TransitType.OutboundCrossing)
        {
            PrivacyWorld from = ReferenceEquals(to, m_a) ? m_b : m_a;
            await Leave(who, from, InfoOf(to), arriveAt, how);
            Arrive(who, to);
            await Task.Delay(200);   // the updates between the regions are sent from the pool
        }

        private void Arrive(Resident who, PrivacyWorld to)
        {
            PrivacyWorld.Avatar entered = ReferenceEquals(to, m_a) ? who.InA : who.InB;
            entered.Presence.CompleteMovement();
            Assert.That(Settle(() => entered.Presence.IsFullyInRegion), Is.True, "the arrival");
            entered.Presence.RemoveFromPhysicalScene();   // the test places the avatars itself: the physics must not move them on
            Assert.That(who.Root, Is.SameAs(entered));
        }

        private static readonly TransitType[] s_ways = { TransitType.OutboundCrossing, TransitType.OutboundTeleport };

        [TestCaseSource(nameof(s_ways))]
        public async Task LeavingAClosedParcelOverTheBorderHidesThePairFromEachOther(TransitType how)
        {
            Resident friend = Stand("Test Friend", m_a, s_stripInA);
            Resident walker = Stand("Test User", m_a, s_stripInA);
            Assert.That(friend.Draws(walker) && walker.Draws(friend), Is.True, "the setup: together on the closed parcel they see each other");

            await Move(walker, m_b, s_westEdgeOfB, how);

            Assert.That(friend.Draws(walker), Is.False, "the one who stays on the closed parcel no longer draws the one who left");
            Assert.That(walker.Draws(friend), Is.False, "the one who left no longer draws the one on the closed parcel");
        }

        [TestCaseSource(nameof(s_ways))]
        public async Task EnteringAClosedParcelOverTheBorderHidesThePairFromEachOther(TransitType how)
        {
            Resident friend = Stand("Test Friend", m_b, s_openInB);
            Resident walker = Stand("Test User", m_b, s_westEdgeOfB);
            Assert.That(friend.Draws(walker) && walker.Draws(friend), Is.True, "the setup: in the open they see each other");

            await Move(walker, m_a, s_eastEdgeOfA, how);

            Assert.That(friend.Draws(walker), Is.False, "the one who stays in the open region no longer draws the one who went onto the closed parcel");
            Assert.That(walker.Draws(friend), Is.False, "the one on the closed parcel no longer draws the one left behind");
        }

        [TestCaseSource(nameof(s_ways))]
        public async Task EnteringAClosedParcelHidesTheAvatarsOfTheRegionEnteredThatTheViewerSawFromNextDoor(TransitType how)
        {
            Resident outside = Stand("Olga Outside", m_a, s_openInA);
            Resident inside = Stand("Ina Inside", m_a, s_stripInA);
            Resident walker = Stand("Test User", m_b, s_westEdgeOfB);
            Assert.That(walker.Draws(outside) && outside.Draws(walker), Is.True, "the setup: the open pair see each other over the border");
            Assert.That(walker.Draws(inside) || inside.Draws(walker), Is.False, "the setup: the closed parcel hides its avatar");

            await Move(walker, m_a, s_eastEdgeOfA, how);

            Assert.That(walker.Draws(outside), Is.False);
            Assert.That(outside.Draws(walker), Is.False);
            Assert.That(walker.Draws(inside), Is.True, "together on the closed parcel they see each other");
            Assert.That(inside.Draws(walker), Is.True);
        }

        [TestCaseSource(nameof(s_ways))]
        public async Task LeavingAClosedParcelShowsTheOpenAvatarsOfTheRegionLeftAtTheArrival(TransitType how)
        {
            Resident outside = Stand("Olga Outside", m_a, s_openInA);
            Resident walker = Stand("Test User", m_a, s_stripInA);
            Assert.That(walker.Draws(outside) || outside.Draws(walker), Is.False, "the setup: the closed parcel keeps them apart");

            await Move(walker, m_b, s_westEdgeOfB, how);

            Assert.That(walker.Draws(outside), Is.True, "not at the next move");
            Assert.That(outside.Draws(walker), Is.True);
        }

        [Test]
        public async Task ACrossingFromOneClosedParcelToAnotherShowsNoOneOutside()
        {
            m_b.MakeParcel(0, 0, 20, 256, seeAvs: false);
            Resident openInA = Stand("Olga Outside", m_a, s_openInA);
            Resident openInB = Stand("Oscar Outside", m_b, s_openInB);
            Resident friend = Stand("Test Friend", m_a, s_stripInA);
            Resident walker = Stand("Test User", m_a, s_stripInA);

            await Move(walker, m_b, s_westEdgeOfB);

            foreach (Resident other in new[] { openInA, openInB, friend })
            {
                Assert.That(walker.Draws(other), Is.False);
                Assert.That(other.Draws(walker), Is.False);
            }
            Assert.That(walker.FullUpdatesOf(openInA), Is.EqualTo(0), "not even for the moment between the two regions");
        }

        [Test]
        public async Task ThereAndBackLeavesNothingBehind()
        {
            Resident friend = Stand("Test Friend", m_a, s_stripInA);
            Resident walker = Stand("Test User", m_a, s_stripInA);

            await Move(walker, m_b, s_westEdgeOfB);
            Assert.That(friend.Draws(walker) || walker.Draws(friend), Is.False);
            await Task.Delay(700);   // the region entered makes its own list of neighbours before the avatar may leave it
            await Move(walker, m_a, s_eastEdgeOfA);
            Assert.That(friend.Draws(walker) && walker.Draws(friend), Is.True, "back on the closed parcel each sees the other, whole");
            await Task.Delay(700);
            await Move(walker, m_b, s_westEdgeOfB);
            Assert.That(friend.Draws(walker) || walker.Draws(friend), Is.False);
        }

        [TestCaseSource(nameof(s_ways))]
        public async Task APairThatMaySeeEachOtherNoticesNothing(TransitType how)
        {
            Resident stays = Stand("Olga Open", m_a, s_openInA);
            Resident ahead = Stand("Oscar Open", m_b, s_openInB);
            Resident walker = Stand("Test User", m_a, s_openInA);
            int staysHad = stays.FullUpdatesOf(walker), aheadHad = ahead.FullUpdatesOf(walker), walkerHadStays = walker.FullUpdatesOf(stays), walkerHadAhead = walker.FullUpdatesOf(ahead);

            await Move(walker, m_b, s_westEdgeOfB, how);

            foreach (Resident other in new[] { stays, ahead })
            {
                Assert.That(other.Draws(walker) && walker.Draws(other), Is.True);
                Assert.That(other.KillsOf(walker), Is.EqualTo(0));
                Assert.That(walker.KillsOf(other), Is.EqualTo(0));
            }
            // What an arrival sends by itself: the region entered shows the new root to every viewer, and its own avatars to the new root's.
            Assert.That(stays.FullUpdatesOf(walker) - staysHad, Is.EqualTo(1));
            Assert.That(ahead.FullUpdatesOf(walker) - aheadHad, Is.EqualTo(1));
            Assert.That(walker.FullUpdatesOf(ahead) - walkerHadAhead, Is.EqualTo(1));
            Assert.That(walker.FullUpdatesOf(stays) - walkerHadStays, Is.EqualTo(0), "the region left sends nothing again");
        }

        [Test]
        public async Task ACrossingThatFailsLeavesEachViewerWithWhatTheZonesAllowWhateverChangedMeanwhile()
        {
            Resident friend = Stand("Test Friend", m_a, s_stripInA);
            Resident outside = Stand("Olga Outside", m_a, s_openInA);
            Resident walker = Stand("Test User", m_a, s_stripInA);
            uint id = walker.InA.LocalId;
            ControllerOf(m_a).OnTransitStateChanged += (presence, stage, prims, suspended) =>
            {
                if (stage == TransitStage.SendAvatarHandoff)
                {
                    m_a.MoveTo(friend.InA, s_openInA);   // off the parcel, while the walker is on its way
                    m_a.MoveTo(outside.InA, s_stripInA);   // and the other way round
                }
                return Task.CompletedTask;
            };
            // the region the walker goes to answers nothing: no such region is in the process
            SimpleRegionInfo gone = new SimpleRegionInfo(1002, 1000, new IPEndPoint(IPAddress.Loopback, 9003), "127.0.0.1");
            Dictionary<ulong, AvatarRemotePresence> remotes = (Dictionary<ulong, AvatarRemotePresence>)typeof(AvatarRemotePresences).GetField("_remotePresences", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(walker.InA.Presence.RemotePresences);
            remotes[gone.RegionHandle] = new AvatarRemotePresence { PresenceInfo = new RemotePresenceInfo { CapsPath = "caps", RegionInfo = gone }, State = RemotePresenceState.Established };

            await Assert.ThrowsAsync<AvatarTransitException>(async () => await Leave(walker, m_a, gone, s_westEdgeOfB, TransitType.OutboundCrossing));
            await Task.Delay(200);

            Assert.That(walker.InA.Presence.IsChildAgent, Is.False, "the walker is still here");
            Assert.That(walker.InA.LocalId, Is.EqualTo(id));
            Assert.That(friend.Draws(walker) || walker.Draws(friend), Is.False, "the friend left the parcel while the walker was in transit");
            Assert.That(outside.Draws(walker) && walker.Draws(outside), Is.True, "and the other came onto it");
        }

        [Test]
        public async Task ACrossingTakenBackAfterTheAvatarBecameAChildLeavesNoOneDrawnThatTheZonesHide()
        {
            Resident friend = Stand("Test Friend", m_a, s_stripInA);
            Resident still = Stand("Stella Still", m_a, s_stripInA);
            Resident walker = Stand("Test User", m_a, s_stripInA);
            uint before = walker.InA.LocalId;
            IEventQueue full = NSubstitute.Substitute.For<IEventQueue>();   // the viewer cannot be told to cross: false
            m_a.Scene.UnregisterModuleInterface<IEventQueue>(m_a.Scene.RequestModuleInterface<IEventQueue>());
            m_a.Scene.RegisterModuleInterface(full);
            ControllerOf(m_a).OnTransitStateChanged += (presence, stage, prims, suspended) =>
            {
                if (stage == TransitStage.SendAvatarHandoff)
                    m_a.MoveTo(friend.InA, s_openInA);   // off the parcel, while the walker is on its way
                return Task.CompletedTask;
            };

            await Assert.ThrowsAsync<AvatarTransitException>(async () => await Leave(walker, m_a, InfoOf(m_b), s_westEdgeOfB, TransitType.OutboundCrossing));
            await Task.Delay(200);

            Assert.That(walker.InA.Presence.IsChildAgent, Is.False, "a root here again");
            Assert.That(walker.InA.LocalId, Is.Not.EqualTo(before), "under a new local id");
            Assert.That(friend.Draws(walker) || walker.Draws(friend), Is.False, "the kill names the id the viewer was sent");
            Assert.That(walker.Draws(still) && still.Draws(walker), Is.True);
            Assert.That(still.KillsOf(walker) + walker.KillsOf(still), Is.EqualTo(0));
        }

        [Test]
        public async Task AnAvatarTakenBackAfterItBecameAChildIsHereAsItWasAndMayLeaveAgain(
            [Values(TransitType.OutboundCrossing, TransitType.OutboundTeleport)] TransitType how, [Values] bool flying)
        {
            Resident still = Stand("Stella Still", m_a, s_openInA);
            Resident walker = Stand("Test User", m_a, s_openInA);
            ScenePresence presence = walker.InA.Presence;
            presence.AddToPhysicalScene(flying);
            SceneObjectPart hat = m_a.Wear(walker.InA).RootPart;
            const int Forward = (int)AgentManager.ControlFlags.AGENT_CONTROL_AT_POS;
            presence.RegisterControlEventsToScript(-1, 0, Forward, 1, 0, hat.LocalId, UUID.Random(), true);
            IEventQueue working = m_a.Scene.RequestModuleInterface<IEventQueue>();
            m_a.Scene.UnregisterModuleInterface<IEventQueue>(working);
            m_a.Scene.RegisterModuleInterface(NSubstitute.Substitute.For<IEventQueue>());   // the viewer cannot be told to leave: false

            await Assert.ThrowsAsync<AvatarTransitException>(async () => await Leave(walker, m_a, InfoOf(m_b), s_westEdgeOfB, how));

            Assert.That(presence.IsChildAgent, Is.False, "a root here again");
            Assert.Multiple(() =>
            {
                Assert.That(presence.PhysicsActor, Is.Not.Null, "it has a body, so it can walk");
                Assert.That(presence.PhysicsActor?.Flying, Is.EqualTo(flying));
                Assert.That(presence.IsFullyInRegion, Is.True, "the others are sent its updates");
                Assert.That(presence.CanExitRegion, Is.True);
                Assert.That(presence.RemotePresences.HasPresenceOnRegion(InfoOf(m_b).RegionHandle), Is.True, "the neighbour's connection to its viewer is the one it had");
                Assert.That(presence.ScriptedControlCount, Is.EqualTo(1), "its attachment's script holds the controls it held");
                Assert.That(typeof(ScenePresence).GetField("IgnoredControls", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(presence), Is.EqualTo((ScriptControlled)Forward));
                Assert.That(walker.InA.Viewer.AvatarDataSent.Any(sent => sent.Avatar == walker.Id && sent.LocalId == presence.LocalId), Is.True, "its own viewer knows its new local id");
                Assert.That(still.InA.Viewer.AvatarDataSent.Any(sent => sent.Avatar == walker.Id && sent.LocalId == presence.LocalId), Is.True, "and so does another's");
                Assert.That(walker.Draws(still) && still.Draws(walker), Is.True);
            });

            m_a.Scene.UnregisterModuleInterface<IEventQueue>(m_a.Scene.RequestModuleInterface<IEventQueue>());
            m_a.Scene.RegisterModuleInterface(working);
            Assert.That(Settle(() => !presence.RemotePresences.HasConnectionsEstablishing()), Is.True);
            await Move(walker, m_b, s_westEdgeOfB, how);
            Assert.That(walker.Root, Is.SameAs(walker.InB), "the next crossing or teleport is made");
        }

        [Test]
        public void ARiderTakenBackAfterItsRideHasGoneStandsWhereItsSeatWasWithoutTheSeatsControls()
        {
            Resident rider = Stand("Test User", m_a, s_openInA);
            ScenePresence presence = rider.InA.Presence;
            SceneObjectPart seat = SceneUtil.RandomSOP("seat", 4242);
            seat.Shape.PCode = (byte)PCode.Prim;
            seat.GroupPosition = s_openInA;
            m_a.Scene.AddNewSceneObject(new SceneObjectGroup(seat), false);
            presence.SetAgentPositionInfo(false, new Vector3(0f, 0f, 0.5f), seat, seat.GetWorldPosition());
            presence.RegisterControlEventsToScript(-1, 0, (int)AgentManager.ControlFlags.AGENT_CONTROL_AT_POS, 1, 0, seat.LocalId, UUID.Random(), true);

            presence.MakeChildAgent(InfoOf(m_b).RegionHandle);
            presence.TakeBackAsRoot(presence.AbsolutePosition);

            Assert.Multiple(() =>
            {
                Assert.That(presence.PhysicsActor, Is.Not.Null);
                Assert.That(Vector3.Distance(presence.AbsolutePosition, s_openInA), Is.LessThan(1.5f));
                Assert.That(presence.ScriptedControlCount, Is.EqualTo(0));
                Assert.That(presence.CanExitRegion, Is.True);
            });
        }

        [Test]
        public void AReportThatComesWhileTheAvatarIsStillInTransitIsNotLost()
        {
            Resident friend = Stand("Test Friend", m_b, s_openInB);
            Resident walker = Stand("Test User", m_b, s_westEdgeOfB);
            AvatarTransitController controller = ControllerOf(m_b);
            // The region entered may tell the zone before the region left has ended its part: the last stage is still inside the transit.
            controller.OnTransitStateChanged += (presence, stage, prims, suspended) =>
            {
                if (stage == TransitStage.SendCompletedSuccess)
                {
                    Assert.That(m_b.Scene.AvatarIsInTransit(walker.Id), Is.True);
                    Arrive(walker, m_a);
                    Thread.Sleep(200);
                }
                return Task.CompletedTask;
            };

            Leave(walker, m_b, InfoOf(m_a), s_eastEdgeOfA, TransitType.OutboundCrossing).GetAwaiter().GetResult();

            Assert.That(Settle(() => !friend.Draws(walker) && !walker.Draws(friend)), Is.True);
        }
    }
}
