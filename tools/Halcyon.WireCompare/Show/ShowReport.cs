using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare.Show
{
    /// <summary>
    /// A terminal summary of one run: the header, the phases between markers, the messages by name and direction, reliability, and the own avatar's update cadence. It reads only a
    /// signature, so it can show only what a signature holds.
    /// </summary>
    internal static class ShowReport
    {
        public static string Render(SignatureFile file)
        {
            ArgumentNullException.ThrowIfNull(file);
            SignatureHeader h = file.Header;
            StringBuilder b = new StringBuilder();
            List<PacketRecord> packets = file.Records.OfType<PacketRecord>().ToList();
            long last = file.Records.Count == 0 ? 0 : file.Records.Max(r => r.T);

            b.Append(h.Scenario).Append(" on ").Append(h.Grid).Append(", run ").Append(h.Run.ToString(CultureInfo.InvariantCulture)).AppendLine();
            b.Append("  viewer ").Append(h.Viewer).Append(", Halcyon commit ").Append(h.HalcyonCommit).Append(", captured ").Append(h.Date).AppendLine();
            b.Append("  ").Append(h.Tool).Append(", schema ").Append(h.Schema.ToString(CultureInfo.InvariantCulture)).Append(h.ShareSafe ? ", share-safe (compare only what both signatures hold)" : ", not share-safe (keep it on your machine)")
                .Append(h.TimeResolutionMs > 0 ? ", times in multiples of " + h.TimeResolutionMs.ToString(CultureInfo.InvariantCulture) + " ms" : string.Empty).AppendLine();
            b.Append("  ").Append(h.Packets.ToString(CultureInfo.InvariantCulture)).Append(" packets over ").Append(Seconds(last)).Append(" s; skipped ")
                .Append(h.Skipped.ToString(CultureInfo.InvariantCulture)).Append(", fragments ").Append(h.Fragments.ToString(CultureInfo.InvariantCulture))
                .Append(", decode failures ").Append(h.DecodeFailures.ToString(CultureInfo.InvariantCulture)).Append(", other circuits ").Append(h.OtherCircuits.ToString(CultureInfo.InvariantCulture))
                .Append(", other traffic ").Append(h.OtherTraffic.ToString(CultureInfo.InvariantCulture)).Append(", over the limit ").Append(h.OverLimit.ToString(CultureInfo.InvariantCulture)).AppendLine();

            Phases(b, file, last);
            Messages(b, packets);
            Reliability(b, packets);
            Motion(b, file);
            return b.ToString();
        }

        private static string Seconds(long micros)
        {
            return (micros / 1_000_000.0).ToString("0.000", CultureInfo.InvariantCulture);
        }

        private static string Ms(double micros)
        {
            return (micros / 1000.0).ToString("0.0", CultureInfo.InvariantCulture);
        }

        private static void Phases(StringBuilder b, SignatureFile file, long last)
        {
            b.AppendLine();
            b.AppendLine("Phases (the spans between markers; the span before the first marker is start)");
            List<(string name, long from)> phases = new List<(string, long)> { ("start", 0) };
            foreach (MarkerRecord m in file.Records.OfType<MarkerRecord>())
                phases.Add((m.Name, m.T));

            for (int i = 0; i < phases.Count; i++)
            {
                long from = phases[i].from;
                long to = i + 1 < phases.Count ? phases[i + 1].from : last;
                int count = file.Records.OfType<PacketRecord>().Count(p => p.T >= from && (i + 1 == phases.Count ? p.T <= to : p.T < to));
                b.Append("  phase ").Append(phases[i].name).Append(": ").Append(Ms(from)).Append(" to ").Append(Ms(to)).Append(" ms, ").Append(count.ToString(CultureInfo.InvariantCulture)).AppendLine(" packets");
            }
        }

        private static void Messages(StringBuilder b, List<PacketRecord> packets)
        {
            b.AppendLine();
            b.AppendLine("Messages            in: count  bytes   out: count  bytes");
            var rows = packets.GroupBy(p => p.Name).Select(g => new
            {
                Name = g.Key,
                InCount = g.Count(p => p.Dir == "in"),
                InBytes = g.Where(p => p.Dir == "in").Sum(p => (long)(p.Size ?? 0)),
                OutCount = g.Count(p => p.Dir == "out"),
                OutBytes = g.Where(p => p.Dir == "out").Sum(p => (long)(p.Size ?? 0)),
            }).OrderByDescending(r => r.InCount + r.OutCount).ThenBy(r => r.Name, StringComparer.Ordinal);
            foreach (var r in rows)
            {
                b.Append("  ").Append(r.Name.PadRight(36)).Append(r.InCount.ToString(CultureInfo.InvariantCulture).PadLeft(7)).Append(r.InBytes.ToString(CultureInfo.InvariantCulture).PadLeft(9))
                    .Append(r.OutCount.ToString(CultureInfo.InvariantCulture).PadLeft(10)).Append(r.OutBytes.ToString(CultureInfo.InvariantCulture).PadLeft(9)).AppendLine();
            }
        }

        private static void Reliability(StringBuilder b, List<PacketRecord> packets)
        {
            b.AppendLine();
            b.AppendLine("Reliability");
            foreach (string dir in new[] { "in", "out" })
            {
                List<PacketRecord> side = packets.Where(p => p.Dir == dir).ToList();
                int reliable = side.Count(p => p.Reliable);
                int resent = side.Count(p => p.Resent);
                int duplicates = side.GroupBy(p => (p.Circuit, p.Sequence)).Sum(g => g.Count() - 1);
                double share = side.Count == 0 ? 0 : 100.0 * reliable / side.Count;
                b.Append("  ").Append(dir).Append(": ").Append(side.Count.ToString(CultureInfo.InvariantCulture)).Append(" packets, reliable ")
                    .Append(reliable.ToString(CultureInfo.InvariantCulture)).Append(" (").Append(share.ToString("0.0", CultureInfo.InvariantCulture)).Append(" %), resent ")
                    .Append(resent.ToString(CultureInfo.InvariantCulture)).Append(", repeated sequence numbers ").Append(duplicates.ToString(CultureInfo.InvariantCulture)).AppendLine();
            }
        }

        private static void Motion(StringBuilder b, SignatureFile file)
        {
            b.AppendLine();
            b.AppendLine("Own avatar");
            b.Append("  (positions are relative to the first own position of a stay on one circuit, and comparable only within one circuit index and one origin)").AppendLine();

            // The own samples in time order, cut at every origin record: a distance is measured inside one origin and never across two.
            List<List<PacketRecord>> segments = new List<List<PacketRecord>>();
            List<int> circuits = new List<int>();
            List<PacketRecord> current = null;
            foreach (SignatureRecord r in file.Records)
            {
                if (r is OwnOriginRecord origin)
                {
                    current = new List<PacketRecord>();
                    segments.Add(current);
                    circuits.Add(origin.Circuit);
                }
                else if (r is PacketRecord p && p.Own != null)
                {
                    if (current == null)
                    {
                        current = new List<PacketRecord>();
                        segments.Add(current);
                        circuits.Add(p.Circuit);
                    }

                    current.Add(p);
                }
            }

            List<PacketRecord> own = segments.SelectMany(s => s).OrderBy(p => p.T).ToList();
            b.Append("  own terse updates: ").Append(own.Count.ToString(CultureInfo.InvariantCulture)).Append(" in ").Append(segments.Count.ToString(CultureInfo.InvariantCulture)).AppendLine(" origin(s)");
            if (own.Count < 2)
                return;

            List<double> gaps = new List<double>();
            for (int i = 1; i < own.Count; i++)
                gaps.Add(own[i].T - own[i - 1].T);
            gaps.Sort();
            b.Append("  interval ms: mean ").Append(Ms(gaps.Average())).Append(", p50 ").Append(Ms(Percentile(gaps, 50))).Append(", p95 ").Append(Ms(Percentile(gaps, 95)))
                .Append(", longest ").Append(Ms(gaps[^1])).AppendLine();
            double fastest = own.Max(p => Math.Sqrt((double)p.Own.Velocity[0] * p.Own.Velocity[0] + (double)p.Own.Velocity[1] * p.Own.Velocity[1]));
            b.Append("  fastest reported horizontal speed: ").Append(fastest.ToString("0.00", CultureInfo.InvariantCulture)).AppendLine(" m/s");
            for (int i = 0; i < segments.Count; i++)
            {
                if (segments[i].Count == 0)
                    continue;
                double furthest = segments[i].Max(p => Math.Sqrt((double)p.Own.Position[0] * p.Own.Position[0] + (double)p.Own.Position[1] * p.Own.Position[1]));
                b.Append("  origin ").Append((i + 1).ToString(CultureInfo.InvariantCulture)).Append(" (circuit ").Append(circuits[i].ToString(CultureInfo.InvariantCulture)).Append("): ")
                    .Append(segments[i].Count.ToString(CultureInfo.InvariantCulture)).Append(" updates, furthest horizontal distance from its first own position ")
                    .Append(furthest.ToString("0.0", CultureInfo.InvariantCulture)).AppendLine(" m");
            }
        }

        /// <summary>The nearest-rank percentile of a sorted list.</summary>
        private static double Percentile(List<double> sorted, double percent)
        {
            int rank = (int)Math.Ceiling(percent / 100.0 * sorted.Count);
            return sorted[Math.Clamp(rank - 1, 0, sorted.Count - 1)];
        }
    }
}
