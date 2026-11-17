using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using OpenSim.Framework.Console;

namespace OpenSim.Framework.Tests.Console
{
    /// <summary>
    /// What a console reports through its output event, which the admin API's console routes read (handoff brief 10 stage 4),
    /// and the guard that stops a command run for someone not at the terminal from reading it.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ConsoleOutputTests
    {
        private static List<string> Watch(CommandConsole console)
        {
            List<string> lines = new List<string>();
            console.OnOutput += text => { lock (lines) lines.Add(text); };
            return lines;
        }

        [Test]
        public void ThePlainConsoleReportsItsOutput()
        {
            CommandConsole console = new CommandConsole("Test");
            List<string> lines = Watch(console);

            console.Output("one");
            console.Output("two", "warn");
            console.OutputFormat("three {0}", 3);

            Assert.That(lines, Is.EqualTo(new[] { "one", "two", "three 3" }));
        }

        [Test]
        public void TheLocalConsoleReportsEachLineOnce()
        {
            LocalConsole console = new LocalConsole("Test");
            List<string> lines = Watch(console);

            console.Output("one");
            console.Output("two", "error");

            Assert.That(lines, Is.EqualTo(new[] { "one", "two" }));
        }

        [Test]
        public void NoticesAndWarningsAreReportedToo()
        {
            CommandConsole console = new CommandConsole("Test");
            List<string> lines = Watch(console);

            console.Notice("usage: kick <name> [{0}]", 2);
            console.Warn("plain {{text}} without arguments");
            console.Error("sender", "failed {0}", 1);

            Assert.That(lines, Is.EqualTo(new[] { "usage: kick <name> [2]", "plain {text} without arguments", "[SENDER] failed 1" }));
        }

        [Test]
        public void ACommandsOutputIsReported()
        {
            CommandConsole console = new CommandConsole("Test");
            console.Commands.AddCommand("test", false, "say hello", "say hello", "Says hello", (module, args) => console.Output("hello " + args.Length));
            List<string> lines = Watch(console);

            console.RunCommand("say hello");

            Assert.That(lines, Is.EqualTo(new[] { "hello 2" }));
        }

        [Test]
        public void RunCommandSaysWhetherTheLineNamedACommand()
        {
            CommandConsole console = new CommandConsole("Test");
            console.Commands.AddCommand("test", false, "say hello", "say hello", "Says hello", (module, args) => { });
            console.Commands.AddCommand("test", false, "say hi", "say hi", "Says hi", (module, args) => { });

            Assert.That(console.RunCommand("say hello"), Is.True);
            Assert.That(console.RunCommand("say hel"), Is.True, "an abbreviation that fits one");
            Assert.That(console.RunCommand("say h"), Is.False, "one that fits two");
            Assert.That(console.RunCommand("frobnicate"), Is.False);
        }

        [Test]
        public void APromptWithoutInputThrowsInsteadOfReadingTheTerminal()
        {
            CommandConsole console = new CommandConsole("Test");

            using (ConsoleBase.WithoutInput())
            {
                ConsoleInputUnavailableException e = Assert.Throws<ConsoleInputUnavailableException>(() => console.CmdPrompt("First name"));
                Assert.That(e.Prompt, Is.EqualTo("First name"));
                Assert.Throws<ConsoleInputUnavailableException>(() => console.CmdPrompt("Last name", "User"));
                Assert.Throws<ConsoleInputUnavailableException>(() => console.PasswdPrompt("Password"));
                Assert.Throws<ConsoleInputUnavailableException>(() => console.CmdPrompt("Choice", "a", new List<string> { "a", "b" }));
                Assert.That(ConsoleBase.InputUnavailable, Is.True);
            }

            Assert.That(ConsoleBase.InputUnavailable, Is.False, "the scope ends");
        }

        [Test]
        public async Task TheGuardIsSeenByWorkTheCommandStartsAndNotByOtherThreads()
        {
            bool started;
            using (ConsoleBase.WithoutInput())
                started = await Task.Run(() => ConsoleBase.InputUnavailable);
            bool elsewhere = await Task.Run(() => ConsoleBase.InputUnavailable);

            Assert.That(started, Is.True, "work started inside the scope");
            Assert.That(elsewhere, Is.False, "work started after it");
        }

        [Test]
        public void ASubscriberThatThrowsDoesNotAbortTheCommandOrStarveTheOthers()
        {
            CommandConsole console = new CommandConsole("Test");
            console.Commands.AddCommand("test", false, "work", "work", "Writes three lines", (module, args) =>
            {
                console.Notice("one");
                console.Warn("two");
                console.Output("three");
                console.Output("four", "warn");
            });
            console.OnOutput += text => throw new NullReferenceException("a stale viewer console");
            List<string> lines = Watch(console);
            console.OnOutput += text => throw new InvalidOperationException("after the watcher");

            bool ran = false;
            Assert.DoesNotThrow(() => ran = console.RunCommand("work"));

            Assert.That(ran, Is.True);
            Assert.That(lines, Is.EqualTo(new[] { "one", "two", "three", "four" }), "the subscriber after the failing one still got every line the command wrote");
        }

        [Test]
        public void AFailingSubscriberIsLoggedByTypeOnlyAndNotOnEveryLine()
        {
            log4net.Appender.MemoryAppender appender = new log4net.Appender.MemoryAppender();
            log4net.Repository.Hierarchy.Hierarchy repository = (log4net.Repository.Hierarchy.Hierarchy)log4net.LogManager.GetRepository(typeof(CommandConsole).Assembly);
            log4net.Core.Level previous = repository.Root.Level;
            appender.Threshold = log4net.Core.Level.All;
            appender.ActivateOptions();
            repository.Root.AddAppender(appender);
            repository.Root.Level = log4net.Core.Level.All;
            repository.Configured = true;
            try
            {
                CommandConsole console = new CommandConsole("Test");
                console.OnOutput += text => throw new InvalidOperationException("secret-in-the-message " + text);

                for (int i = 0; i < 25; i++)
                    console.Output("line " + i);

                List<string> logged = new List<string>();
                foreach (log4net.Core.LoggingEvent e in appender.GetEvents())
                    logged.Add(e.RenderedMessage + (e.ExceptionObject == null ? "" : e.ExceptionObject.ToString()));
                string[] mine = logged.Where(l => l.Contains("[CONSOLE]")).ToArray();

                Assert.That(mine, Has.Length.EqualTo(1), "25 failures, one report: " + String.Join("\n", logged));
                Assert.That(mine[0], Does.Contain("InvalidOperationException"));
                Assert.That(String.Join("\n", logged), Does.Not.Contain("secret-in-the-message"), "the exception's message is not logged");
                Assert.That(String.Join("\n", logged), Does.Not.Contain("line 1"), "nor the line");
            }
            finally
            {
                repository.Root.RemoveAppender(appender);
                repository.Root.Level = previous;
            }
        }

        /// <summary>What the terminal gets for a console's writes while <paramref name="write"/> runs.</summary>
        private static string AtTheTerminal(Action write)
        {
            System.IO.TextWriter before = System.Console.Out;
            System.IO.StringWriter terminal = new System.IO.StringWriter();
            System.Console.SetOut(terminal);
            try
            {
                write();
            }
            finally
            {
                System.Console.SetOut(before);
            }
            return terminal.ToString();
        }

        [TestCase("db_password")]
        [TestCase("RESP_CONNECTION")]
        [TestCase("aperture_server_caps_token")]
        [TestCase("Secret")]
        [TestCase("api_key")]
        [TestCase("core_connection_string")]
        [TestCase("ServiceCredentials")]
        public void ASettingWhoseNameSaysItIsASecretIsOne(string key)
        {
            Assert.That(ConsoleRedaction.IsSensitiveKey(key), Is.True);
        }

        [TestCase("listen")]
        [TestCase("region_name")]
        [TestCase("")]
        [TestCase(null)]
        public void OtherSettingsAreNot(string key)
        {
            Assert.That(ConsoleRedaction.IsSensitiveKey(key), Is.False);
        }

        [Test]
        public void ASecretNoticeIsShownAtTheTerminalAndRedactedInTheOutputEvent()
        {
            CommandConsole console = new CommandConsole("Test");
            List<string> lines = Watch(console);

            string terminal = AtTheTerminal(() =>
            {
                console.Notice("{0}", new object[] { "CONFIG GET Db password: " + ConsoleRedaction.Value("password", "hunter2") });
                console.Notice("{0}", new object[] { "CONFIG GET Db host: " + ConsoleRedaction.Value("host", "db.example") });
                console.Error("CONFIG", "{0}", "CONFIG SET Db db_password " + ConsoleRedaction.Value("db_password", "hunter3"));
            });

            Assert.That(terminal, Does.Contain("password: hunter2"), "the operator at the terminal sees the value");
            Assert.That(terminal, Does.Not.Contain("").And.Not.Contain(""), "the marks are not shown");
            Assert.That(lines, Is.EqualTo(new[]
            {
                "CONFIG GET Db password: [redacted]",
                "CONFIG GET Db host: db.example",
                "[CONFIG] CONFIG SET Db db_password [redacted]",
            }));
        }

        [Test]
        public void ASecretInAnOutputBlockIsRedactedInTheOutputEventOnEveryConsole()
        {
            foreach (CommandConsole console in new CommandConsole[] { new CommandConsole("Test"), new LocalConsole("Test") })
            {
                List<string> lines = Watch(console);

                string terminal = AtTheTerminal(() => console.Output("Region R caps:\n   Seed " + ConsoleRedaction.Secret("/CAPS/abc-123/") + "  done"));

                Assert.That(terminal, Does.Contain("/CAPS/abc-123/"), console.GetType().Name);
                Assert.That(lines, Is.EqualTo(new[] { "Region R caps:\n   Seed [redacted]  done" }), console.GetType().Name);
            }
        }

        [Test]
        public void AnUnclosedMarkHidesTheRestAndUnmarkedTextIsUntouched()
        {
            Assert.That(ConsoleRedaction.ForOutputEvent("a b c"), Is.EqualTo("a [redacted]"));
            Assert.That(ConsoleRedaction.ForOutputEvent("a b c"), Is.EqualTo("a b c"));
            Assert.That(ConsoleRedaction.ForOutputEvent("plain [redacted] text"), Is.EqualTo("plain [redacted] text"));
            Assert.That(ConsoleRedaction.ForOutputEvent(null), Is.Null);
        }

        [Test]
        public void ACommandRestrictedToTheTerminalRunsThereAndIsRefusedForAnApiCaller()
        {
            CommandConsole console = new CommandConsole("Test");
            int ran = 0;
            console.Commands.AddCommand("test", false, "config set", "config set <a> <b>", "Sets", (module, args) => ran++);
            console.Commands.AddCommand("test", false, "config get", "config get <a>", "Gets", (module, args) => ran += 10);
            console.Commands.RestrictToTerminal("config set");

            Assert.That(console.RunCommand("config set a b"), Is.True, "at the terminal");
            Assert.That(ran, Is.EqualTo(1));

            using (ConsoleBase.AsApiCaller())
            {
                CommandForbiddenException forbidden = Assert.Throws<CommandForbiddenException>(() => console.RunCommand("config set a b"));
                Assert.That(forbidden.Command, Is.EqualTo("config set"));
                Assert.Throws<CommandForbiddenException>(() => console.RunCommand("conf se a b"), "an abbreviation is the same command");
                Assert.That(console.RunCommand("config get a"), Is.True, "its sibling is not restricted");
            }

            Assert.That(ran, Is.EqualTo(11), "the refused ones did not run");
            Assert.That(console.RunCommand("config set a b"), Is.True, "the scope ends");
            Assert.That(ran, Is.EqualTo(12));
            Assert.Throws<ArgumentException>(() => console.Commands.RestrictToTerminal("no such command"));
        }
    }
}
