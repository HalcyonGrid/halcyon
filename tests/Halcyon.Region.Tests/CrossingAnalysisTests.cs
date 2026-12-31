using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.IntegrationTests.Viewer;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The arithmetic of the crossing measurement: <see cref="CrossingAnalysis"/> is compiled into the viewer tests, where the numbers come from a real viewer's updates, and
    /// here, where a synthetic track whose answer is known shows that the pop, the dip, the speed change, the gaps and the passes are computed as the documentation says.
    /// </summary>
    [TestFixture]
    public class CrossingAnalysisTests
    {
        private const string A = "Region A", B = "Region B";

        /// <summary>A body at <paramref name="speed"/> m/s eastwards from x = 236, reported every <paramref name="interval"/> s, from A until it passes 256 and from B after; it is exactly where its velocity says.</summary>
        private static List<CrossingSample> Steady(double speed, double interval, double z = 25.0, double handoffDelay = 0.0)
        {
            List<CrossingSample> track = new List<CrossingSample>();
            double borderT = 20.0 / speed;
            for (double t = 0; t < borderT + 3.0; t += interval)
            {
                bool arrived = t >= borderT + handoffDelay;
                bool silent = t >= borderT && t < borderT + handoffDelay;
                if (silent)
                    continue;
                track.Add(new CrossingSample(t, arrived ? B : A, false, 236 + speed * t, 122, z, speed, 0, 0));
            }
            return track;
        }

        [Test]
        public void ASteadyCrossingHasNoPopNoDipNoSpeedChangeAndOnePass()
        {
            CrossingAnalysis a = CrossingAnalysis.Analyse(Steady(6.0, 0.25), true, A, B);

            Assert.That(a.MaxPop, Is.LessThan(1e-6));
            Assert.That(a.Dip, Is.LessThan(1e-6));
            Assert.That(a.SpeedChange, Is.EqualTo(0).Within(1e-9));
            Assert.That(a.SpeedBefore, Is.EqualTo(6.0).Within(1e-9));
            Assert.That(a.BorderPasses, Is.EqualTo(1));
            Assert.That(a.OutOfOrder, Is.EqualTo(0));
            Assert.That(a.Duplicates, Is.EqualTo(0));
            Assert.That(a.BorderTime, Is.EqualTo(20.0 / 6.0).Within(0.26));
            Assert.That(a.BorderToFirstUpdate, Is.EqualTo(0).Within(0.26));
        }

        [Test]
        public void ASilenceAtTheBorderShowsAsTheTimeFromTheBorderToTheFirstUpdateOfTheNewRegionAndThePopWhenItEnds()
        {
            // The new region speaks 0.8 s after the body passed, and its position is 1.5 m behind where the old velocity put it (a stall: the body was held for the handoff).
            List<CrossingSample> track = Steady(10.0, 0.1, handoffDelay: 0.8);
            int first = track.FindIndex(s => s.Region == B);
            track[first] = track[first] with { X = track[first].X - 1.5 };
            track = track.Take(first + 1).ToList();

            CrossingAnalysis a = CrossingAnalysis.Analyse(track, true, A, B);

            Assert.That(a.BorderToFirstUpdate, Is.EqualTo(0.8).Within(0.11));
            Assert.That(a.LastOldToFirstNew, Is.EqualTo(0.9).Within(0.11));
            Assert.That(a.MaxPop, Is.EqualTo(1.5).Within(0.05));
            Assert.That(a.MaxHorizontalPop, Is.EqualTo(1.5).Within(0.05));
            Assert.That(a.MaxVerticalPop, Is.LessThan(0.01));
            Assert.That(a.LongestGapInWindow, Is.EqualTo(0.9).Within(0.11));
        }

        [Test]
        public void ABodyHeldStillAtTheLineWhenTheOldRegionSentItsLastUpdateStillHasTheTimeItPassed()
        {
            // A platform frozen at the border while the neighbour takes it over: its last update from the old region has no speed and is on the line.
            List<CrossingSample> track = new List<CrossingSample>
            {
                new CrossingSample(0.0, A, false, 250.0, 122, 25, 10, 0, 0),
                new CrossingSample(0.6, A, false, 256.0, 122, 25, 0, 0, 0),
                new CrossingSample(1.5, B, false, 256.0, 122, 25, 10, 0, 0),
                new CrossingSample(2.5, B, false, 266.0, 122, 25, 10, 0, 0),
            };

            CrossingAnalysis a = CrossingAnalysis.Analyse(track, true, A, B);

            Assert.That(a.BorderTime, Is.EqualTo(0.6).Within(1e-9));
            Assert.That(a.BorderToFirstUpdate, Is.EqualTo(0.9).Within(1e-9));
        }

        [Test]
        public void ADipAtTheCrossingIsTheHeightHeldAwayFromTheBorderMinusTheLowestInTheWindow()
        {
            List<CrossingSample> track = Steady(6.0, 0.25);
            int first = track.FindIndex(s => s.Region == B);
            track[first] = track[first] with { Z = 24.6 };

            CrossingAnalysis a = CrossingAnalysis.Analyse(track, true, A, B);

            Assert.That(a.Dip, Is.EqualTo(0.4).Within(1e-9));
            Assert.That(a.MaxVerticalPop, Is.EqualTo(0.4).Within(1e-9));
            Assert.That(a.LowestZ, Is.EqualTo(24.6).Within(1e-9));
        }

        [Test]
        public void ASlowDownAcrossTheBorderIsTheSpeedHalfASecondAfterMinusHalfASecondBefore()
        {
            List<CrossingSample> track = Steady(10.0, 0.1);
            track = track.Select(s => s.Region == B ? s with { Vx = 4.0 } : s).ToList();

            CrossingAnalysis a = CrossingAnalysis.Analyse(track, true, A, B);

            Assert.That(a.SpeedBefore, Is.EqualTo(10.0).Within(1e-9));
            Assert.That(a.SpeedAfter, Is.EqualTo(4.0).Within(1e-9));
            Assert.That(a.SpeedChange, Is.EqualTo(-6.0).Within(1e-9));
        }

        [Test]
        public void ASpeedThatSwingsAboutASteadyOneIsNoChangeOfTheMeanWhereverInTheSwingTheBorderFalls()
        {
            double widest = 0;
            for (double phase = 0; phase < 2 * Math.PI; phase += 0.1)
            {
                List<CrossingSample> track = Steady(2.0, 0.05).Select(s => s with { Vx = 2.04 + 0.42 * Math.Sin(2 * Math.PI * s.T / 0.3 + phase) }).ToList();
                CrossingAnalysis a = CrossingAnalysis.Analyse(track, true, A, B);
                widest = Math.Max(widest, Math.Abs(a.SpeedChange));
                Assert.That(a.MeanSpeedChange, Is.EqualTo(0).Within(0.1), "at phase " + phase);
            }
            Assert.That(widest, Is.GreaterThan(0.65), "two moments of the same track differ by most of the swing");
        }

        [Test]
        public void AChangeOfSpeedThatLastsIsTheChangeOfTheMean()
        {
            List<CrossingSample> track = Steady(10.0, 0.1).Select(s => s.Region == B ? s with { Vx = 4.0 } : s).ToList();

            Assert.That(CrossingAnalysis.Analyse(track, true, A, B).MeanSpeedChange, Is.EqualTo(-6.0).Within(1e-9));
        }

        [Test]
        public void AStopOfHalfASecondAfterTheBorderIsHalfTheSpeedInTheMean()
        {
            List<CrossingSample> track = Steady(2.0, 0.1);
            double border = track.First(s => s.Region == B).T;
            track = track.Select(s => s.Region == B && s.T < border + 0.45 ? s with { Vx = 0.0 } : s).ToList();

            CrossingAnalysis a = CrossingAnalysis.Analyse(track, true, A, B);

            Assert.That(a.MeanSpeedChange, Is.EqualTo(-1.0).Within(0.01));
        }

        [Test]
        public void ABurstOfSpeedThatIsOverBeforeHalfASecondIsSeenAsABurstAndNotAsAChange()
        {
            List<CrossingSample> track = Steady(3.0, 0.1);
            Assert.That(CrossingAnalysis.Analyse(track, true, A, B).SpeedBurst, Is.EqualTo(0).Within(1e-9), "a steady crossing has none");

            int first = track.FindIndex(s => s.Region == B);
            track[first] = track[first] with { Vx = 6.0 };
            CrossingAnalysis a = CrossingAnalysis.Analyse(track, true, A, B);

            Assert.That(a.SpeedBurst, Is.EqualTo(3.0).Within(1e-9));
            Assert.That(a.SpeedChange, Is.EqualTo(0).Within(1e-9));
        }

        [Test]
        public void ABounceBackIsTwoPassesAndABackwardsStepAndARepeatedUpdateAreCounted()
        {
            List<CrossingSample> track = Steady(6.0, 0.25);
            int first = track.FindIndex(s => s.Region == B);
            // an update that went back a metre against the velocity, then the same one twice
            track[first + 1] = track[first + 1] with { X = track[first].X - 1.0 };
            track.Insert(first + 2, track[first + 1] with { T = track[first + 1].T + 0.01 });
            // and the body comes back across the line and ends west of it
            double t = track[^1].T;
            track.Add(new CrossingSample(t + 0.5, B, false, 250, 122, 25, -6, 0, 0));
            track.Add(new CrossingSample(t + 1.0, A, false, 247, 122, 25, -6, 0, 0));

            CrossingAnalysis a = CrossingAnalysis.Analyse(track, true, A, B);

            Assert.That(a.BorderPasses, Is.EqualTo(2));
            Assert.That(a.OutOfOrder, Is.GreaterThanOrEqualTo(1));
            Assert.That(a.Duplicates, Is.EqualTo(1));
        }

        [Test]
        public void AWestwardCrossingIsAnalysedInItsOwnDirection()
        {
            List<CrossingSample> track = new List<CrossingSample>();
            for (double t = 0; t < 4; t += 0.25)
                track.Add(new CrossingSample(t, 276 - 8.0 * t > 256 ? B : A, false, 276 - 8.0 * t, 122, 25, -8, 0, 0));

            CrossingAnalysis a = CrossingAnalysis.Analyse(track, false, B, A);

            Assert.That(a.BorderPasses, Is.EqualTo(1));
            Assert.That(a.MaxPop, Is.LessThan(1e-6));
            Assert.That(a.SpeedBefore, Is.EqualTo(8.0).Within(1e-9));
            Assert.That(a.BorderTime, Is.EqualTo(2.5).Within(0.26));
        }

        [Test]
        public void TheSteadyPopIsTheNoiseAwayFromTheBorderAndNothingIsClaimedOfAnEmptyTrack()
        {
            // A body walking at 2 m/s from 76 m west of the border, every half second, and no update from B: all of it is outside the window and more than 20 m from the border. One update is 0.3 m ahead of where the one before put it.
            List<CrossingSample> track = Enumerable.Range(0, 10).Select(i => new CrossingSample(i * 0.5, A, false, 180 + i * 1.0, 122, 25, 2, 0, 0)).ToList();
            track[4] = track[4] with { X = track[4].X + 0.3 };

            CrossingAnalysis a = CrossingAnalysis.Analyse(track, true, A, B);

            Assert.That(a.SteadyMaxPop, Is.EqualTo(0.3).Within(1e-6));
            Assert.That(CrossingAnalysis.Analyse(new List<CrossingSample>(), true, A, B).Updates, Is.EqualTo(0));
        }

        [Test]
        public void TheSpreadIsTheSmallestMiddleAndLargestAndLeavesOutNotANumber()
        {
            (double min, double median, double max) = CrossingAnalysis.Spread(new[] { 3.0, double.NaN, 1.0, 2.0, 10.0 });

            Assert.That((min, median, max), Is.EqualTo((1.0, 2.5, 10.0)));
            Assert.That(CrossingAnalysis.Spread(Enumerable.Empty<double>()).Median, Is.NaN);
        }

        // ---- a standing rider on a deck: where it is on the deck before the border and 2 s after it

        /// <summary>A deck at <paramref name="speed"/> m/s eastwards from x = 236 and the rider on it at <paramref name="offsetX"/>, <paramref name="offsetY"/>, each reported every 0.25 s (the rider's own updates come from the region it is in, as the deck's do). The rider is where the deck's velocity puts it plus its offset, <paramref name="slipAfter"/> metres further behind from <paramref name="slipFrom"/> seconds on.</summary>
        private static (List<CrossingSample> Deck, List<CrossingSample> Rider) OnDeck(double speed, double offsetX, double offsetY, double slipAfter = 0.0, double slipFrom = 99.0, bool riderStopsAtTheLine = false)
        {
            List<CrossingSample> deck = new List<CrossingSample>(), rider = new List<CrossingSample>();
            double borderT = 20.0 / speed;
            for (double t = 0; t < borderT + 4.0; t += 0.25)
            {
                string region = t >= borderT ? B : A;
                deck.Add(new CrossingSample(t, region, false, 236 + speed * t, 122, 25, speed, 0, 0));
                double x = 236 + speed * t + offsetX - (t >= slipFrom ? slipAfter : 0.0);
                if (riderStopsAtTheLine && t >= borderT)
                    x = 256.0 - 0.2;
                rider.Add(new CrossingSample(t, region, false, x, 122 + offsetY, 25.4, riderStopsAtTheLine && t >= borderT ? 0.0 : speed, 0, 0));
            }
            return (deck, rider);
        }

        [Test]
        public void ARiderThatKeepsItsPlaceOnTheDeckIsZeroMetresFromItAndOnTheDeck()
        {
            (List<CrossingSample> deck, List<CrossingSample> rider) = OnDeck(10.0, 0.5, -0.3);

            RiderOnDeck r = RiderOnDeck.Analyse(deck, rider, 2.0);

            Assert.That(r.PlaceError, Is.EqualTo(0.0).Within(0.05));
            Assert.That(r.OffsetBefore.X, Is.EqualTo(0.5).Within(0.05));
            Assert.That(r.OffsetBefore.Y, Is.EqualTo(-0.3).Within(0.05));
            Assert.That(r.Apart, Is.EqualTo(Math.Sqrt(0.5 * 0.5 + 0.3 * 0.3)).Within(0.05));
            Assert.That(r.OnTheDeck(0.5), Is.True);
        }

        [Test]
        public void ARiderThatSettlesBehindItsPlaceIsThatFarFromItAndOnTheDeckOnlyWithinTheLimit()
        {
            (List<CrossingSample> deck, List<CrossingSample> rider) = OnDeck(10.0, 0.0, 0.0, slipAfter: 0.3, slipFrom: 2.0 + 1.0);   // the border is passed at 2.0 s: 2 s after it is 4.0 s, the slip has begun

            RiderOnDeck r = RiderOnDeck.Analyse(deck, rider, 2.0);

            Assert.That(r.PlaceError, Is.EqualTo(0.3).Within(0.05));
            Assert.That(r.OnTheDeck(0.5), Is.True);
            Assert.That(r.OnTheDeck(0.2), Is.False);
        }

        [Test]
        public void ARiderLeftAtTheLineIsFarFromItsPlaceAndNotOnTheDeck()
        {
            (List<CrossingSample> deck, List<CrossingSample> rider) = OnDeck(10.0, 0.0, 0.0, riderStopsAtTheLine: true);

            RiderOnDeck r = RiderOnDeck.Analyse(deck, rider, 2.0);

            Assert.That(r.PlaceError, Is.GreaterThan(10.0));
            Assert.That(r.OnTheDeck(0.5), Is.False);
        }

        [Test]
        public void ARiderWithNoUpdateAfterTheBorderIsNotOnTheDeck()
        {
            (List<CrossingSample> deck, List<CrossingSample> rider) = OnDeck(10.0, 0.0, 0.0);
            rider = rider.Where(s => s.T < 2.0).ToList();

            RiderOnDeck r = RiderOnDeck.Analyse(deck, rider, 2.0);

            Assert.That(r.OnTheDeck(0.5), Is.False, "the rider was never told it was anywhere 2 s after the border");
            Assert.That(r.PlaceError, Is.NaN);
        }

        [Test]
        public void NoRiderAtAllIsNotOnTheDeck()
        {
            (List<CrossingSample> deck, _) = OnDeck(10.0, 0.0, 0.0);

            Assert.That(RiderOnDeck.Analyse(deck, new List<CrossingSample>(), 2.0).OnTheDeck(0.5), Is.False);
            Assert.That(RiderOnDeck.Analyse(deck, new List<CrossingSample>(), double.NaN).OnTheDeck(0.5), Is.False);
        }
    }
}
