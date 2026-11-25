using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The upgrade guide holds a place for everything the compatibility table and the list of upgrade items say (docs/upgrading.md): a change adds a
    /// row to docs/compatibility.md and an item to docs/upgrading.md, and this test fails until the guide cites the row and links the item, so the guide
    /// from the previous major to this one cannot fall behind the details.
    ///
    /// The format it reads, as simply as it can be:
    ///  - a row of the table is a line that starts with "| N |" (N a number) in docs/compatibility.md;
    ///  - the guide is the two sections "## Upgrading from 0.9.45 to 10.0.0" and "## What 10.0.0 changes for a script" of docs/upgrading.md, each up to
    ///    the next line that starts with "## ";
    ///  - a row is cited by a link whose text is "row N" or "rows N, M, ..." and whose target is compatibility.md, for example [rows 12, 19](compatibility.md)
    ///    (a range written "12 to 19" is not read: list the numbers);
    ///  - an item is a heading that starts with "### " between "## 10.0.0: the items" and the next "## " (or the end of the page), and it is linked
    ///    when the guide holds a link to its anchor, "(#slug)", the slug made the way GitHub makes it (lower case, punctuation other than hyphen removed,
    ///    spaces to hyphens).
    /// What it does not do: check that a citation is at the right step or says the right thing; that is for a reader. If the page's format ever changes, change
    /// the constants here with it.
    /// </summary>
    [TestFixture]
    public sealed class UpgradeGuideCoverageTests
    {
        private const string FirstGuideSection = "## Upgrading from 0.9.45 to 10.0.0";
        private const string SecondGuideSection = "## What 10.0.0 changes for a script";
        private const string ItemsSection = "## 10.0.0: the items";

        private static readonly Regex RowStart = new Regex(@"^\| (\d+) \|", RegexOptions.Compiled);
        private static readonly Regex RowCitation = new Regex(@"\[rows? ([0-9, ]+)\]\(compatibility\.md[^)]*\)", RegexOptions.Compiled);
        private static readonly Regex AnchorLink = new Regex(@"\]\(#([^)\s]+)\)", RegexOptions.Compiled);

        private static string RepositoryRoot()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Halcyon.slnx")))
                dir = Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("no repository root (Halcyon.slnx) above the test's folder");
        }

        private static string[] Lines(params string[] path)
        {
            return File.ReadAllText(Path.Combine(new[] { RepositoryRoot() }.Concat(path).ToArray())).Replace("\r\n", "\n").Split('\n');
        }

        /// <summary>GitHub's anchor for a heading: lower case, everything but letters, digits, underscore, hyphen and space removed, spaces to hyphens.</summary>
        internal static string Slug(string heading)
        {
            string s = heading.Trim().ToLowerInvariant();
            s = Regex.Replace(s, @"[^\w\- ]", string.Empty);
            return s.Replace(' ', '-');
        }

        private static IEnumerable<string> Section(string[] page, string heading)
        {
            int start = Array.FindIndex(page, l => l.StartsWith(heading, StringComparison.Ordinal));
            Assert.That(start, Is.GreaterThanOrEqualTo(0), "docs/upgrading.md has no section '" + heading + "'");
            for (int i = start + 1; i < page.Length && !page[i].StartsWith("## ", StringComparison.Ordinal); i++)
                yield return page[i];
        }

        private static string[] Guide(string[] page)
        {
            return Section(page, FirstGuideSection).Concat(Section(page, SecondGuideSection)).ToArray();
        }

        private static List<int> CompatibilityRows()
        {
            return Lines("docs", "compatibility.md")
                .Select(l => RowStart.Match(l))
                .Where(m => m.Success)
                .Select(m => int.Parse(m.Groups[1].Value))
                .ToList();
        }

        /// <summary>The headings of the items of 10.0.0 (the "### " lines), outside code fences.</summary>
        private static List<string> ItemHeadings(string[] page)
        {
            var items = new List<string>();
            bool fence = false;
            foreach (string line in Section(page, ItemsSection))
            {
                if (line.StartsWith("```", StringComparison.Ordinal))
                    fence = !fence;
                if (!fence && line.StartsWith("### ", StringComparison.Ordinal))
                    items.Add(line.Substring(4));
            }

            return items;
        }

        [Test]
        public void EveryRowOfTheCompatibilityTableIsCitedInTheGuide()
        {
            List<int> rows = CompatibilityRows();
            Assert.That(rows.Count, Is.GreaterThan(90), "the table was read (96 rows when this test was written)");
            Assert.That(rows, Is.Unique.And.Ordered, "the rows are numbered once each, in order");

            string guide = string.Join("\n", Guide(Lines("docs", "upgrading.md")));
            var cited = new HashSet<int>();
            foreach (Match m in RowCitation.Matches(guide))
                foreach (string n in m.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    cited.Add(int.Parse(n));

            Assert.That(rows.Where(r => !cited.Contains(r)).ToList(), Is.Empty,
                "these rows of docs/compatibility.md are not cited in 'Upgrading from 0.9.45' or 'What 10.0.0 changes for a script' of docs/upgrading.md: "
                + "add a citation such as [row N](compatibility.md) at the step where the operator meets it");
            Assert.That(cited.Where(c => !rows.Contains(c)).ToList(), Is.Empty, "the guide cites a row that docs/compatibility.md does not have");
        }

        [Test]
        public void EveryItemOfTenZeroZeroIsLinkedFromTheGuide()
        {
            string[] page = Lines("docs", "upgrading.md");
            List<string> items = ItemHeadings(page);
            Assert.That(items.Count, Is.GreaterThan(50), "the items were read (83 when this test was written)");

            List<string> slugs = items.Select(Slug).ToList();
            Assert.That(slugs, Is.Unique, "two items with the same anchor: GitHub numbers the second, so a link to it would be wrong; reword one heading");

            string guide = string.Join("\n", Guide(page));
            var linked = new HashSet<string>(AnchorLink.Matches(guide).Select(m => m.Groups[1].Value));

            Assert.That(items.Where(h => !linked.Contains(Slug(h))).ToList(), Is.Empty,
                "these items of '10.0.0: the items' have no link from 'Upgrading from 0.9.45' or 'What 10.0.0 changes for a script': link each from the step where it matters");
        }

        [Test]
        public void EveryAnchorTheGuideLinksIsAHeadingOfThePage()
        {
            string[] page = Lines("docs", "upgrading.md");
            var headings = new HashSet<string>();
            bool fence = false;
            foreach (string line in page)
            {
                if (line.StartsWith("```", StringComparison.Ordinal))
                    fence = !fence;
                Match m = Regex.Match(line, @"^#{1,6} (.*)$");
                if (!fence && m.Success)
                    headings.Add(Slug(m.Groups[1].Value));
            }

            string guide = string.Join("\n", Guide(page));
            Assert.That(AnchorLink.Matches(guide).Select(m => m.Groups[1].Value).Distinct().Where(a => !headings.Contains(a)).ToList(), Is.Empty,
                "a link in the guide names a heading that is not on the page");
        }
    }
}
