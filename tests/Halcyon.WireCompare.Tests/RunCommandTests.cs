using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.WireCompare.Capture;
using Halcyon.WireCompare.Leap;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// <c>halcyon-wire run</c> against stand-ins for the capture program and the viewer (brief 51 stage C): the checks, the order of what it starts, what it tells the owner, how it waits for the driver, how it stops the capture,
    /// the real reduce with the driver's log merged, what it leaves behind, and the attended-only rule. The capture is a synthetic pcapng written when the stand-in is interrupted; no process is started and no packet is captured.
    /// </summary>
    [TestFixture]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public class RunCommandTests
    {
        private const long Base = 1_700_000_000_000_000L;
        private static readonly UUID Agent = new UUID("11111111-2222-3333-4444-555555555555");
        private static readonly UUID Session = new UUID("66666666-7777-8888-9999-aaaaaaaaaaaa");

        private sealed class Fixture : IDisposable
        {
            public string Directory = Path.Combine(Path.GetTempPath(), "wire-run-" + Path.GetRandomFileName());
            public string Signatures = Path.Combine(Path.GetTempPath(), "wire-sig-" + Path.GetRandomFileName());
            public string Labels;
            public List<string> Calls = new List<string>();
            public List<string> Delays = new List<string>();
            public List<IReadOnlyList<string>> ViewerArguments = new List<IReadOnlyList<string>>();
            public List<string> Triggers = new List<string>();
            public StringWriter Output = new StringWriter(CultureInfo.InvariantCulture);
            public StringWriter Error = new StringWriter(CultureInfo.InvariantCulture);
            public string CommitNow = "abc1234";
            public bool CaptureDiesAtOnce;
            public Action<string> WhenWaiting;
            public CancellationTokenSource Cancel = new CancellationTokenSource();
            public DateTime Clock = new DateTime(2026, 11, 22, 12, 0, 0, DateTimeKind.Utc);
            public int Interrupts;
            public string CaptureFile;
            private bool _viewerExited;
            private int _polls;

            public Fixture()
            {
                System.IO.Directory.CreateDirectory(Directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                Labels = Path.Combine(Directory, "grids");
                File.WriteAllText(Labels, "halcyontest = halcyon\n");
                File.SetUnixFileMode(Labels, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            public void Status(int fsTest = 1, string grid = "halcyon", bool inWorld = true, int age = 2)
            {
                DriverStatus.Write(Directory, new DriverStatus { Viewer = "Firestorm-private 7.3.0.263231956", FsTest = fsTest, Grid = grid, InWorld = inWorld, Instance = "00112233445566ff", Updated = Clock.AddSeconds(-age) });
            }

            /// <summary>The synthetic capture: the viewer's packets at T 0 and the two markers an idle-60 run sends.</summary>
            public static byte[] Capture()
            {
                return new SessionBuilder()
                    .At(0).Out(Msg.UseCircuitCode(0xC0DE1234, Session, Agent), reliable: true)
                    .At(1000).Out(Msg.Chat(Agent, Session, "mark idle-start", 7041))
                    .At(60_000).Out(Msg.AgentUpdate(Agent, Session))
                    .At(5_000_000).Out(Msg.Chat(Agent, Session, "mark idle-end", 7041))
                    .ToPcapng();
            }

            /// <summary>What the driver would have written: a log of the scenario with its markers, a few viewer records and an outcome.</summary>
            public string WriteDriverLog(string scenario, string reason = "complete", string name = null)
            {
                string path = Path.Combine(Directory, name ?? scenario + "-20261122T120001Z-0.driver.jsonl");
                long clock = Base + 500;
                using (StreamWriter w = new StreamWriter(DriverLogWriter.CreatePrivate(path), new UTF8Encoding(false)))
                using (DriverLogWriter log = new DriverLogWriter(w, scenario, "halcyon", "Firestorm-private 7.3.0.263231956", true, () => clock += 100))
                {
                    log.Mark("idle-start");
                    ViewerUpdateTracker t = new ViewerUpdateTracker();
                    log.Viewer(Base + 20_000, t.Next(ViewerUpdateTests.Event(ViewerUpdateTests.At(0), ViewerUpdateTests.At(0), time: Base + 20_000)));
                    log.Viewer(Base + 40_000, t.Next(ViewerUpdateTests.Event(ViewerUpdateTests.At(0.3), ViewerUpdateTests.At(0.28), packet: 5001, time: Base + 40_000)));
                    log.Mark("idle-end");
                    log.Outcome(reason, 3, 2, 0, 0);
                }

                return path;
            }

            public RunDependencies Dependencies()
            {
                return new RunDependencies
                {
                    PrepareCapture = request =>
                    {
                        Calls.Add("prepare");
                        string path = Path.Combine(Directory, request.Scenario + "-" + request.Grid + "-" + request.Run.ToString(CultureInfo.InvariantCulture) + "-capture.pcapng");
                        using (new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }))
                        {
                        }

                        CaptureFile = path;
                        return new CapturePlan { Program = "capture-stand-in", Arguments = new[] { "-w", path }, FilePath = path, IsDumpcap = true };
                    },
                    StartCapture = plan =>
                    {
                        Calls.Add("capture");
                        bool exited = CaptureDiesAtOnce;
                        return new RunProcess
                        {
                            HasExited = () => exited,
                            Interrupt = () =>
                            {
                                Interrupts++;
                                Calls.Add("capture-stop");
                                if (!exited)
                                    File.WriteAllBytes(plan.FilePath, Capture());
                                exited = true;
                            },
                            Terminate = () => exited = true,
                            Kill = () => exited = true,
                            WaitForExit = _ => Task.FromResult(true),
                            Diagnostics = () => new[] { "dumpcap: You don't have permission to capture on that device" },
                        };
                    },
                    StartViewer = (viewer, arguments) =>
                    {
                        Calls.Add("viewer");
                        ViewerArguments.Add(arguments);
                        _viewerExited = false;
                        return new RunProcess { HasExited = () => _viewerExited, Interrupt = () => { }, Terminate = () => _viewerExited = true, Kill = () => _viewerExited = true, WaitForExit = _ => { _viewerExited = true; return Task.FromResult(true); } };
                    },
                    CurrentCommit = () => CommitNow,
                    SendTrigger = (path, line) =>
                    {
                        Triggers.Add(line);
                        return null;
                    },
                    Delay = (t, c) =>
                    {
                        Delays.Add(t.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture));
                        if (t < TimeSpan.FromSeconds(1))
                        {
                            _polls++;
                            Clock = Clock.Add(t);
                            WhenWaiting?.Invoke(_polls.ToString(CultureInfo.InvariantCulture));
                        }

                        return Task.CompletedTask;
                    },
                    UtcNow = () => Clock,
                    Reduce = (args, o, e) => Program.Run(args, o, e),
                    TriggerPath = "/run/user/test/halcyon-wire/control",
                    DefaultSignatureDirectory = Signatures,
                    Cancellation = Cancel.Token,
                };
            }

            public int Run(params string[] args)
            {
                return RunCommand.Execute(args, Output, Error, Dependencies());
            }

            public string[] Common(string scenario = "idle-60", string grid = "halcyon")
            {
                return new[] { scenario, "--grid", grid, "--dir", Directory, "--sig-dir", Signatures, "--grid-labels", Labels };
            }

            public void Dispose()
            {
                foreach (string d in new[] { Directory, Signatures })
                {
                    if (System.IO.Directory.Exists(d))
                        System.IO.Directory.Delete(d, true);
                }
            }
        }

        [Test]
        public void An_attended_run_with_the_patch_tells_the_owner_what_to_type_waits_for_the_driver_stops_the_capture_and_reduces_it_with_the_drivers_log_merged()
        {
            using Fixture f = new Fixture();
            f.Status();
            f.WhenWaiting = poll => { if (poll == "3") f.WriteDriverLog("idle-60"); };
            int code = f.Run(f.Common());
            Assert.That(code, Is.Zero, f.Error + f.Output.ToString());
            string output = f.Output.ToString();
            Assert.That(output, Does.Contain("Halcyon commit at capture time: abc1234"));
            Assert.That(output, Does.Contain("Capturing to "));
            Assert.That(output, Does.Contain("/wire idle-60"));
            Assert.That(f.Calls, Is.EqualTo(new[] { "prepare", "capture", "capture-stop" }), "no viewer is started in an attended run with one already attached");
            string signature = Path.Combine(f.Signatures, "idle-60-halcyon-1.jsonl");
            Assert.That(File.Exists(signature), Is.True);
            SignatureFile read = SignatureReader.Read(new StringReader(File.ReadAllText(signature)));
            Assert.That(read.Header.HalcyonCommit, Is.EqualTo("abc1234"));
            Assert.That(read.Header.Viewer, Is.EqualTo("Firestorm-private 7.3.0.263231956"));
            Assert.That(read.Header.Incomplete, Is.Null);
            Assert.That(read.Records.OfType<ViewerUpdateRecord>().Count(), Is.EqualTo(2));
            Assert.That(read.Records.OfType<MarkerRecord>().Select(m => m.Name), Is.EqualTo(new[] { "idle-start", "idle-end" }));
            Assert.That(output, Does.Contain("Viewer records: 2 merged, 0 outside the capture and dropped; 2 of 2 driver markers matched"));
        }

        [Test]
        public void The_capture_stays_where_the_helper_put_it_private_and_the_owner_is_told_to_delete_it_and_what_to_compare_next()
        {
            using Fixture f = new Fixture();
            f.Status();
            f.WhenWaiting = poll => { if (poll == "2") f.WriteDriverLog("idle-60"); };
            Assert.That(f.Run(f.Common()), Is.Zero);
            Assert.That(File.Exists(f.CaptureFile), Is.True, "the tool never deletes the owner's capture: it says so");
            Assert.That(File.GetUnixFileMode(f.CaptureFile), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            Assert.That(File.GetUnixFileMode(f.Directory), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
            string output = f.Output.ToString();
            Assert.That(output, Does.Contain("live credential").And.Contain("delete it now: rm \"" + f.CaptureFile + "\""));
            Assert.That(output, Does.Contain("halcyon-wire compare " + Path.Combine(f.Signatures, "idle-60-halcyon-1.jsonl") + " OTHER.jsonl --scenario idle-60"));
            Assert.That(f.Directory + Path.DirectorySeparatorChar + "idle-60-20261122T120001Z-0.driver.jsonl", Does.Not.Exist.Or.Not.Null, "(the driver log is next)");
            Assert.That(File.Exists(Path.Combine(f.Directory, "idle-60-20261122T120001Z-0.driver.jsonl")), Is.False, "the driver log holds a time of day and goes with the reduce");
            Assert.That(f.Error.ToString(), Is.Empty);
        }

        [Test]
        public void The_driver_log_is_kept_when_asked()
        {
            using Fixture f = new Fixture();
            f.Status();
            f.WhenWaiting = poll => { if (poll == "2") f.WriteDriverLog("idle-60"); };
            Assert.That(f.Run(f.Common().Append("--keep-driver-log").ToArray()), Is.Zero);
            Assert.That(File.Exists(Path.Combine(f.Directory, "idle-60-20261122T120001Z-0.driver.jsonl")), Is.True);
        }

        [Test]
        public void A_run_the_driver_could_not_finish_is_reduced_all_the_same_marked_incomplete_and_the_exit_code_says_so()
        {
            using Fixture f = new Fixture();
            f.Status();
            f.WhenWaiting = poll => { if (poll == "2") f.WriteDriverLog("idle-60", reason: "step-failed"); };
            Assert.That(f.Run(f.Common()), Is.EqualTo(1));
            SignatureFile read = SignatureReader.Read(new StringReader(File.ReadAllText(Path.Combine(f.Signatures, "idle-60-halcyon-1.jsonl"))));
            Assert.That(read.Header.Incomplete, Is.EqualTo("step-failed"));
            Assert.That(f.Output.ToString(), Does.Contain("INCOMPLETE (step-failed)"));
        }

        [Test]
        public void Without_the_patch_the_scenario_is_started_through_the_trigger_pipe()
        {
            using Fixture f = new Fixture();
            f.Status(fsTest: 0);
            f.WhenWaiting = poll => { if (poll == "2") f.WriteDriverLog("tp-short"); };
            Assert.That(f.Run(f.Common("tp-short")), Is.Zero, f.Error.ToString());
            Assert.That(f.Triggers, Is.EqualTo(new[] { "tp-short" }));
            Assert.That(f.Output.ToString(), Does.Contain("started through the trigger pipe"));
        }

        [Test]
        public void A_scenario_that_needs_the_patch_is_refused_when_the_driver_found_none_before_anything_starts()
        {
            using Fixture f = new Fixture();
            f.Status(fsTest: 0);
            Assert.That(f.Run(f.Common("walk-wall")), Is.EqualTo(1));
            Assert.That(f.Error.ToString(), Does.Contain("needs the patched viewer"));
            Assert.That(f.Calls, Is.Empty);
        }

        [Test]
        public void No_driver_an_avatar_not_in_the_world_and_a_grid_label_that_does_not_match_are_refused_before_the_capture_starts()
        {
            using (Fixture f = new Fixture())
            {
                Assert.That(f.Run(f.Common()), Is.EqualTo(1));
                Assert.That(f.Error.ToString(), Does.Contain("No driver is attached"));
                Assert.That(f.Calls, Is.Empty);
            }

            using (Fixture f = new Fixture())
            {
                f.Status(inWorld: false);
                Assert.That(f.Run(f.Common()), Is.EqualTo(1));
                Assert.That(f.Error.ToString(), Does.Contain("not in the world"));
                Assert.That(f.Calls, Is.Empty);
            }

            using (Fixture f = new Fixture())
            {
                f.Status(grid: "other");
                Assert.That(f.Run(f.Common()), Is.EqualTo(1));
                Assert.That(f.Error.ToString(), Does.Contain("grid-label file"));
                Assert.That(f.Calls, Is.Empty);
            }
        }

        [Test]
        public void A_capture_program_that_stops_at_once_is_reported_with_how_to_give_it_permission_and_nothing_is_reduced()
        {
            using Fixture f = new Fixture();
            f.Status();
            f.CaptureDiesAtOnce = true;
            Assert.That(f.Run(f.Common()), Is.EqualTo(1));
            Assert.That(f.Error.ToString(), Does.Contain("wireshark group").And.Contain("permission"));
            Assert.That(File.Exists(f.CaptureFile), Is.False, "the empty file the helper made is removed");
            Assert.That(f.Calls, Is.EqualTo(new[] { "prepare", "capture" }));
            Assert.That(System.IO.Directory.Exists(f.Signatures), Is.False);
        }

        [Test]
        public void A_signature_that_exists_is_never_replaced()
        {
            using Fixture f = new Fixture();
            f.Status();
            System.IO.Directory.CreateDirectory(f.Signatures);
            File.WriteAllText(Path.Combine(f.Signatures, "idle-60-halcyon-1.jsonl"), "precious");
            Assert.That(f.Run(f.Common()), Is.EqualTo(1));
            Assert.That(f.Error.ToString(), Does.Contain("another --run number"));
            Assert.That(File.ReadAllText(Path.Combine(f.Signatures, "idle-60-halcyon-1.jsonl")), Is.EqualTo("precious"));
            Assert.That(f.Calls, Is.Empty);
        }

        [Test]
        public void A_driver_that_never_finishes_ends_at_the_timeout_with_the_capture_stopped_and_kept_and_nothing_reduced()
        {
            using Fixture f = new Fixture();
            f.Status();
            Assert.That(f.Run(f.Common().Concat(new[] { "--timeout", "20" }).ToArray()), Is.EqualTo(1));
            Assert.That(f.Error.ToString(), Does.Contain("did not finish within 20 seconds"));
            Assert.That(f.Interrupts, Is.EqualTo(1), "the capture is stopped");
            Assert.That(File.Exists(f.CaptureFile), Is.True);
            Assert.That(f.Output.ToString(), Does.Contain("No driver log was written").And.Contain("Delete it"));
        }

        [Test]
        public void An_interrupt_stops_the_capture_and_reduces_nothing_and_says_where_the_capture_is()
        {
            using Fixture f = new Fixture();
            f.Status();
            f.WhenWaiting = poll => { if (poll == "2") f.Cancel.Cancel(); };
            Assert.That(f.Run(f.Common()), Is.EqualTo(1));
            Assert.That(f.Interrupts, Is.EqualTo(1));
            Assert.That(f.Output.ToString(), Does.Contain("Stopped. The capture is at ").And.Contain("was not reduced"));
            Assert.That(System.IO.Directory.Exists(f.Signatures), Is.False);
        }

        [Test]
        public void A_directory_inside_a_git_work_tree_is_refused()
        {
            using Fixture f = new Fixture();
            f.Status();
            string repo = RepositoryRoot();
            string[] args = { "idle-60", "--grid", "halcyon", "--dir", Path.Combine(repo, "artifacts", "wire-run-test"), "--sig-dir", f.Signatures };
            Assert.That(f.Run(args), Is.EqualTo(1));
            Assert.That(f.Error.ToString(), Does.Contain("inside a git work tree"));
            Assert.That(System.IO.Directory.Exists(Path.Combine(repo, "artifacts", "wire-run-test")), Is.False);
            Assert.That(f.Calls, Is.Empty);
        }

        private static string RepositoryRoot([CallerFilePath] string thisFile = "")
        {
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile), "..", ".."));
        }

        [Test]
        public void The_work_trees_commit_changing_during_the_run_is_warned_about_and_the_signature_says_the_one_at_the_start()
        {
            using Fixture f = new Fixture();
            f.Status();
            f.WhenWaiting = poll => { if (poll == "2") { f.WriteDriverLog("idle-60"); f.CommitNow = "def5678"; } };
            Assert.That(f.Run(f.Common()), Is.Zero);
            Assert.That(f.Output.ToString(), Does.Contain("the work tree's commit changed during the run (abc1234 at the start, def5678 now)"));
            Assert.That(File.ReadAllText(Path.Combine(f.Signatures, "idle-60-halcyon-1.jsonl")), Does.Contain("\"halcyon\":\"abc1234\""));
        }

        [Test]
        public void A_halcyon_run_with_no_commit_to_stamp_is_refused_and_another_grid_needs_none()
        {
            using (Fixture f = new Fixture())
            {
                f.Status();
                f.CommitNow = null;
                Assert.That(f.Run(f.Common()), Is.EqualTo(2));
                Assert.That(f.Error.ToString(), Does.Contain("--halcyon-commit"));
                Assert.That(f.Calls, Is.Empty);
            }

            using (Fixture f = new Fixture())
            {
                f.Status(grid: "sl");
                f.WhenWaiting = poll => { if (poll == "2") f.WriteDriverLog("idle-60"); };
                File.WriteAllText(f.Labels, "halcyontest = halcyon\n");
                Assert.That(f.Run(f.Common("idle-60", "sl")), Is.Zero, "an attended run on Second Life is what the tool is for: " + f.Error);
                Assert.That(f.Output.ToString(), Does.Not.Contain("Halcyon commit"));
            }
        }

        [Test]
        public void Several_runs_are_taken_one_after_the_other_each_with_its_own_capture_and_signature()
        {
            using Fixture f = new Fixture();
            f.Status();
            int n = 0;
            f.WhenWaiting = poll => { if (poll == "2" || poll == "5") f.WriteDriverLog("idle-60", name: "idle-60-2026112212000" + ++n + "Z-0.driver.jsonl"); };
            Assert.That(f.Run(f.Common().Concat(new[] { "--runs", "2", "--run", "3" }).ToArray()), Is.Zero, f.Error.ToString());
            Assert.That(File.Exists(Path.Combine(f.Signatures, "idle-60-halcyon-3.jsonl")), Is.True);
            Assert.That(File.Exists(Path.Combine(f.Signatures, "idle-60-halcyon-4.jsonl")), Is.True);
            Assert.That(f.Calls.Count(c => c == "capture"), Is.EqualTo(2));
        }

        // ---- A login run and an unattended one: the viewer is started by the tool ----

        [Test]
        public void An_attended_login_run_starts_the_capture_first_then_the_viewer_with_a_purge_and_the_scenario_and_no_credential()
        {
            using Fixture f = new Fixture();
            f.WhenWaiting = poll => { if (poll == "2") f.WriteDriverLog("login-cold"); };
            string viewer = ExecutableStandIn(f);
            Assert.That(f.Run(f.Common("login-cold").Concat(new[] { "--start-viewer", "--viewer", viewer }).ToArray()), Is.Zero, f.Error.ToString());
            Assert.That(f.Calls.Take(3), Is.EqualTo(new[] { "prepare", "capture", "viewer" }), "the capture first: nothing can be said before arrival, and the login is the capture");
            IReadOnlyList<string> args = f.ViewerArguments.Single();
            Assert.That(args, Does.Contain("--purge"));
            Assert.That(args, Does.Not.Contain("--autologin"));
            string leap = args[^1];
            Assert.That(ViewerLaunchTests.ViewerTokens(leap), Does.Contain("--attended").And.Contain("--scenario").And.Contain("login-cold"));
            Assert.That(f.Output.ToString(), Does.Contain("Log in by hand"));
        }

        [Test]
        public void An_unattended_run_started_with_the_viewer_starts_it_to_its_login_screen_with_no_login_option_and_tells_the_owner_to_log_in_themselves()
        {
            using Fixture f = new Fixture();
            f.WhenWaiting = poll => { if (poll == "2") f.WriteDriverLog("idle-60"); };
            string viewer = ExecutableStandIn(f);
            Assert.That(f.Run(f.Common().Concat(new[] { "--unattended", "--start-viewer", "--viewer", viewer }).ToArray()), Is.Zero, f.Error.ToString());
            IReadOnlyList<string> args = f.ViewerArguments.Single();
            Assert.That(args.Take(2), Is.EqualTo(new[] { "--grid", "halcyontest" }), "the viewer grid name comes from the grid-label file");
            string all = string.Join(" ", args.Take(args.Count - 1)).ToLowerInvariant();
            foreach (string forbidden in new[] { "autologin", "login", "password", "userlogininfo" })
                Assert.That(all, Does.Not.Contain(forbidden), forbidden);
            Assert.That(ViewerLaunchTests.ViewerTokens(args[^1]), Does.Contain("--unattended").And.Contain("idle-60"));
            Assert.That(f.Calls, Is.EqualTo(new[] { "prepare", "capture", "viewer", "capture-stop" }));
            Assert.That(f.Output.ToString(), Does.Contain("log in yourself").And.Contain("never logs in"));
        }

        [Test]
        public void An_unattended_run_on_a_viewer_the_owner_already_logged_in_on_a_named_grid_starts_the_scenario_through_the_trigger_pipe_and_starts_no_viewer()
        {
            using Fixture f = new Fixture();
            f.Status();
            f.WhenWaiting = poll => { if (poll == "2") f.WriteDriverLog("idle-60"); };
            Assert.That(f.Run(f.Common().Concat(new[] { "--unattended" }).ToArray()), Is.Zero, f.Error.ToString());
            Assert.That(f.Triggers, Is.EqualTo(new[] { "idle-60" }));
            Assert.That(f.ViewerArguments, Is.Empty, "the tool starts no viewer and so can start no login");
            Assert.That(f.Calls, Is.EqualTo(new[] { "prepare", "capture", "capture-stop" }));
        }

        [Test]
        public void An_unattended_run_needs_a_driver_that_is_there_fresh_logged_in_and_on_the_label()
        {
            using (Fixture f = new Fixture())
            {
                Assert.That(f.Run(f.Common().Concat(new[] { "--unattended" }).ToArray()), Is.EqualTo(1), "no driver at all");
                Assert.That(f.Error.ToString(), Does.Contain("No driver is attached"));
                Assert.That(f.Calls, Is.Empty);
            }

            using (Fixture f = new Fixture())
            {
                f.Status(age: 300);
                Assert.That(f.Run(f.Common().Concat(new[] { "--unattended" }).ToArray()), Is.EqualTo(1), "a status written five minutes ago is a file left behind");
                Assert.That(f.Error.ToString(), Does.Contain("old"));
                Assert.That(f.Calls, Is.Empty);
                Assert.That(f.Run(f.Common()), Is.EqualTo(1), "an attended run does not trust a stale status either");
                Assert.That(f.Calls, Is.Empty);
            }

            using (Fixture f = new Fixture())
            {
                f.Status(inWorld: false);
                Assert.That(f.Run(f.Common().Concat(new[] { "--unattended" }).ToArray()), Is.EqualTo(1));
                Assert.That(f.Error.ToString(), Does.Contain("already logged in"));
                Assert.That(f.Calls, Is.Empty);
            }

            using (Fixture f = new Fixture())
            {
                f.Status(grid: "other");
                Assert.That(f.Run(f.Common().Concat(new[] { "--unattended" }).ToArray()), Is.EqualTo(1));
                Assert.That(f.Triggers, Is.Empty);
                Assert.That(f.Calls, Is.Empty);
            }
        }

        [TestCase("magnum")]
        [TestCase("halcyontest.example.com")]
        [TestCase("local-dev")]
        public void A_viewer_grid_that_is_free_text_or_an_id_the_file_does_not_map_to_the_label_is_refused_before_anything_starts(string viewerGrid)
        {
            using Fixture f = new Fixture();
            string untouched = Path.Combine(Path.GetTempPath(), "wire-never-" + Path.GetRandomFileName());
            string[] args = { "idle-60", "--grid", "halcyon", "--dir", untouched, "--sig-dir", f.Signatures, "--grid-labels", f.Labels, "--unattended", "--start-viewer", "--viewer", "/bin/true", "--viewer-grid", viewerGrid };
            Assert.That(f.Run(args), Is.EqualTo(3), f.Error.ToString());
            Assert.That(f.Error.ToString(), Does.Contain("not free text"));
            Assert.That(f.Calls, Is.Empty);
            Assert.That(System.IO.Directory.Exists(untouched), Is.False);
        }

        [TestCase("other")]
        [TestCase("local")]
        [TestCase("magnum")]
        [TestCase("sl")]
        public void An_unattended_label_must_be_a_halcyon_label_the_file_names_and_nothing_else_is_even_asked_about_the_grid(string label)
        {
            using Fixture f = new Fixture();
            File.WriteAllText(f.Labels, "halcyontest = halcyon\nlocal-dev = local\nmagnum = magnum\nsomething = other\n");
            Assert.That(f.Run("idle-60", "--grid", label, "--dir", f.Directory, "--sig-dir", f.Signatures, "--grid-labels", f.Labels, "--unattended", "--start-viewer", "--viewer", "/bin/true"), Is.EqualTo(3), f.Error.ToString());
            Assert.That(f.Calls, Is.Empty);
        }

        [TestCase("sl")]
        [TestCase("SL")]
        [TestCase("agni")]
        [TestCase("secondlife")]
        [TestCase("second-life")]
        [TestCase("aditi")]
        [TestCase("sl-main")]
        [TestCase("slmain")]
        [TestCase("sl2")]
        [TestCase("linden")]
        public void An_unattended_run_for_second_life_is_refused_by_label_before_anything_is_created_started_or_written(string label)
        {
            using Fixture f = new Fixture();
            string untouched = Path.Combine(Path.GetTempPath(), "wire-never-" + Path.GetRandomFileName());
            string[] args = { "idle-60", "--grid", label.ToLowerInvariant(), "--dir", untouched, "--sig-dir", f.Signatures, "--unattended", "--viewer", "/bin/true", "--viewer-grid", "halcyontest" };
            Assert.That(f.Run(args), Is.EqualTo(3));
            Assert.That(f.Error.ToString(), Does.Contain("never log in to Second Life"));
            Assert.That(f.Calls, Is.Empty, "no capture and no viewer");
            Assert.That(System.IO.Directory.Exists(untouched), Is.False, "not even the results directory was made");
            Assert.That(System.IO.Directory.Exists(f.Signatures), Is.False);
        }

        [TestCase("agni")]
        [TestCase("Second Life")]
        [TestCase("aditi")]
        public void An_unattended_run_whose_viewer_grid_name_reads_as_second_life_is_refused_whatever_the_label_says(string viewerGrid)
        {
            using Fixture f = new Fixture();
            Assert.That(f.Run(f.Common().Concat(new[] { "--unattended", "--start-viewer", "--viewer", "/bin/true", "--viewer-grid", viewerGrid }).ToArray()), Is.EqualTo(3));
            Assert.That(f.Calls, Is.Empty);
            File.WriteAllText(f.Labels, "agni = halcyon\n");
            Assert.That(f.Run(f.Common().Concat(new[] { "--unattended", "--start-viewer", "--viewer", "/bin/true" }).ToArray()), Is.EqualTo(3), "a file line that makes agni a Halcyon grid does not make it one: it is ignored, and the file then names no grid for the label");
            Assert.That(f.Error.ToString(), Does.Contain("names Second Life's grid as another label").And.Contain("names no grid"));
            Assert.That(f.Calls, Is.Empty);
        }

        [Test]
        public void An_unattended_run_whose_label_file_names_no_grid_for_the_label_is_refused_and_one_with_no_viewer_to_start_is_a_usage_error()
        {
            using Fixture f = new Fixture();
            File.WriteAllText(f.Labels, "# no grids\n");
            Assert.That(f.Run(f.Common().Concat(new[] { "--unattended", "--start-viewer", "--viewer", "/bin/true" }).ToArray()), Is.EqualTo(3));
            Assert.That(f.Error.ToString(), Does.Contain("names no grid"));
            File.WriteAllText(f.Labels, "halcyontest = halcyon\n");
            Assert.That(f.Run(f.Common().Concat(new[] { "--unattended", "--start-viewer" }).ToArray()), Is.EqualTo(2), "no viewer named");
            Assert.That(f.Calls, Is.Empty);
        }

        [Test]
        public void A_label_file_a_stranger_can_write_to_is_not_read_so_no_unattended_run_goes_on()
        {
            using Fixture f = new Fixture();
            File.SetUnixFileMode(f.Labels, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupWrite);
            Assert.That(f.Run(f.Common().Concat(new[] { "--unattended", "--start-viewer", "--viewer", "/bin/true" }).ToArray()), Is.EqualTo(3));
            Assert.That(f.Error.ToString(), Does.Contain("not read").And.Contain("written by the group or others"));
            Assert.That(f.Calls, Is.Empty);
        }

        [Test]
        public void Arguments_that_are_wrong_are_a_usage_error_and_start_nothing()
        {
            using Fixture f = new Fixture();
            foreach (string[] bad in new[]
            {
                new string[0],
                new[] { "idle-60" },
                new[] { "no-such-scenario", "--grid", "halcyon", "--dir", f.Directory },
                new[] { "../idle-60", "--grid", "halcyon", "--dir", f.Directory },
                new[] { "idle-60", "--grid", "Hal Cyon", "--dir", f.Directory },
                new[] { "idle-60", "--grid", "halcyon", "--dir", f.Directory, "--runs", "0" },
                new[] { "idle-60", "--grid", "halcyon", "--dir", f.Directory, "--port", "70000" },
                new[] { "idle-60", "--grid", "halcyon", "--dir", f.Directory, "--bogus", "x" },
                new[] { "idle-60", "walk-wall", "--grid", "halcyon", "--dir", f.Directory },
            })
            {
                Assert.That(f.Run(bad), Is.EqualTo(2), string.Join(" ", bad));
            }

            Assert.That(f.Calls, Is.Empty);
        }

        [Test]
        public void The_timeout_covers_the_scenarios_waits_and_prompts_with_a_margin()
        {
            Halcyon.WireCompare.Kit.ScenarioFile idle = Halcyon.WireCompare.Kit.ScenarioKit.Find("idle-60");
            Assert.That(RunCommand.TimeoutSeconds(idle), Is.EqualTo(idle.DurationSeconds + 180));
            Halcyon.WireCompare.Kit.ScenarioFile login = Halcyon.WireCompare.Kit.ScenarioKit.Find("login-cold");
            Assert.That(RunCommand.TimeoutSeconds(login), Is.EqualTo(login.DurationSeconds + 300 + 180), "the world step's own timeout is waited for");
            Assert.That(RunCommand.TimeoutSeconds(Halcyon.WireCompare.Kit.ScenarioKit.Find("tp-short")), Is.GreaterThan(40 + 120));
        }

        private static string ExecutableStandIn(Fixture f)
        {
            string path = Path.Combine(f.Directory, "viewer-stand-in");
            File.WriteAllText(path, "#!/bin/sh\n");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return path;
        }
    }
}
