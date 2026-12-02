using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare.Compare
{
    /// <summary>A packet, kept in a few words: the comparer holds hundreds of thousands of them, and everything it needs of a packet's shape is gathered while the signature is read.</summary>
    internal readonly struct Pk
    {
        public Pk(long t, int name, bool outbound, int circuit, long sequence, bool reliable, bool resent, int size, int appendedAcks, bool repeated)
        {
            T = t;
            Name = name;
            Outbound = outbound;
            Circuit = circuit;
            Sequence = sequence;
            Reliable = reliable;
            Resent = resent;
            Size = size;
            AppendedAcks = appendedAcks;
            Repeated = repeated;
        }

        public long T { get; }

        /// <summary>An index into <see cref="RunData.Names"/>.</summary>
        public int Name { get; }

        public bool Outbound { get; }

        public int Circuit { get; }

        public long Sequence { get; }

        public bool Reliable { get; }

        public bool Resent { get; }

        /// <summary>Wire bytes, or -1 when the signature does not hold the size (a share-safe one drops it for some messages).</summary>
        public int Size { get; }

        public int AppendedAcks { get; }

        /// <summary>True when this sequence number was already seen on the circuit in this direction.</summary>
        public bool Repeated { get; }
    }

    internal sealed class PhaseInfo
    {
        /// <summary>The marker's name, numbered (<c>walk#2</c>) when it comes again; <c>(start)</c> for the span before the first marker.</summary>
        public string Name { get; init; }

        /// <summary>The first packet of the phase and one past the last.</summary>
        public int First { get; set; }

        public int End { get; set; }

        /// <summary>Microseconds, from the run's first packet.</summary>
        public long StartT { get; set; }

        public long EndT { get; set; }

        public bool Contains(int packetIndex)
        {
            return packetIndex >= First && packetIndex < End;
        }

        public double Seconds => Math.Max(0, EndT - StartT) / 1_000_000.0;
    }

    /// <summary>The time from a reliable packet's first send to the first packet that acknowledges it.</summary>
    internal readonly struct AckEvent
    {
        public AckEvent(int packetIndex, bool outbound, double milliseconds)
        {
            PacketIndex = packetIndex;
            Outbound = outbound;
            Milliseconds = milliseconds;
        }

        /// <summary>The packet that was acknowledged: its phase is the event's.</summary>
        public int PacketIndex { get; }

        public bool Outbound { get; }

        public double Milliseconds { get; }
    }

    internal sealed class RequestEvent
    {
        public int PacketIndex { get; init; }

        public int Pair { get; init; }

        public bool Answered { get; set; }

        public double Milliseconds { get; set; }
    }

    internal readonly struct FlagSample
    {
        public FlagSample(int packetIndex, long t, uint flags)
        {
            PacketIndex = packetIndex;
            T = t;
            Flags = flags;
        }

        public int PacketIndex { get; }

        public long T { get; }

        public uint Flags { get; }
    }

    internal readonly struct ValueEvent
    {
        public ValueEvent(int packetIndex, long t, long value)
        {
            PacketIndex = packetIndex;
            T = t;
            Value = value;
        }

        public int PacketIndex { get; }

        public long T { get; }

        public long Value { get; }
    }

    internal sealed class AnimationEvent
    {
        public int PacketIndex { get; init; }

        public string[] Names { get; init; }
    }

    /// <summary>One record of what the viewer did with an update of the owner's own avatar (stage C), reduced to what the comparison needs; the phase is the one that was current when the record was read.</summary>
    internal sealed class ViewerSample
    {
        /// <summary>Microseconds since the first packet of the run.</summary>
        public long T { get; init; }

        /// <summary>The index of the phase in <see cref="RunData.Phases"/>.</summary>
        public int Phase { get; init; }

        public int RegionSeq { get; init; }

        public bool Stale { get; init; }

        public bool Snap { get; init; }

        /// <summary>The viewer's correction in metres, when the record carries one (not a stale update, an origin or a snap).</summary>
        public double? Correction { get; init; }

        public double Dilation { get; init; }
    }

    /// <summary>What a message's fields looked like over a phase: for each field, in how many packets it was written, and whether it was one constant number throughout.</summary>
    internal sealed class MessageAgg
    {
        public int Packets { get; set; }

        public Dictionary<string, FieldAgg> Fields { get; } = new Dictionary<string, FieldAgg>(StringComparer.Ordinal);

        public void Merge(MessageAgg other)
        {
            Packets += other.Packets;
            foreach (KeyValuePair<string, FieldAgg> f in other.Fields)
            {
                if (Fields.TryGetValue(f.Key, out FieldAgg mine))
                    mine.Merge(f.Value);
                else
                    Fields[f.Key] = f.Value.Copy();
            }
        }
    }

    internal sealed class FieldAgg
    {
        /// <summary>Packets of the message in which the field is written (not at its default in some block).</summary>
        public int Present { get; set; }

        /// <summary>True while every packet that has the field has it as one number (distinct count 1, minimum equal to maximum) and the same one.</summary>
        public bool Constant { get; set; } = true;

        public bool HasValue { get; set; }

        public double Value { get; set; }

        public void Add(FieldShape f)
        {
            Present++;
            if (f.Kind != FieldKind.Number || f.Distinct != 1)
            {
                Constant = false;
                return;
            }

            double min = f.IsFloat ? f.FloatMin ?? 0 : (double)(f.IntMin ?? 0);
            double max = f.IsFloat ? f.FloatMax ?? 0 : (double)(f.IntMax ?? 0);
            if (min != max)
            {
                Constant = false;
                return;
            }

            Take(min);
        }

        private void Take(double value)
        {
            if (!HasValue)
            {
                HasValue = true;
                Value = value;
            }
            else if (Value != value)
            {
                Constant = false;
            }
        }

        public void Merge(FieldAgg other)
        {
            Present += other.Present;
            if (!other.Constant)
                Constant = false;
            if (other.HasValue)
                Take(other.Value);
        }

        public FieldAgg Copy()
        {
            return new FieldAgg { Present = Present, Constant = Constant, HasValue = HasValue, Value = Value };
        }
    }

    /// <summary>What the comparer keeps of one signature, built a record at a time (the signature itself is never held).</summary>
    internal sealed class RunData
    {
        public SignatureHeader Header { get; set; }

        public List<string> Names { get; } = new List<string>();

        public List<Pk> Packets { get; } = new List<Pk>();

        /// <summary>The name of phase 0, the span before the first marker. No marker can have it (a marker name is lower-case letters, digits and hyphens), so a marker called <c>start</c> is a phase of its own.</summary>
        public const string StartPhase = "(start)";

        /// <summary>Phase 0 is <see cref="StartPhase"/>, the span before the first marker; every marker begins the next.</summary>
        public List<PhaseInfo> Phases { get; } = new List<PhaseInfo>();

        public List<OwnSample> Own { get; } = new List<OwnSample>();

        public List<AckEvent> Acks { get; } = new List<AckEvent>();

        /// <summary>Reliable packets that no packet acknowledged, by the index of the packet and its direction.</summary>
        public List<AckEvent> Unacknowledged { get; } = new List<AckEvent>();

        public List<RequestEvent> Requests { get; } = new List<RequestEvent>();

        /// <summary>The control flags of every AgentUpdate the viewer sent.</summary>
        public List<FlagSample> Flags { get; } = new List<FlagSample>();

        public List<ValueEvent> AlwaysRun { get; } = new List<ValueEvent>();

        public List<AnimationEvent> Animations { get; } = new List<AnimationEvent>();

        /// <summary>The viewer's own records of the owner's avatar's updates (stage C), in time order.</summary>
        public List<ViewerSample> ViewerUpdates { get; } = new List<ViewerSample>();

        /// <summary>For each phase, the fields of each message.</summary>
        public List<Dictionary<string, MessageAgg>> Shapes { get; } = new List<Dictionary<string, MessageAgg>>();

        /// <summary>The time of the last record, in microseconds.</summary>
        public long LastT { get; set; }

        /// <summary>Records whose time is earlier than the one before.</summary>
        public int OutOfOrder { get; set; }

        /// <summary>Records that came before the header: they are left out (the header is the first line of a signature the reducer writes).</summary>
        public int BeforeHeader { get; set; }

        /// <summary>Lines of a kind this comparer does not read (a later schema's records).</summary>
        public int UnknownKinds { get; set; }

        /// <summary>Packets whose message name is not one of the library's: counted, never printed.</summary>
        public int UnrecognisedNames { get; set; }

        public bool HasMarkers => Phases.Count > 1;

        private readonly Dictionary<string, object> _buckets = new Dictionary<string, object>(StringComparer.Ordinal);

        /// <summary>
        /// The events of a phase: <paramref name="source"/> cut by the phase of the packet each belongs to, once for the run, so that a signature of many phases does not scan every event for every phase. The whole run
        /// (<paramref name="phaseIndex"/> below zero) is the list itself.
        /// </summary>
        public IReadOnlyList<T> Events<T>(string key, List<T> source, Func<T, int> packetIndex, int phaseIndex)
        {
            if (phaseIndex < 0)
                return source;
            if (!_buckets.TryGetValue(key, out object cached))
            {
                List<T>[] buckets = new List<T>[Phases.Count];
                for (int i = 0; i < buckets.Length; i++)
                    buckets[i] = new List<T>();
                foreach (T e in source)
                {
                    int phase = PhaseOf(packetIndex(e));
                    if (phase >= 0)
                        buckets[phase].Add(e);
                }

                _buckets[key] = cached = buckets;
            }

            return ((List<T>[])cached)[phaseIndex];
        }

        private List<ViewerSample>[] _viewerBuckets;

        /// <summary>The viewer's records of a phase, cut once for the run (a record carries the phase that was current when it was read); the whole run (below zero) is the list itself.</summary>
        public IReadOnlyList<ViewerSample> ViewerOfPhase(int phaseIndex)
        {
            if (phaseIndex < 0)
                return ViewerUpdates;
            if (_viewerBuckets == null)
            {
                List<ViewerSample>[] buckets = new List<ViewerSample>[Phases.Count];
                for (int i = 0; i < buckets.Length; i++)
                    buckets[i] = new List<ViewerSample>();
                foreach (ViewerSample v in ViewerUpdates)
                {
                    if (v.Phase >= 0 && v.Phase < buckets.Length)
                        buckets[v.Phase].Add(v);
                }

                _viewerBuckets = buckets;
            }

            return _viewerBuckets[phaseIndex];
        }

        /// <summary>The phase that holds a packet: the last one that starts at or before it (the phases follow each other, and an empty one is skipped by the next that starts at the same packet).</summary>
        private int PhaseOf(int packetIndex)
        {
            int low = 0;
            int high = Phases.Count - 1;
            int found = -1;
            while (low <= high)
            {
                int mid = (low + high) / 2;
                if (Phases[mid].First <= packetIndex)
                {
                    found = mid;
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }

            return found >= 0 && Phases[found].Contains(packetIndex) ? found : -1;
        }

        public string Name(int id)
        {
            return Names[id];
        }
    }

    internal sealed class LoadedRun
    {
        public RunData Run { get; init; }

        /// <summary>Set when the signature cannot be compared at all: a fixed sentence, never text from the file.</summary>
        public string Refusal { get; init; }
    }

    /// <summary>A limit of the reader was reached: the signature is not read any further.</summary>
    internal sealed class LoadLimitException : Exception
    {
        public LoadLimitException(string message)
            : base(message)
        {
        }
    }

    /// <summary>
    /// Wraps a reader so that no line is longer than <see cref="Thresholds.MaxLineChars"/> and no more than <see cref="Thresholds.MaxBytes"/> characters are read: a file that never ends, or a line that
    /// never ends, stops the read instead of filling the memory.
    /// </summary>
    internal sealed class BoundedReader : TextReader
    {
        private readonly TextReader _inner;
        private readonly ReaderLimits _limits;
        private long _read;

        public BoundedReader(TextReader inner, ReaderLimits limits = null)
        {
            _inner = inner;
            _limits = limits ?? ReaderLimits.Default;
        }

        public override int Peek()
        {
            return _inner.Peek();
        }

        public override int Read()
        {
            return _inner.Read();
        }

        public override string ReadLine()
        {
            System.Text.StringBuilder line = null;
            int c;
            while ((c = _inner.Read()) >= 0)
            {
                if (++_read > _limits.MaxBytes)
                    throw new LoadLimitException("size");
                if (c == '\n')
                    return Finish(line);
                line ??= new System.Text.StringBuilder();
                if (line.Length >= _limits.MaxLineChars)
                    throw new LoadLimitException("line");
                line.Append((char)c);
            }

            return line == null ? null : Finish(line);
        }

        private static string Finish(System.Text.StringBuilder line)
        {
            if (line == null)
                return string.Empty;
            if (line.Length > 0 && line[^1] == '\r')
                line.Length--;
            return line.ToString();
        }
    }

    internal static class SignatureLoader
    {
        public static LoadedRun Load(TextReader reader, Vocabulary vocabulary, ReaderLimits limits = null)
        {
            RunData run = new RunData();
            limits ??= ReaderLimits.Default;
            Builder builder = new Builder(run, vocabulary, limits);
            ReadSummary summary;
            try
            {
                summary = SignatureReader.Stream(new BoundedReader(reader, limits), builder.OnHeader, builder.OnRecord, builder.OnUnknownKind, stopAtRejected: true);
            }
            catch (LoadLimitException e)
            {
                return Refused(e.Message switch
                {
                    "line" => "it holds a line longer than the limit (" + limits.MaxLineChars.ToString(CultureInfo.InvariantCulture) + " characters).",
                    "size" => "it is larger than the limit.",
                    "records" => "it holds more than " + limits.MaxRecords.ToString(CultureInfo.InvariantCulture) + " records.",
                    "keys" => "it holds more than " + limits.MaxShapeKeys.ToString(CultureInfo.InvariantCulture) + " distinct fields (per phase and message).",
                    "phases" => "it holds more than " + limits.MaxPhases.ToString(CultureInfo.InvariantCulture) + " phases (markers).",
                    _ => "it is beyond a limit of the reader.",
                });
            }

            if (!summary.HeaderSeen || run.Header == null)
                return Refused(summary.HeaderRejected ? "its header is damaged or outside the closed schema (a label that does not fit, or a number out of the range the reducer writes; the line is not shown)." : "it has no header.");
            if (summary.UnsupportedSchema != null)
            {
                return Refused("its header says schema " + summary.UnsupportedSchema.Value.ToString(CultureInfo.InvariantCulture) + "; this tool reads schema "
                    + SignatureHeader.CurrentSchema.ToString(CultureInfo.InvariantCulture) + " only (positions and sequence numbers changed meaning between schemas). Reduce the capture again.");
            }

            builder.Finish();
            if (summary.Rejected > 0 || builder.Malformed > 0)
                return Refused("it holds lines that are damaged or outside the closed schema (the lines are not shown; the read stops at the first).");
            if (builder.Mislabelled > 0)
                return Refused("its header says it is share-safe, but it holds what a share-safe signature drops (sizes, block counts, fields or object lists of the messages that fingerprint a region): it is mislabelled, and a comparison would take a dropped field for a default. Reduce the capture again with --share-safe.");
            if (run.Packets.Count < run.Header.Packets)
                return Refused("it is truncated: its header counts more packets than the file holds.");
            if (run.Packets.Count > run.Header.Packets)
                return Refused("it holds more packets than its header counts.");

            run.UnknownKinds = summary.UnknownKinds;
            return new LoadedRun { Run = run };
        }

        private static LoadedRun Refused(string reason)
        {
            return new LoadedRun { Refusal = reason };
        }

        /// <summary>Takes the records one at a time and keeps what the comparison needs of them.</summary>
        private sealed class Builder
        {
            private readonly RunData _run;
            private readonly Vocabulary _vocabulary;
            private readonly ReaderLimits _limits;
            private readonly Dictionary<string, int> _nameIds = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly Dictionary<(int circuit, bool outbound, long sequence), int> _sends = new Dictionary<(int, bool, long), int>();
            private readonly List<(long t, int index, bool reliable, bool acked, bool outbound)> _sendList = new List<(long, int, bool, bool, bool)>();
            private readonly Dictionary<(int pair, int circuit), Queue<RequestEvent>> _open = new Dictionary<(int, int), Queue<RequestEvent>>();
            private readonly Dictionary<(string name, bool outbound), List<int>> _asRequest = new Dictionary<(string, bool), List<int>>();
            private readonly Dictionary<(string name, bool outbound), List<int>> _asResponse = new Dictionary<(string, bool), List<int>>();
            private readonly Dictionary<string, int> _markerCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            private int _records;
            private int _shapeKeys;
            private int _segment = -1;
            private int _lastOwnCircuit = -1;
            private bool _newOrigin;
            private long _previousT = long.MinValue;
            private HashSet<string> _previousAnimations = new HashSet<string>(StringComparer.Ordinal);

            public Builder(RunData run, Vocabulary vocabulary, ReaderLimits limits)
            {
                _run = run;
                _vocabulary = vocabulary;
                _limits = limits;
                for (int i = 0; i < ResponsePairs.All.Count; i++)
                {
                    ResponsePair p = ResponsePairs.All[i];
                    Add(_asRequest, (p.Request, p.RequestOut), i);
                    Add(_asResponse, (p.Response, !p.RequestOut), i);
                }
            }

            /// <summary>Own updates whose numbers are not the three, three, three finite numbers the reducer writes.</summary>
            public int Malformed { get; private set; }

            /// <summary>Packets of a signature whose header says share-safe that hold what a share-safe reduction drops.</summary>
            public int Mislabelled { get; private set; }

            private static void Add(Dictionary<(string, bool), List<int>> map, (string, bool) key, int pair)
            {
                if (!map.TryGetValue(key, out List<int> list))
                    map[key] = list = new List<int>();
                list.Add(pair);
            }

            public void OnHeader(SignatureHeader header)
            {
                _run.Header = header;
                _run.Phases.Add(new PhaseInfo { Name = RunData.StartPhase });
                _run.Shapes.Add(new Dictionary<string, MessageAgg>(StringComparer.Ordinal));
            }

            /// <summary>A line of a kind the reader does not know is a record all the same, as far as the limit goes: a file of them is as long to read as any other.</summary>
            public void OnUnknownKind()
            {
                if (++_records > _limits.MaxRecords)
                    throw new LoadLimitException("records");
            }

            public void OnRecord(SignatureRecord record)
            {
                if (_run.Header == null)
                {
                    _run.BeforeHeader++;
                    return;
                }

                if (++_records > _limits.MaxRecords)
                    throw new LoadLimitException("records");
                if (record.T < _previousT)
                    _run.OutOfOrder++;
                _previousT = record.T;
                if (record.T > _run.LastT)
                    _run.LastT = record.T;

                switch (record)
                {
                    case MarkerRecord marker:
                        NewPhase(marker);
                        break;
                    case OwnOriginRecord:
                        _newOrigin = true;
                        break;
                    case PacketRecord packet:
                        Packet(packet);
                        break;
                    case ViewerUpdateRecord update:
                        _run.ViewerUpdates.Add(new ViewerSample { T = update.T, Phase = _run.Phases.Count - 1, RegionSeq = update.RegionSeq, Stale = update.Stale, Snap = update.Snap, Correction = update.Correction, Dilation = update.TimeDilation });
                        break;
                }
            }

            private void NewPhase(MarkerRecord marker)
            {
                if (_run.Phases.Count >= _limits.MaxPhases)
                    throw new LoadLimitException("phases");
                PhaseInfo current = _run.Phases[^1];
                current.End = _run.Packets.Count;
                current.EndT = Math.Max(marker.T, current.StartT);
                _markerCounts.TryGetValue(marker.Name, out int seen);
                _markerCounts[marker.Name] = ++seen;
                string name = seen == 1 ? marker.Name : marker.Name + "#" + seen.ToString(CultureInfo.InvariantCulture);
                _run.Phases.Add(new PhaseInfo { Name = name, First = _run.Packets.Count, StartT = marker.T });
                _run.Shapes.Add(new Dictionary<string, MessageAgg>(StringComparer.Ordinal));
            }

            public void Finish()
            {
                PhaseInfo last = _run.Phases[^1];
                last.End = _run.Packets.Count;
                last.EndT = Math.Max(_run.LastT, last.StartT);
                foreach ((long t, int index, bool reliable, bool acked, bool outbound) send in _sendList)
                {
                    if (send.reliable && !send.acked)
                        _run.Unacknowledged.Add(new AckEvent(send.index, send.outbound, 0));
                }
            }

            private int NameId(string name)
            {
                if (!_nameIds.TryGetValue(name, out int id))
                {
                    id = _run.Names.Count;
                    _run.Names.Add(name);
                    _nameIds[name] = id;
                }

                return id;
            }

            private void Packet(PacketRecord p)
            {
                int index = _run.Packets.Count;
                if (_run.Header.ShareSafe && !ShareSafe.IsStripped(p.Name, p))
                    Mislabelled++;
                string name = _vocabulary.Message(p.Name);
                if (name == Vocabulary.Unrecognised)
                    _run.UnrecognisedNames++;
                bool outbound = p.Dir == "out";

                // Every packet is a send of its own sequence number on its circuit in its direction: the first is the send, the later ones with the same number are resends or repeats.
                (int, bool, long) key = (p.Circuit, outbound, p.Sequence);
                bool repeated = _sends.ContainsKey(key);
                if (!repeated)
                {
                    _sends[key] = _sendList.Count;
                    _sendList.Add((p.T, index, p.Reliable, false, outbound));
                }

                // The acknowledgements this packet carries, of the other direction's numbers on this circuit.
                foreach (long acked in p.Acked)
                {
                    if (_sends.TryGetValue((p.Circuit, !outbound, acked), out int at))
                    {
                        (long t, int sentIndex, bool reliable, bool done, bool sentOut) send = _sendList[at];
                        if (send.reliable && !send.done)
                        {
                            _sendList[at] = (send.t, send.sentIndex, send.reliable, true, send.sentOut);
                            double ms = (p.T - send.t) / 1000.0;
                            if (ms >= 0)
                                _run.Acks.Add(new AckEvent(send.sentIndex, send.sentOut, ms));
                        }
                    }
                }

                _run.Packets.Add(new Pk(p.T, NameId(name), outbound, p.Circuit, p.Sequence, p.Reliable, p.Resent, p.Size ?? -1, p.Acks, repeated));

                if (name != Vocabulary.Unrecognised && name != "?")
                {
                    Requests(name, outbound, p, index);
                    Shape(name, p);
                    Specific(name, outbound, p, index);
                }

                if (p.Own != null)
                    Own(p, index);
            }

            private void Requests(string name, bool outbound, PacketRecord p, int index)
            {
                if (_asRequest.TryGetValue((name, outbound), out List<int> asked))
                {
                    foreach (int pair in asked)
                    {
                        if (!_open.TryGetValue((pair, p.Circuit), out Queue<RequestEvent> queue))
                            _open[(pair, p.Circuit)] = queue = new Queue<RequestEvent>();
                        RequestEvent request = new RequestEvent { PacketIndex = index, Pair = pair };
                        _run.Requests.Add(request);
                        if (queue.Count < 100_000)
                            queue.Enqueue(request);
                    }
                }

                if (_asResponse.TryGetValue((name, outbound), out List<int> answered))
                {
                    foreach (int pair in answered)
                    {
                        if (_open.TryGetValue((pair, p.Circuit), out Queue<RequestEvent> queue) && queue.Count > 0)
                        {
                            RequestEvent request = queue.Dequeue();
                            request.Answered = true;
                            long requestT = _run.Packets[request.PacketIndex].T;
                            request.Milliseconds = Math.Max(0, (p.T - requestT) / 1000.0);
                        }
                    }
                }
            }

            private void Shape(string name, PacketRecord p)
            {
                Dictionary<string, MessageAgg> phase = _run.Shapes[^1];
                if (!phase.TryGetValue(name, out MessageAgg agg))
                    phase[name] = agg = new MessageAgg();
                agg.Packets++;
                foreach (BlockShape block in p.Shape)
                {
                    foreach (FieldShape field in block.Fields)
                    {
                        // Only a block and a field the message's own class has: the names alone would let any block stand with any field, and a record is kept of each key.
                        string fieldKey = _vocabulary.Pair(name, block.Name, field.Name);
                        if (fieldKey == null)
                            continue;
                        if (!agg.Fields.TryGetValue(fieldKey, out FieldAgg f))
                        {
                            if (++_shapeKeys > _limits.MaxShapeKeys)
                                throw new LoadLimitException("keys");
                            agg.Fields[fieldKey] = f = new FieldAgg();
                        }

                        f.Add(field);
                    }
                }
            }

            /// <summary>The value of a number field the signature writes, 0 when the field is absent (an absent field is at its default).</summary>
            private static long NumberOf(PacketRecord p, string block, string field)
            {
                foreach (BlockShape b in p.Shape)
                {
                    if (b.Name != block)
                        continue;
                    foreach (FieldShape f in b.Fields)
                    {
                        if (f.Name == field && f.Kind == FieldKind.Number && !f.IsFloat && f.IntMin is decimal v && v >= 0 && v <= uint.MaxValue)
                            return (long)v;
                    }
                }

                return 0;
            }

            private void Specific(string name, bool outbound, PacketRecord p, int index)
            {
                switch (name)
                {
                    case "AgentUpdate" when outbound:
                        _run.Flags.Add(new FlagSample(index, p.T, (uint)NumberOf(p, "AgentData", "ControlFlags")));
                        break;
                    case "SetAlwaysRun" when outbound:
                        _run.AlwaysRun.Add(new ValueEvent(index, p.T, NumberOf(p, "AgentData", "AlwaysRun")));
                        break;
                    case "AvatarAnimation" when !outbound:
                        OwnAnimation(p, index);
                        break;
                }
            }

            private void OwnAnimation(PacketRecord p, int index)
            {
                bool self = false;
                List<string> names = new List<string>();
                foreach (BlockShape b in p.Shape)
                {
                    foreach (FieldShape f in b.Fields)
                    {
                        if (b.Name == "Sender" && f.Name == "ID" && f.Kind == FieldKind.Alias && f.Aliases.Any(a => a.Name == "self"))
                            self = true;
                        if (b.Name == "AnimationList" && f.Name == "AnimID" && f.Kind == FieldKind.Alias)
                        {
                            foreach (AliasRef alias in f.Aliases)
                                names.Add(_vocabulary.Animation(alias.Name) ?? (alias.Name.StartsWith("anim:", StringComparison.Ordinal) ? Vocabulary.Unrecognised : "(other)"));
                        }
                    }
                }

                if (self)
                    _run.Animations.Add(new AnimationEvent { PacketIndex = index, Names = names.ToArray() });
            }

            private void Own(PacketRecord p, int index)
            {
                OwnUpdate o = p.Own;
                if (!Three(o.Position) || !Three(o.Velocity) || !Three(o.Acceleration) || !double.IsFinite(o.TimeDilation))
                {
                    Malformed++;
                    return;
                }

                if (_newOrigin || _segment < 0 || p.Circuit != _lastOwnCircuit)
                    _segment++;
                _newOrigin = false;
                _lastOwnCircuit = p.Circuit;
                _run.Own.Add(new OwnSample
                {
                    T = p.T,
                    PacketIndex = index,
                    Circuit = p.Circuit,
                    Segment = _segment,
                    Sequence = p.Sequence,
                    Position = o.Position.Select(v => (double)v).ToArray(),
                    Velocity = o.Velocity.Select(v => (double)v).ToArray(),
                    Acceleration = o.Acceleration.Select(v => (double)v).ToArray(),
                    Dilation = o.TimeDilation,
                });
            }

            private static bool Three(float[] values)
            {
                return values != null && values.Length == 3 && values.All(float.IsFinite);
            }
        }
    }
}
