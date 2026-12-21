using System;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Physics;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A region for the tests of a standing rider (ADR 0050, handoff brief 63d-c stage C4): the real scene with its land channel (<see cref="AccessCopyWorld"/>, region 1000, 1000), the physics stepped by the test with a
    /// clock the test drives, physical decks that hold themselves up and are moved at a speed the test sets, and, when a test asks for one, a region to the east whose access copy this region holds. The rider's own clock
    /// (<see cref="ScenePresence.RideClock"/>, the air grace) is driven too, so that no test sleeps.
    /// </summary>
    [NonParallelizable]   // the physics gravity is one setting for the process
    public abstract class RideRig
    {
        protected const long TicksPerStep = JoltScene.TIMESTEP * TimeSpan.TicksPerMillisecond;

        protected AccessCopyWorld Holder;
        protected AccessCopyWorld Neighbour;
        protected MockClientAPI Client;
        protected ScenePresence Presence;

        private long m_clock = 1000000;
        private long m_animationClock = 5000000000L;
        private long m_rideClock = 100000;
        private uint m_frame = 1;
        private readonly Dictionary<SceneObjectGroup, Vector3> m_driven = new Dictionary<SceneObjectGroup, Vector3>();

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUpTheRig()
        {
            Interlocked.Exchange(ref m_clock, 1000000);   // one fixture object serves every test: each starts from the same clocks
            Interlocked.Exchange(ref m_animationClock, 5000000000L);
            Interlocked.Exchange(ref m_rideClock, 100000);
            m_frame = 1;
            Holder = new AccessCopyWorld(1000, 1000);
            Scene.m_physicalPrim = true;   // the test scene is made with physical prims off
            // The land world gives the scene a flat heightmap for its parcel checks but leaves the physics on the scene's default terrain (GroundAt); the physics' own checks (an avatar is not left below the
            // ground) read the channel that matches its height field, as a region's do since the physics follows the scene's channel.
            Physics.TerrainChannel = new TerrainChannel();
            Physics.CharacterClock = () => (ulong)Interlocked.Read(ref m_clock);
            Client = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene };
            m_driven.Clear();
        }

        [TearDown]
        public void TearDownTheRig()
        {
            Neighbour?.Dispose();
            Neighbour = null;
            Holder.Dispose();
        }

        protected Scene Scene { get { return Holder.Scene; } }

        protected JoltScene Physics { get { return (JoltScene)Scene.PhysicsScene; } }

        /// <summary>The ground the physics has at a vertex: the scene's default terrain (the land world replaces the heightmap the checks read with a flat one, not the physics terrain).</summary>
        protected static float GroundAt(int x, int y)
        {
            return (float)new TerrainChannel().GetDoubles()[x, y];
        }

        // ---- time

        protected void Step(int frames = 1)
        {
            for (int i = 0; i < frames; i++)
            {
                using (ManualResetEventSlim done = new ManualResetEventSlim())
                {
                    Physics.QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene =>
                    {
                        foreach (KeyValuePair<SceneObjectGroup, Vector3> driven in m_driven)
                        {
                            JoltPrim body = driven.Key.RootPart.PhysActor;
                            if (body != null)
                                scene.World.Bodies.SetLinearAndAngularVelocity(body.Body, new System.Numerics.Vector3(driven.Value.X, driven.Value.Y, driven.Value.Z), System.Numerics.Vector3.Zero);
                        }
                        Interlocked.Add(ref m_clock, JoltScene.TIMESTEP);
                        Interlocked.Add(ref m_animationClock, TicksPerStep);
                        scene.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, m_frame++, false);
                        done.Set();
                    }));
                    Assert.That(done.Wait(30000), Is.True, "the physics step did not run");
                }
            }
        }

        protected void Seconds(float seconds)
        {
            Step((int)Math.Ceiling(seconds / JoltScene.TIMESTEP_IN_SECONDS));
        }

        /// <summary>Moves the rider's own clock (the air grace is measured on it) on by this many milliseconds.</summary>
        protected void AdvanceRideClock(long milliseconds)
        {
            Interlocked.Add(ref m_rideClock, milliseconds);
        }

        // ---- the world

        /// <summary>A physical deck that holds itself up (no gravity) and moves at the speed set with <see cref="Drive"/>; its group's id is the ride's id.</summary>
        protected SceneObjectGroup MakeDeck(Vector3 position, Vector3 size, Quaternion? rotation = null, bool physical = true, Vector3? childOffset = null, Vector3? childSize = null)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = size;
            SceneObjectPart root = new SceneObjectPart(UUID.Random(), shape, position, rotation ?? Quaternion.Identity, Vector3.Zero, false);
            root.Name = "deck";
            root.OwnerID = UUID.Random();
            SceneObjectGroup group = new SceneObjectGroup(root);
            if (childOffset.HasValue)
            {
                // a link set: the deck of the child is part of the root's body
                PrimitiveBaseShape childShape = PrimitiveBaseShape.CreateBox();
                childShape.Scale = childSize ?? size;
                SceneObjectPart child = new SceneObjectPart(root.OwnerID, childShape, position, Quaternion.Identity, childOffset.Value, false);
                child.Name = "plank";
                child.OwnerID = root.OwnerID;
                group.AddPart(child);
            }
            if (physical)
                root.AddFlag(PrimFlags.Physics);
            Scene.AddNewSceneObject(group, false);
            if (physical)
            {
                Assert.That(SpinWait.SpinUntil(() => root.PhysActor != null && root.PhysActor.IsPhysical, 10000), Is.True, "the setup: the deck is a physical body");
                using (ManualResetEventSlim done = new ManualResetEventSlim())
                {
                    Physics.QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene =>
                    {
                        scene.World.Bodies.SetGravityFactor(root.PhysActor.Body, 0f);
                        done.Set();
                    }));
                    Assert.That(done.Wait(10000), Is.True);
                }
                m_driven[group] = Vector3.Zero;
            }
            return group;
        }

        protected void Drive(SceneObjectGroup deck, Vector3 velocity)
        {
            m_driven[deck] = velocity;
        }

        /// <summary>The deck is no longer driven at a speed by the test: its own motion (a move target, as a script gives it) is all that moves it.</summary>
        protected void Release(SceneObjectGroup deck)
        {
            m_driven.Remove(deck);
        }

        /// <summary>Where the physics has the deck's root and how it is turned: what a rider rides.</summary>
        protected static (Vector3 Position, Quaternion Rotation) PoseOf(SceneObjectGroup deck)
        {
            return (deck.RootPart.PhysActor.Position, deck.RootPart.PhysActor.Rotation);
        }

        /// <summary>The place in the root's frame of a world position, as the sending side records it.</summary>
        protected static Vector3 PlaceOn(SceneObjectGroup deck, Vector3 world)
        {
            (Vector3 position, Quaternion rotation) = PoseOf(deck);
            return (world - position) * Quaternion.Inverse(rotation);
        }

        /// <summary>The world position of a place on the deck, as the receiving side puts a rider there.</summary>
        protected static Vector3 PointOn(SceneObjectGroup deck, Vector3 place)
        {
            (Vector3 position, Quaternion rotation) = PoseOf(deck);
            return position + place * rotation;
        }

        /// <summary>The region to the east, with the copy of its edge this region holds (its band, as the push of stage C3 would have brought it): call it after any ban is set there.</summary>
        protected void WithNeighbourToTheEast(Action<AccessCopyWorld> beforeTheCopyIsTaken = null)
        {
            Neighbour = new AccessCopyWorld(1001, 1000);
            beforeTheCopyIsTaken?.Invoke(Neighbour);
            HoldTheNeighboursCopy();
            SimpleRegionInfo east = new SimpleRegionInfo(1001, 1000, new IPEndPoint(IPAddress.Loopback, 9002), "127.0.0.1");
            Scene.SurroundingRegions.Registered = new RegisteredRegions(() => new List<SimpleRegionInfo> { east });
            // the neighbour table is filled by the grid's messages: a test puts the east neighbour straight into it, as the crossing finds it there
            FieldInfo field = typeof(SurroundingRegionManager).GetField("_knownNeighbors", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "the neighbour table");
            Dictionary<ulong, KnownNeighborRegion> known = (Dictionary<ulong, KnownNeighborRegion>)field.GetValue(Scene.SurroundingRegions);
            lock (known)
                known[east.RegionHandle] = new KnownNeighborRegion { RegionInfo = east, LastPingReceivedOn = Util.GetLongTickCount() };
            ControlsTestKit.EnsureTransitController(Scene);
        }

        /// <summary>The region to the west, with the copy of its east edge this region holds (the mirror of <see cref="WithNeighbourToTheEast"/>): the arrival of a rider up to the reach outside the west edge is answered from it.</summary>
        protected void WithNeighbourToTheWest(Action<AccessCopyWorld> beforeTheCopyIsTaken = null)
        {
            Neighbour = new AccessCopyWorld(999, 1000);
            beforeTheCopyIsTaken?.Invoke(Neighbour);
            Scene.AccessCopies.Set(Neighbour.Handle, Neighbour.Scene.BuildAccessSnapshot(1, 0));
            SimpleRegionInfo west = new SimpleRegionInfo(999, 1000, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1");
            Scene.SurroundingRegions.Registered = new RegisteredRegions(() => new List<SimpleRegionInfo> { west });
            FieldInfo field = typeof(SurroundingRegionManager).GetField("_knownNeighbors", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "the neighbour table");
            Dictionary<ulong, KnownNeighborRegion> known = (Dictionary<ulong, KnownNeighborRegion>)field.GetValue(Scene.SurroundingRegions);
            lock (known)
                known[west.RegionHandle] = new KnownNeighborRegion { RegionInfo = west, LastPingReceivedOn = Util.GetLongTickCount() };
            ControlsTestKit.EnsureTransitController(Scene);
        }

        /// <summary>The east region's snapshot of its west edge, taken now: what the holder knows of it.</summary>
        protected void HoldTheNeighboursCopy()
        {
            Scene.AccessCopies.Set(Neighbour.Handle, Neighbour.Scene.BuildAccessSnapshot(-1, 0));
        }

        // ---- an avatar

        /// <summary>A root presence with a character at the place; it is the rider of the region it is in.</summary>
        protected ScenePresence Root(Vector3 position, bool settle = true)
        {
            Presence = MakeRoot(Client, position);
            if (settle)
                Seconds(1.5f);
            return Presence;
        }

        /// <summary>A root presence of this client with a character at the place (not settled); the test's own <see cref="Presence"/> is not changed.</summary>
        protected ScenePresence MakeRoot(MockClientAPI client, Vector3 position)
        {
            ScenePresence presence = ControlsTestKit.Present(Scene, client, child: false);
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            presence.AnimationClock = () => Interlocked.Read(ref m_animationClock);
            presence.RideClock = () => Interlocked.Read(ref m_rideClock);
            presence.AbsolutePosition = position;
            presence.AddToPhysicalScene(false);
            return presence;
        }

        /// <summary>What the avatar's message carries now.</summary>
        protected AgentData Pack()
        {
            AgentData data = new AgentData();
            Presence.CopyToForRootAgent(data);
            return data;
        }

        /// <summary>The update of a crossing that carries a ride, sent to this region; the answer is returned (the avatar's presence is <see cref="Presence"/>).</summary>
        protected ChildAgentUpdate2Response ArriveRaw(UUID ride, Vector3 place, Vector3 position, Vector3? velocity = null, Vector3? own = null, Vector3? floor = null, AgentLocomotionFlags flags = AgentLocomotionFlags.Crossing)
        {
            ulong now = 1000000UL;
            Presence = ControlsTestKit.Present(Scene, Client, child: true);
            Presence.CrossingClock = () => now;
            Presence.AnimationClock = () => Interlocked.Read(ref m_animationClock);
            Presence.RideClock = () => Interlocked.Read(ref m_rideClock);
            AgentData update = ControlsTestKit.CrossingUpdate(Client.AgentId, 999UL << 40 | 1000UL << 8, 3, flags);
            update.Position = position;
            update.Velocity = velocity ?? Vector3.Zero;
            update.AgentDataCreatedOn = now;
            update.Size = new Vector3(0f, 0f, 1.56f);
            update.StandingOnGroup = ride;
            update.StandingOffset = place;
            if (own.HasValue) update.OwnVelocity = own.Value;
            if (floor.HasValue) update.FloorVelocity = floor.Value;
            return Scene.IncomingChildAgentDataUpdate2(update);
        }

        protected ScenePresence Arrive(UUID ride, Vector3 place, Vector3 position, Vector3? velocity = null, Vector3? own = null, Vector3? floor = null)
        {
            Assert.That(ArriveRaw(ride, place, position, velocity, own, floor), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(Presence.PhysicsActor, Is.Not.Null, "the character of the provisional root");
            return Presence;
        }
    }
}
