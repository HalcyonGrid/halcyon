using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using NUnit.Framework;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;
using Halcyon.Phlox.VM;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.Serialization;

namespace CompilerTests.StateTests
{
    /// <summary>
    /// Review of brief 64b, item 10: the state of a script that crosses with its object is the sender's word. The interpreter trusts its state, and the execution scheduler catches only a
    /// <see cref="VMException"/> outside a tick, so a state that makes anything else throw there takes the script engine of the region down (the master scheduler disables it on any exception).
    /// <see cref="RuntimeStateValidator"/> is the check made before a loaded state is used; these tests hold it to every state the VM writes and to the forgeries it exists for.
    /// </summary>
    [TestFixture]
    class RuntimeStateValidation
    {
        private const string Recursive = @"
            integer f(integer n) { if (n > 0) { return f(n - 1) + 1; } return 0; }
            integer depth = f(6);
            string text = ""hello"";
            list items = [1, 2.5, ""three"", <1,2,3>];
            default { state_entry() { } timer() { } touch_start(integer n) { } }
            state other { state_entry() { } }";

        private static CompiledScript Compile(string text)
        {
            CompiledScript script = new MCompilerFrontend(new TestListener()).Compile(text);
            Assert.That(script, Is.Not.Null, "the test script compiles");
            return script;
        }

        /// <summary>The state of the script as the VM left it, written and read back the way it crosses (protobuf, then <see cref="SerializedRuntimeState.ToRuntimeState"/>).</summary>
        private static RuntimeState RoundTrip(RuntimeState state)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(stream, SerializedRuntimeState.FromRuntimeState(state));
                stream.Position = 0;
                return ProtoBuf.Serializer.Deserialize<SerializedRuntimeState>(stream).ToRuntimeState();
            }
        }

        private static RuntimeState FinishedState(CompiledScript script)
        {
            return InterpRunner.Run(script).ScriptState;
        }

        private static RuntimeState StateInsideCalls(CompiledScript script, int depth)
        {
            Interpreter interpreter = new Interpreter(script, null);
            for (int ticks = 0; interpreter.ScriptState.Calls.Count < depth && ticks < 10000; ticks++)
                interpreter.Tick();
            Assert.That(interpreter.ScriptState.Calls.Count, Is.EqualTo(depth), "the script is in the middle of its calls");
            return interpreter.ScriptState;
        }

        // ---- states the VM writes are accepted -----------------------------------------------------------------------------------------

        [Test]
        public void AFinishedScriptsStateIsAcceptedAndItsMemoryCountIsNotLowered()
        {
            CompiledScript script = Compile(Recursive);
            RuntimeState written = FinishedState(script);
            int used = written.MemInfo.MemoryUsed;

            RuntimeState read = RoundTrip(written);

            Assert.That(RuntimeStateValidator.Check(script, read), Is.Null);
            Assert.That(read.MemInfo.MemoryUsed, Is.GreaterThanOrEqualTo(used), "a recount never lowers what the VM wrote");
            Assert.That(read.MemInfo.MemoryUsed, Is.EqualTo(used), "and for a state this VM wrote the recount is the VM's own");
        }

        [Test]
        public void AScriptsStateInTheMiddleOfItsCallsIsAccepted()
        {
            CompiledScript script = Compile(Recursive);
            RuntimeState written = StateInsideCalls(script, 4);

            RuntimeState read = RoundTrip(written);

            Assert.That(read.Calls.Count, Is.EqualTo(4));
            Assert.That(RuntimeStateValidator.Check(script, read), Is.Null);
            Assert.That(read.MemInfo.MemoryUsed, Is.EqualTo(written.MemInfo.MemoryUsed));
        }

        [Test]
        public void AStateWithQueuedEventsOfTheScriptsOwnHandlersIsAccepted()
        {
            CompiledScript script = Compile(Recursive);
            RuntimeState written = FinishedState(script);
            written.QueueEvent(new PostedEvent { EventType = SupportedEventList.Events.TIMER, Args = new object[0], DetectVars = new DetectVariables[0] });
            written.QueueEvent(new PostedEvent { EventType = SupportedEventList.Events.TOUCH_START, Args = new object[] { 1 }, DetectVars = new DetectVariables[0] });
            written.QueueEvent(new PostedEvent { EventType = SupportedEventList.Events.STATE_ENTRY, Args = new object[0], DetectVars = new DetectVariables[0], TransitionToState = 1 });

            Assert.That(RuntimeStateValidator.Check(script, RoundTrip(written)), Is.Null);
        }

        // ---- states this VM did not write are not ---------------------------------------------------------------------------------------

        private static string Reason(Action<RuntimeState> forge, bool middleOfCalls = false)
        {
            CompiledScript script = Compile(Recursive);
            RuntimeState state = RoundTrip(middleOfCalls ? StateInsideCalls(script, 3) : FinishedState(script));
            forge(state);
            return RuntimeStateValidator.Check(script, state);
        }

        [TestCase(-1)]
        [TestCase(int.MaxValue)]
        [TestCase(int.MinValue)]
        public void AnInstructionPointerOutsideTheCodeIsRefused(int ip)
        {
            Assert.That(Reason(s => s.IP = ip), Does.Contain("instruction pointer"));
        }

        [Test]
        public void TheInstructionPointerMayBeJustPastTheLastInstruction()
        {
            CompiledScript script = Compile(Recursive);
            RuntimeState state = RoundTrip(FinishedState(script));
            state.IP = script.ByteCode.Length;

            Assert.That(RuntimeStateValidator.Check(script, state), Is.Null);
        }

        [TestCase(-1)]
        [TestCase(2)]
        [TestCase(999)]
        public void AScriptStateTheScriptDoesNotHaveIsRefused(int lslState)
        {
            Assert.That(Reason(s => s.LSLState = lslState), Does.Contain("script state"));
        }

        [Test]
        public void GlobalsThatAreNotTheScriptsAreRefused()
        {
            Assert.That(Reason(s => s.Globals = new object[1000]), Does.Contain("globals"));
        }

        [Test]
        public void ACallFrameThatReturnsOutsideTheCodeIsRefused()
        {
            Assert.That(Reason(s => s.Calls.Peek().ReturnAddress = int.MaxValue, middleOfCalls: true), Does.Contain("returns outside"));
        }

        [Test]
        public void ACallFrameThatNamesAFunctionTheScriptDoesNotHaveIsRefused()
        {
            Assert.That(Reason(s => s.Calls.Peek().FunctionInfo = new FunctionInfo { Name = "evil", Address = 12345, NumberOfArguments = 1, NumberOfLocals = 0 }, middleOfCalls: true), Does.Contain("function the script does not have"));
        }

        [Test]
        public void ACallFrameWhoseLocalsAreNotItsFunctionsIsRefused()
        {
            Assert.That(Reason(s => s.Calls.Peek().Locals = new object[50], middleOfCalls: true), Does.Contain("locals"));
        }

        [Test]
        public void ATopFrameThatIsNotTheTopOfTheCallStackIsRefused()
        {
            Assert.That(Reason(s => s.TopFrame = new StackFrame(new FunctionInfo(), 0), middleOfCalls: true), Does.Contain("top frame"));
        }

        [Test]
        public void ATooLongCallStackAndOperandStackAreRefused()
        {
            Assert.That(Reason(s => { for (int i = 0; i < RuntimeStateValidator.MaxOperands + 1; i++) s.Operands.Push(1); }), Does.Contain("operand"));
        }

        [Test]
        public void AQueuedEventThatWouldThrowWhenItIsStartedIsRefused()
        {
            // the handler of a timer takes no arguments: a queue entry with five throws IndexOutOfRangeException from DoEvent, which the scheduler does not catch there
            Assert.That(Reason(s => s.EventQueue.AddLast(new PostedEvent { EventType = SupportedEventList.Events.TIMER, Args = new object[5] })), Does.Contain("arguments of its handler"));
            Assert.That(Reason(s => s.EventQueue.AddLast(new PostedEvent { EventType = SupportedEventList.Events.TIMER, Args = null })), Does.Contain("no arguments"));
            Assert.That(Reason(s => s.EventQueue.AddLast(new PostedEvent { EventType = SupportedEventList.Events.TIMER, Args = new object[0], TransitionToState = 77 })), Does.Contain("state it does not have"));
            Assert.That(Reason(s => s.RunningEvent = new PostedEvent { EventType = SupportedEventList.Events.TOUCH_START, Args = new object[0] }), Does.Contain("arguments of its handler"));
        }

        [Test]
        public void AFloodOfQueuedEventsIsRefused()
        {
            Assert.That(Reason(s => { for (int i = 0; i < RuntimeStateValidator.MaxQueuedEvents + 1; i++) s.EventQueue.AddLast(new PostedEvent { EventType = SupportedEventList.Events.TIMER, Args = new object[0] }); }), Does.Contain("event queue"));
        }

        [Test]
        public void ARunStateThatIsNotOneIsRefused()
        {
            Assert.That(Reason(s => s.RunState = (RuntimeState.Status)99), Does.Contain("run state"));
        }

        // ---- the memory count ----------------------------------------------------------------------------------------------------------

        [TestCase(-2000000000)]
        [TestCase(-1)]
        [TestCase(0)]
        public void AMemoryCountThatSaysTheScriptHoldsLessThanItDoesIsRaisedToWhatItHolds(int claimed)
        {
            CompiledScript script = Compile(Recursive);
            RuntimeState written = FinishedState(script);
            int honest = written.MemInfo.MemoryUsed;
            RuntimeState read = RoundTrip(written);
            read.MemInfo.MemoryUsed = claimed;

            Assert.That(RuntimeStateValidator.Check(script, read), Is.Null);

            Assert.That(read.MemInfo.MemoryUsed, Is.EqualTo(honest), "recounted from the script and its values, not taken from the state");
            Assert.That(read.MemInfo.MemoryFree, Is.LessThan(MemoryInfo.MAX_MEMORY));
        }

        [Test]
        public void ANegativeMemoryCountWouldHaveLetAScriptAllocateFarMoreThanItsLimit()
        {
            // what the interpreter does with a count it is given, which is why the count is not taken from the state
            MemoryInfo lying = new MemoryInfo { MemoryUsed = -500_000_000 };

            Assert.DoesNotThrow(() => lying.UseMemory(100_000_000), "the limit is only as good as the count");
        }

        [Test]
        public void AMemoryCountAboveTheLimitIsClamped()
        {
            CompiledScript script = Compile(Recursive);
            RuntimeState read = RoundTrip(FinishedState(script));
            read.MemInfo.MemoryUsed = int.MaxValue;

            Assert.That(RuntimeStateValidator.Check(script, read), Is.Null);
            Assert.That(read.MemInfo.MemoryUsed, Is.EqualTo(MemoryInfo.MAX_MEMORY));
        }

        [Test]
        public void AStateThatHoldsMoreThanAScriptMayIsRefused()
        {
            Assert.That(Reason(s => s.Globals[1] = new string('x', MemoryInfo.MAX_MEMORY)), Does.Contain("more than a script may"));
        }

        // ---- reading a state does not allocate what it says -----------------------------------------------------------------------------

        [Test]
        public void AFrameThatNamesAHugeNumberOfLocalsAllocatesOnlyTheLocalsItCarries()
        {
            CompiledScript script = Compile(Recursive);
            SerializedRuntimeState serialized = SerializedRuntimeState.FromRuntimeState(StateInsideCalls(script, 3));
            foreach (SerializedStackFrame frame in serialized.Calls)
            {
                frame.FunctionInfo = new FunctionInfo { Name = frame.FunctionInfo.Name, Address = frame.FunctionInfo.Address, NumberOfArguments = 0, NumberOfLocals = 5_000_000 };
            }
            serialized.TopFrame = null;

            long before = GC.GetAllocatedBytesForCurrentThread();
            RuntimeState read = serialized.ToRuntimeState();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.That(read.Calls.Count, Is.EqualTo(3));
            Assert.That(allocated, Is.LessThan(2_000_000), "three frames of 5,000,000 locals would have been 120 MB");
            Assert.That(RuntimeStateValidator.Check(script, read), Is.Not.Null, "and the state is refused: those frames' locals are not their functions'");
        }

        [Test]
        public void AFrameWithNoFunctionIsASerializationErrorNotANullReference()
        {
            SerializedStackFrame frame = new SerializedStackFrame { FunctionInfo = null, Locals = new SerializedLSLPrimitive[0] };

            Assert.Throws<SerializationException>(() => frame.ToStackFrame());
        }

        // ---- what the VM does not guard, and so what the check is for ----------------------------------------------------------------

        [Test]
        public void TheVmItselfThrowsAnIndexErrorNotAVmExceptionForAScriptStateItDoesNotHave()
        {
            // The scheduler finds a handler for every event it posts, by the script's current state, and catches only VMException around starting one: this is what it would meet (and an
            // exception that leaves the scheduler's loop disables the script engine of the region). Arguments beyond a handler's locals fail the same way in a release build
            // (DoEvent asserts the count in a debug build).
            CompiledScript script = Compile(Recursive);

            Assert.Throws<IndexOutOfRangeException>(() => script.FindEvent(99, (int)SupportedEventList.Events.TIMER));
        }
    }
}
