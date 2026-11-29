using System;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Brief 112 (the owner's decision of 2026-11-29): the jump key is the designed jump, a take-off of sqrt(2 g x 0.5 L) that rises half the hip height (about 0.46 m with the default shape, 0.50 m at the middle sliders; ADR physics/0007
    /// item 8), straight up whatever the camera's pitch, and walking keeps it. Run through the presence and the real character, with the physics stepped at its own 15 ms step on a clock the test keeps.
    /// Before this the key also gave an old 8 m/s impulse that Jump's own guard then refused to add to: a jump of about 3 m.
    /// </summary>
    [TestFixture]
    [NonParallelizable]   // the region gravity of the physics is one setting for the process; one test changes it
    public class AvatarJumpPhysicsTests
    {
        private Scene m_scene;
        private MockClientAPI m_client;
        private ScenePresence m_presence;
        private long m_clock = 1000000;
        private uint m_frame = 1;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19162, 1000, 1000);
            ((JoltScene)m_scene.PhysicsScene).CharacterClock = () => (ulong)Interlocked.Read(ref m_clock);
            m_client = new MockClientAPI { AgentId = UUID.Random() };
            m_presence = new ScenePresence(m_scene, 256f, m_client) { UUID = m_client.AgentId, IsChildAgent = false };
            m_presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            float ground = (float)m_scene.Heightmap[128, 128];
            m_presence.AbsolutePosition = new Vector3(128f, 128f, ground + 1.5f);
            m_presence.AddToPhysicalScene(false);
        }

        [TearDown]
        public void TearDown()
        {
            Halcyon.Physics.Settings.Instance.Gravity = -9.8f;
            SceneHelper.TearDownScene(m_scene);
        }

        private void Step(int frames)
        {
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                ((JoltScene)m_scene.PhysicsScene).QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene =>
                {
                    for (int i = 0; i < frames; i++)
                    {
                        Interlocked.Add(ref m_clock, JoltScene.TIMESTEP);
                        scene.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, m_frame++, false);
                    }
                    done.Set();
                }));
                Assert.That(done.Wait(30000), Is.True, "the physics steps did not run");
            }
        }

        private static Quaternion Pose(float yawDegrees, float pitchDegrees)
        {
            double y = yawDegrees * Math.PI / 180.0, p = pitchDegrees * Math.PI / 180.0;
            Vector3 at = new Vector3((float)(Math.Cos(p) * Math.Cos(y)), (float)(Math.Cos(p) * Math.Sin(y)), (float)-Math.Sin(p));
            Vector3 left = new Vector3((float)-Math.Sin(y), (float)Math.Cos(y), 0f);
            Vector3 up = Vector3.Cross(at, left);
            return Util.Axes2Rot(at, left, up);
        }

        private void Update(AgentManager.ControlFlags flags, Quaternion rotation, bool mouseLook = false)
        {
            if (mouseLook) flags |= AgentManager.ControlFlags.AGENT_CONTROL_MOUSELOOK;
            m_presence.HandleAgentUpdate(m_client, new AgentUpdateArgs
            {
                AgentID = m_client.AgentId,
                BodyRotation = rotation,
                HeadRotation = rotation,
                ControlFlags = (uint)flags,
                Far = 64f,
                CameraAtAxis = Vector3.UnitX * rotation,
                CameraLeftAxis = Vector3.UnitY * rotation,
                CameraUpAxis = Vector3.UnitZ * rotation,
            });
            m_presence.UpdateMovement();   // the scene's heartbeat hands the movement the keys asked for to the character
        }

        /// <summary>Stands the avatar on the ground, presses the keys for 0.1 s, then lets go and follows the rise: the apex above the start, the horizontal distance at the apex and at the end.</summary>
        private void Jump(AgentManager.ControlFlags keys, Quaternion pose, bool mouseLook, out float apex, out float horizontalAtApex, out Vector3 start, out Vector3 atApex)
        {
            Update(0, pose, mouseLook);
            Step(120);
            JoltCharacter pa = m_presence.PhysicsActor;
            start = pa.Position;
            Assert.That(pa.CollidingGround, Is.True, "the avatar stands on the ground before the jump");

            Update(keys, pose, mouseLook);
            apex = 0f;
            atApex = start;
            for (int i = 0; i < 120; i++)
            {
                if (i == 6) Update(0, pose, mouseLook);   // the key released after about 0.1 s
                Step(1);
                Vector3 p = pa.Position;
                if (p.Z - start.Z > apex)
                {
                    apex = p.Z - start.Z;
                    atApex = p;
                }
            }
            horizontalAtApex = new Vector3(atApex.X - start.X, atApex.Y - start.Y, 0f).Length();
        }

        private float DesignedRise { get { return 0.5f * m_presence.AvatarHipHeight; } }

        [TestCase(0f, false)]
        [TestCase(60f, false)]
        [TestCase(89f, false)]
        [TestCase(-60f, false)]
        [TestCase(-89f, false)]
        [TestCase(89f, true)]
        [TestCase(-89f, true)]
        public void TheJumpKeyRisesHalfTheHipHeightStraightUpAtAnyPitch(float pitch, bool mouseLook)
        {
            Jump(AgentManager.ControlFlags.AGENT_CONTROL_UP_POS, Pose(0f, pitch), mouseLook, out float apex, out float horizontal, out _, out _);

            TestContext.Out.WriteLine("JUMP pitch " + pitch + " mouselook " + mouseLook + ": apex " + apex + " m, designed " + DesignedRise + " m, horizontal " + horizontal + " m");
            Assert.That(apex, Is.EqualTo(DesignedRise).Within(0.01f), "the designed jump, half the hip height");
            Assert.That(horizontal, Is.LessThanOrEqualTo(0.01f), "straight up");
        }

        [TestCase(0f)]
        [TestCase(60f)]
        [TestCase(-60f)]
        [TestCase(89f)]
        public void AJumpWhileWalkingIsTheSameJumpAlongTheHeading(float pitch)
        {
            // yaw 90 degrees: the heading is +Y whatever the pitch
            Jump(AgentManager.ControlFlags.AGENT_CONTROL_UP_POS | AgentManager.ControlFlags.AGENT_CONTROL_AT_POS, Pose(90f, pitch), false, out float apex, out _, out Vector3 start, out Vector3 atApex);

            TestContext.Out.WriteLine("WALKJUMP pitch " + pitch + ": apex " + apex + " m, moved " + (atApex - start));
            Assert.That(apex, Is.EqualTo(DesignedRise).Within(0.01f), "the same rise while walking");
            Assert.That(atApex.Y - start.Y, Is.GreaterThan(0.05f), "it moved along the heading (+Y)");
            Assert.That(Math.Abs(atApex.X - start.X), Is.LessThan(0.02f), "and not sideways");
        }

        /// <summary>The jump follows the body and the world: the apex is half the hip height of the avatar's shape, whatever the region's gravity (the take-off is sqrt(2 g x 0.5 L)).</summary>
        [TestCase((byte)0, (byte)0, -9.8f, 0f)]
        [TestCase((byte)127, (byte)127, -9.8f, 60f)]
        [TestCase((byte)255, (byte)255, -9.8f, 0f)]
        [TestCase((byte)255, (byte)255, -9.8f, -60f)]
        [TestCase((byte)0, (byte)0, -4.9f, 0f)]
        [TestCase((byte)127, (byte)127, -4.9f, 0f)]
        [TestCase((byte)255, (byte)255, -4.9f, 60f)]
        [TestCase((byte)127, (byte)127, -19.6f, 0f)]
        [TestCase((byte)0, (byte)255, -19.6f, 60f)]
        [TestCase((byte)255, (byte)0, -3.7f, 0f)]
        public void TheApexIsHalfTheHipHeightOfTheBodyWhateverTheRegionsGravity(byte height, byte legs, float gravity, float pitch)
        {
            byte[] sliders = AvatarAppearance.GetDefaultVisualParams();
            sliders[AvatarBody.BodyHeight] = height;
            sliders[AvatarBody.LegLength] = legs;
            m_presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, sliders);
            Halcyon.Physics.Settings.Instance.Gravity = gravity;
            float hip = AvatarBody.HipHeight(sliders);
            Assert.That(m_presence.AvatarHipHeight, Is.EqualTo(hip).Within(1e-4f), "the presence has the hip height of the sliders");

            Jump(AgentManager.ControlFlags.AGENT_CONTROL_UP_POS, Pose(0f, pitch), false, out float apex, out float horizontal, out _, out _);

            TestContext.Out.WriteLine("BODYJUMP height " + height + " legs " + legs + " g " + gravity + " pitch " + pitch + ": hip " + hip + " apex " + apex + " designed " + (0.5f * hip));
            Assert.That(apex, Is.EqualTo(0.5f * hip).Within(0.01f), "half the hip height");
            Assert.That(horizontal, Is.LessThanOrEqualTo(0.01f), "straight up");
        }
    }
}
