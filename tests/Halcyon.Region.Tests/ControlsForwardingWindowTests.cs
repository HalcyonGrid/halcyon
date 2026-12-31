using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The sending side of the forwarded controls (ADR 0045 point 3): what the region left sends to the region entered, how often, and when it stops. The send is a delegate here; the real one is
    /// <c>RegionClient.DoControlsForwardAsync</c> (<c>ControlsEndpointTests</c> drives it against a real listener).
    /// </summary>
    [TestFixture]
    public class ControlsForwardingWindowTests
    {
        private const ulong Self = 1000UL << 40 | 1000UL << 8;

        private readonly List<ControlsForwardMessage> _sent = new List<ControlsForwardMessage>();
        private int _answer = 200;
        private string _word = "OK";
        private RegionMeasurements _measurements;
        private long _clock;

        [SetUp]
        public void SetUp()
        {
            _sent.Clear();
            _answer = 200;
            _word = "OK";
            _clock = Environment.TickCount64;
            _measurements = new RegionMeasurements(UUID.Random(), "test");
        }

        private ControlsForwardingWindow Window(uint initialFlags = 0, bool fakeClock = false)
        {
            ControlsForwardingWindow window = new ControlsForwardingWindow(UUID.Random(), Self, 5, initialFlags, message =>
            {
                lock (_sent)
                    _sent.Add(message);
                return Task.FromResult((_answer, _word));
            }, _measurements, fakeClock ? () => Interlocked.Read(ref _clock) : (Func<long>)null);
            window.Start();
            return window;
        }

        private static ControlsSnapshot Snapshot(uint flags, float x = 0f)
        {
            return new ControlsSnapshot
            {
                ControlFlags = flags, BodyRotation = Quaternion.Identity, HeadRotation = Quaternion.Identity, CameraCenter = new Vector3(x, 0f, 0f),
                CameraAtAxis = Vector3.UnitX, CameraLeftAxis = Vector3.UnitY, CameraUpAxis = Vector3.UnitZ, Far = 64f, ReceivedAt = System.Diagnostics.Stopwatch.GetTimestamp(),
            };
        }

        private int Count()
        {
            lock (_sent) return _sent.Count;
        }

        private static void WaitFor(Func<bool> condition, string what, int milliseconds = 3000)
        {
            DateTime until = DateTime.UtcNow.AddMilliseconds(milliseconds);
            while (!condition())
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(until), "waited for " + what);
                Thread.Sleep(5);
            }
        }

        [Test]
        public void AMessageCarriesTheEpochTheSenderAndAnIncreasingSequenceNumber()
        {
            ControlsForwardingWindow window = Window();

            window.Offer(Snapshot(1));
            WaitFor(() => Count() == 1, "the first message");
            window.Offer(Snapshot(2));
            WaitFor(() => Count() == 2, "the second message");

            Assert.That(_sent[0].Epoch, Is.EqualTo(5u));
            Assert.That(_sent[0].SenderRegion, Is.EqualTo(Self));
            Assert.That(_sent[0].Sequence, Is.EqualTo(1u));
            Assert.That(_sent[1].Sequence, Is.EqualTo(2u));
            Assert.That(_sent[1].ControlFlags, Is.EqualTo(2u));
            window.Stop();
        }

        [Test]
        public async Task UpdatesThatDoNotChangeTheKeysAreCoalescedToOneEveryFiftyMilliseconds()
        {
            ControlsForwardingWindow window = Window(initialFlags: 1);

            // the viewer's updates come every few milliseconds (every 16 where the machine's timer is no finer), all with the same keys, for a quarter of a second
            DateTime until = DateTime.UtcNow.AddMilliseconds(250);
            int offered = 0;
            while (DateTime.UtcNow < until)
            {
                window.Offer(Snapshot(1, offered++));
                await Task.Delay(3);
            }
            await Task.Delay(120);

            // 250 ms at one every 50 ms: five, six with the one the coalescing held back at the end
            Assert.That(Count(), Is.InRange(3, 8), "far fewer than the " + offered + " updates offered");
            Assert.That(_measurements.ControlsTotal(ControlsDirection.Sent, ControlsOutcome.Coalesced), Is.EqualTo(offered - Count()).And.GreaterThan(0), "every update that was not sent was replaced by a later one, and is counted as coalesced");
            Assert.That(_measurements.ControlsTotal(ControlsDirection.Sent, ControlsOutcome.Dropped), Is.EqualTo(0), "and none of them as dropped: the rate was never reached");
            Assert.That(_sent[^1].CameraCenter.X, Is.EqualTo(offered - 1), "and the last thing the viewer said is the last thing sent");
            window.Stop();
        }

        [Test]
        public void AChangeOfTheKeysGoesAtOnceEvenRightAfterAMessage()
        {
            ControlsForwardingWindow window = Window(initialFlags: 1);
            window.Offer(Snapshot(1));
            WaitFor(() => Count() == 1, "the first");

            window.Offer(Snapshot(0));   // the key is released: a stop
            WaitFor(() => Count() == 2, "the stop", 40);   // well inside the 50 ms a steady update would wait

            Assert.That(_sent[1].ControlFlags, Is.EqualTo(0u));
            window.Stop();
        }

        [Test]
        public void AChangeOfTheKeysOfferedWhileACoalescingWaitIsRunningCutsTheWaitShort()
        {
            ControlsForwardingWindow window = Window(initialFlags: 1);
            window.Offer(Snapshot(1));
            WaitFor(() => Count() == 1, "the first");

            window.Offer(Snapshot(1, 5f));   // the same keys: it waits for the rest of the 50 ms since the last message
            Thread.Sleep(5);
            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            window.Offer(Snapshot(0));       // the key is released during the wait: a stop, which goes at once
            WaitFor(() => Count() >= 2, "the stop", 1000);

            Assert.That(watch.ElapsedMilliseconds, Is.LessThan(25), "not after the rest of the coalescing interval (about 40 ms)");
            Assert.That(_sent[^1].ControlFlags, Is.EqualTo(0u), "the latest state is what goes");
            window.Stop();
        }

        [Test]
        public async Task ABurstOfOffersSpendsOneRateTokenPerMessageSentAndNoLeftoverSignalLoops()
        {
            ControlsForwardingWindow window = Window(initialFlags: 1);
            window.Offer(Snapshot(1));
            WaitFor(() => Count() == 1, "the first");

            for (int i = 0; i < 100; i++)
                window.Offer(Snapshot(1, i));   // all while the first coalescing wait runs: one message will carry the last
            WaitFor(() => Count() == 2, "the one message for the burst");
            await Task.Delay(300);              // old code: each leftover count waits out 50 ms and takes a token

            Assert.That(Count(), Is.EqualTo(2));
            Assert.That(window.TokensTaken, Is.EqualTo(2), "one token per message sent");
            Assert.That(_sent[^1].CameraCenter.X, Is.EqualTo(99f));
            window.Stop();
        }

        [Test]
        public async Task NoMoreThanFortyAreSentInASecondTheRestAreDroppedAndCountedAndTheLastStateStillArrives()
        {
            ControlsForwardingWindow window = Window();

            // every update changes the keys: each is "at once"; 200 of them in about a quarter of a second
            DateTime until = DateTime.UtcNow.AddMilliseconds(250);
            uint flags = 0;
            while (DateTime.UtcNow < until)
            {
                window.Offer(Snapshot(++flags));
                await Task.Delay(1);
            }
            uint last = flags;
            await Task.Delay(300);

            Assert.That(Count(), Is.LessThanOrEqualTo(ControlsForwardingRules.PerSecond / 2 + ControlsForwardingRules.Burst + 2), "40 a second, a quarter of a second, and the burst");
            Assert.That(_measurements.ControlsTotal(ControlsDirection.Sent, ControlsOutcome.Dropped), Is.GreaterThan(0), "the rest were dropped, counted");
            Assert.That(_sent[^1].ControlFlags, Is.EqualTo(last), "the last state is not the one that is dropped");
            window.Stop();
        }

        [Test]
        public void ANoFromTheRegionEnteredThatSaysDirectEndsTheWindowAndNothingMoreIsSent()
        {
            _answer = 409;
            _word = "direct";
            ControlsForwardingWindow window = Window();

            window.Offer(Snapshot(1));
            WaitFor(() => !window.IsOpen, "the end of the window");
            window.Offer(Snapshot(2));
            Thread.Sleep(80);

            Assert.That(Count(), Is.EqualTo(1));
            Assert.That(_measurements.ControlsTotal(ControlsDirection.Sent, ControlsOutcome.Direct), Is.EqualTo(1));
        }

        [Test]
        public void A404IsANeighbourThatLacksTheEndpointAndNothingElse()
        {
            // A neighbour of the previous minor: ADR 0047 point 7. It is not "the epoch is unknown" (which would roll the crossing back): the window ends, counted as not there, and nothing else is asked.
            _answer = 404;
            _word = "Not Found";
            ControlsForwardingWindow window = Window();

            window.Offer(Snapshot(1));
            WaitFor(() => !window.IsOpen, "the end of the window");

            Assert.That(_measurements.ControlsTotal(ControlsDirection.Sent, ControlsOutcome.NotThere), Is.EqualTo(1));
            Assert.That(_measurements.ControlsTotal(ControlsDirection.Sent, ControlsOutcome.NoAnswer), Is.EqualTo(0));
            Assert.That(Count(), Is.EqualTo(1));
        }

        [TestCase(0)]
        [TestCase(400)]   // a region of the previous minor reads the body as an agent update and refuses it
        [TestCase(403)]
        [TestCase(401)]
        [TestCase(413)]
        [TestCase(500)]
        public void AnythingButATakenMessageOrABusyRegionEndsTheWindow(int status)
        {
            _answer = status;
            ControlsForwardingWindow window = Window();

            window.Offer(Snapshot(1));
            WaitFor(() => !window.IsOpen, "the end of the window");
        }

        [Test]
        public void ARegionThatIsBusyWithTheAvatarIsGivenTheNextMessageAnyway()
        {
            _answer = 429;
            ControlsForwardingWindow window = Window();

            window.Offer(Snapshot(1));
            WaitFor(() => Count() == 1, "the first");
            window.Offer(Snapshot(2));
            WaitFor(() => Count() == 2, "the second");

            Assert.That(window.IsOpen, Is.True);
            window.Stop();
        }

        [Test]
        public void TheWindowEndsFiveSecondsAfterItOpened()
        {
            ControlsForwardingWindow window = Window(fakeClock: true);
            window.Offer(Snapshot(1));
            WaitFor(() => Count() == 1, "the first");

            Interlocked.Add(ref _clock, 4900);
            Assert.That(window.IsOpen, Is.True);
            Interlocked.Add(ref _clock, 200);

            Assert.That(window.IsOpen, Is.False);
            window.Offer(Snapshot(3));
            Thread.Sleep(80);
            Assert.That(Count(), Is.EqualTo(1), "nothing is sent after the window");
        }

        [Test]
        public void AStoppedWindowSendsNothing()
        {
            ControlsForwardingWindow window = Window();
            window.Stop();

            window.Offer(Snapshot(1));
            Thread.Sleep(80);

            Assert.That(Count(), Is.EqualTo(0));
        }

        [Test]
        public void OfferingNeverWaitsForTheSend()
        {
            // The packet thread calls Offer: a neighbour that does not answer for seconds must not hold it.
            TaskCompletionSource<(int, string)> never = new TaskCompletionSource<(int, string)>();
            ControlsForwardingWindow window = new ControlsForwardingWindow(UUID.Random(), Self, 5, 0, _ => never.Task, _measurements);
            window.Start();

            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            for (uint i = 1; i < 200; i++)
                window.Offer(Snapshot(i));

            Assert.That(watch.ElapsedMilliseconds, Is.LessThan(100));
            window.Stop();
        }
    }
}
