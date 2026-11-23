using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// What <c>reduce</c> does to the file system (second review, F8): the signature and its <c>.part</c> are private from the first byte, a planted <c>.part</c> is refused and never followed, an
    /// output inside a git work tree is refused, and a capture that changed under the two reads ends in the tool's own refusal with nothing left behind.
    /// </summary>
    [TestFixture]
    public class ReduceOutputTests
    {
        [DllImport("libc", EntryPoint = "umask")]
        private static extern uint Umask(uint mask);

        private string _dir;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "wire-output-" + Path.GetRandomFileName());
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_dir, true);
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

        private (int code, string output, string error) Reduce(string capture, string output)
        {
            StringWriter o = new StringWriter();
            StringWriter e = new StringWriter();
            int code = Program.Run(new[] { "reduce", capture, "--scenario", "a", "--grid", "sl", "--run", "1", "-o", output }, o, e);
            return (code, o.ToString(), e.ToString());
        }

        [Test]
        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        public void The_signature_is_private_whatever_the_umask_is()
        {
            Assume.That(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS());
            uint old = Umask(0);
            try
            {
                string output = Path.Combine(_dir, "sig.jsonl");
                (int code, _, string e) = Reduce(WriteCapture(), output);
                Assert.That(code, Is.Zero, e);
                Assert.That(File.GetUnixFileMode(output), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite), "the file the signature is renamed to is the private one");
            }
            finally
            {
                Umask(old);
            }
        }

        [Test]
        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        public void The_part_file_is_private_from_the_moment_it_exists()
        {
            Assume.That(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS());
            uint old = Umask(0);
            try
            {
                // The mode of the .part is the mode of the final file (it is renamed), and it is set when the file is created, so no moment has a wider one: the capture is checked at the end of a run that ends in a refusal.
                string capture = WriteCapture();
                string output = Path.Combine(_dir, "sig.jsonl");
                UnixFileMode seen = 0;
                Program.AfterPartCreated = path => seen = File.GetUnixFileMode(path);
                try
                {
                    Assert.That(Reduce(capture, output).code, Is.Zero);
                }
                finally
                {
                    Program.AfterPartCreated = null;
                }

                Assert.That(seen, Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            }
            finally
            {
                Umask(old);
            }
        }

        [Test]
        public void A_planted_part_symlink_is_refused_and_its_target_is_left_alone()
        {
            Assume.That(!OperatingSystem.IsWindows());
            string target = Path.Combine(_dir, "precious.txt");
            File.WriteAllText(target, "do not overwrite me");
            string output = Path.Combine(_dir, "sig.jsonl");
            File.CreateSymbolicLink(output + ".part", target);

            (int code, string o, string e) = Reduce(WriteCapture(), output);

            Assert.That(code, Is.EqualTo(1));
            Assert.That(File.ReadAllText(target), Is.EqualTo("do not overwrite me"));
            Assert.That(new FileInfo(output + ".part").LinkTarget, Is.EqualTo(target), "the planted link is not ours to delete");
            Assert.That(File.Exists(output), Is.False);
            Assert.That(e, Does.Contain("partial file"));
            Assert.That(o + e, Does.Not.Contain(target), "the message is fixed text");
        }

        [Test]
        public void A_dangling_part_symlink_is_refused_too()
        {
            Assume.That(!OperatingSystem.IsWindows());
            string output = Path.Combine(_dir, "sig.jsonl");
            string nowhere = Path.Combine(_dir, "nowhere.txt");
            File.CreateSymbolicLink(output + ".part", nowhere);
            Assert.That(Reduce(WriteCapture(), output).code, Is.EqualTo(1));
            Assert.That(File.Exists(nowhere), Is.False, "a link that leads nowhere is not followed into creating its target");
        }

        [Test]
        public void An_existing_part_file_is_refused_and_not_deleted()
        {
            string output = Path.Combine(_dir, "sig.jsonl");
            File.WriteAllText(output + ".part", "somebody else's");
            (int code, _, string e) = Reduce(WriteCapture(), output);
            Assert.That(code, Is.EqualTo(1));
            Assert.That(e, Does.Contain("partial file"));
            Assert.That(File.ReadAllText(output + ".part"), Is.EqualTo("somebody else's"));
        }

        [Test]
        public void An_output_inside_a_git_work_tree_is_refused_like_a_capture_directory_is()
        {
            string tree = Path.Combine(_dir, "repo");
            Directory.CreateDirectory(Path.Combine(tree, ".git"));
            File.WriteAllText(Path.Combine(tree, ".git", "HEAD"), "ref: refs/heads/main\n");
            string output = Path.Combine(tree, "signatures", "sig.jsonl");
            (int code, string o, string e) = Reduce(WriteCapture(), output);
            Assert.That(code, Is.EqualTo(1));
            Assert.That(e, Does.Contain("inside a git work tree"));
            Assert.That(Directory.Exists(Path.Combine(tree, "signatures")), Is.False, "nothing is made there");
            Assert.That(o + e, Does.Not.Contain(tree), "the message is fixed text");

            // A link out of the tree is judged by where it leads, as the capture directory is.
            if (!OperatingSystem.IsWindows())
            {
                string outside = Path.Combine(_dir, "outside");
                Directory.CreateDirectory(outside);
                string link = Path.Combine(_dir, "link-into-the-tree");
                Directory.CreateSymbolicLink(link, tree);
                Assert.That(Reduce(WriteCapture(), Path.Combine(link, "sig.jsonl")).code, Is.EqualTo(1));
                Assert.That(Reduce(WriteCapture(), Path.Combine(outside, "sig.jsonl")).code, Is.Zero);
            }
        }

        /// <summary>A capture that reads differently the second time: when the reducer rewinds it for the second read, the bytes are another file's.</summary>
        private sealed class ChangingStream : Stream
        {
            private byte[] _data;
            private readonly byte[] _second;
            private long _position;
            private bool _switched;

            public ChangingStream(byte[] first, byte[] second)
            {
                _data = first;
                _second = second;
            }

            public override bool CanRead => true;

            public override bool CanSeek => true;

            public override bool CanWrite => false;

            public override long Length => _data.Length;

            public override long Position
            {
                get => _position;
                set
                {
                    _position = value;
                    if (value == 0 && !_switched)
                    {
                        _switched = true;
                        _data = _second;
                    }
                }
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                int n = (int)Math.Min(count, Math.Max(0, _data.Length - _position));
                Array.Copy(_data, _position, buffer, offset, n);
                _position += n;
                return n;
            }

            public override long Seek(long offset, SeekOrigin origin)
            {
                Position = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? _position + offset : _data.Length + offset;
                return _position;
            }

            public override void Flush()
            {
            }

            public override void SetLength(long value)
            {
                throw new NotSupportedException();
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                throw new NotSupportedException();
            }
        }

        private static byte[] Foreign(bool extra)
        {
            SessionBuilder s = new SessionBuilder().Out(Msg.AgentUpdate(UUID.Random(), UUID.Random()));
            if (extra)
                s.Foreign(new byte[] { 1, 2, 3 });
            return s.ToPcapng();
        }

        [Test]
        public void A_capture_that_changes_between_the_two_reads_ends_in_the_tools_own_refusal_and_leaves_nothing()
        {
            // The packets and records are the same, only a counter of the header (the datagrams that were not the viewer's) differs: the second pass rechecks the counters too.
            string capture = WriteCapture();
            string output = Path.Combine(_dir, "sig.jsonl");
            Func<string, Stream> old = Program.OpenCapture;
            Program.OpenCapture = _ => new ChangingStream(Foreign(false), Foreign(true));
            try
            {
                (int code, string o, string e) = Reduce(capture, output);
                Assert.That(code, Is.EqualTo(2));
                Assert.That(e, Does.Contain("changed while it was being reduced"));
                Assert.That(e, Does.Not.Contain("Exception").And.Not.Contain("   at "), "no stack trace");
                Assert.That(File.Exists(output), Is.False);
                Assert.That(File.Exists(output + ".part"), Is.False, "the partial file is deleted on a refusal");
            }
            finally
            {
                Program.OpenCapture = old;
            }
        }

        [Test]
        public void Each_header_counter_is_rechecked_by_the_second_read()
        {
            string output = Path.Combine(_dir, "sig.jsonl");
            Func<string, Stream> old = Program.OpenCapture;
            try
            {
                // A truncated second read: the reader counts the truncated record as skipped.
                byte[] whole = Foreign(false);
                byte[] cut = whole.Take(whole.Length - 5).ToArray();
                Program.OpenCapture = _ => new ChangingStream(whole, cut);
                (int code, _, string e) = Reduce(WriteCapture(), output);
                Assert.That(code, Is.EqualTo(2), e);
                Assert.That(File.Exists(output), Is.False);
            }
            finally
            {
                Program.OpenCapture = old;
            }
        }

        [Test]
        public void The_reducers_two_reads_that_disagree_are_not_taken_for_a_decode_failure()
        {
            // The alias table's own check throws too: it must not be caught by the walk as "a message the walk cannot read".
            Assert.That(typeof(InvalidOperationException).IsAssignableFrom(typeof(CaptureChangedException)), Is.False);
        }
    }
}
