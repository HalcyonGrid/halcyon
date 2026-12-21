using System;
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
    /// Brief 123, the owner's recording of 2026-12-21: on open grass with gentle humps (a fraction of a degree to a few degrees) an avatar walked in place for
    /// seven seconds and a hovering one would not settle. The slope hold (ADR physics/0008 item 5, <c>JoltCharacter.HoldOrSlideOnSlope</c>) acts only on a still avatar on the ground, so it is no part of a walk or
    /// of a hover: these tests keep that so, on land of the humps' kind, with a real presence and a real character.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class WalkingOnGentleLandTests
    {
        private const int Size = 256;
        private const long TicksPerStep = JoltScene.TIMESTEP * TimeSpan.TicksPerMillisecond;

        private Scene m_scene;
        private MockClientAPI m_client;
        private ScenePresence m_presence;
        private long m_clock = 1000000;
        private long m_animationClock = 5000000000L;
        private uint m_frame = 1;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19384, 1000, 1000);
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

        /// <summary>Land at 26 m with humps of <paramref name="amplitude"/> m and a wavelength of <paramref name="wavelength"/> m along x and y (steepest slope: 2 pi amplitude / wavelength).</summary>
        private void Humps(double amplitude, double wavelength)
        {
            double[,] map = new double[Size, Size];
            float[] heights = new float[Size * Size];
            for (int x = 0; x < Size; x++)
            {
                for (int y = 0; y < Size; y++)
                {
                    double h = 26.0 + amplitude * Math.Sin(2 * Math.PI * x / wavelength) * Math.Cos(2 * Math.PI * y / wavelength);
                    map[x, y] = h;
                    heights[y * Size + x] = (float)h;
                }
            }

            m_scene.Heightmap = new TerrainChannel(map);
            Physics.SetTerrain(heights, 2);
        }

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

        private void Place(float x, float y, float height)
        {
            m_presence.AbsolutePosition = new Vector3(x, y, height);
            m_presence.AddToPhysicalScene(false);
            Update(0);
            for (int i = 0; i < 100; i++) Step();
        }

        private float Walk(double amplitude, double wavelength, float seconds)
        {
            Humps(amplitude, wavelength);
            float ground = (float)m_scene.Heightmap[20, 134];
            Place(20f, 134f, ground + 1.5f);
            float start = m_presence.PhysicsActor.Position.X;
            int steps = (int)(seconds * 1000f / JoltScene.TIMESTEP);
            for (int i = 0; i < steps; i++)
            {
                Update(AgentManager.ControlFlags.AGENT_CONTROL_AT_POS);
                Step();
            }

            return m_presence.PhysicsActor.Position.X - start;
        }

        [TestCase(0.0, 64.0, TestName = "AnAvatarWalksAtTheSameSpeedOnLevelLand")]
        [TestCase(0.2, 64.0, TestName = "AnAvatarWalksAtTheSameSpeedOnHumpsOfAboutOneDegree")]
        [TestCase(1.5, 64.0, TestName = "AnAvatarWalksAtTheSameSpeedOnHumpsOfAboutEightDegrees")]
        [TestCase(3.0, 64.0, TestName = "AnAvatarWalksAtTheSameSpeedOnHumpsOfAboutSixteenDegrees")]
        public void AnAvatarWalksAtTheSameSpeed(double amplitude, double wavelength)
        {
            float moved = Walk(amplitude, wavelength, 6f);
            TestContext.Out.WriteLine($"amplitude {amplitude}: moved {moved:F2} m in 6 s");
            Assert.That(moved, Is.GreaterThan(7.5f), "an avatar walking for six seconds covers about 8.6 m, as it does on level land (a walk is 1.44 m/s here), humps or none");
        }

        [TestCase(0.2, 64.0)]
        [TestCase(3.0, 64.0)]
        public void AnAvatarThatFliesLowAndLetsGoHoversWhereItIs(double amplitude, double wavelength)
        {
            Humps(amplitude, wavelength);
            float ground = (float)m_scene.Heightmap[98, 136];
            Place(98f, 136f, ground + 1.5f);
            Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY | AgentManager.ControlFlags.AGENT_CONTROL_UP_POS);
            for (int i = 0; i < 40; i++) Step();
            Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY);
            for (int i = 0; i < 100; i++) Step();
            float lowest = float.MaxValue, highest = float.MinValue;
            for (int i = 0; i < 300; i++)
            {
                Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY);
                Step();
                lowest = Math.Min(lowest, m_presence.PhysicsActor.Position.Z);
                highest = Math.Max(highest, m_presence.PhysicsActor.Position.Z);
            }

            TestContext.Out.WriteLine($"hover between {lowest:F3} and {highest:F3}, flying {m_presence.PhysicsActor.Flying}");
            Assert.That(m_presence.PhysicsActor.Flying, Is.True);
            Assert.That(highest - lowest, Is.LessThan(0.05f), "a hovering avatar does not bob");
        }
    }
}
