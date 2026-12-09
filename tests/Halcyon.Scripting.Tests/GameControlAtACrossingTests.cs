using System.Linq;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What a crossing does with a script's <c>game_control</c> (ADR scripting/0009 point 7.8): one still queued when the state is captured crosses in the state with its snapshot and stays the one pending event; one
    /// posted to the stopped script after the capture is not sent on (it joins <c>timer</c> and <c>control</c>), because the region entered raises it from the state it is forwarded.
    /// </summary>
    [TestFixture]
    public class GameControlAtACrossingTests
    {
        [TestCase(SupportedEventList.Events.GAME_CONTROL, true)]
        [TestCase(SupportedEventList.Events.TIMER, true)]
        [TestCase(SupportedEventList.Events.CONTROL, true)]
        [TestCase(SupportedEventList.Events.LINK_MESSAGE, false)]
        [TestCase(SupportedEventList.Events.TOUCH_START, false)]
        [TestCase(SupportedEventList.Events.CHANGED, false)]
        public void OnlyTheEventsTheRegionEnteredRaisesItselfAreNotSentOn(SupportedEventList.Events type, bool carriedElsewhere)
        {
            Assert.That(ExecutionScheduler.IsCarriedElsewhere(type), Is.EqualTo(carriedElsewhere));
        }

        [Test]
        public void AQueuedEventCrossesInTheStateWithItsSnapshot()
        {
            UUID avatar = UUID.Random();
            using LslGameControlTests.Busy left = new LslGameControlTests.Busy();
            left.Post(avatar, 5, 2, 77);

            RuntimeState crossed = SerializedRuntimeState.FromRuntimeState(left.Script.ScriptState).ToRuntimeState();
            using LslGameControlTests.Busy entered = new LslGameControlTests.Busy(crossed);

            PostedEvent queued = entered.Queue.Single();
            Assert.That(queued.EventType, Is.EqualTo(SupportedEventList.Events.GAME_CONTROL));
            Assert.That(queued.Args[0], Is.EqualTo(avatar.ToString()));
            Assert.That(queued.Args[1], Is.EqualTo(5));
            Assert.That(queued.GameControl.Mode, Is.EqualTo(2), "the mode functions answer from the snapshot that crossed");
            Assert.That(queued.GameControl.ModeAxes, Is.EqualTo(new short[] { 77 }));
        }

        [Test]
        public void ACrossedEventStaysTheOnePendingOneAndANewerStateReplacesItsArgumentsAndItsSnapshot()
        {
            UUID avatar = UUID.Random();
            using LslGameControlTests.Busy left = new LslGameControlTests.Busy();
            left.Post(avatar, 5, 2, 77);
            RuntimeState crossed = SerializedRuntimeState.FromRuntimeState(left.Script.ScriptState).ToRuntimeState();
            using LslGameControlTests.Busy entered = new LslGameControlTests.Busy(crossed);

            entered.Post(avatar, 6, 3, 99);   // the forwarded state the region entered took, or the load-time post

            PostedEvent queued = entered.Queue.Single();
            Assert.That(queued.Args[1], Is.EqualTo(6));
            Assert.That(queued.GameControl.Mode, Is.EqualTo(3));
            Assert.That(queued.GameControl.ModeAxes, Is.EqualTo(new short[] { 99 }));
        }

        [Test]
        public void AnotherAvatarsStateIsItsOwnPendingEventBesideTheCrossedOne()
        {
            using LslGameControlTests.Busy left = new LslGameControlTests.Busy();
            left.Post(UUID.Random(), 5, 2, 77);
            using LslGameControlTests.Busy entered = new LslGameControlTests.Busy(SerializedRuntimeState.FromRuntimeState(left.Script.ScriptState).ToRuntimeState());

            entered.Post(UUID.Random(), 6, 3, 99);

            Assert.That(entered.Queue, Has.Length.EqualTo(2));
        }
    }
}
