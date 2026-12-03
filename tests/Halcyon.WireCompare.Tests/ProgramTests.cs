using System.IO;
using System.Linq;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The command line: <c>reduce</c>, <c>show</c>, and the arguments each refuses.</summary>
    [TestFixture]
    public class ProgramTests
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
            // The two tests that make a git repository leave read-only object files, which Windows will not delete.
            foreach (string file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_dir, true);
        }

        private (int code, string output, string error) Run(params string[] args)
        {
            StringWriter o = new StringWriter();
            StringWriter e = new StringWriter();
            int code = Program.Run(args, o, e);
            return (code, o.ToString(), e.ToString());
        }

        private string WriteCapture()
        {
            UUID agent = UUID.Random();
            UUID session = UUID.Random();
            string path = Path.Combine(_dir, "in.pcapng");
            File.WriteAllBytes(path, new SessionBuilder()
                .Out(Msg.UseCircuitCode(1234, session, agent))
                .Advance(500)
                .Out(Msg.Chat(agent, session, "mark go", 7041))
                .ToPcapng());
            return path;
        }

        [Test]
        public void Reduce_writes_a_signature_and_show_reads_it()
        {
            string capture = WriteCapture();
            string output = Path.Combine(_dir, "sig.jsonl");
            var (code, o, e) = Run("reduce", capture, "--scenario", "walk-wall", "--grid", "halcyon", "--run", "2", "--halcyon-commit", "deadbeef", "-o", output);
            Assert.That(code, Is.Zero, e);
            Assert.That(File.Exists(output));
            SignatureFile sig = SignatureReader.Read(new StringReader(File.ReadAllText(output)));
            Assert.That(sig.Header.Scenario, Is.EqualTo("walk-wall"));
            Assert.That(sig.Header.Run, Is.EqualTo(2));
            Assert.That(sig.Header.HalcyonCommit, Is.EqualTo("deadbeef"));
            Assert.That(sig.Records.OfType<MarkerRecord>().Single().Name, Is.EqualTo("go"));
            Assert.That(o, Does.Contain("2 packets"));
            Assert.That(o, Does.Contain("delete"), "the reminder that the capture is a credential");

            (code, o, e) = Run("show", output);
            Assert.That(code, Is.Zero, e);
            Assert.That(o, Does.Contain("walk-wall"));
        }

        private static string Git(string directory, params string[] args)
        {
            System.Diagnostics.ProcessStartInfo start = new System.Diagnostics.ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = directory };
            foreach (string a in new[] { "-c", "user.name=t", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false" }.Concat(args))
                start.ArgumentList.Add(a);
            using System.Diagnostics.Process p = System.Diagnostics.Process.Start(start);
            string text = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit();
            Assert.That(p.ExitCode, Is.Zero, "git " + string.Join(" ", args));
            return text;
        }

        private string MakeRepository(string name, bool halcyon)
        {
            string root = Path.Combine(_dir, name);
            Directory.CreateDirectory(Path.Combine(root, "artifacts", "bin"));
            if (halcyon)
                File.WriteAllText(Path.Combine(root, "Halcyon.slnx"), "<Solution />");
            Git(root, "init", "-q");
            File.WriteAllText(Path.Combine(root, "file.txt"), name);
            Git(root, "add", "file.txt");
            Git(root, "commit", "-q", "-m", name);
            return root;
        }

        [Test]
        public void The_default_halcyon_commit_is_the_one_of_the_repository_the_tool_is_in_and_never_the_one_it_is_run_from()
        {
            string toolRepo = MakeRepository("toolrepo", halcyon: true);
            string otherRepo = MakeRepository("otherrepo", halcyon: false);
            string toolCommit = Git(toolRepo, "rev-parse", "--short", "HEAD");
            string otherCommit = Git(otherRepo, "rev-parse", "--short", "HEAD");
            Assert.That(toolCommit, Is.Not.EqualTo(otherCommit));

            string capture = WriteCapture();
            string output = Path.Combine(_dir, "sig.jsonl");
            string oldDirectory = Directory.GetCurrentDirectory();
            string oldTool = Program.ToolDirectory;
            try
            {
                Directory.SetCurrentDirectory(otherRepo);
                Program.ToolDirectory = Path.Combine(toolRepo, "artifacts", "bin");
                var (code, _, e) = Run("reduce", capture, "--scenario", "a", "--grid", "halcyon", "--run", "1", "-o", output);
                Assert.That(code, Is.Zero, e);
            }
            finally
            {
                Directory.SetCurrentDirectory(oldDirectory);
                Program.ToolDirectory = oldTool;
            }

            Assert.That(SignatureReader.Read(new StringReader(File.ReadAllText(output))).Header.HalcyonCommit, Is.EqualTo(toolCommit));
        }

        [Test]
        public void A_tool_that_is_not_in_a_halcyon_work_tree_refuses_to_guess_the_commit()
        {
            string elsewhere = MakeRepository("notahalcyon", halcyon: false);
            string capture = WriteCapture();
            string output = Path.Combine(_dir, "sig.jsonl");
            string oldTool = Program.ToolDirectory;
            try
            {
                Program.ToolDirectory = Path.Combine(elsewhere, "artifacts", "bin");
                var (code, _, e) = Run("reduce", capture, "--scenario", "a", "--grid", "halcyon", "--run", "1", "-o", output);
                Assert.That(code, Is.EqualTo(2));
                Assert.That(e, Does.Contain("--halcyon-commit"));
                Assert.That(File.Exists(output), Is.False);

                // Given the commit, or for a grid that is not a Halcyon one, nothing is looked up at all.
                Assert.That(Run("reduce", capture, "--scenario", "a", "--grid", "halcyon", "--run", "1", "--halcyon-commit", "abc1234", "-o", output).code, Is.Zero);
                Assert.That(Run("reduce", capture, "--scenario", "a", "--grid", "sl", "--run", "1", "-o", Path.Combine(_dir, "sl.jsonl")).code, Is.Zero);
            }
            finally
            {
                Program.ToolDirectory = oldTool;
            }
        }

        [Test]
        public void Reduce_makes_the_folder_of_its_output_and_leaves_no_part_file_behind()
        {
            string capture = WriteCapture();
            string output = Path.Combine(_dir, "signatures", "deeper", "sig.jsonl");
            var (code, _, e) = Run("reduce", capture, "--scenario", "a", "--grid", "sl", "--run", "1", "-o", output);
            Assert.That(code, Is.Zero, e);
            Assert.That(File.Exists(output));
            Assert.That(Directory.GetFiles(Path.GetDirectoryName(output)), Is.EqualTo(new[] { output }));
        }

        [Test]
        public void Reduce_takes_a_port_and_a_viewer_build()
        {
            string capture = WriteCapture();
            string output = Path.Combine(_dir, "sig.jsonl");
            var (code, _, e) = Run("reduce", capture, "--scenario", "a", "--grid", "sl", "--run", "1", "--port", "13001", "--viewer-build", "FS 7.3.0", "-o", output);
            Assert.That(code, Is.Zero, e);
            SignatureFile sig = SignatureReader.Read(new StringReader(File.ReadAllText(output)));
            Assert.That(sig.Header.Packets, Is.Zero, "nothing used port 13001");
            Assert.That(sig.Header.OtherTraffic, Is.EqualTo(2));
            Assert.That(sig.Header.Viewer, Is.EqualTo("FS 7.3.0"));
            Assert.That(sig.Header.HalcyonCommit, Is.EqualTo("none"), "a Second Life run has no Halcyon commit");
        }

        [TestCase("--scenario", "../x")]
        [TestCase("--scenario", "has space")]
        [TestCase("--grid", "UPPER")]
        [TestCase("--run", "zero")]
        [TestCase("--run", "-1")]
        [TestCase("--port", "70000")]
        [TestCase("--halcyon-commit", "not;a;commit")]
        [TestCase("--viewer-build", "bad\nbuild")]
        public void Reduce_refuses_a_label_that_could_carry_something_else(string option, string value)
        {
            string capture = WriteCapture();
            string output = Path.Combine(_dir, "sig.jsonl");
            var args = new System.Collections.Generic.List<string> { "reduce", capture, "--scenario", "ok", "--grid", "halcyon", "--run", "1", "-o", output };
            args.Add(option);
            args.Add(value);
            var (code, _, e) = Run(args.ToArray());
            Assert.That(code, Is.EqualTo(2));
            Assert.That(e, Is.Not.Empty);
            Assert.That(File.Exists(output), Is.False);
        }

        [Test]
        public void Missing_arguments_and_unknown_verbs_print_usage_and_exit_two()
        {
            Assert.That(Run().code, Is.EqualTo(2));
            Assert.That(Run("frobnicate").code, Is.EqualTo(2));
            Assert.That(Run("reduce").code, Is.EqualTo(2));
            Assert.That(Run("reduce", "x.pcap", "--scenario", "a").code, Is.EqualTo(2));
            Assert.That(Run("show").code, Is.EqualTo(2));
            Assert.That(Run("--help").code, Is.Zero);
            Assert.That(Run("--help").output, Does.Contain("reduce"));
        }

        [Test]
        public void A_file_that_is_not_a_capture_fails_without_echoing_its_content()
        {
            string junk = Path.Combine(_dir, "junk.bin");
            File.WriteAllText(junk, "SECRETSECRETSECRETSECRETSECRET");
            var (code, o, e) = Run("reduce", junk, "--scenario", "a", "--grid", "sl", "--run", "1", "-o", Path.Combine(_dir, "o.jsonl"));
            Assert.That(code, Is.EqualTo(1));
            Assert.That(o + e, Does.Not.Contain("SECRET"));
        }

        [Test]
        public void A_missing_file_fails_cleanly()
        {
            var (code, _, e) = Run("reduce", Path.Combine(_dir, "nope.pcapng"), "--scenario", "a", "--grid", "sl", "--run", "1", "-o", Path.Combine(_dir, "o.jsonl"));
            Assert.That(code, Is.EqualTo(1));
            Assert.That(e, Is.Not.Empty);
        }

        [Test]
        public void The_stage_c_verbs_are_there_and_a_usage_error_names_what_they_need()
        {
            foreach (string[] verb in new[] { new[] { "run" }, new[] { "viewer" }, new[] { "trigger" }, new[] { "drive", "--bogus" } })
            {
                var (code, _, e) = Run(verb);
                Assert.That(code, Is.EqualTo(2), verb[0]);
                Assert.That(e, Is.Not.Empty, verb[0]);
                Assert.That(e, Does.Not.Contain("not built yet"), verb[0]);
            }
        }
    }
}
