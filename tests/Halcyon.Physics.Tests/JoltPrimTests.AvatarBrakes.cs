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
        /// A hit on a standing avatar slides it about v^2 / (2 k mu g) with v its change in speed (the exchange's numbers of D1 are unchanged), 1 to 3 cm for the 10 kg frictionless box at 5 m/s (a block slid
        /// 4 cm). The 1 kg ball at 10 m/s moves it too little to see. A heavy box that goes on pushing after the hit (a 100 kg box at 2 m/s, frictionless or of wood: 0.34 m and 0.06 m, a block
        /// 0.43 m and 0.08 m) is a push that goes on, which keeps the sliding grip: not a test of braking, so it has no row here.
        /// </summary>
        [TestCase(false, false, 10f, 5f, 0.0f, 0.03f)]
        [TestCase(true, false, 1f, 10f, 0.0f, 0.01f)]
        public void AHitSlidesAnAvatarLikeAPersonStoppingAndNotLikeABlock(bool ball, bool wood, float kg, float speed, float atLeast, float atMost)
        {
            var r = HitStandingAvatar(MiddleBody, ball, kg, speed, 3f, wood);

            float block = r.avatarPeak * r.avatarPeak / (2f * Material.AVATAR_SHOES.DynamicFriction * Hit79Gravity);
            Assert.That(r.avatarMoved, Is.InRange(atLeast, atMost), "slid (a block would slide " + block.ToString("F3") + " m)");
        }

        /// <summary>A push of 3 m/s on the terrain stops in v^2 / (2 k mu g): 0.34 m by the formula and 0.29 m measured (the friction step runs before the move), where a block slid 0.77 m by the formula and 0.72 m measured. The expected values follow <see cref="JoltCharacter.BRAKING_FACTOR"/>, by design: tuning k moves the tests with it.</summary>
        [Test]
        public void APushedAvatarStopsInVSquaredOverTwoKMuG()
        {
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f);
            avatar.AddForce(new Vector3(3f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);

            var r = SlideUntilStopped(avatar);

            Assert.That(r.slid, Is.EqualTo(9f / (2f * BrakingOnTerrain())).Within(0.06f), "about 0.34 m by the formula, 0.29 m measured");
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
        /// a key down keeps about 0.65 m/s after 0.4 s (3 - 0.6 x 9.8 x 0.4), where braking would have stopped it in 0.2 s.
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

        /// <summary>
        /// While an avatar goes on pushing another it resists with its sliding grip, mu_k m g (ADR physics/0008 item 7; check 18 holds: two avatars of the middle sliders push one along, 2.8 m in 4 s,
        /// which braking at k mu g would make impossible: 6.9 m/s^2 of shove against 13.4 of braking); when the push ends the pushed avatar brakes like any other and stops in a few cm, not a stride.
        /// </summary>
        [Test]
        public void ThePushedAvatarBrakesWhenTheWalkerLetsGo()
        {
            JoltCharacter stander = AddAvatar(new Vector3(102f, 128f, Ground + StandingCentre + 0.3f), false, MiddleBody.mass, MiddleBody.hip);
            JoltCharacter walker = AddAvatar(new Vector3(100f, 128f, Ground + StandingCentre + 0.3f), false, MiddleBody.mass, MiddleBody.hip);
            Seconds(1.5f);
            float s0 = Where(stander).X;
            walker.Velocity = new Vector3(AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity), 0f, 0f);
            Seconds(4f);
            float pushed = Where(stander).X - s0;
            float going = HorizontalSpeed(stander.CarriedVelocity);

            walker.Velocity = Vector3.Zero;
            float letGoAt = Where(stander).X;
            Seconds(0.15f);
            float after = HorizontalSpeed(stander.CarriedVelocity);
            Seconds(1f);
            float rolled = Where(stander).X - letGoAt;
            TestContext.Out.WriteLine("MEASURE let go: going " + going.ToString("F2") + " m/s, 0.15 s later " + after.ToString("F3") + " m/s, rolled on " + rolled.ToString("F3") + " m, pushed " + pushed.ToString("F2") + " m");

            Assert.That(pushed, Is.InRange(2.0f, 3.6f), "pushed along while the walker went on (check 18: 2.75 m in 4 s)");
            Assert.That(going, Is.GreaterThan(1f), "and moving at about the walker's speed");
            Assert.That(after, Is.LessThan(0.4f), "nearly stopped within 0.15 s of the walker letting go (a block's slowing: 0.7 m/s left)");
            Assert.That(rolled, Is.LessThan(0.17f), "rolled on 0.14 m (the push is taken to go on for two moves after the last shove, then it brakes), a block's 0.21 m");
        }

        // ---- review of brief 111: a friction that is not a number must not freeze an avatar ----

        private static void AssertFinite(IMaterial m, string where)
        {
            Assert.That(float.IsFinite(m.StaticFriction), Is.True, where + ": static friction " + m.StaticFriction);
            Assert.That(float.IsFinite(m.DynamicFriction), Is.True, where + ": dynamic friction " + m.DynamicFriction);
            Assert.That(float.IsFinite(m.Restitution), Is.True, where + ": restitution " + m.Restitution);
            Assert.That(float.IsFinite(m.Density), Is.True, where + ": density " + m.Density);
            Assert.That(float.IsFinite(m.GravityMultiplier), Is.True, where + ": gravity multiplier " + m.GravityMultiplier);
        }

        /// <summary>A material never holds a value that is not finite: a stored or received NaN or infinity becomes the default, so that no combine of friction can be NaN.</summary>
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void AMaterialNeverHoldsAValueThatIsNotFinite(float bad)
        {
            AssertFinite(new Material(bad, bad, bad, bad, bad), "constructed");

            Material m = new Material(0.5f, 0.4f, 0.3f, 600f, 1f);
            m.StaticFriction = bad;
            m.DynamicFriction = bad;
            m.Restitution = bad;
            m.Density = bad;
            m.GravityMultiplier = bad;
            AssertFinite(m, "set");

            Assert.That(float.IsFinite(Material.CombineDynamicFriction(Material.AVATAR_SHOES, m)), Is.True);
            Assert.That(float.IsFinite(Material.CombineStaticFriction(Material.AVATAR_SHOES, m)), Is.True);
            Assert.That(float.IsFinite(Material.CombineRestitution(Material.AVATAR_SHOES, m)), Is.True);
        }

        /// <summary>What a script's llSetPhysicsMaterial sends (Utils.Clamp lets NaN through) never reaches a prim's material as NaN: (float)"nan" in a script makes one.</summary>
        [Test]
        public void ANotANumberFromAScriptNeverReachesAPrimsMaterial()
        {
            JoltPrim prim = AddBox(new Vector3(100f, 128f, Ground + 0.5f), new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            prim.SetMaterial(new MaterialDesc
            {
                Restitution = float.NaN,
                StaticFriction = float.NaN,
                DynamicFriction = float.NaN,
                Density = 1000f,
                GravityMultiplier = float.NaN,
                MaterialPreset = MaterialDesc.NO_PRESET
            }, false, MaterialChanges.Friction | MaterialChanges.Restitution | MaterialChanges.GravityMultiplier);
            Seconds(0.2f);

            AssertFinite(prim.GetMaterial(), "after llSetPhysicsMaterial of NaN");
        }

        /// <summary>The probe of the review: an avatar standing on a floor whose friction is NaN is not frozen: a push is braked to a stop, and a key still walks it.</summary>
        [Test]
        public void AnAvatarOnAFloorOfNotANumberFrictionStillStopsAndWalks()
        {
            Material bad = new Material(float.NaN, float.NaN, 0.1f, 1000f);
            AddBox(new Vector3(100f, 128f, Ground + 0.5f), new Vector3(30f, 30f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup, bad);
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f, Ground + 1f);
            avatar.AddForce(new Vector3(3f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);
            Seconds(1.5f);

            Assert.That(float.IsFinite(avatar.CarriedVelocity.X) && float.IsFinite(Where(avatar).X), Is.True, "still finite");
            Assert.That(avatar.CarriedVelocity.X, Is.EqualTo(0f).Within(0.01f), "the push was spent");

            float y0 = Where(avatar).Y;
            avatar.Velocity = new Vector3(0f, AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity), 0f);
            Seconds(1f);
            Assert.That(Where(avatar).Y - y0, Is.GreaterThan(0.5f), "and a key still walks it (it never moved again)");
        }

        // ---- review of brief 111: a script push that keeps coming is a push that goes on ----

        /// <summary>
        /// A script that pushes an avatar again and again (llPushObject in a timer, an attachment's llApplyImpulse) pushes it as it did before braking existed: the impulses 2.5 moves apart keep the avatar
        /// on its sliding grip, as a prim or an avatar that keeps pushing does. 1 m/s every 5 frames for 3 s took the avatar 16.1 m before braking and 0.79 m with braking and no exemption (the
        /// review's probe); a single push is still braked.
        /// </summary>
        [TestCase(5, 12f)]
        [TestCase(1, 17f)]
        public void ARepeatingScriptPushMovesTheAvatarAsFarAsItDidBeforeBraking(int everyFrames, float atLeast)
        {
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f);
            float x0 = Where(avatar).X;
            float each = everyFrames == 1 ? 0.25f : 1f;
            for (int i = 0; i < 135; i++)
            {
                if (i % everyFrames == 0) avatar.AddForce(new Vector3(each * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);
                Step(1);
            }

            TestContext.Out.WriteLine("MEASURE repeating push every " + everyFrames + " frames: " + (Where(avatar).X - x0).ToString("F2") + " m");
            Assert.That(Where(avatar).X - x0, Is.GreaterThan(atLeast), "pushed along: 15.2 m every 5 frames (16.1 before braking, 0.79 braked between the pushes) and 22.1 m every frame (6.7 braked)");
        }

        /// <summary>A push that does not keep coming is braked each time: 3 m/s once a second goes 0.29 m each, not the 3 m/s x 0.5 s a sliding block would.</summary>
        [Test]
        public void APushOnceASecondIsBrakedEachTime()
        {
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f);
            float x0 = Where(avatar).X;
            for (int push = 0; push < 3; push++)
            {
                avatar.AddForce(new Vector3(3f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);
                Seconds(1f);
            }

            Assert.That(Where(avatar).X - x0, Is.EqualTo(3f * 0.29f).Within(0.25f), "three pushes, each stopped in a step or two");
        }

        // ---- review of brief 111: what the tests did not hold ----

        /// <summary>
        /// Braking is for an avatar the controller reports standing on ground (`OnGround`): at the edge of a ledge the controller reports "steep ground" and then "in the air" for a few moves while the
        /// character still reports standing (its 90 ms of grace), and in those moves the avatar's own velocity is slowed at the block's rate, not braked. The decision is private to the character
        /// (`OwnVelocityDeceleration`), so the test reads it where it is made, in the grace after the avatar has walked to an edge and let go of the key, and again standing.
        /// </summary>
        [Test]
        public void TheDecelerationIsTheBlocksInTheGraceAfterAnEdgeAndKMuGStanding()
        {
            System.Reflection.MethodInfo decel = typeof(JoltCharacter).GetMethod("OwnVelocityDeceleration", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            System.Reflection.FieldInfo controller = typeof(JoltCharacter).GetField("_character", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Assert.That(decel, Is.Not.Null);
            Assert.That(controller, Is.Not.Null);

            AddBox(new Vector3(40f, 128f, Ground + 1.5f), new Vector3(20f, 20f, 3f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter walker = StandAvatar(MiddleBody, 47f, 128f, Ground + 3f);
            walker.Velocity = new Vector3(AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity), 0f, 0f);
            float block = Material.AVATAR_SHOES.DynamicFriction * Hit79Gravity;

            bool seen = false;
            for (int i = 0; i < 400 && !seen; i++)
            {
                Step(1);
                if (!walker.CollidingGround || ((dynamic)controller.GetValue(walker)).GroundState.ToString() != "InAir") continue;

                // in the grace: the character says standing, the controller says in the air; the key is let go, so only the ground state keeps it from braking
                walker.Velocity = Vector3.Zero;
                seen = true;
                Assert.That((float)decel.Invoke(walker, null), Is.EqualTo(block).Within(0.01f), "the grace after the ground is gone: the block's rate");
            }

            Assert.That(seen, Is.True, "the walk off the ledge passed through the grace");
            Assert.That((float)decel.Invoke(StandAvatar(MiddleBody, 100f, 128f), null), Is.EqualTo(BrakingOnTerrain()).Within(0.01f), "standing, no key, nothing pushing: k mu g");
        }

        /// <summary>
        /// Putting the avatar somewhere by fiat (a teleport, a sit's move) forgets that it was being pushed: a push that goes on is not carried to the new place, so the first push there is braked.
        /// A script pushing every frame for a moment, a relocation, and one push of 5 m/s in the same step: 0.86 m, where the stale count of moves since the last impulse took the first moves at the
        /// block's rate (about 1.1 m).
        /// </summary>
        [Test]
        public void ARelocationForgetsThatAPushWasGoingOn()
        {
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f);
            JoltCharacter control = StandAvatar(MiddleBody, 100f, 150f);      // never pushed before: the same single push is the measure (the contact dynamics vary a little with the tests that ran before)
            for (int i = 0; i < 12; i++)
            {
                avatar.AddForce(new Vector3(0.1f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);
                Step(1);
            }

            avatar.ClearCarriedVelocity();
            avatar.AddForce(new Vector3(5f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);
            control.AddForce(new Vector3(5f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);
            float a0 = Where(avatar).X, c0 = Where(control).X;
            Seconds(1.5f);

            float slid = Where(avatar).X - a0, controlSlid = Where(control).X - c0;
            TestContext.Out.WriteLine("MEASURE after a relocation: slid " + slid.ToString("F3") + " m, control " + controlSlid.ToString("F3") + " m");
            Assert.That(slid, Is.EqualTo(controlSlid).Within(0.1f), "braked from the first move as an avatar never pushed is (a stale count of moves took the first ones at the block's rate: 0.95 m against 0.72 m)");
        }

        /// <summary>
        /// Impulses three moves apart are not one push: a push that goes on needs an impulse within two moves of the one before. 1 m/s every 8 frames (four moves) is a push each time, braked each time,
        /// and takes the avatar a few tens of centimetres in 2 s (against 12 m or more if each came within the memory).
        /// </summary>
        [Test]
        public void ImpulsesFourMovesApartAreEachBraked()
        {
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f);
            float x0 = Where(avatar).X;
            for (int i = 0; i < 136; i++)
            {
                if (i % 8 == 0) avatar.AddForce(new Vector3(1f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);
                Step(1);
            }

            TestContext.Out.WriteLine("MEASURE impulses 8 frames apart: " + (Where(avatar).X - x0).ToString("F2") + " m");
            Assert.That(Where(avatar).X - x0, Is.LessThan(2f), "braked each time (17 pushes of 1 m/s, 3 cm each)");
        }

        /// <summary>
        /// An avatar riding a moving floor brakes against the floor: a push of 2 m/s along the floor's way, which carries the floor's 3 m/s, is spent in 0.13 s and the avatar goes on with the floor; it is
        /// neither exempt (0.34 m relative to the floor, a block's) nor braked against the ground (it would be left behind).
        /// </summary>
        [Test]
        public void ARiderBrakesAgainstTheFloorItRidesAndNotAgainstTheGround()
        {
            JoltPrim platform = AddPhysicalBox(new Vector3(128f, 60f, Ground + 5f), new Vector3(6f, 6f, 0.5f), new Material(0.5f, 0.4f, 0f, 1000f / 18f));
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 60f, Ground + 5.25f + StandingCentre + 0.05f), false, MiddleBody.mass, MiddleBody.hip);

            float relativeAtPush = 0f, relativeEnd = 0f, platformX = 0f;
            for (int i = 0; i < 330; i++)
            {
                float v = i < 67 ? 0f : 3f * Math.Min(1f, (i - 67) / 30f);
                RunSync(scene =>
                {
                    scene.World.Bodies.SetGravityFactor(platform.Body, 0f);
                    scene.World.Bodies.SetLinearAndAngularVelocity(platform.Body, new System.Numerics.Vector3(v, 0f, 0f), System.Numerics.Vector3.Zero);
                });
                if (i == 200) avatar.AddForce(new Vector3(2f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);
                Step(1);
                RunSync(scene => platformX = scene.World.Bodies.GetPosition(platform.Body).X);
                if (i == 199) relativeAtPush = Where(avatar).X - platformX;
                relativeEnd = Where(avatar).X - platformX;
            }

            float slid = relativeEnd - relativeAtPush;
            TestContext.Out.WriteLine("MEASURE rider: slid " + slid.ToString("F3") + " m relative to the floor");
            Assert.That(slid, Is.InRange(0.04f, 0.22f), "braked against the floor (0.12 m by the rule, 0.34 m as a block, about -3 m left behind if braked against the ground)");
        }
    }
}
