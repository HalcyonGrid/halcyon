using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// State an avatar has that its physics character must be given each time one is made: the character is new after a region crossing (the
    /// state travels in the child agent update and is applied to the presence) and after a teleport, and a viewer's SetAlwaysRun can arrive
    /// before there is a character at all (handoff brief 63a2).
    /// </summary>
    [TestFixture]
    public class AvatarPhysicsStateTests
    {
        private Scene m_scene;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19158, 1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private ScenePresence PresenceAt(float x)
        {
            ScenePresence presence = new ScenePresence(m_scene, 256f, new MockClientAPI());
            presence.AbsolutePosition = new Vector3(x, 128f, 30f);
            return presence;
        }

        [Test]
        public void ANewCharacterRunsWhenTheAvatarWasToldToRun()
        {
            // As after a crossing: the run state is on the presence (ChildAgentDataUpdate2 set it from AgentData.AlwaysRun) and there is no character yet.
            ScenePresence presence = PresenceAt(128f);
            presence.SetAlwaysRun = true;
            Assert.That(presence.PhysicsActor, Is.Null);

            presence.AddToPhysicalScene(false);

            Assert.That(presence.PhysicsActor.SetAlwaysRun, Is.True, "the new character runs");
            Assert.That(presence.SetAlwaysRun, Is.True);
        }

        [Test]
        public void ARemadeCharacterKeepsTheRunState()
        {
            ScenePresence presence = PresenceAt(100f);
            presence.AddToPhysicalScene(false);
            presence.SetAlwaysRun = true;
            Assert.That(presence.PhysicsActor.SetAlwaysRun, Is.True);

            // A second AddToPhysicalScene removes the character and makes another (RestoreInCurrentScene, a failed crossing).
            presence.AddToPhysicalScene(false);

            Assert.That(presence.PhysicsActor.SetAlwaysRun, Is.True);
        }

        [Test]
        public void ANewCharacterWalksWhenTheAvatarWasNotToldToRun()
        {
            ScenePresence presence = PresenceAt(128f);
            presence.SetAlwaysRun = false;

            presence.AddToPhysicalScene(false);

            Assert.That(presence.PhysicsActor.SetAlwaysRun, Is.False);
        }
    }
}
