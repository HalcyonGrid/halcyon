using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>Brief 79c stage 3: the load cadence of the air forces (ADR physics/0007 item 6): 1, 2, 4 or 8 steps, doubled when the physics frame overruns its budget, halved when there is room.</summary>
    [TestFixture]
    public class AirCadenceTests
    {
        private static void Window(AirCadence cadence, double milliseconds)
        {
            for (int i = 0; i < AirCadence.WindowFrames; i++) cadence.Observe(milliseconds);
        }

        [Test]
        public void ItStartsAtEveryStep()
        {
            Assert.That(new AirCadence().Interval, Is.EqualTo(1));
        }

        [Test]
        public void AFrameThatOverrunsItsBudgetDoublesTheIntervalUpToEight()
        {
            AirCadence cadence = new AirCadence();
            int[] seen = new int[5];
            for (int i = 0; i < 5; i++)
            {
                Window(cadence, 20.0);
                seen[i] = cadence.Interval;
            }

            Assert.That(seen, Is.EqualTo(new[] { 2, 4, 8, 8, 8 }));
        }

        [Test]
        public void RoomHalvesItDownToEveryStep()
        {
            AirCadence cadence = new AirCadence();
            for (int i = 0; i < 3; i++) Window(cadence, 20.0);
            Assert.That(cadence.Interval, Is.EqualTo(8));

            int[] seen = new int[5];
            for (int i = 0; i < 5; i++)
            {
                Window(cadence, 4.0);
                seen[i] = cadence.Interval;
            }

            Assert.That(seen, Is.EqualTo(new[] { 4, 2, 1, 1, 1 }));
        }

        [Test]
        public void BetweenHalfTheBudgetAndTheBudgetNothingChanges()
        {
            AirCadence cadence = new AirCadence();
            Window(cadence, 20.0);
            Assert.That(cadence.Interval, Is.EqualTo(2));

            foreach (double ms in new[] { 7.6, 10.0, 14.9 })
            {
                Window(cadence, ms);
                Assert.That(cadence.Interval, Is.EqualTo(2), ms + " ms a frame");
            }
        }

        [Test]
        public void OneLongFrameInAWindowOfShortOnesDoesNotChangeIt()
        {
            AirCadence cadence = new AirCadence();
            cadence.Observe(120.0);
            for (int i = 1; i < AirCadence.WindowFrames; i++) cadence.Observe(5.0);
            Assert.That(cadence.Interval, Is.EqualTo(1), "the mean of the window was about 6.7 ms");
        }

        [Test]
        public void APinnedIntervalDoesNotMove()
        {
            AirCadence cadence = new AirCadence();
            cadence.Pin(4);
            Window(cadence, 30.0);
            Window(cadence, 1.0);
            Assert.That(cadence.Interval, Is.EqualTo(4));
        }
    }
}
