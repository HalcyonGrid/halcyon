using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.WireCompare.Compare;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The comparer's section for the second record kind: what the viewer did with each update of the owner's own avatar (brief 51 stage C). Synthetic signatures with known answers; the thresholds are
    /// <see cref="Thresholds"/>' and the guide's table holds the same.
    /// </summary>
    [TestFixture]
    public class ViewerUpdateSectionTests
    {
        private const string Section = "Viewer updates";

        /// <summary>A walk: packets so that the run has a length, and <paramref name="count"/> viewer updates 20 ms apart, the corrections given by <paramref name="corr"/>.</summary>
        private static Sig Run(string grid, int count, Func<int, double?> corr, Func<int, bool> stale = null, Func<int, int> rseq = null, Func<int, bool> snap = null)
        {
            Sig s = new Sig(grid).Stream("out", "AgentUpdate", 50, 0, 20);
            for (int i = 0; i < count; i++)
            {
                bool isStale = stale != null && stale(i);
                bool isSnap = snap != null && snap(i);
                s.Viewer(5 + i * 20, rseq == null ? 0 : rseq(i), i, org: i == 0, stale: isStale, snap: isSnap, corr: i == 0 ? null : corr(i));
            }

            return s;
        }

        [Test]
        public void The_comparer_has_the_section_and_the_kit_may_name_it_in_a_scenarios_look_at()
        {
            Assert.That(Comparer.Sections.Select(s => s.Name), Does.Contain(Section));
        }

        [Test]
        public void Two_runs_with_the_same_updates_are_the_same()
        {
            CompareResult r = Cmp.Run(Run("halcyon", 40, _ => 0.02), Run("sl", 40, _ => 0.02));
            Assert.That(Cmp.Of(r, Section), Is.Empty, "nothing listed");
            Assert.That(r.Report, Does.Not.Contain("not comparable").Or.Contain("Viewer updates"));
            Assert.That(r.ExitCode, Is.Zero);
        }

        [Test]
        public void Neither_side_holding_viewer_updates_says_nothing_about_them()
        {
            Sig a = new Sig("halcyon").Stream("out", "AgentUpdate", 20, 0, 20);
            Sig b = new Sig("sl").Stream("out", "AgentUpdate", 20, 0, 20);
            CompareResult r = Cmp.Run(a, b);
            Assert.That(Cmp.Of(r, Section), Is.Empty);
            Assert.That(r.Report, Does.Not.Contain(Section));
        }

        [Test]
        public void One_side_without_the_record_is_not_comparable_and_never_a_difference()
        {
            CompareResult r = Cmp.Run(Run("halcyon", 40, _ => 0.02), new Sig("sl").Stream("out", "AgentUpdate", 50, 0, 20));
            List<Finding> findings = Cmp.Of(r, Section);
            Assert.That(findings, Has.Count.EqualTo(1));
            Assert.That(findings[0].Verdict, Is.EqualTo(Verdict.NotComparable));
            Assert.That(findings[0].Note, Does.Contain("none on B"));
            Assert.That(r.ExitCode, Is.Zero, "a missing record never worsens a verdict");
        }

        [Test]
        public void Corrections_above_the_snap_threshold_on_one_side_are_a_difference_with_the_shares_as_values()
        {
            CompareResult r = Cmp.Run(Run("halcyon", 40, _ => 0.02), Run("sl", 40, i => i % 5 == 0 ? 0.8 : 0.02));
            Finding f = Cmp.Of(r, Section).Single(x => x.Subject == "viewer corrections above 0.5 m");
            Assert.That(f.Verdict, Is.EqualTo(Verdict.Different));
            Assert.That(f.A, Does.StartWith("0 of 39"));
            Assert.That(f.B, Does.StartWith("7 of 39"));
            Assert.That(r.ExitCode, Is.EqualTo(1));
        }

        [Test]
        public void The_largest_correction_and_the_95th_percentile_are_compared_in_metres()
        {
            CompareResult r = Cmp.Run(Run("halcyon", 40, i => i == 7 ? 0.1 : 0.01), Run("sl", 40, i => i == 7 ? 0.9 : 0.01));
            Finding f = Cmp.Of(r, Section).Single(x => x.Subject == "viewer correction largest");
            Assert.That(f.Verdict, Is.EqualTo(Verdict.Different));
            Assert.That(f.A, Is.EqualTo("0.10 m"));
            Assert.That(f.B, Is.EqualTo("0.90 m"));
        }

        [Test]
        public void A_stale_share_that_differs_is_found_and_a_stale_update_is_not_measured()
        {
            CompareResult r = Cmp.Run(Run("halcyon", 40, _ => 0.02), Run("sl", 40, _ => 0.02, stale: i => i % 4 == 1));
            Finding f = Cmp.Of(r, Section).Single(x => x.Subject == "viewer updates found stale");
            Assert.That(f.Verdict, Is.EqualTo(Verdict.Different));
            Assert.That(f.B, Does.Contain("10 of 40"));
            Finding applied = Cmp.Of(r, Section).Single(x => x.Subject == "viewer updates applied");
            Assert.That((applied.A, applied.B), Is.EqualTo(("40", "30")), "a stale update is not an applied one");
            Assert.That(Cmp.Of(r, Section).Any(x => x.Subject.Contains("corrections above")), Is.False, "the corrections themselves are the same");
        }

        [Test]
        public void Snaps_and_changes_of_circuit_are_counted_and_a_difference_of_more_than_one_is_a_difference()
        {
            CompareResult r = Cmp.Run(Run("halcyon", 40, _ => 0.02), Run("sl", 40, _ => 0.02, rseq: i => i < 15 ? 0 : i < 30 ? 1 : 2, snap: i => i == 10 || i == 20 || i == 33));
            List<Finding> findings = Cmp.Of(r, Section);
            Assert.That(findings.Single(x => x.Subject == "viewer snaps").Verdict, Is.EqualTo(Verdict.Different));
            Assert.That(findings.Single(x => x.Subject == "viewer circuit changes").Verdict, Is.EqualTo(Verdict.Different));
            Assert.That(findings.Single(x => x.Subject == "viewer snaps").B, Is.EqualTo("3"));
            Assert.That(findings.Single(x => x.Subject == "viewer circuit changes").B, Is.EqualTo("2"));
        }

        [Test]
        public void One_snap_or_one_crossing_more_is_tolerable_not_a_difference()
        {
            CompareResult r = Cmp.Run(Run("halcyon", 40, _ => 0.02), Run("sl", 40, _ => 0.02, rseq: i => i < 20 ? 0 : 1, snap: i => i == 10));
            List<Finding> findings = Cmp.Of(r, Section);
            Assert.That(findings.Single(x => x.Subject == "viewer snaps").Verdict, Is.EqualTo(Verdict.Tolerable));
            Assert.That(findings.Single(x => x.Subject == "viewer circuit changes").Verdict, Is.EqualTo(Verdict.Tolerable));
        }

        [Test]
        public void The_updates_of_each_phase_are_compared_with_the_phase_they_fell_in()
        {
            Sig a = new Sig("halcyon").Stream("out", "AgentUpdate", 100, 0, 20).Mark(500, "wall").Viewer(100, org: true).Viewer(120, corr: 0.01, pid: 1).Viewer(600, org: true, rseq: 0).Viewer(620, corr: 0.01, pid: 2).Viewer(640, corr: 0.01, pid: 3);
            Sig b = new Sig("sl").Stream("out", "AgentUpdate", 100, 0, 20).Mark(500, "wall").Viewer(100, org: true).Viewer(120, corr: 0.01, pid: 1).Viewer(600, org: true).Viewer(620, corr: 0.9, pid: 2).Viewer(640, corr: 0.01, pid: 3);
            CompareResult r = Cmp.Run(a, b);
            Assert.That(Cmp.Of(r, Section, "start"), Is.Empty);
            Assert.That(Cmp.Of(r, Section, "wall").Any(f => f.Subject.Contains("largest")), Is.True);
        }

        [Test]
        public void The_time_dilation_the_viewer_saw_is_compared_by_its_mean()
        {
            Sig a = new Sig("halcyon").Stream("out", "AgentUpdate", 50, 0, 20);
            Sig b = new Sig("sl").Stream("out", "AgentUpdate", 50, 0, 20);
            for (int i = 0; i < 30; i++)
            {
                a.Viewer(5 + i * 20, pid: i, org: i == 0, corr: i == 0 ? null : 0.01, dil: 1.0);
                b.Viewer(5 + i * 20, pid: i, org: i == 0, corr: i == 0 ? null : 0.01, dil: 0.6);
            }

            Finding f = Cmp.Of(Cmp.Run(a, b), Section).Single(x => x.Subject == "mean time dilation at the viewer");
            Assert.That(f.Verdict, Is.EqualTo(Verdict.Different));
            Assert.That(f.A, Is.EqualTo("1.00"));
            Assert.That(f.B, Is.EqualTo("0.60"));
        }

        [Test]
        public void The_report_prints_no_position_because_the_signature_holds_none_and_the_section_derives_numbers_only()
        {
            CompareResult r = Cmp.Run(Run("halcyon", 40, _ => 0.02), Run("sl", 40, i => i % 5 == 0 ? 0.8 : 0.02));
            Assert.That(r.Report.All(c => c < 128), Is.True);
            Assert.That(r.Report, Does.Not.Contain("\"pos\""));
            foreach (Finding f in Cmp.Of(r, Section))
                Assert.That(f.A + f.B + f.Note + f.Subject, Does.Not.Match(@"\[\s*-?[0-9.]+\s*,"), "no vector in a finding");
        }

        [Test]
        public void An_incomplete_run_is_named_in_the_reports_warnings_with_its_code()
        {
            Sig a = Run("halcyon", 10, _ => 0.02);
            a.Incomplete = "step-failed";
            CompareResult r = Cmp.Run(a, Run("sl", 10, _ => 0.02));
            Assert.That(r.Warnings.Any(w => w.Contains("A is an incomplete run") && w.Contains("step-failed")), Is.True);
            Assert.That(Cmp.Run(Run("halcyon", 10, _ => 0.02), Run("sl", 10, _ => 0.02)).Warnings.Any(w => w.Contains("incomplete")), Is.False);
        }

        [Test]
        public void A_damaged_record_refuses_the_whole_signature_whatever_it_holds()
        {
            Sig a = Run("halcyon", 10, _ => 0.02);
            a.Raw("{\"k\":\"vrec\",\"t\":99,\"rseq\":0,\"pid\":0,\"kind\":\"terse\",\"stale\":false,\"dil\":1,\"pos\":[1e30,0,0],\"pred\":[0,0,0],\"corr\":1}");
            CompareResult r = Cmp.Run(a, Run("sl", 10, _ => 0.02));
            Assert.That(r.ExitCode, Is.EqualTo(2));
            Assert.That(r.Report, Is.Empty);
        }
    }
}
