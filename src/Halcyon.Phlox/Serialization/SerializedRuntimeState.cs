using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using ProtoBuf;

namespace Halcyon.Phlox.Serialization
{
    /// <summary>
    /// The state of a script as held on disk or on the wire
    /// </summary>
    [ProtoContract]
    public class SerializedRuntimeState
    {
        [ProtoMember(1, IsRequired=true)]
        public int IP;

        [ProtoMember(2, IsRequired = true)]
        public int LSLState;

        [ProtoMember(3)]
        public SerializedLSLPrimitive[] Globals;

        [ProtoMember(4)]
        public SerializedLSLPrimitive[] Operands;

        [ProtoMember(5)]
        public SerializedStackFrame[] Calls;

        [ProtoMember(6)]
        public SerializedStackFrame TopFrame;

        [ProtoMember(7)]
        public VM.MemoryInfo MemInfo;

        [ProtoMember(8)]
        public SerializedPostedEvent[] EventQueue;

        [ProtoMember(9, IsRequired = true)]
        public VM.RuntimeState.Status RunState;

        [ProtoMember(10)]
        public bool Enabled;

        [ProtoMember(11)]
        public DateTime NextWakeup;

        [ProtoMember(12)]
        public DateTime StateCapturedOn;

        [ProtoMember(13)]
        public DateTime TimerLastScheduledOn;

        [ProtoMember(14)]
        public int TimerInterval;

        [ProtoMember(15)]
        public SerializedPostedEvent RunningEvent;

        [ProtoMember(16)]
        public string PermsGranter;

        [ProtoMember(17)]
        public int GrantedPermsMask;

        [ProtoMember(18)]
        public Dictionary<int, VM.ActiveListen> ActiveListens;

        [ProtoMember(19)]
        public int StartParameter;

        [ProtoMember(20)]
        public Dictionary<int, SerializedLSLPrimitive[]> MiscAttributes;

        [ProtoMember(21)]
        public float TotalRuntime;

        /// <summary>
        /// The compiler-output version the script was running under when the state was captured (<c>PhloxConstants.CompilerOutputVersion</c>). An optional, additive field (ADR 0047 point 3): a
        /// state written before it existed reads as 0, which the loader takes as version 1; field numbers are never reused.
        /// </summary>
        [ProtoMember(22)]
        public int CompilerOutputVersion;

        /// <summary>
        /// For a state captured while the script was stopped for a crossing: the milliseconds it had been stopped when it was captured (0, and so not written, for any other state). An optional, additive
        /// field a previous minor ignores (handoff brief 109, ADR 0047 point 3; AGENTS.md rule 16: added in place, as nothing that carries it has been released). The region entered takes it from the
        /// time the sender says the script was stopped, to count the time after the capture only, which is what the timer's own clock has not counted.
        /// </summary>
        [ProtoMember(23)]
        public int StoppedAtCaptureMilliseconds;

        public SerializedRuntimeState()
        {
        }



        /// <summary>The state with the compiler-output version it was captured under (what every save in the engine uses: 0 means unstamped).</summary>
        public static SerializedRuntimeState FromRuntimeState(VM.RuntimeState state, int compilerOutputVersion)
        {
            SerializedRuntimeState serState = FromRuntimeState(state);
            serState.CompilerOutputVersion = compilerOutputVersion;
            return serState;
        }

        public static SerializedRuntimeState FromRuntimeState(VM.RuntimeState state)
        {
            SerializedRuntimeState serState = new SerializedRuntimeState();
            serState.IP = state.IP;
            serState.LSLState = state.LSLState;
            serState.Globals = SerializedLSLPrimitive.FromPrimitiveList(state.Globals);
            serState.Operands = SerializedLSLPrimitive.FromPrimitiveStack(state.Operands);



            serState.Calls = new SerializedStackFrame[state.Calls.Count];
            int i = 0;
            foreach (VM.StackFrame frame in state.Calls)
            {
                serState.Calls[i] = SerializedStackFrame.FromStackFrame(frame);
                i++;
            }

            serState.TopFrame = SerializedStackFrame.FromStackFrame(state.TopFrame);
            serState.MemInfo = state.MemInfo;

            serState.EventQueue = new SerializedPostedEvent[state.EventQueue.Count];
            i = 0;
            foreach (VM.PostedEvent evt in state.EventQueue)
            {
                serState.EventQueue[i] = SerializedPostedEvent.FromPostedEvent(evt);
                i++;
            }

            serState.RunState = state.RunState;
            serState.Enabled = state.GeneralEnable;

            UInt64 tickCountNow = Util.Clock.GetLongTickCount();
            serState.StateCapturedOn = DateTime.Now;

            //if the next wakeup is in the past, just filter it to be now equal to the state capture time
            //this prevents strange values from getting into the tickcounttodatetime calculation
            serState.NextWakeup = state.NextWakeup < tickCountNow ? serState.StateCapturedOn : Util.Clock.TickCountToDateTime(state.NextWakeup, tickCountNow);
            serState.TimerLastScheduledOn = Util.Clock.TickCountToDateTime(state.TimerLastScheduledOn, tickCountNow);

            serState.TimerInterval = state.TimerInterval;

            // A script stopped for a crossing records the instant it was stopped (the scheduler does, in StateCapturedOn); how long ago that was is the time already passed that the
            // timer's own wait (StateCapturedOn - TimerLastScheduledOn, taken at the capture) counts.
            if ((state.LocalDisable & VM.RuntimeState.LocalDisableFlag.CrossingWait) != 0 && state.StateCapturedOn != 0 && tickCountNow > state.StateCapturedOn)
                serState.StoppedAtCaptureMilliseconds = (int)Math.Min((UInt64)int.MaxValue, tickCountNow - state.StateCapturedOn);
            serState.RunningEvent = SerializedPostedEvent.FromPostedEvent(state.RunningEvent);
            serState.ActiveListens = new Dictionary<int, VM.ActiveListen>(state.ActiveListens);
            serState.StartParameter = state.StartParameter;

            serState.MiscAttributes = new Dictionary<int, SerializedLSLPrimitive[]>();
            foreach (KeyValuePair<int, object[]> kvp in state.MiscAttributes)
            {
                serState.MiscAttributes[kvp.Key] = SerializedLSLPrimitive.FromPrimitiveList(kvp.Value);
            }
        
            //calculate total runtime
            serState.TotalRuntime = state.TotalRuntime;

            return serState;
        }

        public VM.RuntimeState ToRuntimeState()
        {
            VM.RuntimeState state = new VM.RuntimeState();
            state.IP = this.IP;
            state.LSLState = this.LSLState;
            state.Globals = SerializedLSLPrimitive.ToPrimitiveList(this.Globals);
            state.Operands = SerializedLSLPrimitive.ToPrimitiveStack(this.Operands);

            if (this.Calls != null)
            {
                state.Calls = new Stack<VM.StackFrame>(this.Calls.Length);
                //calls is a stack, so again push them in reverse order
                for (int i = this.Calls.Length - 1; i >= 0; i--)
                {
                    state.Calls.Push(this.Calls[i].ToStackFrame());
                }
            }
            else
            {
                state.Calls = new Stack<VM.StackFrame>();
            }

            if (state.Calls.Count > 0)
            {
                //DO NOT USE THE SERIALIZED TOPFRAME HERE, IT IS A DIFFERENT REFERENCE THAN 
                //state.Calls.Peek!!!
                state.TopFrame = state.Calls.Peek();
            }
            else
            {
                state.TopFrame = null;
            }

            state.MemInfo = this.MemInfo;

            state.EventQueue = new LinkedList<VM.PostedEvent>();
            if (this.EventQueue != null)
            {
                foreach (SerializedPostedEvent evt in this.EventQueue)
                {
                    state.EventQueue.AddLast(evt.ToPostedEvent());
                }
            }

            state.RunState = this.RunState;
            state.GeneralEnable = this.Enabled;

            UInt64 currentTickCount = Util.Clock.GetLongTickCount();

            state.StateCapturedOn = currentTickCount;

            Int64 relativeNextWakeup = (Int64)currentTickCount + (Int64)(this.NextWakeup - this.StateCapturedOn).TotalMilliseconds;
            if (relativeNextWakeup < 0) relativeNextWakeup = 0;

            state.NextWakeup = (UInt64)relativeNextWakeup;

            Int64 relativeTimerLastScheduledOn = (Int64)currentTickCount + (Int64)(this.TimerLastScheduledOn - this.StateCapturedOn).TotalMilliseconds;
            if (relativeTimerLastScheduledOn < 0) relativeTimerLastScheduledOn = 0;

            state.TimerLastScheduledOn = (UInt64)relativeTimerLastScheduledOn;
            state.TimerInterval = this.TimerInterval;
            state.StoppedAtCaptureMilliseconds = this.StoppedAtCaptureMilliseconds;

            if (this.RunningEvent != null)
            {
                state.RunningEvent = this.RunningEvent.ToPostedEvent();
            }

            if (this.ActiveListens != null)
            {
                state.ActiveListens = this.ActiveListens;
            }
            else
            {
                state.ActiveListens = new Dictionary<int, VM.ActiveListen>();
            }

            state.StartParameter = this.StartParameter;

            state.MiscAttributes = new Dictionary<int,object[]>();
            if (this.MiscAttributes != null)
            {
                foreach (KeyValuePair<int, SerializedLSLPrimitive[]> kvp in MiscAttributes)
                {
                    state.MiscAttributes[kvp.Key] = SerializedLSLPrimitive.ToPrimitiveList(kvp.Value);
                }
            }

            state.OtherRuntime = TotalRuntime;
            state.CompilerOutputVersion = this.CompilerOutputVersion;
            state.StartTimeOnSimulator = Util.Clock.GetLongTickCount();

            return state;
        }
    }
}
