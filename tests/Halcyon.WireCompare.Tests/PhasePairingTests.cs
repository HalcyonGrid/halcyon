using System.Linq;
using Halcyon.WireCompare.Compare;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>How the phases of two signatures are paired: the implicit first phase is <c>(start)</c> (a marker may be called <c>start</c>), and two signatures with no marker in common are not comparable.</summary>
    [TestFixture]
    public class PhasePairingTests
    {
        /// <summary>Chat before the first marker, then a marker called <c>start</c> and object properties after it.</summary>
        private static Sig WithMarkerStart(int chat = 12)
        {
            Sig s = new Sig();
            s.Stream("in", "ChatFromSimulator", chat, 10, 1000.0 / chat, 70);
            s.Mark(2000, "start");
            s.Stream("in", "ObjectProperties", 12, 2100, 100, 60);
            s.Mark(4000, "end");
            return s;
        }

        [Test]
        public void A_marker_called_start_is_a_phase_of_its_own_and_the_span_before_the_first_marker_is_start_in_brackets()
        {
            CompareResult same = Cmp.Run(WithMarkerStart(), WithMarkerStart());
            Assert.That(same.Verdict, Is.EqualTo(Verdict.Same), string.Join("; ", same.Findings.Select(f => f.Phase + "/" + f.Subject + " " + f.Verdict)));
            Assert.That(same.Report, Does.Contain("| (start) | 12 |"));
            Assert.That(same.Report, Does.Contain("| start | 12 |"));
            Assert.That(same.Report.Split('\n').Count(l => l.StartsWith("| start |", System.StringComparison.Ordinal)), Is.EqualTo(1), "one row for the marker");
        }

        [Test]
        public void The_phases_are_paired_each_with_its_own()
        {
            // B holds fewer chat lines in the span before the first marker; the marker called start holds the same. With the names colliding, B's marker phase was set against A's first span and the differences were scrambled.
            CompareResult r = Cmp.Run(WithMarkerStart(12), WithMarkerStart(40));
            Assert.That(Cmp.Of(r, "Messages", "(start)").Single().Subject, Is.EqualTo("ChatFromSimulator (in)"));
            Assert.That(Cmp.Of(r, "Messages", "start"), Is.Empty, "the marker phases are the same");
        }

        private static Sig Marked(params string[] markers)
        {
            Sig s = new Sig();
            double t = 0;
            foreach (string m in markers)
            {
                s.Mark(t, m).Stream("in", "ObjectProperties", 12, t + 10, 100, 60);
                t += 2000;
            }

            return s;
        }

        [Test]
        public void Two_signatures_with_no_marker_in_common_are_not_comparable_and_say_why()
        {
            CompareResult r = Cmp.Run(Marked("walk", "stop"), Marked("login", "idle"));
            Assert.That(r.Verdict, Is.EqualTo(Verdict.NotComparable));
            Assert.That(r.ExitCode, Is.EqualTo(2), "an unpairable comparison is not a 'same' that scripts may take for success");
            Assert.That(r.Report, Does.Contain("Verdict: not comparable"));
            Assert.That(r.Refusal, Does.Contain("No phase is in both"));
            Assert.That(r.Report, Does.Contain("No phase is in both"));
            Assert.That(r.Summary, Does.StartWith("not comparable"));
        }

        [Test]
        public void With_no_marker_in_common_a_difference_of_the_whole_run_is_still_a_difference()
        {
            Sig b = Marked("login", "idle");
            b.Stream("in", "ChatFromSimulator", 30, 100, 10, 70);
            CompareResult r = Cmp.Run(Marked("walk", "stop"), b);
            Assert.That(r.Verdict, Is.EqualTo(Verdict.Different));
            Assert.That(r.ExitCode, Is.EqualTo(1));
            Assert.That(r.Report, Does.Contain("No phase is in both"));
        }

        [Test]
        public void One_marker_in_common_is_enough_and_a_run_without_markers_is_still_compared_as_a_whole()
        {
            Assert.That(Cmp.Run(Marked("walk", "stop"), Marked("walk", "idle")).Verdict, Is.EqualTo(Verdict.Same));
            Sig none = new Sig().Stream("in", "ObjectProperties", 12, 10, 100, 60).Stream("in", "ObjectProperties", 12, 2010, 100, 60);
            CompareResult unmarked = Cmp.Run(Marked("walk", "stop"), none);
            Assert.That(unmarked.ExitCode, Is.Zero, "a passive capture with no markers is compared as a whole, as the guide says");
            Assert.That(unmarked.Report, Does.Not.Contain("No phase is in both"));
        }
    }
}
