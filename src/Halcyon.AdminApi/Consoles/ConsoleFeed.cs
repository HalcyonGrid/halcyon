using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using Halcyon.AdminApi.Events;
using Halcyon.Framework;

namespace Halcyon.AdminApi.Consoles
{
    /// <summary>One line of console output, numbered from 1 in the order this process's console wrote it.</summary>
    public sealed record ConsoleLine(long Line, string Text);

    /// <summary>
    /// The console output of this process, as the admin API sees it (brief 10 stage 4): every line the console reports
    /// (<see cref="ICommandConsole.OnOutput"/>: log lines and command output alike) is numbered, kept in a scrollback of the
    /// last <see cref="ScrollbackLines"/> (as the old remote console kept), handed to every open stream, and added to the
    /// capture of the command whose work wrote it (<see cref="Capture"/>). The numbering, scrollback, resume and gaps are the
    /// generic <see cref="EventFeed{T}"/>'s (brief 43 stage 1: the job event stream is its other user).
    ///
    /// The output event runs inside the console's (and the log's) writing, on whatever thread wrote: nothing here blocks,
    /// logs or throws there.
    /// </summary>
    internal sealed class ConsoleFeed : IDisposable
    {
        /// <summary>The lines kept for a stream that starts or resumes.</summary>
        public const int ScrollbackLines = 1000;

        /// <summary>A longer line (a long stack trace, say) is cut to this many characters, so the scrollback's size is bounded.</summary>
        public const int MaxLineLength = 8192;

        /// <summary>The lines a stream may fall behind by before the oldest are dropped (it is then told how many it missed).</summary>
        public const int StreamBacklog = 1000;

        private readonly ICommandConsole m_console;
        private readonly EventFeed<ConsoleLine> m_events;
        private readonly AsyncLocal<CommandCapture> m_capture = new AsyncLocal<CommandCapture>();
        private int m_disposed;

        public ConsoleFeed(ICommandConsole console, int maxStreams)
        {
            m_console = console ?? throw new ArgumentNullException(nameof(console));
            if (maxStreams < 1)
                throw new ArgumentOutOfRangeException(nameof(maxStreams));

            m_events = new EventFeed<ConsoleLine>(line => line.Line, ScrollbackLines, StreamBacklog, maxStreams, perOwner: ServerSentEvents.MaxStreamsPerAdministrator);
            m_console.OnOutput += OnOutput;
        }

        internal EventFeed<ConsoleLine> Events
        {
            get { return m_events; }
        }

        /// <summary>The console this feed reads.</summary>
        public ICommandConsole Console
        {
            get { return m_console; }
        }

        /// <summary>Tells this run of the process's line numbers apart from another's in an event id.</summary>
        public string Instance
        {
            get { return m_events.Instance; }
        }

        /// <summary>The number of the last line written; 0 before any.</summary>
        public long LastLine
        {
            get { return m_events.Last; }
        }

        /// <summary>The streams open now.</summary>
        public int OpenStreams
        {
            get { return m_events.OpenStreams; }
        }

        private void OnOutput(string text)
        {
            try
            {
                text ??= String.Empty;
                if (text.Length > MaxLineLength)
                    text = text.Substring(0, MaxLineLength) + " [cut]";

                // Numbered and handed on under the feed's lock, so every stream sees the lines in their order.
                if (m_events.Publish(number => new ConsoleLine(number, text)) == null)
                    return;

                m_capture.Value?.Add(text);
            }
            catch (Exception)
            {
                // Never into the console's or the log's writing.
            }
        }

        /// <summary>
        /// Until the returned scope is disposed, the lines written on this thread and by the work it starts are added to
        /// <paramref name="capture"/> as well: the output of one command, whatever else the process writes meanwhile.
        /// </summary>
        public IDisposable Capture(CommandCapture capture)
        {
            CommandCapture previous = m_capture.Value;
            m_capture.Value = capture;
            return new CaptureScope(this, previous);
        }

        private sealed class CaptureScope : IDisposable
        {
            private readonly ConsoleFeed m_feed;
            private readonly CommandCapture m_previous;

            public CaptureScope(ConsoleFeed feed, CommandCapture previous)
            {
                m_feed = feed;
                m_previous = previous;
            }

            public void Dispose()
            {
                m_feed.m_capture.Value = m_previous;
            }
        }

        /// <summary>
        /// The event id of a line: this run's <see cref="Instance"/> and the line's number, so <c>Last-Event-ID</c> can resume.
        /// </summary>
        public string EventId(ConsoleLine line)
        {
            return m_events.EventId(line);
        }

        /// <summary>
        /// Opens a stream: the scrollback after the line a <c>Last-Event-ID</c> names (all of it for none, or for an id from
        /// another run of the process), then every new line. Null when <see cref="OpenStreams"/> is at its limit.
        /// </summary>
        public ConsoleStream Open(string lastEventId)
        {
            EventStream<ConsoleLine> stream = m_events.Open(lastEventId);
            return stream == null ? null : new ConsoleStream(stream);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref m_disposed, 1) != 0)
                return;

            m_console.OnOutput -= OnOutput;
            m_events.Dispose();
        }
    }

    /// <summary>One open stream of a <see cref="ConsoleFeed"/>: the scrollback it starts with, then the lines as they come.</summary>
    internal sealed class ConsoleStream : IDisposable
    {
        private readonly EventStream<ConsoleLine> m_stream;

        public ConsoleStream(EventStream<ConsoleLine> stream)
        {
            m_stream = stream;
        }

        /// <summary>The scrollback lines to send first, each through <see cref="Gap"/> like the lines that follow.</summary>
        public IReadOnlyList<ConsoleLine> Backlog
        {
            get { return m_stream.Backlog; }
        }

        /// <summary>Lines after the resumed-from one that are no longer kept: 0 when none, null when unknown (an id of another run).</summary>
        public long? MissedAtStart
        {
            get { return m_stream.MissedAtStart; }
        }

        public ChannelReader<ConsoleLine> Reader
        {
            get { return m_stream.Reader; }
        }

        /// <summary>
        /// The lines skipped before <paramref name="line"/> (dropped because this stream fell behind, or already in the backlog),
        /// and records it as the last seen. A line already sent (in the backlog and the channel both) is null: skip it.
        /// </summary>
        public long? Gap(ConsoleLine line)
        {
            return m_stream.Gap(line);
        }

        public void Dispose()
        {
            m_stream.Dispose();
        }
    }

    /// <summary>The output of one command: the lines written by the work it ran, bounded.</summary>
    internal sealed class CommandCapture
    {
        public const int MaxLines = 10000;
        public const int MaxCharacters = 1024 * 1024;

        private readonly object m_lock = new object();
        private readonly List<string> m_lines = new List<string>();
        private int m_characters;
        private bool m_closed;

        /// <summary>Whether lines were left out because the output was longer than <see cref="MaxLines"/> or <see cref="MaxCharacters"/>.</summary>
        public bool Truncated { get; private set; }

        public void Add(string text)
        {
            lock (m_lock)
            {
                if (m_closed)
                    return;
                if (m_lines.Count >= MaxLines || m_characters + text.Length > MaxCharacters)
                {
                    Truncated = true;
                    return;
                }
                m_lines.Add(text);
                m_characters += text.Length;
            }
        }

        /// <summary>The lines so far; nothing is added afterwards (a command still running writes only to the console).</summary>
        public IReadOnlyList<string> Close()
        {
            lock (m_lock)
            {
                m_closed = true;
                return m_lines.ToList();
            }
        }
    }
}
