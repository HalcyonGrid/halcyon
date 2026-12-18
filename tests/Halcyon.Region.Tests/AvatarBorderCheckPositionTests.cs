using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The border check reads the avatar's position as the physics has it, not as the scene's heartbeat last copied it: that copy is made after the check, so it is a heartbeat old, and a
    /// crossing read from it started a heartbeat late (found by measuring crossings against the last release of the old line, 2026-12-05).
    /// </summary>
    [TestFixture]
    public class AvatarBorderCheckPositionTests
    {
        private Scene m_scene;
        private ScenePresence m_presence;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19391, 1000, 1000);
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random() };
            m_presence = new ScenePresence(m_scene, 256f, client) { UUID = client.AgentId, IsChildAgent = false };
            m_presence.initializeScenePresence(client, m_scene.RegionInfo, m_scene);   // the border check asks the region for its neighbours
            m_presence.AbsolutePosition = new Vector3(128f, 128f, 30f);
            m_presence.AddToPhysicalScene(false);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [Test]
        public void AnAvatarPastTheEdgeInThePhysicsIsCaughtInTheSameHeartbeat()
        {
            // The physics step moved the avatar past the east edge; the scene has not copied that yet. The region has no neighbour, so the check, once it sees the avatar outside, puts it
            // back 3 m inside the edge it passed. An avatar moving steadily asks for no terse update, which would copy the position; setting it here would ask for one, so the presence
            // stops listening first.
            m_presence.PhysicsActor.OnRequestTerseUpdate -= m_presence.SendPhysicsTerseUpdate;
            m_presence.PhysicsActor.Position = new Vector3(256.2f, 128f, 30f);
            Assert.That(m_presence.AbsolutePosition.X, Is.EqualTo(128f).Within(0.001f), "the scene still has the last heartbeat's position");

            m_presence.Update();

            Assert.That(m_presence.AbsolutePosition.X, Is.EqualTo(253.2f).Within(0.01f), "caught by this heartbeat's check, not left outside for the next");
            Assert.That(m_presence.AbsolutePosition.Y, Is.EqualTo(128f).Within(0.01f));
        }
    }
}
