using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.WireCompare.Compare;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// A synthetic signature, written as the JSON lines the reducer writes, one record at a time with the numbers the test wants. The comparer's tests use it (never a real capture or a real signature): a known
    /// answer needs a known input, and a signature built here says exactly what it holds. Times are in milliseconds from the first packet.
    /// </summary>
    internal sealed class Sig
    {
        private readonly List<(long t, string line)> _lines = new List<(long, string)>();
        private readonly string _grid;
        private readonly string _scenario;
        private readonly string _viewer;
        private readonly string _commit;
        private readonly bool _shareSafe;
        private readonly int _tres;
        private int _packets;

        public Sig(string grid = "halcyon", string scenario = "walk-wall", string viewer = "viewer-a", string commit = "abc1234", bool shareSafe = false, int tres = 0)
        {
            _grid = grid;
            _scenario = scenario;
            _viewer = viewer;
            _commit = commit;
            _shareSafe = shareSafe;
            _tres = tres;
        }

        public int Schema { get; set; } = 4;

        /// <summary>Write the records in the order they were added (a capture whose times step backwards), not in time order.</summary>
        public bool KeepOrder { get; set; }

        /// <summary>Values written into the header for the counters the report prints (the reader reads them as the reducer wrote them).</summary>
        public int Skipped { get; set; }

        /// <summary>The code a driver wrote when the run did not complete (header key incomplete), or null.</summary>
        public string Incomplete { get; set; }

        public static string Num(double v)
        {
            return v.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>A block holding one number field with its value written: <c>"Block":{"n":1,"f":{"Field":{"set":1,"d":1,"min":V,"max":V}}}</c>.</summary>
        public static string Field(string block, string field, double value)
        {
            return "\"" + block + "\":{\"n\":1,\"f\":{\"" + field + "\":{\"set\":1,\"d\":1,\"min\":" + Num(value) + ",\"max\":" + Num(value) + "}}}";
        }

        public static string Fields(params string[] blocks)
        {
            return string.Join(",", blocks);
        }

        public Sig Pkt(double tMs, string dir, string name, int? size = null, long seq = 0, bool rel = false, bool res = false, long[] acked = null, int circ = 1, string shape = "", string own = null, string numberField = null)
        {
            StringBuilder b = new StringBuilder();
            b.Append("{\"k\":\"pkt\",\"t\":").Append(((long)Math.Round(tMs * 1000)).ToString(CultureInfo.InvariantCulture));
            b.Append(",\"dir\":\"").Append(dir).Append("\",\"circ\":").Append(circ.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"seq\":").Append(seq.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"rel\":").Append(rel ? "true" : "false").Append(",\"res\":").Append(res ? "true" : "false").Append(",\"zc\":false,\"acks\":0");
            if (size.HasValue)
                b.Append(",\"size\":").Append(size.Value.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"name\":\"").Append(name).Append('"');
            b.Append(",\"acked\":[").Append(string.Join(",", (acked ?? Array.Empty<long>()).Select(a => a.ToString(CultureInfo.InvariantCulture)))).Append(']');
            b.Append(",\"shape\":{").Append(shape).Append('}');
            if (own != null)
                b.Append(",\"own\":").Append(own);
            b.Append('}');
            _lines.Add(((long)Math.Round(tMs * 1000), b.ToString()));
            _packets++;
            return this;
        }

        /// <summary>An own terse update: an <c>ImprovedTerseObjectUpdate</c> packet carrying the owner's decoded block.</summary>
        public Sig Own(double tMs, double x, double y, double z, double vx, double vy, double vz, double ax = 0, double ay = 0, double az = 0, double dil = 1.0, long seq = 0, int circ = 1, int size = 90)
        {
            string own = "{\"pos\":[" + Num(x) + "," + Num(y) + "," + Num(z) + "],\"vel\":[" + Num(vx) + "," + Num(vy) + "," + Num(vz) + "],\"acc\":[" + Num(ax) + "," + Num(ay) + "," + Num(az)
                + "],\"rot\":[0,0,0,1],\"av\":[0,0,0],\"dil\":" + Num(dil) + "}";
            return Pkt(tMs, "in", "ImprovedTerseObjectUpdate", _shareSafe ? (int?)null : size, seq, circ: circ, own: own);
        }

        public Sig Mark(double tMs, string name)
        {
            _lines.Add(((long)Math.Round(tMs * 1000), "{\"k\":\"mark\",\"t\":" + ((long)Math.Round(tMs * 1000)).ToString(CultureInfo.InvariantCulture) + ",\"name\":\"" + name + "\"}"));
            return this;
        }

        /// <summary>
        /// A viewer update record (brief 57's record, merged by the driver): with <paramref name="corr"/> a position and its prediction that far apart; an origin, a snap or a stale update carry no numbers, as the reducer writes them.
        /// </summary>
        public Sig Viewer(double tMs, int rseq = 0, long pid = 0, double? corr = null, bool stale = false, bool snap = false, bool org = false, bool full = false, double dil = 1.0)
        {
            long t = (long)Math.Round(tMs * 1000);
            StringBuilder b = new StringBuilder("{\"k\":\"vrec\",\"t\":").Append(t.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"rseq\":").Append(rseq.ToString(CultureInfo.InvariantCulture)).Append(",\"pid\":").Append(pid.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"kind\":\"").Append(full ? "full" : "terse").Append("\",\"stale\":").Append(stale ? "true" : "false");
            if (org)
                b.Append(",\"org\":true");
            if (snap)
                b.Append(",\"snap\":true");
            b.Append(",\"dil\":").Append(Num(dil));
            if (!stale)
                b.Append(",\"vel\":[3,0,0],\"acc\":[0,0,0],\"rot\":[0,0,0,1]");
            if (corr.HasValue && !stale && !snap && !org)
                b.Append(",\"pos\":[1,0,0],\"pred\":[").Append(Num(1 - corr.Value)).Append(",0,0],\"corr\":").Append(Num(corr.Value));
            b.Append('}');
            _lines.Add((t, b.ToString()));
            return this;
        }

        public Sig Origin(double tMs, int circ = 1)
        {
            _lines.Add(((long)Math.Round(tMs * 1000), "{\"k\":\"ownorigin\",\"t\":" + ((long)Math.Round(tMs * 1000)).ToString(CultureInfo.InvariantCulture) + ",\"circ\":" + circ.ToString(CultureInfo.InvariantCulture) + "}"));
            return this;
        }

        public Sig Raw(string line)
        {
            _lines.Add((long.MaxValue, line));
            return this;
        }

        public string Header(int? packets = null)
        {
            return "{\"k\":\"header\",\"schema\":" + Schema.ToString(CultureInfo.InvariantCulture) + ",\"scenario\":\"" + _scenario + "\",\"grid\":\"" + _grid + "\",\"run\":1,\"tool\":\"halcyon-wire\",\"viewer\":\"" + _viewer
                + "\",\"halcyon\":\"" + (_grid == "halcyon" ? _commit : "none") + "\",\"date\":\"2026-11-22\",\"share_safe\":" + (_shareSafe ? "true" : "false") + ",\"tres\":" + _tres.ToString(CultureInfo.InvariantCulture)
                + ",\"positions\":\"relative-per-circuit\",\"packets\":" + (packets ?? _packets).ToString(CultureInfo.InvariantCulture) + ",\"skipped\":" + Skipped.ToString(CultureInfo.InvariantCulture)
                + ",\"fragments\":0,\"decodefail\":0,\"othercircuits\":0,\"othertraffic\":0,\"overlimit\":0" + (Incomplete == null ? string.Empty : ",\"incomplete\":\"" + Incomplete + "\"") + "}";
        }

        public string Text(int? headerPackets = null)
        {
            // In time order, as the reducer writes them; a raw line (a damaged one) goes last, in the order it was added.
            IEnumerable<string> ordered = KeepOrder ? _lines.Select(l => l.line) : _lines.Select((l, i) => (l.t, i, l.line)).OrderBy(x => x.t).ThenBy(x => x.i).Select(x => x.line);
            return Header(headerPackets) + "\n" + string.Join("\n", ordered) + "\n";
        }

        public IReadOnlyList<string> Lines => _lines.Select(l => l.line).ToList();
    }

    internal static class Cmp
    {
        public static CompareResult Run(Sig a, Sig b, string scenario = null)
        {
            return Run(a.Text(), b.Text(), scenario);
        }

        public static CompareResult Run(string a, string b, string scenario = null)
        {
            return Comparer.Compare(new StringReader(a), new StringReader(b), new ComparisonOptions { Scenario = scenario });
        }

        /// <summary>The findings of a section in a phase.</summary>
        public static List<Finding> Of(CompareResult r, string section, string phase = "(run)")
        {
            return r.Findings.Where(f => f.Section == section && f.Phase == phase).ToList();
        }

        /// <summary>A streaming message: <paramref name="count"/> packets of <paramref name="name"/> from <paramref name="startMs"/>, <paramref name="gapMs"/> apart.</summary>
        public static Sig Stream(this Sig s, string dir, string name, int count, double startMs, double gapMs, int size = 80, string shape = "")
        {
            for (int i = 0; i < count; i++)
                s.Pkt(startMs + i * gapMs, dir, name, size, i, shape: shape);
            return s;
        }
    }
}
