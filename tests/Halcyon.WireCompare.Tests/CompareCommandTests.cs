using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Halcyon.WireCompare.Compare;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The <c>compare</c> verb: arguments, exit codes (0 same or tolerable, 1 differences, 2 refusal), the private output file, and that it reads the two named files and nothing else.</summary>
    [TestFixture]
    public class CompareCommandTests
    {
        private string _dir;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "wire-compare-" + Path.GetRandomFileName());
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_dir, true);
        }

        private (int code, string output, string error) Run(params string[] args)
        {
            StringWriter o = new StringWriter();
            StringWriter e = new StringWriter();
            int code = Program.Run(args, o, e);
            return (code, o.ToString(), e.ToString());
        }

        private string Write(string name, Sig sig)
        {
            string path = Path.Combine(_dir, name);
            File.WriteAllText(path, sig.Text());
            return path;
        }

        [Test]
        public void Two_equal_signatures_exit_zero_and_print_the_report()
        {
            string a = Write("a.jsonl", ComparerTests.Walk());
            string b = Write("b.jsonl", ComparerTests.Walk());
            var (code, o, e) = Run("compare", a, b);
            Assert.That(code, Is.Zero, e);
            Assert.That(o, Does.Contain("Verdict: same"));
        }

        [Test]
        public void A_difference_exits_one_and_a_refusal_exits_two()
        {
            string a = Write("a.jsonl", ComparerTests.Walk());
            string b = Write("b.jsonl", ComparerTests.Walk().Stream("in", "ChatFromSimulator", 12, 1000, 100, 70));
            Assert.That(Run("compare", a, b).code, Is.EqualTo(1));
            string old = Path.Combine(_dir, "old.jsonl");
            File.WriteAllText(old, new Sig { Schema = 2 }.Text());
            var (code, o, e) = Run("compare", a, old);
            Assert.That(code, Is.EqualTo(2));
            Assert.That(e, Does.Contain("schema"));
            Assert.That(o, Is.Empty);
        }

        [Test]
        public void The_arguments_are_checked()
        {
            string a = Write("a.jsonl", ComparerTests.Walk());
            Assert.That(Run("compare", a).code, Is.EqualTo(2), "two signatures are needed");
            Assert.That(Run("compare", a, a, a).code, Is.EqualTo(2));
            Assert.That(Run("compare", a, a, "--nope", "x").code, Is.EqualTo(2));
            Assert.That(Run("compare", a, a, "-o").code, Is.EqualTo(2), "an option without its value");
            Assert.That(Run("compare", a, Path.Combine(_dir, "missing.jsonl")).code, Is.EqualTo(2));
            Assert.That(Run("compare", a, _dir).code, Is.EqualTo(2), "a directory is not a signature");
            Assert.That(Run("compare", a, a, "--scenario", "Not A Label").code, Is.EqualTo(2));
        }

        [Test]
        public void The_scenario_option_is_checked_against_both_headers()
        {
            string a = Write("a.jsonl", ComparerTests.Walk(scenario: "walk-wall"));
            string b = Write("b.jsonl", ComparerTests.Walk(scenario: "walk-flat"));
            Assert.That(Run("compare", a, b, "--scenario", "walk-wall").code, Is.EqualTo(2));
            Assert.That(Run("compare", a, a, "--scenario", "walk-wall").code, Is.Zero);
        }

        [Test]
        public void The_report_file_is_private_and_made_complete_before_it_appears()
        {
            string a = Write("a.jsonl", ComparerTests.Walk());
            string b = Write("b.jsonl", ComparerTests.Walk());
            string output = Path.Combine(_dir, "out", "report.md");
            var (code, o, e) = Run("compare", a, b, "-o", output);
            Assert.That(code, Is.Zero, e);
            Assert.That(File.ReadAllText(output), Does.Contain("Verdict: same"));
            Assert.That(File.Exists(output + ".part"), Is.False);
            if (!OperatingSystem.IsWindows())
                Assert.That(File.GetUnixFileMode(output), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            Assert.That(o, Does.Not.Contain("Verdict"), "with -o the report goes to the file");
            Assert.That(o, Does.Contain("same"), "and the verdict is said on the terminal");
        }

        [Test]
        public void A_report_is_never_written_inside_a_git_work_tree()
        {
            string tree = Path.Combine(_dir, "tree");
            Directory.CreateDirectory(Path.Combine(tree, ".git"));
            string a = Write("a.jsonl", ComparerTests.Walk());
            var (code, _, e) = Run("compare", a, a, "-o", Path.Combine(tree, "report.md"));
            Assert.That(code, Is.EqualTo(2));
            Assert.That(e, Does.Contain("work tree"));
            Assert.That(File.Exists(Path.Combine(tree, "report.md")), Is.False);
        }

        [Test]
        public void An_existing_partial_file_or_a_link_in_its_place_is_never_followed()
        {
            string a = Write("a.jsonl", ComparerTests.Walk());
            string output = Path.Combine(_dir, "report.md");
            File.WriteAllText(output + ".part", "leftover");
            Assert.That(Run("compare", a, a, "-o", output).code, Is.EqualTo(2));
            Assert.That(File.ReadAllText(output + ".part"), Is.EqualTo("leftover"));
            File.Delete(output + ".part");
            if (!OperatingSystem.IsWindows())
            {
                string victim = Path.Combine(_dir, "victim.txt");
                File.WriteAllText(victim, "keep");
                File.CreateSymbolicLink(output + ".part", victim);
                Assert.That(Run("compare", a, a, "-o", output).code, Is.EqualTo(2));
                Assert.That(File.ReadAllText(victim), Is.EqualTo("keep"));
            }
        }

        [Test]
        public void The_report_never_overwrites_a_signature_it_was_given()
        {
            string a = Write("a.jsonl", ComparerTests.Walk());
            string before = File.ReadAllText(a);
            Assert.That(Run("compare", a, a, "-o", a).code, Is.EqualTo(2));
            Assert.That(File.ReadAllText(a), Is.EqualTo(before));
        }

        [Test]
        public void The_report_holds_no_path_and_no_date()
        {
            string a = Write("a.jsonl", ComparerTests.Walk());
            string b = Write("b.jsonl", ComparerTests.Walk());
            string report = Run("compare", a, b).output;
            Assert.That(report, Does.Not.Contain(_dir));
            Assert.That(report, Does.Not.Contain("a.jsonl"));
            Assert.That(report, Does.Not.Contain("2026-11-22"), "the capture date is in the header of a signature and does not belong in a report");
        }

        [Test]
        public void A_signature_that_never_ends_is_read_only_up_to_the_limit()
        {
            // The comparer is handed streams, so a file that does not stop (a pipe, a device) cannot make it read for ever: a line that never ends is refused at the limit.
            string endless = new Sig().Header() + "\n" + new string('x', Thresholds.MaxLineChars + 10);
            CompareResult r = Comparer.Compare(new StringReader(endless), new StringReader(ComparerTests.Walk().Text()), new ComparisonOptions());
            Assert.That(r.ExitCode, Is.EqualTo(2));
        }

        [Test]
        public void The_compare_verb_is_built_and_the_driver_verbs_are_still_not()
        {
            Assert.That(Run("compare").error, Does.Not.Contain("not built yet"));
            foreach (string verb in new[] { "run", "drive", "viewer", "trigger" })
            {
                var (code, _, e) = Run(verb);
                Assert.That(code, Is.EqualTo(2), verb);
                Assert.That(e, Does.Contain("not built yet"), verb);
            }
        }

        [Test]
        public void The_tool_is_not_a_process_launcher_and_opens_no_socket_in_the_comparer()
        {
            // The comparer is a function of two readers. The source of the comparer names no process, socket or file API of its own: the command opens the two named files and the report file, nothing else.
            string dir = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "..", "tools", "Halcyon.WireCompare", "Compare"));
            if (!Directory.Exists(dir))
                Assert.Inconclusive("the source tree is not next to the test binaries here");
            foreach (string file in Directory.GetFiles(dir, "*.cs"))
            {
                string text = File.ReadAllText(file);
                foreach (string forbidden in new[] { "System.Net", "Process.Start", "Socket", "File.Open", "File.Read", "Directory.", "Environment.GetEnvironmentVariable", "HttpClient" })
                    Assert.That(text, Does.Not.Contain(forbidden), Path.GetFileName(file) + " must not use " + forbidden);
            }
        }
    }
}
