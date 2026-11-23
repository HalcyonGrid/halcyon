using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>An input that is not a regular file (a named pipe, a device, a directory, <c>-</c>) is refused before it is opened: opening a pipe blocks until something writes to it.</summary>
    [TestFixture]
    public class InputFileTests
    {
        private string _dir;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "wire-input-" + Path.GetRandomFileName());
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_dir, true);
        }

        private string Fifo(string name)
        {
            string path = Path.Combine(_dir, name);
            using Process p = Process.Start(new ProcessStartInfo("mkfifo", path) { UseShellExecute = false, RedirectStandardError = true });
            p.WaitForExit();
            if (p.ExitCode != 0)
                Assert.Ignore("mkfifo is not available here");
            return path;
        }

        /// <summary>Runs the command on another thread and fails, instead of hanging the run, when it does not come back; a pipe that blocked an open is released afterwards.</summary>
        private static (int code, string output, string error) RunWithin(TimeSpan limit, string unblock, params string[] args)
        {
            StringWriter o = new StringWriter();
            StringWriter e = new StringWriter();
            Task<int> task = Task.Run(() => Program.Run(args, o, e));
            try
            {
                if (!task.Wait(limit))
                    Assert.Fail("the command did not come back: it opened a pipe and waited for a writer");
                return (task.Result, o.ToString(), e.ToString());
            }
            finally
            {
                if (!task.IsCompleted && unblock != null)
                {
                    // Opening a pipe for reading and writing does not wait: it lets the blocked open through, so that no thread is left behind.
                    using FileStream release = new FileStream(unblock, FileMode.Open, FileAccess.ReadWrite);
                    task.Wait(TimeSpan.FromSeconds(5));
                }
            }
        }

        private string Signature(string name)
        {
            string path = Path.Combine(_dir, name);
            File.WriteAllText(path, ComparerTests.Walk().Text());
            return path;
        }

        [Test]
        public void A_named_pipe_as_either_signature_is_refused_and_does_not_block()
        {
            Assume.That(OperatingSystem.IsLinux());
            string good = Signature("good.jsonl");
            string pipe = Fifo("pipe.jsonl");
            var (code, o, e) = RunWithin(TimeSpan.FromSeconds(10), pipe, "compare", good, pipe);
            Assert.That(code, Is.EqualTo(2));
            Assert.That(o, Is.Empty);
            Assert.That(e, Does.Contain("regular file"));
            (code, _, e) = RunWithin(TimeSpan.FromSeconds(10), pipe, "compare", pipe, good);
            Assert.That(code, Is.EqualTo(2));
            Assert.That(e, Does.Contain("regular file"));
        }

        [Test]
        public void A_named_pipe_for_show_and_for_the_capture_of_reduce_is_refused_and_does_not_block()
        {
            Assume.That(OperatingSystem.IsLinux());
            string pipe = Fifo("pipe.pcap");
            var (code, _, e) = RunWithin(TimeSpan.FromSeconds(10), pipe, "show", pipe);
            Assert.That(code, Is.EqualTo(1));
            Assert.That(e, Does.Contain("regular file"));
            (code, _, e) = RunWithin(TimeSpan.FromSeconds(10), pipe, "reduce", pipe, "--scenario", "walk-wall", "--grid", "sl", "--run", "1", "-o", Path.Combine(_dir, "out", "s.jsonl"));
            Assert.That(code, Is.EqualTo(1));
            Assert.That(e, Does.Contain("regular file"));
            Assert.That(File.Exists(Path.Combine(_dir, "out", "s.jsonl.part")), Is.False);
        }

        [Test]
        public void A_link_to_a_pipe_is_refused_and_a_link_to_a_regular_file_is_read()
        {
            Assume.That(OperatingSystem.IsLinux());
            string good = Signature("good.jsonl");
            string pipe = Fifo("pipe.jsonl");
            string toPipe = Path.Combine(_dir, "to-pipe.jsonl");
            string toFile = Path.Combine(_dir, "to-file.jsonl");
            File.CreateSymbolicLink(toPipe, pipe);
            File.CreateSymbolicLink(toFile, good);
            Assert.That(RunWithin(TimeSpan.FromSeconds(10), pipe, "compare", good, toPipe).code, Is.EqualTo(2));
            Assert.That(RunWithin(TimeSpan.FromSeconds(10), null, "compare", good, toFile).code, Is.Zero);
        }

        [Test]
        public void A_device_is_refused_by_its_kind_and_not_only_by_the_line_limit()
        {
            Assume.That(OperatingSystem.IsLinux() && File.Exists("/dev/zero"));
            string good = Signature("good.jsonl");
            var (code, _, e) = RunWithin(TimeSpan.FromSeconds(20), null, "compare", good, "/dev/zero");
            Assert.That(code, Is.EqualTo(2));
            Assert.That(e, Does.Contain("regular file"), "refused before a byte is read");
        }

        [Test]
        public void A_directory_and_a_dash_are_refused_the_same_way_every_time()
        {
            string good = Signature("good.jsonl");
            var (code, _, e) = RunWithin(TimeSpan.FromSeconds(10), null, "compare", good, _dir);
            Assert.That(code, Is.EqualTo(2));
            Assert.That(e, Does.Contain("directory"));

            // "-" is not standard input: it is the name of a file, and there is none here.
            string previous = Directory.GetCurrentDirectory();
            Directory.SetCurrentDirectory(_dir);
            try
            {
                (code, _, e) = RunWithin(TimeSpan.FromSeconds(10), null, "compare", good, "-");
                Assert.That(code, Is.EqualTo(2));
                Assert.That(e, Does.Contain("Cannot read a signature").And.Contain("FileNotFoundException"));
                File.WriteAllText(Path.Combine(_dir, "-"), ComparerTests.Walk().Text());
                Assert.That(RunWithin(TimeSpan.FromSeconds(10), null, "compare", good, "-").code, Is.Zero, "a file named - is a file");
            }
            finally
            {
                Directory.SetCurrentDirectory(previous);
            }
        }
    }
}
