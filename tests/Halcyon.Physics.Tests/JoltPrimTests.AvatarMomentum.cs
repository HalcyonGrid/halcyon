using System;
using System.Collections.Generic;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// The avatar keeps its momentum in the air, and a moving avatar delivers it (brief 79d stage 2, ADR physics/0008 items 3 and 4; the spike D2's numbers). Every way into falling keeps the avatar's
    /// whole velocity vector; only gravity and the air model act on it; on landing the horizontal part carries on and the foot's friction stops it. The paths are compared with a point of the
    /// avatar's mass integrated in 1 ms steps under gravity and the avatar's drag (ADR physics/0007 item 3).
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>The avatar's box in the air (0.45 x 0.6 x height, upright) as the face model sees it: the drag force at velocity u in still air.</summary>
        private static System.Numerics.Vector3 FallingDrag(System.Numerics.Vector3 u, float z)
        {
            float hx = 0.45f / 2f, hy = 0.6f / 2f, hz = AvatarHeight / 2f;
            float rho = Atmosphere.AirDensity(z - (Ground - 10f));
            System.Numerics.Vector3 force = System.Numerics.Vector3.Zero;
            (System.Numerics.Vector3 n, float area)[] faces =
            {
                (System.Numerics.Vector3.UnitX, 4f * hy * hz), (-System.Numerics.Vector3.UnitX, 4f * hy * hz),
                (System.Numerics.Vector3.UnitY, 4f * hx * hz), (-System.Numerics.Vector3.UnitY, 4f * hx * hz),
                (System.Numerics.Vector3.UnitZ, 4f * hx * hy), (-System.Numerics.Vector3.UnitZ, 4f * hx * hy),
            };
            foreach (var f in faces)
            {
                float un = System.Numerics.Vector3.Dot(u, f.n);
                if (un > 0f) force -= 0.5f * rho * JoltPrim.AIR_CP * f.area * un * un * f.n;
                System.Numerics.Vector3 ut = u - un * f.n;
                force -= 0.5f * rho * JoltPrim.AIR_CF * f.area * ut.Length() * ut;
            }

            return force;
        }

        /// <summary>A point of the avatar's mass from p0 at v0 under gravity and the avatar's drag, at time t; it stops at the ground.</summary>
        private static Vector3 BallisticPath(Vector3 p0, Vector3 v0, float mass, float t)
        {
            System.Numerics.Vector3 p = PhysUtil.OmvVectorToJolt(p0), v = PhysUtil.OmvVectorToJolt(v0);
            const float dt = 0.001f;
            for (float s = 0f; s < t; s += dt)
            {
                v += (new System.Numerics.Vector3(0f, 0f, -Hit79Gravity) + FallingDrag(v, p.Z) / mass) * dt;
                p += v * dt;
                if (p.Z < Ground + StandingCentre) { p.Z = Ground + StandingCentre; break; }
            }

            return PhysUtil.JoltVectorToOmv(p);
        }

        /// <summary>Flies at the given velocity for 1.5 s high above the ground, turns flight off with the keys let go, and returns where it was and where it is after the given seconds, and the velocity it had.</summary>
        private (Vector3 v0, Vector3 p0, Vector3 moved) FlightOff(Vector3 flying, float seconds, bool keysHeld = false)
        {
            JoltCharacter avatar = AddAvatar(new Vector3(60f, 128f, Ground + 100f), true, MiddleBody.mass, MiddleBody.hip);
            avatar.Velocity = flying;
            Seconds(1.5f);
            Vector3 v0 = avatar.Velocity, p0 = Where(avatar);
            avatar.Flying = false;
            avatar.Velocity = keysHeld ? new Vector3(AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity), 0f, 0f) : Vector3.Zero;
            Seconds(seconds);
            return (v0, p0, Where(avatar) - p0);
        }

        private static readonly float FlyLevel = AvatarBody.FlySpeed, FlyDiagonal = (float)Math.Cos(Math.PI / 4.0) * AvatarBody.FlySpeed;

        /// <summary>Flight turned off at 15.36 m/s, the keys let go: the avatar keeps its whole velocity and follows the ballistic path (level, climbing and diving at 45 degrees).</summary>
        [TestCase("level", 15.36f, 0f)]
        [TestCase("climb", 10.86f, 10.86f)]
        [TestCase("dive", 10.86f, -10.86f)]
        public void FlightTurnedOffAtSpeedKeepsTheWholeVelocityAndFollowsTheBallisticPath(string name, float vx, float vz)
        {
            var r = FlightOff(new Vector3(vx, 0f, vz), 1f);

            Vector3 ballistic = BallisticPath(r.p0, r.v0, MiddleBody.mass, 1f) - r.p0;
            Assert.That(r.moved.X, Is.EqualTo(ballistic.X).Within(0.8f), name + ": across after 1 s");
            Assert.That(r.moved.Z, Is.EqualTo(ballistic.Z).Within(0.8f), name + ": up after 1 s");
            Assert.That(r.moved.X, Is.GreaterThan(9f), name + ": it did not fall from rest (it used to: 0 m across)");
        }

        [Test]
        public void FlightTurnedOffClimbingStraightUpRisesBallistically()
        {
            var r = FlightOff(new Vector3(0f, 0f, AvatarBody.FlySpeed), 0.5f);

            Assert.That(r.moved.Z, Is.EqualTo(6.4f).Within(0.5f), "straight up at 15.36 m/s: carried on upwards until gravity turns it");
            Assert.That(Math.Abs(r.moved.X), Is.LessThan(0.1f));
        }

        [Test]
        public void FlightTurnedOffDivingStraightDownKeepsTheDivesSpeed()
        {
            var r = FlightOff(new Vector3(0f, 0f, -AvatarBody.FlySpeed), 0.5f);

            Assert.That(r.moved.Z, Is.EqualTo(-9.07f).Within(0.5f), "it falls on at the dive's speed (from rest it would fall 1.2 m)");
        }

        /// <summary>On landing the horizontal part carries on and the avatar brakes like a person, no key down: v^2 / (2 k mu g) after the landing (brief 111; it was the block's v^2 / (2 mu_k g)).</summary>
        [Test]
        public void ALandingSlidesOnBythePushedAvatarsRuleOfTheFootsFriction()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(60f, 128f, Ground + 6f), true, MiddleBody.mass, MiddleBody.hip);
            avatar.Velocity = new Vector3(AvatarBody.FlySpeed, 0f, 0f);
            Seconds(0.5f);
            avatar.Flying = false;
            avatar.Velocity = Vector3.Zero;

            float landedX = float.NaN, landSpeed = 0f;
            for (int i = 0; i < 400 && float.IsNaN(landedX); i++)
            {
                Step(1);
                if (avatar.CollidingGround)
                {
                    landedX = Where(avatar).X;
                    landSpeed = HorizontalSpeed(avatar.Velocity);
                }
            }

            Assert.That(landedX, Is.Not.NaN, "it landed");
            Seconds(4f);
            float slid = Where(avatar).X - landedX;
            float expected = landSpeed * landSpeed / (2f * BrakingOnTerrain());
            Assert.That(landSpeed, Is.GreaterThan(5f), "it landed with the speed it carried");
            Assert.That(slid, Is.EqualTo(expected).Within(expected * 0.2f + 0.3f));
        }

        /// <summary>The keys let go during a fall keep what the avatar has: walking off and letting go 0.3 s into the fall it is carried out (1.4 m), not stopped in the air (0.8 m).</summary>
        [TestCase("run-held", 2.4f, 2.8f)]
        [TestCase("run-let-go-at-edge", 2.4f, 2.8f)]
        [TestCase("walk-let-go-in-fall", 1.2f, 1.6f)]
        public void RunningOffALedgeCarriesTheAvatarOut(string kase, float least, float most)
        {
            float walk = AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity);
            AddBox(new Vector3(110f, 128f, Ground + 1.5f), new Vector3(20f, 20f, 3f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = StandAvatar(MiddleBody, 117f, 128f, Ground + 3f);
            avatar.SetAlwaysRun = kase.StartsWith("run");
            avatar.Velocity = new Vector3(walk, 0f, 0f);

            bool off = false, landed = false;
            float landedX = float.NaN, offTime = 0f;
            for (int i = 0; i < 800 && !landed; i++)
            {
                Step(1);
                Vector3 p = Where(avatar);
                if (!off && !avatar.CollidingGround && p.X > 120f)
                {
                    off = true;
                    if (kase == "run-let-go-at-edge") avatar.Velocity = Vector3.Zero;
                }

                if (off)
                {
                    offTime += JoltScene.TIMESTEP_IN_SECONDS;
                    if (kase == "walk-let-go-in-fall" && Math.Abs(offTime - 0.3f) < 0.008f) avatar.Velocity = Vector3.Zero;
                    if (avatar.CollidingGround && p.Z < Ground + 1f) { landed = true; landedX = p.X - 120f; }
                }
            }

            Assert.That(landed, Is.True);
            Assert.That(landedX, Is.InRange(least, most), "landed beyond the edge (ballistic at 3.14 m/s over 3 m: 2.46 m)");
        }

        /// <summary>A key held in the air no longer cancels what the avatar carries: a push given in the air with a key down keeps its speed (it was zeroed at the first move).</summary>
        [Test]
        public void AKeyHeldInTheAirDoesNotCancelACarriedVelocity()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(60f, 128f, Ground + 100f), false, MiddleBody.mass, MiddleBody.hip);
            Seconds(0.2f);
            avatar.AddForce(new Vector3(8f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);
            avatar.Velocity = new Vector3(0f, AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity), 0f);
            Seconds(0.5f);

            Assert.That(avatar.CarriedVelocity.X, Is.GreaterThan(7f), "the push is carried with the key down");
            Assert.That(avatar.CarriedVelocity.Y, Is.GreaterThan(1f), "and the key still moves it at the walk (a key pressed in mid-air gives the walk's speed)");
        }

        /// <summary>A key pressed in mid-air from a standstill still gives the walk's speed, and letting it go keeps it.</summary>
        [Test]
        public void AKeyPressedInTheAirGivesTheWalkAndLettingItGoKeepsIt()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(60f, 128f, Ground + 100f), false, MiddleBody.mass, MiddleBody.hip);
            Seconds(0.2f);
            float walk = AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity);
            avatar.Velocity = new Vector3(walk, 0f, 0f);
            Seconds(1f);
            Assert.That(avatar.CarriedVelocity.X, Is.EqualTo(walk).Within(0.15f));

            avatar.Velocity = Vector3.Zero;
            Seconds(0.5f);
            Assert.That(avatar.CarriedVelocity.X, Is.EqualTo(walk).Within(0.15f), "let go: it keeps what it has");
        }

        /// <summary>Landing with the key still held does not double the speed: the carried walk is not added to the walk.</summary>
        [Test]
        public void LandingWithAKeyHeldDoesNotDoubleTheSpeed()
        {
            float walk = AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity);
            AddBox(new Vector3(110f, 128f, Ground + 0.5f), new Vector3(20f, 20f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = StandAvatar(MiddleBody, 117f, 128f, Ground + 1f);
            avatar.Velocity = new Vector3(walk, 0f, 0f);

            float fastest = 0f;
            bool wasOff = false;
            for (int i = 0; i < 200; i++)
            {
                Step(1);
                if (Where(avatar).X > 120.5f)
                {
                    wasOff = wasOff || !avatar.CollidingGround;
                    fastest = Math.Max(fastest, HorizontalSpeed(avatar.Velocity));
                }
            }

            Assert.That(wasOff, Is.True, "it stepped off the edge and fell");
            Assert.That(fastest, Is.LessThan(walk * 1.15f), "walking off a curb is not a burst of double speed");
        }

        // ---- item 4: a moving avatar delivers its momentum ----

        private List<JoltPrim> BoxStack(float x, float y, float size, int count)
        {
            var boxes = new List<JoltPrim>();
            for (int i = 0; i < count; i++) boxes.Add(AddPhysicalBox(new Vector3(x, y, Ground + size / 2f + size * i), new Vector3(size, size, size), Material.WOOD));
            Seconds(2f);
            return boxes;
        }

        /// <summary>Into a stack of boxes at a walk, a run and flying at 15.36 m/s (spike D2): the walk field's four crates of 307 kg lose their top crates to a flying avatar and to nothing slower.</summary>
        [TestCase("walk", 0)]
        [TestCase("run", 0)]
        [TestCase("fly", 1)]
        public void AFlyingAvatarTopplesTheWalkFieldsCrateStackAndAWalkingOneDoesNot(string approach, int atLeastFell)
        {
            List<JoltPrim> boxes = BoxStack(128f, 128f, 0.8f, 4);
            var starts = new List<Vector3>();
            foreach (JoltPrim b in boxes) starts.Add(PositionOf(b));

            JoltCharacter avatar = approach == "fly"
                ? AddAvatar(new Vector3(118f, 128f, Ground + 1.4f), true, MiddleBody.mass, MiddleBody.hip)
                : StandAvatar(MiddleBody, 124f, 128f);
            avatar.SetAlwaysRun = approach == "run";
            avatar.Velocity = new Vector3(approach == "fly" ? AvatarBody.FlySpeed : AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity), 0f, 0f);
            Seconds(2.5f);
            avatar.Velocity = Vector3.Zero;
            Seconds(4f);

            int fell = 0;
            for (int i = 0; i < boxes.Count; i++)
            {
                if (starts[i].Z - PositionOf(boxes[i]).Z > 0.4f) fell++;
            }

            if (atLeastFell > 0) Assert.That(fell, Is.GreaterThanOrEqualTo(atLeastFell), "boxes that fell");
            else Assert.That(fell, Is.EqualTo(0), "boxes that fell");
        }

        /// <summary>
        /// The shove of an avatar in the air is bounded by its momentum, m_a times its speed into the prim, and not by a grip it does not have (14 N s over a move at the middle sliders): flying at 15.36 m/s into
        /// a 300 kg crate gives it about 3.5 m/s, and a walking avatar (on the ground, its grip) hardly moves it.
        /// </summary>
        [TestCase(true, 2f)]
        [TestCase(false, 0.3f)]
        public void AnAvatarInTheAirGivesAHeavyCrateItsMomentum(bool flying, float fastestLeastOrMost)
        {
            JoltPrim crate = AddPhysicalBox(new Vector3(128f, 128f, Ground + 0.3f), new Vector3(0.6f, 0.6f, 0.6f), OfDensity(300f / 0.216f));
            Seconds(0.5f);
            JoltCharacter avatar = flying
                ? AddAvatar(new Vector3(118f, 128f, Ground + 0.9f), true, MiddleBody.mass, MiddleBody.hip)
                : StandAvatar(MiddleBody, 124f, 128f);
            avatar.Velocity = new Vector3(flying ? AvatarBody.FlySpeed : AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity) * 2f, 0f, 0f);
            avatar.SetAlwaysRun = !flying;

            float fastest = 0f;
            for (int i = 0; i < 150; i++)
            {
                Step(1);
                fastest = Math.Max(fastest, crate.BodyLinearVelocity.X);
            }

            if (flying) Assert.That(fastest, Is.GreaterThan(fastestLeastOrMost), "momentum 70 kg x 15 m/s over 300 kg");
            else Assert.That(fastest, Is.LessThan(fastestLeastOrMost), "a runner on the ground has its grip only");
        }

        /// <summary>The seed's stack of region A (five 1 m boxes of wood, 600 kg each, 3 t) is held by its own friction at a walk, a run and in flight.</summary>
        [TestCase("walk")]
        [TestCase("fly")]
        public void ThreeTonnesOfBoxesStandAgainstAnAvatar(string approach)
        {
            List<JoltPrim> boxes = BoxStack(128f, 128f, 1f, 5);
            var starts = new List<Vector3>();
            foreach (JoltPrim b in boxes) starts.Add(PositionOf(b));

            JoltCharacter avatar = approach == "fly"
                ? AddAvatar(new Vector3(118f, 128f, Ground + 1.4f), true, MiddleBody.mass, MiddleBody.hip)
                : StandAvatar(MiddleBody, 124f, 128f);
            avatar.Velocity = new Vector3(approach == "fly" ? AvatarBody.FlySpeed : AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity), 0f, 0f);
            Seconds(2.5f);
            avatar.Velocity = Vector3.Zero;
            Seconds(3f);

            for (int i = 0; i < boxes.Count; i++)
            {
                Assert.That(Vector3.Distance(PositionOf(boxes[i]), starts[i]), Is.LessThan(0.6f), "box " + i + " stands");
            }
        }

        /// <summary>
        /// The momentum an avatar carries does not go with it when it is put somewhere by fiat (a teleport within the region, a sit's move): flight turned off at 15 m/s and then relocated, it lands where it
        /// was put and stays (it slid 14.7 m further).
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void CarriedMomentumIsDroppedWhenTheAvatarIsRelocated(bool explicitClear)
        {
            JoltCharacter avatar = AddAvatar(new Vector3(60f, 128f, Ground + 6f), true, MiddleBody.mass, MiddleBody.hip);
            avatar.Velocity = new Vector3(AvatarBody.FlySpeed, 0f, 0f);
            Seconds(0.5f);
            avatar.Flying = false;
            avatar.Velocity = Vector3.Zero;
            Seconds(0.1f);

            Vector3 to = new Vector3(100f, 150f, Ground + 6f);
            if (explicitClear)
            {
                avatar.ClearCarriedVelocity();
                avatar.Position = to + new Vector3(0f, 0f, 0.001f);
            }
            else
            {
                avatar.Position = to;
            }

            Seconds(4f);
            Assert.That(Where(avatar).X, Is.EqualTo(100f).Within(0.5f), "it fell where it was put and did not slide on");
            Assert.That(avatar.CollidingGround, Is.True);
        }

        /// <summary>Flight that ends right after a teleport does not take the old reported velocity back (it slid 15.6 m after arriving).</summary>
        [Test]
        public void FlightEndingRightAfterATeleportCarriesNothingToTheNewPlace()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(60f, 128f, Ground + 6f), true, MiddleBody.mass, MiddleBody.hip);
            avatar.Velocity = new Vector3(AvatarBody.FlySpeed, 0f, 0f);
            Seconds(0.5f);

            // what ScenePresence.Teleport does, and the Fly button at once
            avatar.Velocity = Vector3.Zero;
            avatar.ClearCarriedVelocity();
            avatar.Position = new Vector3(100f, 150f, Ground + 6f);
            avatar.Flying = false;

            Seconds(4f);
            Assert.That(Where(avatar).X, Is.EqualTo(100f).Within(0.5f), "it fell where it was put");
            Assert.That(avatar.CollidingGround, Is.True);
        }
    }
}
