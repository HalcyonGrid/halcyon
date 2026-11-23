using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>One item of a fake harness object's contents.</summary>
    internal sealed class FakeItem
    {
        public string Name { get; init; }

        public string Type { get; init; }

        public string Text { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public bool Running { get; set; }
    }

    /// <summary>An object the fake patch rezzed: a handle, what it was made from, its contents and whether the viewer has it in view.</summary>
    internal sealed class FakeHarnessObject
    {
        public int Handle { get; init; }

        public string Label { get; init; }

        public string Kind { get; init; }

        public string Item { get; init; }

        public double[] Size { get; init; }

        public bool InView { get; set; } = true;

        public bool Busy { get; set; }

        public int Puts { get; set; }

        public int Touches { get; set; }

        public List<FakeItem> Items { get; } = new List<FakeItem>();

        public FakeItem Find(string name)
        {
            return Items.FirstOrDefault(i => i.Name == name);
        }
    }

    /// <summary>
    /// The harness operations of the patch (brief 66, <c>FSTest</c> version 1 with <c>harness: 1</c>) in the fake viewer: the six operations with the contract's replies, errors and deferral, a table of harness objects, kits in a
    /// folder, chat events it can be told to send (and, from an object nobody rezzed, ones the driver must never forward), the retries (<c>busy</c>, <c>too soon</c>), a compile that fails, an object that leaves the view and the
    /// cleanup when the child exits. Built from the brief's contract and the patch's README as written: **not from a real viewer**.
    /// </summary>
    internal sealed partial class FakeViewer
    {
        private static readonly Regex Label = new Regex("^[a-z0-9-]{1,32}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex ItemName = new Regex("^[A-Za-z0-9_.-](?:[A-Za-z0-9 _.-]{0,61}[A-Za-z0-9_.-])?\\z", RegexOptions.CultureInvariant);

        private readonly object _harnessGate = new object();
        private readonly List<FakeHarnessObject> _harnessObjects = new List<FakeHarnessObject>();
        private readonly List<FakeHarnessObject> _leftInWorld = new List<FakeHarnessObject>();
        private readonly List<FakeHarnessObject> _deletedAtExit = new List<FakeHarnessObject>();
        private readonly List<FakeHarnessObject> _removed = new List<FakeHarnessObject>();
        private readonly Dictionary<string, int> _failTimes = new Dictionary<string, int>();
        private int _nextHandle = 1;
        private int _rezzes;
        private int _statusCalls;

        /// <summary>The <c>harness</c> field of <c>version</c>; 0 leaves it out (a viewer whose patch is older).</summary>
        public int HarnessVersion { get; set; } = 1;

        public bool CreateItemCapability { get; set; } = true;

        public bool ScriptTaskCapability { get; set; } = true;

        public bool NotecardTaskCapability { get; set; } = true;

        /// <summary>When true every harness operation answers <c>honoured only from a LEAP child</c>.</summary>
        public bool NoLeapChild { get; set; }

        /// <summary>The first this many <c>harness_status</c> replies report <c>create_item</c> as <c>unknown</c> (the patch has not yet learned the region's capabilities); 0 never does. Use int.MaxValue for always.</summary>
        public int CapabilitiesUnknownFor { get; set; }

        /// <summary>What <c>harness_status</c> says the patch has dropped from the chat since it was turned on.</summary>
        public int DroppedLines { get; set; }

        /// <summary>The first this many touches are accepted (<c>ok</c>) and never reach the script: ObjectGrab goes out over unreliable UDP.</summary>
        public int IgnoreTouches { get; set; }

        /// <summary>A touch sends the object out of the viewer's view, as a probe that moves its object far away does: its lines are still forwarded, and it cannot be deleted.</summary>
        public bool MoveOutOfViewOnTouch { get; set; }

        /// <summary>Handles of objects <c>harness_status</c> reports as orphans: harness objects nobody holds a handle for any more.</summary>
        public HashSet<int> Orphans { get; } = new HashSet<int>();

        /// <summary>An object the viewer has as an orphan of an earlier child; returns its handle.</summary>
        public int AddOrphan()
        {
            lock (_harnessGate)
            {
                FakeHarnessObject o = new FakeHarnessObject { Handle = _nextHandle++, Label = "orphan", Kind = "box", Size = new[] { 0.5, 0.5, 0.5 } };
                _harnessObjects.Add(o);
                Orphans.Add(o.Handle);
                return o.Handle;
            }
        }

        /// <summary>Makes the next <paramref name="times"/> harness_rez requests answer <c>objects still loading</c>.</summary>
        public void ObjectsLoadingFor(int times)
        {
            FailTimes("harness_rez", "objects still loading", times);
        }

        /// <summary><c>absent</c>, <c>loading</c> or <c>ready</c>: the state of the kit folder.</summary>
        public string KitState { get; set; } = "ready";

        /// <summary>The objects in the kit folder by name, and the items each already holds. A kit object whose name is in <see cref="NotCopyable"/> is refused.</summary>
        public Dictionary<string, List<FakeItem>> Kit { get; } = new Dictionary<string, List<FakeItem>>(StringComparer.Ordinal);

        public HashSet<string> NotCopyable { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The deferred rez reply: <c>null</c> is success; any other text is the error it replies with (with the handle, as a <c>timed out</c> does).</summary>
        public string RezDeferredError { get; set; }

        public string PutDeferredError { get; set; }

        /// <summary>Whether a script put is compiled, and the lines the compiler says when it is not.</summary>
        public bool CompileOk { get; set; } = true;

        public List<string> CompileErrorLines { get; } = new List<string> { "(1, 1) : ERROR : Syntax error" };

        /// <summary>False makes <c>harness_remove</c> reply <c>deleted: false</c> and leave the object in the world.</summary>
        public bool RemoveDeletes { get; set; } = true;

        public int HarnessDelayMilliseconds { get; set; } = 1;

        /// <summary>What a script prints when it starts, and when it is touched: <c>(kind, text)</c> in order, each said after the one before. They are forwarded as chat events while the chat is on.</summary>
        public List<(string kind, string text)> ScriptStartLines { get; } = new List<(string, string)>();

        public List<(string kind, string text)> TouchLines { get; } = new List<(string, string)>();

        public string ChatPump { get; private set; }

        public bool ChatOn { get; private set; }

        public bool ChatDebug { get; private set; } = true;

        public IReadOnlyList<FakeHarnessObject> HarnessObjects
        {
            get
            {
                lock (_harnessGate)
                    return _harnessObjects.ToList();
            }
        }

        public IReadOnlyList<FakeHarnessObject> RemovedObjects
        {
            get
            {
                lock (_harnessGate)
                    return _removed.ToList();
            }
        }

        public IReadOnlyList<FakeHarnessObject> LeftInWorld
        {
            get
            {
                lock (_harnessGate)
                    return _leftInWorld.ToList();
            }
        }

        public IReadOnlyList<FakeHarnessObject> DeletedAtChildExit
        {
            get
            {
                lock (_harnessGate)
                    return _deletedAtExit.ToList();
            }
        }

        public IReadOnlyList<FakeRequest> HarnessRequests => Requests.Where(r => r.Pump == "FSTest" && r.Op != null && r.Op.StartsWith("harness_", StringComparison.Ordinal)).ToList();

        /// <summary>Makes the next <paramref name="times"/> requests of <paramref name="op"/> answer <c>{ok: false, error}</c>, then lets it through.</summary>
        public void FailTimes(string op, string error, int times)
        {
            lock (_harnessGate)
                _failTimes[op + "|" + error] = times;
        }

        /// <summary>An object in the kit folder, with the items it already holds.</summary>
        public void AddKitObject(string name, params FakeItem[] items)
        {
            Kit[name] = items.ToList();
        }

        public static FakeItem Notecard(string name, string text = "")
        {
            return new FakeItem { Name = name, Type = "notecard", Text = text };
        }

        public static FakeItem Script(string name, bool running = false)
        {
            return new FakeItem { Name = name, Type = "script", Text = "default{}", Running = running };
        }

        /// <summary>The object leaves the viewer's view (a probe that moved it far, a teleport): it stays a harness object, its lines are still forwarded.</summary>
        public void MoveOutOfView(int handle)
        {
            lock (_harnessGate)
            {
                FakeHarnessObject o = _harnessObjects.FirstOrDefault(x => x.Handle == handle);
                if (o != null)
                    o.InView = false;
            }
        }

        /// <summary>A chat line from an object, as the patch would post it to the pump <c>harness_chat on</c> named: only while the chat is on, and the debug lines only when asked for.</summary>
        public void SendChat(int handle, string kind, string text)
        {
            string pump;
            lock (_harnessGate)
            {
                if (!ChatOn || ChatPump == null || (kind == "debug" && !ChatDebug))
                    return;
                pump = ChatPump;
            }

            Send(pump, new Dictionary<string, object> { ["object"] = handle, ["kind"] = kind, ["text"] = text });
        }

        /// <summary>A chat event exactly as given, for a hostile or damaged viewer: whatever the test puts in it.</summary>
        public void SendRawChatEvent(Dictionary<string, object> body)
        {
            string pump = ChatPump ?? throw new InvalidOperationException("the chat is not on");
            Send(pump, body);
        }

        /// <summary>The LEAP child that asked has exited: the patch deletes every harness object still in view (to the Trash) and stops the chat. An object out of view stays in the world.</summary>
        public void ChildExit()
        {
            lock (_harnessGate)
            {
                ChatOn = false;
                foreach (FakeHarnessObject o in _harnessObjects.ToList())
                {
                    if (o.InView)
                    {
                        _harnessObjects.Remove(o);
                        _deletedAtExit.Add(o);
                    }
                }
            }
        }

        private bool TakeFailure(string op, out string error)
        {
            lock (_harnessGate)
            {
                foreach (string key in _failTimes.Keys.ToList())
                {
                    if (key.StartsWith(op + "|", StringComparison.Ordinal) && _failTimes[key] > 0)
                    {
                        _failTimes[key]--;
                        error = key.Substring(op.Length + 1);
                        return true;
                    }
                }
            }

            error = null;
            return false;
        }

        private void ReplyLater(Dictionary<string, object> request, Dictionary<string, object> body, Action beforeSend = null)
        {
            string pump = request.TryGetValue("reply", out object r) ? r as string : null;
            object reqid = request.TryGetValue("reqid", out object q) ? q : null;
            if (pump == null)
                return;
            int delay = HarnessDelayMilliseconds;
            _ = Task.Run(async () =>
            {
                await Task.Delay(delay).ConfigureAwait(false);
                beforeSend?.Invoke();
                if (reqid != null)
                    body["reqid"] = reqid;
                foreach (KeyValuePair<string, object> extra in ExtraReplyFields)
                    body.TryAdd(extra.Key, extra.Value);
                Send(pump, body);
            });
        }

        private void Refuse(Dictionary<string, object> data, string error)
        {
            Reply(data, Map(("ok", false), ("error", error)));
        }

        private static bool Real(object value, double fallback, double lo, double hi, out double result)
        {
            result = fallback;
            if (value == null)
                return true;
            if (value is int i)
                result = i;
            else if (value is double d)
                result = d;
            else
                return false;
            return result >= lo && result <= hi;
        }

        private FakeHarnessObject Find(Dictionary<string, object> data, out string error)
        {
            error = null;
            if (!data.TryGetValue("object", out object handle) || handle is not int h)
            {
                error = "unknown object";
                return null;
            }

            lock (_harnessGate)
            {
                FakeHarnessObject o = _harnessObjects.FirstOrDefault(x => x.Handle == h);
                if (o == null)
                    error = "unknown object";
                return o;
            }
        }

        private void HandleHarness(string op, Dictionary<string, object> data)
        {
            if (NoLeapChild)
            {
                Refuse(data, "honoured only from a LEAP child");
                return;
            }

            if (TakeFailure(op, out string forced))
            {
                Refuse(data, forced);
                return;
            }

            switch (op)
            {
                case "harness_status":
                    Status(data);
                    break;
                case "harness_rez":
                    Rez(data);
                    break;
                case "harness_put":
                    Put(data);
                    break;
                case "harness_touch":
                    Touch(data);
                    break;
                case "harness_chat":
                    Chat(data);
                    break;
                case "harness_remove":
                    Remove(data);
                    break;
                default:
                    Refuse(data, "unknown op");
                    break;
            }
        }

        private void Status(Dictionary<string, object> data)
        {
            List<object> objects;
            lock (_harnessGate)
            {
                objects = _harnessObjects.Select(o => (object)Map(("object", o.Handle), ("ready", true), ("busy", o.Busy), ("in_view", o.InView), ("orphan", Orphans.Contains(o.Handle)))).ToList();
            }

            bool unknown = _statusCalls++ < CapabilitiesUnknownFor;

            Reply(data, Map(
                ("ok", true),
                ("in_world", InWorld),
                ("caps", Map(("create_item", unknown ? "unknown" : CreateItemCapability), ("script_task", ScriptTaskCapability), ("notecard_task", NotecardTaskCapability))),
                ("kit", KitState),
                ("objects", objects),
                ("rezzing", false),
                ("rezzes_left", 100 - _rezzes),
                ("chat", ChatOn),
                ("dropped", DroppedLines)));
        }

        private void Rez(Dictionary<string, object> data)
        {
            if (!InWorld)
            {
                Refuse(data, "not in world");
                return;
            }

            lock (_harnessGate)
            {
                if (_harnessObjects.Count >= 4)
                {
                    Refuse(data, "too many objects");
                    return;
                }

                if (_rezzes >= 100)
                {
                    Refuse(data, "rez limit reached");
                    return;
                }
            }

            if (data.TryGetValue("label", out object l) ? l is not string label || !Label.IsMatch(label) : true)
            {
                Refuse(data, "bad label");
                return;
            }

            string kind = data.TryGetValue("kind", out object k) ? k as string : "box";
            if (kind != "box" && kind != "kit")
            {
                Refuse(data, "bad kind");
                return;
            }

            if (!Real(data.GetValueOrDefault("forward"), 2, 0.5, 5, out _) || !Real(data.GetValueOrDefault("up"), 0, -1, 3, out _))
            {
                Refuse(data, "bad offset");
                return;
            }

            double[] size = { 0.5, 0.5, 0.5 };
            string item = null;
            if (kind == "box")
            {
                if (data.TryGetValue("size", out object s))
                {
                    if (s is not List<object> list || list.Count != 3 || !list.All(x => Real(x, 0, 0.01, 10, out _) && x != null))
                    {
                        Refuse(data, "bad size");
                        return;
                    }

                    size = list.Select(x => Convert.ToDouble(x, CultureInfo.InvariantCulture)).ToArray();
                }
            }
            else
            {
                item = data.TryGetValue("item", out object it) ? it as string : null;
                if (item == null || !ItemName.IsMatch(item))
                {
                    Refuse(data, "bad item");
                    return;
                }

                if (KitState == "absent")
                {
                    Refuse(data, "kit folder not found");
                    return;
                }

                if (KitState == "loading")
                {
                    Refuse(data, "kit folder loading");
                    return;
                }

                if (!Kit.ContainsKey(item))
                {
                    Refuse(data, "kit item not found");
                    return;
                }

                if (NotCopyable.Contains(item))
                {
                    Refuse(data, "kit item not a copyable object");
                    return;
                }
            }

            FakeHarnessObject created;
            lock (_harnessGate)
            {
                created = new FakeHarnessObject { Handle = _nextHandle++, Label = (string)data["label"], Kind = kind, Item = item, Size = size };
                if (kind == "kit")
                {
                    foreach (FakeItem i in Kit[item])
                        created.Items.Add(new FakeItem { Name = i.Name, Type = i.Type, Text = i.Text, Description = i.Description, Running = i.Running });
                }

                _rezzes++;
                if (RezDeferredError == null || RezDeferredError == "timed out")
                    _harnessObjects.Add(created);
            }

            if (RezDeferredError != null)
            {
                Dictionary<string, object> failure = Map(("ok", false), ("error", RezDeferredError));
                if (RezDeferredError == "timed out")
                    failure["object"] = created.Handle;
                ReplyLater(data, failure);
                return;
            }

            ReplyLater(data, Map(("ok", true), ("object", created.Handle)));
        }

        private void Put(Dictionary<string, object> data)
        {
            FakeHarnessObject o = Find(data, out string error);
            if (o == null)
            {
                Refuse(data, error);
                return;
            }

            if (!o.InView)
            {
                Refuse(data, "object not in view");
                return;
            }

            lock (_harnessGate)
            {
                if (o.Busy)
                {
                    Refuse(data, "busy");
                    return;
                }

                if (o.Puts >= 64)
                {
                    Refuse(data, "put limit reached");
                    return;
                }
            }

            string type = data.TryGetValue("type", out object t) ? t as string : null;
            if (type != "notecard" && type != "script")
            {
                Refuse(data, "bad type");
                return;
            }

            string name = data.TryGetValue("name", out object n) ? n as string : null;
            if (name == null || !ItemName.IsMatch(name))
            {
                Refuse(data, "bad name");
                return;
            }

            string description = string.Empty;
            if (data.TryGetValue("description", out object d))
            {
                description = d as string;
                if (description == null || description.Length > 127 || (description.Length > 0 && !Regex.IsMatch(description, "^[A-Za-z0-9_.-](?:[A-Za-z0-9 _.-]{0,125}[A-Za-z0-9_.-])?\\z")))
                {
                    Refuse(data, "bad description");
                    return;
                }
            }

            string text = data.TryGetValue("text", out object x) ? x as string : null;
            int bytes = text == null ? -1 : System.Text.Encoding.UTF8.GetByteCount(text);
            if (text == null || text.Contains('\0', StringComparison.Ordinal) || bytes > (type == "script" ? 64000 : 63000) || (type == "script" && bytes < 1))
            {
                Refuse(data, "bad text");
                return;
            }

            bool running = true;
            if (data.TryGetValue("running", out object r))
            {
                if (type != "script" || r is not bool b)
                {
                    Refuse(data, "bad running");
                    return;
                }

                running = b;
            }

            if ((type == "script" && !ScriptTaskCapability) || (type == "notecard" && !NotecardTaskCapability))
            {
                Refuse(data, "no capability");
                return;
            }

            FakeItem existing = o.Find(name);
            if (existing != null && existing.Type != type)
            {
                Refuse(data, "name taken by another type");
                return;
            }

            if (existing == null && !CreateItemCapability)
            {
                Refuse(data, "no capability");
                return;
            }

            bool created = existing == null;
            lock (_harnessGate)
            {
                o.Busy = true;
                o.Puts++;
            }

            if (PutDeferredError != null)
            {
                lock (_harnessGate)
                    o.Busy = false;
                ReplyLater(data, Map(("ok", false), ("created", created), ("error", PutDeferredError)));
                return;
            }

            FakeItem item = existing ?? new FakeItem { Name = name, Type = type };
            item.Text = text;
            item.Description = existing == null ? description : (data.ContainsKey("description") ? description : item.Description);
            if (existing == null)
            {
                lock (_harnessGate)
                    o.Items.Add(item);
            }

            Dictionary<string, object> body = Map(("ok", true), ("created", created));
            bool startsNow = false;
            if (type == "script")
            {
                body["compiled"] = CompileOk;
                body["errors"] = CompileOk ? new List<object>() : CompileErrorLines.Cast<object>().ToList();
                item.Running = running && CompileOk;
                startsNow = item.Running;
            }

            ReplyLater(data, body, () =>
            {
                lock (_harnessGate)
                    o.Busy = false;
            });
            _ = Task.Run(async () =>
            {
                await Task.Delay(HarnessDelayMilliseconds + 1).ConfigureAwait(false);
                if (startsNow)
                    await SayLinesAsync(o.Handle, ScriptStartLines.ToList()).ConfigureAwait(false);
            });
        }

        private async Task SayLinesAsync(int handle, List<(string kind, string text)> lines)
        {
            foreach ((string kind, string text) in lines)
            {
                await Task.Delay(1).ConfigureAwait(false);
                SendChat(handle, kind, text);
            }
        }

        private void Touch(Dictionary<string, object> data)
        {
            FakeHarnessObject o = Find(data, out string error);
            if (o == null)
            {
                Refuse(data, error);
                return;
            }

            if (!o.InView)
            {
                Refuse(data, "object not in view");
                return;
            }

            lock (_harnessGate)
            {
                o.Touches++;
                if (MoveOutOfViewOnTouch)
                    o.InView = false;
            }

            Reply(data, Map(("ok", true)));
            bool lost;
            lock (_harnessGate)
                lost = o.Touches <= IgnoreTouches;
            if (!lost && o.Items.Any(i => i.Type == "script" && i.Running))
                _ = Task.Run(() => SayLinesAsync(o.Handle, TouchLines.ToList()));
        }

        private void Chat(Dictionary<string, object> data)
        {
            if (!data.TryGetValue("on", out object on) || on is not bool isOn)
            {
                Refuse(data, "chat needs [\"on\"]");
                return;
            }

            if (!isOn)
            {
                lock (_harnessGate)
                    ChatOn = false;
                Reply(data, Map(("ok", true)));
                return;
            }

            string pump = data.TryGetValue("pump", out object p) ? p as string : null;
            if (pump == null)
            {
                Refuse(data, "chat on needs [\"pump\"]");
                return;
            }

            bool debug = true;
            if (data.TryGetValue("debug", out object d))
            {
                if (d is not bool b)
                {
                    Refuse(data, "bad debug");
                    return;
                }

                debug = b;
            }

            lock (_harnessGate)
            {
                ChatOn = true;
                ChatPump = pump;
                ChatDebug = debug;
            }

            Reply(data, Map(("ok", true)));
        }

        private void Remove(Dictionary<string, object> data)
        {
            FakeHarnessObject o = Find(data, out string error);
            if (o == null)
            {
                Refuse(data, error);
                return;
            }

            lock (_harnessGate)
            {
                // An object that is out of the viewer's view cannot be deleted: it stays in the world.
                bool deleted = RemoveDeletes && o.InView;
                _harnessObjects.Remove(o);
                (deleted ? _removed : _leftInWorld).Add(o);
                Reply(data, Map(("ok", true), ("deleted", deleted)));
            }
        }
    }
}
