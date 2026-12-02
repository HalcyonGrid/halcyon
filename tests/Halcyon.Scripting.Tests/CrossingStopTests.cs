using System;
using System.Collections.Generic;
using System.IO;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>The time a crossed script was stopped, as it is carried (handoff brief 109): the duration a message holds, and the field of the script's state.</summary>
    [TestFixture]
    public class CrossingStopTests
    {
        [TestCase(double.NaN)]
        [TestCase(double.PositiveInfinity)]
        [TestCase(-1.0)]
        public void ANumberThatCannotBeATimeIsNoStop(double sent)
        {
            Assert.That(CrossingStop.From(sent, 0), Is.Null, "the timers behave as for a message with no field");
        }

        [Test]
        public void NoTimeIsNoStopAndZeroIsAStopOfNoTime()
        {
            Assert.That(CrossingStop.From((double?)null, 0), Is.Null);
            Assert.That(CrossingStop.From((double?)0.0, 0)?.SenderMilliseconds, Is.EqualTo(0.0));
        }

        [Test]
        public void AnAttachmentTakesItsOwnEntryOfTheListAndAMissingOneIsNoStop()
        {
            List<double> sent = new List<double> { 10, 20 };

            Assert.That(CrossingStop.From(sent, 1, 0)?.SenderMilliseconds, Is.EqualTo(20.0));
            Assert.That(CrossingStop.From(sent, 2, 0), Is.Null, "a list shorter than the attachments");
            Assert.That(CrossingStop.From((List<double>)null, 0, 0), Is.Null, "a sender that sends none");
        }

        [Test]
        public void TheRegionEnteredAddsItsOwnTimeFromTheReceiptToTheSendersTime()
        {
            long received = System.Diagnostics.Stopwatch.GetTimestamp();
            CrossingStop stop = CrossingStop.From(25.0, received).Value;
            long later = received + System.Diagnostics.Stopwatch.Frequency / 2;   // half a second

            Assert.That(stop.MillisecondsAt(received), Is.EqualTo(25.0));
            Assert.That(stop.MillisecondsAt(later), Is.EqualTo(525.0).Within(0.01));
        }

        private static RuntimeState Script()
        {
            CompiledScript program = new CompiledScript { ByteCode = new byte[16], ConstPool = new object[0], StateEvents = new[] { new EventInfo[0] }, NumGlobals = 0, AssetId = UUID.Random() };
            return new Interpreter(program, null).ScriptState;
        }

        private static byte[] Write(SerializedRuntimeState state)
        {
            using MemoryStream stream = new MemoryStream();
            ProtoBuf.Serializer.Serialize(stream, state);
            return stream.ToArray();
        }

        [Test]
        public void AStateCapturedWhileTheScriptWasStoppedForACrossingSaysForHowLongAndSurvivesTheWire()
        {
            RuntimeState stopped = Script();
            stopped.LocalDisable |= RuntimeState.LocalDisableFlag.CrossingWait;
            stopped.StateCapturedOn = Halcyon.Phlox.Util.Clock.GetLongTickCount() - 250;   // the scheduler records the instant of the stop here

            SerializedRuntimeState sent = SerializedRuntimeState.FromRuntimeState(stopped);
            Assert.That(sent.StoppedAtCaptureMilliseconds, Is.InRange(250, 2000));

            using MemoryStream wire = new MemoryStream(Write(sent));
            RuntimeState received = ProtoBuf.Serializer.Deserialize<SerializedRuntimeState>(wire).ToRuntimeState();
            Assert.That(received.StoppedAtCaptureMilliseconds, Is.EqualTo(sent.StoppedAtCaptureMilliseconds));
        }

        [Test]
        public void AnyOtherStateWritesNoFieldAndReadsAsNoTime()
        {
            RuntimeState running = Script();
            running.StateCapturedOn = Halcyon.Phlox.Util.Clock.GetLongTickCount() - 250;   // a script that was never stopped for a crossing has no say in it

            SerializedRuntimeState sent = SerializedRuntimeState.FromRuntimeState(running);

            Assert.That(sent.StoppedAtCaptureMilliseconds, Is.EqualTo(0));
            using MemoryStream wire = new MemoryStream(Write(sent));
            Assert.That(ProtoBuf.Serializer.Deserialize<SerializedRuntimeState>(wire).ToRuntimeState().StoppedAtCaptureMilliseconds, Is.EqualTo(0), "no field: as a state of the previous minor");
        }

        [Test]
        public void TheFieldIsAddedAtANewNumberAndOnlyWhenThereIsATime()
        {
            RuntimeState running = Script();
            RuntimeState stopped = Script();
            stopped.LocalDisable |= RuntimeState.LocalDisableFlag.CrossingWait;
            stopped.StateCapturedOn = Halcyon.Phlox.Util.Clock.GetLongTickCount() - 100;

            SerializedRuntimeState a = SerializedRuntimeState.FromRuntimeState(running);
            SerializedRuntimeState b = SerializedRuntimeState.FromRuntimeState(running);
            b.StoppedAtCaptureMilliseconds = 100;

            // Field 23, a varint: the tag is (23 << 3) | 0 = 0xB8 0x01; absent for 0, so that every state that is not a crossed script's is the same bytes it always was.
            byte[] without = Write(a);
            byte[] with = Write(b);
            Assert.That(with.Length, Is.EqualTo(without.Length + 3), "two bytes of tag, one of value");
            Assert.That(with[^3], Is.EqualTo((byte)0xB8));
            Assert.That(with[^2], Is.EqualTo((byte)0x01));
            Assert.That(stopped, Is.Not.Null);
        }
    }
}
