using System;
using System.Collections.Generic;
using System.Linq;

namespace Halcyon.WireCompare.Compare
{
    /// <summary>
    /// What the viewer did with each update of the owner's own avatar (brief 51 stage C; the second record kind, brief 57's <c>record</c> events merged by the driver): how many updates it applied and how many it found stale,
    /// how far each landed from where the viewer had the avatar (its own correction: the thing no capture can see), the snaps, the changes of circuit and the time dilation it was told. Only a run taken with the patched viewer
    /// and the driver holds these records; a run without them is "not comparable" here and never a difference. Every number is derived: the records hold no absolute position and the section prints none.
    /// </summary>
    internal sealed class ViewerUpdateSection : ReportSection
    {
        public override string Name => "Viewer updates";

        public override SectionResult Compare(PhaseView a, PhaseView b, CompareContext context)
        {
            SectionResult result = new SectionResult();
            IReadOnlyList<ViewerSample> sa = a.ViewerSamples;
            IReadOnlyList<ViewerSample> sb = b.ViewerSamples;
            if (sa.Count == 0 && sb.Count == 0)
                return result;
            if (sa.Count == 0 || sb.Count == 0)
            {
                result.Add(Make("viewer update records", Verdict.NotComparable, Int(sa.Count), Int(sb.Count), "none on " + (sa.Count == 0 ? "A" : "B") + " (the viewer's own record needs the patched viewer and the driver)"));
                return result;
            }

            List<ViewerSample> appliedA = sa.Where(s => !s.Stale).ToList();
            List<ViewerSample> appliedB = sb.Where(s => !s.Stale).ToList();
            result.Lines.Add("Viewer updates: " + Int(appliedA.Count) + " applied and " + Int(sa.Count - appliedA.Count) + " stale on A, " + Int(appliedB.Count) + " applied and " + Int(sb.Count - appliedB.Count) + " stale on B.");

            Applied(a, b, appliedA.Count, appliedB.Count, result);
            Stale(sa, sb, result);
            Corrections(appliedA, appliedB, result);
            int snapsA = sa.Count(s => s.Snap);
            int snapsB = sb.Count(s => s.Snap);
            Record(result, "viewer snaps", Thresholds.ViewerSnapCount.Classify(snapsA, snapsB), Int(snapsA), Int(snapsB),
                "a jump of more than " + Number(Halcyon.WireCompare.Signature.ViewerUpdateRecord.SnapMetres, "0") + " m from the prediction or from the update before: a teleport, a seat, a change of frame");
            int changesA = Changes(sa);
            int changesB = Changes(sb);
            Record(result, "viewer circuit changes", Thresholds.ViewerSnapCount.Classify(changesA, changesB), Int(changesA), Int(changesB), "the viewer's own count of the times the region carrying the avatar changed");
            double dilationA = appliedA.Count == 0 ? 1 : appliedA.Average(s => s.Dilation);
            double dilationB = appliedB.Count == 0 ? 1 : appliedB.Average(s => s.Dilation);
            Record(result, "mean time dilation at the viewer", Thresholds.ViewerDilation.Classify(dilationA, dilationB), Number(dilationA), Number(dilationB), "the region's time dilation as the viewer received it, 0 to 1");
            return result;
        }

        private void Applied(PhaseView a, PhaseView b, int countA, int countB, SectionResult result)
        {
            if (Math.Min(a.Seconds, b.Seconds) < Thresholds.ShortPhaseSeconds)
            {
                Record(result, "viewer updates applied", Thresholds.ShortPhaseCount.Classify(countA, countB), Int(countA), Int(countB), "a count: the phase is shorter than " + Number(Thresholds.ShortPhaseSeconds, "0.0") + " s on one side");
                return;
            }

            double rateA = countA / a.Seconds;
            double rateB = countB / b.Seconds;
            Record(result, "viewer updates applied", Thresholds.Rate.Classify(rateA, rateB), Number(rateA) + "/s", Number(rateB) + "/s", "per second of the phase");
        }

        private void Stale(IReadOnlyList<ViewerSample> sa, IReadOnlyList<ViewerSample> sb, SectionResult result)
        {
            int staleA = sa.Count(s => s.Stale);
            int staleB = sb.Count(s => s.Stale);
            double shareA = (double)staleA / sa.Count;
            double shareB = (double)staleB / sb.Count;
            Record(result, "viewer updates found stale", Thresholds.ViewerStaleShare.Classify(shareA, shareB), Share(staleA, sa.Count), Share(staleB, sb.Count),
                "updates the viewer dropped because it had already applied a later packet of the circuit");
        }

        private void Corrections(List<ViewerSample> appliedA, List<ViewerSample> appliedB, SectionResult result)
        {
            List<double> ca = appliedA.Where(s => s.Correction.HasValue).Select(s => s.Correction.Value).ToList();
            List<double> cb = appliedB.Where(s => s.Correction.HasValue).Select(s => s.Correction.Value).ToList();
            if (ca.Count == 0 || cb.Count == 0)
                return;
            int smallA = ca.Count(c => c > Thresholds.CorrectionSmall);
            int smallB = cb.Count(c => c > Thresholds.CorrectionSmall);
            Record(result, "viewer corrections above " + Number(Thresholds.CorrectionSmall, "0.0") + " m", Thresholds.CorrectionShareSmall.Classify((double)smallA / ca.Count, (double)smallB / cb.Count), Share(smallA, ca.Count), Share(smallB, cb.Count),
                "the distance between the avatar's position the viewer had and the one the update gave");
            int snapA = ca.Count(c => c > Thresholds.CorrectionSnap);
            int snapB = cb.Count(c => c > Thresholds.CorrectionSnap);
            Record(result, "viewer corrections above " + Number(Thresholds.CorrectionSnap, "0.0") + " m", Thresholds.CorrectionShareSnap.Classify((double)snapA / ca.Count, (double)snapB / cb.Count), Share(snapA, ca.Count), Share(snapB, cb.Count),
                "the viewer's own snap threshold");
            List<double> sortedA = ca.OrderBy(v => v).ToList();
            List<double> sortedB = cb.OrderBy(v => v).ToList();
            double pa = Analysis.Percentile(sortedA, 95);
            double pb = Analysis.Percentile(sortedB, 95);
            Record(result, "viewer correction 95th percentile", Thresholds.ViewerCorrectionTail.Classify(pa, pb), Number(pa) + " m", Number(pb) + " m", string.Empty);
            double la = sortedA[^1];
            double lb = sortedB[^1];
            Record(result, "viewer correction largest", Thresholds.ViewerCorrectionTail.Classify(la, lb), Number(la) + " m", Number(lb) + " m", string.Empty);
        }

        /// <summary>The number of times the circuit count changed: the viewer's counter starts at zero, so the distinct values less one.</summary>
        private static int Changes(IReadOnlyList<ViewerSample> samples)
        {
            return Math.Max(0, samples.Select(s => s.RegionSeq).Distinct().Count() - 1);
        }

        private static string Share(int n, int of)
        {
            return Int(n) + " of " + Int(of) + " (" + Percent((double)n / of) + ")";
        }
    }
}
