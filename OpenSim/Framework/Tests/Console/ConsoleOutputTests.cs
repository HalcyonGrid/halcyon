using System;
using System.Collections.Generic;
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
    }
}
