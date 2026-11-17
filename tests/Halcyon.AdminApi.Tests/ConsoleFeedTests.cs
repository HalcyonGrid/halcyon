using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.AdminApi.Consoles;
using NUnit.Framework;
using OpenSim.Framework.Console;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>The console feed behind the stream: the scrollback, resuming, a stream that falls behind, and the bounds.</summary>
    [TestFixture]
    public sealed class ConsoleFeedTests
    {
        private static void Write(CommandConsole console, int count, string prefix = "line ")
        {
            for (int i = 1; i <= count; i++)
                console.Output(prefix + i);
        }

        [Test]
        public void TheScrollbackKeepsTheLastThousandLines()
        {
            CommandConsole console = new CommandConsole("Test");
            using ConsoleFeed feed = new ConsoleFeed(console, 4);
            Write(console, 1500);

            using ConsoleStream stream = feed.Open(null);

            Assert.That(stream.Backlog.Count, Is.EqualTo(ConsoleFeed.ScrollbackLines));
            Assert.That(stream.Backlog[0], Is.EqualTo(new ConsoleLine(501, "line 501")));
            Assert.That(stream.Gap(stream.Backlog[0]), Is.EqualTo(0), "a new stream is not told of lines before its scrollback");
            Assert.That(stream.Gap(stream.Backlog[1]), Is.EqualTo(0));
            Assert.That(stream.Backlog.Last(), Is.EqualTo(new ConsoleLine(1500, "line 1500")));
            Assert.That(stream.MissedAtStart, Is.EqualTo(0), "a new stream missed nothing: it asked for no line");
        }

        [Test]
        public void ResumingFromALineNoLongerKeptSaysHowManyWereMissed()
        {
            CommandConsole console = new CommandConsole("Test");
            using ConsoleFeed feed = new ConsoleFeed(console, 4);
            Write(console, 1500);

            using ConsoleStream stream = feed.Open(feed.Instance + "-100");

            Assert.That(stream.MissedAtStart, Is.EqualTo(400), "lines 101 to 500 are gone");
            Assert.That(stream.Backlog[0].Line, Is.EqualTo(501));
            Assert.That(stream.Gap(stream.Backlog[0]), Is.EqualTo(400), "the first line sent carries the gap");
        }

        [TestCase("")]
        [TestCase("garbage")]
        [TestCase("-5")]
        [TestCase("abcdef01-x")]
        public void AMalformedOrForeignIdGivesTheWholeScrollbackAndAnUnknownGap(string id)
        {
            CommandConsole console = new CommandConsole("Test");
            using ConsoleFeed feed = new ConsoleFeed(console, 4);
            Write(console, 3);

            using ConsoleStream stream = feed.Open(id);

            Assert.That(stream.Backlog.Select(l => l.Line), Is.EqualTo(new long[] { 1, 2, 3 }));
            Assert.That(stream.MissedAtStart, id.Length == 0 ? Is.EqualTo(0) : Is.Null);
        }

        [Test]
        public void AnIdAheadOfTheConsoleResumesAtTheEnd()
        {
            CommandConsole console = new CommandConsole("Test");
            using ConsoleFeed feed = new ConsoleFeed(console, 4);
            Write(console, 3);

            using ConsoleStream stream = feed.Open(feed.Instance + "-99999");
            console.Output("new");

            Assert.That(stream.Backlog, Is.Empty);
            Assert.That(stream.Reader.TryRead(out ConsoleLine line), Is.True);
            Assert.That(stream.Gap(line), Is.EqualTo(0), "resumed at line 3; this is line 4");
            Assert.That(line.Text, Is.EqualTo("new"));
        }

        [Test]
        public void AStreamThatFallsBehindLosesTheOldestAndIsToldHowMany()
        {
            CommandConsole console = new CommandConsole("Test");
            using ConsoleFeed feed = new ConsoleFeed(console, 4);
            using ConsoleStream stream = feed.Open(null);

            Write(console, ConsoleFeed.StreamBacklog + 250);

            Assert.That(stream.Reader.TryRead(out ConsoleLine first), Is.True);
            Assert.That(first.Line, Is.EqualTo(251));
            Assert.That(stream.Gap(first), Is.EqualTo(250));
            Assert.That(stream.Reader.TryRead(out ConsoleLine second), Is.True);
            Assert.That(stream.Gap(second), Is.EqualTo(0));
        }

        [Test]
        public void ALongLineIsCut()
        {
            CommandConsole console = new CommandConsole("Test");
            using ConsoleFeed feed = new ConsoleFeed(console, 4);
            console.Output(new string('x', ConsoleFeed.MaxLineLength * 2));

            using ConsoleStream stream = feed.Open(null);

            Assert.That(stream.Backlog[0].Text.Length, Is.LessThan(ConsoleFeed.MaxLineLength + 16));
        }

        [Test]
        public void StreamsAreBoundedAndAClosedOneFreesItsPlace()
        {
            CommandConsole console = new CommandConsole("Test");
            using ConsoleFeed feed = new ConsoleFeed(console, 2);

            ConsoleStream one = feed.Open(null);
            using ConsoleStream two = feed.Open(null);
            Assert.That(feed.Open(null), Is.Null);

            one.Dispose();
            using ConsoleStream three = feed.Open(null);
            Assert.That(three, Is.Not.Null);
            Assert.That(feed.OpenStreams, Is.EqualTo(2));
        }

        [Test]
        public void ACaptureHoldsItsOwnFlowsLinesOnlyAndIsBounded()
        {
            CommandConsole console = new CommandConsole("Test");
            using ConsoleFeed feed = new ConsoleFeed(console, 2);
            CommandCapture capture = new CommandCapture();

            console.Output("before");
            using (feed.Capture(capture))
                Write(console, CommandCapture.MaxLines + 5);
            console.Output("after");

            Assert.That(capture.Truncated, Is.True);
            IReadOnlyList<string> lines = capture.Close();
            Assert.That(lines.Count, Is.EqualTo(CommandCapture.MaxLines));
            Assert.That(lines[0], Is.EqualTo("line 1"));
        }

        [Test]
        public void DisposingStopsListeningAndEndsTheStreams()
        {
            CommandConsole console = new CommandConsole("Test");
            ConsoleFeed feed = new ConsoleFeed(console, 2);
            ConsoleStream stream = feed.Open(null);

            feed.Dispose();
            console.Output("after");

            Assert.That(stream.Reader.Completion.IsCompleted, Is.True);
            Assert.That(feed.LastLine, Is.EqualTo(0));
            Assert.That(feed.Open(null), Is.Null);
        }
    }
}
