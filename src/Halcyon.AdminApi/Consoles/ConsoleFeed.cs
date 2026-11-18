using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Channels;
using Halcyon.Framework;

namespace Halcyon.AdminApi.Consoles
{
    /// <summary>One line of console output, numbered from 1 in the order this process's console wrote it.</summary>
    public sealed record ConsoleLine(long Line, string Text);

    /// <summary>
    /// The console output of this process, as the admin API sees it (brief 10 stage 4): every line the console reports
    /// (<see cref="ICommandConsole.OnOutput"/>: log lines and command output alike) is numbered, kept in a scrollback of the
    /// last <see cref="ScrollbackLines"/> (as the old remote console kept), handed to every open stream, and added to the
    /// capture of the command whose work wrote it (<see cref="Capture"/>).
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
        private readonly int m_maxStreams;
        private readonly object m_lock = new object();
        private readonly Queue<ConsoleLine> m_scrollback = new Queue<ConsoleLine>(ScrollbackLines);
        private readonly List<Channel<ConsoleLine>> m_streams = new List<Channel<ConsoleLine>>();
        private readonly AsyncLocal<CommandCapture> m_capture = new AsyncLocal<CommandCapture>();
        private long m_last;
        private bool m_disposed;

        public ConsoleFeed(ICommandConsole console, int maxStreams)
        {
            m_console = console ?? throw new ArgumentNullException(nameof(console));
            if (maxStreams < 1)
                throw new ArgumentOutOfRangeException(nameof(maxStreams));
            m_maxStreams = maxStreams;

            // Random per feed (so per process start): an event id from an earlier run of the process is told apart from one of this run.
            Instance = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
            m_console.OnOutput += OnOutput;
        }

        /// <summary>The console this feed reads.</summary>
        public ICommandConsole Console
        {
            get { return m_console; }
        }

        /// <summary>Tells this run of the process's line numbers apart from another's in an event id.</summary>
        public string Instance { get; }

        /// <summary>The number of the last line written; 0 before any.</summary>
        public long LastLine
        {
            get { lock (m_lock) return m_last; }
        }

        /// <summary>The streams open now.</summary>
        public int OpenStreams
        {
            get { lock (m_lock) return m_streams.Count; }
        }

        private void OnOutput(string text)
        {
            try
            {
                text ??= String.Empty;
                if (text.Length > MaxLineLength)
                    text = text.Substring(0, MaxLineLength) + " [cut]";

                lock (m_lock)
                {
                    if (m_disposed)
                        return;

                    // Numbered and handed on under the lock, so every stream sees the lines in their order.
                    ConsoleLine line = new ConsoleLine(++m_last, text);
                    if (m_scrollback.Count == ScrollbackLines)
                        m_scrollback.Dequeue();
                    m_scrollback.Enqueue(line);
                    foreach (Channel<ConsoleLine> stream in m_streams)
                        stream.Writer.TryWrite(line);
                }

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
            return Instance + "-" + line.Line.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Opens a stream: the scrollback after the line a <c>Last-Event-ID</c> names (all of it for none, or for an id from
        /// another run of the process), then every new line. Null when <see cref="OpenStreams"/> is at its limit.
        /// </summary>
        public ConsoleStream Open(string lastEventId)
        {
            if (String.IsNullOrEmpty(lastEventId))
                lastEventId = null;
            long? after = After(lastEventId);
            lock (m_lock)
            {
                if (m_disposed || m_streams.Count >= m_maxStreams)
                    return null;

                Channel<ConsoleLine> channel = Channel.CreateBounded<ConsoleLine>(new BoundedChannelOptions(StreamBacklog)
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                    SingleWriter = false,
                });
                m_streams.Add(channel);

                long from = after ?? 0;
                List<ConsoleLine> backlog = m_scrollback.Where(l => l.Line > from).ToList();

                // Missed: lines after the one named that are no longer kept; unknown (null) when the id is of another run.
                long? missed;
                if (lastEventId == null)
                    missed = 0;
                else if (after == null)
                    missed = null;
                else
                    missed = Math.Max(0, (backlog.Count > 0 ? backlog[0].Line : m_last + 1) - from - 1);

                // Where the stream counts gaps from: the line resumed after, so the first line sent shows what is gone; for a new
                // stream, or one resuming another run, just before the first line it gets.
                long start = after ?? (backlog.Count > 0 ? backlog[0].Line - 1 : m_last);
                return new ConsoleStream(this, channel, backlog, missed, start);
            }
        }

        internal void Close(Channel<ConsoleLine> channel)
        {
            lock (m_lock)
                m_streams.Remove(channel);
            channel.Writer.TryComplete();
        }

        /// <summary>The line number a <c>Last-Event-ID</c> of this run names, or null (none, malformed, or another run's).</summary>
        private long? After(string lastEventId)
        {
            if (String.IsNullOrEmpty(lastEventId) || lastEventId.Length > 64)
                return null;
            int dash = lastEventId.IndexOf('-');
            if (dash <= 0 || !String.Equals(lastEventId.Substring(0, dash), Instance, StringComparison.Ordinal))
                return null;
            if (!Int64.TryParse(lastEventId.Substring(dash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out long line))
                return null;
            return Math.Min(line, LastLine);
        }

        public void Dispose()
        {
            List<Channel<ConsoleLine>> streams;
            lock (m_lock)
            {
                if (m_disposed)
                    return;
                m_disposed = true;
                streams = m_streams.ToList();
                m_streams.Clear();
            }

            m_console.OnOutput -= OnOutput;
            foreach (Channel<ConsoleLine> stream in streams)
                stream.Writer.TryComplete();
        }
    }

    /// <summary>One open stream of a <see cref="ConsoleFeed"/>: the scrollback it starts with, then the lines as they come.</summary>
    internal sealed class ConsoleStream : IDisposable
    {
        private readonly ConsoleFeed m_feed;
        private readonly Channel<ConsoleLine> m_channel;
        private long m_last;

        public ConsoleStream(ConsoleFeed feed, Channel<ConsoleLine> channel, IReadOnlyList<ConsoleLine> backlog, long? missed, long start)
        {
            m_feed = feed;
            m_channel = channel;
            Backlog = backlog;
            MissedAtStart = missed;
            m_last = start;
        }

        /// <summary>The scrollback lines to send first, each through <see cref="Gap"/> like the lines that follow.</summary>
        public IReadOnlyList<ConsoleLine> Backlog { get; }

        /// <summary>Lines after the resumed-from one that are no longer kept: 0 when none, null when unknown (an id of another run).</summary>
        public long? MissedAtStart { get; }

        public ChannelReader<ConsoleLine> Reader
        {
            get { return m_channel.Reader; }
        }

        /// <summary>
        /// The lines skipped before <paramref name="line"/> (dropped because this stream fell behind, or already in the backlog),
        /// and records it as the last seen. A line already sent (in the backlog and the channel both) is null: skip it.
        /// </summary>
        public long? Gap(ConsoleLine line)
        {
            if (line.Line <= m_last)
                return null;
            long gap = line.Line - m_last - 1;
            m_last = line.Line;
            return gap;
        }

        public void Dispose()
        {
            m_feed.Close(m_channel);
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
