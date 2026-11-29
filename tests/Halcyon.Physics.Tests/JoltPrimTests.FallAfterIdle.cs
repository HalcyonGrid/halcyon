using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 114 follow-up: an avatar that has been idle (hovering) and then falls. SyncWithPhysics returned early on a zero move without refreshing the character's last-sync time, so the next move after
    /// an idle stretch integrated the capped 0.5 s step at once: the first step after flight-off fell 2.43 m at 4.85 m/s whatever the height, a fall of 12 m took 1.0 s instead of 1.57 s, and a fall of 2 m or less
    /// was over in the first step. The avatar's clock is the test's, so the results do not depend on the machine's speed.
    /// </summary>
    public partial class JoltPrimTests
    {
        private static float FallG { get { return Math.Abs(Settings.Instance.Gravity); } }

        /// <summary>Seconds of simulated time from now until the avatar's feet are back on the ground, in whole steps; the drop over the first two steps (30 ms: g t^2 / 2 is 0.009 m) is left in <paramref name="firstStepDrop"/>.</summary>
        private float FallSeconds(JoltCharacter avatar, float restZ, out float firstStepDrop)
        {
            float start = Where(avatar).Z;
            Step(2);   // the character reports its position every second step
            firstStepDrop = start - Where(avatar).Z;
            int steps = 2;
            while (steps < 1000 && !(avatar.CollidingGround && Where(avatar).Z < restZ + 0.1f))
            {
                Step(1);
                steps++;
            }

            return steps * JoltScene.TIMESTEP_IN_SECONDS;
        }

        [TestCase(12f, 0f)]
        [TestCase(12f, 20f)]
        [TestCase(45f, 5f)]
        public void AHoveringAvatarThatTurnsFlightOffFallsFromRestAndNotInOneBigStep(float height, float hoverSeconds)
        {
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 128f, Ground + StandingCentre + height), flying: true);
            Seconds(hoverSeconds + 3f);   // settled, and idle (a zero move) for seconds
            Assert.That(Where(avatar).Z, Is.EqualTo(Ground + StandingCentre + height).Within(0.05f), "it hovers where it was put");

            avatar.Flying = false;
            float seconds = FallSeconds(avatar, Ground + StandingCentre, out float firstStep);

            float free = (float)Math.Sqrt(2.0 * height / FallG);
            TestContext.Out.WriteLine("HOVERFALL " + height + " m after " + hoverSeconds + " s: first step " + firstStep + " m, fall " + seconds + " s, free fall " + free + " s");
            Assert.That(firstStep, Is.LessThan(0.05f), "30 ms of fall is about 0.009 m, not the capped 0.5 s step's 2.43 m");
            Assert.That(seconds, Is.EqualTo(free).Within(0.03f * free + 2 * JoltScene.TIMESTEP_IN_SECONDS), "close to free fall (the air's drag adds a little at these speeds)");
            Assert.That(seconds, Is.GreaterThanOrEqualTo(free), "never faster than free fall");
        }

        [TestCase(0.5f)]
        [TestCase(1f)]
        [TestCase(2f)]
        public void AFallOfTwoMetresOrLessFromAHoverIsNotInstant(float height)
        {
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 128f, Ground + StandingCentre + height + 0.3f), flying: true);
            Seconds(4f);
            avatar.Flying = false;
            float seconds = FallSeconds(avatar, Ground + StandingCentre, out float firstStep);

            float expected = (float)Math.Sqrt(2.0 * (height + 0.3f) / FallG);
            TestContext.Out.WriteLine("SHORTFALL " + height + " m: first step " + firstStep + " m, fall " + seconds + " s, free fall " + expected + " s");
            Assert.That(firstStep, Is.LessThan(0.05f));
            Assert.That(seconds, Is.GreaterThanOrEqualTo(expected - 0.03f), "a fall of " + (height + 0.3f) + " m takes " + expected + " s, not a step");
            Assert.That(seconds, Is.LessThan(expected + 0.1f));
        }

        /// <summary>The guard for the other ways to fall after standing idle: the ground under the avatar goes away, and the avatar walks off a ledge. (Standing keeps a small gravity move, so these were right already.)</summary>
        [Test]
        public void AnAvatarStandingIdleOnAPlatformThatIsRemovedFallsAtFreeFall()
        {
            JoltPrim platform = AddBox(new Vector3(128f, 128f, Ground + 5f), new Vector3(8f, 8f, 10f), JoltScene.AddPrimShapeFlags.FromSceneStartup, Heavy);
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 128f, Ground + 10f + StandingCentre + 0.1f));
            Seconds(5f);
            Assert.That(avatar.CollidingGround, Is.True);
            float top = Where(avatar).Z;

            m_scene.RemovePrim(platform);
            Step(1);   // the removal runs on the simulation thread
            float seconds = FallSeconds(avatar, Ground + StandingCentre, out float firstStep);
            float free = (float)Math.Sqrt(2.0 * (top - Ground - StandingCentre) / FallG);
            TestContext.Out.WriteLine("REMOVED PLATFORM: first step " + firstStep + " m, fall " + seconds + " s, free fall " + free + " s");
            Assert.That(firstStep, Is.LessThan(0.05f));
            Assert.That(seconds, Is.EqualTo(free).Within(0.03f * free + 3 * JoltScene.TIMESTEP_IN_SECONDS));
        }

        [Test]
        public void AnAvatarThatWalksOffALedgeAfterStandingIdleFallsAtFreeFall()
        {
            AddBox(new Vector3(118f, 128f, Ground + 5f), new Vector3(20f, 8f, 10f), JoltScene.AddPrimShapeFlags.FromSceneStartup, Heavy);
            JoltCharacter avatar = AddAvatar(new Vector3(124f, 128f, Ground + 10f + StandingCentre + 0.1f));
            Seconds(5f);
            Assert.That(avatar.CollidingGround, Is.True);
            float top = Where(avatar).Z;

            avatar.Velocity = new Vector3(3.2f, 0f, 0f);
            int guard = 0;
            while (avatar.CollidingGround && guard++ < 400) Step(1);
            Assert.That(avatar.CollidingGround, Is.False, "it walked off the edge");
            float leftAt = Where(avatar).Z;
            avatar.Velocity = Vector3.Zero;
            float seconds = FallSeconds(avatar, Ground + StandingCentre, out float firstStep);
            float free = (float)Math.Sqrt(2.0 * (leftAt - Ground - StandingCentre) / FallG);
            TestContext.Out.WriteLine("LEDGE: first step " + firstStep + " m, fall " + seconds + " s, free fall " + free + " s");
            Assert.That(firstStep, Is.LessThan(0.15f));
            Assert.That(seconds, Is.EqualTo(free).Within(0.15f));
        }
    }
}
