using System;
using System.IO;
using System.Runtime.Versioning;
using Halcyon.WireCompare.Capture;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The capture helper's rules: where it may write, with which permissions, which program it picks, and that it never runs as root. The capture program itself is never run for real in a test.</summary>
    [TestFixture]
    [Platform("Linux")]
    [UnsupportedOSPlatform("windows")]
    public class CaptureHelperTests
    {
        private string _root;
        private string _bin;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "wire-capture-" + Path.GetRandomFileName());
            _bin = Path.Combine(_root, "bin");
            Directory.CreateDirectory(_bin);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_root, true);
        }

        private string FakeProgram(string name, string script)
        {
            string path = Path.Combine(_bin, name);
            File.WriteAllText(path, "#!/bin/sh\n" + script + "\n");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return path;
        }

        private CaptureRequest Request(string dir, string scenario = "walk-wall", string grid = "halcyon", int run = 3)
        {
            return new CaptureRequest { Scenario = scenario, Grid = grid, Run = run, Directory = dir };
        }

        [Test]
        public void The_directory_is_made_0700_and_the_file_0600_and_named_for_the_run()
        {
            FakeProgram("dumpcap", "exit 0");
            string dir = Path.Combine(_root, "captures");
            CapturePlan plan = CaptureHelper.Prepare(Request(dir), _bin, isPrivileged: false, new DateTime(2026, 11, 22, 18, 30, 5, DateTimeKind.Utc));
            Assert.That(File.GetUnixFileMode(dir), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
            Assert.That(File.GetUnixFileMode(plan.FilePath), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            Assert.That(Path.GetFileName(plan.FilePath), Is.EqualTo("walk-wall-halcyon-3-20261122T183005Z.pcapng"));
            Assert.That(Path.GetDirectoryName(plan.FilePath), Is.EqualTo(Path.GetFullPath(dir)));
        }

        [Test]
        public void Every_directory_the_helper_creates_is_0700_and_one_that_existed_is_left_alone()
        {
            FakeProgram("dumpcap", "exit 0");
            UnixFileMode before = File.GetUnixFileMode(_root);
            string top = Path.Combine(_root, "wire", "run", "captures");
            CaptureHelper.Prepare(Request(top), _bin, isPrivileged: false, DateTime.UtcNow);
            UnixFileMode priv = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            foreach (string level in new[] { Path.Combine(_root, "wire"), Path.Combine(_root, "wire", "run"), top })
                Assert.That(File.GetUnixFileMode(level), Is.EqualTo(priv), level);
            Assert.That(File.GetUnixFileMode(_root), Is.EqualTo(before), "a directory that was there is not touched");
        }

        [Test]
        public void Every_new_level_is_private_even_when_the_umask_would_leave_it_open()
        {
            FakeProgram("dumpcap", "exit 0");
            string top = Path.Combine(_root, "u", "v", "captures");
            int old = Umask(0);
            try
            {
                CaptureHelper.Prepare(Request(top), _bin, isPrivileged: false, DateTime.UtcNow);
            }
            finally
            {
                Umask(old);
            }

            UnixFileMode priv = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            foreach (string level in new[] { Path.Combine(_root, "u"), Path.Combine(_root, "u", "v"), top })
                Assert.That(File.GetUnixFileMode(level), Is.EqualTo(priv), level);
        }

        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "umask")]
        private static extern int Umask(int mask);

        [Test]
        public void A_second_capture_of_the_same_run_in_the_same_second_is_refused_with_a_message_and_no_stack_trace()
        {
            FakeProgram("dumpcap", "exit 0");
            string dir = Path.Combine(_root, "captures");
            DateTime now = new DateTime(2026, 11, 22, 18, 30, 5, DateTimeKind.Utc);
            CaptureHelper.Prepare(Request(dir), _bin, false, now);
            CaptureRefusedException refused = Assert.Throws<CaptureRefusedException>(() => CaptureHelper.Prepare(Request(dir), _bin, false, now));
            Assert.That(refused.Message, Does.Contain("already exists"));
            Assert.That(refused.Message, Does.Not.Contain(dir), "the refusal is fixed text");
        }

        [Test]
        public void Dumpcap_is_preferred_and_gets_the_udp_port_filter_and_the_interface()
        {
            FakeProgram("dumpcap", "exit 0");
            FakeProgram("tcpdump", "exit 0");
            CaptureRequest r = new CaptureRequest { Scenario = "a", Grid = "sl", Run = 1, Directory = Path.Combine(_root, "c"), Port = 13005, Interface = "lo" };
            CapturePlan plan = CaptureHelper.Prepare(r, _bin, false, DateTime.UtcNow);
            Assert.That(plan.IsDumpcap, Is.True);
            Assert.That(Path.GetFileName(plan.Program), Is.EqualTo("dumpcap"));
            Assert.That(plan.Arguments, Does.Contain("udp port 13005"));
            Assert.That(plan.Arguments, Does.Contain("lo"));
            Assert.That(plan.Arguments, Does.Contain(plan.FilePath));
        }

        [Test]
        public void Tcpdump_is_the_fallback_and_its_file_says_it_is_classic_pcap()
        {
            FakeProgram("tcpdump", "exit 0");
            CapturePlan plan = CaptureHelper.Prepare(Request(Path.Combine(_root, "c")), _bin, false, DateTime.UtcNow);
            Assert.That(plan.IsDumpcap, Is.False);
            Assert.That(Path.GetFileName(plan.Program), Is.EqualTo("tcpdump"));
            Assert.That(plan.FilePath, Does.EndWith(".pcap"));
            Assert.That(plan.Arguments, Does.Contain("udp port 13000"));
        }

        [Test]
        public void With_neither_program_it_says_what_to_install()
        {
            CaptureRefusedException e = Assert.Throws<CaptureRefusedException>(() => CaptureHelper.Prepare(Request(Path.Combine(_root, "c")), _bin, false, DateTime.UtcNow));
            Assert.That(e.Message, Does.Contain("dumpcap"));
            Assert.That(e.Message, Does.Contain("tcpdump"));
            Assert.That(Directory.Exists(Path.Combine(_root, "c")), Is.False, "nothing is created before it is known the capture can run");
        }

        [Test]
        public void A_directory_inside_a_git_work_tree_is_refused_even_when_it_does_not_exist_yet()
        {
            FakeProgram("dumpcap", "exit 0");
            string repo = Path.Combine(_root, "repo");
            Directory.CreateDirectory(Path.Combine(repo, ".git"));
            File.WriteAllText(Path.Combine(repo, ".git", "HEAD"), "ref: refs/heads/main\n");
            string deep = Path.Combine(repo, "a", "b", "captures");
            CaptureRefusedException e = Assert.Throws<CaptureRefusedException>(() => CaptureHelper.Prepare(Request(deep), _bin, false, DateTime.UtcNow));
            Assert.That(e.Message, Does.Contain("git"));
            Assert.That(Directory.Exists(deep), Is.False);
            Assert.That(Directory.Exists(Path.Combine(repo, "a")), Is.False);

            // A worktree's .git is a file.
            string wt = Path.Combine(_root, "wt");
            Directory.CreateDirectory(wt);
            File.WriteAllText(Path.Combine(wt, ".git"), "gitdir: /elsewhere\n");
            Assert.Throws<CaptureRefusedException>(() => CaptureHelper.Prepare(Request(Path.Combine(wt, "c")), _bin, false, DateTime.UtcNow));
        }

        [Test]
        public void A_stray_dot_git_directory_that_is_not_a_repository_is_not_a_work_tree()
        {
            // Git itself ignores a .git directory with no HEAD (an old template folder), so nothing there can be committed.
            string stray = Path.Combine(_root, "stray");
            Directory.CreateDirectory(Path.Combine(stray, ".git", "templates"));
            Assert.That(PrivatePaths.WorkTreeContaining(Path.Combine(stray, "captures")), Is.Null);
        }

        [Test]
        public void A_symlink_into_a_work_tree_is_followed_before_the_check()
        {
            FakeProgram("dumpcap", "exit 0");
            string repo = Path.Combine(_root, "repo");
            Directory.CreateDirectory(Path.Combine(repo, ".git"));
            File.WriteAllText(Path.Combine(repo, ".git", "HEAD"), "ref: refs/heads/main\n");
            string link = Path.Combine(_root, "innocent");
            Directory.CreateSymbolicLink(link, repo);
            Assert.Throws<CaptureRefusedException>(() => CaptureHelper.Prepare(Request(Path.Combine(link, "captures")), _bin, false, DateTime.UtcNow));
        }

        [Test]
        public void An_existing_directory_open_to_others_is_refused_and_an_existing_private_one_is_used()
        {
            FakeProgram("dumpcap", "exit 0");
            string open = Path.Combine(_root, "open");
            Directory.CreateDirectory(open);
            File.SetUnixFileMode(open, (UnixFileMode)0b111_101_101);
            CaptureRefusedException e = Assert.Throws<CaptureRefusedException>(() => CaptureHelper.Prepare(Request(open), _bin, false, DateTime.UtcNow));
            Assert.That(e.Message, Does.Contain("700"));

            string closed = Path.Combine(_root, "closed");
            Directory.CreateDirectory(closed);
            File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Assert.DoesNotThrow(() => CaptureHelper.Prepare(Request(closed), _bin, false, DateTime.UtcNow));
        }

        [Test]
        public void It_does_not_run_as_root()
        {
            FakeProgram("dumpcap", "exit 0");
            CaptureRefusedException e = Assert.Throws<CaptureRefusedException>(() => CaptureHelper.Prepare(Request(Path.Combine(_root, "c")), _bin, isPrivileged: true, DateTime.UtcNow));
            Assert.That(e.Message, Does.Contain("root"));
        }

        [TestCase("../x", "halcyon", 1)]
        [TestCase("a b", "halcyon", 1)]
        [TestCase("ok", "Up", 1)]
        [TestCase("ok", "halcyon", 0)]
        [TestCase("ok", "halcyon", -2)]
        public void Labels_that_are_not_plain_are_refused(string scenario, string grid, int run)
        {
            FakeProgram("dumpcap", "exit 0");
            Assert.Throws<CaptureRefusedException>(() => CaptureHelper.Prepare(Request(Path.Combine(_root, "c"), scenario, grid, run), _bin, false, DateTime.UtcNow));
        }

        [Test]
        public void An_interface_or_port_that_could_be_an_option_is_refused()
        {
            FakeProgram("dumpcap", "exit 0");
            CaptureRequest dash = new CaptureRequest { Scenario = "a", Grid = "sl", Run = 1, Directory = Path.Combine(_root, "c"), Interface = "-w/etc/x" };
            Assert.Throws<CaptureRefusedException>(() => CaptureHelper.Prepare(dash, _bin, false, DateTime.UtcNow));
            CaptureRequest port = new CaptureRequest { Scenario = "a", Grid = "sl", Run = 1, Directory = Path.Combine(_root, "c"), Port = 70000 };
            Assert.Throws<CaptureRefusedException>(() => CaptureHelper.Prepare(port, _bin, false, DateTime.UtcNow));
        }

        [Test]
        public void Run_with_a_fake_program_that_stops_prints_the_reduce_command_and_the_credential_reminder()
        {
            FakeProgram("dumpcap", "exit 0");
            string old = Environment.GetEnvironmentVariable("PATH");
            Environment.SetEnvironmentVariable("PATH", _bin);
            try
            {
                StringWriter o = new StringWriter();
                StringWriter e = new StringWriter();
                int code = CaptureHelper.Run(Request(Path.Combine(_root, "c")), o, e);
                Assert.That(code, Is.Zero, e.ToString());
                Assert.That(o.ToString(), Does.Contain("halcyon-wire reduce"));
                Assert.That(o.ToString(), Does.Contain("--scenario walk-wall --grid halcyon --run 3"));
                Assert.That(o.ToString(), Does.Contain("delete"));
                Assert.That(o.ToString(), Does.Contain("credential"));
            }
            finally
            {
                Environment.SetEnvironmentVariable("PATH", old);
            }
        }

        [Test]
        public void A_permission_failure_says_how_to_grant_it_and_stops()
        {
            FakeProgram("dumpcap", "echo 'You do not have permission to capture on that device' >&2; exit 1");
            string old = Environment.GetEnvironmentVariable("PATH");
            Environment.SetEnvironmentVariable("PATH", _bin);
            try
            {
                StringWriter o = new StringWriter();
                StringWriter e = new StringWriter();
                int code = CaptureHelper.Run(Request(Path.Combine(_root, "c")), o, e);
                Assert.That(code, Is.EqualTo(1));
                Assert.That(e.ToString(), Does.Contain("wireshark"));
                Assert.That(e.ToString(), Does.Contain("sudo"));
                Assert.That(Directory.GetFiles(Path.Combine(_root, "c")), Is.Empty, "the empty file the helper made is removed when the capture could not start");
            }
            finally
            {
                Environment.SetEnvironmentVariable("PATH", old);
            }
        }
    }
}
