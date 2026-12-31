using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The sending side of the forwarded controls with the viewer's game-controller state in the snapshot (ADR scripting/0009 points 7.1, 7.2 and 7.3, the window of ADR 0045 point 3): a controller change goes at
    /// once as a change of keys does, an unchanged one is coalesced, every message carries the latest whole state, and the window says when it ends so that the region left can drop its per-avatar state.
    /// </summary>
    [TestFixture]
    public class GameControlForwardingWindowTests
    {
        private const ulong Self = 1000UL << 40 | 1000UL << 8;

        private readonly List<ControlsForwardMessage> _sent = new List<ControlsForwardMessage>();
        private int _answer = 200;
        private string _word = "OK";
        private int[] _ended = new int[1];   // one of its own for every test: a window of the test before may end after its test did, and counts in that test's

        [SetUp]
        public void SetUp()
        {
            _sent.Clear();
            _answer = 200;
            _word = "OK";
            _ended = new int[1];
        }

        private ControlsForwardingWindow Window(uint initialFlags = 0, TimeSpan? lasts = null)
        {
            int[] ended = _ended;
            ControlsForwardingWindow window = new ControlsForwardingWindow(UUID.Random(), Self, 5, initialFlags, message =>
            {
                lock (_sent)
                    _sent.Add(message);
                return Task.FromResult((_answer, _word));
            }, new RegionMeasurements(UUID.Random(), "test"), null, lasts, () => Interlocked.Increment(ref ended[0]));
            window.Start();
            return window;
        }

        private static GameControlState State(byte packet, short lx = 0, uint buttons = 0)
        {
            return new GameControlState(packet, 0, new short[] { lx }, buttons, new short[0], 0);
        }

        private static ControlsSnapshot Snapshot(uint flags, GameControlState state = null)
        {
            return new ControlsSnapshot
            {
                ControlFlags = flags, BodyRotation = Quaternion.Identity, HeadRotation = Quaternion.Identity, CameraAtAxis = Vector3.UnitX, CameraLeftAxis = Vector3.UnitY, CameraUpAxis = Vector3.UnitZ,
                Far = 64f, ReceivedAt = System.Diagnostics.Stopwatch.GetTimestamp(), GameControl = state,
            };
        }

        private int Count()
        {
            lock (_sent) return _sent.Count;
        }

        private static void WaitFor(Func<bool> condition, string what, int milliseconds = 30000)
        {
            DateTime until = DateTime.UtcNow.AddMilliseconds(milliseconds);
            while (!condition())
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(until), "waited for " + what);
                Thread.Sleep(5);
            }
        }

        [Test]
        public void AMessageCarriesTheLatestWholeStateRawWithItsPacketNumber()
        {
            ControlsForwardingWindow window = Window();

            window.Offer(Snapshot(1, new GameControlState(77, 2, new short[] { 100, -200, 3, 4, 5, 6 }, 0x80000001u, new short[] { 9 }, 5)));
            WaitFor(() => Count() == 1, "the message");

            GameControlState state = _sent[0].GameControl.ToState();
            Assert.That(state.Packet, Is.EqualTo((byte)77));
            Assert.That(state.Axes, Is.EqualTo(new short[] { 100, -200, 3, 4, 5, 6 }));
            Assert.That(state.Buttons, Is.EqualTo(0x80000001u));
            Assert.That(state.ActionMode, Is.EqualTo((byte)2));
            Assert.That(state.ModeAxes, Is.EqualTo(new short[] { 9 }));
            window.Stop();
        }

        [Test]
        public void ASnapshotWithNoControllerStateLeavesTheFieldOutSoTheReceiverChangesNothing()
        {
            ControlsForwardingWindow window = Window();

            window.Offer(Snapshot(1));
            WaitFor(() => Count() == 1, "the message");

            Assert.That(_sent[0].GameControl, Is.Null);
            window.Stop();
        }

        [Test]
        public void AChangeOfTheControllerAloneGoesAtOnceEvenRightAfterAMessage()
        {
            ControlsForwardingWindow window = Window(initialFlags: 1);
            window.Offer(Snapshot(1, State(1, 0)));
            WaitFor(() => Count() == 1, "the first");

            window.Offer(Snapshot(1, State(2, 5000)));   // the keys are the same: only the stick moved
            WaitFor(() => Count() == 2, "the stick", 40);   // well inside the 50 ms a steady update would wait

            Assert.That(_sent[1].ControlFlags, Is.EqualTo(1u));
            Assert.That(_sent[1].GameControl.ToState().Axes[0], Is.EqualTo((short)5000));
            window.Stop();
        }

        [Test]
        public void AControllerThatDidNotChangeIsCoalescedLikeKeysThatDidNot()
        {
            ControlsForwardingWindow window = Window(initialFlags: 1);
            window.Offer(Snapshot(1, State(1, 7)));
            WaitFor(() => Count() == 1, "the first");

            DateTime until = DateTime.UtcNow.AddMilliseconds(250);
            byte packet = 1;
            while (DateTime.UtcNow < until)
            {
                window.Offer(Snapshot(1, State(++packet, 7)));   // the viewer's resend: a new Packet number, the same input
                Thread.Sleep(3);
            }
            Thread.Sleep(120);

            Assert.That(Count(), Is.InRange(3, 8), "far fewer than the resends offered (about 80)");
            Assert.That(_sent[^1].GameControl.ToState().Packet, Is.EqualTo(packet), "and the last Packet the viewer sent is the one in the last message");
            window.Stop();
        }

        [Test]
        public void ARepeatOfTheSameInputAfterAKeyChangeIsNotAControllerChange()
        {
            ControlsForwardingWindow window = Window(initialFlags: 1);
            window.Offer(Snapshot(1, State(1, 7)));
            WaitFor(() => Count() == 1, "the first");

            window.Offer(Snapshot(0, State(1, 7)));   // a key was released, the controller as it was
            WaitFor(() => Count() == 2, "the key", 40);

            Assert.That(_sent[1].ControlFlags, Is.EqualTo(0u));
            Assert.That(_sent[1].GameControl.ToState().Axes[0], Is.EqualTo((short)7));
            window.Stop();
        }

        [Test]
        public void TheEndedCallbackRunsOnceWhenTheWindowIsStopped()
        {
            ControlsForwardingWindow window = Window();

            window.Stop();

            WaitFor(() => Volatile.Read(ref _ended[0]) == 1, "the callback");
            Thread.Sleep(50);
            Assert.That(Volatile.Read(ref _ended[0]), Is.EqualTo(1));
        }

        [Test]
        public void TheEndedCallbackRunsWhenTheWindowRunsOutOfTime()
        {
            Window(lasts: TimeSpan.FromMilliseconds(60));

            WaitFor(() => Volatile.Read(ref _ended[0]) == 1, "the callback");
        }

        [TestCase(409, "direct")]
        [TestCase(409, "closed")]
        [TestCase(400, "Invalid Request")]
        [TestCase(404, "Not found")]
        public void TheEndedCallbackRunsWhenTheRegionEnteredAnswersWithAnEnd(int status, string word)
        {
            _answer = status;
            _word = word;
            ControlsForwardingWindow window = Window();

            window.Offer(Snapshot(1, State(1, 1)));

            WaitFor(() => Volatile.Read(ref _ended[0]) == 1, "the callback");
            Assert.That(window.IsOpen, Is.False);
        }
    }
}
