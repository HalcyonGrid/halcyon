using System;
using System.Collections.Generic;
using LibreMetaverse.StructuredData;

namespace Halcyon.Region.CoreModules.Capabilities
{
    /// <summary>
    /// One agent's event queue as a state machine with no HTTP in it (ADR 0030 decision 10): events wait in two queues, a poll takes them as a batch under an id, and the
    /// batch is <b>kept until a later poll's <c>ack</c> names that id</b>. A poll whose ack is older (the connection that carried the batch was cut, by a proxy that died or by
    /// anything else) is answered with the same batch under the same id, so what was in flight is not lost. The class is not thread-safe: <c>EventQueueGetModule</c> holds
    /// its lock around every call.
    /// </summary>
    /// <remarks>
    /// <para>Bounds, so that a viewer that never acks cannot make a region grow:</para>
    /// <list type="bullet">
    /// <item>one batch is kept, never a history;</item>
    /// <item>at most <see cref="MaxPending"/> events wait (normal-priority events are dropped oldest first, then high-priority ones; <see cref="DroppedPending"/> counts them);</item>
    /// <item>one batch is sent at most 1 + <see cref="MaxResends"/> times; a batch that is still not acked after that is given up (<see cref="AbandonedEvents"/> counts its
    /// events), which is what happened to every unacknowledged batch before this record;</item>
    /// <item>a viewer that has never once acked a batch, and polls again with the first one still unacked after it was sent twice, does not ack at all: it is a client from before
    /// acks, and keeping batches for it would only repeat them, so it is not kept any more (<see cref="Legacy"/>).</item>
    /// </list>
    /// <para>Ids are compared for equality only, never for order, so they may wrap. A batch's id is the running count of events sent plus a random start, as it was before.</para>
    /// </remarks>
    internal sealed class EventQueueBatches
    {
        public const int DefaultMaxPending = 4096;
        public const int DefaultMaxResends = 3;

        private readonly Queue<OSD> m_high = new Queue<OSD>();
        private readonly Queue<OSD> m_normal = new Queue<OSD>();
        private readonly int m_maxPending;
        private readonly int m_maxResends;

        private OSDArray m_retained;
        private int m_retainedId;
        private int m_retainedSends;
        private int m_sequence;
        private bool m_everAcked;

        public EventQueueBatches(int firstId, int maxPending = DefaultMaxPending, int maxResends = DefaultMaxResends)
        {
            m_sequence = firstId;
            m_maxPending = Math.Max(1, maxPending);
            m_maxResends = Math.Max(0, maxResends);
        }

        public int MaxPending { get { return m_maxPending; } }
        public int MaxResends { get { return m_maxResends; } }

        /// <summary>Events waiting to be sent (not the batch in flight).</summary>
        public int Pending { get { return m_high.Count + m_normal.Count; } }

        /// <summary>A batch has been sent and not yet acknowledged.</summary>
        public bool InFlight { get { return m_retained != null; } }

        public int InFlightId { get { return m_retainedId; } }

        /// <summary>The client does not acknowledge, so batches are no longer kept for it.</summary>
        public bool Legacy { get; private set; }

        public long DroppedPending { get; private set; }
        public long AbandonedEvents { get; private set; }

        /// <summary>A poll arriving now has something to send: a batch to send again, or events.</summary>
        public bool HasWork { get { return m_retained != null || Pending > 0; } }

        /// <summary>Queues an event. Returns true when the queue was full and the oldest event was dropped to make room.</summary>
        public bool Enqueue(OSD ev, bool highPriority)
        {
            bool dropped = false;
            if (Pending >= m_maxPending)
            {
                if (m_normal.Count > 0)
                    m_normal.Dequeue();
                else
                    m_high.Dequeue();
                DroppedPending++;
                dropped = true;
            }

            if (highPriority)
                m_high.Enqueue(ev);
            else
                m_normal.Enqueue(ev);
            return dropped;
        }

        /// <summary>
        /// Applies the <c>ack</c> of a poll that has just arrived (null when it carried none). An ack that names the batch in flight acknowledges it; any other ack leaves it to be sent
        /// again, unless it has been sent as often as the bounds allow.
        /// </summary>
        public void Acknowledge(int? ack)
        {
            if (m_retained == null)
                return;

            if (ack.HasValue && ack.Value == m_retainedId)
            {
                m_retained = null;
                m_everAcked = true;
                return;
            }

            if (!m_everAcked && m_retainedSends >= 2)
            {
                // Twice sent, never once acknowledged by this viewer: it does not ack.
                Legacy = true;
                Abandon();
            }
            else if (m_retainedSends > m_maxResends)
            {
                Abandon();
            }
        }

        /// <summary>
        /// The answer to a poll: the batch in flight again (<paramref name="resent"/>), or a new batch of everything in the first queue that has anything (high priority first), or
        /// false when there is nothing to send.
        /// </summary>
        public bool TryTake(out int id, out OSDArray events, out bool resent)
        {
            if (m_retained != null)
            {
                m_retainedSends++;
                id = m_retainedId;
                events = m_retained;
                resent = true;
                return true;
            }

            resent = false;
            id = 0;
            events = null;
            if (Pending == 0)
                return false;

            OSDArray batch = new OSDArray();
            Queue<OSD> source = m_high.Count > 0 ? m_high : m_normal;
            while (source.Count > 0)
            {
                batch.Add(source.Dequeue());
                m_sequence = unchecked(m_sequence + 1);
            }

            id = m_sequence;
            events = batch;
            if (!Legacy)
            {
                m_retained = batch;
                m_retainedId = id;
                m_retainedSends = 1;
            }
            return true;
        }

        /// <summary>The agent is gone (its capabilities are deregistered, or the region is): nothing is kept.</summary>
        public void Clear()
        {
            m_high.Clear();
            m_normal.Clear();
            m_retained = null;
        }

        private void Abandon()
        {
            AbandonedEvents += m_retained.Count;
            m_retained = null;
        }
    }
}
