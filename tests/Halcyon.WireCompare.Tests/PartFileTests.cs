using System;
using System.IO;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The partial file (<c>report.md.part</c>) is created with <c>CreateNew</c>: the check that it is not there is made first, and a file or a link that appears between the check and the create is not followed, not
    /// overwritten and not deleted either (it is not this run's).
    /// </summary>
    [TestFixture]
    public class PartFileTests
    {
        private string _dir;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "wire-part-" + Path.GetRandomFileName());
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            Program.BeforePartCreated = null;
            Directory.Delete(_dir, true);
        }

        private static (int code, string error) Run(params string[] args)
        {
            StringWriter o = new StringWriter();
            StringWriter e = new StringWriter();
            int code = Program.Run(args, o, e);
            return (code, e.ToString());
        }

        private string Signature()
        {
            string path = Path.Combine(_dir, "a.jsonl");
            File.WriteAllText(path, ComparerTests.Walk().Text());
            return path;
        }

        [Test]
        public void A_file_planted_between_the_check_and_the_create_is_neither_overwritten_nor_deleted_by_compare()
        {
            string a = Signature();
            string output = Path.Combine(_dir, "out", "report.md");
            Program.BeforePartCreated = path =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, "planted");
            };
            var (code, error) = Run("compare", a, a, "-o", output);
            Assert.That(code, Is.EqualTo(2), error);
            Assert.That(error, Does.Contain("Cannot write the report"));
            Assert.That(File.ReadAllText(output + ".part"), Is.EqualTo("planted"), "CreateNew refuses an existing name, and what was there stays");
            Assert.That(File.Exists(output), Is.False);
        }

        [Test]
        public void A_link_planted_in_the_gap_is_not_followed_by_compare()
        {
            Assume.That(!OperatingSystem.IsWindows());
            string a = Signature();
            string victim = Path.Combine(_dir, "victim.txt");
            File.WriteAllText(victim, "keep");
            string output = Path.Combine(_dir, "out", "report.md");
            Program.BeforePartCreated = path =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.CreateSymbolicLink(path, victim);
            };
            Assert.That(Run("compare", a, a, "-o", output).code, Is.EqualTo(2));
            Assert.That(File.ReadAllText(victim), Is.EqualTo("keep"));
            Assert.That(new FileInfo(output + ".part").LinkTarget, Is.Not.Null, "the link is still there");
        }

        [Test]
        public void A_file_planted_between_the_check_and_the_create_is_neither_overwritten_nor_deleted_by_reduce()
        {
            // A capture with nothing in it is enough: the output name is taken before anything is read.
            string capture = Path.Combine(_dir, "empty.pcap");
            File.WriteAllBytes(capture, new byte[] { 0xd4, 0xc3, 0xb2, 0xa1, 2, 0, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xff, 0xff, 0, 0, 1, 0, 0, 0 });
            string output = Path.Combine(_dir, "out", "s.jsonl");
            Program.BeforePartCreated = path =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, "planted");
            };
            var (code, error) = Run("reduce", capture, "--scenario", "walk-wall", "--grid", "sl", "--run", "1", "-o", output);
            Assert.That(code, Is.EqualTo(1), error);
            Assert.That(File.ReadAllText(output + ".part"), Is.EqualTo("planted"));
            Assert.That(File.Exists(output), Is.False);
        }

        [Test]
        public void The_work_tree_refusal_says_that_a_git_directory_anywhere_above_counts_and_what_to_do()
        {
            // A dotfiles repository in the home directory: a .git above a folder under it, which is where ~/wire-reports is.
            string home = Path.Combine(_dir, "home");
            Directory.CreateDirectory(Path.Combine(home, ".git"));
            File.WriteAllText(Path.Combine(home, ".git", "HEAD"), "ref: refs/heads/main\n");
            string a = Signature();
            var (code, error) = Run("compare", a, a, "-o", Path.Combine(home, "wire-reports", "r.md"));
            Assert.That(code, Is.EqualTo(2));
            Assert.That(error, Does.Contain("work tree").And.Contain("anywhere above").And.Contain("home directory").And.Contain("outside any git work tree"));
            Assert.That(Directory.Exists(Path.Combine(home, "wire-reports")), Is.False, "nothing was made there");

            (code, error) = Run("reduce", Path.Combine(_dir, "none.pcap"), "--scenario", "walk-wall", "--grid", "sl", "--run", "1", "-o", Path.Combine(home, "wire-signatures", "s.jsonl"));
            Assert.That(code, Is.EqualTo(1));
            Assert.That(error, Does.Contain("anywhere above").And.Contain("outside any git work tree"));
        }

        [Test]
        public void An_output_that_is_a_hard_link_to_an_input_is_not_noticed_and_leaves_the_input_as_it_was()
        {
            Assume.That(OperatingSystem.IsLinux());
            string a = Signature();
            string before = File.ReadAllText(a);
            string link = Path.Combine(_dir, "link.md");
            using (System.Diagnostics.Process ln = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ln", new[] { a, link }) { UseShellExecute = false }))
            {
                ln.WaitForExit();
                Assume.That(ln.ExitCode, Is.Zero, "ln is available");
            }

            var (code, error) = Run("compare", a, a, "-o", link);
            Assert.That(code, Is.Zero, error);
            Assert.That(File.ReadAllText(a), Is.EqualTo(before), "the rename replaced the name of the link, not the file it shared with the input");
            Assert.That(File.ReadAllText(link), Does.Contain("Verdict: same"));
        }

        [Test]
        public void With_no_gap_the_partial_file_is_made_and_replaced_by_the_report()
        {
            string a = Signature();
            string output = Path.Combine(_dir, "out", "report.md");
            int seen = 0;
            Program.BeforePartCreated = path =>
            {
                seen++;
                Assert.That(File.Exists(path), Is.False, "the hook is called before the file exists");
            };
            Assert.That(Run("compare", a, a, "-o", output).code, Is.Zero);
            Assert.That(seen, Is.EqualTo(1));
            Assert.That(File.Exists(output + ".part"), Is.False);
            Assert.That(File.ReadAllText(output), Does.Contain("Verdict: same"));
        }
    }
}
