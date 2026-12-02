using System;
using System.Collections.Generic;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Click-to-walk, the part with no avatar in it: the decoding of the viewer's <c>autopilot</c> generic message and the rules that end a straight-line walk (arrived, stuck, out of time), with a clock the
    /// test moves by hand. The avatar-side rules (a movement key, a sit, a crossing, a new walk, a foreign sender, the rate limit) are in <see cref="AutoWalkPresenceTests"/>.
    /// </summary>
    [TestFixture]
    public class AutoWalkTests
    {
        // The region of the tests has its south-west corner at global (256000, 256000), the viewer's own numbers.
        private const double RegionX = 256000.0;
        private const double RegionY = 256000.0;

        private static bool Parse(out Vector3 target, out string refusal, params string[] args)
        {
            return AutoWalk.TryParse(args, RegionX, RegionY, out target, out refusal);
        }

        [Test]
        public void TheThreeGlobalCoordinatesBecomeARegionPosition()
        {
            Assert.That(Parse(out Vector3 target, out string refusal, "256100.5", "256050.25", "22.5"), Is.True, refusal);

            Assert.That(target, Is.EqualTo(new Vector3(100.5f, 50.25f, 22.5f)));
        }

        [Test]
        public void TheViewersCFormatWithAnExponentIsRead()
        {
            // C's %g writes a large number to six digits, 1.00026e+06 for 1000260: the reader takes what the viewer sends.
            Assert.That(AutoWalk.TryParse(new[] { "1.00026e+06", "1.00013e+06", "25" }, 1000000.0, 1000000.0, out Vector3 target, out string refusal), Is.True, refusal);

            Assert.That(target.X, Is.EqualTo(260f).Within(0.01f));
            Assert.That(target.Y, Is.EqualTo(130f).Within(0.01f));
        }

        [Test]
        public void ANumberIsReadWithThePointNotTheCulturesComma()
        {
            System.Globalization.CultureInfo before = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");

                Assert.That(Parse(out Vector3 target, out string refusal, "256010.5", "256020.5", "30.5"), Is.True, refusal);
                Assert.That(target, Is.EqualTo(new Vector3(10.5f, 20.5f, 30.5f)));
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = before;
            }
        }

        [Test]
        public void ATargetInTheNeighbouringRegionIsKeptSoTheWalkRunsToTheEdge()
        {
            Assert.That(Parse(out Vector3 target, out string refusal, "256300", "256100", "25"), Is.True, refusal);

            Assert.That(target.X, Is.EqualTo(300f));
        }

        private static IEnumerable<TestCaseData> Nonsense()
        {
            yield return new TestCaseData((object)new[] { "256010" }).SetName("one parameter");
            yield return new TestCaseData((object)new string[0]).SetName("no parameters");
            yield return new TestCaseData((object)new[] { "256010", "256010", "x" }).SetName("a word");
            yield return new TestCaseData((object)new[] { "NaN", "256010", "25" }).SetName("NaN");
            yield return new TestCaseData((object)new[] { "256010", "Infinity", "25" }).SetName("Infinity");
            yield return new TestCaseData((object)new[] { "256010", "256010", "-Infinity" }).SetName("negative infinity");
            yield return new TestCaseData((object)new[] { "1e308", "256010", "25" }).SetName("a huge number");
            yield return new TestCaseData((object)new[] { "", "256010", "25" }).SetName("an empty parameter");
            yield return new TestCaseData((object)new[] { "256010", "250000", "25" }).SetName("a target 6000 m south");
            yield return new TestCaseData((object)new[] { "260000", "256010", "25" }).SetName("a target 4000 m east");
            yield return new TestCaseData((object)new[] { "256010", "256010", "100000" }).SetName("a target 100 km up");
            yield return new TestCaseData((object)new[] { "256010", "256010", "-500" }).SetName("a target far below");
        }

        [TestCaseSource(nameof(Nonsense))]
        public void ANonsenseTargetIsRefusedWithAReason(string[] args)
        {
            Assert.That(AutoWalk.TryParse(args, RegionX, RegionY, out Vector3 target, out string refusal), Is.False);

            Assert.That(refusal, Is.Not.Empty);
            Assert.That(target, Is.EqualTo(Vector3.Zero));
        }

        [Test]
        public void ANullListIsRefused()
        {
            Assert.That(AutoWalk.TryParse(null, RegionX, RegionY, out _, out string refusal), Is.False);
            Assert.That(refusal, Is.Not.Empty);
        }

        [Test]
        public void TheWalkHeadsStraightAtTheTargetOnTheHorizontalPlane()
        {
            AutoWalk walk = new AutoWalk(new Vector3(100f, 100f, 25f), new Vector3(130f, 140f, 80f), 0.0);

            AutoWalkStep step = walk.Step(new Vector3(100f, 100f, 25f), 0.0, false);

            Assert.That(step.Outcome, Is.EqualTo(AutoWalkOutcome.Walking));
            Assert.That(step.Direction.X, Is.EqualTo(0.6f).Within(1e-4f));
            Assert.That(step.Direction.Y, Is.EqualTo(0.8f).Within(1e-4f));
            Assert.That(step.Direction.Z, Is.EqualTo(0f), "a walking avatar does not climb towards the target's height");
        }

        [Test]
        public void AFlyingAvatarHeadsAtTheTargetInThreeDimensions()
        {
            AutoWalk walk = new AutoWalk(new Vector3(100f, 100f, 25f), new Vector3(100f, 100f, 85f), 0.0);

            AutoWalkStep step = walk.Step(new Vector3(100f, 100f, 25f), 0.0, true);

            Assert.That(step.Outcome, Is.EqualTo(AutoWalkOutcome.Walking));
            Assert.That(step.Direction.Z, Is.EqualTo(1f).Within(1e-4f));
        }

        [Test]
        public void ArrivalIsWithinTheToleranceHorizontallyForAWalkWhateverTheHeight()
        {
            AutoWalk walk = new AutoWalk(new Vector3(100f, 100f, 25f), new Vector3(110f, 100f, 60f), 0.0);

            Assert.That(walk.Step(new Vector3(109.0f, 100f, 25f), 0.1, false).Outcome, Is.EqualTo(AutoWalkOutcome.Walking), "1 m short");
            Assert.That(walk.Step(new Vector3(109.4f, 100f, 25f), 0.2, false).Outcome, Is.EqualTo(AutoWalkOutcome.Arrived), "within the tolerance, though 35 m below the target's height");
        }

        [Test]
        public void ArrivalWhileFlyingCountsTheHeightToo()
        {
            AutoWalk walk = new AutoWalk(new Vector3(100f, 100f, 25f), new Vector3(110f, 100f, 60f), 0.0);

            Assert.That(walk.Step(new Vector3(109.9f, 100f, 25f), 0.1, true).Outcome, Is.EqualTo(AutoWalkOutcome.Walking));
        }

        [Test]
        public void AnAvatarThatKeepsClosingInIsNeverStuck()
        {
            AutoWalk walk = new AutoWalk(new Vector3(10f, 100f, 25f), new Vector3(200f, 100f, 25f), 0.0);

            for (int i = 0; i < 40; i++)
            {
                AutoWalkStep step = walk.Step(new Vector3(10f + i * 1.0f, 100f, 25f), i * 0.25, false);   // 4 m/s for ten seconds
                Assert.That(step.Outcome, Is.EqualTo(AutoWalkOutcome.Walking), "tick " + i);
            }
        }

        [Test]
        public void AnAvatarThatStandsStillIsStuckAfterTheLimit()
        {
            AutoWalk walk = new AutoWalk(new Vector3(100f, 100f, 25f), new Vector3(200f, 100f, 25f), 0.0);
            Vector3 stuckAt = new Vector3(120f, 100f, 25f);

            Assert.That(walk.Step(new Vector3(110f, 100f, 25f), 0.0, false).Outcome, Is.EqualTo(AutoWalkOutcome.Walking));
            Assert.That(walk.Step(stuckAt, 1.0, false).Outcome, Is.EqualTo(AutoWalkOutcome.Walking), "the first closing is progress");
            Assert.That(walk.Step(stuckAt, 3.9, false).Outcome, Is.EqualTo(AutoWalkOutcome.Walking), "not yet 3 s without progress");
            Assert.That(walk.Step(stuckAt, 4.0, false).Outcome, Is.EqualTo(AutoWalkOutcome.Stuck));
        }

        [Test]
        public void CreepingForwardLessThanTheMinimumIsStillStuck()
        {
            // Pushing against a wall that gives a little: 5 cm a second does not count as progress.
            AutoWalk walk = new AutoWalk(new Vector3(100f, 100f, 25f), new Vector3(200f, 100f, 25f), 0.0);
            AutoWalkOutcome last = AutoWalkOutcome.Walking;

            for (int i = 0; i <= 60 && last == AutoWalkOutcome.Walking; i++)
                last = walk.Step(new Vector3(120f + i * 0.0125f, 100f, 25f), i * 0.25, false).Outcome;

            Assert.That(last, Is.EqualTo(AutoWalkOutcome.Stuck));
        }

        [Test]
        public void ProgressThenAStopIsStuckOnlyAfterTheLimitFromTheLastProgress()
        {
            AutoWalk walk = new AutoWalk(new Vector3(100f, 100f, 25f), new Vector3(200f, 100f, 25f), 0.0);

            walk.Step(new Vector3(100f, 100f, 25f), 0.0, false);
            walk.Step(new Vector3(104f, 100f, 25f), 1.0, false);
            walk.Step(new Vector3(108f, 100f, 25f), 2.0, false);   // the last progress, at t = 2

            Assert.That(walk.Step(new Vector3(108f, 100f, 25f), 4.9, false).Outcome, Is.EqualTo(AutoWalkOutcome.Walking));
            Assert.That(walk.Step(new Vector3(108f, 100f, 25f), 5.0, false).Outcome, Is.EqualTo(AutoWalkOutcome.Stuck));
        }

        [Test]
        public void TheTimeLimitComesFromTheDistance()
        {
            // 100 m at an assumed 2 m/s is 50 s, doubled to 100 s, plus 10 s.
            AutoWalk walk = new AutoWalk(new Vector3(100f, 100f, 25f), new Vector3(200f, 100f, 25f), 1000.0);
            double t = 1000.0;
            Vector3 at = new Vector3(100f, 100f, 25f);

            // The avatar keeps inching closer (so it is never stuck) but far too slowly.
            AutoWalkOutcome last = AutoWalkOutcome.Walking;
            while (last == AutoWalkOutcome.Walking && t < 1500.0)
            {
                t += 1.0;
                at = new Vector3(at.X + 0.3f, 100f, 25f);
                last = walk.Step(at, t, false).Outcome;
            }

            Assert.That(last, Is.EqualTo(AutoWalkOutcome.TimedOut));
            Assert.That(t, Is.EqualTo(1110.0).Within(1.0));
        }

        [Test]
        public void TheTimeLimitIsCappedAtFiveMinutes()
        {
            AutoWalk walk = new AutoWalk(new Vector3(0f, 0f, 25f), new Vector3(700f, 700f, 25f), 0.0);

            Assert.That(walk.Step(new Vector3(1f, 1f, 25f), 299.0, false).Outcome, Is.Not.EqualTo(AutoWalkOutcome.TimedOut));
            Assert.That(walk.Step(new Vector3(300f, 300f, 25f), 300.0, false).Outcome, Is.EqualTo(AutoWalkOutcome.TimedOut));
        }

        [Test]
        public void StartingToFlyRestartsTheProgressCount()
        {
            AutoWalk walk = new AutoWalk(new Vector3(100f, 100f, 25f), new Vector3(200f, 100f, 25f), 0.0);
            Vector3 at = new Vector3(110f, 100f, 25f);
            walk.Step(at, 0.0, false);
            walk.Step(at, 2.5, false);

            // Two and a half seconds without progress, then the avatar takes off: the count starts afresh.
            Assert.That(walk.Step(at, 3.0, true).Outcome, Is.EqualTo(AutoWalkOutcome.Walking));
            Assert.That(walk.Step(at, 5.9, true).Outcome, Is.EqualTo(AutoWalkOutcome.Walking));
            Assert.That(walk.Step(at, 6.0, true).Outcome, Is.EqualTo(AutoWalkOutcome.Stuck));
        }
    }
}
