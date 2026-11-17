using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using log4net;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using log4net.Util;

namespace Halcyon.ServiceHost.Tests.Contract
{
    /// <summary>
    /// Collects what the process logs while it is alive, so a test can assert what is in the log and, more to the point, what is
    /// not: a token, a connection string, a request path, the text of an exception. Rendered messages and exception text are both
    /// searched by <see cref="Text"/>, because a logger that is handed an exception writes its message.
    /// <para>
    /// A capture sees <b>what is logged in its own flow of execution</b>: the test's thread, and whatever it starts after the capture exists
    /// (a task, a thread). It marks the flow with a log4net <see cref="LogicalThreadContext"/> property, which follows the execution context
    /// into tasks and threads, and one shared appender hands each marked event to the capture that owns the mark, and to no other. So two tests
    /// running at the same time in one process do not fill each other's captures with their own lines. Captures nest: the innermost sees what
    /// is logged inside it.
    /// </para>
    /// <para>
    /// What carries no mark is a line from a thread that did not inherit the test's context: above all Kestrel's request threads, which start
    /// without it. Those go to the capture when it is the <b>only</b> one alive (the usual case: the fixtures do not run in parallel), and
    /// to none when several are, because nothing says which test's service logged them. A test that asserts on what a service logged while
    /// answering requests must therefore not run in parallel with another capture; it fails ("expected one line, found none"), never passes
    /// on another test's line. Create the capture before the service starts.
    /// </para>
    /// </summary>
    public sealed class LogCapture : IDisposable
    {
        private const string Property = "halcyon.logcapture";

        private static readonly object s_gate = new object();
        private static readonly ConcurrentDictionary<string, LogCapture> s_live = new ConcurrentDictionary<string, LogCapture>();
        private static readonly RoutingAppender s_appender = new RoutingAppender();
        private static int s_count;
        private static Level s_level;
        private static bool s_configured;

        private readonly string m_id = Guid.NewGuid().ToString("N");
        private readonly object m_previousMark;
        private readonly List<LoggingEvent> m_events = new List<LoggingEvent>();
        private bool m_disposed;

        public LogCapture()
        {
            lock (s_gate)
            {
                Hierarchy hierarchy = Repository();
                if (s_count++ == 0)
                {
                    s_level = hierarchy.Root.Level;
                    s_configured = hierarchy.Configured;
                    s_appender.ActivateOptions();
                    hierarchy.Root.AddAppender(s_appender);
                    hierarchy.Root.Level = Level.All;
                    hierarchy.Configured = true;
                }

                s_live[m_id] = this;
            }

            m_previousMark = LogicalThreadContext.Properties[Property];
            LogicalThreadContext.Properties[Property] = m_id;
        }

        private static Hierarchy Repository()
        {
            return (Hierarchy)LogManager.GetRepository(typeof(TokenGuard).Assembly);
        }

        public IReadOnlyList<LoggingEvent> Events
        {
            get
            {
                lock (m_events)
                    return m_events.ToList();
            }
        }

        /// <summary>The events at one level, as rendered messages (and the exception, if there is one).</summary>
        public IReadOnlyList<string> Lines(Level level)
        {
            return Events.Where(e => e.Level == level).Select(Render).ToList();
        }

        /// <summary>Everything logged, as one string: every message and every exception, in full.</summary>
        public string Text()
        {
            return String.Join("\n", Events.Select(Render));
        }

        private static string Render(LoggingEvent e)
        {
            string exception = e.GetExceptionString();
            return e.RenderedMessage + (String.IsNullOrEmpty(exception) ? String.Empty : "\n" + exception);
        }

        private void Add(LoggingEvent loggingEvent)
        {
            lock (m_events)
            {
                if (!m_disposed)
                    m_events.Add(loggingEvent);
            }
        }

        public void Dispose()
        {
            lock (m_events)
            {
                if (m_disposed)
                    return;
                m_disposed = true;
            }

            // Back to the mark this capture found, so an outer capture sees what follows.
            LogicalThreadContext.Properties[Property] = m_previousMark;

            lock (s_gate)
            {
                s_live.TryRemove(m_id, out _);
                if (--s_count == 0)
                {
                    Hierarchy hierarchy = Repository();
                    hierarchy.Root.RemoveAppender(s_appender);
                    hierarchy.Root.Level = s_level;
                    hierarchy.Configured = s_configured;
                }
            }
        }

        /// <summary>The one appender on the root: gives each event to the capture whose mark it carries, and to no other.</summary>
        private sealed class RoutingAppender : AppenderSkeleton
        {
            protected override void Append(LoggingEvent loggingEvent)
            {
                // The properties are read now, on the logging thread, where the logical context is the logger's own.
                string id = loggingEvent.LookupProperty(Property) as string;
                LogCapture capture;
                if (id == null || !s_live.TryGetValue(id, out capture))
                {
                    // Not marked: a thread that did not inherit a capture's context. It is the capture's only if there is only one.
                    LogCapture[] live = s_live.Values.ToArray();
                    if (live.Length != 1)
                        return;
                    capture = live[0];
                }

                loggingEvent.Fix = FixFlags.Message | FixFlags.Exception | FixFlags.Properties;
                capture.Add(loggingEvent);
            }
        }
    }
}
