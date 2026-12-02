using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>One request the driver made to the viewer: the pump, the operation and the whole data as plain values.</summary>
    internal sealed class FakeRequest
    {
        public string Pump { get; init; }

        public string Op { get; init; }

        public Dictionary<string, object> Data { get; init; }

        public override string ToString()
        {
            return Pump + "." + Op;
        }
    }

    /// <summary>
    /// A test double for the viewer's end of the LEAP pipe (brief 51 stage C): it speaks the framing as the viewer does (binary LLSD with its header to the child, notation read from it), answers the stock event APIs the driver
    /// uses (<c>LLLeap</c>, <c>LLAgent</c>, <c>LLCommandDispatcher</c>, <c>LLAppViewer</c>) and the patch's <c>FSTest</c> as the contract (version 1, with <c>region_seq</c>) says, including the deferred reply of <c>move</c>, the
    /// <c>/wire</c> command events and the <c>record</c> events, and can be made to misbehave. It is built from the contract and the stock sources as read, **not from a real viewer**: nothing it does has been seen to match one.
    /// </summary>
    internal sealed partial class FakeViewer : IAsyncDisposable
    {
        public const string ReplyPump = "4f7c0d1e-reply";
        public const string CommandPump = "9a8b-leap";

        private readonly MemoryPipe _toChild = new MemoryPipe();
        private readonly MemoryPipe _fromChild = new MemoryPipe();
        private readonly object _gate = new object();
        private readonly List<FakeRequest> _requests = new List<FakeRequest>();
        private readonly List<string> _notices = new List<string>();
        private readonly List<(long channel, string text)> _chats = new List<(long, string)>();
        private readonly Dictionary<string, string> _errors = new Dictionary<string, string>();
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly Dictionary<string, int> _pumpNames = new Dictionary<string, int>();
        private Task _loop;
        private (string reply, long reqid)? _pendingMove;
        private CancellationTokenSource _moveEnds;

        /// <summary>Whether <c>getAPIs</c> lists <c>FSTest</c>.</summary>
        public bool HasFsTest { get; set; } = true;

        public int FsTestVersion { get; set; } = 1;

        public string ViewerBuild { get; set; } = "Firestorm-private 7.3.0.263231956";

        public string Grid { get; set; } = "halcyontest";

        public bool InWorld { get; set; } = true;

        /// <summary>Milliseconds a <c>move</c> holds its keys before the deferred reply (the real time is <c>seconds</c>; a test would wait that long).</summary>
        public int MoveMilliseconds { get; set; } = 20;

        /// <summary>A reply to <c>getPosition</c>: region position, and rotation as [x, y, z, w].</summary>
        public double[] Position { get; set; } = { 128.0, 64.0, 22.0 };

        public double[] Rotation { get; set; } = { 0.0, 0.0, 0.0, 1.0 };

        public string SitError { get; set; }

        public bool QuitRequested { get; private set; }

        /// <summary>Fields added to every reply: names, ids and chat the driver did not ask for and must not keep.</summary>
        public Dictionary<string, object> ExtraReplyFields { get; } = new Dictionary<string, object>();

        public string WirePump { get; private set; }

        public string RecordPump { get; private set; }

        /// <summary>When true, <c>newpump</c> answers with another name than the one asked for (the viewer makes names unique).</summary>
        public bool UniquePumpNames { get; set; }

        /// <summary>The stream the driver reads as its standard input.</summary>
        public System.IO.Stream DriverInput => _toChild.Reader;

        /// <summary>The stream the driver writes as its standard output.</summary>
        public System.IO.Stream DriverOutput => _fromChild.Writer;

        /// <summary>How many times the driver has asked the patch whether the avatar is in the world (<c>FSTest</c> <c>status</c>).</summary>
        public int StatusRequests => Volatile.Read(ref _statusRequests);

        private int _statusRequests;

        public IReadOnlyList<FakeRequest> Requests
        {
            get
            {
                lock (_gate)
                    return _requests.ToList();
            }
        }

        public IReadOnlyList<string> Notices
        {
            get
            {
                lock (_gate)
                    return _notices.ToList();
            }
        }

        public IReadOnlyList<(long channel, string text)> Chats
        {
            get
            {
                lock (_gate)
                    return _chats.ToList();
            }
        }

        /// <summary>Makes <paramref name="op"/> of <c>FSTest</c> answer <c>{ok: false, error}</c>.</summary>
        public void Fail(string op, string error)
        {
            lock (_gate)
                _errors[op] = error;
        }

        public void Heal(string op)
        {
            lock (_gate)
                _errors.Remove(op);
        }

        /// <summary>Sends the first message (the reply pump and the command pump) and starts answering.</summary>
        public void Start(bool sendFirst = true)
        {
            if (sendFirst)
                Send(ReplyPump, new Dictionary<string, object> { ["command"] = CommandPump, ["features"] = new Dictionary<string, object>() });
            _loop = Task.Run(Loop);
        }

        /// <summary>Writes a message to the child as the viewer does.</summary>
        public void Send(string pump, object data)
        {
            byte[] frame = LeapBytes.Frame(pump, data);
            lock (_gate)
                _toChild.Writer.Write(frame, 0, frame.Length);
        }

        public void SendRaw(byte[] bytes)
        {
            lock (_gate)
                _toChild.Writer.Write(bytes, 0, bytes.Length);
        }

        /// <summary>The owner typed <c>/wire command args</c>: the patch posts it to the pump <c>listen</c> named.</summary>
        public void Wire(string command, params string[] args)
        {
            string pump = WirePump ?? throw new InvalidOperationException("nothing listens");
            Send(pump, new Dictionary<string, object> { ["command"] = command, ["args"] = args.Cast<object>().ToList() });
        }

        /// <summary>One <c>record</c> event of the patch, in its contract's shape.</summary>
        public void Record(double[] position, double[] predicted, long packet, int regionSeq = 0, bool stale = false, bool full = false, double t = 1.7e15, double? correction = null, double timeDilation = 1.0)
        {
            string pump = RecordPump ?? throw new InvalidOperationException("not recording");
            double dx = position[0] - predicted[0];
            double dy = position[1] - predicted[1];
            double dz = position[2] - predicted[2];
            Send(pump, new Dictionary<string, object>
            {
                ["t_us"] = t,
                ["packet_id"] = (int)packet,
                ["region_seq"] = regionSeq,
                ["kind"] = full ? "full" : "terse",
                ["stale"] = stale,
                ["pos"] = position.Cast<object>().ToList(),
                ["vel"] = new List<object> { 3.2, 0.0, 0.0 },
                ["acc"] = new List<object> { 0.0, 0.0, 0.0 },
                ["rot"] = new List<object> { 0.0, 0.0, 0.0, 1.0 },
                ["predicted"] = predicted.Cast<object>().ToList(),
                ["correction"] = correction ?? Math.Sqrt(dx * dx + dy * dy + dz * dz),
                ["time_dilation"] = timeDilation,
            });
        }

        /// <summary>The viewer exits: the child's standard input ends.</summary>
        public void Exit()
        {
            _toChild.Writer.Dispose();
        }

        /// <summary>Waits until a request of this pump and operation has been made (at most <paramref name="milliseconds"/>), and returns the first of them after <paramref name="after"/> requests.</summary>
        public async Task<FakeRequest> WaitForAsync(string pump, string op, int milliseconds = Bound, int after = 0)
        {
            DateTime limit = DateTime.UtcNow.AddMilliseconds(milliseconds);
            while (DateTime.UtcNow < limit)
            {
                FakeRequest found = Requests.Skip(after).FirstOrDefault(r => r.Pump == pump && r.Op == op);
                if (found != null)
                    return found;
                await Task.Delay(5);
            }

            throw new TimeoutException("the driver made no " + pump + " " + op + " request; it made: " + string.Join(", ", Requests.Select(r => r.ToString())));
        }

        /// <summary>How long a test waits for a condition that is bound to come: a bound, not a delay (a wait ends the moment the condition holds), so it is generous enough for a machine under full load.</summary>
        public const int Bound = 60_000;

        /// <summary>The driver's posts (a marker, a quit request) reach the viewer after the driver has gone on: a test waits for the viewer to have seen one instead of reading the flag the moment the driver is done.</summary>
        public Task WaitForQuitAsync()
        {
            return WaitUntilAsync(() => QuitRequested, "the quit request");
        }

        public Task WaitUntilAsync(Func<bool> condition, string what, int milliseconds = Bound)
        {
            return WaitUntilAsync(condition, () => what, milliseconds);
        }

        /// <summary>As above, with the description made when the wait has failed (what the viewer was asked and told by then), not when it began.</summary>
        public async Task WaitUntilAsync(Func<bool> condition, Func<string> what, int milliseconds = Bound)
        {
            DateTime limit = DateTime.UtcNow.AddMilliseconds(milliseconds);
            while (DateTime.UtcNow < limit)
            {
                if (condition())
                    return;
                await Task.Delay(5);
            }

            throw new TimeoutException("waited for " + what());
        }

        private async Task Loop()
        {
            byte[] buffer = new byte[0];
            byte[] chunk = new byte[65536];
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    int n = await _fromChild.Reader.ReadAsync(chunk, _stop.Token).ConfigureAwait(false);
                    if (n == 0)
                        return;
                    buffer = buffer.Concat(chunk.Take(n)).ToArray();
                    int offset = 0;
                    while (LeapBytes.TryReadChildFrame(buffer, offset) is ({ } message, int next))
                    {
                        offset = next;
                        Handle(message);
                    }

                    buffer = buffer.Skip(offset).ToArray();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (System.IO.IOException)
            {
                // A reply written to the child after its pipe was closed (the test is disposing the viewer, or the viewer has exited): a real viewer that is gone answers no one, so this is the end of the loop, not a failure.
            }
        }

        private static Dictionary<string, object> Map(params (string key, object value)[] pairs)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            foreach ((string key, object value) in pairs)
                d[key] = value;
            return d;
        }

        private void Reply(Dictionary<string, object> data, Dictionary<string, object> body)
        {
            if (!data.TryGetValue("reply", out object reply) || reply is not string pump)
                return;
            if (data.TryGetValue("reqid", out object reqid))
                body["reqid"] = reqid;
            foreach (KeyValuePair<string, object> extra in ExtraReplyFields)
                body.TryAdd(extra.Key, extra.Value);
            Send(pump, body);
        }

        private void Handle(Dictionary<string, object> message)
        {
            string pump = (string)message["pump"];
            Dictionary<string, object> data = (Dictionary<string, object>)message["data"];
            string op = data.TryGetValue("op", out object o) ? o as string : null;
            if (pump == CommandPump && op == "ping")
            {
                // A test's own round trip, to know everything posted before it has been handled; not a request of the driver's, so not listed.
                Reply(data, new Dictionary<string, object>());
                return;
            }

            lock (_gate)
                _requests.Add(new FakeRequest { Pump = pump, Op = op, Data = data });

            if (pump == CommandPump)
            {
                if (op == "getAPIs")
                {
                    Dictionary<string, object> apis = Map(("LLAgent", Map(("desc", "agent"))), ("LLAppViewer", Map(("desc", "app"))), ("LLCommandDispatcher", Map(("desc", "dispatch"))), ("LLViewerControl", Map(("desc", "control"))));
                    if (HasFsTest)
                        apis["FSTest"] = Map(("desc", "the Halcyon test patch"));
                    Reply(data, apis);
                }
                else if (op == "listen")
                {
                    // The stock LLLeap listen: {status: true} (the pump the driver asked to hear is not modelled: the test posts to it itself).
                    Reply(data, Map(("status", true)));
                }
                else if (op == "newpump")
                {
                    string name = (string)data["name"];
                    if (UniquePumpNames)
                    {
                        _pumpNames.TryGetValue(name, out int count);
                        _pumpNames[name] = count + 1;
                        name += "." + (count + 1).ToString(CultureInfo.InvariantCulture);
                    }

                    Reply(data, Map(("name", name)));
                }
                else
                {
                    Reply(data, Map(("error", "unknown operation")));
                }

                return;
            }

            if (pump == "FSTest" && HasFsTest)
            {
                HandleFsTest(op, data);
                return;
            }

            if (pump == "LLCommandDispatcher" && op == "dispatch")
            {
                List<object> parameters = data.TryGetValue("params", out object p) ? p as List<object> : null;
                if ((data.TryGetValue("cmd", out object cmd) ? cmd as string : null) == "chat" && parameters != null && parameters.Count == 2)
                {
                    lock (_gate)
                        _chats.Add((Convert.ToInt64(parameters[0], CultureInfo.InvariantCulture), Uri.UnescapeDataString((string)parameters[1])));
                }

                return;
            }

            if (pump == "LLAgent")
            {
                if (op == "getPosition")
                {
                    Reply(data, Map(("region", Position.Cast<object>().ToList()), ("quat", Rotation.Cast<object>().ToList()), ("global", new List<object> { 256000.0 + Position[0], 256000.0 + Position[1], Position[2] })));
                }
                else if (op == "requestSit")
                {
                    Reply(data, SitError == null ? new Dictionary<string, object>() : Map(("error", SitError)));
                }

                return;
            }

            if (pump == "LLAppViewer" && op == "requestQuit")
            {
                QuitRequested = true;
                return;
            }

            Reply(data, Map(("error", "unknown operation")));
        }

        private void HandleFsTest(string op, Dictionary<string, object> data)
        {
            string error;
            lock (_gate)
                _errors.TryGetValue(op ?? string.Empty, out error);
            if (error != null)
            {
                Reply(data, Map(("ok", false), ("error", error)));
                return;
            }

            switch (op)
            {
                case "version":
                    {
                        Dictionary<string, object> version = Map(("ok", true), ("version", FsTestVersion), ("viewer", ViewerBuild));
                        if (HarnessVersion != 0)
                            version["harness"] = HarnessVersion;
                        Reply(data, version);
                    }
                    break;
                case "status":
                    Interlocked.Increment(ref _statusRequests);
                    Reply(data, Map(("ok", true), ("grid", Grid), ("in_world", InWorld), ("moving", _pendingMove != null), ("recording", RecordPump != null)));
                    break;
                case "listen":
                    WirePump = (string)data["pump"];
                    Reply(data, Map(("ok", true)));
                    break;
                case "notify":
                    if (!InWorld)
                    {
                        // The patch refuses a local line before the avatar is in the world (the chat is not up).
                        Reply(data, Map(("ok", false), ("error", "not in world")));
                        break;
                    }

                    lock (_gate)
                        _notices.Add((string)data["text"]);
                    Reply(data, Map(("ok", true)));
                    break;
                case "move":
                    StartMove(data);
                    break;
                case "stop":
                    EndMove("stopped");
                    Reply(data, Map(("ok", true)));
                    break;
                case "record":
                    RecordPump = data["on"] is true ? (string)data["pump"] : null;
                    Reply(data, Map(("ok", true)));
                    break;
                case "fly":
                case "run":
                case "jump":
                    Reply(data, Map(("ok", true)));
                    break;
                default:
                    if (op != null && op.StartsWith("harness_", StringComparison.Ordinal))
                    {
                        HandleHarness(op, data);
                        break;
                    }

                    Reply(data, Map(("ok", false), ("error", "unknown op")));
                    break;
            }
        }

        private void StartMove(Dictionary<string, object> data)
        {
            if (_pendingMove != null)
                EndMove("replaced");
            _pendingMove = (data.TryGetValue("reply", out object r) ? r as string : null, data.TryGetValue("reqid", out object q) ? Convert.ToInt64(q, CultureInfo.InvariantCulture) : 0);
            _moveEnds = new CancellationTokenSource();
            CancellationToken token = _moveEnds.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(MoveMilliseconds, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                EndMove(null);
            });
        }

        /// <summary>The deferred reply of a move: {ok: true} after the time, or {ok: false, error} when it was replaced or stopped.</summary>
        private void EndMove(string error)
        {
            (string reply, long reqid)? pending;
            lock (_gate)
            {
                pending = _pendingMove;
                _pendingMove = null;
            }

            if (pending == null)
                return;
            _moveEnds?.Cancel();
            Dictionary<string, object> body = error == null ? Map(("ok", true)) : Map(("ok", false), ("error", error));
            body["reqid"] = (int)pending.Value.reqid;
            if (pending.Value.reply != null)
                Send(pending.Value.reply, body);
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _toChild.Writer.Dispose();
            _fromChild.Writer.Dispose();
            if (_loop != null)
            {
                try
                {
                    await _loop.ConfigureAwait(false);
                }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or System.IO.IOException)
                {
                }
            }
        }
    }
}
