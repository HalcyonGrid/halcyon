using System;
using System.Reflection;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 113 session 3, after the independent review: a climb is asked for where the presence tested the land and the region's edge, so the request is bound to that place and to a short time (a
    /// relocation between the key's edge and the character's next move, or a probe budget spent for a quarter of a second, is the plain jump); the heading is the avatar's, never +X; and the abandon rules
    /// the other tests left to a later check (blocked, removed, a flight or a sit in the settle).
    /// </summary>
    public partial class JoltPrimTests
    {
        private static Vector3 Heading(float yawDegrees)
        {
            double y = yawDegrees * Math.PI / 180.0;
            return new Vector3((float)Math.Cos(y), (float)Math.Sin(y), 0f);
        }

        /// <summary>A ledge in front of the avatar at (100, 128) along <paramref name="heading"/>, its face 0.25 m from the axis (the avatar's surface 0.05 m from it), 2 m deep and wide.</summary>
        private JoltPrim LedgeAlong(Vector3 heading, float top, float yawDegrees)
        {
            Vector3 centre = new Vector3(100f, 128f, 0f) + heading * (0.25f + 1f);
            return AddBox(new Vector3(centre.X, centre.Y, Ground + top / 2f), new Vector3(2f, 2f, top), JoltScene.AddPrimShapeFlags.FromSceneStartup, null, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(yawDegrees * Math.PI / 180.0)));
        }

        private void PressAt(JoltCharacter avatar, (float mass, float hip) body, Vector3 heading, Vector3? testedAt)
        {
            avatar.JumpOrClimb(JumpSpeedOf(body), heading, true, testedAt);
        }

        // ---- the request is bound to where the presence tested ----

        [Category("Climb")]
        [Test]
        public void ARequestTestedAtAnotherPlaceIsTheJump()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            JoltCharacter twin = Twin(body);

            AssertTheKeyWasTheJump(avatar, twin, body, () => PressAt(avatar, body, East, Where(avatar) + new Vector3(30f, 0f, 0f)));

            Assert.That(m_scene.ClimbProbesTotal, Is.Zero, "no probe was made for a request that the presence tested somewhere else");
        }

        [Category("Climb")]
        [Test]
        public void ARequestTestedWhereTheAvatarStandsClimbs()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);

            PressAt(avatar, body, East, Where(avatar));
            ClimbRun run = RunTheClimb(avatar);

            Assert.That(run.Finished, Is.True);
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(1));
        }

        [Category("Climb")]
        [Test]
        public void ARequestTestedAFewCentimetresFromWhereTheAvatarStandsStillClimbs()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);

            PressAt(avatar, body, East, Where(avatar) + new Vector3(-0.08f, 0.03f, 0f));   // a walker's move since the key
            ClimbRun run = RunTheClimb(avatar);

            Assert.That(run.Finished, Is.True);
        }

        [Category("Climb")]
        [Test]
        public void ARelocationBetweenTheKeyAndTheMoveIsTheJumpWhereverItLands([Values(true, false)] bool withTheTestedPosition)
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            Ledge(0.9f * body.hip, 2f, 150.25f);   // a ledge at the place it is put, with the same face
            JoltCharacter avatar = ClimbAvatar(body);
            Vector3 from = Where(avatar);

            PressAt(avatar, body, East, withTheTestedPosition ? from : (Vector3?)null);
            avatar.Position = new Vector3(150f, 128f, from.Z);   // before the character's next move
            for (int i = 0; i < 90; i++)
            {
                Step(1);
                Assert.That(avatar.IsClimbing, Is.False, "no climb after a relocation (frame " + i + ")");
            }

            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed) + m_scene.ClimbCount(ClimbOutcome.Aborted), Is.Zero);
            Assert.That(Where(avatar).X, Is.EqualTo(150f).Within(0.1f), "it stayed where it was put and did not go over the ledge there");
        }

        [Category("Climb")]
        [Test]
        public void ARequestThePresenceEchoedItsPositionOverStillClimbs()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            Vector3 from = Where(avatar);

            PressAt(avatar, body, East, from);
            avatar.Position = from + new Vector3(0.01f, 0f, 0f);   // the presence puts the position back where it is each update
            ClimbRun run = RunTheClimb(avatar);

            Assert.That(run.Finished, Is.True);
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(1));
        }

        // ---- a request does not wait for ever ----

        [Category("Climb")]
        [Test]
        public void ARequestThatTheBudgetHasLeftWaitingForAQuarterSecondIsTheJump()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            m_scene.ClimbProbeBudget = 0;   // every step's probes are spent
            float z0 = Where(avatar).Z;

            Press(avatar, body);
            float apex = 0f;
            for (int i = 0; i < 100; i++)
            {
                Step(1);
                Assert.That(avatar.IsClimbing, Is.False, "never a climb");
                apex = Math.Max(apex, Where(avatar).Z - z0);
            }

            Assert.That(apex, Is.EqualTo(0.5f * body.hip).Within(0.5f * body.hip * 0.06f + 0.01f), "the request was given up as the jump after the quarter second");
            Assert.That(Where(avatar).X, Is.EqualTo(100f).Within(0.05f), "and did not go over the ledge");
            Assert.That(m_scene.ClimbProbesTotal, Is.Zero);
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.Zero);
        }

        [Category("Climb")]
        [Test]
        public void ARequestThatWaitedAFewMovesForTheBudgetStillClimbs()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            m_scene.ClimbProbeBudget = 0;

            Press(avatar, body);
            Step(3);
            m_scene.ClimbProbeBudget = JoltScene.CLIMB_PROBES_PER_STEP;
            ClimbRun run = RunTheClimb(avatar);

            Assert.That(run.Finished, Is.True, "three moves are not long enough to give the request up");
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Climbed), Is.EqualTo(1));
        }

        // ---- the heading is the avatar's ----

        [Category("Climb")]
        [Test]
        public void AClimbGoesAlongTheHeadingWhateverItIs([Values(0f, 90f, 180f, 270f, 200f)] float yaw)
        {
            var body = MiddleBody;
            float top = 0.9f * body.hip;
            Vector3 heading = Heading(yaw);
            LedgeAlong(heading, top, yaw);
            JoltCharacter avatar = ClimbAvatar(body);
            Vector3 start = Where(avatar);

            avatar.JumpOrClimb(JumpSpeedOf(body), heading);
            ClimbRun run = RunTheClimb(avatar);

            Assert.That(run.Finished, Is.True, "a climb at yaw " + yaw);
            Vector3 moved = Where(avatar) - start;
            Assert.That(moved.X * heading.X + moved.Y * heading.Y, Is.EqualTo(Over).Within(0.06f), "over the edge along the heading");
            Assert.That(Math.Abs(moved.X * heading.Y - moved.Y * heading.X), Is.LessThan(0.06f), "and straight");
            Assert.That(FeetOf(avatar), Is.EqualTo(Ground + top).Within(0.04f));
        }

        // ---- the abandon rules, each shown to be the reason ----

        /// <summary>Blocked is the only thing that ends this climb soon: the guard of a climb that runs long is a second and a half away.</summary>
        [Category("Climb")]
        [Test]
        public void ASlabOverTheClimberEndsTheClimbBecauseItIsBlockedNotBecauseItRanLong()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            StartAndRise(avatar, body, 0.2f);
            float bottom = Where(avatar).Z + AvatarHeight / 2f + 0.08f;
            AddBox(new Vector3(100.0f, 128f, bottom + 0.1f), new Vector3(1f, 1f, 0.2f), JoltScene.AddPrimShapeFlags.FromSceneStartup);

            int frames = 0;
            while (avatar.IsClimbing && frames < 100) { Step(1); frames++; }

            Assert.That(avatar.IsClimbing, Is.False);
            Assert.That(frames * JoltScene.TIMESTEP_IN_SECONDS, Is.LessThan(0.35f), "let go within a few moves of meeting the slab");
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Aborted), Is.EqualTo(1));
        }

        [Category("Climb")]
        [Test]
        public void RemovingTheClimberMidClimbEndsIt()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            StartAndRise(avatar, body, 0.3f);

            RunSync(scene => avatar.Dispose());

            Assert.That(avatar.IsClimbing, Is.False, "the climb is gone with the avatar");
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Aborted), Is.EqualTo(1), "and counted");
        }

        private static readonly FieldInfo ClimbPhaseField = typeof(JoltCharacter).GetField("_climbPhase", BindingFlags.NonPublic | BindingFlags.Instance);

        private void RunToTheSettle(JoltCharacter avatar, (float mass, float hip) body)
        {
            Press(avatar, body);
            for (int i = 0; i < 120 && (int)ClimbPhaseField.GetValue(avatar) != 3; i++) Step(1);
            Assert.That((int)ClimbPhaseField.GetValue(avatar), Is.EqualTo(3), "the climb reached its settle");
        }

        [Category("Climb")]
        [Test]
        public void FlightTurnedOnInTheSettleEndsTheClimbWithNoArrival()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            RunToTheSettle(avatar, body);

            avatar.Flying = true;
            Step(2);

            Assert.That(avatar.IsClimbing, Is.False);
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Aborted), Is.EqualTo(1));
            Assert.That(avatar.TakeClimbArrival(), Is.False, "flying from the top is no arrival");
        }

        [Category("Climb")]
        [Test]
        public void AGroundSitInTheSettleEndsTheClimbWithNoArrival()
        {
            var body = MiddleBody;
            Ledge(0.9f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            RunToTheSettle(avatar, body);

            avatar.GroundSitHeld = true;
            Step(2);

            Assert.That(avatar.IsClimbing, Is.False);
            Assert.That(m_scene.ClimbCount(ClimbOutcome.Aborted), Is.EqualTo(1));
            Assert.That(avatar.TakeClimbArrival(), Is.False);
        }

        /// <summary>
        /// The probe guard binds when a key edge is asked while the avatar stands: a refused climb is the jump, which takes it off the ground for longer than the guard's quarter second, so the guard is
        /// reached only by an avatar whose jump does not get away: here a ceiling over its head gives it a hop of a few centimetres.
        /// </summary>
        [Category("Climb")]
        [Test]
        public void KeySpamUnderALowCeilingProbesAtMostOnceInAQuarterSecond()
        {
            var body = MiddleBody;
            Ledge(1.25f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);
            AddBox(new Vector3(100f, 128f, Ground + StandingCentre + AvatarHeight / 2f + 0.07f + 0.1f), new Vector3(1f, 1f, 0.2f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            Seconds(0.5f);

            for (int i = 0; i < 60; i++)
            {
                Press(avatar, body);
                Seconds(0.1f);
            }

            long probes = m_scene.ClimbProbesTotal;
            Assert.That(probes, Is.LessThanOrEqualTo(25), "6 s at one probe in 0.25 s");
            Assert.That(probes, Is.GreaterThanOrEqualTo(8), "it did probe, at the guard's rate");
        }
    }
}
