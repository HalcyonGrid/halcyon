using System;
using System.Linq;
using Halcyon.WireCompare.Compare;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// A report is as sensitive as its most detailed signature: its header says so, in a plain line for each reason, whenever either signature is not share-safe or has times finer than
    /// <see cref="Thresholds.ShareTimeResolutionMs"/>; and a signature whose header says share-safe but which holds what a share-safe reduction drops is refused as mislabelled.
    /// </summary>
    [TestFixture]
    public class ShareWarningTests
    {
        private const string Prefix = "this report is not safe to share: ";

        private static string[] Lines(string report)
        {
            return report.Split('\n').Where(l => l.StartsWith(Prefix, StringComparison.Ordinal)).ToArray();
        }

        [Test]
        public void A_report_of_two_full_signatures_says_it_is_not_safe_to_share_and_why_for_each()
        {
            CompareResult r = Cmp.Run(ComparerTests.Walk(), ComparerTests.Walk());
            string[] lines = Lines(r.Report);
            Assert.That(lines.Any(l => l.Contains("A is not a share-safe signature")), Is.True, r.Report);
            Assert.That(lines.Any(l => l.Contains("B is not a share-safe signature")), Is.True);
            Assert.That(lines.Any(l => l.Contains("A has times in microseconds") || l.Contains("A's time resolution")), Is.True);
            Assert.That(r.ShareWarnings, Has.Count.EqualTo(4));
            Assert.That(r.Report.IndexOf(Prefix, StringComparison.Ordinal), Is.LessThan(r.Report.IndexOf("## Runs", StringComparison.Ordinal)), "in the header, before the tables");
        }

        [Test]
        public void One_full_and_one_share_safe_signature_name_the_full_one()
        {
            // The report prints the mean size of the side that holds it, so it carries the full signature's fingerprint though the only warning used to be that A is share-safe.
            CompareResult r = Cmp.Run(ComparerTests.Walk(shareSafe: true, tres: 10), ComparerTests.Walk(shareSafe: false, tres: 10));
            string[] lines = Lines(r.Report);
            Assert.That(lines, Has.Length.EqualTo(1), string.Join("\n", lines));
            Assert.That(lines[0], Does.Contain("B is not a share-safe signature"));
            Assert.That(r.Report, Does.Contain("A is a share-safe signature"), "the old warning stays");
        }

        [Test]
        public void Times_finer_than_the_bound_are_named_and_the_bound_itself_is_enough()
        {
            CompareResult fine = Cmp.Run(ComparerTests.Walk(shareSafe: true, tres: 5), ComparerTests.Walk(shareSafe: true, tres: 10));
            string[] lines = Lines(fine.Report);
            Assert.That(lines, Has.Length.EqualTo(1));
            Assert.That(lines[0], Does.Contain("A's time resolution is 5 ms").And.Contain("10 ms"));

            CompareResult micro = Cmp.Run(ComparerTests.Walk(shareSafe: true, tres: 10), ComparerTests.Walk(shareSafe: true, tres: 0));
            Assert.That(Lines(micro.Report).Single(), Does.Contain("B has times in microseconds"));

            Assert.That(Thresholds.ShareTimeResolutionMs, Is.EqualTo(10));
        }

        [Test]
        public void Two_signatures_reduced_with_both_options_make_a_report_with_no_such_line()
        {
            CompareResult r = Cmp.Run(ComparerTests.Walk(shareSafe: true, tres: 10), ComparerTests.Walk(shareSafe: true, tres: 20));
            Assert.That(Lines(r.Report), Is.Empty);
            Assert.That(r.ShareWarnings, Is.Empty);
        }

        [Test]
        public void The_warning_reaches_the_terminal_with_the_output_file()
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wire-share-" + System.IO.Path.GetRandomFileName());
            System.IO.Directory.CreateDirectory(dir);
            try
            {
                string a = System.IO.Path.Combine(dir, "a.jsonl");
                System.IO.File.WriteAllText(a, ComparerTests.Walk().Text());
                System.IO.StringWriter o = new System.IO.StringWriter();
                System.IO.StringWriter e = new System.IO.StringWriter();
                int code = Program.Run(new[] { "compare", a, a, "-o", System.IO.Path.Combine(dir, "out", "r.md") }, o, e);
                Assert.That(code, Is.Zero, e.ToString());
                Assert.That(o.ToString(), Does.Contain(Prefix + "A is not a share-safe signature"), "said on the terminal, where the owner sees it, and not only in the file");
            }
            finally
            {
                System.IO.Directory.Delete(dir, true);
            }
        }

        // A header that says share-safe over a body that is not.

        private static Sig ObjectUpdates(bool shareSafe, string shape, int? size)
        {
            Sig s = ComparerTests.Walk(shareSafe: shareSafe);
            s.Pkt(300, "in", "ObjectUpdate", size, 700, shape: shape);
            return s;
        }

        [Test]
        public void A_header_that_says_share_safe_over_a_size_a_count_a_field_or_an_object_is_refused_as_mislabelled()
        {
            string stripped = "\"ObjectData\":{\"o\":[{\"a\":\"self\"}]}";
            Assert.That(Cmp.Run(ObjectUpdates(true, stripped, null), ComparerTests.Walk(shareSafe: true)).Refusal, Is.Null, "what a share-safe reduction writes is accepted");

            string[] bad =
            {
                "\"ObjectData\":{\"n\":13,\"o\":[{\"a\":\"self\"}]}",
                "\"ObjectData\":{\"f\":{\"PCode\":{\"set\":13,\"d\":1,\"min\":9,\"max\":9}}}",
                "\"ObjectData\":{\"o\":[{\"a\":\"o12\"}]}",
                "\"ObjectData\":{\"o\":[{\"a\":\"self\",\"size\":120}]}",
            };
            foreach (string shape in bad)
            {
                CompareResult r = Cmp.Run(ObjectUpdates(true, shape, null), ComparerTests.Walk(shareSafe: true));
                Assert.That(r.ExitCode, Is.EqualTo(2), shape);
                Assert.That(r.Refusal, Does.Contain("share-safe").And.Contain("mislabelled"), shape);
            }

            CompareResult withSize = Cmp.Run(ObjectUpdates(true, stripped, 1400), ComparerTests.Walk(shareSafe: true));
            Assert.That(withSize.Refusal, Does.Contain("mislabelled"), "a size");
            CompareResult onTheOtherSide = Cmp.Run(ComparerTests.Walk(shareSafe: true), ObjectUpdates(true, stripped, 1400));
            Assert.That(onTheOtherSide.Refusal, Does.Contain("second signature (B)").And.Contain("mislabelled"));

            // The lengths of a handshake are dropped as well.
            Sig handshake = ComparerTests.Walk(shareSafe: true).Pkt(400, "in", "RegionHandshake", null, 701, shape: "\"RegionInfo\":{\"n\":1,\"f\":{\"SimName\":{\"set\":1,\"len\":[5,5]}}}");
            Assert.That(Cmp.Run(handshake, ComparerTests.Walk(shareSafe: true)).Refusal, Does.Contain("mislabelled"));
        }

        [Test]
        public void A_full_signature_may_hold_all_of_it()
        {
            Sig full = ObjectUpdates(false, "\"ObjectData\":{\"n\":13,\"f\":{\"PCode\":{\"set\":13,\"d\":1,\"min\":9,\"max\":9}}}", 1400);
            Assert.That(Cmp.Run(full, ComparerTests.Walk()).Refusal, Is.Null);
        }
    }
}
