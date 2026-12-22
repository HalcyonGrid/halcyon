using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Halcyon.WireCompare.Compare
{
    /// <summary>One phase of one run: the packets between two markers, and everything the comparison keeps of them.</summary>
    internal sealed class PhaseView
    {
        private List<OwnSample> _own;

        public PhaseView(RunData run, PhaseInfo phase, int shapeIndex)
        {
            Run = run;
            Phase = phase;
            ShapeIndex = shapeIndex;
        }

        public RunData Run { get; }

        public PhaseInfo Phase { get; }

        /// <summary>The index of the phase in <see cref="RunData.Shapes"/>; -1 for the whole run, whose fields are the phases' merged.</summary>
        public int ShapeIndex { get; }

        public bool Contains(int packetIndex)
        {
            return Phase.Contains(packetIndex);
        }

        public double Seconds => Phase.Seconds;

        public IEnumerable<Pk> Packets
        {
            get
            {
                for (int i = Phase.First; i < Phase.End; i++)
                    yield return Run.Packets[i];
            }
        }

        public List<OwnSample> OwnSamples => _own ??= Run.Events("own", Run.Own, o => o.PacketIndex, ShapeIndex).ToList();

        public IReadOnlyList<AckEvent> Acks => Run.Events("acks", Run.Acks, e => e.PacketIndex, ShapeIndex);

        public IReadOnlyList<AckEvent> Unacknowledged => Run.Events("unacked", Run.Unacknowledged, e => e.PacketIndex, ShapeIndex);

        public IReadOnlyList<RequestEvent> Requests => Run.Events("requests", Run.Requests, e => e.PacketIndex, ShapeIndex);

        public IReadOnlyList<FlagSample> Flags => Run.Events("flags", Run.Flags, e => e.PacketIndex, ShapeIndex);

        public IReadOnlyList<ValueEvent> AlwaysRun => Run.Events("alwaysrun", Run.AlwaysRun, e => e.PacketIndex, ShapeIndex);

        public IReadOnlyList<AnimationEvent> Animations => Run.Events("animations", Run.Animations, e => e.PacketIndex, ShapeIndex);

        /// <summary>The viewer's own records that fell in this phase, by the phase that was current when each was read: a record has no packet of its own to place it by.</summary>
        public IReadOnlyList<ViewerSample> ViewerSamples => Run.ViewerOfPhase(ShapeIndex);

        public Dictionary<string, MessageAgg> Shapes()
        {
            if (ShapeIndex >= 0)
                return Run.Shapes[ShapeIndex];
            Dictionary<string, MessageAgg> merged = new Dictionary<string, MessageAgg>(StringComparer.Ordinal);
            foreach (Dictionary<string, MessageAgg> phase in Run.Shapes)
            {
                foreach (KeyValuePair<string, MessageAgg> m in phase)
                {
                    if (!merged.TryGetValue(m.Key, out MessageAgg agg))
                        merged[m.Key] = agg = new MessageAgg();
                    agg.Merge(m.Value);
                }
            }

            return merged;
        }

        /// <summary>Milliseconds from the start of the phase.</summary>
        public double SinceStartMs(long t)
        {
            return (t - Phase.StartT) / 1000.0;
        }
    }

    /// <summary>What every section of a comparison shares: the two runs, the slack their time resolutions leave, and the round trips.</summary>
    internal sealed class CompareContext
    {
        public CompareContext(RunData a, RunData b, ComparisonOptions options)
        {
            A = a;
            B = b;
            Options = options;
            SlackMs = Math.Max(0, Math.Max(a.Header.TimeResolutionMs, b.Header.TimeResolutionMs));
            RoundTripA = MedianRoundTrip(a);
            RoundTripB = MedianRoundTrip(b);
            double difference = RoundTripA.HasValue && RoundTripB.HasValue ? Math.Abs(RoundTripA.Value - RoundTripB.Value) : 0;
            NetworkAllowanceCapped = difference > Thresholds.NetworkAllowanceCapMs;
            NetworkAllowanceMs = Math.Min(difference, Thresholds.NetworkAllowanceCapMs);
            RoundTripBeyondCap = (RoundTripA ?? 0) > Thresholds.NetworkAllowanceCapMs || (RoundTripB ?? 0) > Thresholds.NetworkAllowanceCapMs;
        }

        public RunData A { get; }

        public RunData B { get; }

        public ComparisonOptions Options { get; }

        /// <summary>The coarser of the two time resolutions, in milliseconds: every timing tolerance is widened by it.</summary>
        public double SlackMs { get; }

        /// <summary>The median of the viewer's own round trip (a reliable packet out, to the acknowledgement that names it), over the whole run, or null when it saw none.</summary>
        public double? RoundTripA { get; }

        public double? RoundTripB { get; }

        /// <summary>The difference of the two round trips, at most <see cref="Thresholds.NetworkAllowanceCapMs"/>, which is added to the tolerance of the first occurrence of a message that arrives: it is the network's, not the grid's.</summary>
        public double NetworkAllowanceMs { get; }

        /// <summary>True when the difference of the round trips was more than the cap: the allowance is the cap, and the report says so.</summary>
        public bool NetworkAllowanceCapped { get; }

        /// <summary>True when either side's round trip is more than the cap: it is not taken off the response times, which are compared as measured.</summary>
        public bool RoundTripBeyondCap { get; }

        /// <summary>True when both sides have a round trip and neither is beyond the cap: a response time that holds the network once can be reduced to the server's time.</summary>
        public bool CanTakeOffRoundTrips => RoundTripA.HasValue && RoundTripB.HasValue && !RoundTripBeyondCap;

        private static double? MedianRoundTrip(RunData run)
        {
            List<double> times = run.Acks.Where(a => a.Outbound).Select(a => a.Milliseconds).OrderBy(x => x).ToList();
            return times.Count == 0 ? null : Analysis.Percentile(times, 50);
        }

        /// <summary>The order of first occurrences is compared in the phases whose name starts with <c>login</c> or <c>tp</c> and, for a scenario named so, in the run as a whole and in its first span.</summary>
        public bool IsSequencePhase(string phaseName)
        {
            if (phaseName.StartsWith("login", StringComparison.Ordinal) || phaseName.StartsWith("tp", StringComparison.Ordinal))
                return true;
            bool scenario = IsSequenceScenario(A.Header.Scenario) || IsSequenceScenario(B.Header.Scenario);
            return scenario && (phaseName == "(run)" || phaseName == RunData.StartPhase);
        }

        private static bool IsSequenceScenario(string label)
        {
            return label.StartsWith("login", StringComparison.Ordinal) || label.StartsWith("tp", StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A section of the report: one kind of comparison of one phase of two runs. The sections are listed in <see cref="Comparer.Sections"/>; a new kind of record in a signature (the viewer's own record of
    /// what it did with each update, merged by the driver) is a new section there and a new case in the loader, and no existing section changes.
    /// </summary>
    internal abstract class ReportSection
    {
        public abstract string Name { get; }

        public abstract SectionResult Compare(PhaseView a, PhaseView b, CompareContext context);

        protected static string Dir(bool outbound)
        {
            return outbound ? "out" : "in";
        }

        protected static string Ms(double value)
        {
            return value.ToString("0.0", CultureInfo.InvariantCulture) + " ms";
        }

        protected static string WholeMs(double value)
        {
            return Math.Round(value).ToString("0", CultureInfo.InvariantCulture) + " ms";
        }

        protected static string Number(double value, string format = "0.00")
        {
            return value.ToString(format, CultureInfo.InvariantCulture);
        }

        protected static string Percent(double share)
        {
            return (share * 100).ToString("0.0", CultureInfo.InvariantCulture) + " %";
        }

        protected static string Int(long value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        protected Finding Make(string subject, Verdict verdict, string a, string b, string note = "")
        {
            return new Finding { Section = Name, Subject = subject, Verdict = verdict, A = a, B = b, Note = note };
        }

        /// <summary>Records a comparison that was made: listed when it is not the same, counted when it is.</summary>
        protected void Record(SectionResult result, string subject, Verdict verdict, string a, string b, string note = "")
        {
            if (verdict == Verdict.Same)
                result.Same++;
            else
                result.Add(Make(subject, verdict, a, b, note));
        }

        /// <summary>The order a capped list keeps: differences, then tolerable differences, then what could not be compared.</summary>
        private static int Severity(Verdict v)
        {
            return v switch
            {
                Verdict.Different => 3,
                Verdict.Tolerable => 2,
                Verdict.NotComparable => 1,
                _ => 0,
            };
        }

        /// <summary>
        /// Adds findings to a result, the worst first and at most <see cref="Thresholds.ListCap"/> of them: a list can be as long as the capture is, so the rest is one more finding that says how many and
        /// carries their worst verdict.
        /// </summary>
        protected void AddCapped(SectionResult result, List<Finding> findings, string what)
        {
            List<Finding> ordered = findings.OrderByDescending(f => Severity(f.Verdict)).ThenBy(f => f.Subject, StringComparer.Ordinal).ToList();
            foreach (Finding f in ordered.Take(Thresholds.ListCap))
                result.Add(f);
            if (ordered.Count > Thresholds.ListCap)
            {
                List<Finding> rest = ordered.Skip(Thresholds.ListCap).ToList();
                Verdict worst = rest.Select(f => f.Verdict).Aggregate(Verdict.NotComparable, VerdictText.Worse);
                result.Add(Make("(" + Int(rest.Count) + " further " + what + ")", worst, string.Empty, string.Empty, "not listed; the worst of them is a " + VerdictText.Of(worst)));
            }
        }
    }
}
