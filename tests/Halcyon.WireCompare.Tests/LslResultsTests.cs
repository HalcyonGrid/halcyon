using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.WireCompare.Leap;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>Results naming, the helper's results file as the tool reads it, the helper's own comparison rules, and the comparison with a recorded fixture (brief 66 stage 3).</summary>
    [TestFixture]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public class LslResultsTests
    {
        private string _dir;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "lslres-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_dir, true);
        }

        private static readonly DateTime Day = new DateTime(2026, 11, 23);

        // ---- naming ----

        [TestCase("sl", "", "23-scale-2026-11-23")]
        [TestCase("sl", "-animated", "15-animesh-animated-2026-11-23")]
        [TestCase("sl-beta", "", "23-scale-2026-11-23-sl-beta")]
        [TestCase("halcyon", "", "23-scale-2026-11-23-halcyon")]
        public void A_results_stem_is_the_id_the_suffix_the_date_and_the_label_unless_it_is_second_life_proper(string label, string suffix, string expected)
        {
            string id = expected.StartsWith("15", StringComparison.Ordinal) ? "15-animesh" : "23-scale";
            Assert.That(LslResultNames.Stem(id, suffix, Day, label), Is.EqualTo(expected));
        }

        [Test]
        public void A_name_that_exists_gets_2_then_3_and_nothing_is_ever_replaced()
        {
            File.WriteAllText(Path.Combine(_dir, "a-2026-11-23.json"), "precious");
            string first = LslResultNames.Reserve(_dir, "a-2026-11-23", ".json", out string stem);
            Assert.That(first, Is.EqualTo("a-2026-11-23-2.json"));
            Assert.That(stem, Is.EqualTo("a-2026-11-23-2"));
            Assert.That(LslResultNames.Reserve(_dir, "a-2026-11-23", ".json", out _), Is.EqualTo("a-2026-11-23-3.json"));
            Assert.That(File.ReadAllText(Path.Combine(_dir, "a-2026-11-23.json")), Is.EqualTo("precious"));
            Assert.That(new FileInfo(Path.Combine(_dir, first)).Length, Is.Zero, "reserved empty and new");
        }

        [Test]
        public void A_link_planted_under_the_name_is_skipped_not_followed()
        {
            string target = Path.Combine(_dir, "target.txt");
            File.WriteAllText(target, "keep");
            File.CreateSymbolicLink(Path.Combine(_dir, "b-2026-11-23.json"), target);
            Assert.That(LslResultNames.Reserve(_dir, "b-2026-11-23", ".json", out _), Is.EqualTo("b-2026-11-23-2.json"));
            Assert.That(File.ReadAllText(target), Is.EqualTo("keep"));
            File.CreateSymbolicLink(Path.Combine(_dir, "dangling-2026-11-23.json"), Path.Combine(_dir, "nowhere"));
            Assert.That(LslResultNames.Reserve(_dir, "dangling-2026-11-23", ".json", out _), Is.EqualTo("dangling-2026-11-23-2.json"));
        }

        [Test]
        public void The_newest_second_life_results_exclude_a_beta_a_halcyon_and_another_suffix()
        {
            foreach (string name in new[] { "23-scale-2026-11-19.json", "23-scale-2026-11-20.json", "23-scale-2026-11-20-2.json", "23-scale-2026-11-22-halcyon.json", "23-scale-2026-11-22-sl-beta.json", "23-scale-plain-2026-11-23.json", "23-scale-2026-11-20.diff.json" })
                File.WriteAllText(Path.Combine(_dir, name), "{}");
            Assert.That(LslResultNames.NewestSecondLife(_dir, "23-scale", string.Empty), Is.EqualTo("23-scale-2026-11-20-2.json"));
            Assert.That(LslResultNames.NewestSecondLife(_dir, "23-scale", "-plain"), Is.EqualTo("23-scale-plain-2026-11-23.json"));
            Assert.That(LslResultNames.NewestSecondLife(_dir, "99-none", string.Empty), Is.Null);
        }

        // ---- the helper's results ----

        private static byte[] Results(string chat, params string[] caseFiles)
        {
            return Encoding.UTF8.GetBytes(LslCheckKit.ParseChat(chat, caseFiles));
        }

        [Test]
        public void The_results_file_is_read_into_coverage_the_self_test_and_the_known_answers()
        {
            using LslCheckKit kit = new LslCheckKit();
            string[] files =
            {
                Path.Combine(kit.Checks, "selftest-cases.txt"),
                Path.Combine(kit.Checks, "requests", "08-lsl-json", "cases-01.txt"),
                Path.Combine(kit.Checks, "requests", "08-lsl-json", "cases-02.txt"),
            };
            ParsedResults ok = ParsedResults.Read(Results(LslCheckKit.HarnessChat(), files), out string problem);
            Assert.That(problem, Is.Null);
            Assert.That(ok.Complete, Is.True);
            Assert.That(ok.Coverage, Is.EqualTo((3, 3)));
            Assert.That(ok.SelfTestRan && ok.SelfTestPassed, Is.True);
            Assert.That(ok.Known, Is.EqualTo((1, 1)));

            ParsedResults bad = ParsedResults.Read(Results(LslCheckKit.HarnessChat(selfTestOk: false, end: false), files), out _);
            Assert.That(bad.Complete, Is.False);
            Assert.That(bad.SelfTestPassed, Is.False);

            ParsedResults missing = ParsedResults.Read(Results("R|j-001|1/1|i:1\nE|1|1\n", files), out _);
            Assert.That(missing.Coverage, Is.EqualTo((1, 3)));
            Assert.That(missing.Missing, Is.EquivalentTo(new[] { "st-001", "j-002", "j-003" }));
            Assert.That(missing.SelfTestPassed, Is.False, "an answer that was never given is not a pass");
        }

        [TestCase("")]
        [TestCase("[1,2]")]
        [TestCase("{\"results\": 1, \"complete\": true}")]
        [TestCase("{\"results\": {\"a\": [[\"i\"]]}, \"complete\": true}")]
        [TestCase("{\"results\": {}, \"complete\": \"yes\"}")]
        [TestCase("not json")]
        public void A_results_file_that_is_not_the_helpers_is_refused(string json)
        {
            Assert.That(ParsedResults.Read(Encoding.UTF8.GetBytes(json), out string problem), Is.Null);
            Assert.That(problem, Is.Not.Null);
        }

        // ---- the helper's comparison rules ----

        [TestCase("f", "2.5", "f:2.500000")]
        [TestCase("f", "2.5000004", "f:2.500000")]
        [TestCase("v", "<1.00000, -2.00000, 0.50000>", "v:1.00000,-2.00000,0.50000")]
        [TestCase("v", "1,2,3", "v:1.00000,2.00000,3.00000")]
        [TestCase("r", "<0,0,0,1>", "r:0.00000,0.00000,0.00000,1.00000")]
        [TestCase("s", "a b", "s:a b")]
        [TestCase("f", "nan-ish", "f:nan-ish")]
        public void Floats_compare_to_six_decimals_vectors_and_rotations_to_five_and_the_rest_exactly(string kind, string value, string expected)
        {
            Assert.That(LslTokens.Normal(kind, value), Is.EqualTo(expected));
        }

        [Test]
        public void A_recorded_answer_is_split_into_tokens_with_strings_decoded_and_the_empty_answer_has_none()
        {
            Assert.That(LslTokens.Tokens("i:1|f:2.5|s:a%7Cb|v:1,2,3"), Is.EqualTo(new[] { "i:1", "f:2.500000", "s:a|b", "v:1.00000,2.00000,3.00000" }));
            Assert.That(LslTokens.Tokens(string.Empty), Is.Empty);
        }

        // ---- the fixture ----

        private static ParsedResults Parsed(string chat)
        {
            return ParsedResults.Read(Results(chat), out _);
        }

        [Test]
        public void The_comparison_says_same_changed_not_in_the_fixture_and_missing_now()
        {
            string fixture = "# header\nj-001|llX|s:a\ti:1\tMeasured\nj-002|llX|s:b\tf:2.5\tMeasured\nj-gone|llX|s:z\ti:9\tMeasured\n\n";
            ParsedResults now = Parsed("R|st-001|1/1|s:hello\nR|j-001|1/1|i:1\nR|j-002|1/1|f:2.6\nR|j-new|1/1|i:0\nE|3|1\n");
            FixtureComparison c = FixtureComparison.Compare(fixture, now);
            Assert.That(c.Same, Is.EqualTo(1));
            Assert.That(c.Changed.Single(), Is.EqualTo(("j-002", "f:2.500000", "f:2.600000")));
            Assert.That(c.NotInFixture, Is.EqualTo(new[] { "j-new" }));
            Assert.That(c.MissingNow, Is.EqualTo(new[] { "j-gone" }));
        }

        [Test]
        public void A_float_that_differs_only_after_the_sixth_decimal_is_the_same_as_recorded()
        {
            FixtureComparison c = FixtureComparison.Compare("a|op\tf:1.0\tMeasured\nb|op\tv:1,2,3\tMeasured\n", Parsed("R|a|1/1|f:1.0000001\nR|b|1/1|v:%3C1.000001%2C2%2C3%3E\nE|2|1\n"));
            Assert.That(c.Same, Is.EqualTo(2));
            Assert.That(c.Changed, Is.Empty);
        }

        [Test]
        public void The_profile_fixtures_raw_numbers_column_is_what_a_new_run_is_compared_with()
        {
            string fixture = "prof-before|llGetSPMaxMemory\ti:1\tMeasured\t0\nprof-seq|sequence|i:50\ti:1|i:1\tMeasured\t1 19186\nprof-restart|restart\ti:0\tMeasured\t0 19106\tf:1\twhy\n";
            FixtureComparison c = FixtureComparison.Compare(fixture, Parsed("R|prof-before|1/1|i:0\nR|prof-seq|1/1|i:1|i:19186\nR|prof-restart|1/1|i:0|i:19999\nE|3|1\n"));
            Assert.That(c.Same, Is.EqualTo(2));
            Assert.That(c.Changed.Single().id, Is.EqualTo("prof-restart"));
        }

        [Test]
        public void A_fixture_with_no_readable_line_gives_no_comparison()
        {
            Assert.That(FixtureComparison.Compare("# only comments\n\n", Parsed("E|0|0\n")), Is.Null);
        }
    }
}
