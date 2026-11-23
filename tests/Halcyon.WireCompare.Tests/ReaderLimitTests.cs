using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Halcyon.WireCompare.Compare;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The limits of the comparer's reader, each shown with the input that reaches it and the one just inside it (the limits are given small to the reader, which takes them as an argument: a test that fed it a
    /// gigabyte would be slow, and one that fed it something a limit-less reader also refuses would show nothing), and the bound on what a hostile signature can make the reader keep.
    /// </summary>
    [TestFixture]
    public class ReaderLimitTests
    {
        private static LoadedRun Load(string text, ReaderLimits limits)
        {
            return SignatureLoader.Load(new StringReader(text), Vocabulary.Default, limits);
        }

        private static Sig Packets(int count)
        {
            Sig s = new Sig();
            for (int i = 0; i < count; i++)
                s.Pkt(i * 10, "out", "AgentUpdate", 80, i);
            return s;
        }

        /// <summary>A valid packet line (the reader ignores a key it does not know) padded to exactly this many characters.</summary>
        private static string LineOfLength(int length)
        {
            string bare = new Sig().Pkt(1, "out", "AgentUpdate", 80, 0).Lines[0];
            string padded = bare.Substring(0, bare.Length - 1) + ",\"pad\":\"";
            int fill = length - padded.Length - 2;
            Assert.That(fill, Is.GreaterThan(0));
            return padded + new string('p', fill) + "\"}";
        }

        [Test]
        public void A_valid_line_longer_than_the_line_limit_refuses_the_signature_and_one_at_the_limit_does_not()
        {
            ReaderLimits limits = new ReaderLimits { MaxLineChars = 2000 };
            string header = new Sig().Header(1);
            string atLimit = LineOfLength(2000);
            Assert.That(atLimit.Length, Is.EqualTo(2000));
            LoadedRun fine = Load(header + "\n" + atLimit + "\n", limits);
            Assert.That(fine.Refusal, Is.Null, "a line of exactly the limit is read");
            Assert.That(fine.Run.Packets, Has.Count.EqualTo(1));

            LoadedRun refused = Load(header + "\n" + LineOfLength(2001) + "\n", limits);
            Assert.That(refused.Refusal, Does.Contain("line longer than the limit (2000 characters)"));
            Assert.That(refused.Run, Is.Null);
        }

        [Test]
        public void More_records_than_the_record_limit_refuse_the_signature_and_exactly_the_limit_does_not()
        {
            ReaderLimits limits = new ReaderLimits { MaxRecords = 50 };
            Assert.That(Load(Packets(50).Text(), limits).Refusal, Is.Null, "fifty records");
            LoadedRun refused = Load(Packets(51).Text(), limits);
            Assert.That(refused.Refusal, Does.Contain("more than 50 records"));
        }

        [Test]
        public void More_characters_than_the_size_limit_refuse_the_signature_and_exactly_the_limit_does_not()
        {
            string text = Packets(20).Text();
            Assert.That(Load(text, new ReaderLimits { MaxBytes = text.Length }).Refusal, Is.Null, "a file of exactly the limit is read");
            LoadedRun refused = Load(text, new ReaderLimits { MaxBytes = text.Length - 1 });
            Assert.That(refused.Refusal, Does.Contain("larger than the limit"));
        }

        [Test]
        public void The_limits_reach_the_command_through_the_options_and_a_refusal_says_which_signature()
        {
            CompareResult r = Comparer.Compare(new StringReader(Packets(5).Text()), new StringReader(Packets(51).Text()), new ComparisonOptions { Limits = new ReaderLimits { MaxRecords = 50 } });
            Assert.That(r.ExitCode, Is.EqualTo(2));
            Assert.That(r.Refusal, Does.Contain("second signature (B)").And.Contain("more than 50 records"));
        }

        [Test]
        public void The_default_limits_are_the_thresholds()
        {
            ReaderLimits d = ReaderLimits.Default;
            Assert.That((d.MaxRecords, d.MaxLineChars, d.MaxBytes, d.MaxPhases, d.MaxShapeKeys), Is.EqualTo((Thresholds.MaxRecords, Thresholds.MaxLineChars, Thresholds.MaxBytes, Thresholds.MaxPhases, Thresholds.MaxShapeKeys)));
            Assert.That(Thresholds.MaxBytes, Is.LessThanOrEqualTo(512L << 20), "well under the first value of 2 GiB");
        }

        // The vocabulary: a block and a field are accepted only as a pair the message has.

        private static string PairKeys(LoadedRun run, int phase, string message)
        {
            return string.Join(",", run.Run.Shapes[phase][message].Fields.Keys.OrderBy(k => k, StringComparer.Ordinal));
        }

        [Test]
        public void Only_the_blocks_and_fields_a_message_really_has_are_kept()
        {
            string shape = Sig.Fields(
                Sig.Field("AgentData", "AgentID", 1),
                Sig.Field("AgentData", "Message", 1),
                Sig.Field("ChatData", "Message", 1),
                Sig.Field("ChatData", "ControlFlags", 1));
            Sig s = new Sig().Pkt(1, "out", "AgentUpdate", 80, 0, shape: shape);
            LoadedRun run = Load(s.Text(), null);
            Assert.That(run.Refusal, Is.Null);
            Assert.That(PairKeys(run, 0, "AgentUpdate"), Is.EqualTo("AgentData.AgentID"), "a block of another message and a field of another block are dropped");
            Assert.That(Vocabulary.Default.Pair("ChatFromViewer", "ChatData", "Message"), Is.EqualTo("ChatData.Message"));
            Assert.That(Vocabulary.Default.Pair("AgentUpdate", "ChatData", "Message"), Is.Null);
            Assert.That(Vocabulary.Default.Pair("NotAMessage", "AgentData", "AgentID"), Is.Null);
        }

        [Test]
        public void The_key_of_a_pair_is_one_string_for_every_message_and_phase()
        {
            string shape = Sig.Field("AgentData", "AgentID", 1);
            Sig s = new Sig().Pkt(1, "out", "AgentUpdate", 80, 0, shape: shape).Mark(10, "one").Pkt(11, "out", "AgentUpdate", 80, 1, shape: shape).Pkt(12, "out", "AgentThrottle", 80, 2, shape: shape);
            LoadedRun run = Load(s.Text(), null);
            string first = run.Run.Shapes[0]["AgentUpdate"].Fields.Keys.Single();
            Assert.That(first, Is.EqualTo("AgentData.AgentID"));
            Assert.That(run.Run.Shapes[1]["AgentUpdate"].Fields.Keys.Single(), Is.SameAs(first), "another phase");
            Assert.That(run.Run.Shapes[1]["AgentThrottle"].Fields.Keys.Single(), Is.SameAs(first), "another message");
        }

        [Test]
        public void More_distinct_keys_than_the_key_limit_refuse_the_signature_and_exactly_the_limit_does_not()
        {
            string shape = Sig.Fields(Sig.Field("AgentData", "AgentID", 1), Sig.Field("AgentData", "SessionID", 1), Sig.Field("AgentData", "BodyRotation", 1));
            Sig s = new Sig().Pkt(1, "out", "AgentUpdate", 80, 0, shape: shape).Mark(10, "one").Pkt(11, "out", "AgentUpdate", 80, 1, shape: shape);
            Assert.That(Load(s.Text(), new ReaderLimits { MaxShapeKeys = 6 }).Refusal, Is.Null, "three keys in two phases");
            Assert.That(Load(s.Text(), new ReaderLimits { MaxShapeKeys = 5 }).Refusal, Does.Contain("more than 5 distinct fields"));
        }

        [Test]
        public void A_name_the_library_does_not_have_is_never_let_through_whatever_its_first_letter()
        {
            Assert.That(Vocabulary.Default.Message("AgentUpdate"), Is.EqualTo("AgentUpdate"));
            for (char c = 'A'; c <= 'z'; c++)
            {
                if (!char.IsLetter(c))
                    continue;
                string invented = c + "NotInTheLibrary";
                Assert.That(Vocabulary.Default.Message(invented), Is.EqualTo(Vocabulary.Unrecognised), invented);
                Assert.That(Vocabulary.Default.IsBlock(invented), Is.False, invented);
                Assert.That(Vocabulary.Default.IsField(invented), Is.False, invented);
                Assert.That(Vocabulary.Default.Pair("AgentUpdate", invented, "AgentID"), Is.Null, invented);
                Assert.That(Vocabulary.Default.Pair("AgentUpdate", "AgentData", invented), Is.Null, invented);
            }
        }

        // A hostile file: every block with every field, for a message, in many phases, as many lines as it takes to make the memory of a reader that keeps them all explode.

        internal sealed class GeneratedReader : TextReader
        {
            private readonly IEnumerator<string> _lines;
            private string _current = string.Empty;
            private int _at;
            private bool _done;

            public GeneratedReader(IEnumerable<string> lines)
            {
                _lines = lines.GetEnumerator();
            }

            public long Characters { get; private set; }

            public override int Peek()
            {
                throw new NotSupportedException();
            }

            public override int Read()
            {
                while (_at >= _current.Length)
                {
                    if (_done || !_lines.MoveNext())
                    {
                        _done = true;
                        return -1;
                    }

                    _current = _lines.Current + "\n";
                    _at = 0;
                }

                Characters++;
                return _current[_at++];
            }
        }

        private static (string[] blocks, string[] fields) LibraryNames()
        {
            HashSet<string> blocks = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> fields = new HashSet<string>(StringComparer.Ordinal);
            foreach (Type packet in typeof(Packet).Assembly.GetTypes().Where(t => typeof(Packet).IsAssignableFrom(t) && !t.IsAbstract))
            {
                foreach (FieldInfo block in packet.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    blocks.Add(block.Name);
                    Type type = block.FieldType.IsArray ? block.FieldType.GetElementType() : block.FieldType;
                    foreach (FieldInfo f in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
                        fields.Add(f.Name);
                }
            }

            return (blocks.OrderBy(b => b, StringComparer.Ordinal).ToArray(), fields.OrderBy(f => f, StringComparer.Ordinal).ToArray());
        }

        private static IEnumerable<string> HostileLines(string header, int phases, int lines, int pairsPerLine, string[] blocks, string[] fields)
        {
            yield return header;
            int next = 0;
            for (int i = 0; i < lines; i++)
            {
                if (i % (lines / phases) == 0)
                    yield return "{\"k\":\"mark\",\"t\":" + (i * 1000L).ToString(CultureInfo.InvariantCulture) + ",\"name\":\"p" + (i / (lines / phases)).ToString(CultureInfo.InvariantCulture) + "\"}";
                StringBuilder b = new StringBuilder();
                b.Append("{\"k\":\"pkt\",\"t\":").Append(i * 1000L).Append(",\"dir\":\"in\",\"circ\":1,\"seq\":").Append(i).Append(",\"rel\":false,\"res\":false,\"zc\":false,\"acks\":0,\"size\":80,\"name\":\"AgentUpdate\",\"acked\":[],\"shape\":{");
                int pairsInBlock = 0;
                bool firstBlock = true;
                string currentBlock = null;
                for (int p = 0; p < pairsPerLine; p++, next++)
                {
                    // Walk the whole product of the library's blocks and fields, one block at a time.
                    int blockIndex = (next / fields.Length) % blocks.Length;
                    int fieldIndex = next % fields.Length;
                    if (blocks[blockIndex] != currentBlock)
                    {
                        if (currentBlock != null)
                            b.Append("}},");
                        currentBlock = blocks[blockIndex];
                        b.Append('"').Append(currentBlock).Append("\":{\"n\":1,\"f\":{");
                        pairsInBlock = 0;
                        firstBlock = false;
                    }

                    if (pairsInBlock++ > 0)
                        b.Append(',');
                    b.Append('"').Append(fields[fieldIndex]).Append("\":{\"set\":1,\"d\":1,\"min\":1,\"max\":1}");
                }

                _ = firstBlock;
                b.Append("}}}}");
                yield return b.ToString();
            }
        }

        /// <summary>The numbers the guide's "Memory of a comparison" states: what the reader keeps of a signature at the reducer's default limit of 500000 packets. Run it by name.</summary>
        [Test]
        [Explicit("prints the memory the guide states")]
        [TestCase(500_000, 5)]
        [TestCase(1_200_000, 1)]
        public void Print_the_memory_of_a_signature_at_the_default_packet_limit(int packets, int ownEvery)
        {
            IEnumerable<string> Lines()
            {
                yield return new Sig().Header(packets);
                for (int i = 0; i < packets; i++)
                {
                    long t = i * 3000L;
                    if (i % ownEvery == 0)
                    {
                        yield return "{\"k\":\"pkt\",\"t\":" + t + ",\"dir\":\"in\",\"circ\":1,\"seq\":" + i + ",\"rel\":false,\"res\":false,\"zc\":false,\"acks\":0,\"name\":\"ImprovedTerseObjectUpdate\",\"acked\":[],\"shape\":{},\"own\":{\"pos\":[1.5,2.5,3.5],\"vel\":[1,0,0],\"acc\":[0,0,0],\"rot\":[0,0,0,1],\"av\":[0,0,0],\"dil\":1}}";
                    }
                    else
                    {
                        yield return "{\"k\":\"pkt\",\"t\":" + t + ",\"dir\":\"out\",\"circ\":1,\"seq\":" + i + ",\"rel\":" + (i % 3 == 0 ? "true" : "false") + ",\"res\":false,\"zc\":false,\"acks\":0,\"size\":80,\"name\":\"AgentUpdate\",\"acked\":[],\"shape\":{\"AgentData\":{\"n\":1,\"f\":{\"ControlFlags\":{\"set\":1,\"d\":1,\"min\":1,\"max\":1},\"AgentID\":{\"set\":1,\"d\":1,\"a\":[\"self\"]}}}}}";
                    }
                }
            }

            GC.Collect();
            long before = GC.GetTotalMemory(true);
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            LoadedRun run = SignatureLoader.Load(new GeneratedReader(Lines()), Vocabulary.Default);
            clock.Stop();
            long after = GC.GetTotalMemory(true);
            GC.KeepAlive(run);
            Assert.That(run.Refusal, Is.Null, run.Refusal);
            TestContext.Out.WriteLine(packets + " packets (" + (packets / ownEvery) + " own updates): kept " + ((after - before) / 1_000_000).ToString(CultureInfo.InvariantCulture) + " MB, read in " + clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)
                + " s, peak working set of the process " + (System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / 1_000_000).ToString(CultureInfo.InvariantCulture) + " MB");
        }

        [Test]
        public void A_hostile_file_that_pairs_every_block_with_every_field_in_every_phase_is_kept_to_the_messages_real_pairs()
        {
            (string[] blocks, string[] fields) = LibraryNames();
            Assert.That(blocks.Length * fields.Length, Is.GreaterThan(100_000), "the library's product is the size of the attack");
            const int lines = 2400;
            const int phases = 20;
            const int pairsPerLine = 1200;
            string header = new Sig().Header(lines);

            GC.Collect();
            long before = GC.GetTotalMemory(true);
            GeneratedReader input = new GeneratedReader(HostileLines(header, phases, lines, pairsPerLine, blocks, fields));
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            LoadedRun run = SignatureLoader.Load(input, Vocabulary.Default);
            clock.Stop();
            long after = GC.GetTotalMemory(true);
            GC.KeepAlive(run);

            Assert.That(input.Characters, Is.GreaterThan(80_000_000), "a file of tens of megabytes was read");
            Assert.That(run.Refusal, Is.Null, run.Refusal);
            int keys = run.Run.Shapes.Sum(phase => phase.Values.Sum(m => m.Fields.Count));
            int real = Enumerable.Range(0, 1).Select(_ => typeof(AgentUpdatePacket).GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Sum(f => (f.FieldType.IsArray ? f.FieldType.GetElementType() : f.FieldType).GetFields(BindingFlags.Public | BindingFlags.Instance).Length)).Single();
            Assert.That(keys, Is.LessThanOrEqualTo(real * (phases + 1)), "the keys kept are AgentUpdate's own pairs, once per phase");
            TestContext.Out.WriteLine(input.Characters.ToString("N0", CultureInfo.InvariantCulture) + " characters in " + clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s; kept " + keys.ToString(CultureInfo.InvariantCulture) + " keys, "
                + ((after - before) / 1_000_000).ToString(CultureInfo.InvariantCulture) + " MB");
            Assert.That(after - before, Is.LessThan(48_000_000), "the memory of the read is the packets' and not the file's");
            Assert.That(clock.Elapsed.TotalSeconds, Is.LessThan(120));
        }
    }
}
