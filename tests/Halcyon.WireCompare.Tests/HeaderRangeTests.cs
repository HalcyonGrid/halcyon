using System.IO;
using Halcyon.WireCompare.Compare;
using Halcyon.WireCompare.Signature;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The numbers of a signature file are read within the range the reducer writes: a header's time resolution is 0 to 10000, and a number that does not fit its slot refuses the line instead of wrapping into another value.</summary>
    [TestFixture]
    public class HeaderRangeTests
    {
        private static string WithTres(string tres)
        {
            Sig s = ComparerTests.Walk();
            return s.Text().Replace("\"tres\":0", "\"tres\":" + tres);
        }

        private static CompareResult Against(string text)
        {
            return Cmp.Run(text, ComparerTests.Walk().Text());
        }

        [Test]
        public void A_time_resolution_outside_what_the_reducer_writes_refuses_the_signature()
        {
            foreach (string tres in new[] { "2000000000", "10001", "-1", "-5", "4294967296", "1.5", "\"10\"" })
            {
                CompareResult r = Against(WithTres(tres));
                Assert.That(r.ExitCode, Is.EqualTo(2), tres);
                Assert.That(r.Refusal, Does.Contain("first signature (A)").And.Contain("header"), tres);
            }
        }

        [Test]
        public void A_time_resolution_the_reducer_writes_is_read_as_it_is()
        {
            foreach (string tres in new[] { "0", "1", "10", "10000" })
            {
                CompareResult r = Against(WithTres(tres));
                Assert.That(r.Refusal == null || !r.Refusal.Contains("header"), Is.True, tres + ": " + r.Refusal);
            }

            Assert.That(Against(WithTres("10000")).Warnings, Has.Some.Contain("10000 ms"), "at the largest, the widening is that and the cadence is not compared");
        }

        [Test]
        public void A_number_that_would_wrap_is_refused_and_not_read_as_another_number()
        {
            // 4294967326 is 2^32 + 30: read through an int cast it was the 30 the reducer might have written.
            Sig s = ComparerTests.Walk();
            string text = s.Text();
            string wrapped = text.Replace("\"packets\":" + 202, "\"packets\":" + (4294967296L + 202));
            Assert.That(wrapped, Is.Not.EqualTo(text), "the packet count was found in the header");
            CompareResult r = Against(wrapped);
            Assert.That(r.ExitCode, Is.EqualTo(2));
            Assert.That(r.Refusal, Does.Contain("header"));

            CompareResult schema = Against(text.Replace("\"schema\":3", "\"schema\":4294967299"));
            Assert.That(schema.ExitCode, Is.EqualTo(2));
            Assert.That(schema.Refusal, Does.Contain("header"), "a schema of 2^32 + 3 is not schema 3");

            CompareResult run = Against(text.Replace("\"run\":1,", "\"run\":4294967297,"));
            Assert.That(run.ExitCode, Is.EqualTo(2));

            CompareResult circuit = Against(text.Replace("\"circ\":1,", "\"circ\":4294967297,"));
            Assert.That(circuit.ExitCode, Is.EqualTo(2));
            Assert.That(circuit.Refusal, Does.Contain("truncated"), "the packet lines are refused, and the header counts packets the file does not hold");
        }

        [Test]
        public void A_negative_counter_in_the_header_is_refused()
        {
            Sig s = ComparerTests.Walk();
            CompareResult r = Against(s.Text().Replace("\"skipped\":0", "\"skipped\":-3"));
            Assert.That(r.ExitCode, Is.EqualTo(2));
        }

        [Test]
        public void Show_refuses_a_header_of_the_same_kind()
        {
            string dir = Path.Combine(Path.GetTempPath(), "wire-header-" + Path.GetRandomFileName());
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "s.jsonl");
                File.WriteAllText(path, WithTres("2000000000"));
                StringWriter o = new StringWriter();
                StringWriter e = new StringWriter();
                Assert.That(Program.Run(new[] { "show", path }, o, e), Is.EqualTo(1));
                Assert.That(o.ToString(), Is.Empty);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Test]
        public void The_reader_reports_a_rejected_header_apart_from_a_missing_one()
        {
            ReadSummary bad = SignatureReader.Stream(new StringReader(WithTres("-1")), _ => { }, _ => { });
            Assert.That(bad.HeaderSeen, Is.False);
            Assert.That(bad.HeaderRejected, Is.True);
            ReadSummary none = SignatureReader.Stream(new StringReader("{\"k\":\"mark\",\"t\":1,\"name\":\"a\"}\n"), _ => { }, _ => { });
            Assert.That(none.HeaderRejected, Is.False);
        }
    }
}
