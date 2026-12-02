using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// An avatar sitting on the ground is held by its physics character (brief 79d, ADR physics/0008 item 6): the presence tells the character when it sits on the ground and when it stands, and a new
    /// character made for a sitting presence starts held. The physics side is in <c>JoltPrimTests.AvatarOnSlopes</c>.
    /// </summary>
    [TestFixture]
    public class AvatarGroundSitTests
    {
        private Scene m_scene;
        private MockClientAPI m_client;
        private ScenePresence m_presence;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19160, 1000, 1000);
            m_client = new MockClientAPI { AgentId = UUID.Random() };
            m_presence = new ScenePresence(m_scene, 256f, m_client) { UUID = m_client.AgentId, IsChildAgent = false };
            m_presence.AbsolutePosition = new Vector3(100f, 128f, 30f);
            m_presence.AddToPhysicalScene(false);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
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
        }

        [Test]
        public void SittingOnTheGroundHoldsTheCharacterAndStandingUpReleasesIt()
        {
            Assert.That(m_presence.PhysicsActor.GroundSitHeld, Is.False);

            Update(AgentManager.ControlFlags.AGENT_CONTROL_SIT_ON_GROUND);
            Assert.That(m_presence.PhysicsActor.GroundSitHeld, Is.True, "the presence told the character");

            m_presence.StandUp(false, false);
            Assert.That(m_presence.PhysicsActor.GroundSitHeld, Is.False, "and told it again on standing up");
        }

        [Test]
        public void ANewCharacterOfASittingPresenceStartsHeld()
        {
            Update(AgentManager.ControlFlags.AGENT_CONTROL_SIT_ON_GROUND);

            m_presence.AddToPhysicalScene(false);

            Assert.That(m_presence.PhysicsActor.GroundSitHeld, Is.True);
        }

        /// <summary>The constant force a presence carries (a new character restores it) is recorded by a character that is held: it is the one it has when it stands.</summary>
        [Test]
        public void ANewCharacterOfASittingPresenceRestoresItsConstantForce()
        {
            typeof(ScenePresence).GetField("m_restoredConstantForce", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(m_presence, new Vector3(300f, 0f, 0f));
            Update(AgentManager.ControlFlags.AGENT_CONTROL_SIT_ON_GROUND);

            m_presence.AddToPhysicalScene(false);

            // the force is given to the character as a command on the physics thread
            for (int i = 0; i < 200 && m_presence.PhysicsActor.ConstantForce.X != 300f; i++) System.Threading.Thread.Sleep(10);
            Assert.That(m_presence.PhysicsActor.GroundSitHeld, Is.True);
            Assert.That(m_presence.PhysicsActor.ConstantForce.X, Is.EqualTo(300f / m_presence.PhysicsActor.Mass).Within(0.01f), "recorded (as the speed it gives), though it does not act while it sits");
        }
    }
}
