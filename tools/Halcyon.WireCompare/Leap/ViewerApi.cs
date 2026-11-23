using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>What an <c>FSTest</c> operation answered: <c>ok</c>, the viewer's error as a code of the closed set (never the viewer's text), and the fields of the reply.</summary>
    internal sealed class FsReply
    {
        public bool Ok { get; init; }

        /// <summary>One of <see cref="ViewerApi.ErrorCodes"/>; null when <see cref="Ok"/>.</summary>
        public string Code { get; init; }

        public LlsdMap Fields { get; init; }
    }

    /// <summary>One harness object as <c>harness_status</c> lists it: the small handle, whether its contents have arrived, whether a put is in flight and whether the viewer has it in view. No id, name or position.</summary>
    internal sealed class HarnessObjectState
    {
        public int Object { get; init; }

        public bool Ready { get; init; }

        public bool Busy { get; init; }

        public bool InView { get; init; }
    }

    /// <summary>The answer of <c>harness_status</c> read into its closed shape.</summary>
    internal sealed class HarnessStatus
    {
        public bool InWorld { get; init; }

        /// <summary>Whether the region offers the region's capability that makes an item in an object's contents: true, false, or null while the patch has not yet learned it (<c>unknown</c>).</summary>
        public bool? CreateItem { get; init; }

        public bool? ScriptTask { get; init; }

        public bool? NotecardTask { get; init; }

        /// <summary><c>absent</c>, <c>loading</c> or <c>ready</c>; <c>unknown</c> for anything else.</summary>
        public string Kit { get; init; } = "unknown";

        public IReadOnlyList<HarnessObjectState> Objects { get; init; } = Array.Empty<HarnessObjectState>();

        public bool Rezzing { get; init; }

        public int RezzesLeft { get; init; }

        public bool Chat { get; init; }

        public int Dropped { get; init; }

        /// <summary>How many objects the patch thinks it may have left standing without a handle (a rez that timed out before it was seen). A count only: the driver never asks to remove an object it has no handle for.</summary>
        public int Stray { get; init; }

        /// <summary>The patch is still looking for such an object.</summary>
        public bool Sweeping { get; init; }
    }

    /// <summary>
    /// What a harness operation answered, read into a closed shape: <c>ok</c>, the viewer's error as a code of <see cref="HarnessCodes"/> (**never the viewer's words**), and the few fields the operations have. A put's compiler lines are
    /// counted and never kept.
    /// </summary>
    internal sealed class HarnessReply
    {
        public bool Ok { get; init; }

        /// <summary>One of <see cref="HarnessCodes.All"/>; null when <see cref="Ok"/>.</summary>
        public string Code { get; init; }

        /// <summary>The handle in a rez reply (also in a failed one that carries it); 0 when there is none.</summary>
        public int Object { get; init; }

        public bool Created { get; init; }

        /// <summary>A script put's verdict; null for any other reply.</summary>
        public bool? Compiled { get; init; }

        public int CompileErrors { get; init; }

        public bool Deleted { get; init; }

        public HarnessStatus Status { get; init; }
    }

    /// <summary>One line of a harness object as the chat event carries it: its handle, <c>owner</c> or <c>debug</c>, and the text (control characters already removed by the patch, and checked again here).</summary>
    internal sealed class HarnessLine
    {
        public int Object { get; init; }

        public bool Debug { get; init; }

        public string Text { get; init; }
    }

    /// <summary>The answer of <c>FSTest</c> <c>version</c>: the contract's version, the viewer's build and the harness version (brief 66; 0 when the patch has none).</summary>
    internal sealed class FsVersion
    {
        public int Version { get; init; }

        public string Viewer { get; init; }

        public int Harness { get; init; }
    }

    /// <summary>The answer of <c>FSTest</c> <c>status</c>: the grid's id as the viewer's grid manager names it, and three flags. No region, no name, no id of a person.</summary>
    internal sealed class FsStatus
    {
        public string Grid { get; init; }

        public bool InWorld { get; init; }

        public bool Moving { get; init; }

        public bool Recording { get; init; }
    }

    /// <summary>
    /// What the driver says to the viewer, and the only things it says (brief 51 stage C): the viewer's own stock event APIs (<c>LLLeap</c>, <c>LLAgent</c>, <c>LLCommandDispatcher</c>, <c>LLAppViewer</c>) and the patch's
    /// <c>FSTest</c> (brief 57, version 1). Every reply is read into a closed shape: an error the viewer words is mapped to a code of a closed set, and what the viewer sends back that the driver did not ask for is dropped by
    /// the session. Nothing here acts on a name, an id or chat the viewer reports.
    /// </summary>
    internal sealed class ViewerApi
    {
        /// <summary>The contract's pump and version: the driver speaks <c>FSTest</c> version 1 (with the additive <c>region_seq</c> of the record) and refuses another.</summary>
        public const string FsTestPump = "FSTest";

        public const int FsTestVersion = 1;

        /// <summary>The marker channel (ADR 0041 decision 10): the one chat the driver ever sends is <c>mark &lt;name&gt;</c> on it.</summary>
        public const int MarkerChannel = 7041;

        /// <summary>The codes an <c>FSTest</c> error is mapped to (brief 57's strings, as built, and "refused" for any other). Nothing else of a viewer's error text is kept.</summary>
        public static IReadOnlyList<string> ErrorCodes { get; } = new[]
        {
            "replaced", "stopped", "teleport-in-progress", "logging-out", "disconnected", "not-in-world", "no-avatar", "viewer-exiting", "child-exited", "refused",
        };

        private readonly LeapSession _session;

        public ViewerApi(LeapSession session, TimeSpan requestTimeout)
        {
            _session = session;
            RequestTimeout = requestTimeout;
        }

        public TimeSpan RequestTimeout { get; }

        public LeapSession Session => _session;

        /// <summary>The names of the viewer's event APIs (<c>LLLeap</c> <c>getAPIs</c>): the keys of the reply but its own bookkeeping.</summary>
        public async Task<HashSet<string>> GetApisAsync(CancellationToken cancellation)
        {
            LlsdMap reply = await _session.RequestAsync(_session.CommandPump, "getAPIs", null, RequestTimeout, cancellation).ConfigureAwait(false);
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object> p in reply)
            {
                if (p.Key != "reqid" && p.Key != "error")
                    names.Add(p.Key);
            }

            return names;
        }

        /// <summary>Makes a pump in the viewer (<c>LLLeap</c> <c>newpump</c>) and returns the name it gave it; events posted to it arrive on <see cref="LeapSession.Subscribe"/>.</summary>
        public async Task<string> NewPumpAsync(string wanted, CancellationToken cancellation)
        {
            LlsdMap reply = await _session.RequestAsync(_session.CommandPump, "newpump", new LlsdMap { ["name"] = wanted }, RequestTimeout, cancellation).ConfigureAwait(false);
            if (reply["name"] is not string name || name.Length == 0 || name.Length > 200)
                throw new LeapProtocolException("The viewer made no pump.");
            return name;
        }

        public static string CodeOf(string viewerError)
        {
            return viewerError switch
            {
                "replaced" => "replaced",
                "stopped" => "stopped",
                "teleport in progress" => "teleport-in-progress",
                "logging out" => "logging-out",
                "disconnected" => "disconnected",
                "not in world" => "not-in-world",
                "no avatar or region" => "no-avatar",
                "the viewer is exiting" => "viewer-exiting",
                "the LEAP child exited" => "child-exited",
                _ => "refused",
            };
        }

        /// <summary>One <c>FSTest</c> operation and its reply. The deferred reply of <c>move</c> is awaited for as long as <paramref name="timeout"/>.</summary>
        public async Task<FsReply> FsTestAsync(string op, LlsdMap arguments, TimeSpan timeout, CancellationToken cancellation)
        {
            LlsdMap reply = await _session.RequestAsync(FsTestPump, op, arguments, timeout, cancellation).ConfigureAwait(false);
            bool ok = reply["ok"] is true;
            return new FsReply { Ok = ok, Code = ok ? null : CodeOf(reply["error"] as string), Fields = reply };
        }

        public Task<FsReply> FsTestAsync(string op, LlsdMap arguments, CancellationToken cancellation)
        {
            return FsTestAsync(op, arguments, RequestTimeout, cancellation);
        }

        /// <summary>The contract's version (0 when the reply is not a version), the viewer's build string and the harness version (0 when the patch has no harness operations).</summary>
        public async Task<FsVersion> VersionAsync(CancellationToken cancellation)
        {
            FsReply r = await FsTestAsync("version", null, cancellation).ConfigureAwait(false);
            if (!r.Ok || r.Fields["version"] is not int v)
                return new FsVersion();
            return new FsVersion { Version = v, Viewer = r.Fields["viewer"] as string, Harness = r.Fields["harness"] is int h ? h : 0 };
        }

        public async Task<FsStatus> StatusAsync(CancellationToken cancellation)
        {
            FsReply r = await FsTestAsync("status", null, cancellation).ConfigureAwait(false);
            if (!r.Ok)
                return null;
            return new FsStatus { Grid = r.Fields["grid"] as string ?? string.Empty, InWorld = r.Fields["in_world"] is true, Moving = r.Fields["moving"] is true, Recording = r.Fields["recording"] is true };
        }

        public async Task<bool> ListenAsync(string pump, CancellationToken cancellation)
        {
            return (await FsTestAsync("listen", new LlsdMap { ["pump"] = pump }, cancellation).ConfigureAwait(false)).Ok;
        }

        /// <summary>One local line in the owner's nearby chat (<c>wire: ...</c>), never sent to the region. The text is the driver's own fixed words; it is cut to the contract's 200 characters and its controls are removed here as well.</summary>
        public async Task<bool> NotifyAsync(string text, CancellationToken cancellation)
        {
            return (await FsTestAsync("notify", new LlsdMap { ["text"] = Clean(text) }, cancellation).ConfigureAwait(false)).Ok;
        }

        public static string Clean(string text)
        {
            System.Text.StringBuilder b = new System.Text.StringBuilder();
            foreach (char c in text ?? string.Empty)
            {
                if (c >= 0x20 && c < 0x7F)
                    b.Append(c);
                if (b.Length >= 200)
                    break;
            }

            return b.ToString();
        }

        public Task<FsReply> MoveAsync(int at, int left, int up, int yaw, double seconds, TimeSpan margin, CancellationToken cancellation)
        {
            LlsdMap args = new LlsdMap { ["seconds"] = seconds };
            if (at != 0)
                args["at"] = at;
            if (left != 0)
                args["left"] = left;
            if (up != 0)
                args["up"] = up;
            if (yaw != 0)
                args["yaw"] = yaw;
            // The reply comes when the move ends: the time the viewer holds the keys, and a margin for its frame loop and the pipe.
            return FsTestAsync("move", args, TimeSpan.FromSeconds(seconds) + margin, cancellation);
        }

        public Task<FsReply> StopAsync(CancellationToken cancellation)
        {
            return FsTestAsync("stop", null, cancellation);
        }

        public Task<FsReply> FlyAsync(bool on, CancellationToken cancellation)
        {
            return FsTestAsync("fly", new LlsdMap { ["on"] = on }, cancellation);
        }

        public Task<FsReply> RunAsync(bool on, CancellationToken cancellation)
        {
            return FsTestAsync("run", new LlsdMap { ["on"] = on }, cancellation);
        }

        public Task<FsReply> JumpAsync(CancellationToken cancellation)
        {
            return FsTestAsync("jump", null, cancellation);
        }

        public Task<FsReply> RecordAsync(bool on, string pump, CancellationToken cancellation)
        {
            LlsdMap args = new LlsdMap { ["on"] = on };
            if (on)
                args["pump"] = pump;
            return FsTestAsync("record", args, cancellation);
        }

        /// <summary>
        /// The marker: <c>mark &lt;name&gt;</c> on channel 7041, through the viewer's own command dispatcher (<c>LLCommandDispatcher</c> <c>dispatch</c>, command <c>chat</c>, the channel and the URL-escaped text as its parameters,
        /// trusted). It is the one chat the driver sends, and it sends no other: the name is checked against the marker alphabet here, so nothing else can be said through this method.
        /// </summary>
        public Task MarkAsync(string name, CancellationToken cancellation)
        {
            if (!SignatureWriter.IsMarkerName(name))
                throw new ArgumentException("A marker name is a-z, 0-9 and '-', up to 32 characters.", nameof(name));
            LlsdMap args = new LlsdMap
            {
                ["cmd"] = "chat",
                ["params"] = new List<object> { MarkerChannel, "mark%20" + name },
                ["trusted"] = true,
            };
            return _session.PostAsync("LLCommandDispatcher", "dispatch", args, cancellation);
        }

        /// <summary>The agent's region position and rotation (<c>LLAgent</c> <c>getPosition</c>): used only to turn an offset in the avatar's own frame into the region position a sit request names, and never written anywhere.</summary>
        public async Task<(double[] position, double[] rotation)> GetPositionAsync(CancellationToken cancellation)
        {
            LlsdMap reply = await _session.RequestAsync("LLAgent", "getPosition", null, RequestTimeout, cancellation).ConfigureAwait(false);
            double[] position = Numbers(reply["region"], 3);
            double[] rotation = Numbers(reply["quat"], 4);
            if (position == null || rotation == null)
                throw new LeapProtocolException("The viewer's position is not three numbers and a rotation.");
            return (position, rotation);
        }

        /// <summary>
        /// Sits on the object closest to a region position (<c>LLAgent</c> <c>requestSit</c>, the stock listener of the viewer's agent). Its reply carries an error when it found no object to sit on and none otherwise; it says nothing
        /// of the avatar being seated (that is the region's answer, which the scenario waits for). False for an error or no reply: the caller falls back to the owner's hand.
        /// </summary>
        public async Task<bool> RequestSitAsync(double[] regionPosition, CancellationToken cancellation)
        {
            LlsdMap args = new LlsdMap { ["position"] = new List<object> { regionPosition[0], regionPosition[1], regionPosition[2] } };
            try
            {
                LlsdMap reply = await _session.RequestAsync("LLAgent", "requestSit", args, RequestTimeout, cancellation).ConfigureAwait(false);
                return reply["error"] is not string;
            }
            catch (LeapTimeoutException)
            {
                return false;
            }
        }

        public Task RequestStandAsync(CancellationToken cancellation)
        {
            return _session.PostAsync("LLAgent", "requestStand", null, cancellation);
        }

        /// <summary>Asks the viewer to quit the way its quit menu does (<c>LLAppViewer</c> <c>requestQuit</c>): used only when the driver was started by an unattended run, never in an attended one.</summary>
        public Task RequestQuitAsync(CancellationToken cancellation)
        {
            return _session.PostAsync("LLAppViewer", "requestQuit", null, cancellation);
        }

        private static double[] Numbers(object value, int count)
        {
            if (value is not List<object> list || list.Count != count)
                return null;
            double[] result = new double[count];
            for (int i = 0; i < count; i++)
            {
                if (!TryNumber(list[i], out result[i]))
                    return null;
            }

            return result;
        }

        private static bool TryNumber(object value, out double number)
        {
            switch (value)
            {
                case int i:
                    number = i;
                    return true;
                case double d when double.IsFinite(d):
                    number = d;
                    return true;
                default:
                    number = 0;
                    return false;
            }
        }

        /// <summary>
        /// A <c>record</c> event of the patch (brief 57, FSTest version 1, with <c>region_seq</c>) read into the closed shape, or null when it is not that: a wrong type, a vector of the wrong length or a value that is not a finite number.
        /// The event's fields are <c>t_us, packet_id, region_seq, kind, stale, pos, vel, acc, rot, predicted, correction, time_dilation</c>.
        /// </summary>
        public static ViewerEvent ParseRecord(LlsdMap e)
        {
            if (e == null || e["kind"] is not string kind || (kind != "terse" && kind != "full") || e["stale"] is not bool stale)
                return null;
            if (!TryNumber(e["t_us"], out double time) || !TryNumber(e["packet_id"], out double packet) || !TryNumber(e["region_seq"], out double regionSeq)
                || !TryNumber(e["correction"], out double correction) || !TryNumber(e["time_dilation"], out double dilation))
                return null;
            double[] pos = Numbers(e["pos"], 3);
            double[] vel = Numbers(e["vel"], 3);
            double[] acc = Numbers(e["acc"], 3);
            double[] rot = Numbers(e["rot"], 4);
            double[] predicted = Numbers(e["predicted"], 3);
            if (pos == null || vel == null || acc == null || rot == null || predicted == null || Math.Abs(packet) > (1L << 40) || regionSeq != Math.Floor(regionSeq) || packet != Math.Floor(packet))
                return null;
            return new ViewerEvent
            {
                TimeMicros = time,
                PacketId = (long)packet,
                RegionSeq = (long)regionSeq,
                Full = kind == "full",
                Stale = stale,
                Position = pos,
                Velocity = vel,
                Acceleration = acc,
                Rotation = rot,
                Predicted = predicted,
                Correction = correction,
                TimeDilation = dilation,
            };
        }

        // ---- the harness operations (brief 66) ----

        public TimeSpan HarnessRezTimeout { get; init; } = TimeSpan.FromSeconds(75);

        public TimeSpan HarnessPutTimeout { get; init; } = TimeSpan.FromSeconds(135);

        public async Task<HarnessReply> HarnessStatusAsync(CancellationToken cancellation)
        {
            FsReply r = await FsTestAsync("harness_status", null, cancellation).ConfigureAwait(false);
            if (!r.Ok)
                return Failure(r);
            List<HarnessObjectState> objects = new List<HarnessObjectState>();
            if (r.Fields["objects"] is List<object> list)
            {
                foreach (object o in list.Take(16))
                {
                    if (o is LlsdMap m && m["object"] is int h && h > 0)
                        objects.Add(new HarnessObjectState { Object = h, Ready = m["ready"] is true, Busy = m["busy"] is true, InView = m["in_view"] is true });
                }
            }

            LlsdMap caps = r.Fields["caps"] as LlsdMap ?? new LlsdMap();
            string kit = r.Fields["kit"] as string;
            return new HarnessReply
            {
                Ok = true,
                Status = new HarnessStatus
                {
                    InWorld = r.Fields["in_world"] is true,
                    CreateItem = Capability(caps["create_item"]),
                    ScriptTask = Capability(caps["script_task"]),
                    NotecardTask = Capability(caps["notecard_task"]),
                    Kit = kit is "absent" or "loading" or "ready" ? kit : "unknown",
                    Objects = objects,
                    Rezzing = r.Fields["rezzing"] is true,
                    RezzesLeft = r.Fields["rezzes_left"] is int left && left >= 0 ? left : 0,
                    Chat = r.Fields["chat"] is true,
                    Dropped = r.Fields["dropped"] is int dropped && dropped >= 0 ? dropped : 0,
                    Stray = r.Fields["stray"] is int stray && stray >= 0 ? stray : 0,
                    Sweeping = r.Fields["sweeping"] is true,
                },
            };
        }

        /// <summary>A capability the patch reports: true, false, or null for <c>unknown</c> (and for anything else: not a yes).</summary>
        private static bool? Capability(object value)
        {
            return value is bool b ? b : null;
        }

        private static HarnessReply Failure(FsReply r)
        {
            return new HarnessReply { Ok = false, Code = HarnessCodes.CodeOf(r.Fields["error"] as string), Object = r.Fields["object"] is int h && h > 0 ? h : 0 };
        }

        public async Task<HarnessReply> HarnessRezAsync(string label, string kind, double[] size, string item, double forward, double up, CancellationToken cancellation)
        {
            if (!HarnessLimits.IsLabel(label))
                throw new ArgumentException("A harness label is a-z, 0-9 and '-', up to 32 characters.", nameof(label));
            if (kind != "box" && kind != "kit")
                throw new ArgumentException("A harness object is a box or a kit.", nameof(kind));
            if (!HarnessLimits.IsReal(forward, HarnessLimits.ForwardMin, HarnessLimits.ForwardMax) || !HarnessLimits.IsReal(up, HarnessLimits.UpMin, HarnessLimits.UpMax))
                throw new ArgumentException("The offset is outside the patch's bounds.", nameof(forward));
            LlsdMap args = new LlsdMap { ["label"] = label, ["kind"] = kind };
            if (kind == "box")
            {
                if (item != null)
                    throw new ArgumentException("A box names no kit item.", nameof(item));
                if (size != null)
                {
                    if (size.Length != 3 || size.Any(v => !HarnessLimits.IsReal(v, HarnessLimits.SizeMin, HarnessLimits.SizeMax)))
                        throw new ArgumentException("A box's size is three reals, each 0.01 to 10.", nameof(size));
                    args["size"] = new List<object> { size[0], size[1], size[2] };
                }
            }
            else
            {
                if (size != null)
                    throw new ArgumentException("A kit has no size.", nameof(size));
                if (!HarnessLimits.IsItemName(item))
                    throw new ArgumentException("A kit item's name is [A-Za-z0-9 _.-], 1 to 63, no space at either end.", nameof(item));
                args["item"] = item;
            }

            args["forward"] = forward;
            args["up"] = up;
            FsReply r = await FsTestAsync("harness_rez", args, HarnessRezTimeout, cancellation).ConfigureAwait(false);
            if (!r.Ok)
                return Failure(r);
            return new HarnessReply { Ok = true, Object = r.Fields["object"] is int h && h > 0 ? h : 0 };
        }

        public async Task<HarnessReply> HarnessPutAsync(int handle, string type, string name, string text, string description, bool running, CancellationToken cancellation)
        {
            if (handle < 1)
                throw new ArgumentException("A harness object's handle is 1 or more.", nameof(handle));
            if (type != "notecard" && type != "script")
                throw new ArgumentException("A put is a notecard or a script.", nameof(type));
            if (!HarnessLimits.IsItemName(name))
                throw new ArgumentException("An item's name is [A-Za-z0-9 _.-], 1 to 63, no space at either end.", nameof(name));
            if (description != null && !HarnessLimits.IsItemText(description, HarnessLimits.DescriptionMax, true))
                throw new ArgumentException("An item's description is [A-Za-z0-9 _.-], up to 127.", nameof(description));
            if (!HarnessLimits.IsText(text, type == "script"))
                throw new ArgumentException("The text is outside the patch's bounds (no NUL; a notecard up to 63,000 bytes, a script 1 to 64,000).", nameof(text));
            LlsdMap args = new LlsdMap { ["object"] = handle, ["type"] = type, ["name"] = name, ["text"] = text };
            if (description != null)
                args["description"] = description;
            if (type == "script")
                args["running"] = running;
            FsReply r = await FsTestAsync("harness_put", args, HarnessPutTimeout, cancellation).ConfigureAwait(false);
            if (!r.Ok)
                return Failure(r);
            return new HarnessReply
            {
                Ok = true,
                Created = r.Fields["created"] is true,
                Compiled = r.Fields["compiled"] is bool c ? c : null,
                CompileErrors = r.Fields["errors"] is List<object> errors ? Math.Min(errors.Count, 10) : 0,
            };
        }

        public async Task<HarnessReply> HarnessTouchAsync(int handle, CancellationToken cancellation)
        {
            if (handle < 1)
                throw new ArgumentException("A harness object's handle is 1 or more.", nameof(handle));
            FsReply r = await FsTestAsync("harness_touch", new LlsdMap { ["object"] = handle }, cancellation).ConfigureAwait(false);
            return r.Ok ? new HarnessReply { Ok = true } : Failure(r);
        }

        public async Task<HarnessReply> HarnessChatAsync(bool on, string pump, bool debug, CancellationToken cancellation)
        {
            LlsdMap args = new LlsdMap { ["on"] = on };
            if (on)
            {
                if (string.IsNullOrEmpty(pump) || pump.Length > 200)
                    throw new ArgumentException("The chat goes to a pump with a name.", nameof(pump));
                args["pump"] = pump;
                args["debug"] = debug;
            }

            FsReply r = await FsTestAsync("harness_chat", args, cancellation).ConfigureAwait(false);
            return r.Ok ? new HarnessReply { Ok = true } : Failure(r);
        }

        public async Task<HarnessReply> HarnessRemoveAsync(int handle, CancellationToken cancellation)
        {
            if (handle < 1)
                throw new ArgumentException("A harness object's handle is 1 or more.", nameof(handle));
            FsReply r = await FsTestAsync("harness_remove", new LlsdMap { ["object"] = handle }, cancellation).ConfigureAwait(false);
            return r.Ok ? new HarnessReply { Ok = true, Deleted = r.Fields["deleted"] is true } : Failure(r);
        }

        /// <summary>
        /// A chat event of the patch (<c>harness_chat</c>) read into the closed shape, or null when it is not that: a handle that is not a whole number of 1 or more, a kind other than <c>owner</c> and <c>debug</c>, a text that is not
        /// text or is longer than the patch's 1100 characters. Whether it is the handle the driver rezzed is the runner's to check.
        /// </summary>
        public static HarnessLine ParseChatEvent(LlsdMap e)
        {
            if (e == null || e["object"] is not int handle || handle < 1 || e["kind"] is not string kind || (kind != "owner" && kind != "debug") || e["text"] is not string text)
                return null;
            if (text.Length > 2 * HarnessLimits.LineMax || text.EnumerateRunes().Count() > HarnessLimits.LineMax)
                return null;
            return new HarnessLine { Object = handle, Debug = kind == "debug", Text = text };
        }

        public static string Format(double v)
        {
            return v.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }
}
