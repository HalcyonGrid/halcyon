using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Brief 79b stage 1 (ADR physics/0007 item 7): the physics character of an avatar weighs what its sliders say, from the first moment it exists, and a shape changed in a session
    /// changes the weight at the next appearance message. The same number is the presence's own (<c>AvatarMass</c>), which <c>llGetObjectMass</c> and an attachment's <c>llGetMass</c> answer.
    /// </summary>
    [TestFixture]
    public class AvatarBodyPhysicsTests
    {
        private Scene m_scene;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19159, 1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private static byte[] Sliders(byte fat)
        {
            byte[] vp = AvatarAppearance.GetDefaultVisualParams();
            vp[AvatarBody.BodyFat] = fat;
            return vp;
        }

        private ScenePresence Presence(byte[] visualParams)
        {
            ScenePresence presence = new ScenePresence(m_scene, 256f, new MockClientAPI());
            presence.Appearance = visualParams == null ? new AvatarAppearance() : new AvatarAppearance(UUID.Zero, null, null, visualParams);
            presence.IsChildAgent = false;      // a root agent, the one a physics character is for
            presence.AbsolutePosition = new Vector3(128f, 128f, 30f);
            return presence;
        }

        [Test]
        public void TheCharacterIsMadeWithTheMassOfTheSliders()
        {
            byte[] sliders = Sliders(220);
            ScenePresence presence = Presence(sliders);
            presence.AddToPhysicalScene(false);

            Assert.That(presence.PhysicsActor.Mass, Is.EqualTo(AvatarBody.Mass(sliders)).Within(1e-4f));
            Assert.That(presence.AvatarMass, Is.EqualTo(AvatarBody.Mass(sliders)));
        }

        [Test]
        public void TheCharacterBeforeTheFirstAppearanceHasTheDefaultAppearancesMass()
        {
            ScenePresence presence = Presence(null);
            presence.AddToPhysicalScene(false);

            Assert.That(presence.PhysicsActor.Mass, Is.EqualTo(AvatarBody.DefaultMass).Within(1e-4f));
        }

        [Test]
        public void ASliderChangedInASessionWeighsAtTheNextAppearance()
        {
            ScenePresence presence = Presence(Sliders(50));
            presence.AddToPhysicalScene(false);
            float before = presence.PhysicsActor.Mass;

            byte[] fatter = Sliders(250);
            presence.SetAppearance(new byte[0], fatter.ToList(), new WearableCache[0], 2);

            Assert.That(presence.PhysicsActor.Mass, Is.EqualTo(AvatarBody.Mass(fatter)).Within(1e-4f));
            Assert.That(presence.PhysicsActor.Mass, Is.GreaterThan(before));
            Assert.That(presence.AvatarMass, Is.EqualTo(presence.PhysicsActor.Mass).Within(1e-4f), "one mass for the character and for the scripts");
        }

        [Test]
        public void ReplacingTheAppearanceWeighsAtOnce()
        {
            ScenePresence presence = Presence(Sliders(50));
            presence.AddToPhysicalScene(false);

            byte[] other = Sliders(240);
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, other);

            Assert.That(presence.PhysicsActor.Mass, Is.EqualTo(AvatarBody.Mass(other)).Within(1e-4f));
        }
    }
}
