using System;
using Halcyon.AdminApi.Events;
using Halcyon.Framework.Console;

namespace Halcyon.AdminApi.Diagnostics
{
    /// <summary>One line of the process's log, numbered from 1 in the order the console appender accepted it, and already cleaned by <see cref="LogRedaction"/>.</summary>
    /// <param name="Line">The line's number in this run of the process.</param>
    /// <param name="Time">When it was logged (UTC).</param>
    /// <param name="Level">The level's name (<c>DEBUG</c>, <c>INFO</c>, <c>WARN</c>, <c>ERROR</c>, <c>FATAL</c>).</param>
    /// <param name="Text">The line as the layout rendered it, with an exception's text, without the line ending, with secrets replaced by <c>[redacted: ...]</c>.</param>
    public sealed record LogLine(long Line, DateTimeOffset Time, string Level, string Text);

    /// <summary>
    /// The process's log as the admin API's stream sees it (ADR 0037, brief 43 stage 4): the lines the <b>console appender</b> accepts (<see cref="AnsiConsoleAppender.LogLine"/>, so what the
    /// operator sets with <c>set log level</c> or <c>PUT /v1/diagnostics/log-level</c> is what is here), each cleaned by <see cref="LogRedaction"/> <b>before</b> it is numbered and kept, in a
    /// scrollback of the last <see cref="ScrollbackLines"/>, handed to every open stream. Unlike the console feed it never sees what a command wrote to the console (that does not
    /// pass through an appender), so one caller cannot read another's command output here. The numbering, scrollback, resume and gaps are the generic <see cref="EventFeed{T}"/>'s.
    ///
    /// The tap runs inside the logging call, on whatever thread logged: nothing here blocks, logs or throws.
    /// </summary>
    internal sealed class LogFeed : IDisposable
    {
        /// <summary>The lines kept for a stream that starts or resumes.</summary>
        public const int ScrollbackLines = 1000;

        /// <summary>A longer line (a long stack trace, say) is cut to about this many characters, so the scrollback's size is bounded.</summary>
        public const int MaxLineLength = 8192;

        /// <summary>The lines a stream may fall behind by before the oldest are dropped (it is then told how many it missed).</summary>
        public const int StreamBacklog = 1000;

        /// <summary>The streams one process keeps open at once, as the console's.</summary>
        public const int DefaultMaxStreams = 16;

        /// <summary>When a line is cut, it goes back to a space within this many characters, or this many are dropped: a cut never leaves the front of a long token.</summary>
        private const int CutBack = 128;

        private readonly AnsiConsoleAppender m_appender;
        private readonly EventFeed<LogLine> m_events;
        private int m_disposed;

        public LogFeed(AnsiConsoleAppender appender, int maxStreams)
        {
            m_appender = appender ?? throw new ArgumentNullException(nameof(appender));
            if (maxStreams < 1)
                throw new ArgumentOutOfRangeException(nameof(maxStreams));

            m_events = new EventFeed<LogLine>(line => line.Line, ScrollbackLines, StreamBacklog, maxStreams, perOwner: ServerSentEvents.MaxStreamsPerAdministrator);
            m_appender.LogLine += OnLogLine;
        }

        internal EventFeed<LogLine> Events
        {
            get { return m_events; }
        }

        /// <summary>Tells this run of the process's line numbers apart from another's in an event id.</summary>
        public string Instance
        {
            get { return m_events.Instance; }
        }

        /// <summary>The number of the last line kept; 0 before any.</summary>
        public long LastLine
        {
            get { return m_events.Last; }
        }

        /// <summary>The streams open now.</summary>
        public int OpenStreams
        {
            get { return m_events.OpenStreams; }
        }

        /// <summary>Opens a stream: the scrollback after the line a <c>Last-Event-ID</c> names (all of it for none), then every new line. Null when the streams are at their limit.</summary>
        public EventStream<LogLine> Open(string lastEventId)
        {
            return m_events.Open(lastEventId);
        }

        private void OnLogLine(DateTime utc, string level, string text)
        {
            try
            {
                // Cut first, back to a word, then clean: a cut after the cleaning could leave the front half of what the rule would have recognised whole.
                string line = Clean(text);
                DateTimeOffset when = utc.Kind == DateTimeKind.Unspecified ? new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)) : new DateTimeOffset(utc);
                string name = String.IsNullOrEmpty(level) ? "UNKNOWN" : level;
                m_events.Publish(number => new LogLine(number, when, name, line));
            }
            catch (Exception)
            {
                // Never into the logging call.
            }
        }

        /// <summary>The line without its line ending, cut to a bounded length back to a word, and cleaned. Public to the assembly so the tests can pin it.</summary>
        internal static string Clean(string text)
        {
            text = (text ?? String.Empty).TrimEnd('\r', '\n');
            bool cut = false;
            if (text.Length > MaxLineLength)
            {
                int end = MaxLineLength;
                int space = text.LastIndexOfAny(new[] { ' ', '\t', '\r', '\n' }, end - 1, CutBack);
                end = space > 0 ? space : end - CutBack;
                text = text.Substring(0, end);
                cut = true;
            }

            text = LogRedaction.Redact(text);
            return cut ? text.TrimEnd() + " [cut]" : text;
        }

        public void Dispose()
        {
            if (System.Threading.Interlocked.Exchange(ref m_disposed, 1) != 0)
                return;

            m_appender.LogLine -= OnLogLine;
            m_events.Dispose();
        }
    }
}
