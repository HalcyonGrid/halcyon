using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The coalescing and the per-viewer budget that animated mesh's <c>ObjectAnimation</c> messages and PBR's override messages share (handoff brief 17 stage e; the design is
    /// <c>docs/animated-mesh.md</c> "Telling the viewers"). Two users, one concrete class, no interface: each brings its own message as the <c>send</c> action of <see cref="Flush"/>.
    /// </summary>
    /// <remarks>
    /// A change marks its prim (<see cref="Mark"/>). At most once every interval (<see cref="OnFrame"/>, from the frame loop) the marked prims are put in the queue of each viewer that
    /// has been sent them, and each viewer is sent the prims at the head of its queue, no more than the budget in one interval: the <c>send</c> action is called for each, and builds its
    /// message from the prim as it is when its turn comes, so a change made while it waited is what is sent, and a prim that changes again while it is queued keeps its place and is sent
    /// once. The queue is first in, first out, so a prim that changes every interval cannot keep the others waiting; it holds each prim at most once, so it is never longer than the prims
    /// the viewer has been sent; it goes with the viewer, and a prim that is deleted or that the viewer no longer has is skipped and costs nothing. What is marked is kept in one set
    /// (a prim once) that is emptied every interval. A flush costs the marked prims times the viewers that are here, and nothing when nothing is marked and no queue is waiting.
    /// <b>Locks:</b> a caller may hold its own lock when it calls <see cref="Mark"/> (the set has a lock of its own and calls nothing); <see cref="Flush"/> calls <c>send</c> with none of
    /// this class's locks held.
    /// </remarks>
    internal sealed class PerViewerSendQueue
    {
        private sealed class ViewerQueue
        {
            public readonly Queue<SceneObjectPart> Order = new Queue<SceneObjectPart>();
            public readonly HashSet<SceneObjectPart> Members = new HashSet<SceneObjectPart>();
        }

        private readonly Scene m_scene;
        private readonly int m_intervalMs;
        private readonly int m_budget;
        private readonly object m_dirtyLock = new object();
        private readonly HashSet<SceneObjectPart> m_dirty = new HashSet<SceneObjectPart>();
        private readonly object m_queueLock = new object();
        private readonly Dictionary<UUID, ViewerQueue> m_queues = new Dictionary<UUID, ViewerQueue>();
        private long m_lastFlush;
        private long m_messagesSent;

        public PerViewerSendQueue(Scene scene, int updateIntervalMs, int maxMessagesPerViewerPerInterval)
        {
            m_scene = scene;
            m_intervalMs = updateIntervalMs;
            m_budget = maxMessagesPerViewerPerInterval;
        }

        /// <summary>How many messages have been sent, to all viewers.</summary>
        public long MessagesSent
        {
            get { return Interlocked.Read(ref m_messagesSent); }
        }

        /// <summary>How many prims are waiting to be told to a viewer, over all viewers (what the budget has not yet sent).</summary>
        public int Queued
        {
            get
            {
                lock (m_queueLock)
                    return m_queues.Values.Sum(q => q.Order.Count);
            }
        }

        /// <summary>The prim changed: it is told to the viewers that have it at the next flush.</summary>
        public void Mark(SceneObjectPart part)
        {
            lock (m_dirtyLock)
                m_dirty.Add(part);
        }

        /// <summary>
        /// Called every frame by the region: true (once) when the interval since the last time it was true has passed, and the caller then flushes. The first frame is an interval after the
        /// start of time, so it is true.
        /// </summary>
        public bool IntervalHasPassed()
        {
            long now = Environment.TickCount64;
            if (now - m_lastFlush < m_intervalMs)
                return false;

            m_lastFlush = now;
            return true;
        }

        /// <summary>
        /// One interval's send, now whatever the interval: the prims that were marked since the last one are queued for each viewer that has been sent them, and each viewer is sent the prims
        /// at the head of its queue, no more than the budget of them, by calling <paramref name="send"/> for each.
        /// </summary>
        public void Flush(Action<ScenePresence, SceneObjectPart> send)
        {
            SceneObjectPart[] dirty;
            lock (m_dirtyLock)
            {
                dirty = m_dirty.Where(p => p.ParentGroup != null && !p.ParentGroup.IsDeleted).ToArray();
                m_dirty.Clear();
            }

            lock (m_queueLock)
            {
                if (dirty.Length == 0 && m_queues.Count == 0)
                    return;
            }

            List<ScenePresence> presences = m_scene.GetScenePresences();
            List<KeyValuePair<ScenePresence, List<SceneObjectPart>>> toSend = new List<KeyValuePair<ScenePresence, List<SceneObjectPart>>>();
            lock (m_queueLock)
            {
                // A viewer that is gone (or on its way out) takes its queue with it.
                HashSet<UUID> present = new HashSet<UUID>();
                foreach (ScenePresence presence in presences)
                {
                    if (!presence.IsDeleted && !presence.IsInTransit && presence.SceneView != null)
                        present.Add(presence.UUID);
                }
                foreach (UUID gone in m_queues.Keys.Where(id => !present.Contains(id)).ToList())
                    m_queues.Remove(gone);

                foreach (ScenePresence presence in presences)
                {
                    if (!present.Contains(presence.UUID))
                        continue;

                    m_queues.TryGetValue(presence.UUID, out ViewerQueue queue);
                    foreach (SceneObjectPart part in dirty)
                    {
                        if (!presence.SceneView.HasSentPart(part.LocalId))
                            continue;
                        if (queue == null)
                            m_queues[presence.UUID] = queue = new ViewerQueue();
                        if (queue.Members.Add(part))
                            queue.Order.Enqueue(part);
                    }

                    if (queue == null)
                        continue;

                    List<SceneObjectPart> batch = new List<SceneObjectPart>();
                    while (batch.Count < m_budget && queue.Order.Count > 0)
                    {
                        SceneObjectPart part = queue.Order.Dequeue();
                        queue.Members.Remove(part);
                        // The prim may have gone, or the viewer lost it, while it waited; neither costs a message.
                        if (part.ParentGroup == null || part.ParentGroup.IsDeleted || !presence.SceneView.HasSentPart(part.LocalId))
                            continue;
                        batch.Add(part);
                    }

                    if (queue.Order.Count == 0)
                        m_queues.Remove(presence.UUID);
                    if (batch.Count > 0)
                        toSend.Add(new KeyValuePair<ScenePresence, List<SceneObjectPart>>(presence, batch));
                }
            }

            foreach (KeyValuePair<ScenePresence, List<SceneObjectPart>> viewer in toSend)
            {
                foreach (SceneObjectPart part in viewer.Value)
                {
                    send(viewer.Key, part);
                    Interlocked.Increment(ref m_messagesSent);
                }
            }
        }
    }
}
