using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The terse update an avatar's physics asks for (it hit a wall) is sent with the avatar's
    /// position as the physics has it, not as the scene last copied it (up to a heartbeat ago).
    /// </summary>
    [TestFixture]
    public class AvatarTerseUpdatePositionTests
    {
        private Scene m_scene;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19157, 1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [Test]
        public void ATerseUpdateRequestedByThePhysicsCarriesThePhysicsPositionNotTheLastHeartbeats()
        {
            ScenePresence presence = new ScenePresence(m_scene, 256f, new MockClientAPI());
            presence.AbsolutePosition = new Vector3(128f, 128f, 30f);
            presence.AddToPhysicalScene(false);

            // The avatar moves in the physics step (it stopped at a wall); the scene's heartbeat has not copied that yet.
            Vector3 stopped = new Vector3(131.8f, 128f, 30f);
            presence.PhysicsActor.Position = stopped;
            Assert.That(presence.AbsolutePosition.X, Is.EqualTo(128f).Within(0.001f), "the presence still has the heartbeat's position");

            // The physics asks for the update, as it does when an avatar's velocity changes sharply.
            presence.PhysicsActor.RequestPhysicsTerseUpdate();

            Assert.That(presence.AbsolutePosition.X, Is.EqualTo(stopped.X).Within(0.001f), "the update is built from the physics position");
            Assert.That(presence.AbsolutePosition.Y, Is.EqualTo(stopped.Y).Within(0.001f));
        }
    }
}
