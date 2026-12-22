using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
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
    /// Brief 123, the owner's repro of 2026-12-21: an avatar falls to the ground, walks forward a little, lets the control go, and stands still while a walking animation keeps playing. A real presence and the real
    /// character run at the physics' own step on clocks the test keeps, as in <see cref="MovementStateAnimationTests"/>: the animation is never re-evaluated by hand, only by what the running region does (the
    /// frame's <see cref="ScenePresence.Update"/>, the key and flight changes of an agent update and the collision events the character raises). The ground matters: the character reports a collision every third or
    /// fourth step while it is moved, and an avatar that stands on ground that is not exactly level is held still by the slope's friction (its move is not made), so it raises none; whatever state it is in then
    /// is kept until the next key. The tests run on the region's default terrain (a hill, so a slope) and on a level plane as the control.
    /// </summary>
    [TestFixture]
    [NonParallelizable]   // the physics gravity is one setting for the process
    public class StandingWalkAnimationTests
    {
        private const long TicksPerStep = JoltScene.TIMESTEP * TimeSpan.TicksPerMillisecond;
        private const AgentManager.ControlFlags Forward = AgentManager.ControlFlags.AGENT_CONTROL_AT_POS;

        private Scene m_scene;
        private MockClientAPI m_client;
        private ScenePresence m_presence;
        private readonly UUID m_owner = UUID.Random();
        private long m_clock = 1000000;
        private long m_animationClock = 5000000000L;
        private uint m_frame = 1;
        private float m_ground;
        private bool m_flat;

        private static readonly FieldInfo MovementField = typeof(ScenePresence).GetField("m_movementAnimation", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo PersistField = typeof(ScenePresence).GetField("m_animPersistUntil", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo StrideField = typeof(ScenePresence).GetField("m_strideSince", BindingFlags.NonPublic | BindingFlags.Instance);

        private void Build(bool flat, float x, float y)
        {
            m_flat = flat;
            AnimationTable.Load();
            m_scene = SceneHelper.CreateFullScene(19392, 1000, 1000);
            if (flat)
                FlattenTheTerrain();
            ((JoltScene)m_scene.PhysicsScene).CharacterClock = () => (ulong)Interlocked.Read(ref m_clock);
            ((JoltScene)m_scene.PhysicsScene).WallClock = () => new DateTime(2026, 1, 1).AddMilliseconds(Interlocked.Read(ref m_clock));
            m_client = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene };
            m_presence = new ScenePresence(m_scene, 256f, m_client) { UUID = m_client.AgentId, IsChildAgent = false };
            new SceneViewModule().AddRegion(m_scene);
            typeof(ScenePresence).GetField("m_sceneView", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(m_presence, new SceneView(m_presence, false));
            m_presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            m_presence.AnimationClock = () => Interlocked.Read(ref m_animationClock);
            m_ground = (float)m_scene.Heightmap[(int)x, (int)y];
        }

        [TearDown]
        public void TearDown()
        {
            if (m_scene != null)
                SceneHelper.TearDownScene(m_scene);
            m_scene = null;
        }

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
            m_presence.Update();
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

        private string Movement { get { return (string)MovementField.GetValue(m_presence); } }

        private static string NameOf(UUID id)
        {
            return AnimationSet.Animations.AnimsNames.TryGetValue(id, out string name) ? name : "(" + id + ")";
        }

        /// <summary>The animations the viewer is told, the movement animation first.</summary>
        private string Playing()
        {
            return string.Join("+", m_presence.GetAnimationArray().Where(id => id != UUID.Zero).Select(NameOf));
        }

        /// <summary>The result of one run: the changes of the viewer's animation set and of the movement state, with the times from touchdown, and the final state.</summary>
        private sealed class Result
        {
            public string Timeline = "";
            public string FinalMovement;
            public string FinalPlaying;
            public float FinalSpeed;
            public float FallSeconds;
        }

        /// <summary>
        /// Drops the avatar at (x, y) from <paramref name="height"/> metres over the ground, with no key; the forward key goes down <paramref name="pressAt"/> seconds after touchdown for
        /// <paramref name="holdFor"/> seconds, then up; the run goes on until <paramref name="after"/> seconds after the key came up. The stand-in viewer sends the controls every third step while they are held.
        /// </summary>
        private Result Run(float height, float pressAt, float holdFor, float after, float x = 128f, float y = 128f, bool flat = true, bool primFloor = false)
        {
            Build(flat, x, y);
            if (primFloor)
            {
                // a flat prim floor 40 m by 40 m, its top 0.5 m over the ground, where the avatar stands and falls
                PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
                shape.Scale = new Vector3(40f, 40f, 0.5f);
                SceneObjectPart root = new SceneObjectPart(m_owner, shape, new Vector3(x, y, m_ground + 0.25f), Quaternion.Identity, Vector3.Zero, false);
                root.Name = "floor";
                root.OwnerID = m_owner;
                m_scene.AddNewSceneObject(new SceneObjectGroup(root), false);
                for (int i = 0; i < 30; i++)
                    Step();
                m_ground += 0.5f;
            }

            m_presence.AbsolutePosition = new Vector3(x, y, m_ground + 1.5f);
            m_presence.AddToPhysicalScene(false);
            JoltCharacter pa = m_presence.PhysicsActor;
            Update(0);
            for (int i = 0; i < 120; i++)
                Step();
            float rest = pa.Position.Z;
            // The owner's take-off: fly, climb with the up key to the height, hover, then let the flight go with no key (as the ladder of falls does)
            Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY | AgentManager.ControlFlags.AGENT_CONTROL_UP_POS);
            for (int i = 0; i < 20; i++)
                Step();
            int guard = 0;
            while (Math.Abs(pa.Position.Z - rest - height) > 0.15f && guard++ < 3000)
            {
                bool below = pa.Position.Z - rest < height;
                Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY | (below ? AgentManager.ControlFlags.AGENT_CONTROL_UP_POS : AgentManager.ControlFlags.AGENT_CONTROL_UP_NEG));
                Step();
            }

            Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY);
            for (int i = 0; i < 60; i++)
                Step();
            Update(0);

            Result r = new Result();
            StringBuilder s = new StringBuilder();
            string last = null;
            float time = 0f;
            float? touched = null;
            bool pressed = false, released = false;
            float releasedAt = float.MaxValue;
            int sent = 0;
            // the time axis is reset at the touchdown, so the log is kept raw and printed at the end
            List<(float T, string Line)> raw = new List<(float, string)>();
            int steps = 0;
            while (steps++ < 6000)
            {
                if (!pressed && touched.HasValue && time - touched.Value >= pressAt)
                {
                    pressed = true;
                    releasedAt = time + holdFor;
                }

                if (pressed && !released && time >= releasedAt)
                {
                    released = true;
                    Update(0);
                    raw.Add((time, "  key up"));
                }
                else if (pressed && !released && sent++ % 3 == 0)
                {
                    Update(Forward);
                }

                Step();
                time += JoltScene.TIMESTEP_IN_SECONDS;
                if (touched == null && pa.CollidingGround)
                    touched = time;

                string line = Movement + " | " + Playing() + " | " + m_presence.Animations.StateName + (pa.IsColliding ? "" : " | air") + (pa.Perched != Perch.None ? " | " + pa.Perched : "");
                if (line != last)
                {
                    raw.Add((time, line));
                    last = line;
                }

                if (released && time >= releasedAt + after)
                    break;
            }

            float t0 = touched ?? 0f;
            r.FallSeconds = t0;
            foreach ((float t, string line) in raw)
                s.Append((t - t0).ToString("+0.00;-0.00", CultureInfo.InvariantCulture)).Append(' ').Append(line).Append('\n');
            r.Timeline = s.ToString();
            r.FinalMovement = Movement;
            r.FinalPlaying = Playing();
            r.FinalSpeed = pa.Velocity.Length();
            return r;
        }

        private void StandOn(bool flat, float x, float y)
        {
            Build(flat, x, y);
            m_presence.AbsolutePosition = new Vector3(x, y, m_ground + 1.5f);
            m_presence.AddToPhysicalScene(false);
            Update(0);
            for (int i = 0; i < 120; i++)
                Step();
        }

        /// <summary>
        /// The viewer sets its turn control while its avatar's pelvis lags the way the body faces (Firestorm, LLVOAvatar::updateOrientation), which is also when a walk is let go: the update that lets the forward
        /// key go can carry the turn control, and a later one does not. The state Turning Left or Right the first one gave must end with the second, on ground that is a slope as on a plane. It did not on a slope
        /// (10.1.0 development: Turning Left and Right, brief 123 item B9b, the state was read at the update of the key and again only at the next key or collision), and the avatar stood still turning (walking) in place.
        /// </summary>
        [Test, Combinatorial]
        public void AWalkLetGoWithATurnControlSetStandsWhenTheTurnControlGoes(
            [Values(AgentManager.ControlFlags.AGENT_CONTROL_TURN_LEFT, AgentManager.ControlFlags.AGENT_CONTROL_TURN_RIGHT)] AgentManager.ControlFlags turn,
            [Values(1, 12)] int framesOfTurn,
            [Values(false, true)] bool flat)
        {
            StandOn(flat, 128f, 72f);
            for (int i = 0; i < 45; i++)
            {
                if (i % 3 == 0)
                    Update(Forward);
                Step();
            }

            Assert.That(Movement, Is.EqualTo("WALK"), "the setup: the avatar walks");
            Update(turn);   // the key is let go with the turn control still set
            for (int i = 0; i < framesOfTurn; i++)
            {
                if (i % 3 == 0)
                    Update(turn);
                Step();
            }

            Update(0);   // the viewer's pelvis has caught up: the turn control goes
            for (int i = 0; i < 60; i++)   // a second
                Step();

            Assert.That(Movement, Is.EqualTo("STAND"), "the turn control is gone: the avatar stands, and the viewer is told so");
            Assert.That(Playing(), Is.EqualTo("STAND"));
        }

        /// <summary>An avatar that stands still turns in place when the viewer's turn control says so, on a slope as on a plane: the state follows the control, with no key and no collision event to read it at.</summary>
        [Test, Combinatorial]
        public void AStandingAvatarTurnsInPlaceOnASlopeToo(
            [Values(AgentManager.ControlFlags.AGENT_CONTROL_TURN_LEFT, AgentManager.ControlFlags.AGENT_CONTROL_TURN_RIGHT)] AgentManager.ControlFlags turn,
            [Values(false, true)] bool flat)
        {
            StandOn(flat, 128f, 72f);
            Update(turn);
            for (int i = 0; i < 12; i++)
            {
                if (i % 3 == 0)
                    Update(turn);
                Step();
            }

            Assert.That(Movement, Is.EqualTo(turn == AgentManager.ControlFlags.AGENT_CONTROL_TURN_LEFT ? "TURNLEFT" : "TURNRIGHT"), "the avatar turns in place");
            Update(0);
            for (int i = 0; i < 60; i++)
                Step();

            Assert.That(Movement, Is.EqualTo("STAND"), "and stands when the control goes");
        }

        /// <summary>
        /// A known limit of the avatar (to be rebuilt in 10.2), pinned here so that the rebuild shows it: the landing animations are held for a time (LAND 0.45 s, SOFT_LAND 1.16 s, STANDUP 2.47 s), the hold
        /// is not re-read when it ends, and on a slope no collision event comes to read it. A forward key tapped and let go inside the hold leaves the avatar in its landing animation (which the viewer plays once)
        /// until its next key. On a plane the character's collision events end the hold a moment after it runs out, which is why it shows only on land that is not level.
        /// </summary>
        [Test]
        public void KnownLimit_AKeyTappedAndLetGoInsideTheLandingHoldLeavesTheLandingStateOnASlope()
        {
            Result r = Run(20f, 0.2f, 1.0f, 6f, 128f, 128f, flat: false);
            TestContext.Out.WriteLine(r.Timeline);
            Assert.That(r.FinalMovement, Is.EqualTo("STANDUP"), "the landing of a fall of 20 m is still the state six seconds on, whose hold ran out after 2.5 s");

            Result onAPlane = Run(20f, 0.2f, 1.0f, 6f, 128f, 128f, flat: true);
            Assert.That(onAPlane.FinalMovement, Is.EqualTo("STAND"), "the plane's collision events read the hold's end: the control");
        }
    }
}
