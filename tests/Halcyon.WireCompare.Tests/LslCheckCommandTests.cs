using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using Halcyon.WireCompare.Leap;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// <c>lsl-check</c> (brief 66 stage 3): the command line and its exit codes, the bundle, the waiting (against a stand-in driver that writes a check log and chat files as the real one does), the parse calls, the results naming, the fixture comparison, the
    /// register, resume and the summary. The checks folder, the register and the helper are fakes in a temporary folder; the real ones are never read, and no viewer, no driver and no grid are involved.
    /// </summary>
    [TestFixture]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public class LslCheckCommandTests
    {
        private LslCheckKit _kit;
        private DateTime _clock;

        [SetUp]
        public void SetUp()
        {
            _kit = new LslCheckKit();
            _clock = new DateTime(2026, 11, 23, 20, 0, 0, DateTimeKind.Utc);
        }

        [TearDown]
        public void TearDown()
        {
            _kit.Dispose();
        }

        private string[] Args(params string[] more)
        {
            return more.Concat(new[] { "--checks-dir", _kit.Checks, "--results-dir", _kit.Results, "--dir", _kit.Driver }).ToArray();
        }

        /// <summary>Runs the command; each wait is a step of the stand-in driver, called with the run id (the clock moves on by the wait).</summary>
        private (int code, string output, string error) Go(string[] args, params Action<string>[] steps)
        {
            int step = 0;
            LslCheckDependencies deps = _kit.Deps(() => _clock, t =>
            {
                _clock += t;
                if (step < steps.Length)
                    steps[step++](_kit.RunId());
            });
            StringWriter o = new StringWriter();
            StringWriter e = new StringWriter();
            int code = LslCheckCommand.Execute(args, o, e, deps);
            return (code, o.ToString(), e.ToString());
        }

        /// <summary>The stand-in driver's run of 08: the chat file, the header and the check line, and (unless <paramref name="final"/> is false) the last line that says the run is over.</summary>
        private Action<string> Json08(bool selfTestOk = true, string outcome = "complete", bool end = true, bool deleted = true, string grid = "sl", bool final = true)
        {
            return run =>
            {
                _kit.WriteChat(run, "08-lsl-json", string.Empty, LslCheckKit.HarnessChat(selfTestOk, end));
                _kit.AppendLog(run, LslCheckKit.LogHeader(run, grid), LslCheckKit.LogCheck("08-lsl-json", string.Empty, outcome, deleted: deleted));
                if (final)
                    _kit.AppendLog(run, LslCheckKit.LogOutcome(outcome));
            };
        }

        private Action<string> Gap()
        {
            return run =>
            {
                _kit.WriteChat(run, "63-lsl-gap", string.Empty, "P|gap-probe 3|ready\nG|a|one\nD|%20debug\nG|done|touch again\n");
                _kit.AppendLog(run, LslCheckKit.LogCheck("63-lsl-gap", string.Empty, "complete", 4), LslCheckKit.LogOutcome("complete"));
            };
        }

        private static void Outcome(LslCheckKit kit, string run, string outcome)
        {
            kit.AppendLog(run, LslCheckKit.LogOutcome(outcome));
        }

        // ---- the command line ----

        [Test]
        public void A_checks_folder_that_does_not_exist_says_what_was_looked_for_and_not_that_a_description_is_bad()
        {
            string missing = Path.Combine(_kit.Checks, "no-such-folder");
            (int code, string output, string error) = Go(new[] { "list", "--checks-dir", missing, "--results-dir", _kit.Results, "--dir", _kit.Driver });
            Assert.That(code, Is.EqualTo(2));
            Assert.That(error, Does.Contain("does not exist"));
            Assert.That(error, Does.Contain("Looked for: " + missing));
            Assert.That(error, Does.Not.Contain("closed form"));
        }

        [Test]
        public void There_is_no_unattended_option_and_asking_for_one_is_refused_with_exit_3_before_anything_is_read()
        {
            var (code, output, error) = Go(new[] { "new", "--grid", "sl", "--unattended", "--checks-dir", "/nonexistent" });
            Assert.That(code, Is.EqualTo(3));
            Assert.That(error, Does.Contain("no --unattended").And.Contain("/wire check"));
            Assert.That(Directory.GetFiles(_kit.Driver), Is.Empty);
        }

        [TestCase("secondlife")]
        [TestCase("agni")]
        [TestCase("sl2")]
        [TestCase("sl-main")]
        public void A_label_that_reads_as_second_life_but_is_not_sl_or_sl_beta_is_refused_with_exit_3(string label)
        {
            var (code, _, error) = Go(Args("new", "--grid", label.ToLowerInvariant()));
            Assert.That(code, Is.EqualTo(3), error);
            Assert.That(Directory.GetFiles(_kit.Driver), Is.Empty);
        }

        [TestCase("other")]
        [TestCase("local")]
        [TestCase("halcyonx")]
        [TestCase("Bad Label")]
        public void A_label_that_is_neither_second_life_nor_halcyon_is_a_bad_command_line(string label)
        {
            Assert.That(Go(Args("new", "--grid", label)).code, Is.EqualTo(2));
        }

        [Test]
        public void The_command_line_mistakes_are_exit_2_and_nothing_is_written()
        {
            Assert.That(Go(Args("new")).code, Is.EqualTo(2), "no --grid");
            Assert.That(Go(new[] { "new", "--grid", "sl", "--dir", _kit.Driver }).code, Is.EqualTo(2), "no checks folder");
            Assert.That(Go(Args("--grid", "sl")).code, Is.EqualTo(2), "no check names");
            Assert.That(Go(Args("no-such-check", "--grid", "sl")).code, Is.EqualTo(2), "an unknown check");
            Assert.That(Go(Args("new", "--grid", "sl", "--bogus", "x")).code, Is.EqualTo(2), "an unknown option");
            Assert.That(Go(Args("new", "--grid", "sl", "--resume")).code, Is.EqualTo(2), "--resume takes no ids");
            Assert.That(Go(new[] { "new", "--grid", "sl", "--checks-dir", _kit.Checks, "--results-dir", Path.Combine(_kit.Root, "none"), "--dir", _kit.Driver }).code, Is.EqualTo(2), "no results folder");
            Assert.That(Directory.GetFiles(_kit.Driver), Is.Empty);
        }

        [Test]
        public void The_checks_folder_comes_from_the_environment_when_the_option_is_not_given()
        {
            LslCheckDependencies deps = _kit.Deps();
            LslCheckDependencies viaEnv = new LslCheckDependencies { GetEnvironment = n => n == "HALCYON_SL_CHECKS" ? _kit.Checks : null, Home = deps.Home, RunPython = deps.RunPython, Sleep = deps.Sleep, UtcNow = deps.UtcNow, LocalNow = deps.LocalNow, Random = deps.Random, RepositoryRoot = deps.RepositoryRoot };
            StringWriter o = new StringWriter();
            Assert.That(LslCheckCommand.Execute(new[] { "list", "--results-dir", _kit.Results }, o, new StringWriter(), viaEnv), Is.Zero);
            Assert.That(o.ToString(), Does.Contain("08-lsl-json"));
        }

        [Test]
        public void A_bad_description_refuses_the_whole_catalogue_names_the_file_and_makes_no_bundle()
        {
            File.WriteAllText(Path.Combine(_kit.Checks, "requests", "63-lsl-gap", "check.json"), "{}");
            var (code, _, error) = Go(Args("08-lsl-json", "--grid", "sl", "--bundle-only"));
            Assert.That(code, Is.EqualTo(2));
            Assert.That(error, Does.Contain("requests/63-lsl-gap/check.json").And.Contain("whole catalogue"));
            Assert.That(Directory.GetFiles(_kit.Driver), Is.Empty);
        }

        // ---- list ----

        [Test]
        public void List_shows_each_check_its_register_status_what_it_needs_and_what_is_by_hand_and_needs_no_grid()
        {
            var (code, output, _) = Go(new[] { "list", "--checks-dir", _kit.Checks, "--results-dir", _kit.Results });
            Assert.That(code, Is.Zero);
            Assert.That(output, Does.Contain("08-lsl-json  Title of 08-lsl-json  [harness, 1 run, up to 15 min]  register: Requested"));
            Assert.That(output, Does.Contain("needs: a place to build"));
            Assert.That(output, Does.Contain("by hand: step 2l stays by hand"));
            Assert.That(output, Does.Contain("52-object-limits").And.Contain("[probe, 2 runs, up to 10 min]  register: Run"));
            Assert.That(output, Does.Contain("By hand (no check description): 20-manual-only"));
        }

        [Test]
        public void List_without_a_register_still_lists_the_checks_and_says_so()
        {
            File.Delete(Path.Combine(_kit.Results, "README.md"));
            var (code, output, _) = Go(new[] { "list", "--checks-dir", _kit.Checks, "--results-dir", _kit.Results });
            Assert.That(code, Is.Zero);
            Assert.That(output, Does.Contain("08-lsl-json").And.Contain("no register"));
        }

        // ---- the bundle ----

        [Test]
        public void Bundle_only_writes_a_private_bundle_prints_its_path_and_size_starts_nothing_and_calls_the_helper_without_a_shell()
        {
            var (code, output, _) = Go(Args("08-lsl-json", "63-lsl-gap", "--grid", "sl", "--bundle-only"));
            Assert.That(code, Is.Zero);
            string bundle = Directory.GetFiles(_kit.Driver, "*.bundle.json").Single();
            Assert.That(output, Does.Contain(bundle).And.Contain("bytes, 2 checks").And.Contain("Nothing is started"));
            Assert.That(File.GetUnixFileMode(bundle), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            string run = Path.GetFileName(bundle).Replace(".bundle.json", string.Empty);
            Assert.That(run, Is.EqualTo("20261123T200000Z-abcd0123"));
            CheckBundle b = CheckBundle.Parse(File.ReadAllBytes(bundle), run);
            Assert.That(b.Checks.Select(c => c.Id), Is.EqualTo(new[] { "08-lsl-json", "63-lsl-gap" }));
            Assert.That(b.Checks[0].Notecards.Select(n => n.Name), Is.EqualTo(new[] { "cases-00", "cases-01", "cases-02" }));
            Assert.That(b.Checks[0].Notecards[0].Text, Does.Contain("st-001"));
            Assert.That(b.Checks[0].Script.Text, Does.StartWith("// harness built from json.lsl"));
            Assert.That(b.Checks[0].PlanBKit, Is.EqualTo("plain-kit"));
            Assert.That(b.Checks[1].Script.Name, Is.EqualTo("gap-probe"), "a probe's script is named by its file stem");
            Assert.That(b.Checks[1].Notecards.Select(n => n.Name), Is.EqualTo(new[] { "gap-note" }));
            Assert.That(b.Checks[1].Script.Text, Does.Contain("P|gap-probe 3|ready"));

            (string python, string[] args, string cwd) call = _kit.Calls.Single();
            Assert.That(call.python, Is.EqualTo("python3"));
            Assert.That(call.args, Is.EqualTo(new[] { "-I", Path.Combine(Path.GetFullPath(_kit.Checks), "sl_checks.py"), "harness", Path.Combine(Path.GetFullPath(_kit.Checks), "suites", "json.lsl"), Path.Combine(_kit.Driver, run + "-08-lsl-json.lsl") }));
            Assert.That(File.Exists(call.args[4]), Is.False, "the built harness file is removed once read");
            Assert.That(File.Exists(Path.Combine(_kit.Driver, "lsl-check.state.json")), Is.False, "nothing was started, so there is nothing to resume");
        }

        [Test]
        public void The_python_given_with_python_is_the_one_started()
        {
            Go(Args("08-lsl-json", "--grid", "sl", "--bundle-only", "--python", "/opt/py/python3.14"));
            Assert.That(_kit.Calls.Single().python, Is.EqualTo("/opt/py/python3.14"));
        }

        [Test]
        public void A_helper_that_fails_to_build_a_harness_ends_the_command_with_exit_1_and_no_bundle()
        {
            _kit.FailWith = 3;
            var (code, _, error) = Go(Args("08-lsl-json", "--grid", "sl", "--bundle-only"));
            Assert.That(code, Is.EqualTo(1));
            Assert.That(error, Does.Contain("08-lsl-json: the helper did not build the harness (exit 3)"));
            Assert.That(Directory.GetFiles(_kit.Driver, "*.bundle.json"), Is.Empty);
            Assert.That(Directory.GetFiles(_kit.Driver, "*.lsl"), Is.Empty);
        }

        [Test]
        public void A_case_file_over_the_notecard_limit_is_refused_before_anything_is_written()
        {
            File.WriteAllText(Path.Combine(_kit.Checks, "requests", "08-lsl-json", "cases-02.txt"), new string('x', 63_001));
            var (code, _, error) = Go(Args("08-lsl-json", "--grid", "sl", "--bundle-only"));
            Assert.That(code, Is.EqualTo(1));
            Assert.That(error, Does.Contain("cases-02.txt").And.Contain("63,000"));
            Assert.That(Directory.GetFiles(_kit.Driver, "*.bundle.json"), Is.Empty);
        }

        [Test]
        public void The_bundle_is_for_the_grid_asked_and_a_beta_bundle_says_so()
        {
            Go(Args("08-lsl-json", "--grid", "sl-beta", "--bundle-only"));
            string bundle = Directory.GetFiles(_kit.Driver, "*.bundle.json").Single();
            Assert.That(CheckBundle.Parse(File.ReadAllBytes(bundle), "20261123T200000Z-abcd0123").Grid, Is.EqualTo("sl-beta"));
        }

        [Test]
        public void New_is_the_requested_rows_and_all_is_every_description_in_the_order_of_the_order_key()
        {
            Go(Args("new", "--grid", "sl", "--bundle-only"));
            string run = "20261123T200000Z-abcd0123";
            Assert.That(CheckBundle.Parse(File.ReadAllBytes(Path.Combine(_kit.Driver, run + ".bundle.json")), run).Checks.Select(c => c.Id), Is.EqualTo(new[] { "08-lsl-json", "63-lsl-gap" }));
            _clock = _clock.AddMinutes(5);
            Go(Args("all", "--grid", "sl", "--bundle-only"));
            run = "20261123T200500Z-abcd0123";
            Assert.That(CheckBundle.Parse(File.ReadAllBytes(Path.Combine(_kit.Driver, run + ".bundle.json")), run).Checks.Select(c => c.Id), Is.EqualTo(new[] { "08-lsl-json", "63-lsl-gap", "52-object-limits" }));
        }

        // ---- starting and waiting ----

        [Test]
        public void It_prints_the_plan_the_needs_the_hand_work_and_the_one_line_to_type_and_types_nothing_itself()
        {
            var (code, output, _) = Go(Args("new", "--grid", "sl"), Json08(final: false), Gap());
            Assert.That(output, Does.Contain("lsl-check 20261123T200000Z-abcd0123 on sl: 2 checks, 2 runs, up to 20 min"));
            Assert.That(output, Does.Contain("1. 08-lsl-json").And.Contain("needs: a place to build"));
            Assert.That(output, Does.Contain("by hand: step 2l stays by hand"));
            Assert.That(output, Does.Contain("In the viewer, type: /wire check"));
            Assert.That(output, Does.Contain("good for 15 minutes"));
            Assert.That(code, Is.Zero);
        }

        [Test]
        public void No_check_log_in_ten_minutes_is_exit_4_nothing_started()
        {
            var (code, output, _) = Go(Args("new", "--grid", "sl"));
            Assert.That(code, Is.EqualTo(4));
            Assert.That(output, Does.Contain("Nothing started").And.Contain("/wire check"));
            Assert.That(_clock - new DateTime(2026, 11, 23, 20, 0, 0, DateTimeKind.Utc), Is.GreaterThan(TimeSpan.FromMinutes(10)).And.LessThan(TimeSpan.FromMinutes(11)));
        }

        [Test]
        public void The_tool_waits_the_ten_minutes_through_the_injected_clock_and_not_a_second_less()
        {
            int waits = 0;
            LslCheckDependencies deps = _kit.Deps(() => _clock, t =>
            {
                _clock += t;
                waits++;
            }, TimeSpan.FromMinutes(2));
            Assert.That(LslCheckCommand.Execute(Args("new", "--grid", "sl"), new StringWriter(), new StringWriter(), deps), Is.EqualTo(4));
            Assert.That(waits, Is.InRange(119, 122));
        }

        // ---- a complete run ----

        [Test]
        public void A_complete_run_is_parsed_compared_with_the_fixture_marked_in_the_register_and_summarised_with_exit_0()
        {
            var (code, output, error) = Go(Args("new", "--grid", "sl"), Json08(final: false), Gap());
            Assert.That(code, Is.Zero, output + error);
            string run = "20261123T200000Z-abcd0123";

            // The parse call: exactly the helper's arguments, the chat file and a new results file, the self-test first.
            (string python, string[] args, string cwd) parse = _kit.Calls.Single(c => c.args[2] == "parse");
            string checks = Path.GetFullPath(_kit.Checks);
            Assert.That(parse.args, Is.EqualTo(new[]
            {
                "-I", Path.Combine(checks, "sl_checks.py"), "parse", Path.Combine(_kit.Driver, run + "-08-lsl-json.chat.txt"), Path.Combine(_kit.Results, "08-lsl-json-2026-11-23.json"),
                "--cases", Path.Combine(checks, "selftest-cases.txt"), Path.Combine(checks, "requests", "08-lsl-json", "cases-01.txt"), Path.Combine(checks, "requests", "08-lsl-json", "cases-02.txt"),
            }));
            Assert.That(File.Exists(Path.Combine(_kit.Results, "08-lsl-json-2026-11-23.json")), Is.True);

            Assert.That(output, Does.Contain("08-lsl-json: complete, 3/3, self-test ok, known answers 1/1, fixture: same 2, changed 0, not in the fixture 1, missing now 1, 08-lsl-json-2026-11-23.json"));
            Assert.That(output, Does.Contain("63-lsl-gap: complete, 4 lines kept as said, 63-lsl-gap-2026-11-23.lines.txt and 63-lsl-gap-2026-11-23.md"));
            Assert.That(output, Does.Contain("by hand:").And.Contain("step 2l stays by hand").And.Contain("20-manual-only"));
            Assert.That(output, Does.Contain("next: reconcile the rows marked Run"));
            Assert.That(output, Does.Not.Contain("left in the world"));
            Assert.That(output, Does.Not.Contain(LslCheckKit.Region), "no text of any line reaches the terminal");

            // The lines of a probe that says its answers in lines of its own are kept as said, with a stub for the steps by hand.
            Assert.That(File.ReadAllText(Path.Combine(_kit.Results, "63-lsl-gap-2026-11-23.lines.txt")), Is.EqualTo("P|gap-probe 3|ready\nG|a|one\nD|%20debug\nG|done|touch again\n"));
            string stub = File.ReadAllText(Path.Combine(_kit.Results, "63-lsl-gap-2026-11-23.md"));
            Assert.That(stub, Does.Contain("run on sl").And.Contain("viewer Test Viewer 7.3.0").And.Contain("probe gap-probe 3|ready").And.Contain("Still to do by hand: step 2l stays by hand"));

            // The register: two cells of two rows.
            string register = File.ReadAllText(Path.Combine(_kit.Results, "README.md"));
            Assert.That(register, Does.Contain("**Run** (2026-11-23, halcyon-wire lsl-check): 3/3 cases, complete, self-test passed, known answers 1/1; before: **Requested** (2026-11-22): 925 cases | `08-lsl-json-2026-11-23.json` |"));
            Assert.That(register, Does.Contain("**Run** (2026-11-23, halcyon-wire lsl-check): script part complete, 4 lines kept as said (63-lsl-gap-2026-11-23.lines.txt); by hand: step 2l stays by hand; before: **Requested** (2026-11-21) | `63-lsl-gap-2026-11-23.lines.txt`, `63-lsl-gap-2026-11-23.md` |"));
            string[] was = LslCheckKit.Register().Split('\n');
            string[] now = register.Split('\n');
            Assert.That(now.Where((l, i) => l != was[i]).Count(), Is.EqualTo(2));

            // The state of the run.
            Assert.That(File.ReadAllText(Path.Combine(_kit.Driver, "lsl-check.state.json")), Does.Contain("\"outcome\":\"complete\"").And.Not.Contain("not-run"));
            Assert.That(File.GetUnixFileMode(Path.Combine(_kit.Driver, "lsl-check.state.json")), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
        }

        [Test]
        public void A_changed_answer_is_listed_and_no_fixture_is_changed()
        {
            string fixture = Path.Combine(_kit.Repo, "tests", "Halcyon.Scripting.Tests", "Fixtures", "lsl-json.txt");
            File.WriteAllText(fixture, "j-001|llX|s:a\ti:7\tMeasured\nj-002|llX|s:b\tf:2.5\tMeasured\nj-003|llX|s:c\ts:c\tMeasured\n");
            string before = File.ReadAllText(fixture);
            var (code, output, _) = Go(Args("08-lsl-json", "--grid", "sl"), Json08());
            Assert.That(output, Does.Contain("fixture: same 2, changed 1"));
            Assert.That(output, Does.Contain("changed since recorded: j-001: recorded i:7, now i:1"));
            Assert.That(output, Does.Contain("finding for the reconcile step"));
            Assert.That(File.ReadAllText(fixture), Is.EqualTo(before));
            Assert.That(code, Is.Zero, "a change is a finding, not a failure of the run");
        }

        [Test]
        public void No_compare_leaves_the_fixture_out_and_no_register_leaves_the_register_alone()
        {
            var (code, output, _) = Go(Args("08-lsl-json", "--grid", "sl", "--no-compare", "--no-register"), Json08());
            Assert.That(code, Is.Zero);
            Assert.That(output, Does.Contain("fixture: none"));
            Assert.That(File.ReadAllText(Path.Combine(_kit.Results, "README.md")), Is.EqualTo(LslCheckKit.Register()));
        }

        [Test]
        public void A_second_run_on_the_same_day_gets_a_dash_2_and_the_first_results_are_untouched()
        {
            Go(Args("08-lsl-json", "--grid", "sl", "--no-register"), Json08());
            string first = File.ReadAllText(Path.Combine(_kit.Results, "08-lsl-json-2026-11-23.json"));
            _clock = _clock.AddMinutes(30);
            Go(Args("08-lsl-json", "--grid", "sl", "--no-register"), Json08());
            Assert.That(File.Exists(Path.Combine(_kit.Results, "08-lsl-json-2026-11-23-2.json")), Is.True);
            Assert.That(File.ReadAllText(Path.Combine(_kit.Results, "08-lsl-json-2026-11-23.json")), Is.EqualTo(first));
        }

        [Test]
        public void A_failed_self_test_is_said_first_and_the_register_is_not_marked_and_the_exit_is_1()
        {
            var (code, output, _) = Go(Args("08-lsl-json", "--grid", "sl"), Json08(selfTestOk: false));
            Assert.That(code, Is.EqualTo(1));
            Assert.That(output, Does.Contain("self-test FAILED"));
            Assert.That(output.IndexOf("SETUP FAILED", StringComparison.Ordinal), Is.GreaterThan(0));
            Assert.That(File.ReadAllText(Path.Combine(_kit.Results, "README.md")), Is.EqualTo(LslCheckKit.Register()));
            Assert.That(output, Does.Not.Contain("next: reconcile"));
        }

        [Test]
        public void A_chat_with_no_end_line_is_not_complete_and_is_not_marked()
        {
            var (code, output, _) = Go(Args("08-lsl-json", "--grid", "sl"), Json08(end: false));
            Assert.That(code, Is.EqualTo(1));
            Assert.That(output, Does.Contain("the chat has no complete end"));
            Assert.That(File.ReadAllText(Path.Combine(_kit.Results, "README.md")), Is.EqualTo(LslCheckKit.Register()));
        }

        // ---- outcomes with nothing to parse ----

        [TestCase("refused")]
        [TestCase("no-capability")]
        [TestCase("rez-failed")]
        [TestCase("uncompiled")]
        [TestCase("no-start")]
        public void A_run_that_never_got_going_has_nothing_to_parse_and_the_summary_says_so(string outcome)
        {
            var (code, output, _) = Go(Args("08-lsl-json", "--grid", "sl"), run =>
            {
                _kit.AppendLog(run, LslCheckKit.LogHeader(run, "sl"), LslCheckKit.LogCheck("08-lsl-json", string.Empty, outcome, 0), LslCheckKit.LogOutcome(outcome));
            });
            Assert.That(code, Is.EqualTo(1));
            Assert.That(output, Does.Contain("08-lsl-json: " + outcome + ", nothing to parse"));
            Assert.That(_kit.Calls.Any(c => c.args[2] == "parse"), Is.False);
            Assert.That(Directory.GetFiles(_kit.Results).Select(Path.GetFileName), Is.EqualTo(new[] { "README.md" }));
        }

        [Test]
        public void A_missing_or_an_empty_chat_file_for_a_run_that_could_have_one_is_said_and_never_parsed()
        {
            var (_, output, _) = Go(Args("08-lsl-json", "--grid", "sl"), run =>
            {
                _kit.AppendLog(run, LslCheckKit.LogHeader(run, "sl"), LslCheckKit.LogCheck("08-lsl-json", string.Empty, "timeout", 0), LslCheckKit.LogOutcome("timeout"));
            });
            Assert.That(output, Does.Contain("no chat file or an empty one: nothing to parse"));

            _clock = _clock.AddMinutes(30);
            var (_, output2, _) = Go(Args("08-lsl-json", "--grid", "sl"), run =>
            {
                _kit.WriteChat(run, "08-lsl-json", string.Empty, string.Empty);
                _kit.AppendLog(run, LslCheckKit.LogHeader(run, "sl"), LslCheckKit.LogCheck("08-lsl-json", string.Empty, "stalled", 0), LslCheckKit.LogOutcome("stalled"));
            });
            Assert.That(output2, Does.Contain("no chat file or an empty one: nothing to parse"));
            Assert.That(_kit.Calls.Any(c => c.args[2] == "parse"), Is.False);
        }

        [Test]
        public void A_stopped_run_still_has_its_partial_chat_parsed_and_is_not_marked_and_the_object_left_in_the_world_is_named()
        {
            var (code, output, _) = Go(Args("08-lsl-json", "--grid", "sl"), run =>
            {
                _kit.WriteChat(run, "08-lsl-json", string.Empty, "H|harness|suite=json\nR|j-001|1/1|i:1\n");
                _kit.AppendLog(run, LslCheckKit.LogHeader(run, "sl"), LslCheckKit.LogCheck("08-lsl-json", string.Empty, "stopped", 2, deleted: false), LslCheckKit.LogOutcome("stopped"));
            });
            Assert.That(code, Is.EqualTo(1));
            Assert.That(output, Does.Contain("08-lsl-json: stopped, 1/3"));
            Assert.That(output, Does.Contain("left in the world (delete by hand): halcyon-check 08-lsl-json (08-lsl-json)"));
            Assert.That(File.ReadAllText(Path.Combine(_kit.Results, "README.md")), Is.EqualTo(LslCheckKit.Register()));
        }

        [Test]
        public void A_parse_that_fails_keeps_the_chat_file_leaves_no_results_file_and_says_so()
        {
            LslCheckDependencies deps = _kit.Deps(() => _clock, t =>
            {
                _clock += t;
                Json08()(_kit.RunId());
            });
            LslCheckDependencies failing = new LslCheckDependencies
            {
                UtcNow = deps.UtcNow, LocalNow = deps.LocalNow, Sleep = deps.Sleep, Random = deps.Random, RepositoryRoot = deps.RepositoryRoot, GetEnvironment = deps.GetEnvironment, Home = deps.Home,
                RunPython = (p, a, c) => a[2] == "parse" ? new PythonResult { ExitCode = 2 } : _kit.Python(p, a, c),
            };
            StringWriter o = new StringWriter();
            int code = LslCheckCommand.Execute(Args("08-lsl-json", "--grid", "sl"), o, new StringWriter(), failing);
            Assert.That(code, Is.EqualTo(1));
            Assert.That(o.ToString(), Does.Contain("could not parse the chat file (exit 2)").And.Contain(".chat.txt"));
            Assert.That(Directory.GetFiles(_kit.Results).Select(Path.GetFileName), Is.EqualTo(new[] { "README.md" }));
        }

        // ---- the first real run's findings: what is said about a run that did not complete ----

        private (int code, string output, string error) GoOne(string id, string outcome, int lines = 0, bool deleted = true, int created = 3, int dropped = 0, string reason = null, string chat = null, bool nullReason = false)
        {
            return Go(Args(id, "--grid", "sl-beta"), run =>
            {
                if (chat != null)
                    _kit.WriteChat(run, id, string.Empty, chat);
                _kit.AppendLog(run, LslCheckKit.LogHeader(run, "sl-beta"), LslCheckKit.LogCheck(id, string.Empty, outcome, lines, deleted, created, dropped, reason, nullReason), LslCheckKit.LogOutcome(outcome));
            });
        }

        [Test]
        public void An_object_is_said_to_be_left_in_the_world_only_when_something_was_created_in_it_and_it_was_not_deleted()
        {
            var (_, output, _) = Go(Args("08-lsl-json", "63-lsl-gap", "--grid", "sl-beta"), run =>
            {
                _kit.AppendLog(run, LslCheckKit.LogHeader(run, "sl-beta"),
                    LslCheckKit.LogCheck("08-lsl-json", string.Empty, "rez-failed", 0, deleted: false, created: 0, reason: "kit-folder-missing"),
                    LslCheckKit.LogCheck("63-lsl-gap", string.Empty, "stopped", 0, deleted: false, created: 2),
                    LslCheckKit.LogOutcome("rez-failed"));
            });
            Assert.That(output, Does.Contain("left in the world (delete by hand): halcyon-check 63-lsl-gap (63-lsl-gap)"));
            Assert.That(output, Does.Not.Contain("halcyon-check 08-lsl-json"), "nothing was created for the run that never rezzed anything");
        }

        [Test]
        public void No_object_is_left_in_the_world_when_nothing_was_created_or_it_was_deleted()
        {
            var (_, output, _) = GoOne("08-lsl-json", "rez-failed", 0, deleted: false, created: 0, reason: "kit-folder-missing");
            Assert.That(output, Does.Not.Contain("left in the world"));
            var (_, output2, _) = GoOne("63-lsl-gap", "fault", 0, deleted: true, created: 1, reason: "too-soon");
            Assert.That(output2, Does.Not.Contain("left in the world"));
        }

        [Test]
        public void A_missing_kit_folder_is_said_once_after_the_list_with_the_checks_it_stopped_and_the_way_out()
        {
            var (_, output, _) = Go(Args("08-lsl-json", "63-lsl-gap", "--grid", "sl-beta"), run =>
            {
                _kit.AppendLog(run, LslCheckKit.LogHeader(run, "sl-beta"),
                    LslCheckKit.LogCheck("08-lsl-json", string.Empty, "rez-failed", 0, deleted: false, created: 0, reason: "kit-folder-missing"),
                    LslCheckKit.LogCheck("63-lsl-gap", string.Empty, "rez-failed", 0, deleted: false, created: 0, reason: "kit-folder-missing"),
                    LslCheckKit.LogOutcome("rez-failed"));
            });
            string sentence = "the kit folder \"Halcyon LSL checks\" was not found in My Inventory: nothing was rezzed for 08-lsl-json, 63-lsl-gap; make the folder (the guide's chapter on running the Second Life LSL checks) or run the checks that need no kit";
            Assert.That(output, Does.Contain(sentence));
            Assert.That(output.Split(sentence).Length, Is.EqualTo(2), "said once");
            Assert.That(output, Does.Contain("08-lsl-json: rez-failed, nothing to parse"), "the line says the outcome; the sentence says why");
            Assert.That(output, Does.Not.Contain("kit-folder-missing"));
        }

        [Test]
        public void The_code_of_a_fault_or_a_failed_rez_is_printed_next_to_the_outcome_and_never_free_text()
        {
            var (_, output, _) = GoOne("08-lsl-json", "fault", 0, reason: "too-soon");
            Assert.That(output, Does.Contain("08-lsl-json: fault (too-soon), nothing to parse"));
            var (_, output2, _) = GoOne("63-lsl-gap", "rez-failed", 0, created: 0, reason: "kit-item-missing");
            Assert.That(output2, Does.Contain("63-lsl-gap: rez-failed (kit-item-missing), nothing to parse"));
            var (_, output3, _) = GoOne("08-lsl-json", "no-capability", 0, created: 0, reason: "no-capability");
            Assert.That(output3, Does.Contain("08-lsl-json: no-capability (no-capability), nothing to parse"));
        }

        [Test]
        public void A_log_of_an_older_driver_with_no_reason_and_a_reason_of_null_are_both_read_and_a_reason_outside_the_closed_set_is_never_shown()
        {
            var (_, older, _) = GoOne("08-lsl-json", "fault", 0);
            Assert.That(older, Does.Contain("08-lsl-json: fault, nothing to parse"));
            var (_, nulled, _) = GoOne("63-lsl-gap", "fault", 0, nullReason: true);
            Assert.That(nulled, Does.Contain("63-lsl-gap: fault, nothing to parse"));
            Assert.That(nulled, Does.Not.Contain("is not in the form"));
            var (_, foreign, _) = GoOne("08-lsl-json", "fault", 0, reason: "kit folder not found");
            Assert.That(foreign, Does.Contain("08-lsl-json: fault, nothing to parse"));
            Assert.That(foreign, Does.Not.Contain("kit folder not found"));
        }

        [TestCase("stalled")]
        [TestCase("incomplete")]
        [TestCase("log-limit")]
        public void A_run_the_patch_dropped_lines_of_says_how_many_and_that_it_is_the_chat_cap(string outcome)
        {
            var (_, output, _) = GoOne("63-lsl-gap", outcome, 4, dropped: 7, chat: "P|gap-probe 3|ready\nG|a|one\nD|%20debug\nG|a|two\n");
            Assert.That(output, Does.Contain("63-lsl-gap: " + outcome + ", 4 lines kept as said"));
            Assert.That(output, Does.Contain("; the viewer dropped 7 lines (its chat cap)"));
            Assert.That(output, Does.Not.Contain("no line for"));
        }

        [Test]
        public void A_stalled_run_that_dropped_nothing_says_how_long_it_heard_nothing_and_a_timeout_says_neither()
        {
            var (_, output, _) = GoOne("08-lsl-json", "stalled", 0);
            Assert.That(output, Does.Contain("08-lsl-json: stalled, no chat file or an empty one: nothing to parse; no line for 60 s after the last one"), "the check's own stall_seconds");
            Assert.That(output, Does.Not.Contain("dropped"));
            var (_, timeout, _) = GoOne("63-lsl-gap", "timeout", 0, dropped: 5);
            Assert.That(timeout, Does.Not.Contain("dropped 5").And.Not.Contain("its chat cap").And.Not.Contain("no line for"));
        }

        /// <summary>The probe of 52 as the owner has it: no case file, so there is nothing to count answers against.</summary>
        private void LimitsWithNoCases()
        {
            File.WriteAllText(Path.Combine(_kit.Checks, "requests", "52-object-limits", "check.json"), LslCheckKit.Json("52-object-limits", "probe", o =>
            {
                o["probe"] = "requests/52-object-limits/limits-probe.lsl";
                o["cases"] = new System.Text.Json.Nodes.JsonArray();
                o["ready"] = "P|";
                o["end"] = "E|";
                o["runs"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["suffix"] = "-run1" }, new System.Text.Json.Nodes.JsonObject { ["suffix"] = "-run2" });
                o["order"] = 80;
            }));
        }

        [Test]
        public void A_probe_with_no_case_file_says_its_line_count_and_not_answers_cases_self_test_and_known_answers_and_the_register_says_the_same()
        {
            LimitsWithNoCases();
            var (code, output, _) = Go(Args("52-object-limits", "--grid", "sl"), run =>
            {
                _kit.WriteChat(run, "52-object-limits", "-run1", "P|limits 2|ready\nL|a|1\nL|b|2\nE|2|0\n");
                _kit.AppendLog(run, LslCheckKit.LogHeader(run, "sl"), LslCheckKit.LogCheck("52-object-limits", "-run1", "complete", 4));
                _kit.WriteChat(run, "52-object-limits", "-run2", "P|limits 2|ready\nL|a|1\nL|b|2\nL|c|3\nE|3|0\n");
                _kit.AppendLog(run, LslCheckKit.LogCheck("52-object-limits", "-run2", "complete", 5), LslCheckKit.LogOutcome("complete"));
            });
            Assert.That(code, Is.Zero, output);
            Assert.That(output, Does.Contain("52-object-limits-run1: complete, 4 lines, fixture: none, 52-object-limits-run1-2026-11-23.json"));
            Assert.That(output, Does.Contain("52-object-limits-run2: complete, 5 lines, fixture: none, 52-object-limits-run2-2026-11-23.json"));
            Assert.That(output, Does.Not.Contain("0 answers").And.Not.Contain("0/0").And.Not.Contain("self-test none"));
            string line = File.ReadAllLines(Path.Combine(_kit.Results, "README.md")).Single(l => l.Contains("52-object-limits"));
            Assert.That(line, Does.Contain("**Run** (2026-11-23, halcyon-wire lsl-check): run1: 4 lines, complete and run2: 5 lines, complete; before: **Run** (2026-11-19), partly open"));
            Assert.That(line, Does.Not.Contain("cases").And.Not.Contain("known answers"));
        }

        [Test]
        public void A_probe_with_no_case_file_is_marked_only_when_it_kept_a_line_and_its_end_line_came()
        {
            LimitsWithNoCases();
            string before = File.ReadAllText(Path.Combine(_kit.Results, "README.md"));
            // The end line never came: not marked.
            var (_, noEnd, _) = Go(Args("52-object-limits", "--grid", "sl"), run =>
            {
                _kit.WriteChat(run, "52-object-limits", "-run1", "P|limits 2|ready\nL|a|1\n");
                _kit.AppendLog(run, LslCheckKit.LogHeader(run, "sl"), LslCheckKit.LogCheck("52-object-limits", "-run1", "complete", 2));
                _kit.WriteChat(run, "52-object-limits", "-run2", "P|limits 2|ready\nL|a|1\n");
                _kit.AppendLog(run, LslCheckKit.LogCheck("52-object-limits", "-run2", "complete", 2), LslCheckKit.LogOutcome("complete"));
            });
            Assert.That(noEnd, Does.Contain("(the chat has no complete end)"));
            Assert.That(File.ReadAllText(Path.Combine(_kit.Results, "README.md")), Is.EqualTo(before), "an end line that never arrived marks nothing");

            // The end line is in the chat file but the log says no line was kept: not marked either.
            _clock = _clock.AddMinutes(30);
            var (_, noLines, _) = Go(Args("52-object-limits", "--grid", "sl"), run =>
            {
                _kit.WriteChat(run, "52-object-limits", "-run1", "E|0|0\n");
                _kit.AppendLog(run, LslCheckKit.LogHeader(run, "sl"), LslCheckKit.LogCheck("52-object-limits", "-run1", "complete", 0));
                _kit.WriteChat(run, "52-object-limits", "-run2", "E|0|0\n");
                _kit.AppendLog(run, LslCheckKit.LogCheck("52-object-limits", "-run2", "complete", 0), LslCheckKit.LogOutcome("complete"));
            });
            Assert.That(noLines, Does.Contain("52-object-limits-run1: complete, 0 lines"));
            Assert.That(File.ReadAllText(Path.Combine(_kit.Results, "README.md")), Is.EqualTo(before), "a run that kept no line marks nothing");
        }

        // ---- a check with two runs ----

        private Action<string> Limits(string suffix, bool final)
        {
            return run =>
            {
                _kit.WriteChat(run, "52-object-limits", suffix, "P|limits 2|ready\nR|lim-1|1/1|i:1\nR|lim-2|1/1|i:2\nE|2|0\n");
                _kit.AppendLog(run, LslCheckKit.LogHeader(run, "sl"), LslCheckKit.LogCheck("52-object-limits", suffix, "complete", 4));
                if (final)
                    _kit.AppendLog(run, LslCheckKit.LogOutcome("complete"));
            };
        }

        [Test]
        public void A_check_with_two_runs_is_marked_once_with_both_runs_and_both_results_files()
        {
            var (code, output, _) = Go(Args("52-object-limits", "--grid", "sl"), Limits("-run1", false), run =>
            {
                _kit.WriteChat(run, "52-object-limits", "-run2", "P|limits 2|ready\nR|lim-1|1/1|i:1\nR|lim-2|1/1|i:2\nE|2|0\n");
                _kit.AppendLog(run, LslCheckKit.LogCheck("52-object-limits", "-run2", "complete", 4), LslCheckKit.LogOutcome("complete"));
            });
            Assert.That(code, Is.Zero, output);
            Assert.That(output, Does.Contain("52-object-limits-run1: complete, 2/2, self-test none, known answers 0/0, fixture: none, 52-object-limits-run1-2026-11-23.json"));
            Assert.That(output, Does.Contain("52-object-limits-run2: complete, 2/2"));
            string line = File.ReadAllLines(Path.Combine(_kit.Results, "README.md")).Single(l => l.Contains("52-object-limits"));
            Assert.That(line, Does.Contain("**Run** (2026-11-23, halcyon-wire lsl-check): run1: 2/2 cases, complete, self-test none, known answers 0/0 and run2: 2/2 cases, complete, self-test none, known answers 0/0; before: **Run** (2026-11-19), partly open"));
            Assert.That(line, Does.Contain("`52-old.md`, `52-object-limits-run1-2026-11-23.json`, `52-object-limits-run2-2026-11-23.json`"));
            // Each run was parsed with the check's id file (the run that names its own gets its own).
            Assert.That(_kit.Calls.Where(c => c.args[2] == "parse").Select(c => c.args[^1]), Is.All.EqualTo(Path.Combine(Path.GetFullPath(_kit.Checks), "requests", "52-object-limits", "ids.txt")));
        }

        [Test]
        public void A_check_whose_second_run_never_came_is_not_run_in_the_state_is_not_marked_and_says_so()
        {
            var (code, output, _) = Go(Args("52-object-limits", "--grid", "sl"), run =>
            {
                Limits("-run1", false)(run);
                _kit.AppendLog(run, LslCheckKit.LogOutcome("stopped"));
            });
            Assert.That(code, Is.EqualTo(1));
            Assert.That(output, Does.Contain("52-object-limits-run2: not run"));
            Assert.That(File.ReadAllText(Path.Combine(_kit.Driver, "lsl-check.state.json")), Does.Contain("{\"id\":\"52-object-limits\",\"outcome\":\"not-run\"}"));
            Assert.That(File.ReadAllText(Path.Combine(_kit.Results, "README.md")), Is.EqualTo(LslCheckKit.Register()));
        }

        // ---- grids ----

        [Test]
        public void A_beta_run_is_labelled_in_the_file_names_the_register_text_and_the_fixture_line_and_updates_nothing_as_the_main_grid()
        {
            string fixture = Path.Combine(_kit.Repo, "tests", "Halcyon.Scripting.Tests", "Fixtures", "lsl-json.txt");
            File.WriteAllText(fixture, "j-001|llX|s:a\ti:7\tMeasured\n");
            string before = File.ReadAllText(fixture);
            var (code, output, _) = Go(Args("08-lsl-json", "--grid", "sl-beta"), Json08(grid: "sl-beta"));
            Assert.That(code, Is.Zero);
            Assert.That(output, Does.Contain("on sl-beta (Second Life's beta grid)"));
            Assert.That(output, Does.Contain("08-lsl-json-2026-11-23-sl-beta.json"));
            Assert.That(output, Does.Contain("changed 1, not in the fixture 2 (beta)").Or.Contain("(beta)"));
            Assert.That(output, Does.Contain("changed since recorded (beta): j-001"));
            Assert.That(File.Exists(Path.Combine(_kit.Results, "08-lsl-json-2026-11-23-sl-beta.json")), Is.True);
            Assert.That(File.Exists(Path.Combine(_kit.Results, "08-lsl-json-2026-11-23.json")), Is.False, "never under the name of a main-grid result");
            string register = File.ReadAllText(Path.Combine(_kit.Results, "README.md"));
            Assert.That(register, Does.Contain("**Run on sl-beta** (2026-11-23, halcyon-wire lsl-check): 3/3 cases"));
            Assert.That(register, Does.Contain("`08-lsl-json-2026-11-23-sl-beta.json`"));
            Assert.That(File.ReadAllText(fixture), Is.EqualTo(before));
            // It compared with nothing from a Halcyon run: no diff was asked of the helper.
            Assert.That(_kit.Calls.Any(c => c.args[2] == "diff"), Is.False);
        }

        [Test]
        public void A_halcyon_run_is_compared_with_the_newest_second_life_results_with_the_helpers_diff_and_is_not_marked()
        {
            File.WriteAllText(Path.Combine(_kit.Results, "08-lsl-json-2026-11-19.json"), "{}");
            File.WriteAllText(Path.Combine(_kit.Results, "08-lsl-json-2026-11-20.json"), "{}");
            var (code, output, _) = Go(Args("08-lsl-json", "--grid", "halcyon"), Json08(grid: "halcyon"));
            Assert.That(code, Is.Zero);
            Assert.That(File.Exists(Path.Combine(_kit.Results, "08-lsl-json-2026-11-23-halcyon.json")), Is.True);
            (string python, string[] args, string cwd) diff = _kit.Calls.Single(c => c.args[2] == "diff");
            Assert.That(diff.args[3], Is.EqualTo(Path.Combine(_kit.Results, "08-lsl-json-2026-11-20.json")));
            Assert.That(diff.args[4], Is.EqualTo(Path.Combine(_kit.Results, "08-lsl-json-2026-11-23-halcyon.json")));
            Assert.That(diff.args[6], Is.EqualTo(Path.Combine(_kit.Results, "08-lsl-json-2026-11-23-halcyon.diff.json")));
            Assert.That(File.Exists(diff.args[6]), Is.True);
            Assert.That(output, Does.Contain("compared with 08-lsl-json-2026-11-20.json"));
            Assert.That(File.ReadAllText(Path.Combine(_kit.Results, "README.md")), Is.EqualTo(LslCheckKit.Register()), "a Halcyon run is not marked in the register");
        }

        // ---- the log ----

        [Test]
        public void A_log_that_stops_growing_is_taken_as_it_is_and_the_run_is_not_complete()
        {
            var (code, output, _) = Go(Args("08-lsl-json", "63-lsl-gap", "--grid", "sl"), Json08(final: false));
            Assert.That(code, Is.EqualTo(1));
            Assert.That(output, Does.Contain("stopped growing"));
            Assert.That(output, Does.Contain("63-lsl-gap: not run"));
            Assert.That(File.ReadAllText(Path.Combine(_kit.Driver, "lsl-check.state.json")), Does.Contain("{\"id\":\"63-lsl-gap\",\"outcome\":\"not-run\"}"));
        }

        [Test]
        public void A_half_written_last_line_waits_for_its_end_and_a_line_that_is_not_this_runs_is_ignored()
        {
            var (code, output, _) = Go(Args("08-lsl-json", "--grid", "sl"),
                run =>
                {
                    _kit.WriteChat(run, "08-lsl-json", string.Empty, LslCheckKit.HarnessChat());
                    File.AppendAllText(_kit.DriverFile(run + ".check.jsonl"), LslCheckKit.LogHeader(run, "sl") + "\n" + LslCheckKit.LogCheck("99-other", string.Empty, "complete") + "\n" + LslCheckKit.LogCheck("08-lsl-json", string.Empty, "complete").Substring(0, 30));
                    File.SetUnixFileMode(_kit.DriverFile(run + ".check.jsonl"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
                },
                run =>
                {
                    File.AppendAllText(_kit.DriverFile(run + ".check.jsonl"), LslCheckKit.LogCheck("08-lsl-json", string.Empty, "complete").Substring(30) + "\n" + LslCheckKit.LogOutcome("complete") + "\n");
                });
            Assert.That(output, Does.Contain("not one of this run's and is ignored"));
            Assert.That(output, Does.Contain("08-lsl-json: complete, 3/3"));
            Assert.That(code, Is.Zero);
        }

        [Test]
        public void A_check_log_open_to_others_is_not_read()
        {
            var (code, output, _) = Go(Args("08-lsl-json", "--grid", "sl"), run =>
            {
                _kit.AppendLog(run, LslCheckKit.LogHeader(run, "sl"));
                File.SetUnixFileMode(_kit.DriverFile(run + ".check.jsonl"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
            });
            Assert.That(code, Is.EqualTo(1));
            Assert.That(output, Does.Contain("The check log cannot be read").And.Contain("0600"));
        }

        [Test]
        public void Ctrl_C_while_waiting_before_anything_started_is_exit_4()
        {
            using CancellationTokenSource cancel = new CancellationTokenSource();
            LslCheckDependencies d = _kit.Deps(() => _clock, t => { _clock += t; });
            LslCheckDependencies deps = new LslCheckDependencies { UtcNow = d.UtcNow, LocalNow = d.LocalNow, Sleep = t => { _clock += t; cancel.Cancel(); }, RunPython = d.RunPython, Random = d.Random, RepositoryRoot = d.RepositoryRoot, GetEnvironment = d.GetEnvironment, Home = d.Home, Cancellation = cancel.Token };
            Assert.That(LslCheckCommand.Execute(Args("08-lsl-json", "--grid", "sl"), new StringWriter(), new StringWriter(), deps), Is.EqualTo(4));
        }

        // ---- resume ----

        [Test]
        public void Resume_builds_a_new_bundle_of_the_checks_that_did_not_finish_and_says_which()
        {
            Go(Args("new", "--grid", "sl"), Json08(final: false), run =>
            {
                _kit.AppendLog(run, LslCheckKit.LogCheck("63-lsl-gap", string.Empty, "stopped", 1), LslCheckKit.LogOutcome("stopped"));
            });
            string state = File.ReadAllText(Path.Combine(_kit.Driver, "lsl-check.state.json"));
            Assert.That(state, Does.Contain("{\"id\":\"08-lsl-json\",\"outcome\":\"complete\"}").And.Contain("{\"id\":\"63-lsl-gap\",\"outcome\":\"stopped\"}"));

            _clock = _clock.AddMinutes(20);
            var (code, output, _) = Go(Args("--grid", "sl", "--resume", "--bundle-only"));
            Assert.That(code, Is.Zero);
            Assert.That(output, Does.Contain("Resuming: 63-lsl-gap (stopped)."));
            string run = _kit.RunId();
            Assert.That(CheckBundle.Parse(File.ReadAllBytes(Path.Combine(_kit.Driver, run + ".bundle.json")), run).Checks.Select(c => c.Id), Is.EqualTo(new[] { "63-lsl-gap" }));
        }

        [Test]
        public void Resume_with_everything_finished_has_nothing_to_do_and_without_a_state_or_for_another_grid_is_refused()
        {
            Assert.That(Go(Args("--grid", "sl", "--resume")).code, Is.EqualTo(2), "no state yet");
            Go(Args("08-lsl-json", "--grid", "sl"), Json08());
            _clock = _clock.AddMinutes(20);
            var (code, output, _) = Go(Args("--grid", "sl", "--resume"));
            Assert.That(code, Is.Zero);
            Assert.That(output, Does.Contain("nothing to resume"));
            var (other, _, error) = Go(Args("--grid", "sl-beta", "--resume"));
            Assert.That(other, Is.EqualTo(2));
            Assert.That(error, Does.Contain("another grid"));
        }

        [Test]
        public void A_state_file_that_is_not_the_tools_or_is_open_to_others_is_not_trusted()
        {
            string path = Path.Combine(_kit.Driver, "lsl-check.state.json");
            File.WriteAllText(path, "{\"schema\":1,\"run\":\"x\",\"grid\":\"sl\",\"checks\":[{\"id\":\"../../etc\",\"outcome\":\"complete\"}]}");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Assert.That(Go(Args("--grid", "sl", "--resume")).code, Is.EqualTo(2));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
            Assert.That(Go(Args("--grid", "sl", "--resume")).code, Is.EqualTo(2));
        }

        // ---- the review's fixes: private results, a work tree, and files that vanish ----

        private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        [Test]
        public void Every_file_the_orchestrator_makes_in_the_results_folder_is_mode_0600()
        {
            var (code, output, error) = Go(Args("08-lsl-json", "63-lsl-gap", "--grid", "sl"), Json08(final: false), Gap());
            Assert.That(code, Is.Zero, output + error);
            string[] made = Directory.GetFiles(_kit.Results).Select(Path.GetFileName).Where(n => n != "README.md").OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Assert.That(made, Is.EqualTo(new[] { "08-lsl-json-2026-11-23.json", "63-lsl-gap-2026-11-23.lines.txt", "63-lsl-gap-2026-11-23.md" }));
            foreach (string name in made)
                Assert.That(File.GetUnixFileMode(Path.Combine(_kit.Results, name)), Is.EqualTo(Private), name);
        }

        [Test]
        public void The_halcyon_runs_diff_file_is_mode_0600_too()
        {
            File.WriteAllText(Path.Combine(_kit.Results, "08-lsl-json-2026-11-20.json"), "{}");
            var (code, _, _) = Go(Args("08-lsl-json", "--grid", "halcyon"), Json08(grid: "halcyon"));
            Assert.That(code, Is.Zero);
            foreach (string name in new[] { "08-lsl-json-2026-11-23-halcyon.json", "08-lsl-json-2026-11-23-halcyon.diff.json" })
                Assert.That(File.GetUnixFileMode(Path.Combine(_kit.Results, name)), Is.EqualTo(Private), name);
        }

        [Test]
        public void A_lines_file_copied_from_the_private_chat_file_is_private_and_a_name_that_was_taken_is_never_overwritten()
        {
            File.WriteAllText(Path.Combine(_kit.Results, "63-lsl-gap-2026-11-23.lines.txt"), "mine");
            var (code, _, _) = Go(Args("63-lsl-gap", "--grid", "sl"), Gap());
            Assert.That(code, Is.Zero);
            Assert.That(File.ReadAllText(Path.Combine(_kit.Results, "63-lsl-gap-2026-11-23.lines.txt")), Is.EqualTo("mine"), "never overwritten");
            Assert.That(File.GetUnixFileMode(Path.Combine(_kit.Results, "63-lsl-gap-2026-11-23-2.lines.txt")), Is.EqualTo(Private));
            Assert.That(File.GetUnixFileMode(Path.Combine(_kit.Results, "63-lsl-gap-2026-11-23-2.md")), Is.EqualTo(Private));
        }

        [Test]
        public void A_results_directory_inside_a_work_tree_is_refused_with_a_fixed_sentence_and_nothing_is_written()
        {
            string tree = Path.Combine(_kit.Root, "worktree");
            Directory.CreateDirectory(Path.Combine(tree, ".git"));
            File.WriteAllText(Path.Combine(tree, ".git", "HEAD"), "ref: refs/heads/main\n");
            string results = Path.Combine(tree, "sl-results");
            Directory.CreateDirectory(results);
            File.WriteAllText(Path.Combine(results, "README.md"), LslCheckKit.Register());
            string link = Path.Combine(_kit.Root, "link-to-results");
            Directory.CreateSymbolicLink(link, results);
            foreach (string where in new[] { results, link })
            {
                string[] args = new[] { "08-lsl-json", "--grid", "sl", "--checks-dir", _kit.Checks, "--results-dir", where, "--dir", _kit.Driver };
                var (code, _, error) = Go(args, Json08());
                Assert.That(code, Is.EqualTo(1), where);
                Assert.That(error, Does.Contain("results folder is inside a git work tree"), where);
                Assert.That(Directory.GetFiles(_kit.Driver), Is.Empty, "no bundle, no state: nothing is prepared");
                Assert.That(Directory.GetFiles(results).Select(Path.GetFileName), Is.EqualTo(new[] { "README.md" }));
                Assert.That(_kit.Calls, Is.Empty);
            }
        }

        [Test]
        public void A_stray_dot_git_directory_with_no_head_is_not_a_work_tree_for_the_results_folder()
        {
            string tree = Path.Combine(_kit.Root, "template");
            Directory.CreateDirectory(Path.Combine(tree, ".git"));
            string results = Path.Combine(tree, "sl-results");
            Directory.CreateDirectory(results);
            File.WriteAllText(Path.Combine(results, "README.md"), LslCheckKit.Register());
            var (code, _, error) = Go(new[] { "08-lsl-json", "--grid", "sl", "--checks-dir", _kit.Checks, "--results-dir", results, "--dir", _kit.Driver, "--bundle-only" });
            Assert.That(code, Is.Zero, error);
        }

        [Test]
        public void A_suite_file_that_vanishes_after_the_catalogue_was_read_is_a_fixed_sentence_and_exit_1_not_a_crash()
        {
            LslCheckDependencies deps = _kit.Deps(() => _clock, t => _clock += t, random: () =>
            {
                File.Delete(Path.Combine(_kit.Checks, "suites", "json.lsl"));
                return new byte[] { 0xab, 0xcd, 0x01, 0x23, 0, 0, 0, 0 };
            });
            StringWriter o = new StringWriter();
            StringWriter e = new StringWriter();
            int code = LslCheckCommand.Execute(Args("08-lsl-json", "--grid", "sl"), o, e, deps);
            Assert.That(code, Is.EqualTo(1));
            Assert.That(e.ToString(), Does.Contain("08-lsl-json: the suite file cannot be found"));
            Assert.That(Directory.GetFiles(_kit.Driver), Is.Empty, "no placeholder, no bundle");
            Assert.That(_kit.Calls, Is.Empty, "the helper was not started with a missing file");
        }

        [Test]
        public void A_case_file_that_vanishes_after_the_bundle_was_made_fails_that_check_in_fixed_words_and_the_summary_and_the_state_still_come()
        {
            var (code, output, error) = Go(Args("08-lsl-json", "63-lsl-gap", "--grid", "sl"), run =>
            {
                File.Delete(Path.Combine(_kit.Checks, "requests", "08-lsl-json", "cases-02.txt"));
                Json08(final: false)(run);
                Gap()(run);
            });
            Assert.That(code, Is.EqualTo(1), output + error);
            Assert.That(output, Does.Contain("08-lsl-json: complete, a case file cannot be found any more: nothing to parse"));
            Assert.That(output, Does.Contain("Summary of"));
            Assert.That(output, Does.Contain("63-lsl-gap: complete, 4 lines kept as said"), "the other check is still processed");
            Assert.That(Directory.GetFiles(_kit.Results, "08-*"), Is.Empty, "no empty reserved file is left behind");
            Assert.That(_kit.Calls.Any(c => c.args[2] == "parse"), Is.False);
            Assert.That(File.ReadAllText(Path.Combine(_kit.Driver, "lsl-check.state.json")), Does.Contain("\"id\":\"08-lsl-json\",\"outcome\":\"failed\""));
        }

        // ---- the helper process ----

        [Test]
        public void The_production_helper_start_uses_an_argument_list_and_no_shell_and_returns_the_exit_code_and_output()
        {
            string dir = Path.Combine(_kit.Root, "py");
            Directory.CreateDirectory(dir);
            string script = Path.Combine(dir, "echo.py");
            File.WriteAllText(script, "import sys\nprint(repr(sys.argv[1:]))\nsys.exit(3)\n");
            PythonResult r = LslCheckCommand.StartPython("python3", new[] { "-I", script, "a b", "; touch " + Path.Combine(dir, "pwned"), "$(id)", "'q'" }, dir);
            if (!r.Started)
                Assert.Ignore("python3 is not installed here");
            Assert.That(r.ExitCode, Is.EqualTo(3));
            Assert.That(r.Output, Does.Contain("'a b'").And.Contain("; touch ").And.Contain("$(id)"));
            Assert.That(File.Exists(Path.Combine(dir, "pwned")), Is.False);
            Assert.That(LslCheckCommand.StartPython("/nonexistent/python", new[] { "-I" }, dir).Started, Is.False);
        }

        [Test]
        public void A_bare_interpreter_name_is_looked_up_only_in_the_absolute_directories_of_path_never_in_the_current_directory()
        {
            // .NET's own lookup for a bare name tries the program's folder and the current directory before PATH (checked on this runtime): a python3 planted there would be started. The tool looks in PATH only, absolute entries only.
            string good = Path.Combine(_kit.Root, "bin-good");
            string plain = Path.Combine(_kit.Root, "bin-plain");
            string folder = Path.Combine(_kit.Root, "bin-folder");
            Directory.CreateDirectory(good);
            Directory.CreateDirectory(plain);
            Directory.CreateDirectory(Path.Combine(folder, "python3"));
            File.WriteAllText(Path.Combine(good, "python3"), "#!/bin/sh\n");
            File.SetUnixFileMode(Path.Combine(good, "python3"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.WriteAllText(Path.Combine(plain, "python3"), "#!/bin/sh\n");
            File.SetUnixFileMode(Path.Combine(plain, "python3"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            string relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), good);

            Assert.That(LslCheckCommand.ResolveInterpreter("python3", ":" + relative + ":.:" + plain + ":" + folder + ":" + good + ":/nonexistent"), Is.EqualTo(Path.Combine(good, "python3")), "empty, relative, non-executable and folder entries are skipped");
            Assert.That(LslCheckCommand.ResolveInterpreter("python3", ":" + relative + ":."), Is.Null, "a relative entry is never searched, even when it holds the file");
            Assert.That(LslCheckCommand.ResolveInterpreter("python3", string.Empty), Is.Null);
            Assert.That(LslCheckCommand.ResolveInterpreter("python3", null), Is.Null);
            Assert.That(LslCheckCommand.ResolveInterpreter("python3", plain), Is.Null, "a file that is not executable is not an interpreter");
            Assert.That(LslCheckCommand.ResolveInterpreter(string.Empty, good), Is.Null);
            Assert.That(LslCheckCommand.ResolveInterpreter("python3", "/nonexistent-a:" + good), Is.EqualTo(Path.Combine(good, "python3")));

            // A name the owner gave with a separator is theirs: made absolute, not searched.
            Assert.That(LslCheckCommand.ResolveInterpreter(Path.Combine(good, "python3"), string.Empty), Is.EqualTo(Path.Combine(good, "python3")));
            Assert.That(LslCheckCommand.ResolveInterpreter("./py", good), Is.EqualTo(Path.Combine(Directory.GetCurrentDirectory(), "py")));
        }

        [Test]
        public void The_start_refuses_an_argument_list_that_does_not_begin_with_the_isolated_mode_flag()
        {
            string dir = Path.Combine(_kit.Root, "py3");
            Directory.CreateDirectory(dir);
            Assert.Throws<ArgumentException>(() => LslCheckCommand.StartPython("python3", new[] { "script.py" }, dir));
            Assert.Throws<ArgumentException>(() => LslCheckCommand.StartPython("python3", new[] { "-c", "-I" }, dir));
            Assert.Throws<ArgumentException>(() => LslCheckCommand.StartPython("python3", Array.Empty<string>(), dir));
        }

        [Test]
        public void The_isolated_mode_means_a_file_named_like_a_module_in_the_working_folder_is_not_run()
        {
            string dir = Path.Combine(_kit.Root, "py2");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "json.py"), "import os\nopen('planted', 'w').write('x')\n");
            File.WriteAllText(Path.Combine(dir, "run.py"), "import json\nprint('ok')\n");
            PythonResult r = LslCheckCommand.StartPython("python3", new[] { "-I", Path.Combine(dir, "run.py") }, dir);
            if (!r.Started)
                Assert.Ignore("python3 is not installed here");
            Assert.That(r.ExitCode, Is.Zero, r.Output);
            Assert.That(File.Exists(Path.Combine(dir, "planted")), Is.False);
        }
    }
}
