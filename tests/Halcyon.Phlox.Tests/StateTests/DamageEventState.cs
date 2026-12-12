using System.IO;
using System.Threading;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using LibreMetaverse;
using NUnit.Framework;
using ProtoBuf;
using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace CompilerTests.StateTests
{
    /// <summary>
    /// A queued <c>on_damage</c> or <c>final_damage</c> event in a script's saved state (handoff brief 123 item B6 stage 3, ADR scripting/0010 points 7 and 17): the amount, the type and the original amount ride in
    /// the detected record as members 28 to 30, a state written without them reads 0, a reader of the previous minor skips them, and what the host keeps with a live event (its batch, its end callback) is never written.
    /// </summary>
    [TestFixture]
    class DamageEventState
    {
        private static DetectVariables RoundTrip(DetectVariables detected)
        {
            using MemoryStream stream = new MemoryStream();
            Serializer.Serialize(stream, detected);
            stream.Position = 0;
            return Serializer.Deserialize<DetectVariables>(stream);
        }

        [Test]
        public void TheAmountTheTypeAndTheOriginalAmountRoundTrip()
        {
            DetectVariables read = RoundTrip(new DetectVariables { Key = UUID.Random().ToString(), DamageAmount = 12.5f, DamageType = 5, DamageOriginal = 25f });

            Assert.That(read.DamageAmount, Is.EqualTo(12.5f));
            Assert.That(read.DamageType, Is.EqualTo(5));
            Assert.That(read.DamageOriginal, Is.EqualTo(25f));
        }

        [Test]
        public void ANegativeAmountAndTheImpactTypeRoundTrip()
        {
            DetectVariables read = RoundTrip(new DetectVariables { DamageAmount = -40f, DamageType = -1, DamageOriginal = -40f });

            Assert.That(read.DamageAmount, Is.EqualTo(-40f), "a heal");
            Assert.That(read.DamageType, Is.EqualTo(-1), "DAMAGE_TYPE_IMPACT");
        }

        [Test]
        public void ARecordWrittenWithoutTheMembersReadsZero()
        {
            DetectVariables read = RoundTrip(new DetectVariables { Name = "an older record", Rezzer = UUID.Random().ToString() });

            Assert.That(read.DamageAmount, Is.EqualTo(0f));
            Assert.That(read.DamageType, Is.EqualTo(0));
            Assert.That(read.DamageOriginal, Is.EqualTo(0f));
            Assert.That(read.Name, Is.EqualTo("an older record"));
        }

        /// <summary>The detected record as the previous minor release reads it: members 1 to 27, so a reader that knows only 5 and 27 stands for it.</summary>
        [ProtoContract]
        private class PreviousDetectVariables
        {
            [ProtoMember(5)]
            public string Name;

            [ProtoMember(27)]
            public string Rezzer;
        }

        [Test]
        public void AReaderOfThePreviousMinorSkipsTheNewMembers()
        {
            using MemoryStream stream = new MemoryStream();
            Serializer.Serialize(stream, new DetectVariables { Name = "hit", Rezzer = "rezzer", DamageAmount = 3f, DamageType = 2, DamageOriginal = 4f });
            stream.Position = 0;

            PreviousDetectVariables read = Serializer.Deserialize<PreviousDetectVariables>(stream);

            Assert.That(read.Name, Is.EqualTo("hit"));
            Assert.That(read.Rezzer, Is.EqualTo("rezzer"));
            Assert.That(stream.Length, Is.GreaterThan(12), "the three new members were written");
        }

        [Test]
        public void AQueuedDamageEventKeepsItsRecordThroughTheSavedStateAndLosesItsBatchAndItsCallback()
        {
            PostedEvent evt = new PostedEvent
            {
                EventType = SupportedEventList.Events.ON_DAMAGE,
                Args = new object[] { 1 },
                DetectVars = new[] { new DetectVariables { Key = UUID.Random().ToString(), DamageAmount = 7f, DamageType = 9, DamageOriginal = 8f } },
                Context = new object(),
                Ended = () => { },
            };

            PostedEvent read = SerializedPostedEvent.FromBytes(SerializedPostedEvent.ToBytes(evt));

            Assert.That(read.DetectVars[0].DamageAmount, Is.EqualTo(7f));
            Assert.That(read.DetectVars[0].DamageType, Is.EqualTo(9));
            Assert.That(read.DetectVars[0].DamageOriginal, Is.EqualTo(8f));
            Assert.That(read.Context, Is.Null, "the batch belongs to the region that opened it");
            Assert.That(read.Ended, Is.Null, "so does the callback");
        }

        [TestCase("on_damage", SupportedEventList.Events.ON_DAMAGE)]
        [TestCase("final_damage", SupportedEventList.Events.FINAL_DAMAGE)]
        public void ASavedStateWithAQueuedDamageEventOfOneArgumentIsAccepted(string handler, SupportedEventList.Events type)
        {
            CompiledScript script = new MCompilerFrontend(new TestListener()).Compile("default { state_entry() { } " + handler + "(integer n) { } }");
            Assert.That(script, Is.Not.Null);
            RuntimeState state = InterpRunner.Run(script).ScriptState;
            state.QueueEvent(new PostedEvent { EventType = type, Args = new object[] { 2 }, DetectVars = new[] { new DetectVariables { DamageAmount = 1f }, new DetectVariables { DamageAmount = 2f } } });

            Assert.That(RuntimeStateValidator.Check(script, state), Is.Null);
        }

        [Test]
        public void ASavedStateWithAQueuedDamageEventOfTheWrongNumberOfArgumentsIsRefused()
        {
            CompiledScript script = new MCompilerFrontend(new TestListener()).Compile("default { state_entry() { } on_damage(integer n) { } }");
            RuntimeState state = InterpRunner.Run(script).ScriptState;
            state.QueueEvent(new PostedEvent { EventType = SupportedEventList.Events.ON_DAMAGE, Args = new object[0], DetectVars = new DetectVariables[0] });

            Assert.That(RuntimeStateValidator.Check(script, state), Does.Contain("arguments"));
        }

        // ---- the end of an event

        [Test]
        public void MarkEndedCallsTheCallbackOnceWhicheverThreadsAsk()
        {
            int calls = 0;
            PostedEvent evt = new PostedEvent { EventType = SupportedEventList.Events.ON_DAMAGE, Args = new object[] { 1 }, Ended = () => Interlocked.Increment(ref calls) };

            Thread[] threads = new Thread[8];
            for (int i = 0; i < threads.Length; i++)
                (threads[i] = new Thread(() => evt.MarkEnded())).Start();
            foreach (Thread t in threads)
                t.Join();
            evt.MarkEnded();

            Assert.That(calls, Is.EqualTo(1));
        }

        [Test]
        public void MarkEndedOfAnEventWithNoCallbackDoesNothing()
        {
            Assert.DoesNotThrow(() => new PostedEvent { EventType = SupportedEventList.Events.TIMER, Args = new object[0] }.MarkEnded());
        }

        [Test]
        public void ACallbackThatThrowsDoesNotReachTheCaller()
        {
            PostedEvent evt = new PostedEvent { EventType = SupportedEventList.Events.ON_DAMAGE, Args = new object[] { 1 }, Ended = () => throw new System.InvalidOperationException("the host's") };

            Assert.DoesNotThrow(() => evt.MarkEnded(), "an exception of the host is not the scheduler's");
        }
    }
}
