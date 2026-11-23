using System;
using System.Collections.Generic;
using System.Globalization;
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

        /// <summary>The contract's version, or 0 when the reply is not a version.</summary>
        public async Task<(int version, string viewer)> VersionAsync(CancellationToken cancellation)
        {
            FsReply r = await FsTestAsync("version", null, cancellation).ConfigureAwait(false);
            if (!r.Ok || r.Fields["version"] is not int v)
                return (0, null);
            return (v, r.Fields["viewer"] as string);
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

        public static string Format(double v)
        {
            return v.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }
}
