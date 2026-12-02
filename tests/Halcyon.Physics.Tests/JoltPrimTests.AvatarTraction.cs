using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Starting and turning take longer on a slippery surface (brief 116, the amendment of ADR physics/0008): a grounded avatar's own walk changes by at most a_max x dt a step, a_max = k mu g with
    /// k = <see cref="JoltCharacter.TRACTION_FACTOR"/> (1.6) and mu the friction of the shoes with what it stands on (the pair of brief 111), never below 0.2 m/s^2. The terrain (a_max 8.6 m/s^2) is
    /// not slowed (the walk's 0.6 s ramp asks 2.6 m/s^2 of a walk and 5.2 of a run at the middle sliders); a floor of friction 0.01 (pair 0.078, a_max 1.2) takes 1.3 s to a walk and 2.6 s to a run.
    /// A turn, a reversal or a slowing with the key held has the pivot's larger limit (<see cref="JoltCharacter.TRACTION_TURN_BOOST"/>, fading with the grip). Not in the air, in flight, on a ground
    /// sit, on a slope the shoes cannot hold, while a push goes on. The numbers are rough and wait for brief 108.
    /// </summary>
    public partial class JoltPrimTests
    {
        private static float TractionMuG(Material floor)
        {
            return Material.CombineDynamicFriction(Material.AVATAR_SHOES, floor) * Hit79Gravity;
        }

        private static float TractionAMax(Material floor)
        {
            return Math.Max(JoltCharacter.MIN_TRACTION_ACCELERATION, JoltCharacter.TRACTION_FACTOR * TractionMuG(floor));
        }

        private static float Walk()
        {
            return AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity);
        }

        /// <summary>An avatar of the middle sliders standing on a broad floor of the given friction (both frictions), or on the terrain when there is none.</summary>
        private JoltCharacter StandOnFloor(float? friction, float x = 100f, float y = 128f, Material floor = null)
        {
            if (floor == null && friction.HasValue) floor = new Material(friction.Value, friction.Value, 0.1f, 1000f);
            if (floor == null) return StandAvatar(MiddleBody, x, y);

            AddBox(new Vector3(x, y, Ground + 0.5f), new Vector3(30f, 30f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup, floor);
            return StandAvatar(MiddleBody, x, y, Ground + 1f);
        }

        /// <summary>Gives the avatar a key and returns the seconds until the speed the key asked for is reached to the given share (or the limit).</summary>
        private float SecondsToSpeed(JoltCharacter avatar, Vector3 command, bool run, float share = 0.99f, float limit = 14f)
        {
            avatar.SetAlwaysRun = run;
            avatar.Velocity = command;
            float want = command.Length() * (run ? 2f : 1f) * share;
            Vector3 unit = command / command.Length();
            float t = 0f;
            while (t < limit)
            {
                Step(1);
                t += JoltScene.TIMESTEP_IN_SECONDS;
                if (avatar.Velocity.X * unit.X + avatar.Velocity.Y * unit.Y >= want) return t;
            }

            return float.PositiveInfinity;
        }

        /// <summary>What the ramp of today takes (0.6 s from the first 30 ms), the time the terrain must still take.</summary>
        private const float RampSeconds = 0.99f * 0.6f - 0.03f;

        private static float OneStepOrFivePercent(float seconds)
        {
            return seconds * 0.05f + 2f * JoltScene.TIMESTEP_IN_SECONDS;
        }

        // ---- the terrain does not change ----

        [TestCase(false)]
        [TestCase(true)]
        public void OnTheTerrainAWalkAndARunReachTheirSpeedAsQuicklyAsBefore(bool run)
        {
            JoltCharacter avatar = StandOnFloor(null);

            float t = SecondsToSpeed(avatar, new Vector3(Walk(), 0f, 0f), run);

            TestContext.Out.WriteLine("MEASURE terrain " + (run ? "run" : "walk") + ": " + t.ToString("F3") + " s (the ramp: " + RampSeconds.ToString("F3") + " s)");
            Assert.That(t, Is.EqualTo(RampSeconds).Within(OneStepOrFivePercent(RampSeconds)), "the 0.6 s ramp, as before");
        }

        /// <summary>The tallest legs ask the most of the ground (a run at 3.7 m/s: 6.2 m/s^2): still under a_max of the terrain (8.6).</summary>
        [Test]
        public void OnTheTerrainTheTallestLegsAreNotSlowedEither()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(100f, 128f, Ground + StandingCentre + 0.3f), false, HeavyBody.mass, HeavyBody.hip);
            Seconds(1.5f);
            float walk = AvatarBody.WalkSpeed(HeavyBody.hip, Hit79Gravity);

            float t = SecondsToSpeed(avatar, new Vector3(walk, 0f, 0f), true);

            Assert.That(t, Is.EqualTo(RampSeconds).Within(OneStepOrFivePercent(RampSeconds)));
        }

        [TestCase("wood")]
        [TestCase("plastic")]
        public void OnWoodAndPlasticARunIsNotSlowedEither(string name)
        {
            JoltCharacter avatar = StandOnFloor(null, floor: name == "wood" ? Material.WOOD : Material.PLASTIC);

            float t = SecondsToSpeed(avatar, new Vector3(Walk(), 0f, 0f), true);

            Assert.That(t, Is.EqualTo(RampSeconds).Within(OneStepOrFivePercent(RampSeconds)));
        }

        /// <summary>A sharp turn at run speed on the terrain takes a frame or two, as it always did (it was one step before): the velocity has turned a right angle within 0.15 s.</summary>
        [Test]
        public void ATurnAtRunSpeedOnTheTerrainIsNotSlowed()
        {
            JoltCharacter avatar = StandOnFloor(null);
            SecondsToSpeed(avatar, new Vector3(Walk(), 0f, 0f), true);
            Seconds(0.3f);

            avatar.Velocity = new Vector3(0f, Walk(), 0f);
            float t = 0f;
            while (t < 3f && !(avatar.Velocity.Y >= 0.99f * 2f * Walk() && Math.Abs(avatar.Velocity.X) < 0.05f))
            {
                Step(1);
                t += JoltScene.TIMESTEP_IN_SECONDS;
            }

            TestContext.Out.WriteLine("MEASURE terrain 90 degree turn at a run: " + t.ToString("F3") + " s");
            Assert.That(t, Is.LessThan(0.15f), "a 90 degree turn at a run on the terrain (before: one step)");
        }

        [Test]
        public void AReversalOnTheTerrainIsNotSlowed()
        {
            JoltCharacter avatar = StandOnFloor(null);
            SecondsToSpeed(avatar, new Vector3(Walk(), 0f, 0f), true);
            Seconds(0.3f);

            avatar.Velocity = new Vector3(-Walk(), 0f, 0f);
            float t = 0f;
            while (t < 3f && avatar.Velocity.X > -0.99f * 2f * Walk())
            {
                Step(1);
                t += JoltScene.TIMESTEP_IN_SECONDS;
            }

            TestContext.Out.WriteLine("MEASURE terrain reversal at a run: " + t.ToString("F3") + " s");
            Assert.That(t, Is.LessThan(0.2f), "a reversal at a run on the terrain");
        }

        // ---- a slippery floor ----

        /// <summary>The time to speed on a slippery floor follows the formula: v / a_max (the ramp's 0.6 s is the least), a_max = k mu g with mu the pair's.</summary>
        [TestCase(0.01f, false)]
        [TestCase(0.01f, true)]
        [TestCase(0.05f, true)]
        public void OnASlipperyFloorTheWalkTakesSecondsToStart(float friction, bool run)
        {
            Material ice = new Material(friction, friction, 0.1f, 1000f);
            JoltCharacter avatar = StandOnFloor(null, floor: ice);

            float t = SecondsToSpeed(avatar, new Vector3(Walk(), 0f, 0f), run);

            float speed = Walk() * (run ? 2f : 1f);
            float expected = Math.Max(0.99f * speed / TractionAMax(ice), RampSeconds);
            TestContext.Out.WriteLine("MEASURE floor " + friction + " " + (run ? "run" : "walk") + ": " + t.ToString("F3") + " s, formula " + expected.ToString("F3") + " s, a_max " + TractionAMax(ice).ToString("F2"));
            Assert.That(t, Is.EqualTo(expected).Within(expected * 0.08f + 3f * JoltScene.TIMESTEP_IN_SECONDS), "v / a_max");
            if (friction <= 0.01f) Assert.That(t, Is.GreaterThan(1f), "seconds, not the ramp's 0.6 s");
        }

        /// <summary>A reversal at the walk takes far longer on ice than on the terrain, a turn skids wide.</summary>
        [Test]
        public void AReversalOnIceTakesLongerThanOnTheTerrain()
        {
            Material ice = new Material(0.01f, 0.01f, 0.1f, 1000f);
            JoltCharacter slippery = StandOnFloor(null, 100f, 128f, ice);
            JoltCharacter dry = StandOnFloor(null, 100f, 180f);
            SecondsToSpeed(slippery, new Vector3(Walk(), 0f, 0f), false);
            SecondsToSpeed(dry, new Vector3(Walk(), 0f, 0f), false);
            Seconds(0.3f);

            slippery.Velocity = new Vector3(-Walk(), 0f, 0f);
            dry.Velocity = new Vector3(-Walk(), 0f, 0f);
            float tSlippery = float.PositiveInfinity, tDry = float.PositiveInfinity, t = 0f;
            while (t < 8f && float.IsPositiveInfinity(tSlippery))
            {
                Step(1);
                t += JoltScene.TIMESTEP_IN_SECONDS;
                if (float.IsPositiveInfinity(tDry) && dry.Velocity.X <= -0.99f * Walk()) tDry = t;
                if (slippery.Velocity.X <= -0.99f * Walk()) tSlippery = t;
            }

            TestContext.Out.WriteLine("MEASURE reversal at a walk: terrain " + tDry.ToString("F3") + " s, floor 0.01 " + tSlippery.ToString("F3") + " s");
            Assert.That(tSlippery, Is.GreaterThan(tDry * 4f), "on ice a reversal takes long");
            Assert.That(tSlippery, Is.GreaterThan(0.5f));
        }

        /// <summary>A turn on ice is wide: 90 degrees at a walk takes noticeably longer than on the terrain.</summary>
        [Test]
        public void ASharpTurnOnIceTakesLongerThanOnTheTerrain()
        {
            Material ice = new Material(0.01f, 0.01f, 0.1f, 1000f);
            JoltCharacter avatar = StandOnFloor(null, floor: ice);
            SecondsToSpeed(avatar, new Vector3(Walk(), 0f, 0f), false);
            Seconds(0.3f);

            avatar.Velocity = new Vector3(0f, Walk(), 0f);
            float t = 0f;
            while (t < 8f && !(avatar.Velocity.Y >= 0.99f * Walk() && Math.Abs(avatar.Velocity.X) < 0.05f))
            {
                Step(1);
                t += JoltScene.TIMESTEP_IN_SECONDS;
            }

            TestContext.Out.WriteLine("MEASURE 90 degree turn at a walk on floor 0.01: " + t.ToString("F3") + " s");
            Assert.That(t, Is.GreaterThan(0.4f), "the turn on ice takes a good fraction of a second at least");
        }

        /// <summary>On ice an avatar still stops (brief 111: a push is braked at k mu g) and starts again at the ice's pace.</summary>
        [Test]
        public void OnIceAnAvatarStillStopsAndStartsAgain()
        {
            Material ice = new Material(0.05f, 0.05f, 0.1f, 1000f);
            JoltCharacter avatar = StandOnFloor(null, floor: ice);
            avatar.AddForce(new Vector3(3f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);
            Seconds(3f);
            Assert.That(avatar.CarriedVelocity.X, Is.EqualTo(0f).Within(0.01f), "the push was spent: it stopped");

            float t = SecondsToSpeed(avatar, new Vector3(0f, Walk(), 0f), true);

            float expected = 0.99f * 2f * Walk() / TractionAMax(ice);
            Assert.That(t, Is.EqualTo(expected).Within(expected * 0.08f + 0.05f), "and it starts again at the ice's pace");
        }

        // ---- what is exempt ----

        [Test]
        public void FlightIsNotLimited()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(100f, 128f, Ground + 40f), true, MiddleBody.mass, MiddleBody.hip);
            Seconds(0.5f);

            float t = SecondsToSpeed(avatar, new Vector3(AvatarBody.FlySpeed, 0f, 0f), false);

            Assert.That(t, Is.EqualTo(RampSeconds).Within(OneStepOrFivePercent(RampSeconds)), "flight: the ramp of old (15 m/s in 0.6 s is no traction)");
        }

        /// <summary>In the air the walk is as it was: a key pressed in a fall gives the walk within the ramp's time whatever is below.</summary>
        [Test]
        public void ThePlainAirKeepsItsMomentumAndTheKeyGivesTheWalkAtOnce()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(100f, 128f, Ground + 100f), false, MiddleBody.mass, MiddleBody.hip);
            Seconds(0.3f);

            float t = SecondsToSpeed(avatar, new Vector3(0f, Walk(), 0f), true);

            Assert.That(t, Is.EqualTo(RampSeconds).Within(OneStepOrFivePercent(RampSeconds) + 0.03f), "in the air: the ramp of old");
        }

        /// <summary>A jump from a run on ice keeps the run's speed in the air: nothing in the air brakes or limits it.</summary>
        [Test]
        public void AJumpFromARunOnIceKeepsItsSpeedInTheAir()
        {
            Material ice = new Material(0.05f, 0.05f, 0.1f, 1000f);
            JoltCharacter avatar = StandOnFloor(null, floor: ice);
            SecondsToSpeed(avatar, new Vector3(Walk(), 0f, 0f), true);
            Seconds(0.5f);

            avatar.Jump(AvatarBody.JumpSpeed(MiddleBody.hip, Hit79Gravity));
            float inTheAir = 0f;
            for (int i = 0; i < 60; i++)
            {
                Step(1);
                if (!avatar.CollidingGround) inTheAir = Math.Max(inTheAir, HorizontalSpeed(avatar.Velocity));
            }

            Assert.That(inTheAir, Is.GreaterThan(0.95f * 2f * Walk()), "the speed of the run kept in the air");
        }

        /// <summary>A ground sit is unchanged: the key's walk is applied as it was (a held sit is held by the hold, not by traction).</summary>
        [Test]
        public void AGroundSitIsNotLimited()
        {
            Material ice = new Material(0.01f, 0.01f, 0.1f, 1000f);
            JoltCharacter avatar = StandOnFloor(null, floor: ice);
            avatar.GroundSitHeld = true;

            float t = SecondsToSpeed(avatar, new Vector3(Walk(), 0f, 0f), false);

            Assert.That(t, Is.EqualTo(RampSeconds).Within(OneStepOrFivePercent(RampSeconds)), "as it was");
        }

        /// <summary>A push that goes on (a script pushing again and again) keeps the avatar's own rule as before brief 116: the key's walk is not limited while it lasts.</summary>
        [Test]
        public void WhileAPushGoesOnTheWalkIsNotLimited()
        {
            Material ice = new Material(0.01f, 0.01f, 0.1f, 1000f);
            JoltCharacter avatar = StandOnFloor(null, floor: ice);
            avatar.SetAlwaysRun = false;
            avatar.Velocity = new Vector3(Walk(), 0f, 0f);
            float want = 0.99f * Walk(), t = 0f;
            while (t < 4f)
            {
                avatar.AddForce(new Vector3(0f, 0.01f * MiddleBody.mass, 0f), ForceType.GlobalLinearImpulse);
                Step(1);
                t += JoltScene.TIMESTEP_IN_SECONDS;
                if (avatar.Velocity.X >= want) break;
            }

            Assert.That(t, Is.EqualTo(RampSeconds).Within(OneStepOrFivePercent(RampSeconds) + 0.03f), "a push that goes on: the key's walk as it was (1.3 s when limited)");
        }

        /// <summary>
        /// A rider is carried by the floor at the floor's own speed at once, and its own walk on the floor is limited by the floor's grip (the walk is the avatar's own and is measured against the floor).
        /// </summary>
        [Test]
        public void ARiderIsCarriedAtOnceAndItsOwnWalkIsLimitedByTheFloor()
        {
            Material ice = new Material(0.01f, 0.01f, 0f, 1000f / 18f);
            JoltPrim platform = AddPhysicalBox(new Vector3(128f, 60f, Ground + 5f), new Vector3(6f, 6f, 0.5f), ice);
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 60f, Ground + 5.25f + StandingCentre + 0.05f), false, MiddleBody.mass, MiddleBody.hip);

            float relativeY = 0f, platformX = 0f, avatarX = 0f;
            for (int i = 0; i < 260; i++)
            {
                float v = i < 67 ? 0f : 3f * Math.Min(1f, (i - 67) / 30f);
                RunSync(scene =>
                {
                    scene.World.Bodies.SetGravityFactor(platform.Body, 0f);
                    scene.World.Bodies.SetLinearAndAngularVelocity(platform.Body, new System.Numerics.Vector3(v, 0f, 0f), System.Numerics.Vector3.Zero);
                });
                if (i == 130) avatar.Velocity = new Vector3(0f, Walk(), 0f);
                Step(1);
                RunSync(scene => platformX = scene.World.Bodies.GetPosition(platform.Body).X);
                avatarX = Where(avatar).X;
                if (i == 130 + 33) relativeY = Where(avatar).Y - 60f;   // 0.5 s after the key: a walk of 1.57 would have gone 0.65 m
            }

            TestContext.Out.WriteLine("MEASURE rider: 0.5 s of walk went " + relativeY.ToString("F3") + " m across the floor, carried " + (avatarX - platformX).ToString("F2") + " m from its centre");
            Assert.That(Math.Abs(avatarX - platformX), Is.LessThan(1.5f), "carried with the floor at its speed, not left behind");
            Assert.That(relativeY, Is.LessThan(0.25f), "the avatar's own walk gets going at the floor's grip (a_max 1.2: 0.15 m in 0.5 s, 0.4 m by the ramp)");
            Assert.That(relativeY, Is.GreaterThan(0.05f), "and it does walk");
        }

        /// <summary>A slope the shoes cannot hold is as it was: the rule does not apply there (it reads the same pair and slope test as the braking).</summary>
        [Test]
        public void OnASlopeTheShoesCannotHoldTheLimitDoesNotApply()
        {
            System.Reflection.MethodInfo traction = typeof(JoltCharacter).GetMethod("TractionAcceleration", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Assert.That(traction, Is.Not.Null, "the decision is private to the character");

            Quaternion tilt40 = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(40.0 * Math.PI / 180.0));
            AddBox(new Vector3(100f, 128f, Ground + 2f), new Vector3(20f, 20f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup, Material.WOOD, tilt40);
            JoltCharacter onSlope = AddAvatar(new Vector3(100f, 128f, Ground + 4f), false, MiddleBody.mass, MiddleBody.hip);
            Seconds(0.15f);
            for (int i = 0; i < 100 && !onSlope.CollidingGround; i++) Step(1);
            object[] args = { 0f };

            JoltCharacter flat = StandAvatar(MiddleBody, 150f, 128f);
            object[] flatArgs = { 0f };

            Assert.That((bool)traction.Invoke(flat, flatArgs), Is.True, "flat ground: limited");
            Assert.That((float)flatArgs[0], Is.EqualTo(TractionAMax(Material.GROUND)).Within(0.01f), "a_max of the terrain");
            Assert.That(onSlope.CollidingGround, Is.True, "it stands on the tilted box");
            Assert.That((bool)traction.Invoke(onSlope, args), Is.False, "40 degrees of wood: the shoes cannot hold it (32.9 for the terrain, 30.6 for wood): not limited");
        }

        // ---- safety ----

        /// <summary>A floor with no friction at all (a negative one is the same: the combine of friction is zero for it): the avatar still gets going (at least 0.2 m/s^2) and gets there in the end.</summary>
        [TestCase(0f)]
        [TestCase(-1f)]
        public void AFloorOfNoFrictionNeverStopsTheAvatarForGood(float friction)
        {
            Material none = new Material(friction, friction, 0.1f, 1000f);
            JoltCharacter avatar = StandOnFloor(null, floor: none);

            float t = SecondsToSpeed(avatar, new Vector3(Walk(), 0f, 0f), false, 0.99f, 12f);

            float expected = 0.99f * Walk() / JoltCharacter.MIN_TRACTION_ACCELERATION;
            TestContext.Out.WriteLine("MEASURE frictionless floor: " + t.ToString("F2") + " s (0.2 m/s^2: " + expected.ToString("F2") + " s)");
            Assert.That(float.IsFinite(t), Is.True, "it got to speed");
            Assert.That(t, Is.EqualTo(expected).Within(expected * 0.08f + 0.1f));
        }

        /// <summary>A material never holds a friction that is not a number, so a floor of NaN friction is the default's: the avatar walks on it as usual and nothing in its velocity is NaN.</summary>
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void AFloorOfFrictionThatIsNotANumberWalksLikeTheDefault(float bad)
        {
            Material floor = new Material(0.5f, 0.4f, 0.1f, 1000f);
            floor.StaticFriction = bad;
            floor.DynamicFriction = bad;
            JoltCharacter avatar = StandOnFloor(null, floor: floor);

            float t = SecondsToSpeed(avatar, new Vector3(Walk(), 0f, 0f), true, 0.99f, 8f);

            Assert.That(float.IsFinite(t), Is.True, "it got to speed");
            Assert.That(float.IsFinite(avatar.Velocity.X) && float.IsFinite(Where(avatar).X), Is.True, "finite");
            Assert.That(t, Is.LessThan(5f), "a floor of the default's friction (not frozen, not NaN)");
        }

        // ---- click to walk ----

        /// <summary>
        /// Click-to-walk is the same walk (the region steers it with the key's velocity toward the point and lets go at the point): it arrives, on the terrain as before and on ice more slowly, with
        /// nothing carried past the point.
        /// </summary>
        [TestCase(null, 5.5f)]
        [TestCase(0.01f, 12f)]
        public void ClickToWalkStillArrives(float? friction, float within)
        {
            JoltCharacter avatar = StandOnFloor(friction);
            float goal = Where(avatar).X + 5f;

            float t = 0f;
            while (t < 20f)
            {
                float left = goal - Where(avatar).X;
                if (left < 0.1f) break;
                avatar.Velocity = new Vector3(Walk(), 0f, 0f);
                Step(1);
                t += JoltScene.TIMESTEP_IN_SECONDS;
            }

            avatar.Velocity = Vector3.Zero;
            Seconds(0.5f);

            TestContext.Out.WriteLine("MEASURE click to walk 5 m, floor " + (friction.HasValue ? friction.Value.ToString() : "terrain") + ": arrived after " + t.ToString("F2") + " s, stopped " + (Where(avatar).X - goal).ToString("F2") + " m past");
            Assert.That(t, Is.LessThan(within), "arrived");
            Assert.That(Where(avatar).X - goal, Is.InRange(-0.2f, 0.4f), "stopped at the point");
        }
    }
}
