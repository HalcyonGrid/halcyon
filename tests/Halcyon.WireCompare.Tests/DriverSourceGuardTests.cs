using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The limits of the LEAP driver (brief 51 decision 11, "Limits"; the review of stage C checks them) held by the source itself, in the way stage B holds the comparer: the driver opens no network socket, starts no process, reads
    /// no setting but the two directory variables, says only what <c>ViewerApi</c> says (the one chat it sends is the marker), and the set of event APIs it speaks to is the one the guide lists. A guard that reads source is crude, and
    /// that is the point: a new capability has to change a list here, where a reviewer sees it.
    /// </summary>
    [TestFixture]
    public class DriverSourceGuardTests
    {
        private static string Tool([CallerFilePath] string thisFile = "")
        {
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile), "..", "..", "tools", "Halcyon.WireCompare"));
        }

        private static string Source(string relative)
        {
            return File.ReadAllText(Path.Combine(Tool(), relative));
        }

        /// <summary>The source with comments and string literals taken out, so that a word in a sentence is not a use of an API.</summary>
        private static string Code(string relative)
        {
            string text = Source(relative);
            text = Regex.Replace(text, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
            text = Regex.Replace(text, @"//[^\n]*", string.Empty);
            text = Regex.Replace(text, "@\"(?:[^\"]|\"\")*\"", "\"\"");
            text = Regex.Replace(text, "\"(?:\\\\.|[^\"\\\\\\n])*\"", "\"\"");
            return text;
        }

        private static readonly string[] DriverFiles =
        {
            "Leap/Driver.cs", "Leap/ScenarioRunner.cs", "Leap/ViewerApi.cs", "Leap/LeapChannel.cs", "Leap/Llsd.cs", "Leap/DriverLog.cs", "Leap/GridGuard.cs", "Leap/PrivateFiles.cs",
            "Leap/CheckRunner.cs", "Leap/CheckBundle.cs", "Leap/CheckLog.cs", "Leap/HarnessCodes.cs", "Leap/FlightCapture.cs",
        };

        /// <summary>The orchestrator of the Second Life LSL checks (brief 66 stage 3) and the parts it is made of. It is an ordinary process, not the driver: it may start the checks helper (and only in LslCheckCommand.cs) and write the owner's files.</summary>
        private static readonly string[] OrchestratorFiles = { "Leap/LslCheckCommand.cs", "Leap/LslCatalogue.cs", "Leap/LslRegister.cs", "Leap/LslResults.cs", "Leap/LslBundleWriter.cs" };

        /// <summary>The driver's files and the ones that start a viewer or take the tool's commands: none of them has a socket.</summary>
        private static readonly string[] NetworkFiles = DriverFiles.Concat(new[] { "Leap/LeapCommands.cs", "Leap/ViewerLaunch.cs", "Leap/RunCommand.cs" }).Concat(OrchestratorFiles).ToArray();

        [TestCaseSource(nameof(NetworkFiles))]
        public void The_driver_opens_no_network_socket_and_makes_no_http_request(string file)
        {
            string code = Code(file);
            foreach (string forbidden in new[] { "System.Net", "Socket", "TcpClient", "TcpListener", "UdpClient", "HttpClient", "WebRequest", "WebClient", "NetworkStream", "HttpListener", "IPAddress", "Dns." })
                Assert.That(code, Does.Not.Contain(forbidden), file + ": " + forbidden);
        }

        [TestCaseSource(nameof(DriverFiles))]
        public void The_driver_starts_no_process(string file)
        {
            string code = Code(file);
            foreach (string forbidden in new[] { "Process.Start", "ProcessStartInfo", "System.Diagnostics.Process", "new Process" })
                Assert.That(code, Does.Not.Contain(forbidden), file + ": " + forbidden);
        }

        [Test]
        public void Processes_are_started_in_five_places_only_and_none_of_them_is_the_driver()
        {
            List<string> startsAProcess = Directory.GetFiles(Tool(), "*.cs", SearchOption.AllDirectories)
                .Where(f => Regex.IsMatch(Code(Path.GetRelativePath(Tool(), f)), @"Process\.Start|new ProcessStartInfo"))
                .Select(f => Path.GetRelativePath(Tool(), f).Replace('\\', '/')).OrderBy(f => f, StringComparer.Ordinal).ToList();
            Assert.That(startsAProcess, Is.EqualTo(new[] { "Capture/CaptureHelper.cs", "Leap/LeapCommands.cs", "Leap/LslCheckCommand.cs", "Leap/RunCommand.cs", "Program.cs" }), "the capture helper (stage A), the viewer verb, the checks orchestrator's helper start, the run orchestrator's production dependencies and stage A's version-control call (git rev-parse)");
        }

        [Test]
        public void The_checks_orchestrator_starts_one_kind_of_process_the_helper_with_an_argument_list_no_shell_a_limit_and_isolated_mode()
        {
            string code = Code("Leap/LslCheckCommand.cs");
            string source = Source("Leap/LslCheckCommand.cs");
            Assert.That(Regex.Matches(code, @"Process\.Start\(").Count, Is.EqualTo(1));
            Assert.That(Regex.Matches(code, @"new ProcessStartInfo\(").Count, Is.EqualTo(1));
            Assert.That(source, Does.Contain("UseShellExecute = false").And.Not.Contain("UseShellExecute = true"));
            Assert.That(source, Does.Contain("ArgumentList.Add(argument)"));
            Assert.That(source, Does.Not.Contain("start.Arguments").And.Not.Contain("/bin/sh").And.Not.Contain("bash -c").And.Not.Contain("cmd.exe"));
            Assert.That(source, Does.Contain("WaitForExit(60_000)"), "the 60 second limit");
            // The start itself refuses an argument list that does not begin with -I, so a call that forgot it cannot run (tested in LslCheckCommandTests), and it starts the interpreter by an absolute path it resolved from PATH.
            Assert.That(source, Does.Contain("arguments[0] != \"-I\"").And.Contain("throw new ArgumentException"));
            Assert.That(source, Does.Contain("new ProcessStartInfo(executable)").And.Not.Contain("new ProcessStartInfo(python)"));
            // Every call of the helper names the isolated mode first (nothing in the folder it runs in is imported).
            Assert.That(source, Does.Contain("new List<string> { \"-I\", s.Helper, \"parse\""));
            Assert.That(source, Does.Contain("new[] { \"-I\", helper, \"harness\""));
            Assert.That(source, Does.Contain("new[] { \"-I\", s.Helper, \"diff\""));
            Assert.That(Regex.Matches(source, @"RunPython\(").Count, Is.EqualTo(3), "exactly the calls: harness, parse, diff (the dependency's own declaration is not a call, and a fourth call is a change that shows here)");
            // The other parts of the orchestrator start nothing.
            foreach (string file in OrchestratorFiles.Where(f => f != "Leap/LslCheckCommand.cs"))
                Assert.That(Code(file), Does.Not.Contain("Process").And.Not.Contain("ProcessStartInfo"), file);
        }

        [Test]
        public void The_orchestrator_reads_one_environment_variable_through_its_dependencies_and_has_no_login_no_password_and_no_way_into_the_viewer()
        {
            foreach (string file in OrchestratorFiles)
            {
                Assert.That(Code(file), Does.Not.Contain("GetEnvironmentVariable(\""), file + ": it names no variable but through its dependencies");
                string lowered = Source(file).ToLowerInvariant();
                foreach (string forbidden in new[] { "autologin", "--login", "password", "userlogininfo", "credential", "fstest", "sendchat", "llcommanddispatcher", "triggerpipe", "triggerpath" })
                    Assert.That(lowered, Does.Not.Contain(forbidden), file + ": " + forbidden);
            }

            // The one read of the environment that is its own: PATH, for the interpreter's bare name, and by a constant so that no other variable can slip in as a literal.
            Assert.That(Regex.Matches(Code("Leap/LslCheckCommand.cs"), @"GetEnvironmentVariable\(").Select(m => m.Value).Count(), Is.EqualTo(1));
            Assert.That(Code("Leap/LslCheckCommand.cs"), Does.Contain("GetEnvironmentVariable(PathVariable)"));
            Assert.That(Source("Leap/LslCheckCommand.cs"), Does.Contain("PathVariable = \"PATH\""));
            Assert.That(Source("Leap/LslCheckCommand.cs"), Does.Contain("ChecksEnvironment = \"HALCYON_SL_CHECKS\""));
            Assert.That(Source("Leap/LslCheckCommand.cs"), Does.Contain("lsl-check has no --unattended"), "the refusal, and no option of that name is read");
            Assert.That(Regex.IsMatch(Source("Leap/LslCheckCommand.cs"), "Flags = \\{[^}]*unattended"), Is.False);
            Assert.That(Regex.IsMatch(Source("Leap/LslCheckCommand.cs"), "Known = \\{[^}]*unattended"), Is.False);
        }

        [Test]
        public void The_driver_reads_no_setting_and_no_environment_but_the_runtime_directory_and_the_config_home()
        {
            foreach (string file in DriverFiles)
            {
                foreach (Match m in Regex.Matches(Source(file), @"Environment\.GetEnvironmentVariable\(""([A-Za-z_]+)""\)"))
                    Assert.That(m.Groups[1].Value, Is.AnyOf("XDG_RUNTIME_DIR", "XDG_CONFIG_HOME"), file);
                Assert.That(Code(file), Does.Not.Contain("ConfigurationManager").And.Not.Contain("Registry"), file);
            }
        }

        [Test]
        public void The_only_chat_the_driver_can_send_is_the_marker_and_only_ViewerApi_can_send_it()
        {
            foreach (string file in DriverFiles.Where(f => f != "Leap/ViewerApi.cs"))
            {
                string source = Source(file);
                Assert.That(source, Does.Not.Contain("LLCommandDispatcher"), file);
                Assert.That(source, Does.Not.Contain("\"chat\""), file);
                Assert.That(source, Does.Not.Contain("sendChat"), file);
                Assert.That(source, Does.Not.Contain("LLChatBar"), file);
            }

            string api = Source("Leap/ViewerApi.cs");
            Assert.That(Regex.Matches(api, "\"LLCommandDispatcher\"").Count, Is.EqualTo(1));
            Assert.That(Regex.Matches(api, "\\[\"cmd\"\\] = \"chat\"").Count, Is.EqualTo(1));
            Assert.That(api, Does.Contain("IsMarkerName(name)"), "the text is the marker alphabet's or nothing");
            Assert.That(api, Does.Contain("\"mark%20\" + name"));
        }

        [Test]
        public void The_driver_speaks_to_the_event_apis_the_guide_lists_and_to_no_other()
        {
            // Every pump the driver posts to, by name. Each is a stock API of the viewer or the patch's own; a new one changes this list and the guide's.
            HashSet<string> pumps = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in DriverFiles)
            {
                foreach (Match m in Regex.Matches(Source(file), @"(?:RequestAsync|PostAsync)\(\s*""([A-Za-z]+)""")) pumps.Add(m.Groups[1].Value);
                foreach (Match m in Regex.Matches(Source(file), @"(?:Request|Post)Async\(_session\.CommandPump")) pumps.Add("LLLeap");
                foreach (Match m in Regex.Matches(Source(file), @"""(LLAgent|LLAppViewer|LLCommandDispatcher|LLStartUp|LLViewerControl|LLWindow|LLFloaterIMNearbyChat|LLTeleport)""")) pumps.Add(m.Groups[1].Value);
            }

            Assert.That(pumps.OrderBy(p => p, StringComparer.Ordinal), Is.EqualTo(new[] { "LLAgent", "LLAppViewer", "LLCommandDispatcher", "LLLeap", "LLStartUp" }.OrderBy(p => p, StringComparer.Ordinal)),
                "plus FSTest, which the contract names and ViewerApi addresses as its FsTestPump");
            Assert.That(Source("Leap/ViewerApi.cs"), Does.Contain("FsTestPump = \"FSTest\""));
            // The operations on the agent: where it is, a sit, a stand. Nothing that teleports, touches, follows, plays an animation, or lists the people nearby.
            string api = Source("Leap/ViewerApi.cs");
            foreach (string op in new[] { "requestTeleport", "requestTouch", "startAutoPilot", "startFollowPilot", "playAnimation", "getNearbyAvatarsList", "getID", "getGroups", "lookAt", "sendChat" })
                Assert.That(api, Does.Not.Contain(op), op);
        }

        [Test]
        public void The_driver_has_no_im_purchase_give_delete_group_or_inventory_operation()
        {
            foreach (string file in NetworkFiles)
            {
                // The one phrase of words said to the owner that names where the kit folder is ("was not found in My Inventory:", the summary's sentence for a missing kit folder) is text, not an operation; nothing else is let through.
                string source = Source(file).Replace("was not found in My Inventory:", string.Empty, StringComparison.Ordinal);
                foreach (string forbidden in new[] { "requestIM", "sendIM", "InstantMessage", "purchase", "Purchase", "GiveInventory", "giveInventory", "DeleteObject", "deleteObject", "LLGroup", "joinGroup", "inventory", "Inventory" })
                    Assert.That(source, Does.Not.Contain(forbidden), file + ": " + forbidden);
            }
        }

        [Test]
        public void The_driver_writes_files_in_two_places_only_the_driver_log_and_the_status_file_and_never_a_whole_message()
        {
            List<string> writes = DriverFiles.Where(f => Regex.IsMatch(Code(f), @"File\.(Write|Append|Create|Move|Copy)|new FileStream|StreamWriter")).ToList();
            Assert.That(writes.OrderBy(f => f, StringComparer.Ordinal), Is.EqualTo(new[] { "Leap/Driver.cs", "Leap/DriverLog.cs", "Leap/PrivateFiles.cs" }.OrderBy(f => f, StringComparer.Ordinal)),
                "Driver.cs opens the log, DriverLog.cs writes it, PrivateFiles.cs holds the status file and the trigger pipe");
            // Nothing is written from a received message as it is: no ToString of a map or a list, no serializer of the viewer's values.
            foreach (string file in new[] { "Leap/Driver.cs", "Leap/ScenarioRunner.cs", "Leap/DriverLog.cs", "Leap/CheckRunner.cs", "Leap/CheckLog.cs", "Leap/CheckBundle.cs" })
            {
                string code = Code(file);
                Assert.That(code, Does.Not.Contain("ToNotation"), file);
                Assert.That(code, Does.Not.Contain("JsonSerializer"), file);
            }
        }

        /// <summary>The source with the comments taken out and the string literals kept: the words and names the code actually uses.</summary>
        private static string CodeWithStrings(string relative)
        {
            string text = Source(relative);
            text = Regex.Replace(text, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
            return Regex.Replace(text, @"(?m)^\s*//[^\n]*$", string.Empty);
        }

        private static readonly string[] LaunchFiles = { "Leap/ViewerLaunch.cs", "Leap/RunCommand.cs", "Leap/LeapCommands.cs", "Leap/Driver.cs", "Leap/LslCheckCommand.cs" };

        [Test]
        public void The_pumps_and_operations_the_driver_posts_are_an_allow_list_and_none_is_named_by_a_variable()
        {
            // Every (pump, operation) of a request or a post, as it is written. A name that is not a literal (or the viewer's command pump, or FSTest's own constant) is forbidden: a pump chosen at run time is a pump this list cannot pin.
            HashSet<string> found = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in DriverFiles.Concat(LaunchFiles).Distinct())
            {
                string code = CodeWithStrings(file);
                foreach (Match m in Regex.Matches(code, @"(?<!public async Task<LlsdMap> )(?<!public Task )\b(?:RequestAsync|PostAsync)\(\s*([^,]+?)\s*,\s*([^,]+?)\s*,"))
                {
                    string pump = m.Groups[1].Value;
                    string op = m.Groups[2].Value;
                    if (pump.StartsWith("string pump", StringComparison.Ordinal))
                        continue;
                    if (file == "Leap/ViewerApi.cs" && pump == "FsTestPump" && op == "op")
                        continue;
                    Assert.That(Regex.IsMatch(pump, "^\"[A-Za-z]+\"$") || pump == "_session.CommandPump", Is.True, file + ": the pump is not a literal: " + pump);
                    Assert.That(Regex.IsMatch(op, "^\"[A-Za-z]+\"$"), Is.True, file + ": the operation is not a literal: " + op);
                    found.Add(pump.Replace("_session.CommandPump", "\"LLLeap\"").Trim('"') + "." + op.Trim('"'));
                }

                foreach (Match m in Regex.Matches(code, @"\bFsTestAsync\(([^,)]+)"))
                {
                    if (m.Groups[1].Value.StartsWith("string op", StringComparison.Ordinal) || (file == "Leap/ViewerApi.cs" && m.Groups[1].Value == "op"))
                        continue;
                    Assert.That(Regex.IsMatch(m.Groups[1].Value, "^\"[a-z]+(_[a-z]+)?\"$"), Is.True, file + ": the FSTest operation is not a literal: " + m.Groups[1].Value);
                    found.Add("FSTest." + m.Groups[1].Value.Trim('"'));
                }
            }

            Assert.That(found.OrderBy(x => x, StringComparer.Ordinal), Is.EqualTo(new[]
            {
                "FSTest.fly", "FSTest.harness_chat", "FSTest.harness_put", "FSTest.harness_remove", "FSTest.harness_rez", "FSTest.harness_status", "FSTest.harness_touch", "FSTest.jump", "FSTest.listen", "FSTest.move", "FSTest.notify", "FSTest.record", "FSTest.run", "FSTest.status", "FSTest.stop", "FSTest.version",
                "LLAgent.getPosition", "LLAgent.requestSit", "LLAgent.requestStand", "LLAppViewer.requestQuit", "LLCommandDispatcher.dispatch", "LLLeap.getAPIs", "LLLeap.listen", "LLLeap.newpump", "LLStartUp.postStartupState",
            }.OrderBy(x => x, StringComparer.Ordinal)), "a new operation changes this list, where a reviewer sees it (and the guide's)");
        }

        [Test]
        public void The_harness_operations_are_called_only_from_the_check_runner_and_named_only_in_ViewerApi()
        {
            // Brief 66: a rez, a put into an object's contents and a touch are done only inside a check the owner started, only on the patch's own harness objects. The six methods are called from one file and defined in another; nothing else
            // (the driver, the scenario runner, the launcher) may say them.
            Regex call = new Regex(@"\.Harness(?:Status|Rez|Put|Touch|Chat|Remove)Async\(");
            foreach (string file in Directory.GetFiles(Tool(), "*.cs", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Tool(), f).Replace('\\', '/')).Where(f => !f.StartsWith("obj/", StringComparison.Ordinal) && !f.StartsWith("bin/", StringComparison.Ordinal)))
            {
                string code = Code(file);
                if (file != "Leap/CheckRunner.cs")
                    Assert.That(call.IsMatch(code), Is.False, file + " calls a harness operation");
                if (file != "Leap/ViewerApi.cs")
                    Assert.That(Source(file), Does.Not.Contain("harness_"), file + " names a harness operation");
            }

            Assert.That(call.Matches(Code("Leap/CheckRunner.cs")).Count, Is.GreaterThan(0));
        }

        [Test]
        public void A_check_is_started_only_through_the_gate_that_knows_the_source_and_the_trigger_pipe_is_the_only_trigger_source()
        {
            string driver = Code("Leap/Driver.cs");
            Assert.That(Regex.Matches(driver, @"CommandSource\.Trigger").Count, Is.EqualTo(2), "the pipe's pump and the gate's rule: nothing else names it");
            Assert.That(driver, Does.Contain("CheckRefusal(_options.Attended, _options.GridLabel, _options.Scenario != null, source, status.Grid, label)"));
            Assert.That(driver, Does.Contain("CheckBundle.LoadNewest(").And.Contain("new CheckRunner("), "the runner is built in one place, after the gate and the bundle");
            Assert.That(Regex.Matches(driver, @"new CheckRunner\(").Count, Is.EqualTo(1));
            // The runner holds the attended-only rule too (an unattended run for a label that is not the Halcyon family is refused before anything is sent or written).
            string runner = Code("Leap/CheckRunner.cs");
            Assert.That(runner, Does.Contain("GridGuard.IsSecondLife(_options.Grid)").And.Contain("GridGuard.IsHalcyonLabel(_options.Grid)"));
            Assert.That(driver.IndexOf("CheckRefusal(_options", StringComparison.Ordinal), Is.LessThan(driver.IndexOf("CheckBundle.LoadNewest(", StringComparison.Ordinal)), "the gate comes before the bundle is read");
            // Nothing in the check files logs in, passes a login option or reads a credential.
            foreach (string file in new[] { "Leap/CheckRunner.cs", "Leap/CheckBundle.cs", "Leap/CheckLog.cs", "Leap/HarnessCodes.cs" })
            {
                string lowered = Source(file).ToLowerInvariant();
                foreach (string forbidden in new[] { "autologin", "--login", "password", "userlogininfo", "credential" })
                    Assert.That(lowered, Does.Not.Contain(forbidden), file + ": " + forbidden);
            }
        }

        [Test]
        public void The_check_runner_and_the_bundle_reader_make_no_file_operation_of_their_own()
        {
            // Every file the check run reads or writes goes through ResultFiles (created new, 0600, bounded), which the writes test above holds to PrivateFiles.cs.
            foreach (string file in new[] { "Leap/CheckRunner.cs", "Leap/CheckLog.cs" })
                Assert.That(Regex.IsMatch(Code(file), @"\bFile\.|\bFileStream\b|StreamReader|\bDirectory\."), Is.False, file);
            string bundle = Code("Leap/CheckBundle.cs");
            Assert.That(Regex.IsMatch(bundle, @"\bFile\.|\bDirectory\.|FileStream|StreamReader"), Is.False, "the bundle is read through ResultFiles.ReadBounded");
            Assert.That(bundle, Does.Contain("ResultFiles.ReadBounded("));
        }

        [Test]
        public void No_command_line_the_tool_builds_has_a_login_option_a_password_or_a_login_setting()
        {
            // Every word that starts with two dashes in the files that build a viewer's command line or take the tool's own, and every literal in them, held against an allow-list of options and a list of words that start or carry a login.
            // The viewer files share one list; lsl-check has its own (below), so that an option of the one is not quietly allowed in the other.
            foreach (string file in LaunchFiles.Where(f => f != "Leap/LslCheckCommand.cs"))
                Assert.That(OptionViolations(CodeWithStrings(file), ViewerOptions), Is.Empty, file);
            Assert.That(OptionViolations(CodeWithStrings("Leap/LslCheckCommand.cs"), LslCheckOptions), Is.Empty, "Leap/LslCheckCommand.cs");

            // The settings the launcher may set by name: the connection port, and the scenario's, which the kit's allow-list holds to AlwaysRun.
            Assert.That(Regex.Matches(CodeWithStrings("Leap/ViewerLaunch.cs"), "args\\.Add\\(\"([A-Za-z]+)\"\\)").Select(m => m.Groups[1].Value).Where(v => v is not ("ConnectionPortEnabled" or "ConnectionPort")), Is.Empty);
        }

        /// <summary>The options the viewer launcher, <c>run</c>, the viewer verb and the driver take or build: one list for the files that start or steer a viewer.</summary>
        private static readonly string[] ViewerOptions =
        {
            "--leap", "--set", "--purge", "--grid", "--attended", "--unattended", "--dir", "--scenario", "--grid-labels", "--start-viewer", "--share-safe", "--no-date", "--keep-driver-log", "--run", "--runs", "--port", "--viewer", "--viewer-grid",
            "--halcyon-commit", "--sig-dir", "--time-resolution", "--timeout", "--iface", "--pipe", "--viewer-build", "--driver-log",
        };

        /// <summary>
        /// The options of <c>lsl-check</c> (brief 66 stage 3) and nothing else: where the checks are, where the results go, which interpreter, what to leave out, <c>--unattended</c> (named only to be refused) and the checks helper's own two
        /// (<c>sl_checks.py parse --cases</c>, <c>diff --out</c>). **It is its own list**: <c>--pipe</c> or <c>--port</c> in this file (a way to reach a viewer) fails the guard, though the viewer files may say them.
        /// </summary>
        private static readonly string[] LslCheckOptions = { "--unattended", "--grid", "--dir", "--checks-dir", "--results-dir", "--resume", "--no-register", "--no-compare", "--bundle-only", "--python", "--cases", "--out" };

        private static readonly string[] LoginWords = { "autologin", "--login", "password", "userlogininfo", "lastrunversion", "--url", "slurl", "rememberpassword" };

        /// <summary>Every literal of the form <c>"--word"</c> in the code that is not in the list, and every literal that holds a login word.</summary>
        private static List<string> OptionViolations(string code, string[] allowed)
        {
            List<string> found = new List<string>();
            foreach (Match m in Regex.Matches(code, "\"(--[a-z][a-z-]*)\""))
            {
                if (!allowed.Contains(m.Groups[1].Value))
                    found.Add("an option outside the allow-list: " + m.Groups[1].Value);
            }

            foreach (Match m in Regex.Matches(code, "\"((?:\\\\.|[^\"\\\\\\n])*)\""))
            {
                string literal = m.Groups[1].Value.ToLowerInvariant();
                foreach (string forbidden in LoginWords.Where(literal.Contains))
                    found.Add("a login word: " + forbidden);
            }

            return found;
        }

        [Test]
        public void The_option_guard_catches_an_option_a_login_word_and_a_way_to_reach_a_viewer_added_to_the_checks_orchestrator()
        {
            // A mutation-style check of the guard itself: the real source plus one more literal must fail it.
            string clean = CodeWithStrings("Leap/LslCheckCommand.cs");
            foreach (string added in new[] { "--pipe", "--port", "--leap", "--start-viewer", "--viewer", "--login", "--autologin", "--url" })
                Assert.That(OptionViolations(clean + " x = \"" + added + "\";", LslCheckOptions), Is.Not.Empty, added);
            Assert.That(OptionViolations(clean + " x = \"the password is\";", LslCheckOptions), Is.Not.Empty);
            // And the viewer files' list is not the orchestrator's: an lsl-check option is not allowed in them.
            foreach (string own in new[] { "--checks-dir", "--results-dir", "--python", "--bundle-only", "--cases", "--out" })
                Assert.That(ViewerOptions, Does.Not.Contain(own), own);
        }

        [Test]
        public void No_source_file_of_the_tool_names_a_file_of_the_handoff_folder_or_a_sibling_repository()
        {
            // The checks folder is "the checks folder, kept outside the repository"; the documents that describe its process are not named here, in a comment or anywhere else.
            string[] forbidden = { "SL-CHECKS", "SL-VISIT", "STATUS.md", "halcyon-modernization", "handoff/", "sl-checks/" };
            // (The tests that hold the guide to the same rule list these words themselves, so only the tool's own source and its project file are read here.)
            foreach (string file in Directory.GetFiles(Tool(), "*.cs", SearchOption.AllDirectories).Concat(Directory.GetFiles(Tool(), "*.csproj"))
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)))
            {
                string text = File.ReadAllText(file);
                foreach (string word in forbidden)
                    Assert.That(text, Does.Not.Contain(word), file + ": " + word);
            }
        }

        [Test]
        public void The_comparers_own_guard_still_stands_beside_this_one()
        {
            // Stage B's guard of the comparer reads Compare/*.cs for sockets, processes, files and the environment; the new section is in that directory and passes it.
            Assert.That(File.Exists(Path.Combine(Tool(), "Compare", "ViewerUpdateSection.cs")), Is.True);
        }
    }
}
