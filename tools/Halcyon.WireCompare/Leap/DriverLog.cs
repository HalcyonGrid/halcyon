using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Halcyon.WireCompare.Kit;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>The closed sets of the driver log.</summary>
    internal static class DriverLogSchema
    {
        public const int Schema = 1;

        /// <summary>The result of a step as the log says it: <c>ok</c>, <c>skipped</c> (a step the run did not reach), the codes of an <c>FSTest</c> error and the driver's own.</summary>
        public static IReadOnlyList<string> StepCodes { get; } = new[]
        {
            "ok", "skipped", "timeout", "stopped", "refused", "no-seat", "needs-patch", "viewer-gone",
            "replaced", "teleport-in-progress", "logging-out", "disconnected", "not-in-world", "no-avatar", "viewer-exiting", "child-exited",
        };

        /// <summary>Why a run ended, as the outcome line and the header of the signature say it. <c>complete</c> is the only one that is not an incomplete run.</summary>
        public static IReadOnlyList<string> Reasons { get; } = new[] { "complete", "stopped", "step-failed", "timeout", "refused", "viewer-gone", "unsupported", "flooded", "log-limit" };
    }

    /// <summary>
    /// The driver log (brief 51 stage C): a JSON-lines file in the owner's private directory, written by the driver and read by <c>reduce --driver-log</c>. A closed schema, like the signature's: step starts and ends by the
    /// number and kind of the step and a code, the markers it sent, the viewer's start-up states, the viewer's update records (relative, made by <see cref="ViewerUpdateTracker"/> before they reach the log) and the outcome.
    /// It holds the wall clock (<c>tus</c>) the reducer relates to the capture's, so it is **deleted with the capture** (the <c>run</c> command does it); it holds no position, name, id, chat or reply of the viewer. Every value is
    /// checked against its closed set or alphabet before it is written, and an error names the slot, never the value.
    /// </summary>
    internal sealed class DriverLogWriter : IDisposable
    {
        private static readonly Regex StatePattern = new Regex(@"^STATE_[A-Z_]{1,32}\z", RegexOptions.CultureInvariant);
        private readonly TextWriter _output;
        private readonly Func<long> _now;
        private int _lines;

        public DriverLogWriter(TextWriter output, string scenario, string grid, string viewer, bool attended, Func<long> nowMicros)
        {
            _output = output ?? throw new ArgumentNullException(nameof(output));
            _now = nowMicros ?? throw new ArgumentNullException(nameof(nowMicros));
            if (!SignatureWriter.IsLabel(scenario) || !SignatureWriter.IsLabel(grid) || !SignatureWriter.IsViewerBuild(viewer))
                throw Fail("header");
            WriteLine("{\"k\":\"dheader\",\"schema\":" + DriverLogSchema.Schema.ToString(CultureInfo.InvariantCulture) + ",\"tool\":\"halcyon-wire\",\"scenario\":\"" + scenario + "\",\"grid\":\"" + grid + "\",\"viewer\":\"" + viewer
                + "\",\"mode\":\"" + (attended ? "attended" : "unattended") + "\"}");
        }

        /// <summary>The file, created mode 0600 from the first byte; <c>CreateNew</c> fails on any existing name, a planted symbolic link included, so nothing is overwritten or followed.</summary>
        public static FileStream CreatePrivate(string path)
        {
            FileStreamOptions options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read, BufferSize = 1 << 12 };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            return new FileStream(path, options);
        }

        private static InvalidOperationException Fail(string slot)
        {
            return new InvalidOperationException("The driver log's " + slot + " is not in the closed schema (its value is not shown).");
        }

        private static string Int(long v)
        {
            return v.ToString(CultureInfo.InvariantCulture);
        }

        private void WriteLine(string line)
        {
            _output.Write(line);
            _output.Write('\n');
            _output.Flush();
            _lines++;
        }

        public void State(string name)
        {
            if (name == null || !StatePattern.IsMatch(name))
                throw Fail("state");
            WriteLine("{\"k\":\"state\",\"tus\":" + Int(_now()) + ",\"name\":\"" + name + "\"}");
        }

        public void StepStart(int n, string op)
        {
            CheckStep(n, op);
            WriteLine("{\"k\":\"step\",\"tus\":" + Int(_now()) + ",\"n\":" + Int(n) + ",\"op\":\"" + op + "\",\"ev\":\"start\"}");
        }

        public void StepEnd(int n, string op, string code)
        {
            CheckStep(n, op);
            if (code == null || !DriverLogSchema.StepCodes.Contains(code))
                throw Fail("step code");
            WriteLine("{\"k\":\"step\",\"tus\":" + Int(_now()) + ",\"n\":" + Int(n) + ",\"op\":\"" + op + "\",\"ev\":\"end\",\"code\":\"" + code + "\"}");
        }

        private static void CheckStep(int n, string op)
        {
            if (n < 1 || n > 1000 || op == null || !ScenarioKit.Steps.Any(s => s.Op == op))
                throw Fail("step");
        }

        /// <summary>A marker the driver sent: the time it was sent and its name, checked against the marker alphabet.</summary>
        public void Mark(string name)
        {
            if (!SignatureWriter.IsMarkerName(name))
                throw Fail("marker name");
            WriteLine("{\"k\":\"mark\",\"tus\":" + Int(_now()) + ",\"name\":\"" + name + "\"}");
        }

        /// <summary>A viewer update record with the wall clock the viewer stamped it with (the reducer relates it to the capture's and drops it).</summary>
        public void Viewer(long wallMicros, ViewerUpdateRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);
            if (wallMicros < 0)
                throw Fail("record time");
            StringBuilder b = new StringBuilder("{\"k\":\"vrec\",\"tus\":").Append(Int(wallMicros));
            ViewerUpdateJson.Write(b, record, _lines + 1);
            WriteLine(b.Append('}').ToString());
        }

        public void Outcome(string reason, int steps, int records, long droppedMessages, int droppedEvents)
        {
            if (reason == null || !DriverLogSchema.Reasons.Contains(reason))
                throw Fail("outcome reason");
            WriteLine("{\"k\":\"outcome\",\"tus\":" + Int(_now()) + ",\"complete\":" + (reason == "complete" ? "true" : "false") + ",\"reason\":\"" + reason + "\",\"steps\":" + Int(Math.Max(0, steps)) + ",\"vrecords\":" + Int(Math.Max(0, records))
                + ",\"dropped\":" + Int(Math.Max(0, droppedMessages)) + ",\"badevents\":" + Int(Math.Max(0, droppedEvents)) + "}");
        }

        public void Dispose()
        {
            _output.Flush();
        }
    }

    /// <summary>What a driver log holds that the reducer and <c>run</c> use. A refusal is a fixed sentence.</summary>
    internal sealed class DriverLogData
    {
        public string Refusal { get; set; }

        public string Scenario { get; set; }

        public string Grid { get; set; }

        public string Viewer { get; set; }

        public bool Attended { get; set; }

        public List<DriverMark> Marks { get; } = new List<DriverMark>();

        public List<TimedViewerRecord> Records { get; } = new List<TimedViewerRecord>();

        public bool HasOutcome { get; set; }

        public string Reason { get; set; }

        public bool Complete { get; set; }

        public long DroppedMessages { get; set; }

        /// <summary>Lines inside the schema's shape but outside its closed values: counted, never read.</summary>
        public int Rejected { get; set; }

        /// <summary>Well-formed lines of a kind the reader does not know.</summary>
        public int UnknownKinds { get; set; }
    }

    /// <summary>Reads a driver log, bounded: a line longer than <see cref="MaxLineChars"/>, or more than <see cref="MaxRecords"/> records, refuses the log (the log is the owner's own, but it is read like input).</summary>
    internal static class DriverLogReader
    {
        public const int MaxLineChars = 4096;

        public const int MaxRecords = 1_000_000;

        public const int MaxLines = 2_000_000;

        public static DriverLogData Read(TextReader reader)
        {
            DriverLogData data = new DriverLogData();
            bool header = false;
            int lines = 0;
            string line;
            while ((line = ReadLine(reader, out bool tooLong)) != null)
            {
                if (tooLong)
                {
                    data.Refusal = "the driver log has a line longer than " + MaxLineChars.ToString(CultureInfo.InvariantCulture) + " characters.";
                    return data;
                }

                if (line.Length == 0)
                    continue;
                if (++lines > MaxLines)
                {
                    data.Refusal = "the driver log has more than " + MaxLines.ToString(CultureInfo.InvariantCulture) + " lines.";
                    return data;
                }

                try
                {
                    using JsonDocument doc = JsonDocument.Parse(line);
                    JsonElement root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("k", out JsonElement k) || k.ValueKind != JsonValueKind.String)
                    {
                        if (!header)
                        {
                            data.Refusal = "the driver log does not start with its header.";
                            return data;
                        }

                        data.Rejected++;
                        continue;
                    }

                    string kind = k.GetString();
                    if (!header)
                    {
                        if (kind != "dheader")
                        {
                            data.Refusal = "the driver log does not start with its header.";
                            return data;
                        }

                        if (!root.TryGetProperty("schema", out JsonElement schema) || !schema.TryGetInt32(out int number) || number != DriverLogSchema.Schema)
                        {
                            data.Refusal = "the driver log is of a schema this tool does not read (it reads schema " + DriverLogSchema.Schema.ToString(CultureInfo.InvariantCulture) + ").";
                            return data;
                        }

                        data.Scenario = Need(Str(root, "scenario"), SignatureWriter.IsLabel);
                        data.Grid = Need(Str(root, "grid"), SignatureWriter.IsLabel);
                        data.Viewer = Need(Str(root, "viewer"), SignatureWriter.IsViewerBuild);
                        data.Attended = Str(root, "mode") != "unattended";
                        header = true;
                        continue;
                    }

                    switch (kind)
                    {
                        case "mark":
                            data.Marks.Add(new DriverMark(Need(Str(root, "name"), SignatureWriter.IsMarkerName), Time(root)));
                            break;
                        case "vrec":
                            if (data.Records.Count >= MaxRecords)
                            {
                                data.Refusal = "the driver log has more than " + MaxRecords.ToString(CultureInfo.InvariantCulture) + " viewer records.";
                                return data;
                            }

                            data.Records.Add(new TimedViewerRecord(Time(root), ViewerUpdateJson.Read(root)));
                            break;
                        case "step":
                            Need(Str(root, "op"), op => ScenarioKit.Steps.Any(s => s.Op == op));
                            if (Str(root, "ev") == "end")
                                Need(Str(root, "code"), c => DriverLogSchema.StepCodes.Contains(c));
                            else if (Str(root, "ev") != "start")
                                throw new FormatException();
                            break;
                        case "state":
                            Need(Str(root, "name"), n => Regex.IsMatch(n, @"^STATE_[A-Z_]{1,32}\z", RegexOptions.CultureInvariant));
                            break;
                        case "outcome":
                            data.Reason = Need(Str(root, "reason"), r => DriverLogSchema.Reasons.Contains(r));
                            data.Complete = data.Reason == "complete";
                            data.HasOutcome = true;
                            data.DroppedMessages = root.TryGetProperty("dropped", out JsonElement d) && d.TryGetInt64(out long dropped) && dropped >= 0 ? dropped : 0;
                            break;
                        default:
                            data.UnknownKinds++;
                            break;
                    }
                }
                catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or KeyNotFoundException or ArgumentException or OverflowException)
                {
                    if (!header)
                    {
                        data.Refusal = "the driver log does not start with its header.";
                        return data;
                    }

                    data.Rejected++;
                }
            }

            if (!header)
                data.Refusal = "the driver log is empty.";
            return data;
        }

        private static string Need(string text, Func<string, bool> fits)
        {
            if (text == null || !fits(text))
                throw new FormatException();
            return text;
        }

        private static string Str(JsonElement e, string name)
        {
            return e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }

        private static long Time(JsonElement e)
        {
            if (!e.TryGetProperty("tus", out JsonElement v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out long t) || t < 0)
                throw new FormatException();
            return t;
        }

        /// <summary>One line, or null at the end; <paramref name="tooLong"/> when it is longer than the limit (the rest of the line is not read).</summary>
        private static string ReadLine(TextReader reader, out bool tooLong)
        {
            StringBuilder b = null;
            int c;
            tooLong = false;
            while ((c = reader.Read()) >= 0)
            {
                if (c == '\n')
                    return b == null ? string.Empty : b.ToString().TrimEnd('\r');
                b ??= new StringBuilder();
                if (b.Length >= MaxLineChars)
                {
                    tooLong = true;
                    return string.Empty;
                }

                b.Append((char)c);
            }

            return b?.ToString().TrimEnd('\r');
        }
    }
}
