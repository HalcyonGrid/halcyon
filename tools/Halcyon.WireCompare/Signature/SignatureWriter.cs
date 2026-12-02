using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Halcyon.WireCompare.Signature
{
    /// <summary>
    /// Writes a signature as JSON lines: the header, then one line per packet or marker (<c>k</c> is <c>header</c>, <c>pkt</c> or <c>mark</c>). Every string that goes out is checked against the pattern of its
    /// slot first, and none of those patterns allows a quote, a backslash, a space (other than in the viewer build) or any character outside ASCII, so nothing needs escaping and no free text can
    /// get through: a reducer that puts a name, a chat line or an id where an alias belongs fails here, loudly, instead of writing it. The error never repeats the string.
    /// </summary>
    internal static class SignatureWriter
    {
        private const RegexOptions Options = RegexOptions.CultureInvariant;

        private static readonly Regex NamePattern = new Regex(@"^(\?|[A-Za-z0-9_]{1,64})\z", Options);
        private static readonly Regex NumberPattern = new Regex(@"^(none|[HMLF][0-9]{1,5})\z", Options);
        private static readonly Regex AliasPattern = new Regex(@"^(self|session|secure-session|null|region-[0-9]{1,7}|u[0-9]{1,7}|o[0-9]{1,7}|anim:[A-Z0-9_]{1,48}|tex:[a-z]{1,16})\z", Options);
        private static readonly Regex MarkerPattern = new Regex(@"^[a-z0-9-]{1,32}\z", Options);
        private static readonly Regex LabelPattern = new Regex(@"^[a-z0-9][a-z0-9._-]{0,31}\z", Options);
        private static readonly Regex ToolPattern = new Regex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,47}\z", Options);
        private static readonly Regex ViewerPattern = new Regex(@"^[A-Za-z0-9][A-Za-z0-9._ +-]{0,63}\z", Options);
        private static readonly Regex CommitPattern = new Regex(@"^([0-9a-f]{4,40}|none|unknown)\z", Options);
        private static readonly Regex IncompletePattern = new Regex(@"^[a-z][a-z-]{0,23}\z", Options);
        private static readonly Regex DatePattern = new Regex(@"^([0-9]{4}-[0-9]{2}-[0-9]{2}|unknown)\z", Options);

        /// <summary>True when the text is an alias or public-constant name of the closed set.</summary>
        public static bool IsAlias(string text)
        {
            return text != null && AliasPattern.IsMatch(text);
        }

        public static bool IsLabel(string text)
        {
            return text != null && LabelPattern.IsMatch(text);
        }

        public static bool IsViewerBuild(string text)
        {
            return text != null && ViewerPattern.IsMatch(text);
        }

        public static bool IsCommit(string text)
        {
            return text != null && CommitPattern.IsMatch(text);
        }

        public static bool IsMarkerName(string text)
        {
            return text != null && MarkerPattern.IsMatch(text);
        }

        public static bool IsName(string text)
        {
            return text != null && NamePattern.IsMatch(text);
        }

        public static bool IsNumber(string text)
        {
            return text != null && NumberPattern.IsMatch(text);
        }

        public static bool IsTool(string text)
        {
            return text != null && ToolPattern.IsMatch(text);
        }

        public static bool IsIncompleteCode(string text)
        {
            return text != null && IncompletePattern.IsMatch(text);
        }

        public static bool IsDate(string text)
        {
            return text != null && DatePattern.IsMatch(text);
        }

        public static void Write(SignatureFile file, TextWriter output)
        {
            ArgumentNullException.ThrowIfNull(file);
            ArgumentNullException.ThrowIfNull(output);
            WriteHeader(file.Header, output);
            int index = 0;
            foreach (SignatureRecord record in file.Records)
                WriteRecord(record, ++index, output);
        }

        /// <summary>The header line. Written first, so the streaming reducer (which knows its counters after reading the capture once) calls it before the records.</summary>
        public static void WriteHeader(SignatureHeader header, TextWriter output)
        {
            ArgumentNullException.ThrowIfNull(header);
            ArgumentNullException.ThrowIfNull(output);
            output.Write(Header(header));
            output.Write('\n');
        }

        /// <summary>One record's line. <paramref name="index"/> is its place in the file, for the error that names the record and never its text.</summary>
        public static void WriteRecord(SignatureRecord record, int index, TextWriter output)
        {
            ArgumentNullException.ThrowIfNull(record);
            ArgumentNullException.ThrowIfNull(output);
            switch (record)
            {
                case PacketRecord p:
                    output.Write(Packet(p, index));
                    break;
                case OwnOriginRecord o:
                    output.Write("{\"k\":\"ownorigin\",\"t\":" + Int(o.T) + ",\"circ\":" + Int(o.Circuit) + "}");
                    break;
                case ViewerUpdateRecord v:
                    {
                        StringBuilder b = new StringBuilder("{\"k\":\"vrec\",\"t\":").Append(Int(v.T));
                        ViewerUpdateJson.Write(b, v, index);
                        output.Write(b.Append('}').ToString());
                        break;
                    }

                case MarkerRecord m:
                    output.Write("{\"k\":\"mark\",\"t\":" + Int(m.T) + ",\"name\":" + Token(m.Name, MarkerPattern, "marker name", index) + "}");
                    break;
                default:
                    throw new InvalidOperationException("Record " + index.ToString(CultureInfo.InvariantCulture) + " is of a kind the schema does not have.");
            }

            output.Write('\n');
        }

        public static string ToText(SignatureFile file)
        {
            StringWriter w = new StringWriter(CultureInfo.InvariantCulture);
            Write(file, w);
            return w.ToString();
        }

        private static string Int(long v)
        {
            return v.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The string as a JSON string, after checking it against its slot's pattern. The pattern admits no character that needs escaping.</summary>
        private static string Token(string value, Regex pattern, string slot, int record)
        {
            if (value == null || !pattern.IsMatch(value))
                throw new InvalidOperationException("The " + slot + " of record " + record.ToString(CultureInfo.InvariantCulture) + " is not in the closed schema (its text is not shown).");
            return "\"" + value + "\"";
        }

        private static string Header(SignatureHeader h)
        {
            StringBuilder b = new StringBuilder();
            b.Append("{\"k\":\"header\",\"schema\":").Append(Int(h.Schema));
            b.Append(",\"scenario\":").Append(Token(h.Scenario, LabelPattern, "scenario label", 0));
            b.Append(",\"grid\":").Append(Token(h.Grid, LabelPattern, "grid label", 0));
            b.Append(",\"run\":").Append(Int(h.Run));
            b.Append(",\"tool\":").Append(Token(h.Tool, ToolPattern, "tool name", 0));
            b.Append(",\"viewer\":").Append(Token(h.Viewer, ViewerPattern, "viewer build", 0));
            b.Append(",\"halcyon\":").Append(Token(h.HalcyonCommit, CommitPattern, "Halcyon commit", 0));
            b.Append(",\"date\":").Append(Token(h.Date, DatePattern, "date", 0));
            b.Append(",\"share_safe\":").Append(h.ShareSafe ? "true" : "false");
            b.Append(",\"tres\":").Append(Int(h.TimeResolutionMs));
            // Every position in the file is relative to the owner's first own position of a stay on one circuit (an ownorigin record marks each): no absolute position is written, and positions are
            // comparable only within one circuit index and one origin.
            b.Append(",\"positions\":\"relative-per-circuit\"");
            b.Append(",\"packets\":").Append(Int(h.Packets));
            b.Append(",\"skipped\":").Append(Int(h.Skipped));
            b.Append(",\"fragments\":").Append(Int(h.Fragments));
            b.Append(",\"decodefail\":").Append(Int(h.DecodeFailures));
            b.Append(",\"othercircuits\":").Append(Int(h.OtherCircuits));
            b.Append(",\"othertraffic\":").Append(Int(h.OtherTraffic));
            b.Append(",\"overlimit\":").Append(Int(h.OverLimit));
            if (h.Incomplete != null)
                b.Append(",\"incomplete\":").Append(Token(h.Incomplete, IncompletePattern, "incomplete code", 0));
            b.Append('}');
            return b.ToString();
        }

        private static string Packet(PacketRecord p, int index)
        {
            if (p.Dir != "in" && p.Dir != "out")
                throw new InvalidOperationException("The direction of record " + index.ToString(CultureInfo.InvariantCulture) + " is neither in nor out.");

            StringBuilder b = new StringBuilder();
            b.Append("{\"k\":\"pkt\",\"t\":").Append(Int(p.T));
            b.Append(",\"dir\":\"").Append(p.Dir).Append('"');
            b.Append(",\"circ\":").Append(Int(p.Circuit));
            b.Append(",\"seq\":").Append(Int(p.Sequence));
            b.Append(",\"rel\":").Append(p.Reliable ? "true" : "false");
            b.Append(",\"res\":").Append(p.Resent ? "true" : "false");
            b.Append(",\"zc\":").Append(p.Zerocoded ? "true" : "false");
            b.Append(",\"acks\":").Append(Int(p.Acks));
            if (p.Size.HasValue)
                b.Append(",\"size\":").Append(Int(p.Size.Value));
            b.Append(",\"name\":").Append(Token(p.Name, NamePattern, "message name", index));
            if (p.Number != null)
                b.Append(",\"num\":").Append(Token(p.Number, NumberPattern, "message number", index));
            b.Append(",\"acked\":[");
            for (int i = 0; i < p.Acked.Count; i++)
            {
                if (i > 0)
                    b.Append(',');
                b.Append(Int(p.Acked[i]));
            }

            b.Append("],\"shape\":{");
            for (int i = 0; i < p.Shape.Count; i++)
            {
                if (i > 0)
                    b.Append(',');
                Block(b, p.Shape[i], index);
            }

            b.Append('}');
            if (p.Own != null)
                Own(b, p.Own);
            b.Append('}');
            return b.ToString();
        }

        private static void Block(StringBuilder b, BlockShape block, int index)
        {
            b.Append(Token(block.Name, NamePattern, "block name", index)).Append(":{");
            bool any = false;
            if (!block.CountHidden)
            {
                b.Append("\"n\":").Append(Int(block.Count));
                any = true;
            }

            if (block.Fields.Count > 0)
            {
                b.Append(any ? ",\"f\":{" : "\"f\":{");
                any = true;
                for (int i = 0; i < block.Fields.Count; i++)
                {
                    if (i > 0)
                        b.Append(',');
                    Field(b, block.Fields[i], index);
                }

                b.Append('}');
            }

            if (block.Objects.Count > 0)
            {
                b.Append(any ? ",\"o\":[" : "\"o\":[");
                for (int i = 0; i < block.Objects.Count; i++)
                {
                    if (i > 0)
                        b.Append(',');
                    ObjectEntry o = block.Objects[i];
                    b.Append("{\"a\":").Append(Token(o.Alias?.Name, AliasPattern, "object alias", index));
                    if (o.Kind.HasValue)
                        b.Append(",\"kind\":").Append(Int(o.Kind.Value));
                    if (o.Flags.HasValue)
                        b.Append(",\"flags\":").Append(Int(o.Flags.Value));
                    if (o.Size.HasValue)
                        b.Append(",\"size\":").Append(Int(o.Size.Value));
                    b.Append('}');
                }

                b.Append(']');
            }

            b.Append('}');
        }

        private static void Field(StringBuilder b, FieldShape f, int index)
        {
            b.Append(Token(f.Name, NamePattern, "field name", index)).Append(":{\"set\":").Append(Int(f.Set));
            switch (f.Kind)
            {
                case FieldKind.Number:
                    if (f.IsFloat)
                        b.Append(",\"fl\":").Append(f.IsSingle ? "2" : "1");
                    b.Append(",\"d\":").Append(Int(f.Distinct));
                    if (f.IsFloat)
                    {
                        b.Append(",\"min\":").Append(Float(f.FloatMin ?? 0, f.IsSingle));
                        b.Append(",\"max\":").Append(Float(f.FloatMax ?? 0, f.IsSingle));
                    }
                    else
                    {
                        b.Append(",\"min\":").Append((f.IntMin ?? 0).ToString(CultureInfo.InvariantCulture));
                        b.Append(",\"max\":").Append((f.IntMax ?? 0).ToString(CultureInfo.InvariantCulture));
                    }

                    break;

                case FieldKind.Count:
                    b.Append(",\"d\":").Append(Int(f.Distinct));
                    break;

                case FieldKind.Alias:
                    b.Append(",\"d\":").Append(Int(f.Distinct)).Append(",\"a\":[");
                    for (int i = 0; i < f.Aliases.Count; i++)
                    {
                        if (i > 0)
                            b.Append(',');
                        b.Append(Token(f.Aliases[i].Name, AliasPattern, "alias", index));
                    }

                    b.Append(']');
                    break;

                case FieldKind.Bytes:
                    b.Append(",\"len\":[").Append(Int(f.LengthMin)).Append(',').Append(Int(f.LengthMax)).Append(']');
                    break;
            }

            b.Append('}');
        }

        private static string Float(double v, bool single)
        {
            if (!double.IsFinite(v))
                throw new InvalidOperationException("A number that is not finite cannot be written.");
            return single ? ((float)v).ToString("R", CultureInfo.InvariantCulture) : v.ToString("R", CultureInfo.InvariantCulture);
        }

        private static void Own(StringBuilder b, OwnUpdate o)
        {
            b.Append(",\"own\":{\"pos\":").Append(Floats(o.Position));
            b.Append(",\"vel\":").Append(Floats(o.Velocity));
            b.Append(",\"acc\":").Append(Floats(o.Acceleration));
            b.Append(",\"rot\":").Append(Floats(o.Rotation));
            b.Append(",\"av\":").Append(Floats(o.AngularVelocity));
            b.Append(",\"dil\":").Append(Float(o.TimeDilation, single: false)).Append('}');
        }

        private static string Floats(float[] values)
        {
            StringBuilder b = new StringBuilder("[");
            for (int i = 0; i < values.Length; i++)
            {
                if (i > 0)
                    b.Append(',');
                b.Append(Float(values[i], single: true));
            }

            return b.Append(']').ToString();
        }
    }

    /// <summary>What a streaming read of a signature left behind: the lines it refused, and the lines of a kind it does not read.</summary>
    internal sealed class ReadSummary
    {
        /// <summary>Lines that were not JSON, not an object, outside the closed schema (a string that does not fit its slot, a number out of range), or a second header. None of their text is kept.</summary>
        public int Rejected { get; set; }

        /// <summary>Well-formed lines whose kind (<c>k</c>) this reader does not know: a later schema's record kinds are counted here, never half read.</summary>
        public int UnknownKinds { get; set; }

        /// <summary>The header's schema when it is not the one this tool reads (the records are then not read at all).</summary>
        public int? UnsupportedSchema { get; set; }

        public bool HeaderSeen { get; set; }

        /// <summary>True when a line of kind <c>header</c> was refused (a label that does not fit, a number out of range): there is no header, though there was a line for it.</summary>
        public bool HeaderRejected { get; set; }
    }

    /// <summary>
    /// Reads a signature back (for <c>show</c> and the comparer). Lenient about a damaged line (it is skipped and counted in <see cref="ReadSummary.Rejected"/>), never about its text: a string that does not
    /// fit its slot's pattern refuses the whole line, so a hostile or damaged file cannot get its text onto a terminal or into a report. The comparer reads with <see cref="Stream"/>, a record at a time.
    /// </summary>
    internal static class SignatureReader
    {
        /// <summary>The largest time resolution the reducer takes (<c>--time-resolution</c>): a header that says more is not one it wrote.</summary>
        public const int MaxTimeResolutionMs = 10_000;

        public static SignatureFile Read(TextReader input)
        {
            ArgumentNullException.ThrowIfNull(input);
            SignatureFile file = new SignatureFile();
            ReadSummary summary = Stream(input, h => file.Header = h, file.Records.Add);
            file.UnsupportedSchema = summary.UnsupportedSchema;
            return file;
        }

        /// <summary>
        /// Reads the lines one at a time and hands the header (once) and each record to the callbacks, so that a signature of hundreds of thousands of records is never held whole. A header of another
        /// schema is handed over and ends the read.
        /// </summary>
        public static ReadSummary Stream(TextReader input, Action<SignatureHeader> onHeader, Action<SignatureRecord> onRecord, Action onUnknownKind = null, bool stopAtRejected = false)
        {
            ArgumentNullException.ThrowIfNull(input);
            ArgumentNullException.ThrowIfNull(onHeader);
            ArgumentNullException.ThrowIfNull(onRecord);
            ReadSummary summary = new ReadSummary();
            string line;
            while (!(stopAtRejected && summary.Rejected > 0) && (line = input.ReadLine()) != null)
            {
                if (line.Length == 0)
                    continue;
                bool inHeader = false;
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(line);
                    JsonElement root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("k", out JsonElement k) || k.ValueKind != JsonValueKind.String)
                    {
                        summary.Rejected++;
                        continue;
                    }

                    switch (k.GetString())
                    {
                        case "header":
                            if (summary.HeaderSeen)
                            {
                                summary.Rejected++;
                                break;
                            }

                            SignatureHeader h = new SignatureHeader();
                            inHeader = true;
                            ReadHeader(root, h);
                            inHeader = false;
                            summary.HeaderSeen = true;
                            onHeader(h);
                            if (h.Schema != SignatureHeader.CurrentSchema)
                            {
                                summary.UnsupportedSchema = h.Schema;
                                return summary;
                            }

                            break;
                        case "pkt":
                            onRecord(ReadPacket(root));
                            break;
                        case "ownorigin":
                            onRecord(new OwnOriginRecord { T = Long(root, "t"), Circuit = Int(root, "circ", int.MinValue) });
                            break;
                        case "vrec":
                            {
                                ViewerUpdateRecord v = ViewerUpdateJson.Read(root);
                                v.T = Long(root, "t");
                                onRecord(v);
                                break;
                            }

                        case "mark":
                            onRecord(new MarkerRecord { T = Long(root, "t"), Name = Need(Str(root, "name"), SignatureWriter.IsMarkerName) });
                            break;
                        default:
                            summary.UnknownKinds++;
                            onUnknownKind?.Invoke();
                            break;
                    }
                }
                catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or KeyNotFoundException or ArgumentException or OverflowException or IndexOutOfRangeException)
                {
                    // A line outside the closed schema (a string that does not fit its slot) is not read at all.
                    summary.Rejected++;
                    if (inHeader)
                        summary.HeaderRejected = true;
                }
            }

            return summary;
        }

        /// <summary>The text when it fits its slot's pattern; otherwise the whole line is refused.</summary>
        private static string Need(string text, Func<string, bool> fits)
        {
            if (!fits(text))
                throw new FormatException();
            return text;
        }

        private static long Long(JsonElement e, string name)
        {
            return e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long l) ? l : 0;
        }

        /// <summary>
        /// A whole number that fits an int, as the reducer writes one: a number the property holds that does not (a fraction, a string, one past the range, a negative where none is written) refuses the line, and a
        /// number is never cast down to an int (2^32 + 30 would read as 30). An absent property is 0.
        /// </summary>
        private static int Int(JsonElement e, string name, int min = 0, int max = int.MaxValue)
        {
            if (!e.TryGetProperty(name, out JsonElement v))
                return 0;
            if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out long l) || l < min || l > max)
                throw new FormatException();
            return (int)l;
        }

        private static string Str(JsonElement e, string name)
        {
            return e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }

        private static bool Bool(JsonElement e, string name)
        {
            return e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.True;
        }

        private static void ReadHeader(JsonElement e, SignatureHeader h)
        {
            h.Schema = Int(e, "schema");
            h.Scenario = Need(Str(e, "scenario"), SignatureWriter.IsLabel);
            h.Grid = Need(Str(e, "grid"), SignatureWriter.IsLabel);
            h.Run = Int(e, "run");
            h.Tool = Need(Str(e, "tool") ?? "unknown", SignatureWriter.IsTool);
            h.Viewer = Need(Str(e, "viewer") ?? "unknown", SignatureWriter.IsViewerBuild);
            h.HalcyonCommit = Need(Str(e, "halcyon") ?? "none", SignatureWriter.IsCommit);
            h.Date = Need(Str(e, "date") ?? "unknown", SignatureWriter.IsDate);
            h.ShareSafe = Bool(e, "share_safe");
            h.TimeResolutionMs = Int(e, "tres", 0, MaxTimeResolutionMs);
            h.Packets = Int(e, "packets");
            h.Skipped = Int(e, "skipped");
            h.Fragments = Int(e, "fragments");
            h.DecodeFailures = Int(e, "decodefail");
            h.OtherCircuits = Int(e, "othercircuits");
            h.OtherTraffic = Int(e, "othertraffic");
            h.OverLimit = Int(e, "overlimit");
            h.Incomplete = Str(e, "incomplete") == null ? null : Need(Str(e, "incomplete"), SignatureWriter.IsIncompleteCode);
        }

        private static PacketRecord ReadPacket(JsonElement e)
        {
            PacketRecord p = new PacketRecord
            {
                T = Long(e, "t"),
                Dir = Need(Str(e, "dir"), d => d == "in" || d == "out"),
                Circuit = Int(e, "circ", int.MinValue),
                Sequence = Long(e, "seq"),
                Reliable = Bool(e, "rel"),
                Resent = Bool(e, "res"),
                Zerocoded = Bool(e, "zc"),
                Acks = Int(e, "acks"),
                Size = e.TryGetProperty("size", out JsonElement size) && size.ValueKind == JsonValueKind.Number ? (int?)size.GetInt32() : null,
                Name = Need(Str(e, "name"), SignatureWriter.IsName),
                Number = Str(e, "num") == null ? null : Need(Str(e, "num"), SignatureWriter.IsNumber),
            };
            if (e.TryGetProperty("acked", out JsonElement acked) && acked.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement a in acked.EnumerateArray())
                    p.Acked.Add(a.GetInt64());
            }

            if (e.TryGetProperty("shape", out JsonElement shape) && shape.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty block in shape.EnumerateObject())
                    p.Shape.Add(ReadBlock(block));
            }

            if (e.TryGetProperty("own", out JsonElement own) && own.ValueKind == JsonValueKind.Object)
            {
                p.Own = new OwnUpdate
                {
                    Position = Floats(own, "pos"),
                    Velocity = Floats(own, "vel"),
                    Acceleration = Floats(own, "acc"),
                    Rotation = Floats(own, "rot"),
                    AngularVelocity = Floats(own, "av"),
                    TimeDilation = own.TryGetProperty("dil", out JsonElement d) ? d.GetDouble() : 0,
                };
            }

            return p;
        }

        private static float[] Floats(JsonElement e, string name)
        {
            List<float> list = new List<float>();
            if (e.TryGetProperty(name, out JsonElement a) && a.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement v in a.EnumerateArray())
                    list.Add(v.GetSingle());
            }

            return list.ToArray();
        }

        private static BlockShape ReadBlock(JsonProperty block)
        {
            BlockShape shape = new BlockShape { Name = Need(block.Name, SignatureWriter.IsName), Count = Int(block.Value, "n"), CountHidden = !block.Value.TryGetProperty("n", out _) };
            if (block.Value.TryGetProperty("f", out JsonElement fields) && fields.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty f in fields.EnumerateObject())
                    shape.Fields.Add(ReadField(f));
            }

            if (block.Value.TryGetProperty("o", out JsonElement objects) && objects.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement o in objects.EnumerateArray())
                {
                    shape.Objects.Add(new ObjectEntry
                    {
                        Alias = new AliasRef { Slot = -1, Name = Need(Str(o, "a"), SignatureWriter.IsAlias) },
                        Kind = o.TryGetProperty("kind", out JsonElement k) ? (int?)k.GetInt32() : null,
                        Flags = o.TryGetProperty("flags", out JsonElement fl) ? (uint?)fl.GetUInt32() : null,
                        Size = o.TryGetProperty("size", out JsonElement osize) && osize.ValueKind == JsonValueKind.Number ? (int?)osize.GetInt32() : null,
                    });
                }
            }

            return shape;
        }

        private static FieldShape ReadField(JsonProperty f)
        {
            JsonElement v = f.Value;
            FieldShape shape = new FieldShape { Name = Need(f.Name, SignatureWriter.IsName), Set = Int(v, "set"), Distinct = Int(v, "d") };
            if (v.TryGetProperty("a", out JsonElement aliases))
            {
                shape.Kind = FieldKind.Alias;
                foreach (JsonElement a in aliases.EnumerateArray())
                    shape.Aliases.Add(new AliasRef { Slot = -1, Name = Need(a.GetString(), SignatureWriter.IsAlias) });
            }
            else if (v.TryGetProperty("len", out JsonElement len))
            {
                shape.Kind = FieldKind.Bytes;
                shape.LengthMin = len[0].GetInt32();
                shape.LengthMax = len[1].GetInt32();
            }
            else if (v.TryGetProperty("min", out JsonElement min) && v.TryGetProperty("max", out JsonElement max))
            {
                shape.Kind = FieldKind.Number;
                if (v.TryGetProperty("fl", out JsonElement fl))
                {
                    shape.IsFloat = true;
                    shape.IsSingle = fl.GetInt32() == 2;
                    shape.FloatMin = min.GetDouble();
                    shape.FloatMax = max.GetDouble();
                }
                else
                {
                    shape.IntMin = min.GetDecimal();
                    shape.IntMax = max.GetDecimal();
                }
            }
            else if (v.TryGetProperty("d", out _))
            {
                shape.Kind = FieldKind.Count;
            }
            else
            {
                shape.Kind = FieldKind.Opaque;
            }

            return shape;
        }
    }
}
