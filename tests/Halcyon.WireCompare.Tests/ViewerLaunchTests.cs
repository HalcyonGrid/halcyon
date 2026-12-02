using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.WireCompare.Leap;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The command lines that start the owner's patched viewer (brief 51 stage C): <c>--leap</c> pointing at the driver, the fixed connection port the capture needs, the scenario's settings, <c>--purge</c> only for a cold cache,
    /// and **no password, no account name, no login option of any kind**. The <c>--leap</c> value is tokenised by the viewer with its own rules (a quote, a backslash escape); the tests read it back with an independent
    /// tokeniser written from those rules.
    /// </summary>
    [TestFixture]
    public class ViewerLaunchTests
    {
        /// <summary>The viewer's tokeniser for a <c>--leap</c> string (LLStringUtil::getTokens with the delimiters space, tab, CR and LF, the quotes " and ', and the backslash as the escape), as read.</summary>
        internal static List<string> ViewerTokens(string command)
        {
            List<string> tokens = new List<string>();
            StringBuilder current = new StringBuilder();
            bool any = false;
            char quote = '\0';
            for (int i = 0; i < command.Length; i++)
            {
                char c = command[i];
                if (c == '\\' && i + 1 < command.Length)
                {
                    current.Append(command[++i]);
                    any = true;
                }
                else if (quote != '\0')
                {
                    if (c == quote)
                        quote = '\0';
                    else
                        current.Append(c);
                }
                else if (c == '"' || c == '\'')
                {
                    quote = c;
                    any = true;
                }
                else if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                {
                    if (any)
                        tokens.Add(current.ToString());
                    current.Clear();
                    any = false;
                }
                else
                {
                    current.Append(c);
                    any = true;
                }
            }

            if (any)
                tokens.Add(current.ToString());
            return tokens;
        }

        internal static GridLabels Labels()
        {
            return GridLabels.Parse("halcyontest = halcyon\nlocal-dev = halcyon\n", out _);
        }

        private static ViewerLaunchOptions Options(Action<ViewerLaunchOptions> change = null)
        {
            ViewerLaunchOptions o = new ViewerLaunchOptions { Viewer = "/opt/firestorm/firestorm", Port = 13000, Directory = "/home/me/wire-captures", Tool = new[] { "/usr/bin/halcyon-wire" } };
            change?.Invoke(o);
            return o;
        }

        [Test]
        public void An_attended_viewer_gets_the_fixed_port_and_a_leap_line_that_points_at_the_driver()
        {
            IReadOnlyList<string> args = ViewerLaunch.Arguments(Options());
            Assert.That(args, Is.EqualTo(new[]
            {
                "--set", "ConnectionPortEnabled", "1", "--set", "ConnectionPort", "13000",
                "--leap", "/usr/bin/halcyon-wire drive --attended --dir /home/me/wire-captures",
            }));
        }

        [Test]
        public void A_cold_scenario_adds_purge_and_a_warm_one_does_not_and_the_scenarios_settings_follow_the_port()
        {
            IReadOnlyList<string> cold = ViewerLaunch.Arguments(Options(o => o.Scenario = Halcyon.WireCompare.Kit.ScenarioKit.Find("login-cold")));
            Assert.That(cold, Does.Contain("--purge"));
            Assert.That(ViewerLaunch.Arguments(Options(o => o.Scenario = Halcyon.WireCompare.Kit.ScenarioKit.Find("login-warm"))), Does.Not.Contain("--purge"));
            Assert.That(ViewerLaunch.Arguments(Options()), Does.Not.Contain("--purge"));
            IReadOnlyList<string> walk = ViewerLaunch.Arguments(Options(o => o.Scenario = Halcyon.WireCompare.Kit.ScenarioKit.Find("walk-wall")));
            int alwaysRun = walk.ToList().IndexOf("AlwaysRun");
            Assert.That(alwaysRun, Is.GreaterThan(0));
            Assert.That(walk[alwaysRun - 1], Is.EqualTo("--set"));
            Assert.That(walk[alwaysRun + 1], Is.EqualTo("0"));
            Assert.That(walk.ToList().IndexOf("ConnectionPort"), Is.LessThan(alwaysRun));
        }

        [Test]
        public void The_leap_line_names_the_scenario_for_a_login_run_and_carries_the_grid_for_an_unattended_one()
        {
            string leap = ViewerLaunch.Arguments(Options(o => o.Scenario = Halcyon.WireCompare.Kit.ScenarioKit.Find("login-cold")))[^1];
            Assert.That(ViewerTokens(leap), Is.EqualTo(new[] { "/usr/bin/halcyon-wire", "drive", "--attended", "--dir", "/home/me/wire-captures", "--scenario", "login-cold" }));
            IReadOnlyList<string> unattended = ViewerLaunch.Arguments(Options(o => { o.Unattended = true; o.GridLabel = "halcyon"; o.ViewerGridName = "halcyontest"; o.Labels = Labels(); o.Scenario = Halcyon.WireCompare.Kit.ScenarioKit.Find("idle-60"); }));
            Assert.That(unattended.Take(2), Is.EqualTo(new[] { "--grid", "halcyontest" }));
            Assert.That(unattended, Does.Not.Contain("--autologin"), "the owner logs in: the tool never starts a login");
            Assert.That(ViewerTokens(unattended[^1]), Is.EqualTo(new[] { "/usr/bin/halcyon-wire", "drive", "--unattended", "--dir", "/home/me/wire-captures", "--scenario", "idle-60", "--grid", "halcyon" }));
        }

        [Test]
        public void No_password_no_account_and_no_login_option_is_ever_on_a_command_line()
        {
            foreach (ViewerLaunchOptions o in new[]
            {
                Options(),
                Options(x => x.Scenario = Halcyon.WireCompare.Kit.ScenarioKit.Find("login-cold")),
                Options(x => { x.Unattended = true; x.GridLabel = "halcyon"; x.ViewerGridName = "halcyontest"; x.Labels = Labels(); x.Scenario = Halcyon.WireCompare.Kit.ScenarioKit.Find("idle-60"); }),
            })
            {
                // The --leap value is the driver's own command line (it names the scenario, and login-cold has the word in its name): the viewer's own arguments are checked without it, and the driver's words are held to a closed set.
                IReadOnlyList<string> args = ViewerLaunch.Arguments(o);
                string all = string.Join(" ", args.Take(args.Count - 1)).ToLowerInvariant();
                foreach (string forbidden in new[] { "password", "passwd", "login", "--loginuri", "--first", "--last", "--user", "token", "secret", "credential", "autologin", "userlogininfo", "--url", "slurl", "lastrunversion" })
                    Assert.That(all, Does.Not.Contain(forbidden), forbidden);
                Assert.That(args.Count(a => a.StartsWith("--", StringComparison.Ordinal)), Is.LessThanOrEqualTo(12));
                HashSet<string> driverWords = new HashSet<string> { "drive", "--attended", "--unattended", "--dir", "--scenario", "--grid", "--grid-labels" };
                foreach (string word in ViewerTokens(args[^1]).Skip(1).Where(w => w.StartsWith("--", StringComparison.Ordinal)))
                    Assert.That(driverWords, Does.Contain(word));
                for (int i = 0; i < args.Count; i++)
                {
                    if (args[i].StartsWith("--", StringComparison.Ordinal))
                        Assert.That(new[] { "--set", "--purge", "--grid", "--leap" }, Does.Contain(args[i]), "an option of the closed set");
                    if (args[i] == "--set")
                        Assert.That(new[] { "ConnectionPortEnabled", "ConnectionPort", "AlwaysRun" }, Does.Contain(args[i + 1]), "a setting of the closed set");
                    if (args[i] == "--grid")
                        Assert.That(o.Labels.Names(args[i + 1]) && o.Labels.LabelOf(args[i + 1]) == o.GridLabel, Is.True, "--grid is an id of the grid-label file that maps to the run's label");
                }
            }
        }

        [Test]
        public void An_unattended_viewer_line_refuses_second_life_by_label_and_by_the_viewers_grid_name_and_free_text_for_a_grid()
        {
            foreach (string name in new[] { "agni", "Second Life", "secondlife", "aditi", "sl-main", "slmain", "sl2", "linden" })
            {
                Assert.Throws<InvalidOperationException>(() => ViewerLaunch.Arguments(Options(o => { o.Unattended = true; o.GridLabel = "halcyon"; o.ViewerGridName = name; o.Labels = Labels(); })), name);
                Assert.Throws<InvalidOperationException>(() => ViewerLaunch.Arguments(Options(o => { o.Unattended = true; o.GridLabel = name; o.ViewerGridName = "halcyontest"; o.Labels = Labels(); })), name);
            }

            Assert.Throws<InvalidOperationException>(() => ViewerLaunch.Arguments(Options(o => { o.Unattended = true; o.GridLabel = "halcyon"; o.ViewerGridName = null; o.Labels = Labels(); })), "an unattended run names its grid");
            Assert.Throws<InvalidOperationException>(() => ViewerLaunch.Arguments(Options(o => { o.Unattended = true; o.GridLabel = "sl"; o.ViewerGridName = "x"; o.Labels = Labels(); })));
            // Free text is never passed on: --grid is a name the viewer looks up as a nick, a label and then as a DNS name, and an invalid one raises a dialog.
            foreach (string freeText in new[] { "magnum", "halcyontest.example.com", "halcyontest2", "127.0.0.1", "halcyon" })
                Assert.Throws<InvalidOperationException>(() => ViewerLaunch.Arguments(Options(o => { o.Unattended = true; o.GridLabel = "halcyon"; o.ViewerGridName = freeText; o.Labels = Labels(); })), freeText);
            Assert.Throws<InvalidOperationException>(() => ViewerLaunch.Arguments(Options(o => { o.Unattended = true; o.GridLabel = "halcyon"; o.ViewerGridName = "halcyontest"; o.Labels = null; })), "no label file, no unattended run");
            Assert.Throws<InvalidOperationException>(() => ViewerLaunch.Arguments(Options(o => { o.Unattended = true; o.GridLabel = "other"; o.ViewerGridName = "halcyontest"; o.Labels = GridLabels.Parse("halcyontest = other\n", out _); })), "the label other is never an unattended label");
            Assert.Throws<InvalidOperationException>(() => ViewerLaunch.Arguments(Options(o => { o.Unattended = true; o.GridLabel = "halcyon"; o.ViewerGridName = "halcyontest"; o.Labels = GridLabels.Parse("halcyontest = halcyon-two\n", out _); })), "an id the file maps to another label");
            Assert.That(ViewerLaunch.Arguments(Options(o => { o.Unattended = true; o.GridLabel = "halcyon"; o.ViewerGridName = "local-dev"; o.Labels = Labels(); })).Take(2), Is.EqualTo(new[] { "--grid", "local-dev" }), "an id of the file that maps to the label is fine");
        }

        [Test]
        public void A_scenario_setting_that_is_not_on_the_allow_list_is_refused_and_no_shipped_scenario_has_one()
        {
            string[] loginish = { "AutoLogin", "UserLoginInfo", "UserLoginInfoCmdLine", "LastRunVersion", "RememberPassword", "RememberUser", "FSLoginDontSavePassword", "FirstLoginThisInstall", "CmdLineLoginLocation", "CmdLineGridChoice", "LoginAsGod", "ConnectionPort", "CurrentGrid" };
            string wait = "{ \"op\": \"wait\", \"seconds\": 1 }";
            foreach (string name in loginish)
            {
                Halcyon.WireCompare.Kit.ScenarioFile s = Halcyon.WireCompare.Kit.ScenarioKit.Find("idle-60");
                Halcyon.WireCompare.Kit.ScenarioFile bad = new Halcyon.WireCompare.Kit.ScenarioFile { Name = s.Name, Steps = s.Steps, Cache = s.Cache, ViewerSettings = new Dictionary<string, string> { [name] = "1" } };
                Assert.Throws<InvalidOperationException>(() => ViewerLaunch.Arguments(Options(o => o.Scenario = bad)), "the launcher refuses " + name + " even from a scenario the validator did not see");
                Assert.That(Halcyon.WireCompare.Kit.ScenarioKit.Validate(ScenarioKitRulesTests.Probe(wait, settings: "{ \"" + name + "\": \"1\" }"), out _), Has.Some.Contain("allow-list"), name);
            }

            Assert.That(Halcyon.WireCompare.Kit.ScenarioKit.Validate(ScenarioKitRulesTests.Probe(wait, settings: "{ \"AlwaysRun\": \"2\" }"), out _), Has.Some.Contain("allow-list"), "a value outside 0 and 1");
            Assert.That(Halcyon.WireCompare.Kit.ScenarioKit.Validate(ScenarioKitRulesTests.Probe(wait, settings: "{ \"AlwaysRun\": \"1\" }"), out _), Is.Empty);
            foreach (Halcyon.WireCompare.Kit.ScenarioFile s in Halcyon.WireCompare.Kit.ScenarioKit.All)
                Assert.That(s.ViewerSettings.Keys, Is.SubsetOf(new[] { "AlwaysRun" }), s.Name + ": today only AlwaysRun is set by a shipped scenario");
        }

        [Test]
        public void A_path_with_a_space_a_quote_or_a_backslash_is_quoted_so_that_the_viewer_reads_it_back_whole()
        {
            foreach (string path in new[] { "/home/me/my tools/halcyon-wire", "/home/me/it's here/hw", "/home/me/a\\b/hw", "/home/me/\"quoted\"/hw", "/home/me/plain-path_1.2/hw" })
            {
                string leap = ViewerLaunch.Arguments(Options(o => o.Tool = new[] { path }))[^1];
                Assert.That(ViewerTokens(leap), Is.EqualTo(new[] { path, "drive", "--attended", "--dir", "/home/me/wire-captures" }), path);
            }

            string dir = ViewerLaunch.Arguments(Options(o => o.Directory = "/home/me/wire captures"))[^1];
            Assert.That(ViewerTokens(dir).Last(), Is.EqualTo("/home/me/wire captures"));
            string dotnet = ViewerLaunch.Arguments(Options(o => o.Tool = new[] { "/usr/bin/dotnet", "/opt/wire tool/halcyon-wire.dll" }))[^1];
            Assert.That(ViewerTokens(dotnet).Take(2), Is.EqualTo(new[] { "/usr/bin/dotnet", "/opt/wire tool/halcyon-wire.dll" }));
        }

        [Test]
        public void A_value_that_cannot_be_quoted_is_refused_and_never_written_out()
        {
            Assert.Throws<InvalidOperationException>(() => ViewerLaunch.Arguments(Options(o => o.Directory = "/home/me/a\nb")));
            Assert.Throws<InvalidOperationException>(() => ViewerLaunch.Arguments(Options(o => o.Tool = new[] { "/usr/bin/hw\0x" })));
            Assert.Throws<InvalidOperationException>(() => ViewerLaunch.Arguments(Options(o => o.Port = 0)));
            Assert.Throws<InvalidOperationException>(() => ViewerLaunch.Arguments(Options(o => o.Port = 70000)));
            Assert.Throws<InvalidOperationException>(() => ViewerLaunch.Arguments(Options(o => o.Directory = null)));
        }

        [Test]
        public void The_line_printed_for_a_shell_quotes_every_argument_and_reads_back_the_same()
        {
            string line = ViewerLaunch.ShellLine("/opt/fire storm/firestorm", ViewerLaunch.Arguments(Options(o => o.Tool = new[] { "/usr/bin/it's" })));
            Assert.That(line, Does.StartWith("'/opt/fire storm/firestorm' --set ConnectionPortEnabled 1 --set ConnectionPort 13000 --leap "));
            Assert.That(line, Does.Contain("it'\\''s"), "a single quote inside single quotes is closed, escaped and opened again");
            Assert.That(line.Contains('\n'), Is.False);
        }

        [Test]
        public void The_tool_command_is_the_running_executable_or_the_dotnet_host_with_the_assembly()
        {
            string[] tool = ViewerLaunch.ToolCommand();
            Assert.That(tool.Length, Is.InRange(1, 2));
            Assert.That(tool.All(t => t.Length > 0 && Path.IsPathRooted(t)), Is.True, "absolute: the viewer changes directory before it starts a child");
        }
    }
}
