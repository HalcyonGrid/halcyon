using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Halcyon.WireCompare.Compare;
using Halcyon.WireCompare.Kit;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The guide's comparison chapters (docs/wire-comparison.md, brief 51 stage B) are held to the code: the table of thresholds, the table of steps and the catalogue are the code's own, and the guide says what
    /// the comparer promises (the verdicts, the exit codes, what is not comparable, that a report holds no more than its signatures, that runs on Second Life are attended).
    /// </summary>
    [TestFixture]
    public class CompareGuideTests
    {
        private static string Guide([CallerFilePath] string thisFile = "")
        {
            return File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile), "..", "..", "docs", "wire-comparison.md")));
        }

        private static string Repo(string relative, [CallerFilePath] string thisFile = "")
        {
            return File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile), "..", "..", relative)));
        }

        /// <summary>The rows of the markdown table that follows the header line: each row's cells, trimmed, the first cell without its backticks.</summary>
        private static List<string[]> Rows(string header)
        {
            string[] lines = Guide().Split('\n');
            int at = Array.FindIndex(lines, l => l.TrimEnd() == header);
            Assert.That(at, Is.GreaterThanOrEqualTo(0), "the guide has the table headed " + header);
            List<string[]> rows = new List<string[]>();
            for (int i = at + 2; i < lines.Length && lines[i].StartsWith("| `", StringComparison.Ordinal); i++)
            {
                string[] cells = lines[i].Trim().Trim('|').Split('|', StringSplitOptions.TrimEntries);
                cells[0] = cells[0].Trim('`');
                rows.Add(cells);
            }

            return rows;
        }

        /// <summary>Prints the tables the guide holds, from the code, so that a change of a threshold or a step is pasted in rather than typed. Run it by name.</summary>
        [Test]
        [Explicit("prints the guide's generated tables")]
        public void Print_the_tables_for_the_guide()
        {
            StringBuilder b = new StringBuilder();
            b.AppendLine("| Threshold | Value | Reason |");
            b.AppendLine("| --- | --- | --- |");
            foreach (ThresholdRow r in Thresholds.Table)
                b.AppendLine("| `" + r.Name + "` | " + r.Value + " | " + r.Reason + " |");
            b.AppendLine();
            b.AppendLine("| Step | Arguments | Needs the viewer patch | What it does |");
            b.AppendLine("| --- | --- | --- | --- |");
            foreach (StepInfo s in ScenarioKit.Steps)
                b.AppendLine("| `" + s.Op + "` | " + s.Arguments + " | " + (s.NeedsPatch ? "yes" : "no") + " | " + s.Meaning + " |");
            b.AppendLine();
            b.AppendLine("| Scenario | Seconds | Cache | Second avatar | Leaves the test space | Course |");
            b.AppendLine("| --- | --- | --- | --- | --- | --- |");
            foreach (ScenarioFile s in ScenarioKit.All)
                b.AppendLine("| `" + s.Name + "` | " + s.DurationSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " | " + s.Cache + " | " + (s.SecondAvatar ? "yes" : "no") + " | " + (s.LeavesTestSpace ? "yes" : "no")
                    + " | " + (s.Course.Count == 0 ? "none" : string.Join(", ", s.Course)) + " |");
            string path = Environment.GetEnvironmentVariable("HALCYON_GUIDE_TABLES");
            if (!string.IsNullOrEmpty(path))
                File.WriteAllText(path, b.ToString());
            TestContext.Out.WriteLine(b.ToString());
        }

        [Test]
        public void The_guides_table_of_thresholds_is_the_codes_with_its_reasons()
        {
            List<string[]> rows = Rows("| Threshold | Value | Reason |");
            Assert.That(rows.Select(r => r[0]), Is.EqualTo(Thresholds.Table.Select(t => t.Name)), "the same thresholds in the same order");
            foreach (string[] row in rows)
            {
                ThresholdRow coded = Thresholds.Table.Single(t => t.Name == row[0]);
                Assert.That(row[1], Is.EqualTo(coded.Value), row[0]);
                Assert.That(row[2], Is.EqualTo(coded.Reason), row[0]);
            }
        }

        [Test]
        public void The_guides_table_of_steps_is_the_codes()
        {
            List<string[]> rows = Rows("| Step | Arguments | Needs the viewer patch | What it does |");
            Assert.That(rows.Select(r => r[0]), Is.EqualTo(ScenarioKit.Steps.Select(s => s.Op)));
            foreach (string[] row in rows)
            {
                StepInfo coded = ScenarioKit.Steps.Single(s => s.Op == row[0]);
                Assert.That(row[1], Is.EqualTo(coded.Arguments), row[0]);
                Assert.That(row[2], Is.EqualTo(coded.NeedsPatch ? "yes" : "no"), row[0]);
                Assert.That(row[3], Is.EqualTo(coded.Meaning), row[0]);
            }
        }

        [Test]
        public void The_guides_catalogue_is_the_kits()
        {
            List<string[]> rows = Rows("| Scenario | Seconds | Cache | Second avatar | Leaves the test space | Course |");
            Assert.That(rows.Select(r => r[0]).OrderBy(n => n, StringComparer.Ordinal), Is.EqualTo(ScenarioKit.All.Select(s => s.Name).OrderBy(n => n, StringComparer.Ordinal)));
            foreach (string[] row in rows)
            {
                ScenarioFile s = ScenarioKit.Find(row[0]);
                Assert.That(row[1], Is.EqualTo(s.DurationSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture)), row[0]);
                Assert.That(row[2], Is.EqualTo(s.Cache), row[0]);
                Assert.That(row[3], Is.EqualTo(s.SecondAvatar ? "yes" : "no"), row[0]);
                Assert.That(row[4], Is.EqualTo(s.LeavesTestSpace ? "yes" : "no"), row[0]);
                Assert.That(row[5], Is.EqualTo(s.Course.Count == 0 ? "none" : string.Join(", ", s.Course)), row[0]);
            }
        }

        [Test]
        public void The_guide_says_how_to_run_a_comparison_and_what_the_verdicts_and_exit_codes_are()
        {
            string guide = Guide();
            foreach (string said in new[]
            {
                "halcyon-wire compare", "mise run wire -- compare", "--scenario", "-o", "## Comparing two runs", "## The verdicts", "## The thresholds", "same", "tolerable difference", "not comparable",
                "Exit code 0", "Exit code 1", "Exit code 2", "Round trip", "closed signatures", "reads the content of no file but the two", "A `.git` anywhere above the folder makes it a work tree", "hard link to an input is not detected", "resolves the symbolic links", "the viewer builds differ", "7.2.5", "7.3.0", "calibration",
                "phases", "(run)", "marker", "scenario list", "scenario show", "/7041 mark", "/wire next", "hand", "Sequence", "Timing", "Own avatar", "Input", "Reliability", "Shape", "not comparable",
                "ownorigin", "origin", "share-safe", "time resolution", "extrapolation", "dt = (t1 - t0)", "unrecognised",
            })
                Assert.That(guide, Does.Contain(said), said);
        }

        [Test]
        public void The_guide_states_the_privacy_of_a_report_and_the_attended_only_rule()
        {
            string guide = Guide();
            foreach (string said in new[]
            {
                "no more than the two signatures hold", "A report is not shared more freely than its signatures", "attended", "no unattended Second Life", "Halcyon test accounts", "private", "never a capture",
                "the owner logs in", "a hostile signature", "canary",
            })
                Assert.That(guide, Does.Contain(said), said);
        }

        [Test]
        public void The_guide_says_both_signatures_must_be_reduced_before_a_report_is_shared_and_that_the_report_says_so()
        {
            string guide = Guide();
            foreach (string said in new[]
            {
                "as sensitive as its most detailed one", "Both signatures must be reduced with `--share-safe` and with `--time-resolution 10`", "must not be shared", "this report is not safe to share: <why>",
                "ShareTimeResolutionMs", "mislabelled", "is the reducer's word", "The marker line is public chat", "a script within chat range that listens on 7041 hears it", "a key twice", "begins with `/`",
                "never declares less than its steps can reach",
            })
                Assert.That(guide, Does.Contain(said), said);
            Assert.That(Rows("| Threshold | Value | Reason |").Select(r => r[0]), Does.Contain("ShareTimeResolutionMs"));
        }

        [Test]
        public void The_guide_names_the_course_the_test_space_and_what_the_driver_must_do_for_the_steps_it_cannot_make()
        {
            string guide = Guide();
            foreach (string said in new[]
            {
                "The test space", "10 m", "wall", "seat", "ramp", "rezzed for the run and deleted after", "describe", "teleport", "no chat", "FSTest", "version 1", "region_seq", "record",
                "viewer patch", "listen", "notify", "stop", "jump", "fly",
            })
                Assert.That(guide, Does.Contain(said), said);
        }

        [Test]
        public void The_guide_and_the_agents_row_name_the_comparer_and_still_say_what_is_not_built()
        {
            string guide = Guide();
            Assert.That(guide, Does.Contain("The comparer compares only what both signatures hold"));
            Assert.That(guide, Does.Contain("viewer"));
            Assert.That(guide, Does.Not.Contain("The comparer (`compare`: per-scenario"), "the old 'not built yet' paragraph is replaced");
            string agents = Repo("AGENTS.md");
            Assert.That(agents, Does.Contain("`compare A.jsonl B.jsonl"));
            Assert.That(agents, Does.Contain("scenario kit"));
        }

        [Test]
        public void The_guide_cites_no_sibling_repository_no_handoff_path_and_no_viewer_tree_and_never_names_the_toolkit()
        {
            string guide = Guide();
            foreach (string forbidden in new[] { "halcyon-modernization", "handoff/", "phoenix-firestorm", "Anaximander", "viewers/", "STATUS.md", "SL-CHECKS" })
                Assert.That(guide, Does.Not.Contain(forbidden), forbidden);
            Assert.That(Regex.IsMatch(guide, "my-?world", RegexOptions.IgnoreCase), Is.False);
            foreach (string file in Directory.GetFiles(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Source()), "..", "..", "tools", "Halcyon.WireCompare", "scenarios")), "*.json"))
            {
                string text = File.ReadAllText(file);
                Assert.That(Regex.IsMatch(text, "my-?world", RegexOptions.IgnoreCase), Is.False, file);
                foreach (string forbidden in new[] { "halcyon-modernization", "handoff", "phoenix-firestorm" })
                    Assert.That(text, Does.Not.Contain(forbidden), file);
            }
        }

        private static string Source([CallerFilePath] string thisFile = "")
        {
            return thisFile;
        }

        [Test]
        public void The_guide_makes_no_claim_the_comparer_cannot_keep()
        {
            string guide = Guide();
            foreach (string claim in new[] { "by construction", "keeps none of", "holds no secret", "cannot leak", "anonymous report" })
                Assert.That(guide, Does.Not.Contain(claim), claim);
        }
    }
}
