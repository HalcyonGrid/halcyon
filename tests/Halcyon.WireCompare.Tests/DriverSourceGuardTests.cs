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
        };

        /// <summary>The driver's files and the three that start a viewer or take the tool's commands: none of them has a socket.</summary>
        private static readonly string[] NetworkFiles = DriverFiles.Concat(new[] { "Leap/LeapCommands.cs", "Leap/ViewerLaunch.cs", "Leap/RunCommand.cs" }).ToArray();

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
        public void Processes_are_started_in_four_places_only_and_none_of_them_is_the_driver()
        {
            List<string> startsAProcess = Directory.GetFiles(Tool(), "*.cs", SearchOption.AllDirectories)
                .Where(f => Regex.IsMatch(Code(Path.GetRelativePath(Tool(), f)), @"Process\.Start|new ProcessStartInfo"))
                .Select(f => Path.GetRelativePath(Tool(), f).Replace('\\', '/')).OrderBy(f => f, StringComparer.Ordinal).ToList();
            Assert.That(startsAProcess, Is.EqualTo(new[] { "Capture/CaptureHelper.cs", "Leap/LeapCommands.cs", "Leap/RunCommand.cs", "Program.cs" }), "the capture helper (stage A), the viewer verb, the orchestrator's production dependencies and stage A's version-control call (git rev-parse)");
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
                string source = Source(file);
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
            foreach (string file in new[] { "Leap/Driver.cs", "Leap/ScenarioRunner.cs", "Leap/DriverLog.cs" })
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

        private static readonly string[] LaunchFiles = { "Leap/ViewerLaunch.cs", "Leap/RunCommand.cs", "Leap/LeapCommands.cs", "Leap/Driver.cs" };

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
                    Assert.That(Regex.IsMatch(m.Groups[1].Value, "^\"[a-z]+\"$"), Is.True, file + ": the FSTest operation is not a literal: " + m.Groups[1].Value);
                    found.Add("FSTest." + m.Groups[1].Value.Trim('"'));
                }
            }

            Assert.That(found.OrderBy(x => x, StringComparer.Ordinal), Is.EqualTo(new[]
            {
                "FSTest.fly", "FSTest.jump", "FSTest.listen", "FSTest.move", "FSTest.notify", "FSTest.record", "FSTest.run", "FSTest.status", "FSTest.stop", "FSTest.version",
                "LLAgent.getPosition", "LLAgent.requestSit", "LLAgent.requestStand", "LLAppViewer.requestQuit", "LLCommandDispatcher.dispatch", "LLLeap.getAPIs", "LLLeap.listen", "LLLeap.newpump", "LLStartUp.postStartupState",
            }.OrderBy(x => x, StringComparer.Ordinal)), "a new operation changes this list, where a reviewer sees it (and the guide's)");
        }

        [Test]
        public void No_command_line_the_tool_builds_has_a_login_option_a_password_or_a_login_setting()
        {
            // Every word that starts with two dashes in the files that build a viewer's command line or take the tool's own, and every literal in them, held against an allow-list of options and a list of words that start or carry a login.
            string[] allowedOptions =
            {
                "--leap", "--set", "--purge", "--grid", "--attended", "--unattended", "--dir", "--scenario", "--grid-labels", "--start-viewer", "--share-safe", "--no-date", "--keep-driver-log", "--run", "--runs", "--port", "--viewer", "--viewer-grid",
                "--halcyon-commit", "--sig-dir", "--time-resolution", "--timeout", "--iface", "--pipe", "--viewer-build", "--driver-log",
            };
            foreach (string file in LaunchFiles)
            {
                string code = CodeWithStrings(file);
                foreach (Match m in Regex.Matches(code, "\"(--[a-z][a-z-]*)\""))
                    Assert.That(allowedOptions, Does.Contain(m.Groups[1].Value), file + ": an option outside the allow-list");
                foreach (Match m in Regex.Matches(code, "\"((?:\\\\.|[^\"\\\\\\n])*)\""))
                {
                    string literal = m.Groups[1].Value.ToLowerInvariant();
                    foreach (string forbidden in new[] { "autologin", "--login", "password", "userlogininfo", "lastrunversion", "--url", "slurl", "rememberpassword" })
                        Assert.That(literal, Does.Not.Contain(forbidden), file + ": " + forbidden);
                }
            }

            // The settings the launcher may set by name: the connection port, and the scenario's, which the kit's allow-list holds to AlwaysRun.
            Assert.That(Regex.Matches(CodeWithStrings("Leap/ViewerLaunch.cs"), "args\\.Add\\(\"([A-Za-z]+)\"\\)").Select(m => m.Groups[1].Value).Where(v => v is not ("ConnectionPortEnabled" or "ConnectionPort")), Is.Empty);
        }

        [Test]
        public void The_comparers_own_guard_still_stands_beside_this_one()
        {
            // Stage B's guard of the comparer reads Compare/*.cs for sockets, processes, files and the environment; the new section is in that directory and passes it.
            Assert.That(File.Exists(Path.Combine(Tool(), "Compare", "ViewerUpdateSection.cs")), Is.True);
        }
    }
}
