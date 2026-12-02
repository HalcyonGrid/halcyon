using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;

using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using LibreMetaverse;

namespace Halcyon.Phlox.Tests.Harness
{
    /// <summary>
    /// Runs a compiled program on the VM and writes down what it did, so that a program compiled by an older compiler can be run by a newer VM and the two records compared
    /// (the "VM keeps running old programs" guard, ADR 0047 amendment 2026-11-24). It uses only the VM's public surface that every version of the engine has, because the
    /// recorded fixtures were made with it by the build that compiled them.
    /// <para>
    /// The host is a stand-in: every <c>ISystemAPI</c> call whose name starts with <c>ll</c> or <c>iw</c> is written to the log with its arguments, and answers from a small table (the list and string
    /// functions, the detected-event functions) or with the default of its return type. The harness then drives the script as the scheduler does: one scheduling unit per
    /// <see cref="Advance"/> (an event run to its end, a sleep woken, the next queued event started), the events of a fixed battery delivered in a fixed order to each state that has a handler.
    /// Nothing depends on the clock or on chance.
    /// </para>
    /// </summary>
    public sealed class ScriptRun
    {
        /// <summary>The events delivered after the state entry, in order, over and over (<see cref="Rounds"/> times). A timer event is delivered only while the script has a timer set.</summary>
        private static readonly SupportedEventList.Events[] Battery =
        {
            SupportedEventList.Events.TIMER,
            SupportedEventList.Events.TOUCH_START,
            SupportedEventList.Events.LINK_MESSAGE,
            SupportedEventList.Events.LISTEN,
            SupportedEventList.Events.SENSOR,
            SupportedEventList.Events.NO_SENSOR,
            SupportedEventList.Events.ON_REZ,
            SupportedEventList.Events.CHANGED,
            SupportedEventList.Events.DATASERVER,
            SupportedEventList.Events.ATTACH,
            SupportedEventList.Events.RUN_TIME_PERMISSIONS,
            SupportedEventList.Events.COLLISION_START,
            SupportedEventList.Events.TOUCH_END,
        };

        public const int Rounds = 2;

        /// <summary>The ceiling of instructions in one scheduling unit (a script that never yields is recorded as having hit it).</summary>
        private const int MaxTicks = 2_000_000;

        /// <summary>The ceiling of sleeps woken in a whole run: a script that loops on <c>llSleep</c> is stopped after this many, recorded.</summary>
        public const int MaxWakes = 6;

        private const string OwnerKey = "11111111-1111-1111-1111-111111111111";
        private const string SelfKey = "22222222-2222-2222-2222-222222222222";
        private const string OtherKey = "33333333-3333-3333-3333-333333333333";

        private readonly SyscallShim _shim;

        public Interpreter Interpreter { get; }

        /// <summary>What the script did, one line each.</summary>
        public List<string> Log { get; } = new List<string>();

        /// <summary>The position in the battery (the slot the next event comes from); with <see cref="Wakes"/> it is what a restored run is told to carry on from.</summary>
        public int BatteryPosition { get; set; }

        public int Wakes { get; set; }

        public bool Finished { get; private set; }

        private ScriptRun(CompiledScript script, RuntimeState state)
        {
            _shim = new SyscallShim(call => call());
            _shim.SystemAPI = Recorder.Create(this);

            Interpreter = state == null ? new Interpreter(script, _shim) : new Interpreter(script, state, _shim);
            _shim.Interpreter = Interpreter;
            Interpreter.OnStateChg += OnStateChange;
        }

        /// <summary>A new script, as the scheduler starts one that has no state: running, the global initialisers run from instruction 0, then its state entry.</summary>
        public static ScriptRun Start(CompiledScript script)
        {
            ScriptRun run = new ScriptRun(script, null);
            run.Interpreter.ScriptState.RunState = RuntimeState.Status.Running;
            run.RunToIdle();
            run.State.EventQueue.AddLast(new PostedEvent { EventType = SupportedEventList.Events.STATE_ENTRY, Args = new object[0] });
            return run;
        }

        /// <summary>A script restored onto <paramref name="state"/> (the state as the loader accepted it), carrying on from the battery position and wake count it was saved at.</summary>
        public static ScriptRun Restore(CompiledScript script, RuntimeState state, int batteryPosition, int wakes)
        {
            return new ScriptRun(script, state) { BatteryPosition = batteryPosition, Wakes = wakes };
        }

        internal RuntimeState State => Interpreter.ScriptState;

        private void OnStateChange(Interpreter script, int newState)
        {
            Log.Add("state " + newState.ToString(CultureInfo.InvariantCulture));
            State.StateChangePrep();
            State.TimerInterval = 0;
            State.EventQueue.AddLast(new PostedEvent { EventType = SupportedEventList.Events.STATE_EXIT, Args = new object[0] });
            State.EventQueue.AddLast(new PostedEvent { EventType = SupportedEventList.Events.STATE_ENTRY, Args = new object[0], TransitionToState = newState });
        }

        /// <summary>Runs one scheduling unit. False when there is nothing left to do.</summary>
        public bool Advance()
        {
            if (Finished)
                return false;

            switch (State.RunState)
            {
                case RuntimeState.Status.Running:
                    RunToIdle();
                    return !Finished;

                case RuntimeState.Status.Sleeping:
                    if (Wakes >= MaxWakes)
                    {
                        Log.Add("stopped: " + MaxWakes.ToString(CultureInfo.InvariantCulture) + " sleeps woken");
                        Finished = true;
                        return false;
                    }
                    Wakes++;
                    Log.Add("wake");
                    State.RunState = RuntimeState.Status.Running;
                    return true;

                case RuntimeState.Status.Waiting:
                    return StartNextEvent();

                default:
                    Log.Add("stopped: " + State.RunState);
                    Finished = true;
                    return false;
            }
        }

        /// <summary>Runs to the end (or to the ceilings), and writes the final state to the log.</summary>
        public void RunAll()
        {
            while (Advance())
            {
            }

            Log.Add(Describe());
        }

        /// <summary>The state of the script as a line: its LSL state, run state, timer, listens and every global.</summary>
        public string Describe()
        {
            StringBuilder text = new StringBuilder();
            text.Append("final state=").Append(State.LSLState.ToString(CultureInfo.InvariantCulture));
            text.Append(" run=").Append(State.RunState);
            text.Append(" timer=").Append(State.TimerInterval.ToString(CultureInfo.InvariantCulture));
            text.Append(" listens=").Append(State.ActiveListens == null ? 0 : State.ActiveListens.Count);
            text.Append(" globals=[");
            for (int i = 0; i < State.Globals.Length; i++)
            {
                if (i > 0)
                    text.Append(", ");
                text.Append(Format(State.Globals[i]));
            }
            text.Append(']');
            return text.ToString();
        }

        private void RunToIdle()
        {
            int ticks = 0;
            while (State.RunState == RuntimeState.Status.Running)
            {
                if (++ticks > MaxTicks)
                {
                    Log.Add("stopped: instruction ceiling");
                    Finished = true;
                    return;
                }

                Interpreter.Tick();
            }
        }

        private bool StartNextEvent()
        {
            while (true)
            {
                PostedEvent next;
                if (State.EventQueue.Count > 0)
                {
                    next = State.EventQueue.First.Value;
                    State.EventQueue.RemoveFirst();
                }
                else
                {
                    next = NextBatteryEvent();
                    if (next == null)
                    {
                        Finished = true;
                        return false;
                    }
                }

                // As the scheduler does it: a state change in the event is made before the handler is looked for.
                if (next.TransitionToState != PostedEvent.NO_TRANSITION)
                    State.LSLState = next.TransitionToState;

                Halcyon.Phlox.VM.EventInfo handler = Interpreter.Script.FindEvent(State.LSLState, (int)next.EventType);
                if (handler == null || handler.NumberOfArguments != next.Args.Length)
                    continue;

                Log.Add("event " + next.EventType.ToString().ToLowerInvariant() + "(" + string.Join(", ", next.Args.Select(Format)) + ")");
                State.DoEvent(handler, next, next.Args);
                return true;
            }
        }

        private PostedEvent NextBatteryEvent()
        {
            while (BatteryPosition < Battery.Length * Rounds)
            {
                SupportedEventList.Events type = Battery[BatteryPosition % Battery.Length];
                BatteryPosition++;

                if (type == SupportedEventList.Events.TIMER && State.TimerInterval <= 0)
                    continue;
                if (Interpreter.Script.FindEvent(State.LSLState, (int)type) == null)
                    continue;

                return MakeEvent(type);
            }

            return null;
        }

        private static DetectVariables[] Detected()
        {
            return new[]
            {
                new DetectVariables
                {
                    Key = OtherKey, Name = "Alice", Owner = OtherKey, Group = OwnerKey, LinkNumber = 1, Type = 1,
                    Pos = new Vector3(1f, 2f, 3f), Vel = new Vector3(0f, 1f, 0f), Rot = new Quaternion(0f, 0f, 0f, 1f),
                    TouchFace = 0, TouchPos = new Vector3(0.5f, 0.5f, 0.5f), TouchNormal = new Vector3(0f, 0f, 1f),
                    TouchST = new Vector3(0.25f, 0.75f, 0f), TouchUV = new Vector3(0.25f, 0.75f, 0f), TouchBinormal = new Vector3(0f, 1f, 0f),
                    Grab = new Vector3(0f, 0f, 0f),
                },
            };
        }

        private static PostedEvent MakeEvent(SupportedEventList.Events type)
        {
            switch (type)
            {
                case SupportedEventList.Events.TOUCH_START:
                case SupportedEventList.Events.TOUCH_END:
                case SupportedEventList.Events.SENSOR:
                case SupportedEventList.Events.COLLISION_START:
                    return new PostedEvent { EventType = type, Args = new object[] { 1 }, DetectVars = Detected() };
                case SupportedEventList.Events.LINK_MESSAGE:
                    return new PostedEvent { EventType = type, Args = new object[] { 2, 7, "ping", OtherKey } };
                case SupportedEventList.Events.LISTEN:
                    return new PostedEvent { EventType = type, Args = new object[] { 0, "Alice", OtherKey, "hello" } };
                case SupportedEventList.Events.ON_REZ:
                    return new PostedEvent { EventType = type, Args = new object[] { 5 } };
                case SupportedEventList.Events.CHANGED:
                    return new PostedEvent { EventType = type, Args = new object[] { 1 } };
                case SupportedEventList.Events.DATASERVER:
                    return new PostedEvent { EventType = type, Args = new object[] { OtherKey, "data" } };
                case SupportedEventList.Events.ATTACH:
                    return new PostedEvent { EventType = type, Args = new object[] { OtherKey } };
                case SupportedEventList.Events.RUN_TIME_PERMISSIONS:
                    return new PostedEvent { EventType = type, Args = new object[] { 20 } };
                default:
                    return new PostedEvent { EventType = type, Args = new object[0] };
            }
        }

        // ---- the record -------------------------------------------------------------------------------------------------------------------

        /// <summary>A value as a line of the record: its type and its text, floats in round-trip form, lists by entry.</summary>
        public static string Format(object value)
        {
            switch (value)
            {
                case null: return "null";
                case int i: return "i:" + i.ToString(CultureInfo.InvariantCulture);
                case float f: return "f:" + f.ToString("R", CultureInfo.InvariantCulture);
                case string s: return "s:\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t") + "\"";
                case Vector3 v: return "v:<" + Float(v.X) + "," + Float(v.Y) + "," + Float(v.Z) + ">";
                case Quaternion q: return "r:<" + Float(q.X) + "," + Float(q.Y) + "," + Float(q.Z) + "," + Float(q.W) + ">";
                case LSLList l: return "l:[" + string.Join(", ", l.Data.Select(Format)) + "]";
                default: return value.GetType().Name + ":" + Convert.ToString(value, CultureInfo.InvariantCulture);
            }
        }

        private static string Float(float f) => f.ToString("R", CultureInfo.InvariantCulture);

        /// <summary>The text an <c>llList2String</c> gives for an entry, the way the real one writes the types (a float with six decimals).</summary>
        private static string AsText(object value)
        {
            switch (value)
            {
                case null: return "";
                case float f: return f.ToString("F6", CultureInfo.InvariantCulture);
                case Vector3 v: return "<" + v.X.ToString("F5", CultureInfo.InvariantCulture) + ", " + v.Y.ToString("F5", CultureInfo.InvariantCulture) + ", " + v.Z.ToString("F5", CultureInfo.InvariantCulture) + ">";
                case Quaternion q: return "<" + q.X.ToString("F5", CultureInfo.InvariantCulture) + ", " + q.Y.ToString("F5", CultureInfo.InvariantCulture) + ", " + q.Z.ToString("F5", CultureInfo.InvariantCulture) + ", " + q.W.ToString("F5", CultureInfo.InvariantCulture) + ">";
                default: return Convert.ToString(value, CultureInfo.InvariantCulture);
            }
        }

        /// <summary>The stand-in host: every call is written to the run's log, and answers from a small table or with the default of its type.</summary>
        public class Recorder : DispatchProxy
        {
            private ScriptRun _run;

            internal static ISystemAPI Create(ScriptRun run)
            {
                ISystemAPI proxy = DispatchProxy.Create<ISystemAPI, Recorder>();
                ((Recorder)(object)proxy)._run = run;
                return proxy;
            }

            protected override object Invoke(MethodInfo method, object[] args)
            {
                string name = method.Name;
                if (name.StartsWith("ll", StringComparison.Ordinal) || name.StartsWith("iw", StringComparison.Ordinal) || (name.StartsWith("hal", StringComparison.Ordinal) && name.Length > 3 && char.IsUpper(name[3])))
                    _run.Log.Add("call " + name + "(" + string.Join(", ", args.Select(Format)) + ")");

                object answer;
                if (TryAnswer(name, args, out answer))
                    return answer;

                return DefaultOf(method.ReturnType);
            }

            private static object DefaultOf(Type type)
            {
                if (type == typeof(void)) return null;
                if (type == typeof(string)) return "";
                if (type == typeof(LSLList)) return new LSLList();
                if (type == typeof(Quaternion)) return Quaternion.Identity;
                if (type.IsValueType) return Activator.CreateInstance(type);
                return null;
            }

            private static object Entry(LSLList list, int index)
            {
                object[] data = list.Data;
                if (index < 0)
                    index += data.Length;
                return index >= 0 && index < data.Length ? data[index] : null;
            }

            private static LSLList Make(IEnumerable<object> entries) => new LSLList(new List<object>(entries));

            private static int Clamp(int index, int length) => index < 0 ? index + length : index;

            private static string Substring(string text, int start, int end)
            {
                start = Clamp(start, text.Length);
                end = Clamp(end, text.Length);
                if (text.Length == 0 || start > end)
                    return "";
                start = Math.Max(0, start);
                end = Math.Min(text.Length - 1, end);
                return start > end ? "" : text.Substring(start, end - start + 1);
            }

            private static LSLList Sublist(LSLList list, int start, int end)
            {
                object[] data = list.Data;
                start = Clamp(start, data.Length);
                end = Clamp(end, data.Length);
                if (data.Length == 0 || start > end)
                    return new LSLList();
                start = Math.Max(0, start);
                end = Math.Min(data.Length - 1, end);
                return start > end ? new LSLList() : Make(data.Skip(start).Take(end - start + 1));
            }

            private bool TryAnswer(string name, object[] a, out object answer)
            {
                RuntimeState state = _run.State;
                switch (name)
                {
                    case "llGetOwner": answer = OwnerKey; return true;
                    case "llGetKey": answer = SelfKey; return true;
                    case "llGetOwnerKey": answer = OwnerKey; return true;
                    case "llGetUnixTime": answer = 1_000_000; return true;
                    case "llGetListLength": answer = ((LSLList)a[0]).Length; return true;
                    case "llStringLength": answer = ((string)a[0]).Length; return true;
                    case "llToUpper": answer = ((string)a[0]).ToUpperInvariant(); return true;
                    case "llToLower": answer = ((string)a[0]).ToLowerInvariant(); return true;
                    case "llGetSubString": answer = Substring((string)a[0], (int)a[1], (int)a[2]); return true;
                    case "llSubStringIndex": answer = ((string)a[0]).IndexOf((string)a[1], StringComparison.Ordinal); return true;
                    case "llList2String": answer = AsText(Entry((LSLList)a[0], (int)a[1])); return true;
                    case "llList2Key": answer = AsText(Entry((LSLList)a[0], (int)a[1])); return true;
                    case "llList2Integer":
                        {
                            object entry = Entry((LSLList)a[0], (int)a[1]);
                            answer = entry is int i ? i : entry is float f ? (int)f : 0;
                            return true;
                        }
                    case "llList2Float":
                        {
                            object entry = Entry((LSLList)a[0], (int)a[1]);
                            answer = entry is float f ? f : entry is int i ? (float)i : 0f;
                            return true;
                        }
                    case "llList2Vector": answer = Entry((LSLList)a[0], (int)a[1]) is Vector3 v ? v : Vector3.Zero; return true;
                    case "llList2Rot": answer = Entry((LSLList)a[0], (int)a[1]) is Quaternion q ? q : Quaternion.Identity; return true;
                    case "llList2List": answer = Sublist((LSLList)a[0], (int)a[1], (int)a[2]); return true;
                    case "llGetListEntryType":
                        {
                            object entry = Entry((LSLList)a[0], (int)a[1]);
                            answer = entry is int ? 1 : entry is float ? 2 : entry is string ? 3 : entry is Vector3 ? 5 : entry is Quaternion ? 6 : 0;
                            return true;
                        }
                    case "llList2CSV": answer = string.Join(",", ((LSLList)a[0]).Data.Select(AsText)); return true;
                    case "llCSV2List": answer = Make(((string)a[0]).Split(',').Cast<object>()); return true;
                    case "llDumpList2String": answer = string.Join((string)a[1], ((LSLList)a[0]).Data.Select(AsText)); return true;
                    case "llDeleteSubList":
                        {
                            LSLList list = (LSLList)a[0];
                            int start = Clamp((int)a[1], list.Length), end = Clamp((int)a[2], list.Length);
                            answer = Make(list.Data.Where((e, i) => !(i >= start && i <= end)));
                            return true;
                        }
                    case "llListInsertList":
                        {
                            List<object> into = new List<object>(((LSLList)a[0]).Data);
                            int at = Math.Max(0, Math.Min(into.Count, Clamp((int)a[2], into.Count)));
                            into.InsertRange(at, ((LSLList)a[1]).Data);
                            answer = Make(into);
                            return true;
                        }
                    case "llListFindList":
                        {
                            object[] haystack = ((LSLList)a[0]).Data, needle = ((LSLList)a[1]).Data;
                            int found = -1;
                            for (int i = 0; found < 0 && needle.Length > 0 && i + needle.Length <= haystack.Length; i++)
                                if (Enumerable.Range(0, needle.Length).All(j => Equals(haystack[i + j], needle[j])))
                                    found = i;
                            answer = found;
                            return true;
                        }
                    case "llParseString2List":
                        {
                            string[] separators = ((LSLList)a[1]).Data.Select(AsText).Where(s => s.Length > 0).ToArray();
                            string[] parts = separators.Length == 0 ? new[] { (string)a[0] } : ((string)a[0]).Split(separators, StringSplitOptions.RemoveEmptyEntries);
                            answer = Make(parts.Cast<object>());
                            return true;
                        }
                    case "llSleep":
                        {
                            float seconds = (float)a[0];
                            if (seconds > 0f)
                            {
                                state.NextWakeup = 1000UL * (ulong)(_run.Wakes + 1);
                                state.RunState = RuntimeState.Status.Sleeping;
                            }
                            answer = null;
                            return true;
                        }
                    case "llSetTimerEvent":
                        state.TimerInterval = (int)((float)a[0] * 1000f);
                        answer = null;
                        return true;
                    case "llListen":
                        {
                            int handle = 1000 + state.ActiveListens.Count;
                            state.AddActiveListen(new ActiveListen { Handle = handle, Channel = (int)a[0], Name = (string)a[1], Key = (string)a[2], Message = (string)a[3] });
                            answer = handle;
                            return true;
                        }
                    case "llListenRemove":
                        state.RemoveListen((int)a[0]);
                        answer = null;
                        return true;
                    case "llDetectedName": answer = Detected(state, (int)a[0])?.Name ?? ""; return true;
                    case "llDetectedKey": answer = Detected(state, (int)a[0])?.Key ?? ""; return true;
                    case "llDetectedOwner": answer = Detected(state, (int)a[0])?.Owner ?? ""; return true;
                    case "llDetectedType": answer = Detected(state, (int)a[0])?.Type ?? 0; return true;
                    case "llDetectedLinkNumber": answer = Detected(state, (int)a[0])?.LinkNumber ?? 0; return true;
                    case "llDetectedPos": answer = Detected(state, (int)a[0])?.Pos ?? Vector3.Zero; return true;
                }

                answer = null;
                return false;
            }

            private static DetectVariables Detected(RuntimeState state, int index) => state.GetDetectVariables(index);
        }
    }
}
