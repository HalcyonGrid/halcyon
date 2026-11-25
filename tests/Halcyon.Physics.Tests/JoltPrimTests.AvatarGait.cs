using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79b stage 4 (ADR physics/0007 item 8): the jump and the step-up of the physics character scale with the hip height. A jump leaves the ground at sqrt(2 g x 0.5 L) and rises 0.5 L whatever
    /// the key does after it (it is an impulse, not a target held while the key repeats); the step-up is 0.33 L.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>The middle sliders' hip height, m.</summary>
        private const float MiddleHip = 1.006f;

        private float JumpApex(JoltCharacter avatar, float takeoff, int holdSteps = 0)
        {
            float z0 = Where(avatar).Z;
            avatar.Jump(takeoff);
            float peak = 0f;
            for (int i = 0; i < 200; i++)
            {
                Step(1);
                // a viewer repeating the jump key keeps asking: the avatar is not lifted again
                if (i < holdSteps) avatar.Jump(takeoff);
                peak = Math.Max(peak, Where(avatar).Z - z0);
            }

            return peak;
        }

        /// <summary>A jump rises half the hip height (0.30 to 0.70 m over the sliders' range), within a few percent: gravity and the small drag only.</summary>
        [TestCase(0.61f)]
        [TestCase(MiddleHip)]
        [TestCase(1.4f)]
        public void AJumpRisesHalfTheHipHeight(float hip)
        {
            float v = (float)Math.Sqrt(2f * 9.8f * 0.5f * hip);
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 128f, Ground + StandingCentre + 0.5f), mass: 70f, hipHeight: hip);
            Seconds(1.5f);

            float apex = JumpApex(avatar, v);
            TestContext.Out.WriteLine("JUMP hip " + hip + " takeoff " + v + " apex " + apex);

            Assert.That(apex, Is.EqualTo(0.5f * hip).Within(0.5f * hip * 0.06f + 0.01f), "half the hip height");
        }

        /// <summary>The key held for a second does not give a higher jump, as the old target did (it was held as long as the viewer repeated it).</summary>
        [Test]
        public void AJumpIsTheSameWhateverHowLongTheKeyIsHeld()
        {
            float v = (float)Math.Sqrt(2f * 9.8f * 0.5f * MiddleHip);
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 128f, Ground + StandingCentre + 0.5f), mass: 70f, hipHeight: MiddleHip);
            Seconds(1.5f);
            float tap = JumpApex(avatar, v, 0);
            Seconds(2f);
            float held = JumpApex(avatar, v, 60);

            Assert.That(held, Is.EqualTo(tap).Within(0.05f));
        }

        /// <summary>The avatar lands and can jump again; it cannot jump in the air.</summary>
        [Test]
        public void AnAvatarInTheAirCannotJumpAgain()
        {
            float v = (float)Math.Sqrt(2f * 9.8f * 0.5f * MiddleHip);
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 128f, Ground + StandingCentre + 0.5f), mass: 70f, hipHeight: MiddleHip);
            Seconds(1.5f);
            float z0 = Where(avatar).Z;
            avatar.Jump(v);
            Seconds(0.2f);
            avatar.Jump(v);     // in the air: nothing
            float peak = 0f;
            for (int i = 0; i < 100; i++) { Step(1); peak = Math.Max(peak, Where(avatar).Z - z0); }

            Assert.That(peak, Is.LessThan(0.5f * MiddleHip * 1.2f + 0.02f));
        }

        /// <summary>
        /// A step: the stair walking is asked for 0.33 of the hip height; the rounded foot climbs a sharp edge about 0.12 m more by itself (measured: the highest climbed is 0.30, 0.45 and 0.60 m at hip heights
        /// of 0.61, 1.006 and 1.4), and a higher step holds the avatar at its foot. Today's (0.45 asked) climbed 0.5.
        /// </summary>
        [TestCase(0.61f, 0.15f, true)]
        [TestCase(0.61f, 0.35f, false)]
        [TestCase(MiddleHip, 0.30f, true)]
        [TestCase(MiddleHip, 0.50f, false)]
        [TestCase(1.4f, 0.42f, true)]
        [TestCase(1.4f, 0.65f, false)]
        public void AnAvatarClimbsAStepOfAThirdOfItsHipHeight(float hip, float step, bool climbs)
        {
            AddBox(new Vector3(105f, 128f, Ground + step / 2f), new Vector3(4f, 4f, step), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = AddAvatar(new Vector3(100f, 128f, Ground + StandingCentre + 0.5f), mass: 70f, hipHeight: hip);
            Seconds(1.5f);

            avatar.Velocity = new Vector3(1.5f, 0f, 0f);
            Seconds(3f);

            bool up = Where(avatar).X > 103.5f && Where(avatar).Z > Ground + step + StandingCentre - 0.1f;
            Assert.That(up, Is.EqualTo(climbs), "a " + step + " m step for a hip height of " + hip);
        }
    }
}
