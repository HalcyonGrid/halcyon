using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Halcyon.WireCompare.Capture;
using Halcyon.WireCompare.Lludp;
using LibreMetaverse.Packets;

namespace Halcyon.WireCompare.Signature
{
    internal sealed class ReduceOptions
    {
        public string Scenario { get; init; }

        public string Grid { get; init; }

        public int Run { get; init; }

        /// <summary>The viewer's UDP port (Firestorm's ConnectionPort, default 13000): the side of a datagram using it is the viewer.</summary>
        public int Port { get; init; } = 13000;

        public string HalcyonCommit { get; init; } = "none";

        public string Viewer { get; init; } = "unknown";

        public string Tool { get; init; } = "halcyon-wire";

        public int MaxPackets { get; init; } = Limits.MaxPackets;

        public int MaxAliasSlots { get; init; } = Limits.MaxAliasSlots;

        /// <summary>Drop what fingerprints a region: sizes, lengths, object lists and avatar counts (<see cref="Signature.ShareSafe"/>). Off by default: the comparer wants them.</summary>
        public bool ShareSafe { get; init; }

        /// <summary>Write no date in the header (it says which day the owner was online).</summary>
        public bool NoDate { get; init; }

        /// <summary>Quantise every <c>t</c> to a multiple of this many milliseconds (0: microseconds). Microsecond stamps show the owner's frame rate and network path.</summary>
        public int TimeResolutionMs { get; init; }

        /// <summary>Which numbers are written as values. The reviewed allowlist; only the tests that check the checks give another.</summary>
        internal NumberPolicy Policy { get; init; } = NumberPolicy.Default;

        /// <summary>The viewer's own update records from the driver log (brief 51 stage C), stamped with the wall clock of the machine. Merged by time and written with <c>t</c> relative to the first packet.</summary>
        public IReadOnlyList<TimedViewerRecord> ViewerRecords { get; init; }

        /// <summary>The markers the driver sent, by wall clock: set against the capture's own marker packets to say how far the two clocks and the two paths are apart.</summary>
        public IReadOnlyList<DriverMark> DriverMarks { get; init; }

        /// <summary>Filled by the reduction with what the merge did.</summary>
        public ViewerMergeInfo Merge { get; init; }

        /// <summary>A code from the driver log's outcome when the run did not complete (written in the header), or null.</summary>
        public string Incomplete { get; init; }
    }

    /// <summary>A viewer update record with the wall-clock time (microseconds since the Unix epoch) the viewer stamped it with. It lives from the driver log to the reducer and is never written.</summary>
    internal readonly struct TimedViewerRecord
    {
        public TimedViewerRecord(long micros, ViewerUpdateRecord record)
        {
            Micros = micros;
            Record = record;
        }

        public long Micros { get; }

        public ViewerUpdateRecord Record { get; }
    }

    /// <summary>A marker the driver sent, and when (wall clock, microseconds).</summary>
    internal readonly struct DriverMark
    {
        public DriverMark(string name, long micros)
        {
            Name = name;
            Micros = micros;
        }

        public string Name { get; }

        public long Micros { get; }
    }

    /// <summary>What the merge of the viewer's records did: how many it placed, how many fell outside the capture, and how far apart the driver's markers and the capture's are.</summary>
    internal sealed class ViewerMergeInfo
    {
        public int Merged { get; set; }

        public int Dropped { get; set; }

        public int MarkersMatched { get; set; }

        /// <summary>Markers in the capture that the driver log does not hold (typed by hand, or from another run).</summary>
        public int MarkersUnmatched { get; set; }

        /// <summary>The largest of the lags, in milliseconds, from the driver's marker to the capture's packet of that marker. Negative when the driver's clock is ahead.</summary>
        public double MaxMarkerLagMs { get; set; }

        public double MinMarkerLagMs { get; set; }
    }

    /// <summary>The merge's working state for one read of the capture: the counters, and the driver's markers still to be matched, each used once.</summary>
    internal sealed class ViewerMergeState
    {
        private readonly List<DriverMark> _marks;
        private bool _any;
        private double _max;
        private double _min;

        public ViewerMergeState(IReadOnlyList<DriverMark> marks)
        {
            _marks = marks == null ? new List<DriverMark>() : marks.ToList();
        }

        public int Merged { get; set; }

        public int Dropped { get; set; }

        public int Matched { get; private set; }

        public int Unmatched { get; private set; }

        public void MatchMarker(string name, long captureMicros)
        {
            int i = _marks.FindIndex(m => m.Name == name);
            if (i < 0)
            {
                Unmatched++;
                return;
            }

            double lagMs = (captureMicros - _marks[i].Micros) / 1000.0;
            _marks.RemoveAt(i);
            Matched++;
            _max = _any ? Math.Max(_max, lagMs) : lagMs;
            _min = _any ? Math.Min(_min, lagMs) : lagMs;
            _any = true;
        }

        public void CopyTo(ViewerMergeInfo info)
        {
            info.Merged = Merged;
            info.Dropped = Dropped;
            info.MarkersMatched = Matched;
            info.MarkersUnmatched = Unmatched;
            info.MaxMarkerLagMs = _max;
            info.MinMarkerLagMs = _min;
        }
    }

    /// <summary>
    /// The only path from a capture to a signature (ADR 0041, "Security and privacy" point 3). It reads the datagrams, frames each as an LLUDP packet, and writes only what the closed schema
    /// of <see cref="SignatureFile"/> allows: names LibreMetaverse gave the messages, counts, sizes, times, numbers that are not on the denylist, aliases for ids, and the one chat line kept, a marker.
    /// </summary>
    internal static class Reducer
    {
        /// <summary>The marker channel (ADR 0041 decision 10: the ADR's number plus 7000).</summary>
        public const int MarkerChannel = 7041;

        /// <summary>How far outside the capture (before its first packet, after its last) a viewer record may fall and still be placed: the viewer and the capture are one machine's clock, so more than this is a record of another run.</summary>
        private const long ViewerRecordSlackMicros = 5_000_000;

        // The \z and not $: a line ending in a newline is not a marker. Chat bytes are matched as ASCII, so nothing outside it can match.
        private static readonly Regex Marker = new Regex(@"^mark [a-z0-9-]{1,32}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>What one run over a capture leaves: the header, the first packet's wall-clock time, the alias table and the number of records handed to the sink.</summary>
        private sealed class RunResult
        {
            public SignatureHeader Header;
            public long? Start;
            public ReducerState State;
            public int Records;
        }

        /// <summary>The whole signature in memory (for the tests and for small captures). <see cref="ReduceTo"/> is the path the tool takes: it never holds the records.</summary>
        public static SignatureFile Reduce(Stream capture, ReduceOptions options)
        {
            SignatureFile file = new SignatureFile();
            RunResult run = Run(capture, options, adopt: null, file.Records.Add);
            file.Header = run.Header;
            file.StartMicros = run.Start;
            return file;
        }

        /// <summary>
        /// Reduces a capture and writes the signature to <paramref name="output"/> as the records are produced: the memory it needs does not grow with the capture (a record is about 4 KB of objects, and a
        /// capture may hold hundreds of thousands). The names of aliases are fixed only when the whole capture has been read ("a role learned late still names an id seen early"), so the capture is read twice: the first
        /// run learns the header and every alias's name and writes nothing, the second writes each record with those names. The runs are the same walk over the same bytes, so the alias slots come out the same, and the
        /// second checks that they do. A capture that cannot be read twice (not seekable) is reduced in memory instead. Returns the header and the number of records written.
        /// </summary>
        public static (SignatureHeader header, int records) ReduceTo(Stream capture, ReduceOptions options, TextWriter output)
        {
            ArgumentNullException.ThrowIfNull(output);
            if (!capture.CanSeek)
            {
                SignatureFile file = Reduce(capture, options);
                SignatureWriter.Write(file, output);
                return (file.Header, file.Records.Count);
            }

            long origin = capture.Position;
            RunResult first = Run(capture, options, adopt: null, sink: null);
            capture.Position = origin;
            SignatureWriter.WriteHeader(first.Header, output);
            int index = 0;
            RunResult second = Run(capture, options, adopt: first.State.Aliases, record => SignatureWriter.WriteRecord(record, ++index, output));
            if (second.Records != first.Records || !SameCounters(first.Header, second.Header) || !second.State.Aliases.SameShapeAs(first.State.Aliases))
                throw new CaptureChangedException();
            return (first.Header, second.Records);
        }

        /// <summary>The header's counters and date of the two reads: the first read's header is the one written, so anything the second read counts differently means the file changed.</summary>
        private static bool SameCounters(SignatureHeader a, SignatureHeader b)
        {
            return a.Packets == b.Packets && a.Skipped == b.Skipped && a.Fragments == b.Fragments && a.DecodeFailures == b.DecodeFailures && a.OtherCircuits == b.OtherCircuits
                && a.OtherTraffic == b.OtherTraffic && a.OverLimit == b.OverLimit && a.Date == b.Date;
        }

        private static RunResult Run(Stream capture, ReduceOptions options, AliasTable adopt, Action<SignatureRecord> sink)
        {
            ArgumentNullException.ThrowIfNull(capture);
            ArgumentNullException.ThrowIfNull(options);

            ReducerState state = new ReducerState(options.MaxAliasSlots, options.Policy) { ShareSafe = options.ShareSafe };
            long quantum = options.TimeResolutionMs * 1000L;
            if (adopt != null)
                state.Aliases.AdoptNames(adopt);
            Dictionary<Endpoint, int> circuits = new Dictionary<Endpoint, int>();
            long? start = null;
            int decodeFailures = 0;
            int otherTraffic = 0;
            int overLimit = 0;
            int packets = 0;
            int records = 0;
            int viewerPort = options.Port;

            // The viewer's own records, by wall-clock time. They are placed by the capture's first packet's wall time, which is never written.
            TimedViewerRecord[] viewerRecords = options.ViewerRecords == null ? Array.Empty<TimedViewerRecord>() : options.ViewerRecords.OrderBy(r => r.Micros).ToArray();
            int viewerIndex = 0;
            long lastT = 0;
            ViewerMergeState merge = new ViewerMergeState(options.DriverMarks);

            long ViewerT(TimedViewerRecord r)
            {
                long t = r.Micros - start.Value;
                return quantum > 0 ? Math.DivRem(t, quantum, out _) * quantum : t;
            }

            void EmitViewer(TimedViewerRecord r)
            {
                ViewerUpdateRecord copy = r.Record.WithTime(Math.Max(0, ViewerT(r)));
                merge.Merged++;
                Emit(copy);
            }

            void Emit(SignatureRecord rec)
            {
                // The viewer's records that happened before this one come first.
                while (viewerIndex < viewerRecords.Length && start.HasValue && !(rec is ViewerUpdateRecord))
                {
                    TimedViewerRecord next = viewerRecords[viewerIndex];
                    long t = ViewerT(next);
                    if (t > rec.T)
                        break;
                    viewerIndex++;
                    if (t < -ViewerRecordSlackMicros)
                        merge.Dropped++;
                    else
                        EmitViewer(next);
                }

                if (rec is not ViewerUpdateRecord)
                    lastT = Math.Max(lastT, rec.T);
                records++;
                sink?.Invoke(rec);
            }

            CaptureStats stats = CaptureReader.Read(capture, d =>
            {
                bool outbound;
                Endpoint remote;
                if (d.Source.Port == viewerPort && d.Destination.Port != viewerPort)
                {
                    outbound = true;
                    remote = d.Destination;
                }
                else if (d.Destination.Port == viewerPort && d.Source.Port != viewerPort)
                {
                    outbound = false;
                    remote = d.Source;
                }
                else
                {
                    otherTraffic++;
                    return;
                }

                if (packets >= options.MaxPackets)
                {
                    overLimit++;
                    return;
                }

                packets++;
                start ??= d.TimeMicros;
                if (!circuits.TryGetValue(remote, out int circuit))
                {
                    circuit = circuits.Count + 1;
                    circuits[remote] = circuit;
                }

                LludpPacket framed = LludpDecoder.Decode(d.Payload);
                if (framed.Message == null)
                    decodeFailures++;

                PacketRecord record = new PacketRecord
                {
                    T = quantum > 0 ? (d.TimeMicros - start.Value) / quantum * quantum : d.TimeMicros - start.Value,
                    Dir = outbound ? "out" : "in",
                    Circuit = circuit,
                    Sequence = state.Bases.Relative(circuit, outbound, framed.Sequence),
                    Reliable = framed.Reliable,
                    Resent = framed.Resent,
                    Zerocoded = framed.Zerocoded,
                    Acks = framed.AppendedAcks.Length,
                    Size = d.Payload.Length,
                    Name = framed.Name,
                    Number = framed.Message == null ? framed.Number : null,
                };
                // Acknowledgements refer to the other direction's numbers.
                foreach (uint appended in framed.AppendedAcks)
                    record.Acked.Add(state.Bases.Relative(circuit, !outbound, appended));

                MarkerRecord marker = null;
                if (framed.Message != null)
                {
                    if (framed.Message is PacketAckPacket ack && ack.Packets != null)
                    {
                        foreach (PacketAckPacket.PacketsBlock b in ack.Packets)
                            record.Acked.Add(state.Bases.Relative(circuit, !outbound, b.ID));
                    }

                    try
                    {
                        ShapeWalker.LearnRoles(framed.Message, outbound, state);
                        ShapeWalker.Walk(framed.Message, circuit, outbound, state, record);
                        if (outbound)
                            marker = MarkerIn(framed.Message, record.T);
                    }
                    catch (Exception e) when (e is InvalidCastException or NullReferenceException or IndexOutOfRangeException or ArgumentException or OverflowException or InvalidOperationException)
                    {
                        // A message the walk cannot read is recorded as one that did not decode: its name is not claimed and nothing of it is kept.
                        decodeFailures++;
                        record.Name = "?";
                        record.Number = framed.Number;
                        record.Shape.Clear();
                        record.Own = null;
                        marker = null;
                    }
                }

                if (record.Own != null && record.Own.StartsOrigin)
                {
                    // The own positions of a stay are relative to its first sample: the stream says where a new origin begins, so two positions are never compared across one.
                    Emit(new OwnOriginRecord { T = record.T, Circuit = record.Circuit });
                }

                Emit(record);
                if (marker != null)
                {
                    Emit(marker);
                    merge.MatchMarker(marker.Name, d.TimeMicros);
                }
            }, CaptureLimits.Default);

            // What the viewer recorded after the last packet, within the slack, is the tail of the run.
            while (viewerIndex < viewerRecords.Length)
            {
                if (start.HasValue && ViewerT(viewerRecords[viewerIndex]) <= lastT + ViewerRecordSlackMicros)
                    EmitViewer(viewerRecords[viewerIndex]);
                else
                    merge.Dropped++;
                viewerIndex++;
            }

            if (options.Merge != null)
                merge.CopyTo(options.Merge);

            state.Aliases.Resolve();

            SignatureHeader h = new SignatureHeader
            {
                Scenario = options.Scenario,
                Grid = options.Grid,
                Run = options.Run,
                Tool = options.Tool,
                Viewer = options.Viewer,
                HalcyonCommit = options.HalcyonCommit,
                Date = start.HasValue && !options.NoDate ? DateOf(start.Value) : "unknown",
                ShareSafe = options.ShareSafe,
                TimeResolutionMs = options.TimeResolutionMs,
                Packets = packets,
                Skipped = stats.Skipped,
                Fragments = stats.Fragments,
                DecodeFailures = decodeFailures,
                OtherCircuits = Math.Max(0, circuits.Count - 1),
                OtherTraffic = otherTraffic,
                OverLimit = overLimit,
                Incomplete = options.Incomplete,
            };
            return new RunResult { Header = h, Start = start, State = state, Records = records };
        }

        /// <summary>A marker line: chat from the viewer on the marker channel whose text matches <c>mark [a-z0-9-]{1,32}</c>. Every other chat, on any channel, is only a length.</summary>
        private static MarkerRecord MarkerIn(Packet message, long t)
        {
            if (message is not ChatFromViewerPacket chat || chat.ChatData.Channel != MarkerChannel)
                return null;
            byte[] text = chat.ChatData.Message;
            if (text == null || text.Length == 0 || text.Length > 64)
                return null;

            int length = text.Length;
            while (length > 0 && text[length - 1] == 0)
                length--;
            string line = Encoding.ASCII.GetString(text, 0, length);
            if (!Marker.IsMatch(line))
                return null;
            return new MarkerRecord { T = t, Name = line.Substring("mark ".Length) };
        }

        private static string DateOf(long micros)
        {
            // A crafted capture can carry any 64-bit stamp: outside what a date can hold, the date is unknown.
            long milliseconds = micros / 1000;
            if (milliseconds < 0 || milliseconds > 253_402_300_799_999L)
                return "unknown";
            return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }
}
