using System;
using System.Collections.Generic;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Physics.Manager;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Owner card 37, finding 65: an avatar sitting on the ground on a moving physical prim is carried by it as one standing still is (ADR physics/0008: the ride), and the velocity the region reports for it,
    /// which is what every viewer is sent, is the floor's. A real presence and a real character on a physical deck that the test drives at 1 m/s. On a level deck this held already: what the owner saw
    /// (the avatar fixed in the world while it sits, back on the deck when it stands) is the viewer's own ground-sit animation, whose pelvis is pinned to the point of the ground where it sat. A deck
    /// tilted by more than about 0.8 degrees left a still avatar, standing or sitting, behind: the hold on a slope took gravity's step away, the move was then an idle one, and an idle move is not made,
    /// so the floor's velocity was never added.
    /// </summary>
    [TestFixture]
    [NonParallelizable]   // the physics gravity is one setting for the process
    public class AvatarOnAMovingFloorTests
    {
        private const long TicksPerStep = JoltScene.TIMESTEP * TimeSpan.TicksPerMillisecond;
        private const float DeckSpeed = 1f;

        private Scene m_scene;
        private MockClientAPI m_client;
        private ScenePresence m_presence;
        private JoltPrim m_deck;
        private long m_clock = 1000000;
        private long m_animationClock = 5000000000L;
        private uint m_frame = 1;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19383, 1000, 1000);
            ((JoltScene)m_scene.PhysicsScene).CharacterClock = () => (ulong)Interlocked.Read(ref m_clock);
            m_client = new MockClientAPI { AgentId = UUID.Random() };
            m_presence = new ScenePresence(m_scene, 256f, m_client) { UUID = m_client.AgentId, IsChildAgent = false };
            m_presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            m_presence.AnimationClock = () => Interlocked.Read(ref m_animationClock);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private JoltScene Physics => (JoltScene)m_scene.PhysicsScene;

        private JoltCharacter Character => m_presence.PhysicsActor;

        private void Step()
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

            m_presence.UpdateMovement();
            m_presence.UpdateMovementAnimations();
        }

        private void Update(AgentManager.ControlFlags flags)
        {
            m_presence.HandleAgentUpdate(m_client, new AgentUpdateArgs
            {
                AgentID = m_client.AgentId,
                BodyRotation = Quaternion.Identity,
                HeadRotation = Quaternion.Identity,
                ControlFlags = (uint)flags,
                Far = 64f,
                CameraAtAxis = Vector3.UnitX,
                CameraLeftAxis = Vector3.UnitY,
                CameraUpAxis = Vector3.UnitZ,
            });
            m_presence.UpdateMovement();
        }

        /// <summary>A physical deck of 8 by 8 by 0.5 m, tilted about y by <paramref name="tiltDegrees"/>, 3 m above the ground; the test holds it against gravity and drives it.</summary>
        private void MakeDeck(float tiltDegrees)
        {
            float ground = (float)m_scene.Heightmap[128, 128];
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
            pbs.Scale = new Vector3(8f, 8f, 0.5f);
            BulkShapeData data = new BulkShapeData
            {
                Pbs = pbs,
                Position = new Vector3(128f, 128f, ground + 3f),
                Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, tiltDegrees * (float)Math.PI / 180f),
                Size = pbs.Scale,
                Material = Halcyon.Physics.Material.WOOD,
            };
            System.Threading.Tasks.Task<JoltPrim> add = System.Threading.Tasks.Task.Run(() => Physics.AddPrimShape("deck", JoltScene.AddPrimShapeFlags.Physical, data));
            Assert.That(add.Wait(10000), Is.True, "AddPrimShape did not finish");
            m_deck = add.Result;

            m_presence.AbsolutePosition = new Vector3(128f, 128f, ground + 3.25f + 1.2f);
            m_presence.AddToPhysicalScene(false);
        }

        /// <summary>The deck is held where it is against gravity and moved along x at <paramref name="speed"/>; returns its position.</summary>
        private Vector3 Drive(float speed)
        {
            Vector3 position = Vector3.Zero;
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                Physics.QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene =>
                {
                    scene.World.Bodies.SetGravityFactor(m_deck.Body, 0f);
                    scene.World.Bodies.SetLinearAndAngularVelocity(m_deck.Body, new System.Numerics.Vector3(speed, 0f, 0f), System.Numerics.Vector3.Zero);
                    System.Numerics.Vector3 p = scene.World.Bodies.GetPosition(m_deck.Body);
                    position = new Vector3(p.X, p.Y, p.Z);
                    done.Set();
                }));
                Assert.That(done.Wait(10000), Is.True);
            }

            return position;
        }

        /// <summary>
        /// The avatar settles on the still deck, sits on the ground if asked, and the deck is driven for 3 s; returns how far the deck and the avatar went along x, the deck's speed over the last 0.3 s (the
        /// avatar's weight on a tilted deck slows it a little within each step) and the velocity reported at the end.
        /// </summary>
        private (float deck, float avatar, float deckSpeed, Vector3 reported) Ride(float tiltDegrees, bool sit)
        {
            MakeDeck(tiltDegrees);
            Update(0);
            for (int i = 0; i < 120; i++)
            {
                Drive(0f);
                Step();
            }

            Assert.That(Character.CollidingGround, Is.True, "the avatar stands on the deck");
            if (sit)
                Update(AgentManager.ControlFlags.AGENT_CONTROL_SIT_ON_GROUND);
            Assert.That(Character.GroundSitHeld, Is.EqualTo(sit));

            float deckStart = Drive(0f).X, avatarStart = Character.Position.X;
            float deckEnd = deckStart, deckLate = deckStart;
            for (int i = 0; i < 200; i++)
            {
                deckEnd = Drive(DeckSpeed).X;
                if (i == 180)
                    deckLate = deckEnd;
                if (sit && i % 3 == 0)
                    Update(AgentManager.ControlFlags.AGENT_CONTROL_SIT_ON_GROUND);   // a viewer sends the sit control with every update while it sits
                Step();
            }

            float deckSpeed = (deckEnd - deckLate) / (19 * JoltScene.TIMESTEP_IN_SECONDS);
            TestContext.Out.WriteLine("RIDE|tilt " + tiltDegrees + "|sit " + sit + "|deck " + (deckEnd - deckStart) + " m at " + deckSpeed + " m/s|avatar " + (Character.Position.X - avatarStart) + " m|reported " + m_presence.Velocity);
            return (deckEnd - deckStart, Character.Position.X - avatarStart, deckSpeed, m_presence.Velocity);
        }

        public static IEnumerable<TestCaseData> Cases()
        {
            foreach (float tilt in new[] { 0f, 3f, 10f })
                foreach (bool sit in new[] { false, true })
                    yield return new TestCaseData(tilt, sit).SetName("Deck_tilted_" + tilt + "_degrees_" + (sit ? "sitting_on_the_ground" : "standing_still"));
        }

        /// <summary>A still avatar, standing or sitting on the ground, is carried with the deck, level or tilted (within its hold), and its reported velocity, what the viewers are sent, is the deck's.</summary>
        [TestCaseSource(nameof(Cases))]
        public void AStillAvatarIsCarriedByTheMovingDeck(float tiltDegrees, bool sit)
        {
            (float deck, float avatar, float deckSpeed, Vector3 reported) = Ride(tiltDegrees, sit);

            Assert.That(deck, Is.GreaterThan(2.5f), "the deck moved");
            Assert.That(avatar, Is.EqualTo(deck).Within(0.15f), "the avatar went with it");
            Assert.That(reported.X, Is.EqualTo(deckSpeed).Within(0.1f), "the velocity the viewers are sent is the deck's");
            Assert.That(Character.CollidingGround, Is.True, "and it is still on the deck");
            Assert.That(Character.GroundSitHeld, Is.EqualTo(sit));
        }
    }
}
