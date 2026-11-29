using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// A grounded avatar brakes like a person, not like a sliding block (brief 111, the amendment of ADR physics/0008). An avatar on the ground with no movement key down, after a landing or a hit or a
    /// shove, decelerates at k mu g, k = <see cref="JoltCharacter.BRAKING_FACTOR"/> (2.5) and mu the friction of the shoes with what it stands on: a person stops with planted steps, and skids only
    /// where the surface is slippery. Not a key held, not the air, not a sit or a ride, not a slope the shoes cannot hold, not an avatar or a prim that goes on pushing; the exchange of a hit is
    /// unchanged. The numbers before the change (mu_k g, a block): a 10 kg box at 5 m/s slid 0.042 m, a 100 kg box at 2 m/s 0.43 m, a run off a 3 m ledge 0.76 m, flight turned off at 15.36 m/s
    /// level 12.3 m, climbing 5.7 m and diving 7.7 m.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>The deceleration of a braking avatar on the terrain: k mu g, mu the shoes' sliding friction with the terrain.</summary>
        private static float BrakingOnTerrain()
        {
            return JoltCharacter.BRAKING_FACTOR * Material.CombineDynamicFriction(Material.AVATAR_SHOES, Material.GROUND) * Hit79Gravity;
        }

        /// <summary>Steps until the avatar's own velocity is spent (or 6 s) and returns how far along x it went from where it was.</summary>
        private (float slid, float seconds) SlideUntilStopped(JoltCharacter avatar)
        {
            float start = Where(avatar).X, t = 0f;
            for (int i = 0; i < 400; i++)
            {
                Step(1);
                t += JoltScene.TIMESTEP_IN_SECONDS;
                if (HorizontalSpeed(avatar.CarriedVelocity) < 0.01f) break;
            }

            Seconds(0.3f);
            return (Where(avatar).X - start, t);
        }

        /// <summary>After the avatar lands, how fast it was going and how far it slides before it stops.</summary>
        private (float landSpeed, float slid) SlideAfterTheLanding(JoltCharacter avatar)
        {
            float landedX = float.NaN, landSpeed = 0f;
            for (int i = 0; i < 1500 && float.IsNaN(landedX); i++)
            {
                Step(1);
                if (avatar.CollidingGround)
                {
                    landedX = Where(avatar).X;
                    landSpeed = HorizontalSpeed(avatar.CarriedVelocity);
                }
            }

            Assert.That(landedX, Is.Not.NaN, "it landed");
            return (landSpeed, SlideUntilStopped(avatar).slid);
        }

        /// <summary>
        /// A hit on a standing avatar slides it v^2 / (2 k mu g) with v its change in speed (the exchange's numbers of D1 are unchanged: 0.795, 1.498 and 0.171 m/s), about 2 cm for the 10 kg box at 5 m/s and
        /// 8 cm for the 100 kg box at 2 m/s (they were 4 cm and 43 cm: the avatar slid like a block). The 1 kg ball at 10 m/s moves it too little to see.
        /// </summary>
        [TestCase(false, 10f, 5f, 0.0f, 0.035f)]
        [TestCase(false, 100f, 2f, 0.03f, 0.20f)]
        [TestCase(true, 1f, 10f, 0.0f, 0.01f)]
        public void AHitSlidesAnAvatarLikeAPersonStoppingAndNotLikeABlock(bool ball, float kg, float speed, float atLeast, float atMost)
        {
            var r = HitStandingAvatar(MiddleBody, ball, kg, speed, 3f);

            float block = r.avatarPeak * r.avatarPeak / (2f * Material.AVATAR_SHOES.DynamicFriction * Hit79Gravity);
            Assert.That(r.avatarMoved, Is.InRange(atLeast, atMost), "slid (a block would slide " + block.ToString("F3") + " m)");
        }

        /// <summary>A push of 3 m/s on the terrain stops in v^2 / (2 k mu g): 0.34 m, where a block slid 0.77 m.</summary>
        [Test]
        public void APushedAvatarStopsInVSquaredOverTwoKMuG()
        {
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f);
            avatar.AddForce(new Vector3(3f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);

            var r = SlideUntilStopped(avatar);

            Assert.That(r.slid, Is.EqualTo(9f / (2f * BrakingOnTerrain())).Within(0.06f), "about 0.34 m");
            Assert.That(r.seconds, Is.EqualTo(3f / BrakingOnTerrain()).Within(0.15f), "stopped in about 0.2 s");
        }

        /// <summary>On ice the avatar skids: mu is the shoes' friction with the surface, so a slippery floor stops it slowly (k mu g with mu of the pair), which a test floor with a low friction shows.</summary>
        [TestCase(0.05f)]
        [TestCase(0.02f)]
        public void OnASlipperyFloorTheAvatarStillSkidsLong(float ice)
        {
            Material slippery = new Material(ice, ice, 0.1f, 1000f);
            AddBox(new Vector3(100f, 128f, Ground + 0.5f), new Vector3(30f, 30f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup, slippery);
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f, Ground + 1f);
            avatar.AddForce(new Vector3(3f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);

            var r = SlideUntilStopped(avatar);

            float brake = JoltCharacter.BRAKING_FACTOR * Material.CombineDynamicFriction(Material.AVATAR_SHOES, slippery) * Hit79Gravity;
            Assert.That(r.slid, Is.EqualTo(9f / (2f * brake)).Within(9f / (2f * brake) * 0.15f + 0.05f), "k x mu x g with the pair's mu");
            Assert.That(r.slid, Is.GreaterThan(9f / (2f * BrakingOnTerrain()) * 2f), "far longer than on the terrain");
        }

        /// <summary>A landing slides v^2 / (2 k mu g): the run off a 3 m ledge (3.1 m/s) 0.35 m where it was 0.76 m.</summary>
        [Test]
        public void ALandingFromARunOffALedgeSlidesAShortWay()
        {
            float walk = AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity);
            AddBox(new Vector3(110f, 128f, Ground + 1.5f), new Vector3(20f, 20f, 3f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = StandAvatar(MiddleBody, 117f, 128f, Ground + 3f);
            avatar.SetAlwaysRun = true;
            avatar.Velocity = new Vector3(walk, 0f, 0f);
            for (int i = 0; i < 800 && !(Where(avatar).X > 120f && !avatar.CollidingGround); i++) Step(1);
            avatar.Velocity = Vector3.Zero;

            var r = SlideAfterTheLanding(avatar);

            Assert.That(r.landSpeed, Is.GreaterThan(2f), "it landed with the run's speed");
            Assert.That(r.slid, Is.LessThan(0.5f), "a short stagger (a block slid 0.76 m)");
            Assert.That(r.slid, Is.EqualTo(r.landSpeed * r.landSpeed / (2f * BrakingOnTerrain())).Within(0.15f));
        }

        /// <summary>A run, a key let go in the air, and the avatar lands: the slide is v^2 / (2 k mu g), 0.35 m where it was 0.76 m.</summary>
        [Test]
        public void ALandingFromAJumpWithTheKeyLetGoSlidesAShortWay()
        {
            float walk = AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity);
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f);
            avatar.SetAlwaysRun = true;
            avatar.Velocity = new Vector3(walk, 0f, 0f);
            Seconds(1f);
            avatar.Jump(AvatarBody.JumpSpeed(MiddleBody.hip, Hit79Gravity));
            for (int i = 0; i < 100 && avatar.CollidingGround; i++) Step(1);
            Seconds(0.1f);
            avatar.Velocity = Vector3.Zero;

            var r = SlideAfterTheLanding(avatar);

            Assert.That(r.landSpeed, Is.GreaterThan(2f), "it landed with the run's speed");
            Assert.That(r.slid, Is.LessThan(0.5f), "a block slid 0.76 m");
            Assert.That(r.slid, Is.EqualTo(r.landSpeed * r.landSpeed / (2f * BrakingOnTerrain())).Within(0.15f));
        }

        /// <summary>
        /// Flight turned off at 15.36 m/s with the keys let go: the landing's slide is v^2 / (2 k mu g) with v the speed it lands at (12 m/s level: 5.4 m where it was 12.3 m; climbing and diving at 45
        /// degrees land slower and slide 2.2 and 2.9 m where it was 5.7 and 7.7 m).
        /// </summary>
        [TestCase("level", 15.36f, 0f, 6f, 0.5f, 7.5f)]
        [TestCase("climb", 10.86f, 10.86f, 3f, 1f, 4f)]
        [TestCase("dive", 10.86f, -10.86f, 30f, 1f, 5f)]
        public void AFlightTurnedOffLandsAndSlidesWithinAFewMetres(string name, float vx, float vz, float height, float flyFor, float atMost)
        {
            JoltCharacter avatar = AddAvatar(new Vector3(60f, 128f, Ground + height), true, MiddleBody.mass, MiddleBody.hip);
            avatar.Velocity = new Vector3(vx, 0f, vz);
            Seconds(flyFor);
            avatar.Flying = false;
            avatar.Velocity = Vector3.Zero;

            var r = SlideAfterTheLanding(avatar);

            Assert.That(r.landSpeed, Is.GreaterThan(5f), name + ": it landed with the speed it carried");
            Assert.That(r.slid, Is.LessThan(atMost), name + ": slid");
            Assert.That(r.slid, Is.EqualTo(r.landSpeed * r.landSpeed / (2f * BrakingOnTerrain())).Within(r.landSpeed * r.landSpeed / (2f * BrakingOnTerrain()) * 0.2f + 0.3f));
        }

        /// <summary>
        /// A key held is not braking: the walk adds to the push and the push is slowed as a block is, mu_k g, as before (the 79d rule, which AHeldKeyDoesNotCancelAPushOnTheGround holds too): a 3 m/s push with
        /// a key down keeps 1.2 m/s after 0.3 s where braking would have stopped it in 0.2 s.
        /// </summary>
        [Test]
        public void AKeyHeldIsNotBrakingAndKeepsTheBlocksSlowing()
        {
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f);
            avatar.AddForce(new Vector3(3f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);
            avatar.Velocity = new Vector3(0f, AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity), 0f);
            Seconds(0.4f);

            float expected = 3f - Material.AVATAR_SHOES.DynamicFriction * Hit79Gravity * 0.4f;
            Assert.That(avatar.CarriedVelocity.X, Is.EqualTo(expected).Within(0.35f), "the shoes' mu_k g, not k times the pair's");
        }

        /// <summary>The air is untouched: an avatar falling with a push keeps it (only gravity and the air act on it), whether or not a key is down.</summary>
        [Test]
        public void InTheAirTheCarriedVelocityIsStillCarried()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(60f, 128f, Ground + 100f), false, MiddleBody.mass, MiddleBody.hip);
            Seconds(0.2f);
            avatar.AddForce(new Vector3(8f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);
            Seconds(0.6f);

            Assert.That(avatar.CarriedVelocity.X, Is.GreaterThan(7.2f), "carried on (the drag of a falling avatar only)");
        }
    }
}
