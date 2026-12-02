using System;
using System.Linq;
using Halcyon.AdminApi.Diagnostics;
using Halcyon.AdminApi.Events;
using log4net.Core;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The log feed behind <c>GET /v1/diagnostics/log</c> (ADR 0037, brief 43 stage 4): it reads the console appender, so it holds the process's log lines and
    /// <b>not</b> what a command wrote to the console, it cleans each line (<see cref="LogRedaction"/>) before it is kept, and it keeps the scrollback, the numbering and the bounds of the
    /// console feed's machinery.
    /// </summary>
    [TestFixture]
    public sealed class LogFeedTests
    {
        [Test]
        public void ALoggedLineIsNumberedAndKeptWithItsLevelAndTime()
        {
            using LogHarness log = new LogHarness();
            using LogFeed feed = new LogFeed(log.Appender, 4);

            log.Info("first");
            log.Log(Level.Warn, "second");

            using EventStream<LogLine> stream = feed.Open(null);
            Assert.That(stream.Backlog.Select(l => l.Line), Is.EqualTo(new long[] { 1, 2 }));
            Assert.That(stream.Backlog.Select(l => l.Level), Is.EqualTo(new[] { "INFO", "WARN" }));
            Assert.That(stream.Backlog[0].Text, Does.Contain("first").And.Contain("Test.Logger"));
            Assert.That(stream.Backlog[0].Text, Does.Not.EndWith("\n"), "the layout's line ending is not part of the line");
            Assert.That(stream.Backlog[0].Time, Is.EqualTo(DateTimeOffset.UtcNow).Within(TimeSpan.FromMinutes(1)));
        }

        [Test]
        public void WhatACommandWritesToTheConsoleIsNotInTheLog()
        {
            using LogHarness log = new LogHarness();
            using LogFeed feed = new LogFeed(log.Appender, 4);

            log.Info("a log line");
            log.Console.Output("COMMAND OUTPUT of somebody's command");
            log.Console.Notice("a notice {0}", "from a command");
            log.Info("another log line");

            using EventStream<LogLine> stream = feed.Open(null);
            Assert.That(stream.Backlog.Select(l => l.Text).ToList(), Has.Count.EqualTo(2));
            Assert.That(string.Join("\n", stream.Backlog.Select(l => l.Text)), Does.Not.Contain("COMMAND OUTPUT").And.Not.Contain("notice"));
        }

        [Test]
        public void TheAppendersThresholdDecidesWhatTheLogHolds()
        {
            using LogHarness log = new LogHarness(Level.Warn);
            using LogFeed feed = new LogFeed(log.Appender, 4);

            log.Info("below the threshold");
            log.Log(Level.Error, "above it");
            log.Appender.Threshold = Level.Debug;
            log.Log(Level.Debug, "now allowed");

            using EventStream<LogLine> stream = feed.Open(null);
            Assert.That(stream.Backlog.Select(l => l.Level), Is.EqualTo(new[] { "ERROR", "DEBUG" }));
        }

        [Test]
        public void ALineIsCleanedBeforeItIsKept()
        {
            using LogHarness log = new LogHarness();
            using LogFeed feed = new LogFeed(log.Appender, 4);

            log.Info("handler at http://sim.example.org:9000/CAPS/0a1b2c3d-1111-2222-3333-444455556666/ for Pwd=hunter2");
            log.Log(Level.Error, "failed", new InvalidOperationException("connection Server=db;Uid=a;Pwd=zzz9 refused for bob@example.org"));

            using EventStream<LogLine> stream = feed.Open(null);
            string everything = string.Join("\n", stream.Backlog.Select(l => l.Text));
            Assert.That(everything, Does.Not.Contain("0a1b2c3d").And.Not.Contain("hunter2").And.Not.Contain("zzz9").And.Not.Contain("bob@example.org").And.Not.Contain("Uid=a"));
            Assert.That(everything, Does.Contain("[redacted"));
        }

        [Test]
        public void ALongLineIsCutBackToAWordSoNoFrontHalfOfASecretIsLeft()
        {
            using LogHarness log = new LogHarness();
            using LogFeed feed = new LogFeed(log.Appender, 4);
            string token = "AbCdEfGhIjKlMnOpQrStUvWxYz0123456789-_AbCdEfGhIjKlMnOpQrStUvWxYz0123";
            // The cut falls inside the token: 8192 characters in, with the token starting 30 before.
            string line = new string('x', 8150) + " " + token + " tail";

            log.Info(line);

            using EventStream<LogLine> stream = feed.Open(null);
            string text = stream.Backlog.Single().Text;
            Assert.That(text.Length, Is.LessThanOrEqualTo(LogFeed.MaxLineLength + 16));
            Assert.That(text, Does.EndWith("[cut]"));
            Assert.That(text, Does.Not.Contain(token.Substring(0, 20)), "not even the front of the token");
        }

        [Test]
        public void ACutInsideALongBlobWithNoSpaceNearItLeavesNoPartOfTheSecret()
        {
            string token = "AbCdEfGhIjKlMnOpQrStUvWxYz0123456789-_AbCdEfGhIjKlMnOpQrStUvWxYz0123";
            // One run with no whitespace for thousands of characters, the secret's first 20 characters falling before the 128-character window the cut looks back through
            // (the front of a secret under the redaction's 40-character blob size and with no digit in it is not recognised).
            string line = "ERROR " + new string('x', 8192 - 6 - 128 - 20) + token + new string('y', 200);

            string text = LogFeed.Clean(line);

            Assert.That(text, Does.Not.Contain(token.Substring(0, 12)), "not even the front of the token");
            Assert.That(text, Does.EndWith("[cut]"));
        }

        [Test]
        public void ALongLineWithNoWhitespaceAtAllIsNotKeptPartly()
        {
            string line = new string('z', 9000);

            string cleaned = LogFeed.Clean(line);

            Assert.That(cleaned, Is.EqualTo(LogRedaction.Unchecked));
        }

        [Test]
        public void TheScrollbackKeepsTheLastThousandLinesAndResumeSaysWhatWasMissed()
        {
            using LogHarness log = new LogHarness();
            using LogFeed feed = new LogFeed(log.Appender, 4);
            for (int i = 1; i <= 1500; i++)
                log.Info("line " + i);

            using EventStream<LogLine> all = feed.Open(null);
            Assert.That(all.Backlog.Count, Is.EqualTo(LogFeed.ScrollbackLines));
            Assert.That(all.Backlog[0].Line, Is.EqualTo(501));

            using EventStream<LogLine> resumed = feed.Open(feed.Instance + "-100");
            Assert.That(resumed.MissedAtStart, Is.EqualTo(400));
        }

        [Test]
        public void OnlySoManyStreamsAreOpenAtOnceAndTheCapIsSixteenByDefault()
        {
            using LogHarness log = new LogHarness();
            using LogFeed feed = new LogFeed(log.Appender, LogFeed.DefaultMaxStreams);
            Assert.That(LogFeed.DefaultMaxStreams, Is.EqualTo(16));

            EventStream<LogLine>[] open = Enumerable.Range(0, 16).Select(_ => feed.Open(null)).ToArray();
            try
            {
                Assert.That(open, Has.All.Not.Null);
                Assert.That(feed.Open(null), Is.Null, "the seventeenth is refused");
            }
            finally
            {
                foreach (EventStream<LogLine> stream in open)
                    stream?.Dispose();
            }
        }

        [Test]
        public void AFeedThatIsDisposedStopsListeningToTheAppender()
        {
            using LogHarness log = new LogHarness();
            LogFeed feed = new LogFeed(log.Appender, 4);
            log.Info("kept");
            feed.Dispose();

            log.Info("not kept");

            Assert.That(feed.LastLine, Is.EqualTo(1));
        }

        [Test]
        public void ALoggerThatThrowsInTheFeedNeverReachesTheCaller()
        {
            using LogHarness log = new LogHarness();
            using LogFeed feed = new LogFeed(log.Appender, 4);

            Assert.That(() => log.Info(null), Throws.Nothing);
            Assert.That(() => log.Info(new string('\u0000', 10)), Throws.Nothing);
        }
    }
}
