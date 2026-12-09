using System;
using System.Collections.Generic;
using Halcyon.Phlox.Util;

namespace Halcyon.Phlox.VM
{
    /// <summary>
    /// Checks a runtime state that was read from somewhere other than this VM (the state that crosses with an object, from another region) against the script it is about to run on (review of
    /// handoff brief 64b, item 10). The interpreter trusts its state: an instruction pointer past the code, a call frame that names no function of the script, a state number the script does not
    /// have, a queued event with the wrong number of arguments or a memory count that is not what the script holds throw exceptions the execution scheduler does not catch outside a tick (it catches
    /// only <see cref="VMException"/> there), and an exception that leaves the scheduler disables the script engine of the whole region; and a memory count that lies lets a script hold more than
    /// <see cref="MemoryInfo.MAX_MEMORY"/>. A state that fails any check is not used: the script starts as a new one (its state entry runs), as if the state had not been saved.
    /// <para>
    /// The checks accept every state this VM writes (the tests round-trip states from running scripts), and where the VM's own accounting can differ from a recount they keep the larger count:
    /// <see cref="Check"/> raises the memory count to what the state holds and never lowers it.
    /// </para>
    /// </summary>
    public static class RuntimeStateValidator
    {
        /// <summary>The most call frames a state may hold: a frame costs <see cref="StackFrame.MemSize"/> of the memory a script has, so more cannot have been pushed.</summary>
        public const int MaxFrames = MemoryInfo.MAX_MEMORY / StackFrame.MemSize + 1;

        /// <summary>The most values on the operand stack (every value costs at least a byte of the memory a script has, in practice four).</summary>
        public const int MaxOperands = MemoryInfo.MAX_MEMORY;

        /// <summary>The most queued events a state may hold: the queue stops at <see cref="RuntimeState.MAX_EVENT_QUEUE_SIZE"/> except for the events that may overflow it (timer, state entry and exit, rez).</summary>
        public const int MaxQueuedEvents = RuntimeState.MAX_EVENT_QUEUE_SIZE * 16;

        /// <summary>The most active listens a state may hold (LSL allows 65).</summary>
        public const int MaxListens = 1024;

        /// <summary>
        /// Null when the state can run on the script, else the reason (for the log). On success the state's memory count is set to at least what the state holds (and at most the script's limit), so
        /// that what a state says about its memory is never what limits it.
        /// </summary>
        public static string Check(CompiledScript script, RuntimeState state)
        {
            if (script == null || state == null)
                return "there is no script or no state";

            byte[] code = script.ByteCode ?? Array.Empty<byte>();
            if (state.IP < 0 || state.IP > code.Length)
                return "the instruction pointer is outside the code";

            int states = script.StateEvents == null ? 0 : script.StateEvents.Length;
            if (state.LSLState < 0 || state.LSLState >= states)
                return "the script state is not one the script has";

            if (state.Globals == null || state.Globals.Length != script.NumGlobals)
                return "the globals are not the script's";

            if (!Enum.IsDefined(typeof(RuntimeState.Status), state.RunState))
                return "the run state is not known";

            if (state.Operands == null || state.Operands.Count > MaxOperands)
                return "the operand stack is out of range";

            string problem = CheckFrames(script, state, code.Length);
            if (problem != null)
                return problem;

            problem = CheckEvents(script, state);
            if (problem != null)
                return problem;

            if (state.ActiveListens != null && state.ActiveListens.Count > MaxListens)
                return "there are too many listens";

            if (state.MemInfo == null)
                return "there is no memory count";

            long held = script.CalcBaseMemorySize() + (long)MemoryCalc.CalcSizeOf(state.Globals) + MemoryCalc.CalcSizeOf(state.Operands);
            foreach (StackFrame frame in state.Calls)
                held += (long)MemoryCalc.CalcSizeOf(frame.Locals) + StackFrame.MemSize;

            if (held > MemoryInfo.MAX_MEMORY)
                return "the state holds more than a script may";

            state.MemInfo.MemoryUsed = (int)Math.Min(Math.Max((long)state.MemInfo.MemoryUsed, held), MemoryInfo.MAX_MEMORY);
            return null;
        }

        private static string CheckFrames(CompiledScript script, RuntimeState state, int codeLength)
        {
            if (state.Calls == null || state.Calls.Count > MaxFrames)
                return "the call stack is out of range";

            foreach (StackFrame frame in state.Calls)
            {
                if (frame == null || frame.FunctionInfo == null || frame.Locals == null)
                    return "a call frame is incomplete";
                if (frame.ReturnAddress < 0 || frame.ReturnAddress > codeLength)
                    return "a call frame returns outside the code";
                if ((long)frame.FunctionInfo.NumberOfArguments + frame.FunctionInfo.NumberOfLocals != frame.Locals.Length)
                    return "a call frame's locals are not its function's";
                if (!NamesAFunctionOfTheScript(script, frame.FunctionInfo))
                    return "a call frame names a function the script does not have";
            }

            if (state.Calls.Count == 0 ? state.TopFrame != null : !ReferenceEquals(state.TopFrame, state.Calls.Peek()))
                return "the top frame is not the top of the call stack";

            return null;
        }

        private static bool NamesAFunctionOfTheScript(CompiledScript script, FunctionInfo function)
        {
            if (script.ConstPool != null)
            {
                foreach (object constant in script.ConstPool)
                {
                    if (constant is FunctionInfo known && Same(known.Address, known.NumberOfArguments, known.NumberOfLocals, function))
                        return true;
                }
            }

            if (script.StateEvents != null)
            {
                foreach (EventInfo[] events in script.StateEvents)
                {
                    if (events == null)
                        continue;
                    foreach (EventInfo known in events)
                    {
                        if (Same(known.Address, known.NumberOfArguments, known.NumberOfLocals, function))
                            return true;
                    }
                }
            }

            return false;
        }

        private static bool Same(int address, int arguments, int locals, FunctionInfo function)
        {
            return address == function.Address && arguments == function.NumberOfArguments && locals == function.NumberOfLocals;
        }

        private static string CheckEvents(CompiledScript script, RuntimeState state)
        {
            if (state.EventQueue == null || state.EventQueue.Count > MaxQueuedEvents)
                return "the event queue is out of range";

            foreach (PostedEvent queued in state.EventQueue)
            {
                string problem = CheckEvent(script, queued);
                if (problem != null)
                    return problem;
            }

            if (state.RunningEvent != null)
                return CheckEvent(script, state.RunningEvent);

            return null;
        }

        /// <summary>
        /// A queued event is started with its arguments as the locals of the handler's frame, and a handler is found by state and event type: a transition to a state the script does not have, no
        /// argument list, or a list that does not have as many values as a handler takes (in any state that has one) is a state this VM did not write.
        /// </summary>
        private static string CheckEvent(CompiledScript script, PostedEvent queued)
        {
            if (queued == null || queued.Args == null)
                return "a queued event has no arguments";

            if (queued.TransitionToState != PostedEvent.NO_TRANSITION && (queued.TransitionToState < 0 || queued.TransitionToState >= script.StateEvents.Length))
                return "a queued event moves the script to a state it does not have";

            GameControlSnapshot snapshot = queued.GameControl;
            if (snapshot != null && (snapshot.Mode < 0 || snapshot.Mode > 255 || snapshot.ModeAxes == null || snapshot.ModeAxes.Length > GameControlSnapshot.MaxModeAxes))
                return "a queued event has a game control snapshot this VM did not write";

            for (int s = 0; s < script.StateEvents.Length; s++)
            {
                EventInfo handler = script.FindEvent(s, (int)queued.EventType);
                if (handler != null && handler.NumberOfArguments != queued.Args.Length)
                    return "a queued event does not have the arguments of its handler";
            }

            return null;
        }
    }
}
