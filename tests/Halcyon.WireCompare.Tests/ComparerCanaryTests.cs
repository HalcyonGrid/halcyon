using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.WireCompare.Compare;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The canary extended to the comparer's report (ADR 0041, "Security and privacy" point 3; brief 51 stage B). The report must hold no more than the two signatures hold, and a signature is untrusted input: so
    /// a pair built from the canary capture, and a hostile pair made from it by putting every seeded value into every slot the closed schema allows and into the keys and record kinds it does not read, must not
    /// make a report that holds a seeded value. The checker is <see cref="CanaryTests.Findings(string, CanaryCapture)"/> (every UUID form, text, number, address, position), and it is itself shown to find a leak
    /// in a report, and a comparer that printed what the file says (the mutant) is shown to leak.
    /// </summary>
    [TestFixture]
    public class ComparerCanaryTests
    {
        private CanaryCapture _canary;
        private string _full;
        private string _safe;

        [OneTimeSetUp]
        public void Reduce()
        {
            _canary = new CanaryCapture();
            _full = SignatureWriter.ToText(Reducer.Reduce(new MemoryStream(_canary.Bytes), new ReduceOptions { Scenario = "canary", Grid = "halcyon", Run = 1, HalcyonCommit = "abc1234" }));
            _safe = SignatureWriter.ToText(Reducer.Reduce(new MemoryStream(_canary.Bytes), new ReduceOptions { Scenario = "canary", Grid = "sl", Run = 1, ShareSafe = true, NoDate = true, TimeResolutionMs = 10 }));
        }

        private static string[] Lines(string text)
        {
            return text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>The seeds that fit a name slot (letters, digits and underscore): a UUID without hyphens, a circuit code, a region handle, a capability, the canary's words.</summary>
        private List<string> NameSeeds()
        {
            List<string> seeds = new List<string>();
            seeds.AddRange(_canary.Uuids.Select(u => u.ToString().Replace("-", "")));
            seeds.AddRange(_canary.Numbers.Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            seeds.AddRange(_canary.Texts.Where(SignatureWriter.IsName));
            return seeds.Distinct().ToList();
        }

        [Test]
        public void The_report_of_the_canary_pair_holds_none_of_it()
        {
            foreach ((string a, string b) in new[] { (_full, _safe), (_safe, _full), (_full, _full), (_safe, _safe) })
            {
                CompareResult r = Cmp.Run(a, b);
                Assert.That(r.ExitCode, Is.AnyOf(0, 1), r.Refusal);
                Assert.That(r.Report, Is.Not.Empty);
                Assert.That(CanaryTests.Findings(r.Report, _canary), Is.Empty);
                Assert.That(r.Report.All(c => c < 128), Is.True);
                Assert.That(r.Findings.Select(f => f.Subject + f.A + f.B + f.Note).Where(t => CanaryTests.Findings(t, _canary).Count > 0), Is.Empty);
            }
        }

        [Test]
        public void The_report_of_the_canary_pair_names_the_marker_as_a_phase_and_nothing_the_signatures_do_not_hold()
        {
            CompareResult r = Cmp.Run(_full, _safe);
            Assert.That(r.Report, Does.Contain("canary-on-7041"));
            Assert.That(r.Report, Does.Not.Contain("canary-on-0"));
            Assert.That(r.Report, Does.Not.Contain("canary-on-7042"));
        }

        private string Hostile()
        {
            List<string> seeds = NameSeeds();
            Assert.That(seeds.Count, Is.GreaterThan(10));
            string[] lines = Lines(_full);
            StringBuilder b = new StringBuilder(lines[0]).Append('\n');
            int seed = 0;
            int packet = 0;
            foreach (string line in lines.Skip(1))
            {
                string l = line;
                if (l.Contains("\"k\":\"pkt\""))
                {
                    packet++;
                    if (packet % 3 == 0)
                    {
                        // The message name, the block names and the field names of this packet become seeded values: each fits its slot's pattern, so the reader accepts them.
                        string name = seeds[seed++ % seeds.Count];
                        int at = l.IndexOf("\"name\":\"", StringComparison.Ordinal) + 8;
                        int end = l.IndexOf('"', at);
                        l = l.Substring(0, at) + name + l.Substring(end);
                        l = l.Replace("\"AgentData\":", "\"" + seeds[seed++ % seeds.Count] + "\":").Replace("\"ControlFlags\":", "\"" + seeds[seed++ % seeds.Count] + "\":").Replace("\"ObjectData\":", "\"" + seeds[seed++ % seeds.Count] + "\":");
                    }

                    if (packet % 5 == 0)
                    {
                        // A key the schema does not have, carrying a seeded value as text and as a number.
                        l = l.Substring(0, l.Length - 1) + ",\"x\":\"" + _canary.OtherAvatar + "\",\"y\":" + CanaryCapture.CircuitCode + "}";
                    }
                }

                b.Append(l).Append('\n');
            }

            // Records of a kind the comparer does not read.
            foreach (string seedText in _canary.Texts.Take(5))
                b.Append("{\"k\":\"viewerrec\",\"t\":1,\"who\":\"").Append(_canary.OtherAvatar).Append("\",\"say\":\"").Append(seedText.Replace("\"", string.Empty)).Append("\"}\n");
            return b.ToString();
        }

        [Test]
        public void A_hostile_signature_cannot_make_the_report_print_a_name_the_vocabulary_does_not_hold()
        {
            string hostile = Hostile();
            ReadSummary summary = SignatureReader.Stream(new StringReader(hostile), _ => { }, _ => { });
            Assert.That(summary.Rejected, Is.Zero, "the hostile names fit their slots: it is the comparer's vocabulary that has to hold them back");
            Assert.That(summary.UnknownKinds, Is.EqualTo(5));
            foreach ((string a, string b) in new[] { (hostile, _full), (_full, hostile), (hostile, hostile) })
            {
                CompareResult r = Cmp.Run(a, b);
                Assert.That(r.ExitCode, Is.AnyOf(0, 1), r.Refusal);
                Assert.That(CanaryTests.Findings(r.Report, _canary), Is.Empty);
                Assert.That(r.Report, Does.Contain(Vocabulary.Unrecognised), "the names were counted, not printed");
                Assert.That(r.Findings.Select(f => f.Subject + "|" + f.A + "|" + f.B + "|" + f.Note).Where(t => CanaryTests.Findings(t, _canary).Count > 0), Is.Empty);
                Assert.That(r.Warnings.Any(w => w.Contains("kind")), Is.True, "and so were the records of a kind that is not read");
            }
        }

        [Test]
        public void A_comparer_that_printed_the_names_the_file_says_would_leak_and_the_checker_sees_it()
        {
            // The mutant: the same comparison with a vocabulary that lets every name through. Red is impossible for the real comparer (it is the vocabulary that holds the names back), so this shows the test can fail.
            string hostile = Hostile();
            CompareResult r = Comparer.Compare(new StringReader(hostile), new StringReader(_full), new ComparisonOptions { Vocabulary = Vocabulary.Open });
            Assert.That(r.ExitCode, Is.AnyOf(0, 1), r.Refusal);
            Assert.That(CanaryTests.Findings(r.Report, _canary), Is.Not.Empty, "the seeded names are in the mutant's report");
        }

        [Test]
        public void A_value_the_closed_schema_refuses_makes_a_refusal_that_holds_nothing_of_the_file()
        {
            string[] lines = Lines(_full);
            string id = _canary.OtherAvatar.ToString();
            string firstPacket = lines.First(l => l.Contains("\"k\":\"pkt\""));
            Dictionary<string, string> hostile = new Dictionary<string, string>
            {
                ["an id where an alias belongs"] = firstPacket.Replace("\"shape\":{", "\"shape\":{\"AgentData\":{\"n\":1,\"f\":{\"AgentID\":{\"set\":1,\"d\":1,\"a\":[\"" + id + "\"]}}},"),
                ["a name with a hyphen"] = firstPacket.Replace("\"name\":\"", "\"name\":\"" + id),
                ["a direction"] = firstPacket.Replace("\"dir\":\"in\"", "\"dir\":\"" + id + "\"").Replace("\"dir\":\"out\"", "\"dir\":\"" + id + "\""),
                ["a marker with upper case"] = "{\"k\":\"mark\",\"t\":5,\"name\":\"" + _canary.Texts.First(t => t.Any(char.IsUpper)).ToUpperInvariant() + "\"}",
                ["a marker with a space"] = "{\"k\":\"mark\",\"t\":5,\"name\":\"mark " + id + "\"}",
            };
            foreach (var h in hostile)
            {
                string text = _full + h.Value + "\n";
                CompareResult r = Cmp.Run(text, _full);
                Assert.That(r.ExitCode, Is.EqualTo(2), h.Key + ": " + r.Refusal);
                Assert.That(r.Report, Is.Empty, h.Key);
                Assert.That(CanaryTests.Findings(r.Refusal, _canary), Is.Empty, h.Key);
                Assert.That(r.Refusal, Does.Not.Contain(id), h.Key);
            }
        }

        [Test]
        public void A_header_label_that_is_not_in_its_alphabet_makes_a_refusal_and_never_a_report()
        {
            string[] lines = Lines(_full);
            string id = _canary.OtherAvatar.ToString();
            foreach (string tampered in new[]
            {
                lines[0].Replace("\"scenario\":\"canary\"", "\"scenario\":\"" + id.ToUpperInvariant() + "\""),
                lines[0].Replace("\"viewer\":\"unknown\"", "\"viewer\":\"" + id + "\\n## injected\""),
                lines[0].Replace("\"grid\":\"halcyon\"", "\"grid\":\"two words\""),
                lines[0].Replace("\"halcyon\":\"abc1234\"", "\"halcyon\":\"" + id + "\""),
            })
            {
                CompareResult r = Cmp.Run(tampered + "\n" + string.Join("\n", lines.Skip(1)) + "\n", _full);
                Assert.That(r.ExitCode, Is.EqualTo(2));
                Assert.That(r.Report, Is.Empty);
                Assert.That(r.Refusal, Does.Not.Contain(id));
            }
        }

        [Test]
        public void The_labels_a_report_prints_are_exactly_the_ones_the_signatures_hold()
        {
            // The one free text in a report is the owner's own labels (scenario, grid, viewer build, commit, marker names). Nothing is added: a label is printed as written, or not at all.
            Sig a = new Sig("halcyon", "walk-wall", "My Viewer 7.3.0+patch", "abc1234").Mark(100, "step-one").Stream("out", "AgentUpdate", 20, 0, 50, 80);
            Sig b = new Sig("sl", "walk-wall", "Other.Viewer_2", "abc1234").Mark(100, "step-one").Stream("out", "AgentUpdate", 20, 0, 50, 80);
            string report = Cmp.Run(a, b).Report;
            foreach (string label in new[] { "My Viewer 7.3.0+patch", "Other.Viewer_2", "walk-wall", "step-one", "abc1234", "halcyon", "sl" })
                Assert.That(report, Does.Contain(label), label);
        }

        [Test]
        public void The_checker_finds_a_leak_spliced_into_a_report()
        {
            string report = Cmp.Run(_full, _safe).Report;
            Assert.That(CanaryTests.Findings(report, _canary), Is.Empty, "the clean report has no findings");
            foreach (string leak in new[] { _canary.OtherAvatar.ToString(), _canary.OtherAvatar.ToString().Replace("-", ""), CanaryCapture.IpOne, CanaryCapture.CircuitCode.ToString(), "SEEDCAPABILITYSECRET" })
                Assert.That(CanaryTests.Findings(report + "\n- " + leak + "\n", _canary), Is.Not.Empty, leak);
        }

        [Test]
        public void The_report_holds_no_absolute_position_even_when_a_signature_is_made_to_hold_one()
        {
            // A signature that was not made by the reducer can carry any number in an own position. The report derives distances, speeds and corrections; it never prints a position.
            Sig a = new Sig();
            Sig b = new Sig();
            float[] others = _canary.OtherPositions.Take(3).ToArray();
            for (int i = 0; i < 10; i++)
            {
                a.Own(i * 100, others[0] + 0.3 * i, others[1], others[2], 3, 0, 0, seq: i);
                b.Own(i * 100, others[0] + 0.3 * i, others[1], others[2], 3, 0, 0, seq: i);
            }

            CompareResult r = Cmp.Run(a, b);
            Assert.That(CanaryTests.Findings(r.Report, _canary), Is.Empty);
        }
    }
}
