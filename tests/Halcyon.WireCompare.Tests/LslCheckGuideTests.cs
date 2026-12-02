using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Halcyon.WireCompare.Leap;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The guide's chapter "Running the Second Life LSL checks" held to the code (brief 66 stage 4): the commands and options it names exist, the codes and outcomes it lists are the code's, and it says what is verified and what is not.</summary>
    [TestFixture]
    public class LslCheckGuideTests
    {
        private static string Guide([CallerFilePath] string thisFile = "")
        {
            return File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile), "..", "..", "docs", "wire-comparison.md")));
        }

        private static string Chapter()
        {
            string guide = Guide();
            int start = guide.IndexOf("## Running the Second Life LSL checks", StringComparison.Ordinal);
            int end = guide.IndexOf("## The attended-only rule", StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThan(0));
            Assert.That(end, Is.GreaterThan(start));
            return guide.Substring(start, end - start);
        }

        private static string Usage()
        {
            StringWriter o = new StringWriter();
            Program.Run(new[] { "--help" }, o, new StringWriter());
            return o.ToString();
        }

        [Test]
        public void The_chapter_names_every_option_the_command_has_and_the_command_line_the_usage_has()
        {
            string chapter = Chapter();
            foreach (string said in new[] { "--grid", "--checks-dir", "--results-dir", "--dir", "--bundle-only", "--no-register", "--no-compare", "--resume", "--python", "HALCYON_SL_CHECKS", "HALCYON_WIRE_VIEWER", "sl-beta", "/wire check", "/wire stop", "lsl-check list", "lsl-check new", "lsl-check.state.json", "check.json", "`Halcyon LSL checks`", "~/.config/halcyon-wire/grids" })
                Assert.That(chapter, Does.Contain(said), said);
            foreach (string line in Usage().Split('\n').Where(l => l.StartsWith("  halcyon-wire lsl-check", StringComparison.Ordinal)))
                Assert.That(Regex.Replace(chapter, @"\s+", " "), Does.Contain(Regex.Replace(line.Trim().Replace("halcyon-wire lsl-check", "halcyon-wire lsl-check"), @"\s+", " ")), line);
        }

        [Test]
        public void The_chapter_says_what_the_code_does_with_a_sentence_it_does_not_know_and_with_an_empty_one()
        {
            Assert.That(HarnessCodes.CodeOf("a sentence no patch has ever said"), Is.EqualTo("refused"));
            Assert.That(HarnessCodes.CodeOf(string.Empty), Is.EqualTo("other"));
            string chapter = Regex.Replace(Chapter(), @"\s+", " ");
            Assert.That(chapter, Does.Contain("A sentence the driver does not know (a newer patch, or words around one of its own) is `refused`"));
            Assert.That(chapter, Does.Contain("`other` is only the code of an error with no words at all"));
        }

        [Test]
        public void The_chapter_lists_the_codes_and_the_outcomes_of_the_code_and_the_exit_codes()
        {
            string chapter = Chapter();
            foreach (string code in HarnessCodes.All)
                Assert.That(chapter, Does.Contain("`" + code + "`"), code);
            foreach (string outcome in CheckLogSchema.Outcomes)
                Assert.That(chapter, Does.Contain("`" + outcome + "`"), outcome);
            foreach (string said in new[] { "**Exit codes:** 0 ", "1 otherwise", "2 a bad command line", "3 refused", "4 nothing started" })
                Assert.That(chapter, Does.Contain(said), said);
            foreach (string op in new[] { "harness_status", "harness_rez", "harness_put", "harness_touch", "harness_chat", "harness_remove" })
                Assert.That(chapter, Does.Contain("`" + op + "`"), op);
        }

        [Test]
        public void The_chapter_says_the_put_retry_rule_the_reason_field_and_what_the_summary_says_of_a_run_that_ended_short()
        {
            string chapter = Regex.Replace(Chapter(), @"\s+", " ");
            foreach (string said in new[]
            {
                "A put answered `too soon` is not a refusal", "about 1.2 seconds", "at most ten sends or 20 seconds", "never counts toward the stop after two refused puts", "at least 1.1 seconds",
                "and a `reason`: null, or one code of the closed set above", "a log of an older driver has no `reason`",
                "`fault (too-soon)`", "`kit-folder-missing`", "`the viewer dropped N lines (its chat cap)`", "`no line for <stall_seconds> s after the last one`", "`<n> lines`", "at most 500 lines a second an object", "at most 500 a second an object",
            })
                Assert.That(chapter, Does.Contain(said), said);
            Assert.That(chapter, Does.Not.Contain("at most 20 a second"));
        }

        [Test]
        public void The_put_retry_bounds_of_the_runner_are_the_ones_the_chapter_gives()
        {
            CheckTimings t = new CheckTimings();
            Assert.That(t.PutTooSoonInterval, Is.EqualTo(TimeSpan.FromMilliseconds(1200)));
            Assert.That(t.PutTooSoonTries, Is.EqualTo(10));
            Assert.That(t.PutTooSoonLimit, Is.EqualTo(TimeSpan.FromSeconds(20)));
            Assert.That(t.PutSpacing, Is.EqualTo(TimeSpan.FromMilliseconds(1100)));
        }

        [Test]
        public void The_chapter_says_what_is_verified_what_is_not_and_that_there_is_no_unattended_start()
        {
            string chapter = Chapter();
            foreach (string said in new[] { "What is verified, and what is not", "Not verified, because nobody has built or run it", "fake viewer", "rebuilt from the patch's current tip", "The first run on Second Life is yours", "beta grid first", "never types into the viewer", "there is no `--unattended`", "(it is refused, exit 3)" })
                Assert.That(chapter, Does.Contain(said), said);
            Assert.That(Usage(), Does.Not.Contain("lsl-check --unattended"));
            string guide = Guide();
            Assert.That(guide, Does.Contain("A rez, a put into an object's contents and a touch are done by the driver only inside a check you started"));
            Assert.That(guide, Does.Contain("**Not used, on purpose:**"));
            Assert.That(guide, Does.Contain("only through the patch's six `harness_` operations"));
        }

        [Test]
        public void The_usage_says_the_tool_never_logs_in_and_there_is_no_unattended_mode_for_checks()
        {
            string usage = Usage();
            Assert.That(usage, Does.Contain("halcyon-wire lsl-check"));
            Assert.That(usage, Does.Contain("never logs in and never types into the viewer"));
            Assert.That(Regex.IsMatch(usage, @"no\s+unattended mode"), Is.True);
        }
    }
}
