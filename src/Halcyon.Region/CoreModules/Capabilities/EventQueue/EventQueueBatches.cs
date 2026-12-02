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
    /// <item>a viewer that has never once acked a batch, and polls again with the first one still unacked after it was sent twice, is taken for a client from before acks
    /// (<see cref="Legacy"/>): the batch is sent a third and last time and released with it, and no batch is kept for it any more, so it is not repeated at forever. <b>Legacy is a
    /// provisional state, not a verdict</b>: the wire cannot tell a client that does not ack from a viewer whose first responses were lost (a proxy that reset the connection), so
    /// the first poll whose <c>ack</c> names the id of the last batch sent clears it and batches are kept again. The batch is therefore never dropped on the way to Legacy; the cost
    /// is a client from before acks being sent its first batch three times, and a viewer whose first three responses are all lost losing that one batch.</item>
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
        private bool m_hasSent;
        private int m_lastSentId;
        private bool m_lastSend;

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

        /// <summary>The client has not acknowledged its first batch after two sends, so batches are no longer kept for it until it acknowledges one.</summary>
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

        /// <summary>What an <c>ack</c> changed, for the caller to log: counts only.</summary>
        public readonly struct AckOutcome
        {
            public AckOutcome(bool becameLegacy, bool legacyCleared, int abandonedEvents, int sends)
            {
                BecameLegacy = becameLegacy;
                LegacyCleared = legacyCleared;
                AbandonedEvents = abandonedEvents;
                Sends = sends;
            }

            /// <summary>The viewer was just taken for a client from before acks.</summary>
            public bool BecameLegacy { get; }

            /// <summary>The viewer acked, and had been taken for one that does not.</summary>
            public bool LegacyCleared { get; }

            /// <summary>Events of a batch given up on because it was sent as often as the bounds allow.</summary>
            public int AbandonedEvents { get; }

            /// <summary>How many times that batch had been sent.</summary>
            public int Sends { get; }
        }

        /// <summary>
        /// Applies the <c>ack</c> of a poll that has just arrived (null when it carried none). An ack that names the last batch sent acknowledges it (and proves the viewer acks); any
        /// other ack leaves the batch in flight to be sent again, unless it has been sent as often as the bounds allow.
        /// </summary>
        public AckOutcome Acknowledge(int? ack)
        {
            if (ack.HasValue && m_hasSent && ack.Value == m_lastSentId)
            {
                bool cleared = Legacy;
                m_everAcked = true;
                Legacy = false;
                m_lastSend = false;
                m_retained = null;
                return new AckOutcome(false, cleared, 0, 0);
            }

            if (m_retained == null || m_lastSend)
                return default(AckOutcome);

            if (!m_everAcked && m_retainedSends >= 2)
            {
                // Twice sent, never once acknowledged by this viewer: from before acks, or its responses were cut. The batch goes out once more and is not kept after that.
                Legacy = true;
                m_lastSend = true;
                return new AckOutcome(true, false, 0, m_retainedSends);
            }

            if (m_retainedSends > m_maxResends)
            {
                int sends = m_retainedSends;
                int events = Abandon();
                return new AckOutcome(false, false, events, sends);
            }

            return default(AckOutcome);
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
                if (m_lastSend)
                {
                    m_lastSend = false;
                    m_retained = null;
                }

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
            m_hasSent = true;
            m_lastSentId = id;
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
            m_lastSend = false;
        }

        private int Abandon()
        {
            int events = m_retained.Count;
            AbandonedEvents += events;
            m_retained = null;
            return events;
        }
    }
}
