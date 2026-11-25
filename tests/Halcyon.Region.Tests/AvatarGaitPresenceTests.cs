using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Brief 79b stage 4 (ADR physics/0007 item 8): what the simulator asks of the physics character for a movement: a walk of sqrt(0.25 g L) for the avatar's hip height, flying 15.36 m/s, a jump
    /// as a take-off speed of its own (never a target held up), and a bot's speed modifier multiplying the gait as it multiplied the old walk.
    /// </summary>
    [TestFixture]
    public class AvatarGaitPresenceTests
    {
        private Scene m_scene;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19160, 1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private static byte[] Sliders(byte height, byte legs)
        {
            byte[] vp = AvatarAppearance.GetDefaultVisualParams();
            vp[AvatarBody.BodyHeight] = height;
            vp[AvatarBody.LegLength] = legs;
            return vp;
        }

        private ScenePresence Presence(byte[] visualParams)
        {
            ScenePresence presence = new ScenePresence(m_scene, 256f, new MockClientAPI());
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, visualParams);
            presence.IsChildAgent = false;
            presence.AbsolutePosition = new Vector3(128f, 128f, 30f);
            return presence;
        }

        private static float G { get { return JoltCharacter.GravityMagnitude; } }

        [TestCase((byte)0, (byte)0)]
        [TestCase((byte)127, (byte)127)]
        [TestCase((byte)255, (byte)255)]
        public void TheWalkIsFromTheLegsOfTheSliders(byte height, byte legs)
        {
            byte[] sliders = Sliders(height, legs);
            ScenePresence presence = Presence(sliders);

            Vector3 target = presence.GaitTarget(new Vector3(1f, 0f, 0f), Quaternion.Identity, flying: false, onGround: true, out float jump);

            Assert.That(target.Length(), Is.EqualTo(AvatarBody.WalkSpeed(AvatarBody.HipHeight(sliders), G)).Within(1e-4f));
            Assert.That(target.Z, Is.EqualTo(0f));
            Assert.That(jump, Is.EqualTo(0f));
        }

        [Test]
        public void TheWalkFollowsTheFacingOfTheAvatar()
        {
            ScenePresence presence = Presence(Sliders(127, 127));
            Quaternion north = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)System.Math.PI / 2f);

            Vector3 target = presence.GaitTarget(new Vector3(1f, 0f, 0f), north, false, true, out float jump);

            Assert.That(target.X, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(target.Y, Is.EqualTo(AvatarBody.WalkSpeed(AvatarBody.HipHeight(Sliders(127, 127)), G)).Within(1e-4f));
        }

        [Test]
        public void FlyingIsFifteenPointThreeSixMetresASecondWhateverTheLegs()
        {
            foreach (byte legs in new byte[] { 0, 127, 255 })
            {
                ScenePresence presence = Presence(Sliders(127, legs));
                Vector3 target = presence.GaitTarget(new Vector3(1f, 0f, 0f), Quaternion.Identity, flying: true, onGround: false, out float jump);
                Assert.That(target.Length(), Is.EqualTo(15.36f).Within(1e-3f), "legs " + legs);
                Assert.That(jump, Is.EqualTo(0f));
            }
        }

        /// <summary>A bot's speed modifier multiplies the gait's speed as it multiplied the old walk, and the fly speed too (it did before: x4 of the walk).</summary>
        [Test]
        public void ABotsSpeedModifierMultipliesTheGait()
        {
            byte[] sliders = Sliders(127, 127);
            ScenePresence presence = Presence(sliders);
            presence.SpeedModifier = 2f;

            Vector3 walk = presence.GaitTarget(new Vector3(1f, 0f, 0f), Quaternion.Identity, false, true, out float jump);
            Vector3 fly = presence.GaitTarget(new Vector3(1f, 0f, 0f), Quaternion.Identity, true, false, out float flyJump);

            Assert.That(walk.Length(), Is.EqualTo(2f * AvatarBody.WalkSpeed(AvatarBody.HipHeight(sliders), G)).Within(1e-4f));
            Assert.That(fly.Length(), Is.EqualTo(2f * 15.36f).Within(1e-3f));
        }

        /// <summary>The jump key on the ground is a take-off speed, sqrt(2 g x 0.5 L), and no vertical target; the speed modifier does not make a bot jump higher.</summary>
        [Test]
        public void TheJumpKeyOnTheGroundIsATakeOffSpeed()
        {
            byte[] sliders = Sliders(127, 127);
            ScenePresence presence = Presence(sliders);
            presence.SpeedModifier = 3f;

            Vector3 target = presence.GaitTarget(new Vector3(0f, 0f, 1f), Quaternion.Identity, false, true, out float jump);

            Assert.That(jump, Is.EqualTo(AvatarBody.JumpSpeed(AvatarBody.HipHeight(sliders), G)).Within(1e-4f));
            Assert.That(target, Is.EqualTo(Vector3.Zero), "no walking and nothing held up");
        }

        /// <summary>A jump while walking keeps the walking speed along the ground (the old target gave 0.7 of it).</summary>
        [Test]
        public void AJumpWhileWalkingKeepsTheWalk()
        {
            byte[] sliders = Sliders(127, 127);
            ScenePresence presence = Presence(sliders);

            Vector3 target = presence.GaitTarget(new Vector3(1f, 0f, 1f), Quaternion.Identity, false, true, out float jump);

            Assert.That(jump, Is.GreaterThan(0f));
            Assert.That(target.Length(), Is.EqualTo(AvatarBody.WalkSpeed(AvatarBody.HipHeight(sliders), G)).Within(1e-4f));
            Assert.That(target.Z, Is.EqualTo(0f));
        }

        /// <summary>A mostly sideways walk with a bit of up is not a jump: the key's share must be more than half the direction (the old 2 of 3.84 m/s).</summary>
        [Test]
        public void AShallowUpwardShareIsNoJumpAndInTheAirNoKeyJumps()
        {
            ScenePresence presence = Presence(Sliders(127, 127));
            presence.GaitTarget(new Vector3(1f, 0f, 0.3f), Quaternion.Identity, false, true, out float shallow);
            presence.GaitTarget(new Vector3(0f, 0f, 1f), Quaternion.Identity, false, false, out float airborne);

            Assert.That(shallow, Is.EqualTo(0f));
            Assert.That(airborne, Is.EqualTo(0f), "in the air the key does nothing");
        }

        /// <summary>A bot's jump (ShouldJump) takes off once, on the ground or not as before, and is consumed.</summary>
        [Test]
        public void AScriptedJumpTakesOffOnceAndIsConsumed()
        {
            byte[] sliders = Sliders(127, 127);
            ScenePresence presence = Presence(sliders);
            presence.ShouldJump = true;

            presence.GaitTarget(new Vector3(1f, 0f, 0f), Quaternion.Identity, false, true, out float first);
            presence.GaitTarget(new Vector3(1f, 0f, 0f), Quaternion.Identity, false, true, out float second);

            Assert.That(first, Is.EqualTo(AvatarBody.JumpSpeed(AvatarBody.HipHeight(sliders), G)).Within(1e-4f));
            Assert.That(second, Is.EqualTo(0f));
            Assert.That(presence.ShouldJump, Is.False);
        }

        /// <summary>The physics character is given the hip height of the sliders: the step-up and the jump scale with the body.</summary>
        [Test]
        public void TheCharacterIsGivenTheHipHeightOfTheSliders()
        {
            byte[] sliders = Sliders(200, 40);
            ScenePresence presence = Presence(sliders);
            presence.AddToPhysicalScene(false);

            Assert.That(presence.PhysicsActor.HipHeight, Is.EqualTo(AvatarBody.HipHeight(sliders)).Within(1e-4f));

            byte[] other = Sliders(10, 250);
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, other);
            Assert.That(presence.PhysicsActor.HipHeight, Is.EqualTo(AvatarBody.HipHeight(other)).Within(1e-4f), "a shape changed in a session");
        }
    }
}
