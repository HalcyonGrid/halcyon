using System;
using System.Collections.Generic;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Physics.Manager;
using Halcyon.Region.Framework.AvatarTransit;
using Halcyon.Region.Framework.AvatarTransit.SendStates;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// An avatar's own velocity crosses a border (ADR 0050 point 9, handoff brief 63d-c stage C1). The region left puts the avatar's own velocity (everything the controls do not give it: a push, a fall, a jump's rise, a
    /// carried run, the speed of the floor it rides) and the floor's share of it in the avatar's message, beside the whole velocity that field 6 has always carried; the region entered starts the character with the
    /// command (the whole velocity less its own) and its own, so that the avatar goes on by the model's rules; a refused crossing on foot drops it at the rollback. A real scene, a real presence and a real character,
    /// the physics stepped by the test.
    /// </summary>
    [TestFixture]
    [NonParallelizable]   // the physics gravity is one setting for the process
    public class AvatarOwnVelocityCrossingTests
    {
        private const long TicksPerStep = JoltScene.TIMESTEP * TimeSpan.TicksPerMillisecond;

        private Scene m_scene;
        private MockClientAPI m_client;
        private ScenePresence m_presence;
        private JoltPrim m_deck;
        private long m_clock = 1000000;
        private long m_animationClock = 5000000000L;
        private uint m_frame = 1;

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19384, 1000, 1000);
            Physics.CharacterClock = () => (ulong)Interlocked.Read(ref m_clock);
            m_client = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene };
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private JoltScene Physics => (JoltScene)m_scene.PhysicsScene;

        private float GroundAt(int x, int y) => (float)m_scene.Heightmap[x, y];

        private void Step(int frames = 1)
        {
            for (int i = 0; i < frames; i++)
            {
                using (ManualResetEventSlim done = new ManualResetEventSlim())
                {
                    Physics.QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene =>
                    {
                        Interlocked.Add(ref m_clock, JoltScene.TIMESTEP);
                        Interlocked.Add(ref m_animationClock, TicksPerStep);
                        scene.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, m_frame++, false);
                        done.Set();
                    }));
                    Assert.That(done.Wait(30000), Is.True, "the physics step did not run");
                }
            }
        }

        private void Seconds(float seconds)
        {
            Step((int)Math.Ceiling(seconds / JoltScene.TIMESTEP_IN_SECONDS));
        }

        /// <summary>A root presence with a character at the place, settled; it is the avatar of the region left.</summary>
        private ScenePresence Root(Vector3 position, bool settle)
        {
            m_presence = ControlsTestKit.Present(m_scene, m_client, child: false);
            m_presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            m_presence.AnimationClock = () => Interlocked.Read(ref m_animationClock);
            m_presence.AbsolutePosition = position;
            m_presence.AddToPhysicalScene(false);
            if (settle)
                Seconds(1.5f);
            return m_presence;
        }

        private AgentData Pack()
        {
            AgentData data = new AgentData();
            m_presence.CopyToForRootAgent(data);
            return data;
        }

        /// <summary>A physical deck of 6 by 6 by 0.5 m, held against gravity by the test and moved along x.</summary>
        private void MakeDeck(Vector3 position)
        {
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
            pbs.Scale = new Vector3(6f, 6f, 0.5f);
            BulkShapeData data = new BulkShapeData
            {
                Pbs = pbs, Position = position, Rotation = Quaternion.Identity, Size = pbs.Scale, Material = Halcyon.Physics.Material.WOOD,
            };
            System.Threading.Tasks.Task<JoltPrim> add = System.Threading.Tasks.Task.Run(() => Physics.AddPrimShape("deck", JoltScene.AddPrimShapeFlags.Physical, data));
            Assert.That(add.Wait(10000), Is.True, "AddPrimShape did not finish");
            m_deck = add.Result;
        }

        private void Drive(float speed)
        {
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                Physics.QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene =>
                {
                    scene.World.Bodies.SetGravityFactor(m_deck.Body, 0f);
                    scene.World.Bodies.SetLinearAndAngularVelocity(m_deck.Body, new System.Numerics.Vector3(speed, 0f, 0f), System.Numerics.Vector3.Zero);
                    done.Set();
                }));
                Assert.That(done.Wait(10000), Is.True);
            }
        }

        // ---------------------------------------------------------------- the region left: what the avatar's message carries

        [Test]
        public void AStandingAvatarThatIsPushedCarriesItsOwnVelocityAndNoFloor()
        {
            float ground = GroundAt(128, 128);
            Root(new Vector3(128f, 128f, ground + 1.2f), settle: true);
            m_presence.PhysicsActor.AddForce(new Vector3(8f * m_presence.PhysicsActor.Mass, 0f, 0f), ForceType.GlobalLinearImpulse);
            Step(3);

            AgentData data = Pack();

            Assert.That(data.OwnVelocity.X, Is.GreaterThan(4f), "the push");
            Assert.That(data.OwnVelocity.X, Is.EqualTo(data.Velocity.X).Within(0.3f), "which is what the whole velocity is, with no key down");
            Assert.That(data.FloorVelocity, Is.EqualTo(Vector3.Zero));
        }

        [Test]
        public void AFallingAvatarCarriesTheFallAsItsOwnVelocity()
        {
            float ground = GroundAt(128, 128);
            Root(new Vector3(128f, 128f, ground + 120f), settle: false);
            Seconds(1f);

            AgentData data = Pack();

            Assert.That(data.OwnVelocity.Z, Is.LessThan(-5f), "falling");
            Assert.That(data.OwnVelocity.Z, Is.EqualTo(data.Velocity.Z).Within(0.3f));
            Assert.That(data.FloorVelocity, Is.EqualTo(Vector3.Zero));
        }

        [Test]
        public void AnAvatarWalkingCarriesItsKeysAsTheCommandAndNoOwnVelocity()
        {
            float ground = GroundAt(128, 128);
            Root(new Vector3(128f, 128f, ground + 1.2f), settle: true);
            m_presence.PhysicsActor.Velocity = new Vector3(3f, 0f, 0f);   // a key held
            Seconds(1f);

            AgentData data = Pack();

            Assert.That(data.Velocity.X, Is.EqualTo(3f).Within(0.5f), "field 6 is the whole velocity, as ever");
            Assert.That(data.OwnVelocity.Length(), Is.LessThan(0.3f), "and none of it is its own: the controls give all of it");
        }

        [Test]
        public void AnAvatarStandingOnAMovingPhysicalPrimCarriesTheFloorAsItsOwnAndAsTheFloorsShare()
        {
            float ground = GroundAt(128, 128);
            MakeDeck(new Vector3(128f, 128f, ground + 3f));
            Drive(5f);
            Step(5);
            Root(new Vector3(128f, 128f, ground + 3.25f + 1.2f), settle: false);
            for (int i = 0; i < 90; i++)
            {
                Drive(5f);
                Step();
            }

            AgentData data = Pack();

            Assert.That(data.OwnVelocity.X, Is.EqualTo(5f).Within(0.4f), "the deck's speed is part of what the controls do not give it");
            Assert.That(data.FloorVelocity.X, Is.EqualTo(5f).Within(0.4f), "and it is the floor's share");
            Assert.That(data.Velocity.X, Is.EqualTo(5f).Within(0.4f), "field 6 is unchanged: the velocity the character reports, which has the deck's speed in it (the controls give none of it)");
        }

        [Test]
        public void AnAvatarInTheAirAfterATakeOffFromAMovingPrimCarriesTheFloorsShareToo()
        {
            float ground = GroundAt(128, 128);
            MakeDeck(new Vector3(128f, 128f, ground + 3f));
            Drive(5f);
            Step(5);
            Root(new Vector3(128f, 128f, ground + 3.25f + 1.2f), settle: false);
            for (int i = 0; i < 90; i++)
            {
                Drive(5f);
                Step();
            }

            m_presence.PhysicsActor.Jump(5f);
            for (int i = 0; i < 12; i++)
            {
                Drive(5f);
                Step();
            }

            Assert.That(m_presence.PhysicsActor.CollidingGround, Is.False, "in the air");
            AgentData data = Pack();

            Assert.That(data.OwnVelocity.X, Is.EqualTo(5f).Within(0.5f), "it took the deck's speed into the air");
            Assert.That(data.OwnVelocity.Z, Is.GreaterThan(0f), "and the rise");
            Assert.That(data.FloorVelocity.X, Is.EqualTo(5f).Within(0.5f), "the share it took from the floor");
            Assert.That(data.Velocity.X, Is.EqualTo(5f).Within(0.5f));
        }

        [Test]
        public void AnAvatarAtRestCarriesNothing()
        {
            float ground = GroundAt(128, 128);
            Root(new Vector3(128f, 128f, ground + 1.2f), settle: true);

            AgentData data = Pack();

            Assert.That(data.OwnVelocity.Length(), Is.LessThan(0.05f));
            Assert.That(data.FloorVelocity, Is.EqualTo(Vector3.Zero));
        }

        // ---------------------------------------------------------------- the region entered: what the character is started with

        private ScenePresence Arrive(Vector3 velocity, Vector3? own, Vector3? floor, Vector3 position)
        {
            ulong now = 1_000_000UL;
            m_presence = ControlsTestKit.Present(m_scene, m_client, child: true);
            m_presence.CrossingClock = () => now;
            m_presence.AnimationClock = () => Interlocked.Read(ref m_animationClock);
            AgentData update = ControlsTestKit.CrossingUpdate(m_client.AgentId, 1000UL << 40 | 1001UL << 8, 3);
            update.Position = position;
            update.Velocity = velocity;
            update.AgentDataCreatedOn = now;
            update.Size = new Vector3(0f, 0f, 1.56f);
            if (own.HasValue) update.OwnVelocity = own.Value;
            if (floor.HasValue) update.FloorVelocity = floor.Value;
            Assert.That(m_scene.IncomingChildAgentDataUpdate2(update), Is.EqualTo(Halcyon.Region.Framework.Interfaces.ChildAgentUpdate2Response.Ok));
            Assert.That(m_presence.PhysicsActor, Is.Not.Null, "the character of the provisional root");
            return m_presence;
        }

        [Test]
        public void AnArrivingPushedAvatarSlowsAndStopsByTheModelsRulesWhereItsVelocityAloneWouldHaveBeenAKeyHeld()
        {
            float ground = GroundAt(128, 128);
            Vector3 at = new Vector3(128f, 128f, ground + 0.78f + 0.05f);

            Arrive(new Vector3(6f, 0f, 0f), new Vector3(6f, 0f, 0f), null, at);
            float start = m_presence.PhysicsActor.Position.X;
            Seconds(2.5f);

            Assert.That(m_presence.PhysicsActor.Position.X - start, Is.InRange(0.8f, 3.6f), "it slid to a stop, as a push does");
            Assert.That(m_presence.PhysicsActor.Velocity.Length(), Is.LessThan(0.2f), "and is not walking on at the speed it came with");
        }

        [Test]
        public void AnArrivingAvatarWithNoOwnVelocityIsStartedAsItAlwaysWasWithTheWholeVelocityAsTheCommand()
        {
            float ground = GroundAt(128, 128);
            Vector3 at = new Vector3(128f, 128f, ground + 0.78f + 0.05f);

            Arrive(new Vector3(3f, 0f, 0f), null, null, at);
            float start = m_presence.PhysicsActor.Position.X;
            Seconds(1f);

            Assert.That(m_presence.PhysicsActor.Velocity.X, Is.EqualTo(3f).Within(0.3f));
            Assert.That(m_presence.PhysicsActor.Position.X - start, Is.EqualTo(3f).Within(0.6f));
        }

        [Test]
        public void AnArrivingFallingAvatarFallsFromTheSpeedItHadUnderGravityAndTheAir()
        {
            float ground = GroundAt(128, 128);
            Vector3 at = new Vector3(128f, 128f, ground + 500f);

            Arrive(new Vector3(0f, 0f, -40f), new Vector3(0f, 0f, -40f), null, at);
            Seconds(1f);

            Assert.That(m_presence.PhysicsActor.Velocity.Z, Is.LessThan(-42f), "faster than it was (the air limits it: 40 m/s is near the end speed)");
            Assert.That(m_presence.PhysicsActor.Velocity.Z, Is.GreaterThan(-58f), "by gravity and the drag of the air (terminal 58 m/s), not by a constant 40 m/s on top of the fall");
        }

        // ---------------------------------------------------------------- the rollback of a refused crossing

        [Test]
        public void ARefusedCrossingOnFootDropsTheOwnVelocityAtTheRollback()
        {
            float ground = GroundAt(250, 128);
            Root(new Vector3(250f, 128f, ground + 1.2f), settle: true);
            m_presence.PhysicsActor.AddForce(new Vector3(3f * m_presence.PhysicsActor.Mass, 0f, 0f), ForceType.GlobalLinearImpulse);
            Step(2);
            Assert.That(Pack().OwnVelocity.X, Is.GreaterThan(1.5f), "pushed, and still going");

            InTransitAvatar avatar = new InTransitAvatar(null, new TransitArguments { UserId = m_client.AgentId, Type = TransitType.OutboundCrossing }) { ScenePresence = m_presence };
            TransitBeginState state = new TransitBeginState(avatar);
            Assert.That(() => state.StateEntry().GetAwaiter().GetResult(), Throws.InstanceOf<InvalidOperationException>(), "the crossing is refused before it is sent: the avatar has no connection to leave by");

            state.Rollback();
            Step();

            Assert.That(Pack().OwnVelocity.WithZ(0f).Length(), Is.LessThan(0.01f), "the rollback moved the avatar back from the line; a kept velocity would run it into the same refusal");
        }
    }
}
