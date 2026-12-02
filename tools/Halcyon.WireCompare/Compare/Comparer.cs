using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare.Compare
{
    /// <summary>
    /// The comparison of two closed signatures (ADR 0041, brief 51 stage B): <c>halcyon-wire compare</c>. It is a function of two readers and some options and nothing else: it opens no file, runs no process and
    /// reads no setting, and its report holds the labels, names of the closed vocabulary and numbers that the two signatures hold, and a few fixed sentences. The signatures are untrusted input: a string that does not
    /// fit its slot refuses the signature, a message, block or field name that is not the library's is counted and never printed, and a file that is too long, too large or has too many phases stops the read.
    /// </summary>
    internal static class Comparer
    {
        private const string WholeRun = "(run)";

        /// <summary>The start of each line of the report's header that says the report is not to be shared.</summary>
        public const string ShareWarningPrefix = "this report is not safe to share: ";

        private const string NoPhaseInBoth = "No phase is in both signatures (their markers differ): only the whole run could be compared, and that is not the comparison of a scenario. Compare runs made from the same scenario file.";

        /// <summary>The sections of the report, in order. A new kind of record in a signature (stage C: the viewer's own record of each update it applied) adds a section here and a case in <see cref="SignatureLoader"/>.</summary>
        public static IReadOnlyList<ReportSection> Sections { get; } = new ReportSection[]
        {
            new MessagesSection(),
            new SequenceSection(),
            new TimingSection(),
            new OwnAvatarSection(),
            new ViewerUpdateSection(),
            new InputSection(),
            new ReliabilitySection(),
            new ShapeSection(),
        };

        private static CompareResult Refuse(string text)
        {
            return new CompareResult { ExitCode = 2, Verdict = Verdict.NotComparable, Refusal = text, Summary = "refused" };
        }

        private sealed class PhasePair
        {
            public string Name;
            public PhaseView A;
            public PhaseView B;
            public List<(ReportSection section, SectionResult result)> Sections = new List<(ReportSection, SectionResult)>();

            public Verdict Verdict => Sections.Select(s => s.result.Verdict).Aggregate(Verdict.NotComparable, VerdictText.Worse);
        }

        public static CompareResult Compare(TextReader a, TextReader b, ComparisonOptions options)
        {
            ArgumentNullException.ThrowIfNull(a);
            ArgumentNullException.ThrowIfNull(b);
            ArgumentNullException.ThrowIfNull(options);
            if (options.Scenario != null && !SignatureWriter.IsLabel(options.Scenario))
                return Refuse("The scenario is lower-case letters, digits, '.', '_' or '-' (at most 32 characters, starting with a letter or digit).");

            LoadedRun loadedA = SignatureLoader.Load(a, options.Vocabulary, options.Limits);
            if (loadedA.Refusal != null)
                return Refuse("The first signature (A) cannot be compared: " + loadedA.Refusal);
            LoadedRun loadedB = SignatureLoader.Load(b, options.Vocabulary, options.Limits);
            if (loadedB.Refusal != null)
                return Refuse("The second signature (B) cannot be compared: " + loadedB.Refusal);
            RunData runA = loadedA.Run;
            RunData runB = loadedB.Run;

            if (options.Scenario != null && (runA.Header.Scenario != options.Scenario || runB.Header.Scenario != options.Scenario))
                return Refuse("The scenario asked for is not the scenario of both signatures: the headers of the two say another (a comparison of two scenarios is made without --scenario, and says so).");

            CompareContext context = new CompareContext(runA, runB, options);
            List<string> warnings = Warnings(runA, runB, context);
            List<Finding> findings = new List<Finding>();
            List<PhasePair> pairs = Pair(runA, runB, findings);
            int compared = 0;
            foreach (PhasePair pair in pairs)
            {
                foreach (ReportSection section in Sections)
                {
                    SectionResult result = section.Compare(pair.A, pair.B, context);
                    foreach (Finding f in result.Findings)
                        f.Phase = pair.Name;
                    findings.AddRange(result.Findings);
                    compared += result.Compared;
                    pair.Sections.Add((section, result));
                }
            }

            Verdict verdict = compared == 0 ? Verdict.NotComparable : findings.Select(f => f.Verdict).Aggregate(Verdict.Same, VerdictText.Worse);

            // Two signatures that both have markers and share none could only be compared as a whole: that is not the comparison of a scenario, and "same" would read as success. A difference of the whole run stays a difference.
            bool noNamedPhase = runA.HasMarkers && runB.HasMarkers && pairs.All(p => p.Name == WholeRun || p.Name == RunData.StartPhase);
            if (noNamedPhase)
            {
                warnings.Insert(0, NoPhaseInBoth);
                if (verdict != Verdict.Different)
                    verdict = Verdict.NotComparable;
            }

            int tolerable = findings.Count(f => f.Verdict == Verdict.Tolerable);
            int different = findings.Count(f => f.Verdict == Verdict.Different);
            int notComparable = findings.Count(f => f.Verdict == Verdict.NotComparable);
            List<string> shareWarnings = ShareWarnings(runA, runB);
            string report = Render(runA, runB, context, warnings, shareWarnings, pairs, findings, verdict, tolerable, different, notComparable);
            return new CompareResult
            {
                Verdict = verdict,
                Report = report,
                ExitCode = verdict == Verdict.Different ? 1 : verdict == Verdict.NotComparable ? 2 : 0,
                Refusal = verdict == Verdict.NotComparable ? (noNamedPhase ? NoPhaseInBoth : "Nothing in the two signatures could be compared.") : null,
                Findings = findings,
                Warnings = warnings,
                ShareWarnings = shareWarnings,
                Summary = VerdictText.Of(verdict) + " (" + tolerable.ToString(CultureInfo.InvariantCulture) + " tolerable, " + different.ToString(CultureInfo.InvariantCulture) + " differences, "
                    + notComparable.ToString(CultureInfo.InvariantCulture) + " not comparable)",
            };
        }

        /// <summary>
        /// The phases that exist in both runs, paired by name, and the whole run. When only one of the two has markers, or neither, the whole run is all there is to pair: <c>start</c> of a run with no markers
        /// is the whole run, and putting it beside the first span of a marked one would compare two different things.
        /// </summary>
        private static List<PhasePair> Pair(RunData a, RunData b, List<Finding> findings)
        {
            List<PhasePair> pairs = new List<PhasePair>();
            if (a.HasMarkers && b.HasMarkers)
            {
                for (int i = 0; i < a.Phases.Count; i++)
                {
                    int j = b.Phases.FindIndex(p => p.Name == a.Phases[i].Name);
                    if (j < 0)
                    {
                        findings.Add(PhaseFinding(a.Phases[i].Name, "present on A, absent on B"));
                        continue;
                    }

                    pairs.Add(new PhasePair { Name = a.Phases[i].Name, A = new PhaseView(a, a.Phases[i], i), B = new PhaseView(b, b.Phases[j], j) });
                }

                foreach (PhaseInfo p in b.Phases)
                {
                    if (a.Phases.All(x => x.Name != p.Name))
                        findings.Add(PhaseFinding(p.Name, "present on B, absent on A"));
                }
            }
            else if (a.HasMarkers || b.HasMarkers)
            {
                RunData marked = a.HasMarkers ? a : b;
                foreach (PhaseInfo p in marked.Phases.Skip(1))
                    findings.Add(PhaseFinding(p.Name, "the other signature has no markers: only the whole run is compared"));
            }

            pairs.Add(new PhasePair { Name = WholeRun, A = WholeView(a), B = WholeView(b) });
            return pairs;
        }

        private static Finding PhaseFinding(string name, string note)
        {
            return new Finding { Phase = "(phases)", Section = "Phases", Subject = name, Verdict = Verdict.NotComparable, A = string.Empty, B = string.Empty, Note = note };
        }

        private static PhaseView WholeView(RunData run)
        {
            return new PhaseView(run, new PhaseInfo { Name = WholeRun, First = 0, End = run.Packets.Count, StartT = 0, EndT = run.LastT }, -1);
        }

        private static List<string> Warnings(RunData a, RunData b, CompareContext context)
        {
            List<string> w = new List<string>();
            SignatureHeader ha = a.Header;
            SignatureHeader hb = b.Header;
            if (ha.Scenario != hb.Scenario)
                w.Add("the two signatures are of different scenarios (A: " + ha.Scenario + ", B: " + hb.Scenario + "): phases are paired by marker name, and a difference may be the scenario's.");
            if (ha.Viewer == "unknown" || hb.Viewer == "unknown")
            {
                string which = ha.Viewer == "unknown" && hb.Viewer == "unknown" ? "A and B" : ha.Viewer == "unknown" ? "A" : "B";
                w.Add("the viewer build is unknown on " + which + " (--viewer-build was not given to reduce): a difference may be the viewer's.");
            }

            if (ha.Viewer != hb.Viewer && ha.Viewer != "unknown" && hb.Viewer != "unknown")
                w.Add("the viewer builds differ (A: " + ha.Viewer + ", B: " + hb.Viewer + "): a difference may be the viewer's own, not the grid's. Compare like with like, or read every difference as a lead only.");
            if (ha.ShareSafe || hb.ShareSafe)
            {
                string which = ha.ShareSafe && hb.ShareSafe ? "A and B are share-safe signatures" : ha.ShareSafe ? "A is a share-safe signature" : "B is a share-safe signature";
                w.Add(which + ": the sizes, lengths, block counts, fields and object lists that fingerprint a region are not in them, so only what both signatures hold is compared, and the rest is listed as not comparable.");
            }

            if (ha.TimeResolutionMs > 0 || hb.TimeResolutionMs > 0)
            {
                w.Add("time resolution: A " + Resolution(ha) + ", B " + Resolution(hb) + ". Every timing tolerance is widened by " + context.SlackMs.ToString("0", CultureInfo.InvariantCulture) + " ms"
                    + (context.SlackMs > Thresholds.CoarseTimeMs ? ", and the cadence of the own updates is not compared at that resolution." : "."));
            }

            string cap = context.RoundTripBeyondCap || context.NetworkAllowanceCapped ? Thresholds.NetworkAllowanceCapMs.ToString("0", CultureInfo.InvariantCulture) + " ms" : null;
            if (context.RoundTripBeyondCap)
                w.Add("a round trip is more than " + cap + ": it is not taken off the response times, which are compared as measured, and a difference may be the network's.");
            if (context.NetworkAllowanceCapped)
                w.Add("the two round trips differ by more than " + cap + ": the allowance for the first occurrence of a message that arrives is capped at " + cap + ", and a difference beyond it may still be the network's.");
            if (ha.HalcyonCommit != "none" && hb.HalcyonCommit != "none" && ha.HalcyonCommit != hb.HalcyonCommit)
                w.Add("the two Halcyon runs were taken against different commits (A: " + ha.HalcyonCommit + ", B: " + hb.HalcyonCommit + ").");
            if (ha.Incomplete != null)
                w.Add("A is an incomplete run (" + ha.Incomplete + "): the driver could not finish it, so its differences may be the run's and not the grid's. Take another run before reading it as a lead.");
            if (hb.Incomplete != null)
                w.Add("B is an incomplete run (" + hb.Incomplete + "): the driver could not finish it, so its differences may be the run's and not the grid's. Take another run before reading it as a lead.");
            Count(w, "A", a);
            Count(w, "B", b);
            return w;
        }

        /// <summary>
        /// Why the report is not safe to share, one line for each reason. A report prints what the signatures hold: the mean sizes of the side that holds them, constants, the round trips and update intervals at 0.1 ms.
        /// It is as sensitive as its most detailed signature, so both must be share-safe and both must have coarse times; a report of one full and one share-safe signature carries the full one's fingerprint.
        /// </summary>
        private static List<string> ShareWarnings(RunData a, RunData b)
        {
            List<string> lines = new List<string>();
            foreach ((string side, SignatureHeader h) in new[] { ("A", a.Header), ("B", b.Header) })
            {
                if (!h.ShareSafe)
                    lines.Add(side + " is not a share-safe signature: the sizes, block counts, object lists and fields that fingerprint a region are in it, and this report carries what it holds of them.");
            }

            foreach ((string side, SignatureHeader h) in new[] { ("A", a.Header), ("B", b.Header) })
            {
                if (h.TimeResolutionMs < Thresholds.ShareTimeResolutionMs)
                {
                    string what = h.TimeResolutionMs <= 0 ? side + " has times in microseconds" : side + "'s time resolution is " + Int(h.TimeResolutionMs) + " ms";
                    lines.Add(what + " (" + Thresholds.ShareTimeResolutionMs.ToString("0", CultureInfo.InvariantCulture) + " ms or coarser is needed): the round trips, update intervals and phase lengths in this report show the viewer's frame rate and the network path.");
                }
            }

            return lines;
        }

        private static void Count(List<string> w, string side, RunData run)
        {
            if (run.UnknownKinds > 0)
                w.Add(Int(run.UnknownKinds) + " line(s) in " + side + " are records of a kind this comparer does not read: they were left out and everything else was compared.");
            if (run.BeforeHeader > 0)
                w.Add(Int(run.BeforeHeader) + " record(s) in " + side + " come before the header and were left out: the header is the first line of a signature the reducer writes, so the file may have been put together by hand.");
            if (run.OutOfOrder > 0)
                w.Add(Int(run.OutOfOrder) + " record(s) in " + side + " have a time earlier than the one before: timings that depend on order may be off.");
            if (run.UnrecognisedNames > 0)
                w.Add(Int(run.UnrecognisedNames) + " packet(s) in " + side + " carry a message name that is not one of the library's: they are counted together as (unrecognised) and their names are not printed.");
            if (run.Header.OverLimit > 0)
                w.Add("the reduction of " + side + " stopped at its packet limit (" + Int(run.Header.OverLimit) + " packets were left out): the end of the run is missing.");
        }

        private static string Resolution(SignatureHeader h)
        {
            return h.TimeResolutionMs > 0 ? h.TimeResolutionMs.ToString(CultureInfo.InvariantCulture) + " ms" : "microseconds";
        }

        private static string Int(long v)
        {
            return v.ToString(CultureInfo.InvariantCulture);
        }

        private static string Render(RunData a, RunData b, CompareContext context, List<string> warnings, List<string> shareWarnings, List<PhasePair> pairs, List<Finding> findings, Verdict verdict, int tolerable, int different, int notComparable)
        {
            StringBuilder r = new StringBuilder();
            SignatureHeader ha = a.Header;
            SignatureHeader hb = b.Header;
            r.Append("# halcyon-wire comparison\n\n");
            r.Append("Verdict: ").Append(VerdictText.Of(verdict)).Append("\n\n");
            r.Append(Int(tolerable)).Append(" tolerable, ").Append(Int(different)).Append(" differences, ").Append(Int(notComparable)).Append(" not comparable.\n\n");
            r.Append(ha.Scenario == hb.Scenario ? "Scenario: " + ha.Scenario : "Scenarios: A " + ha.Scenario + ", B " + hb.Scenario).Append("\n\n");
            if (shareWarnings.Count > 0)
            {
                foreach (string line in shareWarnings)
                    r.Append(ShareWarningPrefix).Append(line).Append('\n');
                r.Append('\n');
            }

            r.Append("## Runs\n\n| | A | B |\n| --- | --- | --- |\n");
            Row(r, "grid", ha.Grid, hb.Grid);
            Row(r, "scenario", ha.Scenario, hb.Scenario);
            Row(r, "run", Int(ha.Run), Int(hb.Run));
            Row(r, "viewer build", ha.Viewer, hb.Viewer);
            Row(r, "Halcyon commit", ha.HalcyonCommit, hb.HalcyonCommit);
            Row(r, "tool", ha.Tool, hb.Tool);
            Row(r, "schema", Int(ha.Schema), Int(hb.Schema));
            Row(r, "share-safe", ha.ShareSafe ? "yes" : "no", hb.ShareSafe ? "yes" : "no");
            Row(r, "time resolution", Resolution(ha), Resolution(hb));
            Row(r, "packets", Int(ha.Packets), Int(hb.Packets));
            Row(r, "skipped", Int(ha.Skipped), Int(hb.Skipped));
            Row(r, "fragments", Int(ha.Fragments), Int(hb.Fragments));
            Row(r, "decode failures", Int(ha.DecodeFailures), Int(hb.DecodeFailures));
            Row(r, "other circuits", Int(ha.OtherCircuits), Int(hb.OtherCircuits));
            Row(r, "other traffic", Int(ha.OtherTraffic), Int(hb.OtherTraffic));
            Row(r, "over the packet limit", Int(ha.OverLimit), Int(hb.OverLimit));
            r.Append('\n');

            if (warnings.Count > 0)
            {
                r.Append("## Warnings\n\n");
                foreach (string w in warnings)
                    r.Append("- ").Append(w).Append('\n');
                r.Append('\n');
            }

            RoundTrip(r, a, b, context);

            r.Append("## Phases\n\n| phase | A packets | B packets | A seconds | B seconds | verdict |\n| --- | --- | --- | --- | --- | --- |\n");
            foreach (PhasePair pair in pairs)
            {
                r.Append("| ").Append(pair.Name).Append(" | ").Append(Int(pair.A.Phase.End - pair.A.Phase.First)).Append(" | ").Append(Int(pair.B.Phase.End - pair.B.Phase.First)).Append(" | ")
                    .Append(pair.A.Seconds.ToString("0.000", CultureInfo.InvariantCulture)).Append(" | ").Append(pair.B.Seconds.ToString("0.000", CultureInfo.InvariantCulture)).Append(" | ")
                    .Append(VerdictText.Of(pair.Verdict)).Append(" |\n");
            }

            r.Append('\n');

            List<Finding> unpaired = findings.Where(f => f.Section == "Phases").ToList();
            if (unpaired.Count > 0)
            {
                r.Append("Phases that are not in both signatures (not comparable):\n\n");
                foreach (Finding f in unpaired)
                    r.Append("- ").Append(f.Subject).Append(": ").Append(f.Note).Append('\n');
                r.Append('\n');
            }

            Phases(r, pairs);
            r.Append("## Classification\n\nEach difference is a lead, not a verdict on the code. The owner classes it: by design (cite the ADR), viewer behaviour (the same on both grids, or explained by the viewer's own record), network (explained by the round trip above), or candidate defect (read the code that produced it; the standing rule decides).\n\n");
            r.Append("The thresholds that turn a number into \"same\", \"tolerable difference\" or \"difference\" are in docs/wire-comparison.md, \"The thresholds\".\n");
            return r.ToString();
        }

        private static void Row(StringBuilder r, string name, string a, string b)
        {
            r.Append("| ").Append(name).Append(" | ").Append(a).Append(" | ").Append(b).Append(" |\n");
        }

        private static void RoundTrip(StringBuilder r, RunData a, RunData b, CompareContext context)
        {
            r.Append("## Round trip\n\nThe viewer's own measure of the round trip to the region: a reliable packet it sent, to the first packet that acknowledges it, over the whole run. Every timing below is to be read beside it.\n\n");
            r.Append("| | A | B |\n| --- | --- | --- |\n");
            (string, string) median = ("none", "none");
            (string, string) tail = ("none", "none");
            List<double> ta = a.Acks.Where(e => e.Outbound).Select(e => e.Milliseconds).OrderBy(v => v).ToList();
            List<double> tb = b.Acks.Where(e => e.Outbound).Select(e => e.Milliseconds).OrderBy(v => v).ToList();
            string F(List<double> t, double p)
            {
                return t.Count == 0 ? "none" : Analysis.Percentile(t, p).ToString("0.0", CultureInfo.InvariantCulture) + " ms";
            }

            median = (F(ta, 50), F(tb, 50));
            tail = (F(ta, 95), F(tb, 95));
            Row(r, "median", median.Item1, median.Item2);
            Row(r, "95th percentile", tail.Item1, tail.Item2);
            Row(r, "acknowledgements", Int(ta.Count), Int(tb.Count));
            r.Append('\n');
            r.Append("Each side's median is taken off its response times (the server time is compared, never below zero), except a time that never left the viewer. The difference of the two medians, ").Append(context.NetworkAllowanceMs.ToString("0.0", CultureInfo.InvariantCulture))
                .Append(" ms (at most ").Append(Thresholds.NetworkAllowanceCapMs.ToString("0", CultureInfo.InvariantCulture)).Append(" ms), is added to the tolerance of the first occurrence of a message that arrives: it is the network's, not the grid's.\n\n");
        }

        private static void Phases(StringBuilder r, List<PhasePair> pairs)
        {
            foreach (PhasePair pair in pairs)
            {
                bool any = pair.Sections.Any(s => s.result.Findings.Count > 0 || s.result.Lines.Count > 0 || s.result.Block.Count > 0);
                if (!any)
                    continue;
                r.Append("## Phase ").Append(pair.Name).Append(": ").Append(VerdictText.Of(pair.Verdict)).Append("\n\n");
                foreach ((ReportSection section, SectionResult result) in pair.Sections)
                {
                    if (result.Findings.Count == 0 && result.Lines.Count == 0 && result.Block.Count == 0)
                        continue;
                    r.Append("### ").Append(section.Name).Append(": ").Append(VerdictText.Of(result.Verdict)).Append("\n\n");
                    if (result.Same > 0)
                        r.Append(Int(result.Same)).Append(" comparison(s) were the same and are not listed.\n\n");
                    if (result.Findings.Count > 0)
                    {
                        r.Append("| What | A | B | Verdict | Note |\n| --- | --- | --- | --- | --- |\n");
                        foreach (Finding f in result.Findings)
                            r.Append("| ").Append(f.Subject).Append(" | ").Append(f.A).Append(" | ").Append(f.B).Append(" | ").Append(VerdictText.Of(f.Verdict)).Append(" | ").Append(f.Note).Append(" |\n");
                        r.Append('\n');
                    }

                    foreach (string line in result.Lines)
                        r.Append(line).Append('\n');
                    if (result.Lines.Count > 0)
                        r.Append('\n');
                    if (result.Block.Count > 0)
                    {
                        r.Append("```\n");
                        foreach (string line in result.Block)
                            r.Append(line).Append('\n');
                        r.Append("```\n\n");
                    }
                }
            }
        }
    }
}
