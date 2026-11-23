using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare.Compare
{
    /// <summary>Which messages each side sent in the phase, how many, how fast and how big; the names on one side only come first.</summary>
    internal sealed class MessagesSection : ReportSection
    {
        private static readonly HashSet<string> Background = new HashSet<string>(StringComparer.Ordinal) { "PacketAck", "StartPingCheck", "CompletePingCheck" };

        public override string Name => "Messages";

        private sealed class Stat
        {
            public int Count;
            public long SizeSum;
            public int SizeCount;

            public double MeanSize => SizeCount == 0 ? 0 : (double)SizeSum / SizeCount;
        }

        private static Dictionary<(string name, bool outbound), Stat> Stats(PhaseView view)
        {
            Dictionary<(string, bool), Stat> stats = new Dictionary<(string, bool), Stat>();
            foreach (Pk p in view.Packets)
            {
                (string, bool) key = (view.Run.Name(p.Name), p.Outbound);
                if (!stats.TryGetValue(key, out Stat s))
                    stats[key] = s = new Stat();
                s.Count++;
                if (p.Size >= 0)
                {
                    s.SizeSum += p.Size;
                    s.SizeCount++;
                }
            }

            return stats;
        }

        public override SectionResult Compare(PhaseView a, PhaseView b, CompareContext context)
        {
            SectionResult result = new SectionResult();
            Dictionary<(string name, bool outbound), Stat> sa = Stats(a);
            Dictionary<(string name, bool outbound), Stat> sb = Stats(b);
            bool shortPhase = Math.Min(a.Seconds, b.Seconds) < Thresholds.ShortPhaseSeconds;

            List<Finding> oneSided = new List<Finding>();
            List<Finding> others = new List<Finding>();
            foreach ((string name, bool outbound) key in sa.Keys.Union(sb.Keys).OrderBy(k => k.name, StringComparer.Ordinal).ThenBy(k => k.outbound))
            {
                string subject = key.name + " (" + Dir(key.outbound) + ")";
                sa.TryGetValue(key, out Stat x);
                sb.TryGetValue(key, out Stat y);
                int ca = x?.Count ?? 0;
                int cb = y?.Count ?? 0;
                if (ca == 0 || cb == 0)
                {
                    int count = Math.Max(ca, cb);
                    Verdict v = Background.Contains(key.name) && count <= Thresholds.BackgroundOneSidedMax ? Verdict.Tolerable : Verdict.Different;
                    oneSided.Add(Make(subject, v, Int(ca), Int(cb), "only on " + (ca > 0 ? "A" : "B")));
                    continue;
                }

                Verdict counts;
                string note;
                string ta;
                string tb;
                if (Math.Max(ca, cb) <= Thresholds.EventMaxCount)
                {
                    counts = Thresholds.EventCount.Classify(ca, cb);
                    note = "count";
                    ta = Int(ca);
                    tb = Int(cb);
                }
                else if (shortPhase)
                {
                    counts = Thresholds.ShortPhaseCount.Classify(ca, cb);
                    note = "count (short phase)";
                    ta = Int(ca);
                    tb = Int(cb);
                }
                else
                {
                    double ra = ca / a.Seconds;
                    double rb = cb / b.Seconds;
                    counts = Thresholds.Rate.Classify(ra, rb);
                    note = "rate per second (" + Int(ca) + " and " + Int(cb) + " messages)";
                    ta = Number(ra, "0.0") + "/s";
                    tb = Number(rb, "0.0") + "/s";
                }

                if (counts == Verdict.Same)
                    result.Same++;
                else
                    others.Add(Make(subject, counts, ta, tb, note));
                others.AddRange(SizeFinding(result, subject, key.name, x, y, context));
            }

            AddCapped(result, oneSided, "messages on one side only");
            AddCapped(result, others, "message differences");
            return result;
        }

        /// <summary>The mean size of a message, when both signatures hold it. A share-safe signature drops the size of the messages that fingerprint a region: what is not held is not comparable, never a difference.</summary>
        private IEnumerable<Finding> SizeFinding(SectionResult result, string subject, string name, Stat x, Stat y, CompareContext context)
        {
            string label = subject + " mean size";
            if (x.SizeCount > 0 && y.SizeCount > 0)
            {
                Verdict v = Thresholds.MeanSize.Classify(x.MeanSize, y.MeanSize);
                if (v == Verdict.Same)
                    result.Same++;
                else
                    yield return Make(label, v, Ms2(x.MeanSize), Ms2(y.MeanSize), "bytes");
                yield break;
            }

            bool stripped = ShareSafe.Strips(name) && (context.A.Header.ShareSafe || context.B.Header.ShareSafe);
            if (x.SizeCount == 0 && y.SizeCount == 0)
            {
                if (stripped)
                    yield return Make(label, Verdict.NotComparable, string.Empty, string.Empty, "the size is not held by either signature (share-safe)");
                yield break;
            }

            string side = x.SizeCount == 0 ? "A" : "B";
            yield return Make(label, Verdict.NotComparable, x.SizeCount == 0 ? "not held" : Ms2(x.MeanSize), y.SizeCount == 0 ? "not held" : Ms2(y.MeanSize),
                "the size is not held by " + side + (stripped ? " (share-safe)" : string.Empty));
        }

        private static string Ms2(double bytes)
        {
            return bytes.ToString("0.0", CultureInfo.InvariantCulture) + " bytes";
        }
    }

    /// <summary>The order in which the messages first occur, in the phases of a login or a teleport, with the time from the start of the phase.</summary>
    internal sealed class SequenceSection : ReportSection
    {
        public override string Name => "Sequence";

        private static List<(string name, double ms)> FirstOccurrences(PhaseView view, out int leftOut)
        {
            List<(string, double)> list = new List<(string, double)>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            leftOut = 0;
            foreach (Pk p in view.Packets)
            {
                string name = view.Run.Name(p.Name);
                if (name == "?" || name == Vocabulary.Unrecognised || !seen.Add(name))
                    continue;
                if (list.Count < Thresholds.MaxSequenceNames)
                    list.Add((name, view.SinceStartMs(p.T)));
                else
                    leftOut++;
            }

            return list;
        }

        /// <summary>The messages whose first occurrence in the phase arrives (is inbound): the time at which the viewer sees one holds the network's delay, and the time of one it sends does not.</summary>
        private static HashSet<string> FirstArrives(PhaseView view)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> arrives = new HashSet<string>(StringComparer.Ordinal);
            foreach (Pk p in view.Packets)
            {
                string name = view.Run.Name(p.Name);
                if (name == "?" || name == Vocabulary.Unrecognised || !seen.Add(name))
                    continue;
                if (!p.Outbound)
                    arrives.Add(name);
            }

            return arrives;
        }

        public override SectionResult Compare(PhaseView a, PhaseView b, CompareContext context)
        {
            SectionResult result = new SectionResult();
            if (!context.IsSequencePhase(a.Phase.Name))
                return result;

            List<(string name, double ms)> fa = FirstOccurrences(a, out int leftOutA);
            List<(string name, double ms)> fb = FirstOccurrences(b, out int leftOutB);
            if (leftOutA + leftOutB > 0)
            {
                result.Lines.Add("The list of first occurrences holds the first " + Int(Thresholds.MaxSequenceNames) + " messages of a phase: " + Int(leftOutA) + " more on A and " + Int(leftOutB) + " more on B were left out of the list.");
            }

            Dictionary<string, double> ta = fa.ToDictionary(x => x.name, x => x.ms, StringComparer.Ordinal);
            Dictionary<string, double> tb = fb.ToDictionary(x => x.name, x => x.ms, StringComparer.Ordinal);
            List<string> common = fa.Select(x => x.name).Where(tb.ContainsKey).ToList();
            Dictionary<string, int> positionB = fb.Where(x => ta.ContainsKey(x.name)).Select((x, i) => (x.name, i)).ToDictionary(x => x.name, x => x.i, StringComparer.Ordinal);

            List<Finding> order = new List<Finding>();
            for (int i = 0; i < common.Count; i++)
            {
                for (int j = i + 1; j < common.Count; j++)
                {
                    string first = common[i];
                    string second = common[j];
                    if (positionB[first] < positionB[second])
                    {
                        result.Same++;
                        continue;
                    }

                    double gapA = Math.Abs(ta[first] - ta[second]);
                    double gapB = Math.Abs(tb[first] - tb[second]);
                    bool burst = gapA <= Thresholds.OrderWindowMs && gapB <= Thresholds.OrderWindowMs;
                    order.Add(Make("order of " + first + " and " + second, burst ? Verdict.Tolerable : Verdict.Different, first + " then " + second, second + " then " + first,
                        burst ? "within " + WholeMs(Thresholds.OrderWindowMs) + " of each other on both sides: one burst" : "apart by " + WholeMs(gapA) + " on A and " + WholeMs(gapB) + " on B"));
                }
            }

            AddCapped(result, order, "order differences");

            List<Finding> times = new List<Finding>();
            HashSet<string> arrivesA = FirstArrives(a);
            HashSet<string> arrivesB = FirstArrives(b);
            foreach (string name in common)
            {
                double network = arrivesA.Contains(name) && arrivesB.Contains(name) ? context.NetworkAllowanceMs : 0;
                Verdict v = Thresholds.FirstSeen.Classify(ta[name], tb[name], context.SlackMs + network);
                if (v == Verdict.Same)
                    result.Same++;
                else
                    times.Add(Make(name + " first occurrence", v, WholeMs(ta[name]), WholeMs(tb[name]), "from the start of the phase"));
            }

            AddCapped(result, times, "first occurrences");
            Diff(result, fa, fb);
            return result;
        }

        /// <summary>The two orders as a unified diff (the longest common run of names kept in the middle), with the time of each first occurrence.</summary>
        private static void Diff(SectionResult result, List<(string name, double ms)> fa, List<(string name, double ms)> fb)
        {
            if (fa.SequenceEqual(fb, new NameComparer()))
                return;
            int n = fa.Count;
            int m = fb.Count;
            int[,] lcs = new int[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--)
            {
                for (int j = m - 1; j >= 0; j--)
                    lcs[i, j] = fa[i].name == fb[j].name ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }

            List<string> lines = new List<string>();
            int x = 0;
            int y = 0;
            while (x < n || y < m)
            {
                if (x < n && y < m && fa[x].name == fb[y].name)
                {
                    lines.Add("  " + fa[x].name + " (" + WholeMs(fa[x].ms) + " on A, " + WholeMs(fb[y].ms) + " on B)");
                    x++;
                    y++;
                }
                else if (x < n && (y >= m || lcs[x + 1, y] >= lcs[x, y + 1]))
                {
                    lines.Add("- " + fa[x].name + " (" + WholeMs(fa[x].ms) + " on A)");
                    x++;
                }
                else
                {
                    lines.Add("+ " + fb[y].name + " (" + WholeMs(fb[y].ms) + " on B)");
                    y++;
                }
            }

            result.Lines.Add("Order of first occurrence, A against B (a line with - is a message only on A, with + only on B):");
            foreach (string line in lines.Take(Thresholds.ListCap * 4))
                result.Block.Add(line);
            if (lines.Count > Thresholds.ListCap * 4)
                result.Block.Add("(" + Int(lines.Count - Thresholds.ListCap * 4) + " more lines)");
        }

        private sealed class NameComparer : IEqualityComparer<(string name, double ms)>
        {
            public bool Equals((string name, double ms) x, (string name, double ms) y)
            {
                return x.name == y.name;
            }

            public int GetHashCode((string name, double ms) obj)
            {
                return obj.name.GetHashCode(StringComparison.Ordinal);
            }
        }
    }

    /// <summary>Acknowledgement times keyed by circuit and direction, and the time from a request to its response.</summary>
    internal sealed class TimingSection : ReportSection
    {
        public override string Name => "Timing";

        public override SectionResult Compare(PhaseView a, PhaseView b, CompareContext context)
        {
            SectionResult result = new SectionResult();
            foreach (bool outbound in new[] { true, false })
            {
                string dir = Dir(outbound);
                List<double> ta = a.Acks.Where(e => e.Outbound == outbound).Select(e => e.Milliseconds).OrderBy(v => v).ToList();
                List<double> tb = b.Acks.Where(e => e.Outbound == outbound).Select(e => e.Milliseconds).OrderBy(v => v).ToList();
                if (ta.Count > 0 && tb.Count > 0)
                {
                    Record(result, "acknowledgement time (" + dir + ") median", Thresholds.AckMedian.Classify(Analysis.Percentile(ta, 50), Analysis.Percentile(tb, 50), context.SlackMs),
                        Ms(Analysis.Percentile(ta, 50)), Ms(Analysis.Percentile(tb, 50)), Int(ta.Count) + " and " + Int(tb.Count) + " acknowledgements");
                    Record(result, "acknowledgement time (" + dir + ") 95th percentile", Thresholds.AckTail.Classify(Analysis.Percentile(ta, 95), Analysis.Percentile(tb, 95), context.SlackMs),
                        Ms(Analysis.Percentile(ta, 95)), Ms(Analysis.Percentile(tb, 95)), string.Empty);
                }
                else if (ta.Count > 0 || tb.Count > 0)
                {
                    result.Add(Make("acknowledgement time (" + dir + ") median", Verdict.NotComparable, ta.Count > 0 ? Ms(Analysis.Percentile(ta, 50)) : "none", tb.Count > 0 ? Ms(Analysis.Percentile(tb, 50)) : "none",
                        "no acknowledgement of a reliable packet on " + (ta.Count == 0 ? "A" : "B")));
                }

                int ua = a.Unacknowledged.Count(e => e.Outbound == outbound);
                int ub = b.Unacknowledged.Count(e => e.Outbound == outbound);
                if (ta.Count + ua + tb.Count + ub > 0)
                    Record(result, "reliable packets never acknowledged (" + dir + ")", Thresholds.Resends.Classify(ua, ub), Int(ua), Int(ub), "reliable packets with no acknowledgement in the capture");
            }

            for (int pair = 0; pair < ResponsePairs.All.Count; pair++)
            {
                List<RequestEvent> ra = a.Requests.Where(r => r.Pair == pair).ToList();
                List<RequestEvent> rb = b.Requests.Where(r => r.Pair == pair).ToList();
                if (ra.Count == 0 || rb.Count == 0)
                    continue;
                string label = ResponsePairs.All[pair].Label;
                // A response to the viewer's request holds the network once, so each side's own round trip is taken off (never below zero) and the two server times are compared; a request the region makes and the viewer
                // answers never left the viewer, and with no round trip on a side, or one beyond the cap, the times are compared as measured.
                bool takeOff = ResponsePairs.All[pair].RequestOut && context.CanTakeOffRoundTrips;
                double offA = takeOff ? context.RoundTripA.Value : 0;
                double offB = takeOff ? context.RoundTripB.Value : 0;
                List<double> rawA = ra.Where(r => r.Answered).Select(r => r.Milliseconds).OrderBy(v => v).ToList();
                List<double> rawB = rb.Where(r => r.Answered).Select(r => r.Milliseconds).OrderBy(v => v).ToList();
                List<double> ma = rawA.Select(v => Math.Max(0, v - offA)).ToList();
                List<double> mb = rawB.Select(v => Math.Max(0, v - offB)).ToList();
                if (ma.Count == 0 && mb.Count == 0)
                    continue;
                if (ma.Count == 0 || mb.Count == 0)
                {
                    result.Add(Make(label + " answered", Verdict.Different, Int(ma.Count), Int(mb.Count), Int(ra.Count) + " and " + Int(rb.Count) + " requests; answered on one side only"));
                    continue;
                }

                string answered = Int(ma.Count) + " and " + Int(mb.Count) + " answered of " + Int(ra.Count) + " and " + Int(rb.Count) + " requests";
                string basis = takeOff
                    ? "; server time: the response time (" + Ms(Analysis.Percentile(rawA, 50)) + " and " + Ms(Analysis.Percentile(rawB, 50)) + ") less the round trip (" + Ms(offA) + " and " + Ms(offB) + ")"
                    : string.Empty;
                Record(result, label + " median", Thresholds.Response.Classify(Analysis.Percentile(ma, 50), Analysis.Percentile(mb, 50), context.SlackMs),
                    Ms(Analysis.Percentile(ma, 50)), Ms(Analysis.Percentile(mb, 50)), answered + basis);
            }

            return result;
        }
    }

    /// <summary>The own avatar: the cadence of its updates, the viewer's corrections, stalls, speed, the path covered and the animations the region started.</summary>
    internal sealed class OwnAvatarSection : ReportSection
    {
        public override string Name => "Own avatar";

        public override SectionResult Compare(PhaseView a, PhaseView b, CompareContext context)
        {
            SectionResult result = new SectionResult();
            List<OwnSample> sa = a.OwnSamples;
            List<OwnSample> sb = b.OwnSamples;
            Animations(a, b, result);
            if (sa.Count == 0 && sb.Count == 0)
                return result;
            if (sa.Count == 0 || sb.Count == 0)
            {
                result.Add(Make("own avatar updates", Verdict.Different, Int(sa.Count), Int(sb.Count), "none on " + (sa.Count == 0 ? "A" : "B")));
                return result;
            }

            result.Lines.Add("Own avatar updates: " + Int(sa.Count) + " on A in " + Int(sa.Select(s => s.Segment).Distinct().Count()) + " origin(s), " + Int(sb.Count) + " on B in " + Int(sb.Select(s => s.Segment).Distinct().Count())
                + " origin(s). Positions are compared inside one origin only.");

            Cadence(a, b, sa, sb, context, result);
            Record(result, "stalls", Thresholds.StallCount.Classify(Analysis.Stalls(sa), Analysis.Stalls(sb)), Int(Analysis.Stalls(sa)), Int(Analysis.Stalls(sb)), "gaps over " + WholeMs(Thresholds.StallGapMs) + " while the avatar was moving");
            Corrections(a, b, sa, sb, result);
            Movement(sa, sb, result);
            return result;
        }

        private void Cadence(PhaseView a, PhaseView b, List<OwnSample> sa, List<OwnSample> sb, CompareContext context, SectionResult result)
        {
            List<double> ga = Analysis.Intervals(sa).OrderBy(v => v).ToList();
            List<double> gb = Analysis.Intervals(sb).OrderBy(v => v).ToList();
            if (context.SlackMs > Thresholds.CoarseTimeMs)
            {
                result.Add(Make("update interval", Verdict.NotComparable, string.Empty, string.Empty, "the time resolution of " + WholeMs(context.SlackMs) + " is too coarse for the cadence of the updates"));
                return;
            }

            if (ga.Count == 0 || gb.Count == 0)
            {
                result.Add(Make("update interval", Verdict.NotComparable, string.Empty, string.Empty, "fewer than two own updates on one side"));
                return;
            }

            double meanA = ga.Average() / 1000.0;
            double meanB = gb.Average() / 1000.0;
            Record(result, "update interval mean", Thresholds.IntervalMean.Classify(meanA, meanB, context.SlackMs), Ms(meanA), Ms(meanB), string.Empty);
            double pa = Analysis.Percentile(ga, 50) / 1000.0;
            double pb = Analysis.Percentile(gb, 50) / 1000.0;
            Record(result, "update interval median", Thresholds.IntervalMean.Classify(pa, pb, context.SlackMs), Ms(pa), Ms(pb), string.Empty);
            double ta = Analysis.Percentile(ga, 95) / 1000.0;
            double tb = Analysis.Percentile(gb, 95) / 1000.0;
            Record(result, "update interval 95th percentile", Thresholds.IntervalTail.Classify(ta, tb, context.SlackMs), Ms(ta), Ms(tb), string.Empty);
            double la = ga[^1] / 1000.0;
            double lb = gb[^1] / 1000.0;
            Record(result, "update interval longest", Thresholds.IntervalTail.Classify(la, lb, context.SlackMs), Ms(la), Ms(lb), string.Empty);
        }

        private void Corrections(PhaseView a, PhaseView b, List<OwnSample> sa, List<OwnSample> sb, SectionResult result)
        {
            ExtrapolationResult ea = Analysis.Extrapolation(sa);
            ExtrapolationResult eb = Analysis.Extrapolation(sb);
            if (ea.Pairs == 0 || eb.Pairs == 0)
                return;
            string Share(int n, int of)
            {
                return Int(n) + " of " + Int(of) + " (" + Percent((double)n / of) + ")";
            }

            double a1 = (double)ea.AboveSmall / ea.Pairs;
            double b1 = (double)eb.AboveSmall / eb.Pairs;
            Record(result, "corrections above " + Number(Thresholds.CorrectionSmall, "0.0") + " m", Thresholds.CorrectionShareSmall.Classify(a1, b1), Share(ea.AboveSmall, ea.Pairs), Share(eb.AboveSmall, eb.Pairs),
                "the distance between where the viewer's extrapolation of an update puts the avatar and where the next update lands");
            double a5 = (double)ea.AboveSnap / ea.Pairs;
            double b5 = (double)eb.AboveSnap / eb.Pairs;
            Record(result, "corrections above " + Number(Thresholds.CorrectionSnap, "0.0") + " m", Thresholds.CorrectionShareSnap.Classify(a5, b5), Share(ea.AboveSnap, ea.Pairs), Share(eb.AboveSnap, eb.Pairs),
                "the viewer's own snap threshold");
            if ((ea.Largest.Count > 0 && ea.Largest[0].Metres > Thresholds.CorrectionSmall) || (eb.Largest.Count > 0 && eb.Largest[0].Metres > Thresholds.CorrectionSmall))
            {
                result.Lines.Add("Largest corrections, with the time from the start of the phase and the relative sequence number:");
                result.Lines.Add("- A: " + Largest(a, ea));
                result.Lines.Add("- B: " + Largest(b, eb));
            }
        }

        private static string Largest(PhaseView view, ExtrapolationResult e)
        {
            List<string> items = e.Largest.Where(c => c.Metres > Thresholds.CorrectionSmall)
                .Select(c => Number(c.Metres) + " m at " + WholeMs(view.SinceStartMs(c.T)) + " (seq " + Int(c.Sequence) + ")").ToList();
            return items.Count == 0 ? "none above " + Number(Thresholds.CorrectionSmall, "0.0") + " m" : string.Join(", ", items);
        }

        private void Movement(List<OwnSample> sa, List<OwnSample> sb, SectionResult result)
        {
            double speedA = sa.Average(s => Math.Sqrt(s.Velocity[0] * s.Velocity[0] + s.Velocity[1] * s.Velocity[1]));
            double speedB = sb.Average(s => Math.Sqrt(s.Velocity[0] * s.Velocity[0] + s.Velocity[1] * s.Velocity[1]));
            Record(result, "mean reported speed", Thresholds.Speed.Classify(speedA, speedB), Number(speedA) + " m/s", Number(speedB) + " m/s", "horizontal");
            double pathA = Analysis.PathLength(sa);
            double pathB = Analysis.PathLength(sb);
            Record(result, "path length", Thresholds.Distance.Classify(pathA, pathB), Number(pathA) + " m", Number(pathB) + " m", "horizontal, summed inside each origin");

            VelocityResult va = Analysis.VelocityConsistency(sa);
            VelocityResult vb = Analysis.VelocityConsistency(sb);
            if (va.Moving > 0 && vb.Moving > 0)
            {
                double ga = (double)va.Glides / va.Moving;
                double gb = (double)vb.Glides / vb.Moving;
                Record(result, "glides", Thresholds.GlideShare.Classify(ga, gb), Int(va.Glides) + " of " + Int(va.Moving) + " (" + Percent(ga) + ")", Int(vb.Glides) + " of " + Int(vb.Moving) + " (" + Percent(gb) + ")",
                    "implied speed under " + Number(Thresholds.GlideRatio, "0.0") + " of the reported speed; mean ratio " + Number(va.MeanRatio) + " on A and " + Number(vb.MeanRatio) + " on B");
            }
        }

        /// <summary>The animations the region started for the owner, by name, in order: a walk that flickers to a stand is a region message pattern.</summary>
        private void Animations(PhaseView a, PhaseView b, SectionResult result)
        {
            List<string> sa = Started(a);
            List<string> sb = Started(b);
            if (sa.Count == 0 && sb.Count == 0)
                return;
            string ta = Join(sa);
            string tb = Join(sb);
            Verdict v;
            if (sa.SequenceEqual(sb, StringComparer.Ordinal))
                v = Verdict.Same;
            else if (sa.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(sb.OrderBy(x => x, StringComparer.Ordinal), StringComparer.Ordinal))
                v = Verdict.Tolerable;
            else
                v = Verdict.Different;
            Record(result, "animations started", v, ta.Length == 0 ? "none" : ta, tb.Length == 0 ? "none" : tb, v == Verdict.Tolerable ? "the same animations in another order" : "names the viewer ships; the first list is A's");
        }

        private static string Join(List<string> names)
        {
            string text = string.Join(", ", names.Take(12));
            return names.Count > 12 ? text + ", ... (" + Int(names.Count) + " in all)" : text;
        }

        private static List<string> Started(PhaseView view)
        {
            List<string> started = new List<string>();
            HashSet<string> previous = new HashSet<string>(StringComparer.Ordinal);
            foreach (AnimationEvent e in view.Animations)
            {
                HashSet<string> now = new HashSet<string>(e.Names, StringComparer.Ordinal);
                foreach (string name in e.Names.Distinct(StringComparer.Ordinal))
                {
                    if (!previous.Contains(name))
                        started.Add(name);
                }

                previous = now;
            }

            return started;
        }
    }

    /// <summary>What the owner's input looked like on the wire: every movement key's presses and the drops between them, and every SetAlwaysRun.</summary>
    internal sealed class InputSection : ReportSection
    {
        public override string Name => "Input";

        /// <summary>The viewer's control flags (the protocol's constants), by name.</summary>
        internal static readonly (uint bit, string name)[] Keys =
        {
            (0x1, "AT_POS"), (0x2, "AT_NEG"), (0x4, "LEFT_POS"), (0x8, "LEFT_NEG"), (0x10, "UP_POS"), (0x20, "UP_NEG"), (0x40, "PITCH_POS"), (0x80, "PITCH_NEG"), (0x100, "YAW_POS"), (0x200, "YAW_NEG"),
            (0x400, "FAST_AT"), (0x800, "FAST_LEFT"), (0x1000, "FAST_UP"), (0x2000, "FLY"), (0x4000, "STOP"), (0x8000, "FINISH_ANIM"), (0x10000, "STAND_UP"), (0x20000, "SIT_ON_GROUND"),
            (0x40000, "MOUSELOOK"), (0x80000, "NUDGE_AT_POS"), (0x100000, "NUDGE_AT_NEG"), (0x200000, "NUDGE_LEFT_POS"), (0x400000, "NUDGE_LEFT_NEG"), (0x800000, "NUDGE_UP_POS"), (0x1000000, "NUDGE_UP_NEG"),
            (0x2000000, "TURN_LEFT"), (0x4000000, "TURN_RIGHT"), (0x8000000, "AWAY"), (0x10000000, "LBUTTON_DOWN"), (0x20000000, "LBUTTON_UP"), (0x40000000, "ML_LBUTTON_DOWN"), (0x80000000, "ML_LBUTTON_UP"),
        };

        /// <summary>The presses of a key and its drops: an off-span shorter than <see cref="Thresholds.ShortDropMs"/> between two presses.</summary>
        internal static (int presses, int drops) Spans(IEnumerable<FlagSample> samples, uint bit)
        {
            int presses = 0;
            int drops = 0;
            bool? on = null;
            long offSince = 0;
            bool pressedBefore = false;
            foreach (FlagSample s in samples)
            {
                bool now = (s.Flags & bit) != 0;
                if (now && on != true)
                {
                    presses++;
                    if (on == false && pressedBefore && (s.T - offSince) / 1000.0 < Thresholds.ShortDropMs && s.T >= offSince)
                        drops++;
                    pressedBefore = true;
                }
                else if (!now && on == true)
                {
                    offSince = s.T;
                }

                on = now;
            }

            return (presses, drops);
        }

        public override SectionResult Compare(PhaseView a, PhaseView b, CompareContext context)
        {
            SectionResult result = new SectionResult();
            List<FlagSample> fa = a.Flags.ToList();
            List<FlagSample> fb = b.Flags.ToList();
            bool anyDrops = false;
            if (fa.Count > 0 && fb.Count > 0)
            {
                foreach ((uint bit, string name) in Keys)
                {
                    (int pa, int da) = Spans(fa, bit);
                    (int pb, int db) = Spans(fb, bit);
                    if (pa + pb + da + db == 0)
                        continue;
                    Record(result, "key " + name + " presses", Thresholds.SpanCount.Classify(pa, pb), Int(pa), Int(pb), "spans in which the control flag was set");
                    Record(result, "key " + name + " drops shorter than " + WholeMs(Thresholds.ShortDropMs), Thresholds.DropCount.Classify(da, db), Int(da), Int(db), "off between two presses");
                    anyDrops |= da + db > 0;
                }
            }

            if (anyDrops)
                result.Lines.Add("A key that goes up and comes down again within " + WholeMs(Thresholds.ShortDropMs) + " is an input stutter (for example a remote desktop's key path), not region behaviour. A run driven by the viewer patch's own movement control shows none.");

            List<ValueEvent> ra = a.AlwaysRun.ToList();
            List<ValueEvent> rb = b.AlwaysRun.ToList();
            if (ra.Count + rb.Count > 0)
            {
                string Text(PhaseView v, List<ValueEvent> events)
                {
                    return events.Count == 0 ? "0" : Int(events.Count) + " (" + string.Join(", ", events.Take(12).Select(e => (e.Value != 0 ? "on" : "off") + " at " + WholeMs(v.SinceStartMs(e.T)))) + (events.Count > 12 ? ", ..." : string.Empty) + ")";
                }

                Verdict verdict = Thresholds.SpanCount.Classify(ra.Count, rb.Count);
                if (ra.Count == rb.Count && !ra.Select(e => e.Value != 0).SequenceEqual(rb.Select(e => e.Value != 0)))
                    verdict = Verdict.Different;
                Record(result, "SetAlwaysRun events", verdict, Text(a, ra), Text(b, rb), "the viewer's run mode, beside the animations the region started");
            }

            return result;
        }
    }

    /// <summary>The reliable share of each direction, resends and repeated sequence numbers.</summary>
    internal sealed class ReliabilitySection : ReportSection
    {
        public override string Name => "Reliability";

        public override SectionResult Compare(PhaseView a, PhaseView b, CompareContext context)
        {
            SectionResult result = new SectionResult();
            foreach (bool outbound in new[] { false, true })
            {
                string dir = Dir(outbound);
                List<Pk> pa = a.Packets.Where(p => p.Outbound == outbound).ToList();
                List<Pk> pb = b.Packets.Where(p => p.Outbound == outbound).ToList();
                if (pa.Count == 0 || pb.Count == 0)
                    continue;
                double sa = (double)pa.Count(p => p.Reliable) / pa.Count;
                double sb = (double)pb.Count(p => p.Reliable) / pb.Count;
                Record(result, dir + " reliable share", Thresholds.ReliableShare.Classify(sa, sb), Percent(sa), Percent(sb), Int(pa.Count) + " and " + Int(pb.Count) + " packets");
                int ra = pa.Count(p => p.Resent);
                int rb = pb.Count(p => p.Resent);
                Record(result, dir + " resent", Thresholds.Resends.Classify(ra, rb), Int(ra), Int(rb), "packets with the resent flag");
                int da = pa.Count(p => p.Repeated);
                int db = pb.Count(p => p.Repeated);
                Record(result, dir + " repeated sequence numbers", Thresholds.Resends.Classify(da, db), Int(da), Int(db), "a sequence number seen again in the same direction on the same circuit");
            }

            return result;
        }
    }

    /// <summary>Per message, the fields set on one side and at their default on the other, and the constants that differ. A field a share-safe signature dropped is not held, never a default.</summary>
    internal sealed class ShapeSection : ReportSection
    {
        public override string Name => "Shape";

        public override SectionResult Compare(PhaseView a, PhaseView b, CompareContext context)
        {
            SectionResult result = new SectionResult();
            Dictionary<string, MessageAgg> sa = a.Shapes();
            Dictionary<string, MessageAgg> sb = b.Shapes();
            List<Finding> findings = new List<Finding>();
            foreach (string message in sa.Keys.Intersect(sb.Keys).OrderBy(k => k, StringComparer.Ordinal))
            {
                MessageAgg ma = sa[message];
                MessageAgg mb = sb[message];
                bool strips = ShareSafe.Strips(message);
                if (strips && (context.A.Header.ShareSafe || context.B.Header.ShareSafe))
                {
                    string who = context.A.Header.ShareSafe && context.B.Header.ShareSafe ? "either signature" : context.A.Header.ShareSafe ? "A" : "B";
                    findings.Add(Make(message, Verdict.NotComparable, string.Empty, string.Empty, "its fields are not held by " + who + " (share-safe)"));
                    continue;
                }

                foreach (string field in ma.Fields.Keys.Union(mb.Fields.Keys).OrderBy(k => k, StringComparer.Ordinal))
                {
                    ma.Fields.TryGetValue(field, out FieldAgg fa);
                    mb.Fields.TryGetValue(field, out FieldAgg fb);
                    string subject = message + "." + field;
                    if (fa == null || fb == null)
                    {
                        findings.Add(Make(subject, Verdict.Different, fa == null ? "default" : "set", fb == null ? "default" : "set", "set on " + (fa == null ? "B, default on A" : "A, default on B")));
                        continue;
                    }

                    bool ca = fa.Constant && fa.HasValue && fa.Present == ma.Packets;
                    bool cb = fb.Constant && fb.HasValue && fb.Present == mb.Packets;
                    if (ca && cb && fa.Value != fb.Value)
                        findings.Add(Make(subject, Verdict.Different, "constant " + Value(fa.Value), "constant " + Value(fb.Value), "a constant that differs"));
                    else if (ca != cb)
                        findings.Add(Make(subject, Verdict.Different, ca ? "constant " + Value(fa.Value) : "varies", cb ? "constant " + Value(fb.Value) : "varies", "constant on one side only"));
                    else
                        result.Same++;
                }
            }

            foreach (Finding f in findings.Take(Thresholds.ShapeListCap))
                result.Add(f);
            if (findings.Count > Thresholds.ShapeListCap)
            {
                Verdict worst = findings.Skip(Thresholds.ShapeListCap).Select(f => f.Verdict).Aggregate(Verdict.NotComparable, VerdictText.Worse);
                result.Add(Make("(" + Int(findings.Count - Thresholds.ShapeListCap) + " further shape differences)", worst, string.Empty, string.Empty, "not listed"));
            }

            return result;
        }

        private static string Value(double v)
        {
            return v.ToString("R", CultureInfo.InvariantCulture);
        }
    }
}
