/*
 * Copyright (c) 2015, InWorldz Halcyon Developers
 * All rights reserved.
 * 
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 * 
 *   * Redistributions of source code must retain the above copyright notice, this
 *     list of conditions and the following disclaimer.
 * 
 *   * Redistributions in binary form must reproduce the above copyright notice,
 *     this list of conditions and the following disclaimer in the documentation
 *     and/or other materials provided with the distribution.
 * 
 *   * Neither the name of halcyon nor the names of its
 *     contributors may be used to endorse or promote products derived from
 *     this software without specific prior written permission.
 * 
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
 * FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
 * DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
 * CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
 * OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using log4net;
using System.Reflection;

using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using System.IO;

namespace Halcyon.Scripting
{
    /// <summary>
    /// Schedules the execution of all the scripts running in a simulator
    /// </summary>
    internal class ExecutionScheduler
    {
        private static readonly ILog _log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// How many script Tick() operations total to run vs other duties such as loading
        /// </summary>
        private const int INSTRUCTION_FREQUENCY = 48;

        /// <summary>
        /// How many instructions to run for each script, this is to try and amortize the 
        /// cost of other duties the engine has to perform such as state saves
        /// </summary>
        private const int SCRIPT_TIMESLICE = 8;


        /// <summary>
        /// Holds a list of all scripts regardless of their run state
        /// </summary>
        private Dictionary<UUID, Halcyon.Phlox.VM.Interpreter> _allScripts = new Dictionary<UUID, Halcyon.Phlox.VM.Interpreter>();

        /// <summary>
        /// The scripts a state snapshot for a derez has taken out of the run queue and not yet put back. A derez stop changes none of the script's flags (the script is not disabled, it is only no longer
        /// scheduled), so this is the one record of it: only a script in it is started again when the derez is undone (<see cref="EnableDisableFlag.DerezEnable"/>), and one that was never stopped
        /// is left alone (queueing it twice would fail).
        /// </summary>
        private readonly HashSet<UUID> _derezStopped = new HashSet<UUID>();


        /// <summary>
        /// Scripts that are ready to run now
        /// </summary>
        private LinkedList<Halcyon.Phlox.VM.Interpreter> _runQueue = new LinkedList<Halcyon.Phlox.VM.Interpreter>();

        /// <summary>
        /// The next script that will run
        /// </summary>
        private LinkedListNode<Halcyon.Phlox.VM.Interpreter> _nextScheduledScript;

        /// <summary>
        /// An index to running scripts for fast removal
        /// </summary>
        private Dictionary<UUID, LinkedListNode<Halcyon.Phlox.VM.Interpreter>> _runningScriptsIndex
            = new Dictionary<UUID, LinkedListNode<Halcyon.Phlox.VM.Interpreter>>();


        private struct SleepingScript : IComparable<SleepingScript>
        {
            public UUID ItemId;
            public UInt64 ReadyOn;

            /// <summary>
            /// The event to post when the script wakes up
            /// </summary>
            public enum WakingEvent
            {
                /// <summary>
                /// Do not post any event
                /// </summary>
                None,

                /// <summary>
                /// Post a new timer event
                /// </summary>
                Timer,

                /// <summary>
                /// Post a touch event with the information from the current state
                /// </summary>
                Touch
            }

            public WakingEvent EventToPost;

            #region IComparable<SleepingScript> Members

            public int CompareTo(SleepingScript other)
            {
                if (ReadyOn < other.ReadyOn)
                {
                    return -1;
                }
                else if (ReadyOn > other.ReadyOn)
                {
                    return 1;
                }
                else
                {
                    return 0;
                }
            }

            #endregion
        }

        /// <summary>
        /// A list of all scripts that are currently sleeping sorted by wakeup time asc
        /// </summary>
        private C5.IntervalHeap<SleepingScript> _sleepingScripts = new C5.IntervalHeap<SleepingScript>();

        /// <summary>
        /// Priority queue handles for each script in a sleep state waiting on a timer
        /// </summary>
        private Dictionary<UUID, C5.IPriorityQueueHandle<SleepingScript>> _timerSleepHandles
            = new Dictionary<UUID,C5.IPriorityQueueHandle<SleepingScript>>();

        /// <summary>
        /// Priority queue handles of all scripts sleeping due to a script sleep
        /// </summary>
        private Dictionary<UUID, C5.IPriorityQueueHandle<SleepingScript>> _stdSleepHandles
            = new Dictionary<UUID, C5.IPriorityQueueHandle<SleepingScript>>();

        /// <summary>
        /// Priority queue handles of all scripts sleeping due to a touch delay
        /// </summary>
        private Dictionary<UUID, C5.IPriorityQueueHandle<SleepingScript>> _touchSleepHandles
            = new Dictionary<UUID, C5.IPriorityQueueHandle<SleepingScript>>();

        /// <summary>
        /// Pending request for state data
        /// </summary>
        private Queue<StateDataRequest> _stateDataRequest = new Queue<StateDataRequest>();

        private struct PendingEvent
        {
            public UUID ItemId;
            public Halcyon.Phlox.VM.PostedEvent EventInfo;

            /// <summary>The event answers a request of the script (a reply: http_response, dataserver): when the script is not here it is not kept for a script that may be loaded later, as other events are.</summary>
            public bool NoDefer;

            /// <summary>The event came from another region (what reached the script there after its state was captured): a drop of it is told at debug level.</summary>
            public bool Forwarded;
        }

        /// <summary>
        /// Pending events that need to be posted or added to the event queue
        /// </summary>
        private Queue<PendingEvent> _pendingEvents = new Queue<PendingEvent>();

        /// <summary>
        /// Pending requests for script information
        /// </summary>
        private Queue<ScriptInfoRequest> _infoRequests = new Queue<ScriptInfoRequest>();

        private struct PendingEnableDisable
        {
            public UUID ItemId;
            public EnableDisableFlag Flag;
        }

        /// <summary>
        /// Scripts waiting to be enabled or disabled
        /// </summary>
        private Queue<PendingEnableDisable> _pendingEnableDisableRequests = new Queue<PendingEnableDisable>();

        /// <summary>
        /// Scripts waiting to be reset
        /// </summary>
        private Queue<UUID> _pendingScriptResets = new Queue<UUID>();

        private struct SyscallReturn
        {
            public UUID ItemId;
            public object ReturnValue;
            public int Delay;
        }

        /// <summary>
        /// Returns from a long syscall waiting to be processed
        /// </summary>
        private Queue<SyscallReturn> _pendingSyscallReturns = new Queue<SyscallReturn>();

        /// <summary>
        /// Call to signal the master scheduler when work arrives
        /// </summary>
        WorkArrivedDelegate _workArrived;

        /// <summary>
        /// Reverse pointer to the engine this scheduler is running on
        /// </summary>
        EngineInterface _engine;

        /// <summary>
        /// For llListen message queueing and delivery
        /// </summary>
        IWorldComm _worldComm;

        /// <summary>
        /// Holds events from scripts that are not yet available
        /// </summary>
        DeferredEventManager _deferredEvents = new DeferredEventManager();

        /// <summary>
        /// Manages the saving and retrieval of state data for the region
        /// </summary>
        StateManager _stateManager;
        public StateManager StateManager
        {
            get
            {
                return _stateManager;
            }

            set
            {
                _stateManager = value;
            }
        }

        /// <summary>
        /// Scripts that need notification of a sim crossed avatar's readyness
        /// Tuple[ScriptId, UserId] 
        /// </summary>
        private List<Tuple<UUID, UUID>> _scriptsAwaitingDeferredEvents = new List<Tuple<UUID,UUID>>();

        /// <summary>
        /// Touch information updates waiting to be passed to their host scripts in applicable
        /// </summary>
        private Dictionary<UUID, Halcyon.Phlox.VM.DetectVariables[]> _pendingTouchInfoUpdates = new Dictionary<UUID,Halcyon.Phlox.VM.DetectVariables[]>();

        /// <summary>
        /// Threadpool to service async calls
        /// </summary>
        private WorkPool _asyncCallPool;

        /// <summary>
        /// State data requests that were stalled by a syscall awaiting completion
        /// </summary>
        private Dictionary<UUID, List<StateDataRequest>> _stateRequestsWaitingOnSyscall = new Dictionary<UUID, List<StateDataRequest>>();

        private readonly TimeSpan SYSCALL_TIMEOUT = TimeSpan.FromMinutes(10);

        private DateTime _lastSyscallCleanupCheck = DateTime.Now;

        public bool TraceExecution { get; set; }

        /// <summary>The time this region's scripts have run, which every time slice adds to (null for a scheduler no region owns, in a test).</summary>
        internal RegionScriptTime ScriptTime { get; set; }

        private Queue<PendingCommand> _pendingCommands = new Queue<PendingCommand>();



        public ExecutionScheduler(WorkArrivedDelegate workArrived, EngineInterface engine, IWorldComm worldComm)
        {
            TraceExecution = false;

            _asyncCallPool = new WorkPool("Phlox Async", 6, 60 * 1000, 0);

            _workArrived = workArrived;
            _engine = engine;
            _worldComm = worldComm;
        }

        /// <summary>
        /// Posts a new event to a script
        /// </summary>
        /// <param name="itemId"></param>
        /// <param name="eventInfo"></param>
        /// <summary>The floors <c>llMinEventDelay</c> set: only a script that asked for one has an entry.</summary>
        private readonly EventDelayGate _eventDelays = new EventDelayGate(() => (long)Halcyon.Framework.Util.GetLongTickCount());

        /// <summary>llMinEventDelay: a floor, in seconds, on how often this script's events are handled; 0 takes it away.</summary>
        public void SetMinEventDelay(UUID itemId, double seconds)
        {
            _eventDelays.Set(itemId, seconds);
        }

        /// <summary>
        /// The newest <c>game_control</c> state the <c>llMinEventDelay</c> floor kept back, for each script and avatar (ADR scripting/0009 point 4). The event fires on change only and the viewer's resends of an unchanged
        /// state post nothing, so a state the floor dropped would never be sent again and the script would drive on the one before. It is delivered when the floor allows, replaced by a newer state meanwhile, and dropped with the script.
        /// Used on the scheduler's event thread; the lock is for the thread that unloads or resets a script.
        /// </summary>
        private readonly Dictionary<KeyValuePair<UUID, string>, PendingEvent> _heldGameControl = new Dictionary<KeyValuePair<UUID, string>, PendingEvent>();

        private static KeyValuePair<UUID, string> HeldKey(UUID itemId, Halcyon.Phlox.VM.PostedEvent evt)
        {
            string avatar = evt.Args != null && evt.Args.Length > 0 ? evt.Args[0] as string : null;
            return new KeyValuePair<UUID, string>(itemId, (avatar ?? string.Empty).ToLowerInvariant());
        }

        private void HoldGameControl(PendingEvent pending)
        {
            lock (_heldGameControl)
                _heldGameControl[HeldKey(pending.ItemId, pending.EventInfo)] = pending;
        }

        private void DropHeldGameControl(UUID itemId, Halcyon.Phlox.VM.PostedEvent admitted)
        {
            lock (_heldGameControl)
            {
                if (_heldGameControl.Count > 0)
                    _heldGameControl.Remove(HeldKey(itemId, admitted));
            }
        }

        private void DropHeldGameControl(UUID itemId)
        {
            lock (_heldGameControl)
            {
                if (_heldGameControl.Count == 0)
                    return;
                foreach (KeyValuePair<UUID, string> key in _heldGameControl.Keys.Where(k => k.Key == itemId).ToList())
                    _heldGameControl.Remove(key);
            }
        }

        /// <summary>The held states whose script may take an event now (its floor has passed or was taken away), in no particular order; they leave the store.</summary>
        private List<PendingEvent> TakeDueGameControl()
        {
            lock (_heldGameControl)
            {
                if (_heldGameControl.Count == 0)
                    return null;
                List<PendingEvent> due = null;
                foreach (KeyValuePair<KeyValuePair<UUID, string>, PendingEvent> held in _heldGameControl.ToList())
                {
                    if (_eventDelays.RemainingMs(held.Key.Key) > 0)
                        continue;
                    (due ?? (due = new List<PendingEvent>())).Add(held.Value);
                    _heldGameControl.Remove(held.Key);
                }
                return due;
            }
        }

        /// <summary>When the next held state is due, on the tick clock the master scheduler sleeps by; the maximum when none is held.</summary>
        private UInt64 NextHeldGameControlDue()
        {
            lock (_heldGameControl)
            {
                if (_heldGameControl.Count == 0)
                    return UInt64.MaxValue;
                long soonest = _heldGameControl.Keys.Select(k => _eventDelays.RemainingMs(k.Key)).Min();
                return Halcyon.Framework.Util.GetLongTickCount() + (UInt64)Math.Max(1L, soonest);
            }
        }

        public void PostEvent(UUID itemId, Halcyon.Phlox.VM.PostedEvent eventInfo, bool noDefer = false, bool forwarded = false)
        {
            lock (_pendingEvents)
            {
                _pendingEvents.Enqueue(new PendingEvent { ItemId = itemId, EventInfo = eventInfo, NoDefer = noDefer, Forwarded = forwarded });
            }

            _workArrived();
        }
        
        private void PerformAsyncCall(Halcyon.Phlox.Glue.SyscallShim.LongRunSyscallDelegate syscallDelegate)
        {
            //Halcyon.Framework.Util.FireAndForget(delegate(object obj) { syscallDelegate(); });
            _asyncCallPool.Queue(
                delegate() 
                {
                    try
                    {
                        syscallDelegate();
                    }
                    catch (Exception e)
                    {
                        _log.ErrorFormat("[Phlox]: Exception thrown from async syscall: {0}", e);
                    }
                }
                );
        }

        internal void FinishedLoading(LoadUnloadRequest loadRequest, Halcyon.Phlox.VM.CompiledScript script, Halcyon.Phlox.VM.RuntimeState state)
        {
            if (_allScripts.ContainsKey(loadRequest.ItemId))
            {
                _log.ErrorFormat("[Phlox]: Refusing to load item {0}, it is already running", loadRequest.ItemId);
                return;
            }

            if (loadRequest.Prim == null)
            {
                _log.ErrorFormat("[Phlox]: Refusing to load item {0}, prim was not found", loadRequest.ItemId);
                return;
            }

            Halcyon.Phlox.VM.Interpreter interp = null;
            Halcyon.Phlox.Glue.SyscallShim shim = new Halcyon.Phlox.Glue.SyscallShim(this.PerformAsyncCall);
            LSLSystemAPI sysApi = new LSLSystemAPI(_engine, loadRequest.Prim, loadRequest.Prim.LocalId, loadRequest.ItemId);
            shim.SystemAPI = sysApi;

            try
            {
                if (state != null)
                {
                    interp = new Halcyon.Phlox.VM.Interpreter(script, state, shim);
                    interp.ItemId = loadRequest.ItemId;
                    shim.Interpreter = interp;
                    sysApi.Script = interp;
                }
                else
                {
                    interp = new Halcyon.Phlox.VM.Interpreter(script, shim);
                    interp.ItemId = loadRequest.ItemId;
                    shim.Interpreter = interp;
                    sysApi.Script = interp;

                    //no state means we need to fire state entry
                    interp.ScriptState.RunState = Halcyon.Phlox.VM.RuntimeState.Status.Running;
                    sysApi.OnScriptReset();    // there is no state, initialize LSL (reset) as a new script (e.g. runtime perms)
                    this.PostStateEntryOnLoad(interp, loadRequest.StartGlobalDisabled);
                }
            }
            catch (Halcyon.Phlox.VM.VMException e)
            {
                //an out of memory exception can be thrown here from loading the script
                //bytecode
                _log.ErrorFormat("[Phlox]: Error while starting script {0}, asset {1}: {2}", loadRequest.ItemId, script.AssetId, e);
                return;
            }

            //for debugging will output a trace file
            if (TraceExecution)
            {
                interp.TraceExecution = true;
            }



            //hook up to state changes
            interp.OnStateChg += new Halcyon.Phlox.VM.Interpreter.StateChgDelegate(interp_OnStateChg);

            if (loadRequest.StartParam.HasValue)
            {
                interp.ScriptState.StartParameter = loadRequest.StartParam.Value; // for llGetStartParameter()
            }

            // What the load raises for the script goes ahead of anything that reached the script while it was loading (a forwarded event that came during a compile waits in the pending events): the order is the
            // state's queue, these, the events that were deferred for the script, and then what reached it meanwhile.
            List<Halcyon.Phlox.VM.PostedEvent> loadEvents = new List<Halcyon.Phlox.VM.PostedEvent>();

            if (loadRequest.PostOnRez)
            {
                loadEvents.Add(new Halcyon.Phlox.VM.PostedEvent { EventType = Halcyon.Phlox.Types.SupportedEventList.Events.ON_REZ, Args = new object[] { interp.ScriptState.StartParameter } });
            }

            interp.SetScriptEventFlags();

            //Send the CHANGED_REGION_START if the script supports it and it is requested
            if (loadRequest.ChangedRegionStart &&
                interp.Script.FindEvent(interp.ScriptState.LSLState, (int)Halcyon.Phlox.Types.SupportedEventList.Events.CHANGED) != null)
            {
                const int CHANGED_REGION_START = 0x400;
                loadEvents.Add(
                    new Halcyon.Phlox.VM.PostedEvent { 
                        EventType = Halcyon.Phlox.Types.SupportedEventList.Events.CHANGED, 
                        Args = new object[] { CHANGED_REGION_START } });
            }

            _allScripts.Add(interp.ItemId, interp);
            NoteLoaded(loadRequest.Prim.LocalId, interp.ItemId);

            // a grant of the game controller kept in the item's own record: the region's module learns of the script again (ADR scripting/0009 point 8)
            sysApi.NoteGameControlHeldAtLoad();

            //the script is here: what reaches it is its own, not to be sent on to where it was
            Forwarder?.Remove(interp.ItemId);

            //if this script is loaded disabled, set the flag for parcel disable
            if (loadRequest.StartLocalDisabled && !loadRequest.Prim.ParentGroup.HasAvatarControls)
            {
                interp.ScriptState.LocalDisable |= Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.Parcel;
                _log.InfoFormat("[Phlox]: Script {0}, asset {1} disabled on load (parcel scripts disabled)", loadRequest.ItemId, script.AssetId);
            }

            if (loadRequest.StartGlobalDisabled)
            {
                DisableOnLoad(interp);
            }

            // We may have altered the ScriptState flags above. Do this again to update the flags.
            interp.SetScriptEventFlags();

            this.InjectScript(interp, loadRequest.FromCrossing, MillisecondsStoppedAfterCapture(loadRequest.ScriptsStopped, interp.ScriptState.StoppedAtCaptureMilliseconds, System.Diagnostics.Stopwatch.GetTimestamp()));
            this.InjectDeferredEvents(interp, loadEvents);
            this.PostEventsFirst(interp.ItemId, loadEvents);

            if (loadRequest.FromCrossing && _log.IsDebugEnabled)
            {
                // A crossed script is running (docs/crossings.md): the time from its start being asked for, when the avatar's attachments or the object were put into the region,
                // to here, which is its asset being read and compiled and its state set up. The item's id and the number only.
                _log.DebugFormat(System.Globalization.CultureInfo.InvariantCulture, "[CROSSING]: {0} script running {1:0.0} ms after its start was requested (at {2})",
                    loadRequest.ItemId, System.Diagnostics.Stopwatch.GetElapsedTime(loadRequest.QueuedTimestamp).TotalMilliseconds, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                lock (_crossedAwaitingFirstTimer)
                    _crossedAwaitingFirstTimer.Add(loadRequest.ItemId);
            }

            _workArrived();
        }

        /// <summary>
        /// The milliseconds a crossed script was stopped that its state's timer wait does not hold: what the sender says (from the script's stop to the message being written) plus the time this region
        /// took from the receipt to <paramref name="nowTimestamp"/>, less the part of the sender's time that had passed before the state was captured (<paramref name="stoppedAtCapture"/>: the timer's wait,
        /// taken at the capture, already counts that). 0 when the sender says nothing, which is how a crossing was before.
        /// </summary>
        internal static double MillisecondsStoppedAfterCapture(CrossingStop? stop, int stoppedAtCapture, long nowTimestamp)
        {
            if (stop == null)
                return 0;

            return Math.Max(0, stop.Value.MillisecondsAt(nowTimestamp) - stoppedAtCapture);
        }

        /// <summary>
        /// The state_entry of a script that has no state. A script that starts with its box off gets it in its own event queue, which is where the event loop puts it for
        /// a script that is off ("when a script is saved with the enabled checkbox off, we must allow state entry to get queued"): the state saved at once for such a script
        /// (<see cref="DisableOnLoad"/>) is asked for before the event loop has run, and a state saved without it would never run its state_entry after a restart.
        /// </summary>
        internal void PostStateEntryOnLoad(Halcyon.Phlox.VM.Interpreter interp, bool startsDisabled)
        {
            Halcyon.Phlox.VM.PostedEvent entry = new Halcyon.Phlox.VM.PostedEvent { EventType = Halcyon.Phlox.Types.SupportedEventList.Events.STATE_ENTRY, Args = new object[0] };
            if (startsDisabled)
                this.AddToScriptQueue(interp, entry);
            else
                this.PostEvent(interp.ItemId, entry);
        }

        /// <summary>
        /// A script that starts with its Running box off (the Shift-copy of a stopped script). The script is in <c>_allScripts</c> by now.
        /// </summary>
        internal void DisableOnLoad(Halcyon.Phlox.VM.Interpreter interp)
        {
            interp.ScriptState.GeneralEnable = false;
            _log.InfoFormat("[Phlox]: Script {0}, asset {1} disabled on load (global disable)", interp.ItemId, interp.Script.AssetId);

            // The script has no state of its own on disk (a copy has a new item id) and, being off, never executes to mark its state as changed: without this it
            // would start as a new script, and run, after the next restart (issue #69, the Shift-copy of a stopped script).
            _stateManager?.ScriptRunFlagChanged(interp);
        }

        /// <summary>
        /// Schedules events or puts the script into the proper runstate
        /// </summary>
        /// <param name="interp"></param>
        /// <param name="stoppedMilliseconds">For a script that crossed: the time it was stopped that its state's own wait has not counted (<see cref="MillisecondsStoppedAfterCapture"/>); 0 for any other.</param>
        private void InjectScript(Halcyon.Phlox.VM.Interpreter interp, bool fromCrossing, double stoppedMilliseconds = 0)
        {
            if (interp.ScriptState.Enabled)
            {
                switch (interp.ScriptState.RunState)
                {
                    case Halcyon.Phlox.VM.RuntimeState.Status.Running:
                        this.AddToRunQueue(interp);
                        break;

                    case Halcyon.Phlox.VM.RuntimeState.Status.Sleeping:
                        UInt64 readyOn = interp.ScriptState.NextWakeup;
                        this.SetAndTrackSleep(interp, readyOn);
                        break;

                    case Halcyon.Phlox.VM.RuntimeState.Status.Waiting:
                        //we were waiting, now we're injected.. do we have events?
                        //this can happen when events are posted to a script in crossing wait
                        while (interp.ScriptState.EventQueue.Count > 0)
                        {
                            Halcyon.Phlox.VM.PostedEvent nextEvent = interp.ScriptState.EventQueue.First.Value;
                            interp.ScriptState.EventQueue.RemoveFirst();

                            Halcyon.Phlox.VM.EventInfo eventCallInfo = this.DoStateTransitionAndFindEventHandler(nextEvent, interp);
                            if (eventCallInfo != null)
                            {
                                StartEvent(nextEvent, interp, eventCallInfo);
                                break; //break to run this event
                            }

                            nextEvent.MarkEnded();
                        }
                        break;
                }

                //check for an active timer and schedule a wakeup
                if (interp.ScriptState.TimerInterval > 0)
                {
                    //compare the time the state was captured on to the time the timer was scheduled
                    //subtract the difference from the sleeper and add a new wakeup
                    //
                    //a timer goes on running while the script is stopped for a crossing: the time from the capture to here, which the state's own wait
                    //cannot hold, is taken off too. A timer that fell due while the script was away fires once, at once, as an overdue timer does (the event is not queued again
                    //while one is queued, and the next wait is a whole interval from that event).
                    Int64 preSaveWaitAmount = (Int64)interp.ScriptState.StateCapturedOn - (Int64)interp.ScriptState.TimerLastScheduledOn;
                    Int64 remaining = (Int64)interp.ScriptState.TimerInterval - preSaveWaitAmount - (Int64)Math.Round(stoppedMilliseconds);
                    if (remaining < 0)
                        remaining = 0;
                    UInt64 readyOn = (UInt64)((Int64)Halcyon.Framework.Util.GetLongTickCount() + remaining);
                    this.SetAndTrackTimer(interp, readyOn, true);

                    if (fromCrossing && stoppedMilliseconds > 0 && _log.IsDebugEnabled)
                    {
                        // The item's id and numbers only.
                        _log.DebugFormat(System.Globalization.CultureInfo.InvariantCulture, "[CROSSING]: {0} timer of {1} ms kept {2:0.0} ms of the stop: {3} ms to its first event",
                            interp.ItemId, interp.ScriptState.TimerInterval, stoppedMilliseconds, remaining);
                    }
                }

                //this will reset listeners and other stored attributes
                interp.OnScriptInjected(fromCrossing);
            }
        }

        /// <summary>
        /// Puts events at the front of what is waiting to be posted, ahead of anything that reached the script (or any script) before: the events of a script's load and the events that were deferred for it were
        /// raised before what is pending now, which came while the script was being loaded (a compile on this thread leaves the pending events as they are).
        /// </summary>
        private void PostEventsFirst(UUID itemId, List<Halcyon.Phlox.VM.PostedEvent> events)
        {
            if (events.Count == 0)
                return;

            lock (_pendingEvents)
            {
                PendingEvent[] waiting = _pendingEvents.ToArray();
                _pendingEvents.Clear();
                foreach (Halcyon.Phlox.VM.PostedEvent evt in events)
                    _pendingEvents.Enqueue(new PendingEvent { ItemId = itemId, EventInfo = evt });
                foreach (PendingEvent pending in waiting)
                    _pendingEvents.Enqueue(pending);
            }

            _workArrived();
        }

        /// <summary>
        /// Takes the events that were sent before a script was loaded into <paramref name="postFirst"/> (to be posted ahead of what is pending), and applies the enables and disables that were kept for it.
        /// </summary>
        private void InjectDeferredEvents(Halcyon.Phlox.VM.Interpreter script, List<Halcyon.Phlox.VM.PostedEvent> postFirst)
        {
            DeferredEventManager.DefferredEvents deferredEvents = _deferredEvents.FindEvents(script.ItemId);
            if (deferredEvents != null)
            {
                foreach (Halcyon.Phlox.VM.PostedEvent evt in deferredEvents.EventList)
                {
                    postFirst.Add(evt);
                }

                foreach (EnableDisableFlag enableDisable in deferredEvents.EnableDisableList)
                {
                    this.EnableScript(script, enableDisable);
                }

                foreach (UUID avId in deferredEvents.GroupCrossedAvatarsReadyList)
                {
                    script.OnGroupCrossedAvatarReady(avId);
                }
            }
        }

        void interp_OnStateChg(Halcyon.Phlox.VM.Interpreter script, int newState)
        {
            //remove all pending timers and sleep waits
            UnregisterScriptFromNotifications(script);

            //immediate halt, clear callstack, clear event queue
            script.ScriptState.StateChangePrep();

            //post state change events
            //lock events so that these two are always one following the other
            lock (_pendingEvents)
            {
                this.PostEvent(script.ItemId, new Halcyon.Phlox.VM.PostedEvent { EventType = Halcyon.Phlox.Types.SupportedEventList.Events.STATE_EXIT, Args = new object[0] });
                
                this.PostEvent(script.ItemId, new Halcyon.Phlox.VM.PostedEvent
                {
                    EventType = Halcyon.Phlox.Types.SupportedEventList.Events.STATE_ENTRY,
                    Args = new object[0],
                    TransitionToState = newState
                });
            }
        }

        public void RequestStateData(StateDataRequest stateDataReq)
        {
            lock (_stateDataRequest)
            {
                _stateDataRequest.Enqueue(stateDataReq);
            }

            _workArrived();
        }

        /// <summary>For tests: whether the script is in the queue of scripts that run.</summary>
        internal bool IsQueuedToRun(UUID itemId)
        {
            return _runningScriptsIndex.ContainsKey(itemId);
        }

        /// <summary>For tests: the state requests waiting to be served.</summary>
        internal int PendingStateRequestCount
        {
            get
            {
                lock (_stateDataRequest)
                    return _stateDataRequest.Count;
            }
        }

        internal bool DoNextStateRequest()
        {
            StateDataRequest req;
            lock (_stateDataRequest)
            {
                if (_stateDataRequest.Count == 0)
                {
                    return false;
                }

                req = _stateDataRequest.Dequeue();
            }

            return PerformStateRequest(req);
        }

        private bool PerformStateRequest(StateDataRequest req)
        {
            bool triggerDataReady = true;

            try
            {
                //find the script and grab the state the caller is looking for
                Halcyon.Phlox.VM.Interpreter script = null;
                if (_allScripts.TryGetValue(req.ItemId, out script))
                {
                    //if the script is in a long syscall, we cant process it yet
                    //when the syscall returns we will handle it then 
                    if (script.ScriptState.RunState == Halcyon.Phlox.VM.RuntimeState.Status.Syscall)
                    {
                        List<StateDataRequest> existingRequests;

                        if (_stateRequestsWaitingOnSyscall.TryGetValue(req.ItemId, out existingRequests))
                        {
                            existingRequests.Add(req);
                        }
                        else
                        {
                            _stateRequestsWaitingOnSyscall.Add(req.ItemId, new List<StateDataRequest> { req });
                        }

                        triggerDataReady = false;
                        return true;
                    }


                    try
                    {
                        Halcyon.Phlox.Serialization.SerializedRuntimeState serState = Halcyon.Phlox.Serialization.SerializedRuntimeState.FromRuntimeState(script.ScriptState, PhloxConstants.CompilerOutputVersionOf(script.Script));

                        if (req.PreSerialize)
                        {
                            //the caller has requested that we serialize the data to a byte array
                            //this usually means the call is coming from a take request or a script
                            //crossing
                            using (MemoryStream serializedData = new MemoryStream())
                            {
                                ProtoBuf.Serializer.Serialize(serializedData, serState);
                                req.SerializedStateData = serializedData.ToArray();
                            }

                            //what the state holds of the script's event queue, so that what is queued after it can be told (see DoUnload)
                            // (only for a script that waits for its crossing, or is about to: a capture for a take or a copy leaves the script running, and its queue is not kept)
                            if (req.DisableScriptReason == StopScriptReason.Crossing || (script.ScriptState.LocalDisable & Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.CrossingWait) != 0 || CrossingWaitIsPending(req.ItemId))
                                _capturedEvents[req.ItemId] = new HashSet<Halcyon.Phlox.VM.PostedEvent>(script.ScriptState.EventQueue, ReferenceEqualityComparer.Instance);
                            else
                                _capturedEvents.Remove(req.ItemId);
                        }
                        else
                        {
                            //the more common case, state saves for region objects, doesnt need the byte array
                            req.RawStateData = serState;
                            req.CurrentLocalEnableState = script.ScriptState.LocalDisable;
                        }
                    }
                    catch (Halcyon.Phlox.Serialization.SerializationException e)
                    {
                        _log.ErrorFormat("[Phlox]: Unable to request state for {0} due to exception: {1}", script.ItemId, e);
                        req.RawStateData = null;
                        req.SerializedStateData = null;
                    }

                    //also the caller may have requested we also stop the script, this is only used for region
                    //crossing and is a special case currently. This is because crossing can not release controls
                    //but a disable of a controlled script should
                    if (req.DisableScriptReason != StopScriptReason.None)
                    {
                        if (req.DisableScriptReason == StopScriptReason.Crossing)
                            this.DisableScript(script, EnableDisableFlag.CrossingWaitDisable);
                        else
                            this.DisableScript(script, EnableDisableFlag.DerezDisable);
                    }
                }
            }
            finally
            {
                if (triggerDataReady)
                {
                    //in any case the waiter needs signaling as long as the request hasn't been deferred by a syscall
                    req.TriggerDataReady();
                }
            }


            return true;
        }

        private void SetAndTrackTimer(Halcyon.Phlox.VM.Interpreter script, UInt64 readyOn, bool fromStateRestore)
        {
            //reset the timer
            C5.IPriorityQueueHandle<SleepingScript> newHandle = null;
            _sleepingScripts.Add(ref newHandle,
                new SleepingScript
                {
                    ItemId = script.ItemId,
                    EventToPost = SleepingScript.WakingEvent.Timer,
                    ReadyOn = readyOn
                });

            _timerSleepHandles.Add(script.ItemId, newHandle);

            if (!fromStateRestore)
            {
                script.ScriptState.TimerLastScheduledOn = Halcyon.Framework.Util.GetLongTickCount();
            }

            //we've reset the timer, so we need to pull any events that were part
            //of the previous schedule
            script.ScriptState.RemovePendingTimerEvent();
        }

        private void SetAndTrackSleep(Halcyon.Phlox.VM.Interpreter script, UInt64 readyOn)
        {
            //set the sleep wakeup
            C5.IPriorityQueueHandle<SleepingScript> newHandle = null;
            _sleepingScripts.Add(ref newHandle,
                new SleepingScript
                {
                    ItemId = script.ItemId,
                    EventToPost = SleepingScript.WakingEvent.None,
                    ReadyOn = readyOn
                });

            _stdSleepHandles.Add(script.ItemId, newHandle);
            script.ScriptState.NextWakeup = readyOn;
        }

        private bool ProcessSyscallReturns()
        {
            List<SyscallReturn> returns;
            lock (_pendingSyscallReturns)
            {
                if (_pendingSyscallReturns.Count == 0)
                {
                    return false;
                }

                returns = new List<SyscallReturn>(_pendingSyscallReturns);
                _pendingSyscallReturns.Clear();
            }

            foreach (SyscallReturn ret in returns)
            {
                Halcyon.Phlox.VM.Interpreter script;

                if (_allScripts.TryGetValue(ret.ItemId, out script))
                {
                    //check if someone was waiting on this syscall to get state information
                    List<StateDataRequest> requests;
                    if (_stateRequestsWaitingOnSyscall.TryGetValue(ret.ItemId, out requests))
                    {
                        _stateRequestsWaitingOnSyscall.Remove(ret.ItemId);
                    }

                    if (script.ScriptState.RunState != Halcyon.Phlox.VM.RuntimeState.Status.Syscall)
                    {
                        //this script has been reset, post any requests and continue
                        if (requests != null)
                        {
                            foreach (StateDataRequest req in requests)
                            {
                                PerformStateRequest(req);
                            }
                        }

                        continue;
                    }

                    if (ret.ReturnValue != null)
                    {
                        script.ScriptState.Operands.Push(ret.ReturnValue);
                    }

                    if (ret.Delay == 0)
                    {
                        script.ScriptState.RunState = Halcyon.Phlox.VM.RuntimeState.Status.Running;
                        this.AddToRunQueue(script);
                    }
                    else
                    {
                        script.ScriptState.RunState = Halcyon.Phlox.VM.RuntimeState.Status.Sleeping;
                        script.ScriptState.NextWakeup = Halcyon.Framework.Util.GetLongTickCount() + (UInt64)ret.Delay;
                        this.SetAndTrackSleep(script, script.ScriptState.NextWakeup);
                    }

                    //finally see if we need to post and responses to state data requests
                    if (requests != null)
                    {
                        foreach (StateDataRequest req in requests)
                        {
                            PerformStateRequest(req);
                        }
                    }
                }
                else
                {
                    _log.ErrorFormat("[Phlox]: Syscall returned for script {0} but script was unloaded", ret.ItemId);
                }
            }

            //if it's been at least 10 minutes, check through the list of requests waiting on syscalls and clean it up
            if (DateTime.Now - _lastSyscallCleanupCheck > SYSCALL_TIMEOUT)
            {
                List<UUID> removals = new List<UUID>();
                foreach (KeyValuePair<UUID, List<StateDataRequest>> reqs in _stateRequestsWaitingOnSyscall)
                {
                    for (int i = reqs.Value.Count - 1; i >= 0; i--)
                    {
                        if (DateTime.Now - reqs.Value[i].TimeIssued >= SYSCALL_TIMEOUT)
                        {
                            reqs.Value.RemoveAt(i);
                        }
                    }

                    if (reqs.Value.Count == 0)
                    {
                        removals.Add(reqs.Key);
                    }
                }

                foreach (UUID id in removals)
                {
                    _stateRequestsWaitingOnSyscall.Remove(id);
                }

                _lastSyscallCleanupCheck = DateTime.Now;
            }
            

            return true;
        }

        public bool CheckForRunstateChange()
        {
            //most common case, the script is still running
            if (_nextScheduledScript.Value.ScriptState.RunState == Halcyon.Phlox.VM.RuntimeState.Status.Running)
            {
                return false;
            }

            switch (_nextScheduledScript.Value.ScriptState.RunState)
            {
                case Halcyon.Phlox.VM.RuntimeState.Status.Sleeping:
                    TransitionToSleep();
                    break;

                case Halcyon.Phlox.VM.RuntimeState.Status.Waiting:
                    TransitionToWait();
                    break;

                case Halcyon.Phlox.VM.RuntimeState.Status.Killed:
                    TransitionToKilled();
                    break;

                case Halcyon.Phlox.VM.RuntimeState.Status.Syscall:
                    TransitionToSyscall();
                    break;
            }

            return true;
        }

        private void TransitionToSyscall()
        {
            //for a syscall we wait for the syscall message to come in to reenable the script
            _runQueue.Remove(_nextScheduledScript);
            _runningScriptsIndex.Remove(_nextScheduledScript.Value.ItemId);
        }

        private void TransitionToKilled()
        {
            //the script did something bad and is being forcibly removed
            this.EndEvents(_nextScheduledScript.Value);
            _runningScriptsIndex.Remove(_nextScheduledScript.Value.ItemId);
            _runQueue.Remove(_nextScheduledScript);
        }

        private void TransitionToWait()
        {
            //this script has transitioned to a halt, if there are events, post them and leave this script
            //on the run queue. if there are no events, remove from the run queue. If we are returning 
            //from a sleep and the script still has an active timer, repost the sleep timeout
            Halcyon.Phlox.VM.Interpreter movedScript = _nextScheduledScript.Value;

            //if there was an event, it's finished now, unref it (and a host that waits for it is told)
            Halcyon.Phlox.VM.PostedEvent finished = movedScript.ScriptState.RunningEvent;
            movedScript.ScriptState.RunningEvent = null;
            finished?.MarkEnded();

            //look for an event on the queue that this script can service
            while (movedScript.ScriptState.EventQueue.Count > 0)
            {
                Halcyon.Phlox.VM.PostedEvent nextEvent = movedScript.ScriptState.EventQueue.First.Value;
                movedScript.ScriptState.EventQueue.RemoveFirst();

                Halcyon.Phlox.VM.EventInfo eventCallInfo = this.DoStateTransitionAndFindEventHandler(nextEvent, movedScript);
                this.CheckAndResetTouchWait(movedScript, nextEvent);

                if (eventCallInfo == null)
                    nextEvent.MarkEnded();   //nothing in this state takes it

                if (eventCallInfo != null)
                {
                    try
                    {
                        //we found an event to handle
                        //push the stack and reposition the instruction pointer
                        movedScript.ScriptState.DoEvent(eventCallInfo, nextEvent, nextEvent.Args);
                    }
                    catch (Halcyon.Phlox.VM.VMException e)
                    {
                        //an out of memory exception can be thrown here
                        _log.ErrorFormat("[Phlox]: Error while starting event for script {0}, asset {1}: {2}", movedScript.ItemId, movedScript.Script.AssetId, e);
                        nextEvent.MarkEnded();
                        TerminateScriptWithError(e, movedScript);

                        _runningScriptsIndex.Remove(_nextScheduledScript.Value.ItemId);
                        _runQueue.Remove(_nextScheduledScript);

                        return;
                    }

                    this.CheckAndResetTimerWait(movedScript, eventCallInfo);

                    //we have a good call, return here so the script is left on the run queue
                    return;
                }
            }

            _runningScriptsIndex.Remove(_nextScheduledScript.Value.ItemId);
            _runQueue.Remove(_nextScheduledScript);
            return;
        }

        /// <summary>
        /// This is called at the end of an event
        /// if this is a timer event and it's still enabled, repush it to the wait list
        /// but only if it wasn't reset from inside the timer event and only if the interval
        /// wasn't already expired while we were inside the timer which caused a timer event
        /// to be queued
        /// </summary>
        /// <param name="movedScript"></param>
        /// <param name="eventCallInfo"></param>
        private void CheckAndResetTimerWait(Halcyon.Phlox.VM.Interpreter movedScript, Halcyon.Phlox.VM.EventInfo eventCallInfo)
        {
            if (eventCallInfo.EventType == (int)Halcyon.Phlox.Types.SupportedEventList.Events.TIMER &&
                movedScript.ScriptState.TimerInterval > 0 &&
                !_timerSleepHandles.ContainsKey(movedScript.ItemId) &&
                !System.Linq.Enumerable.Any(movedScript.ScriptState.EventQueue, evt => evt.EventType == Halcyon.Phlox.Types.SupportedEventList.Events.TIMER))
            {
                this.ScriptSetTimer(movedScript);
            }
        }

        /// <summary>
        /// if this is a touch event and it's still enabled, repush it to the wait list.
        /// </summary>
        /// <param name="movedScript">The script</param>
        /// <param name="potentialNextEvent">The next event that could POTENTIALLY be run, the script does not necessarily have to have a handler for the event</param>
        private void CheckAndResetTouchWait(Halcyon.Phlox.VM.Interpreter movedScript, Halcyon.Phlox.VM.PostedEvent potentialNextEvent)
        {
            //if we got a touch start and this script supports it we should also start a repeat
            //of touch()
            if (potentialNextEvent.EventType == Halcyon.Phlox.Types.SupportedEventList.Events.TOUCH_START &&
                movedScript.Script.FindEvent(movedScript.ScriptState.LSLState, (int)Halcyon.Phlox.Types.SupportedEventList.Events.TOUCH) != null &&
                movedScript.ScriptState.TouchActive == false)
            {
                movedScript.ScriptState.TouchActive = true;
                movedScript.ScriptState.CurrentTouchDetectVars = potentialNextEvent.DetectVars;
                ResetTouchInterval(movedScript);
            } 
            else if (potentialNextEvent.EventType == Halcyon.Phlox.Types.SupportedEventList.Events.TOUCH_END &&
                movedScript.Script.FindEvent(movedScript.ScriptState.LSLState, (int)Halcyon.Phlox.Types.SupportedEventList.Events.TOUCH) != null &&
                movedScript.ScriptState.TouchActive == true)
            {
                movedScript.ScriptState.TouchActive = false;
                movedScript.ScriptState.CurrentTouchDetectVars = null;

                //also pull any pending touch activations (prevents an issue with touch reindexing)
                C5.IPriorityQueueHandle<SleepingScript> sleepHandle;
                if (_touchSleepHandles.TryGetValue(movedScript.ItemId, out sleepHandle))
                {
                    _touchSleepHandles.Remove(movedScript.ItemId);
                    _sleepingScripts.Delete(sleepHandle);
                }
            }
            else if (potentialNextEvent.EventType == Halcyon.Phlox.Types.SupportedEventList.Events.TOUCH &&
                movedScript.ScriptState.TouchActive)
            {
                potentialNextEvent.DetectVars = movedScript.ScriptState.CurrentTouchDetectVars;
                ResetTouchInterval(movedScript);
            }
        }

        private const UInt64 TOUCH_REPEAT_INTERVAL = 100;
        private void ResetTouchInterval(Halcyon.Phlox.VM.Interpreter movedScript)
        {
            // Touch can be queued at any point, so we make sure we dont already have one waiting
            // to ensure only one touch event on the queue at once
            if (!_touchSleepHandles.ContainsKey(movedScript.ItemId))
            {
                //reset the wait
                C5.IPriorityQueueHandle<SleepingScript> newHandle = null;
                _sleepingScripts.Add(ref newHandle,
                    new SleepingScript
                    {
                        ItemId = movedScript.ItemId,
                        EventToPost = SleepingScript.WakingEvent.Touch,
                        ReadyOn = Halcyon.Framework.Util.GetLongTickCount() + TOUCH_REPEAT_INTERVAL
                    });

                _touchSleepHandles.Add(movedScript.ItemId, newHandle);
            }
        }

        private void TransitionToSleep()
        {
            Halcyon.Phlox.VM.Interpreter movedScript = _nextScheduledScript.Value;
            _runQueue.Remove(_nextScheduledScript);
            _runningScriptsIndex.Remove(_nextScheduledScript.Value.ItemId);

            this.SetAndTrackSleep(movedScript, movedScript.ScriptState.NextWakeup);
        }

        private void CheckForRunnableSleepingScripts()
        {
            UInt64 now = Halcyon.Framework.Util.GetLongTickCount();

            while (_sleepingScripts.Count > 0)
            {
                SleepingScript sleeper = _sleepingScripts.FindMin();
                if (now >= sleeper.ReadyOn)
                {
                    _sleepingScripts.DeleteMin();

                    if (sleeper.EventToPost == SleepingScript.WakingEvent.None)
                    {
                        //remove the script sleep tracking
                        _stdSleepHandles.Remove(sleeper.ItemId);
                    }
                    else if (sleeper.EventToPost == SleepingScript.WakingEvent.Timer)
                    {
                        //remove the timer sleep
                        _timerSleepHandles.Remove(sleeper.ItemId);
                    }
                    else
                    {
                        //this is a touch sleep. remove that
                        _touchSleepHandles.Remove(sleeper.ItemId);
                    }

                    Halcyon.Phlox.VM.Interpreter script;
                    if (_allScripts.TryGetValue(sleeper.ItemId, out script))
                    {
                        if (script.ScriptState.RunState == Halcyon.Phlox.VM.RuntimeState.Status.Killed ||
                            script.ScriptState.Enabled == false)
                        {
                            continue;
                        }

                        
                        if (sleeper.EventToPost == SleepingScript.WakingEvent.None)
                        {
                            //there are three scenarios here. first this might just be a script sleep
                            this.AddToRunQueue(script);
                        }
                        else if (sleeper.EventToPost == SleepingScript.WakingEvent.Timer)
                        {
                            //secondly this could be a timer signal
                            this.PostEvent(sleeper.ItemId,
                                new Halcyon.Phlox.VM.PostedEvent
                                {
                                    EventType = Halcyon.Phlox.Types.SupportedEventList.Events.TIMER,
                                    Args = new object[0]
                                });
                        }
                        else if (sleeper.EventToPost == SleepingScript.WakingEvent.Touch)
                        {
                            //make sure we're still waiting for touches
                            if (script.ScriptState.TouchActive)
                            {
                                //finally this can be a repeating touch event
                                this.PostEvent(sleeper.ItemId,
                                    new Halcyon.Phlox.VM.PostedEvent
                                    {
                                        EventType = Halcyon.Phlox.Types.SupportedEventList.Events.TOUCH,
                                        Args = new object[] { 1 }, //this will need to change if we end up ever doing touch* right
                                        DetectVars = script.ScriptState.CurrentTouchDetectVars
                                    });
                            }
                        }
                    }
                }
                else
                {
                    break;
                }
            }
        }

        private bool WorkIsPending()
        {
            if (_runQueue.Count > 0) return true;

            lock (_stateDataRequest)
            {
                if (_stateDataRequest.Count > 0) return true;
            }

            lock (_pendingEvents)
            {
                if (_pendingEvents.Count > 0) return true;
            }

            lock (_infoRequests)
            {
                if (_infoRequests.Count > 0) return true;
            }

            lock (_pendingEnableDisableRequests)
            {
                if (_pendingEnableDisableRequests.Count > 0) return true;
            }

            lock (_pendingScriptResets)
            {
                if (_pendingScriptResets.Count > 0) return true;
            }

            lock (_pendingSyscallReturns)
            {
                if (_pendingSyscallReturns.Count > 0) return true;
            }

            lock (_scriptsAwaitingDeferredEvents)
            {
                if (_scriptsAwaitingDeferredEvents.Count > 0) return true;
            }

            lock (_pendingTouchInfoUpdates)
            {
                if (_pendingTouchInfoUpdates.Count > 0) return true;
            }

            lock (_pendingCommands)
            {
                if (_pendingCommands.Count > 0) return true;
            }

            return false;
        }

        private void AddToScriptQueue(Halcyon.Phlox.VM.Interpreter script, Halcyon.Phlox.VM.PostedEvent evt)
        {
            script.ScriptState.QueueEvent(evt);
        }

        /// <summary>
        /// Queues a <c>game_control</c> event for a script that is busy: one pending event for each avatar (ADR scripting/0009 point 4). A state that arrives while one of the same avatar is queued replaces its arguments
        /// and its mode snapshot, in the place the older one held, so the queue never holds more than one for an avatar however fast the viewer sends, and the script always gets the newest state.
        /// </summary>
        private void QueueGameControl(Halcyon.Phlox.VM.Interpreter script, Halcyon.Phlox.VM.PostedEvent evt)
        {
            string avatar = evt.Args != null && evt.Args.Length > 0 ? evt.Args[0] as string : null;
            for (LinkedListNode<Halcyon.Phlox.VM.PostedEvent> node = script.ScriptState.EventQueue.First; node != null; node = node.Next)
            {
                Halcyon.Phlox.VM.PostedEvent queued = node.Value;
                if (queued.EventType == Halcyon.Phlox.Types.SupportedEventList.Events.GAME_CONTROL && queued.Args != null && queued.Args.Length > 0 && string.Equals(queued.Args[0] as string, avatar, StringComparison.OrdinalIgnoreCase))
                {
                    queued.Args = evt.Args;
                    queued.GameControl = evt.GameControl;
                    return;
                }
            }

            this.AddToScriptQueue(script, evt);
        }

        private void ProcessEventQueue()
        {
            List<PendingEvent> pendingEvents;
            //we have to make a copy because holding a lock for performing these 
            //actions can cause a deadlock
            lock (_pendingEvents)
            {
                pendingEvents = new List<PendingEvent>(_pendingEvents);
                _pendingEvents.Clear();
            }

            //the controller states the floor of llMinEventDelay kept back that it lets through now: older than anything that arrived since, so they go first
            List<PendingEvent> due = this.TakeDueGameControl();
            if (due != null)
                pendingEvents.InsertRange(0, due);

            foreach (PendingEvent pendingEvt in pendingEvents)
            {
                //make sure the script exists
                Halcyon.Phlox.VM.Interpreter script;
                if (_allScripts.TryGetValue(pendingEvt.ItemId, out script))
                {
                    if (script.ScriptState.RunState == Halcyon.Phlox.VM.RuntimeState.Status.Killed ||
                        !script.ScriptState.Enabled)
                    {
                        if (pendingEvt.EventInfo.EventType == Halcyon.Phlox.Types.SupportedEventList.Events.STATE_ENTRY)
                        {
                            //killed and disabled scripts should no longer respond to outside stimuli
                            //however, when a script is saved with the enabled checkbox off, we must allow
                            //state entry to get queued
                            this.AddToScriptQueue(script, pendingEvt.EventInfo);
                            continue;
                        }
                        else if (script.ScriptState.GeneralEnable && script.ScriptState.LocalDisable == Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.CrossingWait)
                        {
                            //CrossingWait scripts should not drop events. They will be enabled after a few ms and everything
                            //should be queued; the controller's state is the newest one, never a backlog
                            if (pendingEvt.EventInfo.EventType == Halcyon.Phlox.Types.SupportedEventList.Events.GAME_CONTROL)
                                this.QueueGameControl(script, pendingEvt.EventInfo);
                            else
                                this.AddToScriptQueue(script, pendingEvt.EventInfo);
                            continue;
                        }
                        else
                        {
                            pendingEvt.EventInfo.MarkEnded();
                            continue;
                        }
                    }

                    //llMinEventDelay: an event sooner than the script's floor after the last handled one is lost
                    //(a game_control state fires on change only and is never sent again, so the newest one the floor drops is kept and delivered when the floor allows)
                    bool controllerState = pendingEvt.EventInfo.EventType == Halcyon.Phlox.Types.SupportedEventList.Events.GAME_CONTROL;
                    if (!_eventDelays.Admit(pendingEvt.ItemId, pendingEvt.EventInfo.EventType))
                    {
                        if (controllerState)
                            this.HoldGameControl(pendingEvt);
                        else
                            pendingEvt.EventInfo.MarkEnded();
                        continue;
                    }
                    if (controllerState)
                        this.DropHeldGameControl(pendingEvt.ItemId, pendingEvt.EventInfo);   // what is handled now is newer than anything held for the avatar

                    //transitioning here seems wrong, but a state entry event means the script must already
                    //be in wait
                    Halcyon.Phlox.VM.EventInfo eventCallInfo = DoStateTransitionAndFindEventHandler(pendingEvt.EventInfo, script);
                    this.CheckAndResetTouchWait(script, pendingEvt.EventInfo);

                    if (eventCallInfo == null)
                        pendingEvt.EventInfo.MarkEnded();   //nothing in the script's state takes it

                    if (eventCallInfo != null)
                    {
                        if (script.ScriptState.RunState == Halcyon.Phlox.VM.RuntimeState.Status.Waiting)
                        {
                            //this is the butter state, we can start this event running right away
                            StartEvent(pendingEvt.EventInfo, script, eventCallInfo);
                        }
                        else
                        {
                            //in other states we need to queue this event
                            
                            //one special case. if this is a control event, and it is a null change
                            //do not add it to the script queue if there is already a control event 
                            //in the queue. this is because sometimes the client will spam the
                            //server with control events, this appears to be some kind of race on the
                            //viewer

                            if (pendingEvt.EventInfo.EventType == Halcyon.Phlox.Types.SupportedEventList.Events.CONTROL &&
                                (int)pendingEvt.EventInfo.Args[2] == 0)
                            {
                                if (!script.ScriptState.IsEventQueued(Halcyon.Phlox.Types.SupportedEventList.Events.CONTROL))
                                {
                                    this.AddToScriptQueue(script, pendingEvt.EventInfo);
                                }
                            }
                            else if (pendingEvt.EventInfo.EventType == Halcyon.Phlox.Types.SupportedEventList.Events.GAME_CONTROL)
                            {
                                this.QueueGameControl(script, pendingEvt.EventInfo);
                            }
                            else
                            {
                                this.AddToScriptQueue(script, pendingEvt.EventInfo);
                            }
                        }
                    }
                }
                else
                {
                    //the script's object crossed in and the region has a window open for the script: it is on its way here, whatever this region sent on when the object left, so what reaches it waits for its load
                    bool arriving = _engine?.World?.ScriptForwardWindows.IsArriving(pendingEvt.ItemId) == true;

                    //the script's object crossed to a region that takes what reaches the script: this goes on there (and is not kept here)
                    if (!arriving && ForwardToRegionEntered(pendingEvt.ItemId, pendingEvt.EventInfo))
                    {
                        pendingEvt.EventInfo.MarkEnded();   //it runs there, and not as this region's batch
                        continue;
                    }

                    //a reply to a request of a script that is not here is for nobody: no script that is loaded later made the request (unless the script is coming)
                    if (pendingEvt.NoDefer && !arriving)
                    {
                        pendingEvt.EventInfo.MarkEnded();
                        continue;
                    }

                    //the controller's state is the newest one, never a backlog: it is not kept for a script that is not loaded yet (the viewer resends it, and a script that loads asks for nothing it missed)
                    if (pendingEvt.EventInfo.EventType == Halcyon.Phlox.Types.SupportedEventList.Events.GAME_CONTROL && !arriving)
                        continue;

                    //_log.DebugFormat("[Phlox]: Deferring {0} for script {1}", pendingEvt.EventInfo.EventType, pendingEvt.ItemId);
                    if (!_deferredEvents.AddEvent(pendingEvt.ItemId, pendingEvt.EventInfo))
                    {
                        pendingEvt.EventInfo.MarkEnded();
                        if (pendingEvt.Forwarded)
                            _log.DebugFormat("[CROSSING]: {0} a forwarded event was dropped: the script is not loaded and {1} events wait for it", pendingEvt.ItemId, DeferredEventManager.MaxDeferredEvents);
                    }
                }
            }
            
        }

        /// <summary>
        /// What the region forwards to the regions its objects crossed to (docs/crossings.md). Null for an engine that has no region.
        /// </summary>
        private ScriptEventForwarder Forwarder
        {
            get { return _engine?.World?.ScriptEventForwarder; }
        }

        /// <summary>
        /// The scripts a prim holds that are loaded, by the prim's local id, for the reply to a request that comes when the prim has left the scene (its object is crossing): the reply is for every script of the prim, as it is
        /// while the prim is in the scene. Kept under its own lock: the replies are posted from the thread that polls the modules, the loads and unloads are the scheduler's.
        /// </summary>
        private readonly Dictionary<uint, Dictionary<UUID, bool>> _loadedByPrim = new Dictionary<uint, Dictionary<UUID, bool>>();

        /// <summary>The entries of <see cref="_loadedByPrim"/> kept only because the region forwards for a script that is unloaded, oldest first. The region forwards for every script for the same time, so those whose time is over are at the front. Under the same lock.</summary>
        private readonly Queue<(uint LocalId, UUID ItemId)> _keptForForwarding = new Queue<(uint LocalId, UUID ItemId)>();

        /// <summary>The prims the engine holds scripts of, for a reply.</summary>
        internal int PrimsWithScripts { get { lock (_loadedByPrim) return _loadedByPrim.Count; } }

        /// <summary>The scripts of the prim that a reply is for: those loaded here, and those this region still forwards for (their object crossed and they were unloaded). An entry that is neither is dropped.</summary>
        internal List<UUID> ScriptsOfPrim(uint localId)
        {
            List<UUID> items = new List<UUID>();
            ScriptEventForwarder forwarder = Forwarder;
            lock (_loadedByPrim)
            {
                if (!_loadedByPrim.TryGetValue(localId, out Dictionary<UUID, bool> held))
                    return items;

                foreach (KeyValuePair<UUID, bool> pair in held.ToList())
                {
                    if (pair.Value || (forwarder != null && forwarder.IsForwarding(pair.Key)))
                        items.Add(pair.Key);
                    else
                        held.Remove(pair.Key);
                }

                if (held.Count == 0)
                    _loadedByPrim.Remove(localId);
            }

            return items;
        }

        private void NoteLoaded(uint localId, UUID itemId)
        {
            lock (_loadedByPrim)
            {
                if (!_loadedByPrim.TryGetValue(localId, out Dictionary<UUID, bool> held))
                    _loadedByPrim[localId] = held = new Dictionary<UUID, bool>();
                held[itemId] = true;
            }
        }

        /// <summary>An unload: the script is no longer loaded; a reply for its prim is still its own while the region forwards for it (its object crossed).</summary>
        private void NoteUnloaded(uint localId, UUID itemId)
        {
            bool forwarding = Forwarder != null && Forwarder.IsForwarding(itemId);
            lock (_loadedByPrim)
            {
                if (!_loadedByPrim.TryGetValue(localId, out Dictionary<UUID, bool> held))
                    return;
                if (forwarding)
                {
                    held[itemId] = false;
                    _keptForForwarding.Enqueue((localId, itemId));
                }
                else
                {
                    held.Remove(itemId);
                }
                if (held.Count == 0)
                    _loadedByPrim.Remove(localId);

                DropThoseNoLongerForwarded();
            }
        }

        /// <summary>Drops the kept entries whose script the region no longer forwards for, so that a region objects cross out of all day does not keep one for each. Caller holds the lock.</summary>
        private void DropThoseNoLongerForwarded()
        {
            while (_keptForForwarding.TryPeek(out (uint LocalId, UUID ItemId) oldest) && (Forwarder == null || !Forwarder.IsForwarding(oldest.ItemId)))
            {
                _keptForForwarding.Dequeue();
                // Loaded again since (the object came back): the entry is the script's own.
                if (!_loadedByPrim.TryGetValue(oldest.LocalId, out Dictionary<UUID, bool> held) || !held.TryGetValue(oldest.ItemId, out bool loaded) || loaded)
                    continue;
                held.Remove(oldest.ItemId);
                if (held.Count == 0)
                    _loadedByPrim.Remove(oldest.LocalId);
            }
        }

        /// <summary>
        /// The events in a script's queue when its state was last captured for a crossing, by script: what the state holds of the queue, to tell what was queued after it. Dropped with the script, when a crossing
        /// fails, and when a capture that is not for a crossing (a take, a copy) completes.
        /// </summary>
        private readonly Dictionary<UUID, HashSet<Halcyon.Phlox.VM.PostedEvent>> _capturedEvents = new Dictionary<UUID, HashSet<Halcyon.Phlox.VM.PostedEvent>>();

        /// <summary>For tests: how many scripts' captured queues are kept.</summary>
        internal int CapturedEventSets { get { return _capturedEvents.Count; } }

        /// <summary>For tests: how many events wait to be posted.</summary>
        internal int PendingEventCount { get { lock (_pendingEvents) return _pendingEvents.Count; } }

        /// <summary>The script's stop for a crossing has been asked for and is not yet done (the scheduler takes a state request before it takes the stop that came first).</summary>
        private bool CrossingWaitIsPending(UUID itemId)
        {
            lock (_pendingEnableDisableRequests)
                return _pendingEnableDisableRequests.Any(p => p.ItemId == itemId && p.Flag == EnableDisableFlag.CrossingWaitDisable);
        }

        /// <summary>
        /// The script is unloaded because its object crossed to a region that takes what reaches the script (<paramref name="crossing"/>): from now on what reaches it goes there, in the order it reached it, and first what
        /// was queued for it after its state was captured (the state holds the events queued before). A timer is not sent: the state holds the script's timer, which runs in the region entered. For any other unload
        /// (<paramref name="crossing"/> is null) or a crossing to a region that does not take them, nothing is.
        /// </summary>
        private void BeginForwarding(Halcyon.Phlox.VM.Interpreter script, ScriptCrossing crossing)
        {
            ScriptEventForwarder forwarder = Forwarder;
            ScriptForwardWindows windows = _engine?.World?.ScriptForwardWindows;
            if (crossing == null || !crossing.Forwards || forwarder == null)
            {
                windows?.Remove(script.ItemId);     // the script is gone from here and nothing is sent on for it: a window this region opened when the object came in has nothing to relay
                return;
            }

            if (!_capturedEvents.TryGetValue(script.ItemId, out HashSet<Halcyon.Phlox.VM.PostedEvent> captured))
                captured = null;

            if (!forwarder.Begin(script.ItemId, crossing))
            {
                _log.DebugFormat("[CROSSING]: {0} events are not sent on: the region sends on for as many scripts as it can", script.ItemId);
                windows?.Remove(script.ItemId);
                return;
            }

            // The script has left again: it is no longer arriving, so what reaches it now goes on to the region it went to (not into this region's deferral). A window this region opened when the object came in stays open
            // for its time, and what the region the script came from sends on through it is relayed along the entry just made, in sequence: the script may have crossed twice in the minute that region forwards for.
            windows?.MarkLeft(script.ItemId);

            if (captured == null)
                return;     // no state was captured: nothing was queued that the state does not hold

            foreach (Halcyon.Phlox.VM.PostedEvent queued in script.ScriptState.EventQueue)
            {
                if (!captured.Contains(queued))
                    ForwardToRegionEntered(script.ItemId, queued);
            }
        }

        /// <summary>
        /// The events that are not sent from one region to the other as events: a timer (the state holds the script's timer, which runs in the region entered), a control (the avatar's keys are forwarded to the region
        /// entered as controls, [crossings.md], and the region entered raises the event from them: sent as well, the script would see each key twice) and a game_control (the controller state is forwarded with the
        /// keys in the same message, ADR scripting/0009 point 7.8, and the region entered raises the event from it; one that was queued when the state was captured crosses in the state itself).
        /// </summary>
        internal static bool IsCarriedElsewhere(Halcyon.Phlox.Types.SupportedEventList.Events type)
        {
            return type == Halcyon.Phlox.Types.SupportedEventList.Events.TIMER || type == Halcyon.Phlox.Types.SupportedEventList.Events.CONTROL || type == Halcyon.Phlox.Types.SupportedEventList.Events.GAME_CONTROL;
        }

        /// <summary>
        /// The event as the wire writes it. A key argument is a string in a script, but a host function may post it as a <c>UUID</c> (<c>object_rez</c> does), which the serialization of a value has no member for and
        /// writes as nothing: it is made its text, as the script reads it, in the arguments and in a list's entries.
        /// </summary>
        internal static Halcyon.Phlox.VM.PostedEvent Serializable(Halcyon.Phlox.VM.PostedEvent evt)
        {
            if (evt.Args == null || !evt.Args.Any(a => a is UUID || a is Halcyon.Phlox.Types.LSLKeyValue))
                return evt;

            return new Halcyon.Phlox.VM.PostedEvent
            {
                EventType = evt.EventType,
                DetectVars = evt.DetectVars,
                TransitionToState = evt.TransitionToState,
                GameControl = evt.GameControl,
                Args = evt.Args.Select(a => a is UUID id ? id.ToString() : a is Halcyon.Phlox.Types.LSLKeyValue key ? key.Value : a).ToArray(),
            };
        }

        /// <summary>The script's object crossed to a region that takes what reaches the script: the event goes there. False when the script is not forwarded, which leaves the event to the caller.</summary>
        private bool ForwardToRegionEntered(UUID itemId, Halcyon.Phlox.VM.PostedEvent evt)
        {
            ScriptEventForwarder forwarder = Forwarder;
            if (forwarder == null || !forwarder.IsForwarding(itemId))
                return false;

            if (!IsCarriedElsewhere(evt.EventType))
            {
                try
                {
                    forwarder.TryForward(itemId, Halcyon.Phlox.Serialization.SerializedPostedEvent.ToBytes(Serializable(evt)));
                }
                catch (Exception e)
                {
                    _log.DebugFormat("[CROSSING]: {0} an event could not be sent on: {1}", itemId, e.GetType().Name);
                }
            }

            return true;
        }

        /// <summary>The crossed scripts whose first timer event in this region has not run yet (when a crossed script's timer first fires again, for the debug line).</summary>
        private readonly HashSet<UUID> _crossedAwaitingFirstTimer = new HashSet<UUID>();

        private void StartEvent(Halcyon.Phlox.VM.PostedEvent eventInfo, Halcyon.Phlox.VM.Interpreter script, Halcyon.Phlox.VM.EventInfo eventCallInfo)
        {
            try
            {
                if (eventCallInfo.EventType == (int)Halcyon.Phlox.Types.SupportedEventList.Events.TIMER && _log.IsDebugEnabled)
                {
                    bool first;
                    lock (_crossedAwaitingFirstTimer)
                        first = _crossedAwaitingFirstTimer.Remove(script.ItemId);
                    if (first)
                        _log.DebugFormat(System.Globalization.CultureInfo.InvariantCulture, "[CROSSING]: {0} first timer event after the crossing at {1}", script.ItemId, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                }

                script.ScriptState.DoEvent(eventCallInfo, eventInfo, eventInfo.Args);
                this.CheckAndResetTimerWait(script, eventCallInfo);

                this.AddToRunQueue(script);
            }
            catch (Halcyon.Phlox.VM.VMException e)
            {
                //we can get a memory error here when trying to set up the event
                //stack frames
                TerminateScriptWithError(e, script);
            }
        }

        private Halcyon.Phlox.VM.EventInfo DoStateTransitionAndFindEventHandler(Halcyon.Phlox.VM.PostedEvent eventInfo, Halcyon.Phlox.VM.Interpreter script)
        {
            //if this event includes a state transition we need to check that state for
            //the event def
            if (eventInfo.TransitionToState != Halcyon.Phlox.VM.PostedEvent.NO_TRANSITION)
            {
                script.ScriptState.LSLState = eventInfo.TransitionToState;
                script.SetScriptEventFlags();

                //also reset timer if the timer event exists
                Halcyon.Phlox.VM.EventInfo evtInfo = script.Script.FindEvent(eventInfo.TransitionToState, (int)Halcyon.Phlox.Types.SupportedEventList.Events.TIMER);
                if (evtInfo != null)
                {
                    this.CheckAndResetTimerWait(script, evtInfo);
                }
            }

            Halcyon.Phlox.VM.EventInfo eventCallInfo = script.Script.FindEvent(script.ScriptState.LSLState, (int)eventInfo.EventType);


            return eventCallInfo;
        }

        private void AddToRunQueue(Halcyon.Phlox.VM.Interpreter script)
        {
            LinkedListNode<Halcyon.Phlox.VM.Interpreter> entry = _runQueue.AddLast(script);

            //am I also the first one on the queue?!
            if (_runQueue.Count == 1)
            {
                //put me in the queue
                _nextScheduledScript = entry;
            }

            //index me
            _runningScriptsIndex.Add(script.ItemId, entry);

            //im running
            script.ScriptState.RunState = Halcyon.Phlox.VM.RuntimeState.Status.Running;
        }

        private void ProcessWaitingListen()
        {
            if (_worldComm.HasMessages())
            {
                IWorldCommListenerInfo info = _worldComm.GetNextMessage();
                if (info != null)
                {
                    Halcyon.Phlox.VM.DetectVariables[] detectVariables = new Halcyon.Phlox.VM.DetectVariables[0];
                    if (!_worldComm.UUIDIsPrim(info.GetHostID()))
                    {
                        //It's a botListen, give it the detect param for iwDetectedBot
                        detectVariables = new Halcyon.Phlox.VM.DetectVariables[1]
                        {
                            new Halcyon.Phlox.VM.DetectVariables() { BotID = info.GetHostID().ToString() }
                        };
                    }

                    //post event to the proper script
                    this.PostEvent(info.GetItemID(),
                        new Halcyon.Phlox.VM.PostedEvent
                        {
                            EventType = Halcyon.Phlox.Types.SupportedEventList.Events.LISTEN,
                            Args = new object[4] {
                            info.GetChannel(),
                            info.GetName(),
                            info.GetID().ToString(),
                            info.GetMessage()
                            },
                            DetectVars = detectVariables
                        });
                }
            }
        }

        public WorkStatus DoWork()
        {
            //do unloads and state saves first
            bool stateRequestDidWork = DoNextStateRequest();
            this.CheckForRunnableSleepingScripts();
            this.ProcessWaitingListen();
            this.ProcessEventQueue();
            bool infoRequestDidWork = ProcessScriptInfoRequest();
            bool enableDisableDidWork = DoEnableDisable();
            bool resetDidWork = DoScriptReset();
            bool sysReturnDidWork = ProcessSyscallReturns();
            _deferredEvents.DoExpirations();
            ProcessScriptsAwaitingDeferredEvents();
            ProcessTouchInfoUpdates();
            RunPendingCommands();

            bool didWork = _nextScheduledScript != null;

            DoTimeslices();
            
            return new WorkStatus
            {
                WorkWasDone = stateRequestDidWork || didWork || infoRequestDidWork || resetDidWork || sysReturnDidWork,
                WorkIsPending = this.WorkIsPending(),
                NextWakeUpTime = Math.Min(_sleepingScripts.Count > 0 ? _sleepingScripts.FindMin().ReadyOn : UInt64.MaxValue, this.NextHeldGameControlDue())
            };
        }

        private void ProcessTouchInfoUpdates()
        {
            List<KeyValuePair<UUID, Halcyon.Phlox.VM.DetectVariables[]>> updates = null;
            lock (_pendingTouchInfoUpdates)
            {
                if (_pendingTouchInfoUpdates.Count == 0)
                {
                    return;
                }

                updates = new List<KeyValuePair<UUID, Halcyon.Phlox.VM.DetectVariables[]>>(_pendingTouchInfoUpdates);
                _pendingTouchInfoUpdates.Clear();
            }

            foreach (var update in updates)
            {
                //try to find the script
                Halcyon.Phlox.VM.Interpreter script;
                if (_allScripts.TryGetValue(update.Key, out script))
                {
                    //make sure the script has a touch active
                    if (script.ScriptState.TouchActive)
                    {
                        //update the params
                        script.ScriptState.CurrentTouchDetectVars = update.Value;
                    }
                }
            }
        }


        private System.Diagnostics.Stopwatch _sliceWatch = new System.Diagnostics.Stopwatch();

        /// <summary>
        /// At 500 ms the script tick is considered slow and a warning will be reported
        /// </summary>
        private const int SCRIPT_TIMESLICE_SLOW_THRESH_MS = 250;
        private void DoTimeslices()
        {
            int iterations = 0;
            while (_nextScheduledScript != null && iterations < INSTRUCTION_FREQUENCY)
            {
                LinkedListNode<Halcyon.Phlox.VM.Interpreter> followingScript = _nextScheduledScript.Next;

                int timesliceInstructions = 0;

                _sliceWatch.Start();
                while (timesliceInstructions < SCRIPT_TIMESLICE)
                {
                    try
                    {
                        _nextScheduledScript.Value.Tick();
                    }
                    catch (Exception e)
                    {
                        Halcyon.Phlox.VM.Interpreter script = _nextScheduledScript.Value;

                        TerminateScriptWithError(e, script);
                    }

                    iterations++;
                    timesliceInstructions++;

                    //check for state transition
                    if (this.CheckForRunstateChange())
                    {
                        break;
                    }
                }

                _sliceWatch.Stop();
                ScriptTime?.Add(_sliceWatch.ElapsedTicks);

                //profiling
                _nextScheduledScript.Value.AddExecutionTime(_sliceWatch.Elapsed.TotalMilliseconds);

                if (_sliceWatch.Elapsed.TotalMilliseconds >= SCRIPT_TIMESLICE_SLOW_THRESH_MS)
                {
                    this.ReportSlowTimeslice(_nextScheduledScript.Value, _sliceWatch.Elapsed.TotalMilliseconds);
                }

                _sliceWatch.Reset();

                //tell our state manager that we changed and need saving
                _stateManager.ScriptChanged(_nextScheduledScript.Value);

                _nextScheduledScript = followingScript;
                if (_nextScheduledScript == null)
                {
                    _nextScheduledScript = _runQueue.First;
                }
            }
        }

        private void ReportSlowTimeslice(Halcyon.Phlox.VM.Interpreter script, double msTaken)
        {
            string bytecodeDisplay = this.GenerateBacktrace(script, 32);
            _log.WarnFormat("[Phlox]: Slow timeslice for asset {0} ({1} ms). Backtrace leading up to IP at {2}: [{3}]",
                script.Script.AssetId, msTaken, script.ScriptState.IP.ToString("X") + "h", bytecodeDisplay);
        }

        private string GenerateBacktrace(Halcyon.Phlox.VM.Interpreter script, int numBytes)
        {
            int startAt = script.ScriptState.IP - numBytes;
            if (startAt < 0) startAt = 0;

            int endAt = startAt + 32;
            if (endAt >= script.Script.ByteCode.Length) endAt = script.Script.ByteCode.Length - 1;

            int len = endAt - startAt;

            string bitString = BitConverter.ToString(script.Script.ByteCode, startAt, len);
            return bitString.Replace('-', ' ');
        }

        /// <summary>
        /// Tells the host of every event the script holds, the one it runs and those it has queued, that the event is over (<see cref="Halcyon.Phlox.VM.PostedEvent.MarkEnded"/>): the script stopped, was reset or unloaded, and none of them
        /// will run. An event already reported is not reported again.
        /// </summary>
        private void EndEvents(Halcyon.Phlox.VM.Interpreter script)
        {
            script.ScriptState.RunningEvent?.MarkEnded();
            foreach (Halcyon.Phlox.VM.PostedEvent queued in script.ScriptState.EventQueue.ToArray())
                queued.MarkEnded();
        }

        private void TerminateScriptWithError(Exception e, Halcyon.Phlox.VM.Interpreter script)
        {
            script.ScriptState.RunState = Halcyon.Phlox.VM.RuntimeState.Status.Killed;
            this.EndEvents(script);

            script.TraceExecution = false;

            _log.ErrorFormat("[Phlox]: The script asset {0} item {1} threw an exception {2} script stopped",
                script.Script.AssetId, script.ItemId, e);

            script.ShoutError(String.Format("Script {0} encountered a problem and was stopped: {1}",
                script.Script.AssetId, e.Message));
        }
        
        private bool DoScriptReset()
        {
            UUID resetId;
            lock (_pendingScriptResets)
            {
                if (_pendingScriptResets.Count == 0)
                {
                    return false;
                }

                resetId = _pendingScriptResets.Dequeue();
            }

            return ResetNow(resetId);
        }

        public bool ResetNow(UUID resetId)
        {
            Halcyon.Phlox.VM.Interpreter script;
            if (_allScripts.TryGetValue(resetId, out script))
            {
                //remove all pending events
                UnregisterScriptFromNotifications(script);

                this.EndEvents(script);

                //a reset script has asked for no floor on its events
                _eventDelays.Remove(resetId);
                this.DropHeldGameControl(resetId);

                script.Reset();
                script.SetScriptEventFlags();

                //reset also fires state entry
                this.PostEvent(resetId, new Halcyon.Phlox.VM.PostedEvent { EventType = Halcyon.Phlox.Types.SupportedEventList.Events.STATE_ENTRY, Args = new object[0] });

                if (!_runningScriptsIndex.ContainsKey(resetId) && script.ScriptState.Enabled)
                {
                    this.AddToRunQueue(script);
                }

                return true;
            }

            return false;
        }

        private void AfterDisable(Halcyon.Phlox.VM.Interpreter script, Halcyon.Phlox.Types.ScriptUnloadReason unloadReason, Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag ldFlag, StopScriptReason stopScriptReason)
        {
            this.RemoveFromRunQueue(script.ItemId);

            this.UnregisterScriptFromNotifications(script);
            script.OnUnload(unloadReason, ldFlag);
            script.ScriptState.StateCapturedOn = Halcyon.Framework.Util.GetLongTickCount();
        }

        private void DisableScript(Halcyon.Phlox.VM.Interpreter script, EnableDisableFlag flag)
        {
            bool wasEnabled = script.ScriptState.Enabled;

            switch (flag)
            {
                case EnableDisableFlag.GeneralDisable:
                    if (script.ScriptState.GeneralEnable == true)
                    {
                        script.ScriptState.GeneralEnable = false;
                        _log.InfoFormat("[Phlox]: Disabling script {0} globally", script.ItemId);

                        if (wasEnabled)
                        {
                            this.AfterDisable(script, Halcyon.Phlox.Types.ScriptUnloadReason.GloballyDisabled, Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.None, StopScriptReason.None);
                        }
                    }
                    break;

                case EnableDisableFlag.ParcelDisable:
                    if ((script.ScriptState.LocalDisable & Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.Parcel) == 0)
                    {
                        script.ScriptState.LocalDisable |= Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.Parcel;
                        _log.InfoFormat("[Phlox]: Disabling script {0} locally", script.ItemId);

                        if (wasEnabled)
                        {
                            this.AfterDisable(script, Halcyon.Phlox.Types.ScriptUnloadReason.LocallyDisabled, Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.Parcel, StopScriptReason.None);
                        }
                    }
                    break;

                case EnableDisableFlag.CrossingWaitDisable:
                    if ((script.ScriptState.LocalDisable & Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.CrossingWait) == 0)
                    {
                        script.ScriptState.LocalDisable |= Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.CrossingWait;
                        //_log.InfoFormat("[Phlox]: Disabling script {0} locally (crossing wait)", script.ItemId);

                        if (wasEnabled)
                        {
                            this.AfterDisable(script, Halcyon.Phlox.Types.ScriptUnloadReason.LocallyDisabled, Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.CrossingWait, StopScriptReason.Crossing);
                        }
                    }
                    break;

                case EnableDisableFlag.DerezDisable:
                    if ((script.ScriptState.LocalDisable & Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.CrossingWait) == 0)
                    {
                        //_log.InfoFormat("[Phlox]: Disabling script {0} locally (derez)", script.ItemId);
                        if (wasEnabled)
                        {
                            this.AfterDisable(script, Halcyon.Phlox.Types.ScriptUnloadReason.LocallyDisabled, Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.None, StopScriptReason.Derez);
                            _derezStopped.Add(script.ItemId);
                        }
                    }
                    break;
            }
        }

        private void EnableScript(Halcyon.Phlox.VM.Interpreter script, EnableDisableFlag flag)
        {
            switch (flag)
            {
                case EnableDisableFlag.GeneralEnable:
                    if (script.ScriptState.GeneralEnable == false)
                    {
                        script.ScriptState.GeneralEnable = true;
                        _log.InfoFormat("[Phlox]: Enabling script {0} globally", script.ItemId);
                        this.InjectScript(script, false);
                    }
                    break;

                case EnableDisableFlag.ParcelEnable:
                    if ((script.ScriptState.LocalDisable & Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.Parcel) != 0)
                    {
                        script.ScriptState.LocalDisable &= ~Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.Parcel;
                        _log.InfoFormat("[Phlox]: Enabling script {0} locally", script.ItemId);
                        this.InjectScript(script, false);
                    }
                    break;

                case EnableDisableFlag.CrossingWaitEnable:
                    if ((script.ScriptState.LocalDisable & Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.CrossingWait) != 0)
                    {
                        script.ScriptState.LocalDisable &= ~Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.CrossingWait;
                        _log.InfoFormat("[Phlox]: Enabling script {0} locally (crossing wait)", script.ItemId);
                        // the crossing did not happen: the script stays here, and what was queued stays in its queue
                        _capturedEvents.Remove(script.ItemId);
                        Forwarder?.Remove(script.ItemId);
                        this.InjectScript(script, false);
                    }
                    break;

                case EnableDisableFlag.DerezEnable:
                    // the derez was undone (the object's copy could not be stored): the script goes back where the stop took it from. A script that is not stopped for a derez, or already queued (it was
                    // reset meanwhile), is left alone; and one that is not enabled stays off (InjectScript starts only an enabled script).
                    if (_derezStopped.Remove(script.ItemId) && !_runningScriptsIndex.ContainsKey(script.ItemId))
                    {
                        this.InjectScript(script, false);
                    }
                    break;
            }
        }

        internal bool DoEnableDisable()
        {
            PendingEnableDisable enableDisable;
            lock (_pendingEnableDisableRequests)
            {
                if (_pendingEnableDisableRequests.Count == 0)
                {
                    return false;
                }

                enableDisable = _pendingEnableDisableRequests.Dequeue();
            }

            Halcyon.Phlox.VM.Interpreter script;
            if (_allScripts.TryGetValue(enableDisable.ItemId, out script))
            {
                bool boxWas = script.ScriptState.GeneralEnable;
                switch (enableDisable.Flag)
                {
                    case EnableDisableFlag.GeneralEnable:
                    case EnableDisableFlag.ParcelEnable:
                    case EnableDisableFlag.CrossingWaitEnable:
                    case EnableDisableFlag.DerezEnable:
                        this.EnableScript(script, enableDisable.Flag);
                        break;

                    case EnableDisableFlag.GeneralDisable:
                    case EnableDisableFlag.ParcelDisable:
                    case EnableDisableFlag.CrossingWaitDisable:
                        this.DisableScript(script, enableDisable.Flag);
                        break;
                }

                // The Running box of the script (issue #69): a script that is not running never executes again, so nothing else would mark its state
                // as changed, and the state the store held (written while it ran, with the flag on) came back after a restart with the script running.
                // Only when it changed: turning on a script that is running is no change and asks for no capture of its state.
                if ((enableDisable.Flag == EnableDisableFlag.GeneralEnable || enableDisable.Flag == EnableDisableFlag.GeneralDisable) && script.ScriptState.GeneralEnable != boxWas)
                    _stateManager?.ScriptRunFlagChanged(script);

                script.SetScriptEventFlags();
                return true;
            }
            else
            {
                _deferredEvents.AddEnableDisableEvent(enableDisable.ItemId, enableDisable.Flag);
            }

            return false;
        }

        internal Halcyon.Phlox.VM.Interpreter FindScript(UUID itemId)
        {
            Halcyon.Phlox.VM.Interpreter script;
            if (_allScripts.TryGetValue(itemId, out script))
            {
                return script;
            }

            return null;
        }

        private void RemoveFromRunQueue(UUID itemId)
        {
            LinkedListNode<Halcyon.Phlox.VM.Interpreter> runningScript;

            if (_nextScheduledScript != null)
            {
                //this case, when the next script is being unloaded
                if (_nextScheduledScript.Value.ItemId == itemId)
                {
                    _nextScheduledScript = _nextScheduledScript.Next;
                    if (_nextScheduledScript == null)
                    {
                        _nextScheduledScript = _runQueue.First;
                        if (_nextScheduledScript != null && _nextScheduledScript.Value.ItemId == itemId)
                        {
                            //the unloaded script is the one and only script in the queue
                            _nextScheduledScript = null;
                        }
                    }
                }
            }

            if (_runningScriptsIndex.TryGetValue(itemId, out runningScript))
            {
                //remove from the runqueue
                _runningScriptsIndex.Remove(itemId);
                _runQueue.Remove(runningScript);
            }
        }

        /// <summary>
        /// Called by the script loader when an unload request has come through
        /// </summary>
        /// <param name="itemId"></param>
        internal void DoUnload(UUID itemId, LoadUnloadRequest unloadReq)
        {
            Halcyon.Phlox.VM.Interpreter script;
            if (_allScripts.TryGetValue(itemId, out script))
            {
                this.RemoveFromRunQueue(itemId);

                UnregisterScriptFromNotifications(script);

                this.EndEvents(script);

                //the script's object crossed to a region that takes what reaches the script: what was queued for it after its state was captured goes there, before anything that reaches it from now on
                BeginForwarding(script, unloadReq?.CrossedInto);

                //tell the api we're unloading
                script.OnUnload(Halcyon.Phlox.Types.ScriptUnloadReason.Unloaded, Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.None);

                //finally remove from all scripts
                _allScripts.Remove(itemId);
                _derezStopped.Remove(itemId);
                _eventDelays.Remove(itemId);
                this.DropHeldGameControl(itemId);
                _capturedEvents.Remove(itemId);
                if (unloadReq != null)
                    NoteUnloaded(unloadReq.LocalId, itemId);
            }
            else
            {
                _log.ErrorFormat("[Phlox]: Unmatched unload request for {0}", itemId);
            }
        }

        private void UnregisterScriptFromNotifications(Halcyon.Phlox.VM.Interpreter script)
        {
            //also remove all other references
            C5.IPriorityQueueHandle<SleepingScript> sleepHandle;
            if (_stdSleepHandles.TryGetValue(script.ItemId, out sleepHandle))
            {
                _stdSleepHandles.Remove(script.ItemId);
                _sleepingScripts.Delete(sleepHandle);
            }

            if (_timerSleepHandles.TryGetValue(script.ItemId, out sleepHandle))
            {
                _timerSleepHandles.Remove(script.ItemId);
                _sleepingScripts.Delete(sleepHandle);
            }

            if (_touchSleepHandles.TryGetValue(script.ItemId, out sleepHandle))
            {
                _touchSleepHandles.Remove(script.ItemId);
                _sleepingScripts.Delete(sleepHandle);
            }

            //tell worldcomm it lost this script
            _worldComm.DeleteListener(script.ItemId);
        }

        /// <summary>
        /// Request for script information from a client
        /// </summary>
        /// <param name="scriptInfoRequest"></param>
        internal void PostScriptInfoRequest(ScriptInfoRequest scriptInfoRequest)
        {
            lock (_infoRequests)
            {
                _infoRequests.Enqueue(scriptInfoRequest);
            }

            _workArrived();
        }

        private bool ProcessScriptInfoRequest()
        {
            ScriptInfoRequest req;
            lock (_infoRequests)
            {
                if (_infoRequests.Count == 0)
                {
                    return false;
                }

                req = _infoRequests.Dequeue();
            }

            if (req.ReqType == ScriptInfoRequest.Type.ScriptRunningRequest)
            {
                Halcyon.Phlox.VM.Interpreter script;
                if (_allScripts.TryGetValue(req.ItemId, out script))
                {
                    req.IsRunning = script.ScriptState.Enabled;
                }
                else
                {
                    req.IsRunning = false;
                }
            }
            else if (req.ReqType == ScriptInfoRequest.Type.ScriptEnabledDetailsRequest)
            {
                req.DetailedEnabledInfo = new List<Tuple<UUID, bool, Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag>>();
                foreach (UUID id in req.ScriptItemList)
                {
                    Halcyon.Phlox.VM.Interpreter script;
                    if (_allScripts.TryGetValue(id, out script))
                    {
                        req.DetailedEnabledInfo.Add(new Tuple<UUID, bool, Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag>(id, script.ScriptState.GeneralEnable, script.ScriptState.LocalDisable));
                    }
                    else
                    {
                        req.DetailedEnabledInfo.Add(new Tuple<UUID, bool, Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag>(id, false, Halcyon.Phlox.VM.RuntimeState.LocalDisableFlag.None));
                    }
                }
            }

            req.FireRetrievedCallBack();
            return true;
        }

        /// <summary>For tests: a script as the scheduler holds it once loaded.</summary>
        internal void AddLoadedScript(Halcyon.Phlox.VM.Interpreter script)
        {
            _allScripts.Add(script.ItemId, script);
        }

        internal void ChangeEnabledStatus(UUID itemID, EnableDisableFlag flag)
        {
            lock (_pendingEnableDisableRequests)
            {
                _pendingEnableDisableRequests.Enqueue(new PendingEnableDisable { ItemId = itemID, Flag = flag });
            }

            _workArrived();
        }

        internal void ResetScript(UUID itemId)
        {
            lock (_pendingScriptResets)
            {
                _pendingScriptResets.Enqueue(itemId);
            }

            _workArrived();
        }

        private void ScriptSetTimer(Halcyon.Phlox.VM.Interpreter script)
        {
            if (script.ScriptState.TimerInterval > 0)
            {
                UInt64 tickCountNow = Halcyon.Framework.Util.GetLongTickCount();
                UInt64 readyOn = tickCountNow + (UInt64)script.ScriptState.TimerInterval;

                C5.IPriorityQueueHandle<SleepingScript> existingHandle;
                if (_timerSleepHandles.TryGetValue(script.ItemId, out existingHandle))
                {
                    _sleepingScripts.Replace(existingHandle,
                        new SleepingScript
                        {
                            ItemId = script.ItemId,
                            EventToPost = SleepingScript.WakingEvent.Timer,
                            ReadyOn = readyOn
                        });

                    script.ScriptState.TimerLastScheduledOn = tickCountNow;
                }
                else
                {
                    this.SetAndTrackTimer(script, readyOn, false);
                }
            }
            else
            {
                C5.IPriorityQueueHandle<SleepingScript> existingHandle;
                if (_timerSleepHandles.TryGetValue(script.ItemId, out existingHandle))
                {
                    _sleepingScripts.Delete(existingHandle);
                    _timerSleepHandles.Remove(script.ItemId);
                }
                else
                {
                    //if it wasnt in the sleep handles it might be in the script queue
                    script.ScriptState.RemovePendingTimerEvent();
                }
            }
        }

        /// <summary>
        /// Called when llSetTimerEvent is called. Replaces or sets a new timer
        /// </summary>
        /// <param name="itemID"></param>
        /// <param name="sec"></param>
        internal void SetTimer(UUID itemID, float sec)
        {
            Halcyon.Phlox.VM.Interpreter script;
            if (_allScripts.TryGetValue(itemID, out script))
            {
                script.ScriptState.TimerInterval = (int)(sec * 1000);
                this.ScriptSetTimer(script);
            }
        }

        internal void PostSyscallReturn(UUID itemId, object retValue, int delay)
        {
            SyscallReturn sysReturn = new SyscallReturn { ItemId = itemId, ReturnValue = retValue, Delay = delay };
            lock (_pendingSyscallReturns)
            {
                _pendingSyscallReturns.Enqueue(sysReturn);
            }

            _workArrived();
        }

        internal void Stop()
        {
            //intentionally left blank
        }

        internal void QueueCrossedAvatarReady(UUID uuid, UUID avatarId)
        {
            lock (_scriptsAwaitingDeferredEvents)
            {
                _scriptsAwaitingDeferredEvents.Add(Tuple.Create(uuid, avatarId));
            }

            _workArrived();
        }

        private void ProcessScriptsAwaitingDeferredEvents()
        {
            List<Tuple<UUID,UUID>> waitingScripts;
            lock (_scriptsAwaitingDeferredEvents)
            {
                if (_scriptsAwaitingDeferredEvents.Count == 0) return;

                waitingScripts = new List<Tuple<UUID,UUID>>(_scriptsAwaitingDeferredEvents);
                _scriptsAwaitingDeferredEvents.Clear();
            }

            foreach (var scriptIdUserId in waitingScripts)
            {
                Halcyon.Phlox.VM.Interpreter script;
                if (_allScripts.TryGetValue(scriptIdUserId.Item1, out script))
                {
                    script.OnGroupCrossedAvatarReady(scriptIdUserId.Item2);
                }
                else
                {
                    //defer this message
                    _deferredEvents.AddGroupCrossedAvatarsReadyEvent(scriptIdUserId);
                }
            }
        }

        internal void UpdateTouchData(UUID itemId, Halcyon.Phlox.VM.DetectVariables[] det)
        {
            lock (_pendingTouchInfoUpdates)
            {
                _pendingTouchInfoUpdates[itemId] = det;
            }
        }

        public void QueueCommand(PendingCommand cmd)
        {
            lock (_pendingCommands)
            {
                _pendingCommands.Enqueue(cmd);
            }

            _workArrived();
        }

        public void RunPendingCommands()
        {
            List<PendingCommand> waitingComamnds;
            lock (_pendingCommands)
            {
                if (_pendingCommands.Count == 0) return;

                waitingComamnds = new List<PendingCommand>(_pendingCommands);
                _pendingCommands.Clear();
            }

            foreach (PendingCommand cmd in waitingComamnds)
            {
                if (cmd.CommandType == PendingCommand.PCType.StopAllTraces)
                {
                    foreach (Halcyon.Phlox.VM.Interpreter script in _allScripts.Values)
                    {
                        script.TraceExecution = false;
                    }
                }
            }
        }
    }
}
