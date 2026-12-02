using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Threading;
using LibreMetaverse;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 113 session 2 (ADR physics/0009 sections 1, 4 and 5 and the tests of section 7): the MOTION of a climb, through the real character in a real scene. The key is
    /// <see cref="JoltCharacter.JumpOrClimb"/>; a refusal is brief 112's jump bit for bit, which every refusal test asserts against a twin avatar that only jumps. The avatar faces +X at (100, 128)
    /// with its surface 0.05 m from a face at x = 100.25 (<see cref="FaceX"/>), as the probe's tests do.
    /// </summary>
    public partial class JoltPrimTests
    {
        private const float ClimbGravity = 9.8f;

        private static float JumpSpeedOf((float mass, float hip) body)
        {
            return AvatarBody.JumpSpeed(body.hip, ClimbGravity);
        }

        private static float ClimbWalkOf((float mass, float hip) body)
        {
            return AvatarBody.ClimbSpeed(body.hip, ClimbGravity);
        }

        /// <summary>ADR physics/0009 section 4: T = (h + 0.05 + x_d) / sqrt(0.25 g L), the rise and the move over (the settle onto the top is 0.1 s more).</summary>
        private static float ClimbSecondsOf((float mass, float hip) body, float topAboveTheFeet)
        {
            return (topAboveTheFeet + 0.05f + Over) / ClimbWalkOf(body);
        }

        private void Press(JoltCharacter avatar, (float mass, float hip) body, bool allowClimb = true)
        {
            avatar.JumpOrClimb(JumpSpeedOf(body), East, allowClimb);
        }

        /// <summary>What a climb did, sampled after every frame.</summary>
        private sealed class ClimbRun
        {
            public readonly List<Vector3> Path = new List<Vector3>();
            public readonly List<bool> Climbing = new List<bool>();
            public readonly List<bool> OnGround = new List<bool>();
            public bool Started, Finished;
            public float SecondsFromThePress;
            public float SecondsClimbing;
        }

        /// <summary>
        /// Steps frame by frame from a key press until the climb has started and ended (or <paramref name="maxSeconds"/>), sampling the avatar after each frame. <paramref name="each"/> is called
        /// before each frame with the seconds since the press.
        /// </summary>
        private ClimbRun RunTheClimb(JoltCharacter avatar, float maxSeconds = 4f, Action<float> each = null)
        {
            ClimbRun run = new ClimbRun();
            long pressed = Interlocked.Read(ref m_clock);
            long climbStarted = 0;
            int frames = (int)(maxSeconds / JoltScene.TIMESTEP_IN_SECONDS);
            for (int i = 0; i < frames; i++)
            {
                if (each != null) each((Interlocked.Read(ref m_clock) - pressed) * 0.001f);
                Step(1);
                bool climbing = avatar.IsClimbing;
                run.Path.Add(Where(avatar));
                run.Climbing.Add(climbing);
                run.OnGround.Add(avatar.CollidingGround);
                if (climbing && !run.Started)
                {
                    run.Started = true;
                    climbStarted = Interlocked.Read(ref m_clock);
                }

                if (run.Started && !climbing)
                {
                    run.Finished = true;
                    run.SecondsFromThePress = (Interlocked.Read(ref m_clock) - pressed) * 0.001f;
                    run.SecondsClimbing = (Interlocked.Read(ref m_clock) - climbStarted) * 0.001f;
                    break;
                }
            }

            return run;
        }

        /// <summary>The feet of the sampled capsule are never inside the box: the capsule is clear of a box whose face is at <see cref="FaceX"/> until its feet are over the top.</summary>
        private static void AssertNeverInsideTheBox(IEnumerable<Vector3> path, float top, float faceX = FaceX)
        {
            int i = 0;
            foreach (Vector3 p in path)
            {
                float feet = p.Z - AvatarHeight / 2f;
                if (feet < Ground + top - 0.03f)
                    Assert.That(p.X + 0.2f, Is.LessThanOrEqualTo(faceX + 0.02f), "the capsule is inside the box at frame " + i + " (feet " + (feet - Ground) + " over the ground)");
                i++;
            }
        }

        private JoltCharacter Twin((float mass, float hip) body)
        {
            return StandAvatar(body, 200f, 200f);
        }

        /// <summary>
        /// A key that is refused is brief 112's jump and nothing else: the avatar that pressed it and an avatar of the same body far away that only jumped rise and fall together, and the apex is half
        /// the hip height.
        /// </summary>
        private void AssertTheKeyWasTheJump(JoltCharacter avatar, JoltCharacter twin, (float mass, float hip) body, Action press = null)
        {
            float z0 = Where(avatar).Z, t0 = Where(twin).Z;
            if (press != null) press(); else Press(avatar, body);
            twin.Jump(JumpSpeedOf(body));

            float apex = 0f;
            for (int i = 0; i < 70; i++)
            {
                Step(1);
                float a = Where(avatar).Z - z0, t = Where(twin).Z - t0;
                apex = Math.Max(apex, a);
                // Up to the apex: past it the two are not the same path when the avatar has a push or a key on it (the plain jump differs from the twin's there with no climb in the code at all)
                if (i < 20) Assert.That(a, Is.EqualTo(t).Within(0.002f), "the avatar's rise differs from a plain jump at frame " + i);
            }

            Assert.That(apex, Is.EqualTo(0.5f * body.hip).Within(0.5f * body.hip * 0.06f + 0.01f), "a jump of half the hip height");
            Assert.That(avatar.IsClimbing, Is.False);
            Assert.That(avatar.TakeClimbArrival(), Is.False);
        }

        // ---- the positive rows ----

        /// <summary>
        /// Static boxes 2 m wide with tops at just above the walked edge, 0.6 L, 0.9 L and 1.19 L, the avatar standing 0.05 m from the face, for each of the three bodies: it ends standing on the
        /// top, its axis x_d ahead of the start, the feet on the top, in about T, its own velocity zero, and it was in the air throughout.
        /// </summary>
        [Category("Climb")]
        [Test]
        public void AJumpAtALedgeClimbsItAndEndsStandingOnTheTop([Values(0, 1, 2)] int bodyIndex, [Values(0, 1, 2, 3)] int kind)
        {
            var body = ClimbBodies[bodyIndex];
            float top = TopFor(body, kind);
            Ledge(top);
            JoltCharacter avatar = ClimbAvatar(body);
            Vector3 start = Where(avatar);
            float h = Ground + top - FeetOf(avatar);

            Press(avatar, body);
            ClimbRun run = RunTheClimb(avatar);

            Assert.That(run.Started, Is.True, "no climb started");
            Assert.That(run.Finished, Is.True, "the climb did not end");
            Vector3 end = Where(avatar);
            Assert.That(end.X - start.X, Is.EqualTo(Over).Within(0.05f), "x_d ahead of the start");
            Assert.That(end.Y, Is.EqualTo(start.Y).Within(0.02f));
            Assert.That(FeetOf(avatar), Is.EqualTo(Ground + top).Within(0.03f), "the feet on the top");
            Assert.That(avatar.CollidingGround, Is.True);
            Assert.That(avatar.CarriedVelocity.Length(), Is.LessThan(0.05f), "own velocity zero");
            Assert.That(avatar.Velocity.Length(), Is.LessThan(0.1f));
            float t = ClimbSecondsOf(body, h);
            Assert.That(run.SecondsClimbing, Is.EqualTo(t + 0.1f).Within(0.05f), "T, and the settle onto the top (about 0.1 s) and the moves' own cadence");
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(1));
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Aborted), Is.EqualTo(0));
            Assert.That(avatar.TakeClimbArrival(), Is.True, "the arrival flag");
            Assert.That(avatar.TakeClimbArrival(), Is.False, "is one-shot");
            AssertNeverInsideTheBox(run.Path, top);

            // in the air from the second move until the last: IsColliding and CollidingGround are false
            int from = 4, to = run.Path.Count - 8;
            for (int i = from; i < to; i++)
                Assert.That(run.OnGround[i], Is.False, "on the ground at frame " + i + " of the climb");
        }

        /// <summary>The climb's velocities are what a viewer follows: up at the walk, then over at the walk.</summary>
        [Category("Climb")]
        [Test]
        public void TheClimbReportsItsVelocity()
        {
            var body = MiddleBody;
            float top = 0.9f * body.hip;
            Ledge(top);
            JoltCharacter avatar = ClimbAvatar(body);
            float walk = ClimbWalkOf(body);

            Press(avatar, body);
            float peakUp = 0f, peakOver = 0f;
            ClimbRun run = RunTheClimb(avatar, 4f, s =>
            {
                peakUp = Math.Max(peakUp, avatar.Velocity.Z);
                peakOver = Math.Max(peakOver, avatar.Velocity.X);
            });

            Assert.That(run.Finished, Is.True);
            Assert.That(peakUp, Is.EqualTo(walk).Within(0.1f), "the rise is at the walk's speed");
            Assert.That(peakOver, Is.EqualTo(walk).Within(0.1f), "so is the move over");
        }

        /// <summary>The same walking into the box at the walk and jumping 0.1 m from it.</summary>
        [Category("Climb")]
        [Test]
        public void AWalkingJumpAtALedgeClimbsIt([Values(0, 1, 2)] int bodyIndex)
        {
            var body = ClimbBodies[bodyIndex];
            float top = 0.9f * body.hip;
            Ledge(top);
            JoltCharacter avatar = ClimbAvatar(body, 99f);

            avatar.Velocity = new Vector3(ClimbWalkOf(body), 0f, 0f);
            for (int i = 0; i < 200 && Where(avatar).X + 0.2f < FaceX - 0.1f; i++) Step(1);
            Assert.That(Where(avatar).X, Is.LessThan(100.0f), "it has not reached the box yet");

            Press(avatar, body);
            ClimbRun run = RunTheClimb(avatar);

            Assert.That(run.Finished, Is.True, "the climb did not end");
            Assert.That(FeetOf(avatar), Is.EqualTo(Ground + top).Within(0.04f));
            Assert.That(Where(avatar).X, Is.GreaterThan(FaceX), "on the top");
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(1));
            AssertNeverInsideTheBox(run.Path, top);
        }

        /// <summary>The forward key held through the climb: it walks on along the top after arrival, from the walk's ramp.</summary>
        [Category("Climb")]
        [Test]
        public void AForwardKeyHeldThroughTheClimbWalksOnAfterArrival()
        {
            var body = MiddleBody;
            float top = 0.9f * body.hip;
            Ledge(top, 6f);
            JoltCharacter avatar = ClimbAvatar(body);
            avatar.Velocity = new Vector3(ClimbWalkOf(body), 0f, 0f);
            Seconds(0.5f);

            Press(avatar, body);
            ClimbRun run = RunTheClimb(avatar);
            Assert.That(run.Finished, Is.True);
            float arrivedAt = Where(avatar).X;
            Seconds(1.5f);

            Assert.That(Where(avatar).X, Is.GreaterThan(arrivedAt + 0.8f), "it walks on along the top");
            Assert.That(FeetOf(avatar), Is.EqualTo(Ground + top).Within(0.04f), "and stays on it");
            Assert.That(avatar.CollidingGround, Is.True);
            Assert.That(avatar.CarriedVelocity.Length(), Is.LessThan(0.1f), "the walk is the key's, not carried");
        }

        /// <summary>A static box at 30 degrees off the heading: climbed along the heading.</summary>
        [Category("Climb")]
        [Test]
        public void AFaceTurned30DegreesIsClimbedAlongTheHeading()
        {
            var body = MiddleBody;
            float top = 0.9f * body.hip;
            float degrees = 30f;
            Quaternion turn = Quaternion.CreateFromAxisAngle(new Vector3(0f, 0f, 1f), degrees * (float)Math.PI / 180f);
            float half = 3f;
            Vector3 centre = new Vector3(FaceX + half * (float)Math.Cos(degrees * Math.PI / 180.0), 128f + half * (float)Math.Sin(degrees * Math.PI / 180.0), Ground + top / 2f);
            AddBox(centre, new Vector3(2f * half, 2f * half, top), JoltScene.AddPrimShapeFlags.FromSceneStartup, null, turn);
            JoltCharacter avatar = ClimbAvatar(body);

            Press(avatar, body);
            ClimbRun run = RunTheClimb(avatar);

            Assert.That(run.Finished, Is.True);
            Assert.That(FeetOf(avatar), Is.EqualTo(Ground + top).Within(0.04f), "on the top");
            Assert.That(Where(avatar).X, Is.GreaterThan(100.3f));
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(1));
        }

        /// <summary>A static box at 50 degrees off the heading is not faced: the jump.</summary>
        [Category("Climb")]
        [Test]
        public void AFaceTurned50DegreesIsTheJump()
        {
            var body = MiddleBody;
            float top = 0.9f * body.hip;
            float degrees = 50f;
            Quaternion turn = Quaternion.CreateFromAxisAngle(new Vector3(0f, 0f, 1f), degrees * (float)Math.PI / 180f);
            float half = 3f;
            Vector3 centre = new Vector3(FaceX + half * (float)Math.Cos(degrees * Math.PI / 180.0), 128f + half * (float)Math.Sin(degrees * Math.PI / 180.0), Ground + top / 2f);
            AddBox(centre, new Vector3(2f * half, 2f * half, top), JoltScene.AddPrimShapeFlags.FromSceneStartup, null, turn);
            JoltCharacter avatar = ClimbAvatar(body);
            JoltCharacter twin = Twin(body);

            AssertTheKeyWasTheJump(avatar, twin, body);
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Refused), Is.EqualTo(0), "no face: nothing to refuse");
        }

        /// <summary>A 300 kg physical crate of 0.9 L: climbed (the crate may shift, the avatar ends on it).</summary>
        [Category("Climb")]
        [Test]
        public void AHeavyCrateIsClimbedAndTheAvatarEndsOnIt()
        {
            var body = MiddleBody;
            float top = 0.9f * body.hip;
            JoltPrim crate = AddPhysicalBox(new Vector3(FaceX + 0.5f, 128f, Ground + top / 2f + 0.01f), new Vector3(1f, 1f, top), OfDensity(300f / top));
            JoltCharacter avatar = ClimbAvatar(body);
            Seconds(1f);

            Press(avatar, body);
            ClimbRun run = RunTheClimb(avatar);

            Assert.That(run.Finished, Is.True);
            Seconds(0.5f);
            Vector3 crateAt = crate.Position;
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(1));
            Assert.That(avatar.CollidingGround, Is.True);
            Assert.That(Where(avatar).X, Is.EqualTo(crateAt.X).Within(0.5f), "over the crate");
            Assert.That(FeetOf(avatar), Is.EqualTo(crateAt.Z + top / 2f).Within(0.1f), "on its top");
        }

        /// <summary>
        /// A moving platform carrying a fixed 0.8 L box, the avatar riding the platform: climbed, ending on the box riding it, within 0.1 m of where the same climb on a still platform ends (in the
        /// platform's frame).
        /// </summary>
        private (Vector3 relative, bool climbed) ClimbOnAPlatform(float speed)
        {
            var body = MiddleBody;
            float h = 0.8f * body.hip;
            Material deck = new Material(Material.WOOD.StaticFriction, Material.WOOD.DynamicFriction, 0f, 1000f / (8f * 6f * 0.5f));
            JoltPrim platform = AddPhysicalBox(new Vector3(128f, 60f, Ground + 5f), new Vector3(8f, 6f, 0.5f), deck);
            JoltPrim cargo = AddPhysicalBox(new Vector3(129f, 60f, Ground + 5.25f + h / 2f + 0.01f), new Vector3(2f, 2f, h), deck);
            JoltCharacter avatar = AddAvatar(new Vector3(127.75f, 60f, Ground + 5.25f + StandingCentre + 0.05f), false, body.mass, body.hip);

            Action<float> drive = v => RunSync(scene =>
            {
                scene.World.Bodies.SetGravityFactor(platform.Body, 0f);
                scene.World.Bodies.SetGravityFactor(cargo.Body, 0f);
                scene.World.Bodies.SetLinearAndAngularVelocity(platform.Body, new System.Numerics.Vector3(v, 0f, 0f), System.Numerics.Vector3.Zero);
                scene.World.Bodies.SetLinearAndAngularVelocity(cargo.Body, new System.Numerics.Vector3(v, 0f, 0f), System.Numerics.Vector3.Zero);
            });

            for (int i = 0; i < 100; i++) { drive(0f); Step(1); }
            for (int i = 0; i < 60; i++) { drive(speed * (i + 1) / 60f); Step(1); }
            for (int i = 0; i < 60; i++) { drive(speed); Step(1); }

            Press(avatar, body);
            ClimbRun run = RunTheClimb(avatar, 4f, s => drive(speed));
            for (int i = 0; i < 90; i++) { drive(speed); Step(1); }

            Vector3 platformAt = platform.Position;
            bool onTop = FeetOf(avatar) > platformAt.Z + 0.25f + h * 0.8f && avatar.CollidingGround;
            return (Where(avatar) - platformAt, run.Finished && onTop && m_scene.ClimbCount(ClimbOutcome.Climbed) == 1);
        }

        [Category("Climb")]
        [Test]
        public void AClimbOnAMovingPlatformEndsWhereTheSameClimbOnAStillOneDoes()
        {
            var still = ClimbOnAPlatform(0f);
            Assert.That(still.climbed, Is.True, "the climb on the still platform");

            m_scene.Dispose();
            CreateScene(new Halcyon.Configuration.ConfigSource());

            var moving = ClimbOnAPlatform(1f);
            Assert.That(moving.climbed, Is.True, "the climb on the moving platform");
            Assert.That(moving.relative.X, Is.EqualTo(still.relative.X).Within(0.1f), "in the platform's frame");
            Assert.That(moving.relative.Y, Is.EqualTo(still.relative.Y).Within(0.1f));
            Assert.That(moving.relative.Z, Is.EqualTo(still.relative.Z).Within(0.1f));
        }

        // ---- the refusals are the jump ----

        [Category("Climb")]
        [Test]
        public void ATopAboveTheReachIsTheJump([Values(0, 1, 2)] int bodyIndex)
        {
            var body = ClimbBodies[bodyIndex];
            Ledge(1.25f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            JoltCharacter twin = Twin(body);

            AssertTheKeyWasTheJump(avatar, twin, body);
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Refused), Is.EqualTo(1), "a face was found and refused");
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(0));
        }

        [Category("Climb")]
        [Test]
        public void ATallWallIsTheJump()
        {
            Ledge(3f);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);
            JoltCharacter twin = Twin(MiddleBody);

            AssertTheKeyWasTheJump(avatar, twin, MiddleBody);
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Refused), Is.EqualTo(1));
        }

        [Category("Climb")]
        [Test]
        public void ACurbBelowWhatTheAvatarWalksUpIsTheJump()
        {
            Ledge(0.25f * MiddleBody.hip);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);
            JoltCharacter twin = Twin(MiddleBody);

            AssertTheKeyWasTheJump(avatar, twin, MiddleBody);
        }

        [Category("Climb")]
        [Test]
        public void ARailIsTheJump()
        {
            float top = 0.8f * MiddleBody.hip;
            AddBox(new Vector3(FaceX + 0.025f, 128f, Ground + top / 2f), new Vector3(0.05f, 2f, top), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);
            JoltCharacter twin = Twin(MiddleBody);

            AssertTheKeyWasTheJump(avatar, twin, MiddleBody);
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Refused), Is.EqualTo(1));
        }

        [Category("Climb")]
        [Test]
        public void APhantomBoxIsTheJumpAndTheAvatarPassesThrough()
        {
            float top = 0.8f * MiddleBody.hip;
            AddBox(new Vector3(FaceX + 1f, 128f, Ground + top / 2f), new Vector3(2f, 2f, top), JoltScene.AddPrimShapeFlags.FromSceneStartup | JoltScene.AddPrimShapeFlags.Phantom);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);
            JoltCharacter twin = Twin(MiddleBody);

            AssertTheKeyWasTheJump(avatar, twin, MiddleBody);
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Refused), Is.EqualTo(0), "a phantom is no ledge, so nothing was refused");
        }

        [Category("Climb")]
        [Test]
        public void AnotherAvatarOnTheTopIsTheJump()
        {
            float top = 0.9f * MiddleBody.hip;
            Ledge(top);
            JoltCharacter other = AddAvatar(new Vector3(FaceX + 0.55f, 128f, Ground + top + StandingCentre + 0.3f), false, 70f, 1.006f);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);
            JoltCharacter twin = Twin(MiddleBody);
            Seconds(1.5f);

            AssertTheKeyWasTheJump(avatar, twin, MiddleBody);
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Refused), Is.EqualTo(1));
        }

        [Category("Climb")]
        [Test]
        public void ALightPhysicalBoxIsTheJump()
        {
            float top = 0.8f * MiddleBody.hip;
            AddPhysicalBox(new Vector3(FaceX + 0.5f, 128f, Ground + top / 2f + 0.01f), new Vector3(1f, 1f, top), OfDensity(10f / top));
            JoltCharacter avatar = ClimbAvatar(MiddleBody);
            JoltCharacter twin = Twin(MiddleBody);
            Seconds(1f);

            AssertTheKeyWasTheJump(avatar, twin, MiddleBody);
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Refused), Is.EqualTo(1));
        }

        /// <summary>A 0.01 m wall standing on the top at the destination: refused before anything moves, and the avatar never gets beyond it.</summary>
        [Category("Climb")]
        [Test]
        public void AThinWallOnTheTopIsMetBySweepsAndTheKeyIsTheJump()
        {
            var body = MiddleBody;
            float top = 0.9f * body.hip;
            Ledge(top);
            AddBox(new Vector3(100.6f, 128f, Ground + top + 1f), new Vector3(0.01f, 2f, 2f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = ClimbAvatar(body);
            JoltCharacter twin = Twin(body);
            List<Vector3> path = new List<Vector3>();

            float z0 = Where(avatar).Z;
            Press(avatar, body);
            twin.Jump(JumpSpeedOf(body));
            for (int i = 0; i < 70; i++)
            {
                Step(1);
                path.Add(Where(avatar));
            }

            Assert.That(m_scene.ClimbCount(ClimbOutcome.Refused), Is.EqualTo(1));
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(0));
            Assert.That(path.Max(p => p.X) + 0.2f, Is.LessThan(100.6f), "never beyond the wall");
            Assert.That(path.Max(p => p.Z) - z0, Is.EqualTo(0.5f * body.hip).Within(0.05f), "a jump");
        }

        // ---- the character's conditions: every one that fails makes the key a jump ----

        [Category("Climb")]
        [Test]
        public void AKeyInTheAirIsNoClimb()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);

            avatar.Jump(JumpSpeedOf(body));
            Seconds(0.15f);
            Press(avatar, body);
            Seconds(1.0f);

            Assert.That(avatar.IsClimbing, Is.False);
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(0));
            Assert.That(m_scene.ClimbProbesTotal, Is.EqualTo(0), "not even probed");
        }

        [Category("Climb")]
        [Test]
        public void AFlyingAvatarDoesNotClimb()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            avatar.Flying = true;
            Seconds(0.3f);

            Press(avatar, body);
            Seconds(1.0f);

            Assert.That(avatar.IsClimbing, Is.False);
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(0));
            Assert.That(m_scene.ClimbProbesTotal, Is.EqualTo(0));
        }

        [Category("Climb")]
        [Test]
        public void AGroundSitterDoesNotClimb()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            avatar.GroundSitHeld = true;
            Seconds(0.3f);

            Press(avatar, body);
            Seconds(1.0f);

            Assert.That(avatar.IsClimbing, Is.False);
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(0));
            Assert.That(m_scene.ClimbProbesTotal, Is.EqualTo(0));
        }

        [Category("Climb")]
        [Test]
        public void AConstantForceOnTheAvatarMeansNoClimb()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            JoltCharacter twin = Twin(body);
            avatar.AddForce(new Vector3(0f, 7f, 0f), ForceType.ConstantGlobalLinearForce);
            Seconds(0.3f);

            AssertTheKeyWasTheJump(avatar, twin, body);
            Assert.That(m_scene.ClimbProbesTotal, Is.EqualTo(0));
        }

        /// <summary>A push that goes on (a tiny impulse every move: its own velocity stays under 0.1 m/s, so it is the push memory that refuses).</summary>
        [Category("Climb")]
        [Test]
        public void APushGoingOnMeansNoClimb()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            JoltCharacter twin = Twin(body);

            for (int i = 0; i < 8; i++)
            {
                avatar.AddForce(new Vector3(0f, 0.3f, 0f), ForceType.GlobalLinearImpulse);
                Step(2);
            }

            Assert.That(avatar.CarriedVelocity.Length(), Is.LessThan(0.1f), "the velocity alone would not refuse it");
            AssertTheKeyWasTheJump(avatar, twin, body, () =>
            {
                avatar.AddForce(new Vector3(0f, 0.3f, 0f), ForceType.GlobalLinearImpulse);
                Press(avatar, body);
            });
            Assert.That(m_scene.ClimbProbesTotal, Is.EqualTo(0));
        }

        /// <summary>An avatar still moving on a shove (own velocity over 0.1 m/s).</summary>
        [Category("Climb")]
        [Test]
        public void AnAvatarMovingOnItsOwnVelocityDoesNotClimb()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            JoltCharacter twin = Twin(body);

            avatar.AddForce(new Vector3(0f, body.mass * 0.6f, 0f), ForceType.GlobalLinearImpulse);
            Step(2);
            Assert.That(avatar.CarriedVelocity.Length(), Is.GreaterThan(0.1f), "the shove is still on it");

            AssertTheKeyWasTheJump(avatar, twin, body);
            Assert.That(m_scene.ClimbProbesTotal, Is.EqualTo(0));
        }

        /// <summary>Always-run with the forward key: a running jump is a jump.</summary>
        [Category("Climb")]
        [Test]
        public void ARunningJumpIsAJump()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            JoltCharacter twin = Twin(body);
            avatar.SetAlwaysRun = true;
            avatar.Velocity = new Vector3(ClimbWalkOf(body), 0f, 0f);
            Seconds(1.0f);

            AssertTheKeyWasTheJump(avatar, twin, body);
            Assert.That(m_scene.ClimbProbesTotal, Is.EqualTo(0));
        }

        /// <summary>A bot's jump (the presence says so through allowClimb) is the jump.</summary>
        [Category("Climb")]
        [Test]
        public void ABotsJumpIsAJump()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            JoltCharacter twin = Twin(body);

            AssertTheKeyWasTheJump(avatar, twin, body, () => Press(avatar, body, false));
            Assert.That(m_scene.ClimbProbesTotal, Is.EqualTo(0));
        }

        // ---- the cooldown ----

        /// <summary>
        /// A second climb within 1.0 s of the end of the first is the jump; again after 1.0 s it is climbed. The ledges are a stair: the second one is 0.05 m from where the first leaves the avatar.
        /// </summary>
        [Category("Climb")]
        [Test]
        public void ASecondClimbWithinASecondOfTheFirstIsAJumpAndAfterwardsItIsClimbed()
        {
            var body = MiddleBody;
            float first = 0.6f * body.hip, second = first + 0.8f * body.hip;
            AddBox(new Vector3(FaceX + 1.0f, 128f, Ground + first / 2f), new Vector3(2f, 2f, first), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            AddBox(new Vector3(100.25f + 0.515f + 1.0f, 128f, Ground + second / 2f), new Vector3(2f, 2f, second), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = ClimbAvatar(body);
            JoltCharacter twin = Twin(body);

            Press(avatar, body);
            ClimbRun run = RunTheClimb(avatar);
            Assert.That(run.Finished, Is.True, "the first climb");
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(1));
            Seconds(0.4f);

            float z = Where(avatar).Z;
            Press(avatar, body);
            float peak = 0f;
            for (int i = 0; i < 40; i++) { Step(1); peak = Math.Max(peak, Where(avatar).Z - z); }
            Assert.That(avatar.IsClimbing, Is.False, "within the cooldown");
            Assert.That(peak, Is.EqualTo(0.5f * body.hip).Within(0.05f), "a jump");
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(1));
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Refused), Is.EqualTo(1), "refused by the cooldown");

            Seconds(1.2f);
            Press(avatar, body);
            ClimbRun again = RunTheClimb(avatar);
            Assert.That(again.Finished, Is.True, "after the cooldown");
            Assert.That(FeetOf(avatar), Is.EqualTo(Ground + second).Within(0.04f));
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(2));
        }

        // ---- the aborts: the avatar lets go and falls, and is never inside or beyond what blocked it ----

        private ClimbRun StartAndRise(JoltCharacter avatar, (float mass, float hip) body, float seconds)
        {
            Press(avatar, body);
            ClimbRun run = new ClimbRun();
            int frames = (int)Math.Ceiling(seconds / JoltScene.TIMESTEP_IN_SECONDS);
            for (int i = 0; i < frames; i++)
            {
                Step(1);
                run.Path.Add(Where(avatar));
            }

            Assert.That(avatar.IsClimbing, Is.True, "the climb is under way");
            return run;
        }

        private void AssertLetGo(JoltCharacter avatar, long aborted = 1)
        {
            Assert.That(avatar.IsClimbing, Is.False, "the climb is over");
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Aborted), Is.EqualTo(aborted));
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(0));
            Assert.That(avatar.TakeClimbArrival(), Is.False, "an abandoned climb sets no arrival");
        }

        /// <summary>A slab placed over the avatar after the climb starts: aborted, the avatar falls and lands on the ground, never above or inside the slab at any step.</summary>
        [Category("Climb")]
        [Test]
        public void ASlabPlacedOverTheAvatarAbortsTheClimb()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            ClimbRun run = StartAndRise(avatar, body, 0.2f);

            float bottom = Where(avatar).Z + AvatarHeight / 2f + 0.15f;
            AddBox(new Vector3(100.0f, 128f, bottom + 0.1f), new Vector3(1f, 1f, 0.2f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            List<Vector3> path = new List<Vector3>();
            for (int i = 0; i < 150; i++)
            {
                Step(1);
                path.Add(Where(avatar));
            }

            AssertLetGo(avatar);
            Assert.That(path.Max(p => p.Z + AvatarHeight / 2f), Is.LessThanOrEqualTo(bottom + 0.02f), "never inside or above the slab");
            Assert.That(Where(avatar).Z, Is.EqualTo(Ground + StandingCentre).Within(0.05f), "it landed on the ground it started from");
            Assert.That(avatar.CollidingGround, Is.True);
        }

        /// <summary>A 0.01 m wall placed on the top between the avatar and the destination during the rise: aborted at the wall, never beyond it.</summary>
        [Category("Climb")]
        [Test]
        public void AThinWallPlacedDuringTheRiseAbortsTheClimbAtTheWall()
        {
            var body = MiddleBody;
            float top = 0.9f * body.hip;
            Ledge(top);
            JoltCharacter avatar = ClimbAvatar(body);
            StartAndRise(avatar, body, 0.2f);

            float wallX = 100.55f;
            AddBox(new Vector3(wallX, 128f, Ground + top + 1.5f), new Vector3(0.01f, 2f, 3f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            List<Vector3> path = new List<Vector3>();
            for (int i = 0; i < 150; i++)
            {
                Step(1);
                path.Add(Where(avatar));
            }

            AssertLetGo(avatar);
            Assert.That(path.Max(p => p.X) + 0.2f, Is.LessThanOrEqualTo(wallX), "never beyond the wall");
        }

        /// <summary>A 100 kg box at 2 m/s hitting the climber: aborted; the hit's exchange acts on it.</summary>
        [Category("Climb")]
        [Test]
        public void AHitOnTheClimberAbortsTheClimbAndActsOnIt()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            JoltPrim box = AddPhysicalBox(new Vector3(98.9f, 128f, Ground + 0.8f), new Vector3(0.8f, 0.8f, 1.6f), Frictionless(100f / 1.024f));
            Seconds(0.2f);
            StartAndRise(avatar, body, 0.2f);

            RunSync(scene => scene.World.Bodies.SetLinearAndAngularVelocity(box.Body, new System.Numerics.Vector3(2f, 0f, 0f), System.Numerics.Vector3.Zero));
            float peak = 0f;
            for (int i = 0; i < 100; i++)
            {
                Step(1);
                peak = Math.Max(peak, avatar.CarriedVelocity.X);
            }

            AssertLetGo(avatar);
            Assert.That(peak, Is.GreaterThan(0.3f), "the hit's exchange acted on the avatar");
        }

        [Category("Climb")]
        [Test]
        public void AnImpulseAbortsTheClimb()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            StartAndRise(avatar, body, 0.2f);

            avatar.AddForce(new Vector3(0f, body.mass * 1.5f, 0f), ForceType.GlobalLinearImpulse);
            float peak = 0f;
            for (int i = 0; i < 40; i++)
            {
                Step(1);
                peak = Math.Max(peak, Math.Abs(avatar.CarriedVelocity.Y));
            }

            AssertLetGo(avatar);
            Assert.That(peak, Is.GreaterThan(0.5f), "and the impulse acts on it from then on");
        }

        [Category("Climb")]
        [Test]
        public void AConstantForceAbortsTheClimb()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            StartAndRise(avatar, body, 0.2f);

            avatar.AddForce(new Vector3(0f, 7f, 0f), ForceType.ConstantGlobalLinearForce);
            Seconds(1.5f);

            AssertLetGo(avatar);
        }

        /// <summary>Flight turned on mid-climb: it flies from where it is, no fall.</summary>
        [Category("Climb")]
        [Test]
        public void FlightTurnedOnMidClimbEndsItAndTheAvatarFliesFromWhereItIs()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            StartAndRise(avatar, body, 0.3f);

            avatar.Flying = true;
            Step(4);
            float z = Where(avatar).Z;
            Seconds(1.0f);

            AssertLetGo(avatar);
            Assert.That(Where(avatar).Z, Is.EqualTo(z).Within(0.15f), "it did not fall");
            Assert.That(Where(avatar).Z, Is.GreaterThan(Ground + StandingCentre + 0.2f));
        }

        [Category("Climb")]
        [Test]
        public void AGroundSitMidClimbEndsIt()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            StartAndRise(avatar, body, 0.3f);

            avatar.GroundSitHeld = true;
            Seconds(1.0f);

            AssertLetGo(avatar);
        }

        /// <summary>A teleport mid-climb ends it with no carried velocity.</summary>
        [Category("Climb")]
        [Test]
        public void ATeleportMidClimbEndsItWithNoCarriedVelocity()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            StartAndRise(avatar, body, 0.3f);

            avatar.Position = new Vector3(150f, 150f, Ground + StandingCentre + 0.5f);
            Seconds(1.5f);

            AssertLetGo(avatar);
            Assert.That(Where(avatar).X, Is.EqualTo(150f).Within(0.05f));
            Assert.That(avatar.CarriedVelocity.Length(), Is.LessThan(0.05f));
            Assert.That(avatar.CollidingGround, Is.True);
        }

        /// <summary>A position set within a few metres is no teleport but still ends the climb.</summary>
        [Category("Climb")]
        [Test]
        public void APositionSetMidClimbEndsIt()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            StartAndRise(avatar, body, 0.3f);

            avatar.Position = new Vector3(98f, 128f, Ground + StandingCentre + 0.3f);
            Seconds(1.5f);

            AssertLetGo(avatar);
            Assert.That(Where(avatar).X, Is.EqualTo(98f).Within(0.05f));
        }

        /// <summary>A size change (the controller is made again) mid-climb ends it.</summary>
        [Category("Climb")]
        [Test]
        public void ASizeChangeMidClimbEndsIt()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            StartAndRise(avatar, body, 0.3f);

            avatar.Size = new Vector3(0.4f, 0.4f, 1.7f);
            Seconds(1.5f);

            AssertLetGo(avatar);
            Assert.That(avatar.CollidingGround, Is.True);
        }

        /// <summary>Suspend mid-climb (what a crossing does), then Resume: the climb is gone; the avatar falls as an ordinary one.</summary>
        [Category("Climb")]
        [Test]
        public void SuspendMidClimbEndsItAndTheAvatarFallsAfterResume()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            StartAndRise(avatar, body, 0.3f);

            avatar.Suspend();
            Step(2);
            Assert.That(avatar.IsClimbing, Is.False, "the climb is gone at the suspend, before anything is sent");
            float z = Where(avatar).Z;
            Seconds(0.5f);
            Assert.That(Where(avatar).Z, Is.EqualTo(z).Within(0.001f), "suspended: nothing moves");

            avatar.Resume(false, null);
            Seconds(2f);

            AssertLetGo(avatar);
            Assert.That(avatar.CollidingGround, Is.True, "it fell onto what was under it");
            Assert.That(Where(avatar).Z, Is.EqualTo(Ground + StandingCentre).Within(0.05f));
        }

        /// <summary>A climb that runs past 1.5 T is let go: the clock jumps ahead mid-climb.</summary>
        [Category("Climb")]
        [Test]
        public void AClimbThatRunsLongIsLetGo()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            StartAndRise(avatar, body, 0.3f);

            Interlocked.Add(ref m_clock, 4000);
            Seconds(1.5f);

            AssertLetGo(avatar);
        }

        // ---- the abuse rows ----

        /// <summary>
        /// A staircase of five steps of 0.9 L, each 0.515 m deep so that the avatar ends 0.05 m from the next face, climbed with a key edge every frame: all five climbed, and no two climbs start closer
        /// than T + 1.0 s.
        /// </summary>
        [Category("Climb")]
        [Test]
        public void AStaircaseOfThinStepsRisesAtMostAtTheCooldownRate()
        {
            var body = MiddleBody;
            float riser = 0.9f * body.hip;
            for (int k = 1; k <= 5; k++)
            {
                float depth = 0.515f * (6 - k);
                float face = FaceX + 0.515f * (k - 1);
                AddBox(new Vector3(face + depth / 2f, 128f, Ground + k * riser / 2f), new Vector3(depth, 2f, k * riser), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            }

            JoltCharacter avatar = ClimbAvatar(body);
            List<float> starts = new List<float>(), arrivals = new List<float>();
            bool was = false;
            long t0 = Interlocked.Read(ref m_clock);
            for (int i = 0; i < 1400 && m_scene.ClimbCount(ClimbOutcome.Climbed) < 5; i++)
            {
                Press(avatar, body);
                Step(1);
                float now = (Interlocked.Read(ref m_clock) - t0) * 0.001f;
                if (avatar.IsClimbing && !was) starts.Add(now);
                if (!avatar.IsClimbing && was) arrivals.Add(now);
                was = avatar.IsClimbing;
            }

            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(5), "all five climbed");
            Assert.That(FeetOf(avatar), Is.EqualTo(Ground + 5 * riser).Within(0.05f));
            Assert.That(starts.Count, Is.EqualTo(5));
            for (int k = 1; k < 5; k++)
                Assert.That(starts[k] - arrivals[k - 1], Is.GreaterThanOrEqualTo(1.0f - 0.04f), "the cooldown between climb " + k + " and " + (k + 1));
        }

        /// <summary>
        /// 100 key edges in 10 s at a ledge too high to climb, with the fake clock: at most one probe in 0.25 s, every probe a refusal, and the totals equal the outcomes.
        /// </summary>
        [Category("Climb")]
        [Test]
        public void KeySpamAtARefusedLedgeProbesAtMostOnceInAQuarterSecond()
        {
            var body = MiddleBody;
            Ledge(1.25f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);

            for (int i = 0; i < 100; i++)
            {
                Press(avatar, body);
                Seconds(0.1f);
            }

            long probes = m_scene.ClimbProbesTotal;
            Assert.That(probes, Is.LessThanOrEqualTo(41), "10 s at one probe in 0.25 s");
            Assert.That(probes, Is.GreaterThanOrEqualTo(5), "it did probe");
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Refused), Is.EqualTo(probes), "every probe was a refusal and every refusal a probe");
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(0));
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Aborted), Is.EqualTo(0));
        }

        /// <summary>Collects the physics layer's log at warning level.</summary>
        private sealed class WarningCapture : IDisposable
        {
            private readonly Hierarchy _repository;
            private readonly MemoryAppender _appender = new MemoryAppender();
            private readonly Level _previousLevel;

            public WarningCapture(Level level = null)
            {
                _repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(JoltScene).Assembly);
                _previousLevel = _repository.Root.Level;
                _appender.Threshold = level ?? Level.Warn;
                _appender.ActivateOptions();
                _repository.Root.AddAppender(_appender);
                _repository.Root.Level = Level.All;
                _repository.Configured = true;
            }

            public IList<string> Warnings
            {
                get { return _appender.GetEvents().Select(e => e.RenderedMessage).ToList(); }
            }

            public void Dispose()
            {
                _repository.Root.RemoveAppender(_appender);
                _repository.Root.Level = _previousLevel;
            }
        }

        /// <summary>
        /// 60 s of key edges every 0.1 s at a ledge the avatar is put back in front of after each climb: climbs no closer than T + 1.0 s, the metric's totals equal to the outcomes, and one WARN line when
        /// more than 20 climbs fall in 60 s (and the DEBUG line per climb names no one).
        /// </summary>
        [Category("Climb")]
        [Test]
        public void AMinuteOfKeySpamClimbsAtTheCooldownRateAndWarnsOnce()
        {
            var body = MiddleBody;
            float top = 0.9f * body.hip;
            Ledge(top);
            JoltCharacter avatar = ClimbAvatar(body);
            Vector3 home = Where(avatar);
            List<float> starts = new List<float>(), arrivals = new List<float>();
            bool was = false;
            long t0 = Interlocked.Read(ref m_clock);

            using (WarningCapture log = new WarningCapture())
            {
                for (int i = 0; i < 600; i++)
                {
                    Press(avatar, body);
                    Step(7);
                    float now = (Interlocked.Read(ref m_clock) - t0) * 0.001f;
                    bool climbing = avatar.IsClimbing;
                    if (climbing && !was) starts.Add(now);
                    if (!climbing && was)
                    {
                        arrivals.Add(now);
                        avatar.Position = home;
                    }

                    was = climbing;
                }

                string[] lines = log.Warnings.Where(w => w.Contains("[CLIMB]")).ToArray();
                Assert.That(lines.Length, Is.EqualTo(1), string.Join(" | ", lines));
                Assert.That(lines[0], Does.Contain("climbs in 60"));
            }

            Assert.That(starts.Count, Is.GreaterThan(20), "enough climbs to warn");
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(arrivals.Count), "the totals are the outcomes");
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Aborted), Is.EqualTo(0));
            for (int k = 1; k < arrivals.Count; k++)
                Assert.That(starts[k] - arrivals[k - 1], Is.GreaterThanOrEqualTo(1.0f - 0.25f), "the cooldown before climb " + (k + 1));
        }

        /// <summary>20 avatars press the key in the same step: at most 8 probes in that step, the rest in their next moves; every one climbs.</summary>
        [Category("Climb")]
        [Test]
        public void TwentyAvatarsInOneStepRespectTheProbeBudget()
        {
            var body = MiddleBody;
            float top = 0.9f * body.hip;
            Ledge(top, 2f, FaceX, 128f, 60f);
            List<JoltCharacter> avatars = new List<JoltCharacter>();
            for (int i = 0; i < 20; i++) avatars.Add(AddAvatar(new Vector3(100f, 100f + 1.5f * i, Ground + StandingCentre + 0.3f), false, body.mass, body.hip));
            Seconds(1.5f);

            foreach (JoltCharacter a in avatars) Press(a, body);
            Step(1);
            Step(1);
            Assert.That(m_scene.MostClimbProbesInAStep, Is.LessThanOrEqualTo(8), "the budget of a step");
            Seconds(4f);

            Assert.That(m_scene.MostClimbProbesInAStep, Is.LessThanOrEqualTo(8));
            Assert.That(m_scene.ClimbProbesTotal, Is.EqualTo(20), "every avatar was probed in the end");
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(20), "and climbed");
            foreach (JoltCharacter a in avatars) Assert.That(FeetOf(a), Is.EqualTo(Ground + top).Within(0.05f));
        }

        // ---- the metric ----

        private long ClimbsReportedBy(string outcome)
        {
            long value = -1;
            using (MeterListener listener = new MeterListener())
            {
                listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Name == "halcyon.physics.avatar.climbs") l.EnableMeasurementEvents(instrument);
                };
                listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, state) =>
                {
                    string region = null, label = null;
                    foreach (KeyValuePair<string, object> tag in tags)
                    {
                        if (tag.Key == "halcyon.region.id") region = tag.Value as string;
                        if (tag.Key == "outcome") label = tag.Value as string;
                    }

                    if (region == m_scene.RegionID.ToString() && label == outcome) value = measurement;
                });
                listener.Start();
                listener.RecordObservableInstruments();
            }

            return value;
        }

        [Category("Climb")]
        [Test]
        public void TheClimbsCounterReportsTheThreeOutcomes()
        {
            var body = MiddleBody;
            float top = 0.9f * body.hip;
            Ledge(top);
            Ledge(1.25f * body.hip, 2f, FaceX, 140f);
            JoltCharacter avatar = ClimbAvatar(body);
            JoltCharacter refused = ClimbAvatar(body, 100f, 140f);
            JoltCharacter aborted = ClimbAvatar(body, 100f, 114f);
            Ledge(top, 2f, FaceX, 114f);

            Assert.That(ClimbsReportedBy("climbed"), Is.EqualTo(0));
            Assert.That(ClimbsReportedBy("aborted"), Is.EqualTo(0));
            Assert.That(ClimbsReportedBy("refused"), Is.EqualTo(0));

            Press(refused, body);
            Press(aborted, body);
            Step(14);
            aborted.AddForce(new Vector3(0f, body.mass * 1.5f, 0f), ForceType.GlobalLinearImpulse);
            Seconds(0.5f);
            Press(avatar, body);
            RunTheClimb(avatar);
            Seconds(1f);

            Assert.That(ClimbsReportedBy("climbed"), Is.EqualTo(1));
            Assert.That(ClimbsReportedBy("aborted"), Is.EqualTo(1));
            Assert.That(ClimbsReportedBy("refused"), Is.EqualTo(1));
        }

        /// <summary>
        /// The cost of the motion, printed: the extra time a step takes while a climber is climbing, and 1000 probe-and-start resolutions. A loose bound only (ADR physics/0009 budgets 0.2 ms a probe).
        /// </summary>
        [Category("Climb")]
        [Explicit("a measurement: prints the cost of a climb's moves and of the key's resolution")]
        [Test]
        public void TheCostOfAClimb()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            for (int i = 0; i < 400; i++) AddBox(new Vector3(130f + (i % 20) * 3f, 140f + (i / 20) * 3f, Ground + 0.5f), new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = ClimbAvatar(body);

            double quiet = 0;
            for (int i = 0; i < 200; i++)
            {
                long a = Stopwatch.GetTimestamp();
                Step(1);
                quiet += Stopwatch.GetElapsedTime(a).TotalMilliseconds;
            }

            double resolved = 0;
            ClimbProbe probe = default(ClimbProbe);
            long b = Stopwatch.GetTimestamp();
            RunSync(scene => { for (int i = 0; i < 1000; i++) probe = avatar.ProbeClimb(East); });
            resolved = Stopwatch.GetElapsedTime(b).TotalMilliseconds;

            Press(avatar, body);
            double climbing = 0;
            int frames = 0;
            while (frames < 400)
            {
                long a = Stopwatch.GetTimestamp();
                Step(1);
                double ms = Stopwatch.GetElapsedTime(a).TotalMilliseconds;
                frames++;
                if (!avatar.IsClimbing && frames > 3) break;
                climbing += ms;
            }

            TestContext.Out.WriteLine("COST a quiet step " + (quiet / 200).ToString("F3") + " ms; a step while climbing " + (climbing / frames).ToString("F3") + " ms over " + frames + " steps; a probe " + (resolved / 1000).ToString("F3") + " ms");
            Assert.That(resolved / 1000, Is.LessThan(2.0), "a probe is far under a frame");
        }
    }
}
