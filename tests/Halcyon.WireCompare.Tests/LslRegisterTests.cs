using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.WireCompare.Leap;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The register edit (brief 66): two cells of one row change and every other byte of the file stays. The register is a fake in the real one's form (a bar inside a code span among the rows).</summary>
    [TestFixture]
    public class LslRegisterTests
    {
        private static readonly string Text = LslCheckKit.Register();
        private const string Request = "../checks/requests/08-lsl-json/";

        [Test]
        public void The_rows_are_read_with_a_bar_inside_a_code_span_staying_in_its_cell()
        {
            IReadOnlyList<RegisterRow> rows = LslRegister.Rows(Text, out string problem);
            Assert.That(problem, Is.Null);
            Assert.That(rows, Has.Count.EqualTo(4));
            Assert.That(rows[1].Request, Is.EqualTo("../checks/requests/63-lsl-gap/"));
            Assert.That(rows[1].Check, Does.Contain("`G|`"));
            Assert.That(rows[0].IsRequested, Is.True);
            Assert.That(rows[2].IsRequested, Is.False);
            Assert.That(rows[2].Results, Is.EqualTo("`52-old.md`"));
        }

        [Test]
        public void Marking_changes_the_status_and_results_cells_of_one_row_and_nothing_else()
        {
            string marked = LslRegister.Mark(Text, Request, "**Run** (2026-11-23, halcyon-wire lsl-check): 3/3 cases", new[] { "08-lsl-json-2026-11-23.json" }, out string problem);
            Assert.That(problem, Is.Null);
            string[] before = Text.Split('\n');
            string[] after = marked.Split('\n');
            Assert.That(after, Has.Length.EqualTo(before.Length));
            int changed = 0;
            for (int i = 0; i < before.Length; i++)
            {
                if (before[i] != after[i])
                {
                    changed++;
                    Assert.That(before[i], Does.Contain(Request));
                }
            }

            Assert.That(changed, Is.EqualTo(1));
            string line = after.Single(l => l.Contains(Request));
            Assert.That(line, Is.EqualTo("| JSON functions | 08 | function cases | `json` | `../checks/requests/08-lsl-json/` | **Run** (2026-11-23, halcyon-wire lsl-check): 3/3 cases; before: **Requested** (2026-11-22): 925 cases | `08-lsl-json-2026-11-23.json` | ADR 1 |"));
        }

        [Test]
        public void Results_names_are_appended_to_what_is_there_comma_separated()
        {
            string marked = LslRegister.Mark(Text, "../checks/requests/52-object-limits/", "**Run** x", new[] { "a.json", "b.json" }, out _);
            Assert.That(marked, Does.Contain("| `52-old.md`, `a.json`, `b.json` |"));
            Assert.That(marked, Does.Contain("**Run** x; before: **Run** (2026-11-19), partly open |"));
        }

        [Test]
        public void A_row_that_is_not_found_two_matching_rows_and_a_table_that_does_not_parse_change_nothing()
        {
            Assert.That(LslRegister.Mark(Text, "../checks/requests/99-none/", "x", new[] { "a" }, out string problem), Is.Null);
            Assert.That(problem, Does.Contain("No row"));

            string twice = Text.Replace("| Manual only | 20 | procedure | | `../checks/requests/20-manual-only/`", "| Manual only | 20 | procedure | | `" + Request + "`");
            Assert.That(LslRegister.Mark(twice, Request, "x", new[] { "a" }, out problem), Is.Null);
            Assert.That(problem, Does.Contain("More than one"));

            Assert.That(LslRegister.Mark("# no table here\n", Request, "x", new[] { "a" }, out problem), Is.Null);
            Assert.That(problem, Does.Contain("no table"));
            Assert.That(LslRegister.Mark(Text.Replace("| Status |", "| Condition |"), Request, "x", new[] { "a" }, out problem), Is.Null);

            string shortRow = Text.Replace("| JSON functions | 08 | function cases | `json` |", "| JSON functions | 08 | function cases |");
            Assert.That(LslRegister.Mark(shortRow, Request, "x", new[] { "a" }, out problem), Is.Null);
            Assert.That(problem, Does.Contain("eight cells"));
        }

        [Test]
        public void A_bar_in_the_new_text_cannot_make_another_cell_and_line_ends_stay_as_they_were()
        {
            string marked = LslRegister.Mark(Text.Replace("\n", "\r\n"), Request, "**Run** a|b\nc", new[] { "x|y.json" }, out _);
            Assert.That(marked, Does.Contain("**Run** a/b c; before:"));
            Assert.That(marked, Does.Contain("`x/y.json`"));
            Assert.That(marked.Replace("\r\n", "\n").Split('\n').Length, Is.EqualTo(Text.Split('\n').Length));
            Assert.That(marked.Split('\n').Where(l => l.Length > 0).All(l => l.EndsWith("\r", StringComparison.Ordinal)), Is.True, "every line kept its CRLF");
        }

        [Test]
        public void A_status_with_nothing_in_it_gets_no_before_clause_and_an_empty_results_cell_gets_the_names_alone()
        {
            string text = Text.Replace("**Requested** (2026-11-22): 925 cases |", "|");
            string marked = LslRegister.Mark(text, Request, "**Run** z", new[] { "n.json" }, out _);
            Assert.That(marked, Does.Contain("| **Run** z | `n.json` |"));
            Assert.That(marked, Does.Not.Contain("before: |"));
        }
    }
}
