using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.WireCompare.Compare;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// What the comparer's reader does with a file that is not what the reducer wrote: lines of a kind it does not know count against the record limit, a damaged line stops the read where it is, records before
    /// the header are counted and warned about, and a phase of more messages than the list holds says so.
    /// </summary>
    [TestFixture]
    public class ReaderStrictnessTests
    {
        private static IEnumerable<string> UnknownThenEndless(string header, string unknown)
        {
            yield return header;
            while (true)
                yield return unknown;
        }

        [Test]
        public void Lines_of_a_kind_the_reader_does_not_know_count_against_the_record_limit()
        {
            string header = new Sig().Header(0);
            string future = "{\"k\":\"viewer\",\"t\":1,\"v\":1}";
            ReaderLimits limits = new ReaderLimits { MaxRecords = 50 };
            string fifty = header + "\n" + string.Join("\n", Enumerable.Repeat(future, 50)) + "\n";
            Assert.That(SignatureLoader.Load(new StringReader(fifty), Vocabulary.Default, limits).Refusal, Is.Null, "fifty lines are within the limit");
            string fiftyOne = header + "\n" + string.Join("\n", Enumerable.Repeat(future, 51)) + "\n";
            Assert.That(SignatureLoader.Load(new StringReader(fiftyOne), Vocabulary.Default, limits).Refusal, Does.Contain("more than 50 records"));
        }

        [Test]
        public void An_endless_stream_of_unknown_lines_is_stopped_by_the_record_limit_and_not_read_for_ever()
        {
            ReaderLimitTests.GeneratedReader input = new ReaderLimitTests.GeneratedReader(UnknownThenEndless(new Sig().Header(0), "{\"k\":\"viewer\",\"t\":1}"));
            LoadedRun run = SignatureLoader.Load(input, Vocabulary.Default, new ReaderLimits { MaxRecords = 1000, MaxBytes = 50_000_000 });
            Assert.That(run.Refusal, Does.Contain("more than 1000 records"));
            Assert.That(input.Characters, Is.LessThan(100_000));
        }

        private static IEnumerable<string> DamagedThenEndless(string header, string valid)
        {
            yield return header;
            yield return "this is not json";
            while (true)
                yield return valid;
        }

        [Test]
        public void A_damaged_line_stops_the_read_where_it_is_and_the_rest_of_the_file_is_not_read()
        {
            string packet = new Sig().Pkt(1, "out", "AgentUpdate", 80, 0).Lines[0];
            ReaderLimitTests.GeneratedReader input = new ReaderLimitTests.GeneratedReader(DamagedThenEndless(new Sig().Header(1), packet));
            LoadedRun run = SignatureLoader.Load(input, Vocabulary.Default, new ReaderLimits { MaxBytes = 5_000_000 });
            Assert.That(run.Refusal, Does.Contain("damaged"), "refused as damaged, not as too large and not as truncated");
            Assert.That(input.Characters, Is.LessThan(5_000), "read up to the damaged line and a line more at most, not up to the size limit");
        }

        [Test]
        public void Records_before_the_header_are_counted_and_the_report_says_they_were_left_out()
        {
            Sig s = ComparerTests.Walk();
            string early = new Sig().Pkt(1, "out", "AgentUpdate", 80, 0).Lines[0] + "\n{\"k\":\"mark\",\"t\":2,\"name\":\"early\"}\n";
            CompareResult r = Cmp.Run(early + s.Text(), s.Text());
            Assert.That(r.ExitCode, Is.Zero, r.Refusal);
            Assert.That(r.Warnings.Any(w => w.Contains("2 record(s) in A come before the header") && w.Contains("left out")), Is.True, string.Join("; ", r.Warnings));
            Assert.That(r.Report, Does.Contain("come before the header"));
            Assert.That(r.Warnings.Any(w => w.Contains("in B come before")), Is.False);
        }

        [Test]
        public void More_messages_in_a_phase_than_the_sequence_list_holds_are_counted_in_a_note()
        {
            string[] names = Enum.GetNames<PacketType>().Where(n => n != "Default").OrderBy(n => n, StringComparer.Ordinal).Take(Thresholds.MaxSequenceNames + 40).ToArray();
            Assert.That(names.Length, Is.GreaterThan(Thresholds.MaxSequenceNames));
            Sig Run()
            {
                Sig s = new Sig(scenario: "login-cold").Mark(0, "login-begin");
                for (int i = 0; i < names.Length; i++)
                    s.Pkt(10 + i, "in", names[i], 60, i);
                return s;
            }

            CompareResult r = Cmp.Run(Run(), Run());
            string note = r.Report.Split('\n').FirstOrDefault(l => l.Contains("first occurrences") && l.Contains("left out"));
            Assert.That(note, Is.Not.Null, "a note says the list was cut");
            Assert.That(note, Does.Contain("40").And.Contain(Thresholds.MaxSequenceNames.ToString(System.Globalization.CultureInfo.InvariantCulture)));

            Sig Few()
            {
                Sig s = new Sig(scenario: "login-cold").Mark(0, "login-begin");
                for (int i = 0; i < 10; i++)
                    s.Pkt(10 + i, "in", names[i], 60, i);
                return s;
            }

            Assert.That(Cmp.Run(Few(), Few()).Report, Does.Not.Contain("left out of the list"));
        }
    }
}
