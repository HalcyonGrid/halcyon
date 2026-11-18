using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Channels;

namespace Halcyon.AdminApi.Events
{
    /// <summary>
    /// A numbered, resumable feed of events for server-sent streams (ADR 0037 decision 6): what the console stream's machinery was, made generic so
    /// the job event stream and the console stream are two users of one piece. Each event is numbered from 1 in the order it was published, kept in
    /// a scrollback of the last <c>scrollback</c> events, handed to every open stream, and identified by <c>&lt;instance&gt;-&lt;number&gt;</c>, so a
    /// <c>Last-Event-ID</c> resumes after it; an id of another run of the process (another <see cref="Instance"/>) resumes from nothing and says
    /// that what was missed is unknown. A stream that falls behind by more than its backlog loses the oldest events and is told how many.
    ///
    /// <see cref="Publish"/> may be called from any thread, including the console's and the log's own writing: nothing here blocks, logs or throws there.
    /// </summary>
    internal enum OpenResult
    {
        Opened,

        /// <summary>The owner already holds the most streams one owner may.</summary>
        TooManyForOwner,

        /// <summary>The feed serves the most streams it may, or has been disposed.</summary>
        TooManyInTotal,
    }

    internal sealed class EventFeed<T> : IDisposable where T : class
    {
        private readonly Func<T, long> m_number;
        private readonly int m_scrollback;
        private readonly int m_streamBacklog;
        private readonly int m_maxStreams;
        private readonly int m_perOwner;
        private readonly Dictionary<Channel<T>, string> m_owners = new Dictionary<Channel<T>, string>();
        private readonly object m_lock = new object();
        private readonly Queue<T> m_kept;
        private readonly List<Channel<T>> m_streams = new List<Channel<T>>();
        private long m_last;
        private bool m_disposed;

        /// <param name="number">The sequence number an event carries (the number <see cref="Publish"/> gave it).</param>
        /// <param name="perOwner">The most streams one owner (an administrator, whichever token they hold) may have open at once; 0 for no limit.</param>
        public EventFeed(Func<T, long> number, int scrollback, int streamBacklog, int maxStreams, string instance = null, int perOwner = 0)
        {
            if (perOwner < 0)
                throw new ArgumentOutOfRangeException(nameof(perOwner));
            m_perOwner = perOwner;
            m_number = number ?? throw new ArgumentNullException(nameof(number));
            if (scrollback < 1 || streamBacklog < 1 || maxStreams < 1)
                throw new ArgumentOutOfRangeException(nameof(maxStreams), "A feed keeps, buffers and serves at least one.");
            m_scrollback = scrollback;
            m_streamBacklog = streamBacklog;
            m_maxStreams = maxStreams;
            m_kept = new Queue<T>(scrollback);

            // Random per feed (so per process start): an event id from an earlier run of the process is told apart from one of this run.
            Instance = instance ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
        }

        /// <summary>Tells this run of the process's event numbers apart from another's in an event id.</summary>
        public string Instance { get; }

        /// <summary>The number of the last event published; 0 before any.</summary>
        public long Last
        {
            get { lock (m_lock) return m_last; }
        }

        /// <summary>The streams open now.</summary>
        public int OpenStreams
        {
            get { lock (m_lock) return m_streams.Count; }
        }

        /// <summary>Numbers an event with <paramref name="make"/>, keeps it and hands it to every stream, in order. Null (nothing published) once the feed is disposed.</summary>
        public T Publish(Func<long, T> make)
        {
            lock (m_lock)
            {
                if (m_disposed)
                    return null;
                T item = make(++m_last);
                if (m_kept.Count == m_scrollback)
                    m_kept.Dequeue();
                m_kept.Enqueue(item);
                foreach (Channel<T> stream in m_streams)
                    stream.Writer.TryWrite(item);
                return item;
            }
        }

        /// <summary>The event id of an event: this run's <see cref="Instance"/> and its number, so <c>Last-Event-ID</c> can resume.</summary>
        public string EventId(T item)
        {
            return Instance + "-" + m_number(item).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Opens a stream: the events kept after the one a <c>Last-Event-ID</c> names (all of them for none, or for an id from another run of the
        /// process), then every new one. Null when <see cref="OpenStreams"/> is at its limit or the feed is disposed.
        /// </summary>
        public EventStream<T> Open(string lastEventId, string owner = null)
        {
            TryOpen(lastEventId, owner, out EventStream<T> stream);
            return stream;
        }

        /// <summary>
        /// <see cref="Open"/> that says why it did not: the owner holds the most streams one owner may (<c>perOwner</c>; an owner of null is not counted), or the feed is full.
        /// </summary>
        public OpenResult TryOpen(string lastEventId, string owner, out EventStream<T> opened)
        {
            opened = null;
            if (String.IsNullOrEmpty(lastEventId))
                lastEventId = null;
            long? after = After(lastEventId);
            lock (m_lock)
            {
                if (m_disposed || m_streams.Count >= m_maxStreams)
                    return OpenResult.TooManyInTotal;
                if (owner != null && m_perOwner > 0 && m_owners.Values.Count(o => String.Equals(o, owner, StringComparison.Ordinal)) >= m_perOwner)
                    return OpenResult.TooManyForOwner;

                Channel<T> channel = Channel.CreateBounded<T>(new BoundedChannelOptions(m_streamBacklog)
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                    SingleWriter = false,
                });
                m_streams.Add(channel);
                if (owner != null)
                    m_owners[channel] = owner;

                long from = after ?? 0;
                List<T> backlog = m_kept.Where(e => m_number(e) > from).ToList();

                // Missed: events after the one named that are no longer kept; unknown (null) when the id is of another run.
                long? missed;
                if (lastEventId == null)
                    missed = 0;
                else if (after == null)
                    missed = null;
                else
                    missed = Math.Max(0, (backlog.Count > 0 ? m_number(backlog[0]) : m_last + 1) - from - 1);

                // Where the stream counts gaps from: the event resumed after, so the first event sent shows what is gone; for a new
                // stream, or one resuming another run, just before the first event it gets.
                long start = after ?? (backlog.Count > 0 ? m_number(backlog[0]) - 1 : m_last);
                opened = new EventStream<T>(this, channel, backlog, missed, start);
                return OpenResult.Opened;
            }
        }

        internal void Close(Channel<T> channel)
        {
            lock (m_lock)
            {
                m_streams.Remove(channel);
                m_owners.Remove(channel);
            }
            channel.Writer.TryComplete();
        }

        internal long NumberOf(T item)
        {
            return m_number(item);
        }

        /// <summary>The number a <c>Last-Event-ID</c> of this run names, or null (none, malformed, or another run's).</summary>
        private long? After(string lastEventId)
        {
            if (String.IsNullOrEmpty(lastEventId) || lastEventId.Length > 64)
                return null;
            int dash = lastEventId.IndexOf('-');
            if (dash <= 0 || !String.Equals(lastEventId.Substring(0, dash), Instance, StringComparison.Ordinal))
                return null;
            if (!Int64.TryParse(lastEventId.Substring(dash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out long number))
                return null;
            return Math.Min(number, Last);
        }

        public void Dispose()
        {
            List<Channel<T>> streams;
            lock (m_lock)
            {
                if (m_disposed)
                    return;
                m_disposed = true;
                streams = m_streams.ToList();
                m_streams.Clear();
                m_owners.Clear();
            }

            foreach (Channel<T> stream in streams)
                stream.Writer.TryComplete();
        }
    }

    /// <summary>One open stream of an <see cref="EventFeed{T}"/>: the events it starts with, then the ones that follow.</summary>
    internal sealed class EventStream<T> : IDisposable where T : class
    {
        private readonly EventFeed<T> m_feed;
        private readonly Channel<T> m_channel;
        private long m_last;

        public EventStream(EventFeed<T> feed, Channel<T> channel, IReadOnlyList<T> backlog, long? missed, long start)
        {
            m_feed = feed;
            m_channel = channel;
            Backlog = backlog;
            MissedAtStart = missed;
            m_last = start;
        }

        /// <summary>The kept events to send first, each through <see cref="Gap"/> like the events that follow.</summary>
        public IReadOnlyList<T> Backlog { get; }

        /// <summary>Events after the resumed-from one that are no longer kept: 0 when none, null when unknown (an id of another run).</summary>
        public long? MissedAtStart { get; }

        public ChannelReader<T> Reader
        {
            get { return m_channel.Reader; }
        }

        public EventFeed<T> Feed
        {
            get { return m_feed; }
        }

        /// <summary>
        /// The events skipped before <paramref name="item"/> (dropped because this stream fell behind, or already in the backlog), and records it
        /// as the last seen. An event already sent (in the backlog and the channel both) is null: skip it.
        /// </summary>
        public long? Gap(T item)
        {
            long number = m_feed.NumberOf(item);
            if (number <= m_last)
                return null;
            long gap = number - m_last - 1;
            m_last = number;
            return gap;
        }

        public void Dispose()
        {
            m_feed.Close(m_channel);
        }
    }
}
