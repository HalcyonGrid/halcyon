using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;

namespace Halcyon.Repository.Tests
{
    /// <summary>
    /// The guard of ADR 0039: "InWorldz" and "OpenSim", in any case, appear in a tracked file only on a line that
    /// eng/legacy-names.allow covers. It reads that one file and the tracked files; nothing else.
    /// <para>
    /// <b>Report mode</b> (<see cref="Strict"/> false, brief 46 stage A to C): the repository test counts what is not covered, writes the
    /// list to artifacts/legacy-names-report.txt and passes, so the renames of stages B to D can land one by one. It becomes strict
    /// at the end of stage D, by changing the constant (or at any time with HALCYON_LEGACY_NAMES=strict in the environment).
    /// The tests of the guard itself and of the allow-list's shape always run strict.
    /// </para>
    /// </summary>
    [TestFixture]
    public class LegacyNamesGuardTests
    {
        /// <summary>False until the end of stage D: the repository test reports and passes.</summary>
        private const bool Strict = false;

        private static bool IsStrict
        {
            get { return Strict || string.Equals(Environment.GetEnvironmentVariable("HALCYON_LEGACY_NAMES"), "strict", StringComparison.OrdinalIgnoreCase); }
        }

        private static string Root
        {
            get { return LegacyNames.FindRoot(TestContext.CurrentContext.TestDirectory); }
        }

        private static AllowList LoadAllowList(string root, List<string> errors)
        {
            return AllowList.Parse(File.ReadAllText(Path.Combine(root, "eng", "legacy-names.allow")), errors);
        }

        // ---- the repository ----

        [Test]
        public void TheAllowListIsWellFormed()
        {
            List<string> errors = new List<string>();
            AllowList allow = LoadAllowList(Root, errors);

            Assert.That(errors, Is.Empty, "eng/legacy-names.allow: " + string.Join("; ", errors));
            Assert.That(allow.Entries, Is.Not.Empty);
        }

        [Test]
        public void TheRepositoryNamesTheOldProjectsOnlyWhereTheAllowListSaysSo()
        {
            string root = Root;
            List<string> errors = new List<string>();
            AllowList allow = LoadAllowList(root, errors);
            List<string> paths = LegacyNames.TrackedPaths(root);
            if (paths == null)
            {
                Assert.Inconclusive("git could not list the tracked files");
            }

            List<Hit> lines = LegacyNames.UncoveredLines(LegacyNames.ReadFiles(root, paths), allow);
            List<Hit> pathHits = LegacyNames.UncoveredPaths(paths, allow);

            StringBuilder report = new StringBuilder();
            report.AppendLine(lines.Count + " lines in " + lines.Select(h => h.Path).Distinct().Count() + " files, and " + pathHits.Count + " paths, name an old product and are not covered by eng/legacy-names.allow.");
            foreach (IGrouping<string, Hit> group in lines.GroupBy(h => TopLevel(h.Path)).OrderByDescending(g => g.Count()))
            {
                report.AppendLine("  " + group.Count().ToString().PadLeft(6) + "  " + group.Key);
            }

            string reportPath = Path.Combine(root, "artifacts", "legacy-names-report.txt");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(reportPath));
                File.WriteAllText(reportPath, report + Environment.NewLine + string.Join(Environment.NewLine, pathHits.Select(h => h.Path)) + Environment.NewLine + string.Join(Environment.NewLine, lines.Select(h => h.ToString())) + Environment.NewLine);
            }
            catch (IOException)
            {
                // The report file is a convenience; the count in the test output is the report.
            }

            TestContext.Out.WriteLine(report.ToString());
            TestContext.Out.WriteLine("The full list is in " + reportPath);

            if (IsStrict)
            {
                Assert.That(lines.Take(40).Select(h => h.ToString()), Is.Empty, report.ToString());
                Assert.That(pathHits.Take(40).Select(h => h.Path), Is.Empty, "paths that name an old product");
                Assert.That(allow.Entries.Where(e => e.Uses == 0).Select(e => e.ToString()), Is.Empty, "allow-list entries that cover nothing (stale)");
            }
            else
            {
                int stale = allow.Entries.Count(e => e.Uses == 0);
                TestContext.Out.WriteLine("Report mode: " + lines.Count + " uncovered lines, " + pathHits.Count + " uncovered paths, " + stale + " allow-list entries that cover nothing.");
            }
        }

        private static string TopLevel(string path)
        {
            int slash = path.IndexOf('/');
            return slash < 0 ? "(root files)" : path.Substring(0, slash) + "/";
        }

        // ---- the guard itself, always strict ----

        private static AllowList Allow(string text)
        {
            List<string> errors = new List<string>();
            AllowList list = AllowList.Parse(text, errors);
            Assert.That(errors, Is.Empty);
            return list;
        }

        private static SourceFile Source(string path, string text)
        {
            return new SourceFile { Path = path, Text = text };
        }

        private const string Header = "**   | (?i)copyright | K1 | a copyright line\n"
            + "**   | (?i)neither the name of the OpenSim | K1 | the BSD clause\n"
            + "docs/adr/** | .* | K2 | accepted records are not rewritten\n"
            + "README.md | fork of OpenSimulator | K2 | the history paragraph\n";

        [Test]
        public void AStrayOldNameInACodeFileFails()
        {
            List<Hit> hits = LegacyNames.UncoveredLines(new[] { Source("src/A.cs", "class A\n{\n    // see OpenSim for details\n}\n") }, Allow(Header));

            Assert.That(hits.Select(h => h.ToString()), Is.EqualTo(new[] { "src/A.cs:3:     // see OpenSim for details" }));
        }

        [Test]
        public void TheMatchIgnoresCase()
        {
            List<Hit> hits = LegacyNames.UncoveredLines(new[] { Source("a.txt", "inworldz\nINWORLDZ\nopensimulator\nOpenSim2") }, Allow(Header));

            Assert.That(hits.Count, Is.EqualTo(4));
        }

        [Test]
        public void ALicenceHeaderPasses()
        {
            string header = "/*\n * Copyright (c) Contributors, http://opensimulator.org/\n * Copyright (c) InWorldz Halcyon Developers\n"
                + " *     * Neither the name of the OpenSim Project nor the\n */\nnamespace X { }\n";

            Assert.That(LegacyNames.UncoveredLines(new[] { Source("src/B.cs", header) }, Allow(Header)), Is.Empty);
        }

        [Test]
        public void AnAllowListedLinePassesAndItsNeighbourDoesNot()
        {
            SourceFile readme = Source("README.md", "It began as a fork of OpenSimulator 0.6.5\nand OpenSimulator is mentioned again here\n");

            List<Hit> hits = LegacyNames.UncoveredLines(new[] { readme }, Allow(Header));

            Assert.That(hits.Select(h => h.Line), Is.EqualTo(new[] { 2 }));
        }

        [Test]
        public void AnEntryCoversOnlyThePathItNames()
        {
            List<Hit> hits = LegacyNames.UncoveredLines(new[] { Source("docs/other.md", "It began as a fork of OpenSimulator") }, Allow(Header));

            Assert.That(hits.Count, Is.EqualTo(1));
        }

        [Test]
        public void AnAdrDirectoryIsExemptByPath()
        {
            SourceFile adr = Source("docs/adr/0001-fork-from-opensimulator-0-6-5.md", "# Fork from OpenSimulator\nInWorldz ran it\n");

            Assert.That(LegacyNames.UncoveredLines(new[] { adr }, Allow(Header)), Is.Empty);
            Assert.That(LegacyNames.UncoveredPaths(new[] { adr.Path }, Allow(Header)), Is.Empty);
        }

        [Test]
        public void APathThatNamesAnOldProductFailsUnlessAWholePathEntryCoversIt()
        {
            AllowList allow = Allow(Header);

            Assert.That(LegacyNames.UncoveredPaths(new[] { "OpenSim/Framework/AssetBase.cs", "docs/phlox/adr/x.md" }, allow).Select(h => h.Path), Is.EqualTo(new[] { "OpenSim/Framework/AssetBase.cs" }));

            // A copyright pattern does not cover a path: only ".*" does.
            Assert.That(LegacyNames.UncoveredPaths(new[] { "InWorldz/Chattel/LICENSE" }, allow).Count, Is.EqualTo(1));
        }

        [Test]
        public void ABinaryFileIsNotRead()
        {
            Assert.That(LegacyNames.UncoveredLines(new[] { Source("bin/x.jp2", null) }, Allow(Header)), Is.Empty);
        }

        [Test]
        public void LineEndingsDoNotMatter()
        {
            List<Hit> hits = LegacyNames.UncoveredLines(new[] { Source("a.txt", "a\r\nOpenSim\r\nb\r\n") }, Allow(Header));

            Assert.That(hits.Select(h => h.Text), Is.EqualTo(new[] { "OpenSim" }));
        }

        [Test]
        public void AnEntryThatCoversNothingIsReportedAsUnused()
        {
            AllowList allow = Allow(Header);

            LegacyNames.UncoveredLines(new[] { Source("README.md", "fork of OpenSimulator") }, allow);

            Assert.That(allow.Entries.Where(e => e.Uses == 0).Select(e => e.Category + " " + e.Glob), Is.EquivalentTo(new[] { "K1 **", "K1 **", "K2 docs/adr/**" }));
        }

        [TestCase("a | b | K1", "4 fields")]
        public void AMalformedEntryIsAnError(string text, string expected)
        {
            List<string> errors = new List<string>();
            AllowList.Parse(text, errors);

            Assert.That(errors.Single(), Does.Contain(expected));
        }

        [Test]
        public void AnEntryNeedsACategoryFromK1ToK5AndAReason()
        {
            List<string> errors = new List<string>();
            AllowList.Parse("a.md | x | K9 | a reason that is long enough\nb.md | y | K2 | no\nc.md | [ | K2 | a reason that is long enough\n", errors);

            Assert.That(errors.Count, Is.EqualTo(3));
            Assert.That(errors[0], Does.Contain("K1 to K5"));
            Assert.That(errors[1], Does.Contain("reason"));
            Assert.That(errors[2], Does.Contain("regular expression"));
        }

        [Test]
        public void CommentsAndBlankLinesAreIgnored()
        {
            Assert.That(Allow("# a comment\n\n   \n# | another | K1 | not an entry\n" + Header).Entries.Count, Is.EqualTo(4));
        }

        [Test]
        public void AGlobMeansWhatTheFileSays()
        {
            AllowList allow = Allow("docs/*/adr/** | .* | K2 | the series\ndatabase/*.sql | .* | K2 | the dumps\n");

            Assert.That(allow.CoversPath("docs/phlox/adr/0001-x.md"), Is.True);
            Assert.That(allow.CoversPath("docs/adr/0001-x.md"), Is.False, "docs/adr is not docs/*/adr");
            Assert.That(allow.CoversPath("docs/a/b/adr/x.md"), Is.False, "a single star stops at a slash");
            Assert.That(allow.CoversPath("database/halcyon-core-base.sql"), Is.True);
            Assert.That(allow.CoversPath("database/upgrades/core/0001.sql"), Is.False);
        }

        [Test]
        public void ThePipeOfAnAlternationIsNotASeparator()
        {
            AllowList allow = Allow("a.md | (?i)firestorm(?:'s)?[ ,(]+(?:its |the )?x|y | K3 | a viewer's name\n");

            Assert.That(allow.Entries.Count, Is.EqualTo(1));
            Assert.That(allow.CoversLine("a.md", "Firestorm's xyz"), Is.True);
        }
    }
}
