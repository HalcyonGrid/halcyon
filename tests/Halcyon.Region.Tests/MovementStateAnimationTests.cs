using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The four movement states the region never entered until 10.1 (handoff brief 123 item B9b): Turning Left, Turning Right, Striding and Taking Off. A real presence and the real character run at the physics' own
    /// step on clocks the test keeps, and the avatar does what a person does: stands, turns in place (the viewer's own turn controls), walks into a wall, walks in the open, switches flight on from the ground and
    /// from the air. What it plays and what a script's llGetAnimation answers (<see cref="AnimationSet.StateName"/>) are the state's, with the state's default animation or the script's override of it.
    /// The rules, with their sources, are in docs/lsl-coverage.md (animation states).
    /// </summary>
    [TestFixture]
    [NonParallelizable]   // the physics gravity is one setting for the process
    public class MovementStateAnimationTests
    {
        private const long TicksPerStep = JoltScene.TIMESTEP * TimeSpan.TicksPerMillisecond;
        private const AgentManager.ControlFlags Fly = AgentManager.ControlFlags.AGENT_CONTROL_FLY;
        private const AgentManager.ControlFlags Forward = AgentManager.ControlFlags.AGENT_CONTROL_AT_POS;
        private const AgentManager.ControlFlags TurnLeft = AgentManager.ControlFlags.AGENT_CONTROL_TURN_LEFT;
        private const AgentManager.ControlFlags TurnRight = AgentManager.ControlFlags.AGENT_CONTROL_TURN_RIGHT;

        private Scene m_scene;
        private MockClientAPI m_client;
        private ScenePresence m_presence;
        private readonly UUID m_owner = UUID.Random();
        private long m_clock = 1000000;
        private long m_animationClock = 5000000000L;
        private uint m_frame = 1;
        private float m_ground;

        [SetUp]
        public void SetUp()
        {
            AnimationTable.Load();
            m_scene = SceneHelper.CreateFullScene(19391, 1000, 1000);
            FlattenTheTerrain();
            ((JoltScene)m_scene.PhysicsScene).CharacterClock = () => (ulong)Interlocked.Read(ref m_clock);
            ((JoltScene)m_scene.PhysicsScene).WallClock = () => new DateTime(2026, 1, 1).AddMilliseconds(Interlocked.Read(ref m_clock));
            m_client = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene };
            m_presence = new ScenePresence(m_scene, 256f, m_client) { UUID = m_client.AgentId, IsChildAgent = false };
            new SceneViewModule().AddRegion(m_scene);
            typeof(ScenePresence).GetField("m_sceneView", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(m_presence, new SceneView(m_presence, false));
            m_presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            m_presence.AnimationClock = () => Interlocked.Read(ref m_animationClock);
            m_ground = (float)m_scene.Heightmap[128, 128];
            m_presence.AbsolutePosition = new Vector3(128f, 128f, m_ground + 1.5f);
            m_presence.AddToPhysicalScene(false);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        /// <summary>The test region's own terrain is a hill; the avatar walks on a level ground (25 m) in the region and in the physics.</summary>
        private void FlattenTheTerrain()
        {
            const int size = 256;
            double[,] map = new double[size, size];
            float[] heights = new float[size * size];
            for (int x = 0; x < size; x++)
            {
                for (int y = 0; y < size; y++)
                {
                    map[x, y] = 25.0;
                    heights[y * size + x] = 25f;
                }
            }

            m_scene.Heightmap = new TerrainChannel(map);
            m_scene.PhysicsScene.TerrainChannel = m_scene.Heightmap;
            ((JoltScene)m_scene.PhysicsScene).SetTerrain(heights, 2);
        }

        private JoltScene Physics { get { return (JoltScene)m_scene.PhysicsScene; } }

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

                // What the frame loop does for a presence in a frame (Update) and what the physics thread does through its collision events; the animation is never re-evaluated here by hand, as the first version of this
                // harness did every step, which hid a Taking Off that stuck (review of item B9b). The harness's limits: its frame is the physics step (the real loop runs at its own rate), and its collision events are
                // the ones the Jolt character raises in the step; a state that ends with no frame and no collision event (and no key) would still end here only through Update.
                m_presence.UpdateMovement();
                m_presence.Update();
            }
        }

        private void Update(AgentManager.ControlFlags flags)
        {
            Quaternion rotation = Quaternion.Identity;
            m_presence.HandleAgentUpdate(m_client, new AgentUpdateArgs
            {
                AgentID = m_client.AgentId, BodyRotation = rotation, HeadRotation = rotation, ControlFlags = (uint)flags, Far = 64f,
                CameraAtAxis = Vector3.UnitX, CameraLeftAxis = Vector3.UnitY, CameraUpAxis = Vector3.UnitZ,
            });
            m_presence.UpdateMovement();
        }

        /// <summary>The stand-in viewer sends the controls every third step while they are held.</summary>
        private List<string> Hold(AgentManager.ControlFlags flags, int steps)
        {
            List<string> states = new List<string>();
            for (int i = 0; i < steps; i++)
            {
                if (i % 3 == 0)
                    Update(flags);
                Step();
                states.Add(m_presence.Animations.StateName);
            }

            return states;
        }

        private void Stand()
        {
            Update(0);
            Step(120);
            Assert.That(m_presence.Animations.StateName, Is.EqualTo("Standing"), "the setup: the avatar stands on the ground");
        }

        private static UUID Builtin(string name)
        {
            return AnimationSet.Animations.AnimsUUID[name];
        }

        private UUID Playing { get { return m_presence.Animations.DefaultAnimation.AnimID; } }

        private SceneObjectGroup Wall(float faceX)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(1f, 8f, 8f);
            SceneObjectPart root = new SceneObjectPart(m_owner, shape, new Vector3(faceX + 0.5f, 128f, m_ground + 4f), Quaternion.Identity, Vector3.Zero, false);
            root.Name = "wall";
            root.OwnerID = m_owner;
            SceneObjectGroup group = new SceneObjectGroup(root);
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        // ---- Turning Left and Turning Right

        [Test]
        public void TurningInPlaceOnTheGroundIsTurningLeftAndTurningRight()
        {
            Stand();

            List<string> left = Hold(TurnLeft, 30);
            Assert.That(left.Last(), Is.EqualTo("Turning Left"), "the viewer's turn-left control, standing on the ground");
            Assert.That(Playing, Is.EqualTo(Builtin("TURNLEFT")), "the state's default animation, turnleft");
            Assert.That(m_presence.GetAnimationArray(), Does.Contain(Builtin("TURNLEFT")), "and the viewers are told it");

            Hold(0, 30);
            Assert.That(m_presence.Animations.StateName, Is.EqualTo("Standing"), "the turn ends with the control");

            List<string> right = Hold(TurnRight, 30);
            Assert.That(right.Last(), Is.EqualTo("Turning Right"));
            Assert.That(Playing, Is.EqualTo(Builtin("TURNRIGHT")));

            Hold(0, 30);
            Assert.That(m_presence.Animations.StateName, Is.EqualTo("Standing"));
        }

        [Test]
        public void BothTurnControlsTogetherAreNoTurn()
        {
            Stand();

            Hold(TurnLeft | TurnRight, 30);

            Assert.That(m_presence.Animations.StateName, Is.EqualTo("Standing"));
        }

        [Test]
        public void AWalkIsNotATurn()
        {
            Stand();

            List<string> states = Hold(Forward | TurnLeft, 45);

            Assert.That(states.Last(), Is.EqualTo("Walking"), "turning while walking is a walk");
            Assert.That(states, Does.Not.Contain("Turning Left"));
        }

        [Test]
        public void FlyingIsNotATurnEither()
        {
            Stand();
            Hold(Fly, 90);

            List<string> states = Hold(Fly | TurnRight, 30);

            Assert.That(states, Does.Not.Contain("Turning Right"));
            Assert.That(states.Last(), Is.EqualTo("Hovering"));
        }

        // ---- Taking Off

        [Test]
        public void SwitchingFlightOnFromTheGroundIsTakingOffForAWhileThenTheFlightsOwnState()
        {
            Stand();

            List<string> states = Hold(Fly, 8);

            Assert.That(states.Distinct().First(), Is.EqualTo("Taking Off"), "the first state of a flight that starts on the ground");
            Assert.That(Playing, Is.EqualTo(Builtin("HOVER_UP")), "the state's default animation is hover_up, as the wiki's table says");
            Assert.That(m_presence.Animations.StateAnimationID, Is.EqualTo(Builtin("HOVER_UP")));

            List<string> later = Hold(Fly, 120);
            Assert.That(later.Last(), Is.EqualTo("Hovering"), "then the flight's own state");
            Assert.That(states.Concat(later).Count(s => s == "Taking Off") * JoltScene.TIMESTEP_IN_SECONDS, Is.InRange(ScenePresence.TAKEOFF_HOLD - 0.1f, ScenePresence.TAKEOFF_HOLD + 0.1f),
                "it lasts as long as the documented hold");
        }

        [Test]
        public void AFlightSwitchedOnInTheAirIsNoTakeOff()
        {
            m_presence.AbsolutePosition = new Vector3(128f, 128f, m_ground + 40f);
            Update(0);
            Step(10);

            List<string> states = Hold(Fly, 30);

            Assert.That(states, Does.Not.Contain("Taking Off"));
        }

        [Test]
        public void SwitchingFlightOffEndsTheTakeOff()
        {
            Stand();
            Hold(Fly, 6);
            Assert.That(m_presence.Animations.StateName, Is.EqualTo("Taking Off"));

            List<string> states = Hold(0, 30);

            Assert.That(states.Last(), Is.Not.EqualTo("Taking Off"), "a flight switched off is no longer taking off");
        }

        // ---- Striding

        [Test]
        public void WalkingIntoAWallIsStridingAfterTheDocumentedWait()
        {
            Wall(129f);
            Stand();

            List<string> states = Hold(Forward, 200);

            Assert.That(states.First(), Is.EqualTo("Walking"), "a walk starts as a walk");
            Assert.That(states.Last(), Is.EqualTo("Striding"), "held against the wall it makes no headway: it strides");
            Assert.That(Playing, Is.EqualTo(Builtin("STRIDE")), "the default animation of the state is stride");
            Assert.That(m_presence.GetAnimationArray(), Does.Contain(Builtin("STRIDE")));
            int firstStride = states.IndexOf("Striding");
            Assert.That(states.Skip(firstStride).All(s => s == "Striding"), Is.True, "and it stays that while it is held");

            List<string> free = Hold(0, 30);
            Assert.That(free.Last(), Is.EqualTo("Standing"), "the key let go, it stands");
        }

        [Test]
        public void WalkingInTheOpenIsNeverStriding()
        {
            Stand();

            List<string> states = Hold(Forward, 300);

            Assert.That(states, Does.Not.Contain("Striding"), "not even in the first moments of the walk, while it picks up speed");
            Assert.That(states.Last(), Is.EqualTo("Walking"));
        }

        [Test]
        public void AWallThatIsLeftBehindEndsTheStride()
        {
            Wall(129f);
            Stand();
            Hold(Forward, 200);
            Assert.That(m_presence.Animations.StateName, Is.EqualTo("Striding"), "the setup");

            m_presence.AbsolutePosition = new Vector3(100f, 128f, m_ground + 1.5f);
            List<string> states = Hold(Forward, 90);

            Assert.That(states.Last(), Is.EqualTo("Walking"), "free of the wall it walks again");
        }

        // ---- the holds end without a key change (the review of item B9b)

        [Test]
        public void TakingOffEndsWithTheFlightStillOnAndNoKeyChange()
        {
            Stand();

            List<string> states = Hold(Fly, 240);   // the viewer sends the same flags again and again: no key change

            Assert.That(states.First(), Is.EqualTo("Taking Off"));
            Assert.That(states.Last(), Is.EqualTo("Hovering"), "four seconds later the avatar hovers; it is not taking off for as long as it hovers");
            Assert.That(states.Count(s => s == "Taking Off") * JoltScene.TIMESTEP_IN_SECONDS, Is.InRange(ScenePresence.TAKEOFF_HOLD - 0.1f, ScenePresence.TAKEOFF_HOLD + 0.1f));
        }

        [Test]
        public void ANewTakeOffAfterTheFlightWasSwitchedOffAndOnAgainIsTakingOffAgain()
        {
            Stand();
            Hold(Fly, 240);
            Hold(0, 240);   // down to the ground, standing
            Assert.That(m_presence.Animations.StateName, Is.EqualTo("Standing"), "the setup");

            List<string> states = Hold(Fly, 240);

            Assert.That(states.First(), Is.EqualTo("Taking Off"));
            Assert.That(states.Last(), Is.EqualTo("Hovering"));
        }

        // ---- the override of each

        private static IEnumerable<TestCaseData> States()
        {
            yield return new TestCaseData("Turning Left", "TURNLEFT");
            yield return new TestCaseData("Turning Right", "TURNRIGHT");
            yield return new TestCaseData("Striding", "STRIDE");
            yield return new TestCaseData("Taking Off", "HOVER_UP");
        }

        private void Enter(string state)
        {
            switch (state)
            {
                case "Turning Left":
                    Stand();
                    Hold(TurnLeft, 30);
                    break;
                case "Turning Right":
                    Stand();
                    Hold(TurnRight, 30);
                    break;
                case "Striding":
                    Wall(129f);
                    Stand();
                    Hold(Forward, 200);
                    break;
                default:
                    Stand();
                    Hold(Fly, 6);
                    break;
            }
        }

        [TestCaseSource(nameof(States))]
        public void AnOverrideOfTheStateIsWhatIsPlayedAndTheStateIsStillTheState(string state, string builtin)
        {
            UUID dance = Builtin("DANCE1");
            Assert.That(m_presence.SetAnimationOverride(state, dance, "dance1", UUID.Random()), Is.Empty);

            Enter(state);

            Assert.That(m_presence.Animations.StateName, Is.EqualTo(state), "what llGetAnimation answers is the state");
            Assert.That(Playing, Is.EqualTo(dance), "the script's animation is played in place of the default");
            Assert.That(m_presence.Animations.StateAnimationID, Is.EqualTo(Builtin(builtin)), "the built-in animation of the state is kept as the state");
            Assert.That(m_presence.GetAnimationArray(), Does.Contain(dance));
            Assert.That(m_presence.GetAnimationArray(), Does.Not.Contain(Builtin(builtin)), "the default one is not played beside it");
        }

        [TestCaseSource(nameof(States))]
        public void ResettingTheOverrideOfTheStateInTheStateGivesTheDefaultAtOnce(string state, string builtin)
        {
            UUID dance = Builtin("DANCE1");
            Assert.That(m_presence.SetAnimationOverride(state, dance, "dance1", UUID.Random()), Is.Empty);
            Enter(state);
            Assert.That(Playing, Is.EqualTo(dance), "the setup");

            Assert.That(m_presence.ResetAnimationOverride(state), Is.Empty);

            Assert.That(Playing, Is.EqualTo(Builtin(builtin)));
            Assert.That(m_presence.Animations.StateName, Is.EqualTo(state), "and it is still in the state");
        }

        [Test]
        public void AnOverrideOfHoveringUpDoesNotTouchTakingOffAndTheOtherWayAround()
        {
            UUID dance = Builtin("DANCE2");
            Assert.That(m_presence.SetAnimationOverride("Hovering Up", dance, "dance2", UUID.Random()), Is.Empty);

            Enter("Taking Off");

            Assert.That(m_presence.Animations.StateName, Is.EqualTo("Taking Off"));
            Assert.That(Playing, Is.EqualTo(Builtin("HOVER_UP")), "two states with one default animation are two states");
        }

        [Test]
        public void TheStateAMovementAnimationSetDirectlyBelongsTo()
        {
            m_presence.TrySetMovementAnimation("TAKEOFF");
            Assert.That(m_presence.Animations.StateName, Is.EqualTo("Taking Off"));
            Assert.That(Playing, Is.EqualTo(Builtin("HOVER_UP")));

            m_presence.TrySetMovementAnimation("HOVER_UP");
            Assert.That(m_presence.Animations.StateName, Is.EqualTo("Hovering Up"), "the same animation, the other state");

            m_presence.TrySetMovementAnimation("STRIDE");
            Assert.That(m_presence.Animations.StateName, Is.EqualTo("Striding"));
            m_presence.TrySetMovementAnimation("TURNLEFT");
            Assert.That(m_presence.Animations.StateName, Is.EqualTo("Turning Left"));
            m_presence.TrySetMovementAnimation("TURNRIGHT");
            Assert.That(m_presence.Animations.StateName, Is.EqualTo("Turning Right"));
        }
    }
}
