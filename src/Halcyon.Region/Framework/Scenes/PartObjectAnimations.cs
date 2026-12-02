using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The animations running on one prim of an animated object (handoff brief 15 session 2). Each prim keeps its own list, as Second Life does (the LSL wiki: "started, stopped and tracked
    /// independently in each prim") and as the viewer reads it: an <c>ObjectAnimation</c> message names one prim and carries that prim's whole list, and the viewer joins the lists of
    /// the linkset. Not stored: a region restart or a copy starts a prim with none.
    /// </summary>
    public sealed class PartObjectAnimations
    {
        /// <summary>One running animation and the sequence number the viewer restarts it by.</summary>
        public readonly struct Running
        {
            public readonly UUID AnimationId;
            public readonly int Sequence;

            public Running(UUID animationId, int sequence)
            {
                AnimationId = animationId;
                Sequence = sequence;
            }
        }

        private readonly object m_lock = new object();
        private readonly List<Running> m_running = new List<Running>();
        private int m_nextSequence = 1;

        public int Count
        {
            get { lock (m_lock) return m_running.Count; }
        }

        public bool Contains(UUID animationId)
        {
            lock (m_lock)
                return m_running.FindIndex(r => r.AnimationId == animationId) >= 0;
        }

        /// <summary>
        /// Adds an animation. False when it is already running (nothing changes: starting one again is not a restart, as the wiki says of animated objects) or when the prim already
        /// runs <paramref name="max"/> of them.
        /// </summary>
        public bool TryStart(UUID animationId, int max, out bool full)
        {
            lock (m_lock)
            {
                full = false;
                if (m_running.FindIndex(r => r.AnimationId == animationId) >= 0)
                    return false;
                if (m_running.Count >= max)
                {
                    full = true;
                    return false;
                }
                m_running.Add(new Running(animationId, m_nextSequence++));
                return true;
            }
        }

        public bool Stop(UUID animationId)
        {
            lock (m_lock)
            {
                int index = m_running.FindIndex(r => r.AnimationId == animationId);
                if (index < 0)
                    return false;
                m_running.RemoveAt(index);
                return true;
            }
        }

        /// <summary>Stops them all; true when there was any.</summary>
        public bool Clear()
        {
            lock (m_lock)
            {
                if (m_running.Count == 0)
                    return false;
                m_running.Clear();
                return true;
            }
        }

        public Running[] Snapshot()
        {
            lock (m_lock)
                return m_running.ToArray();
        }
    }
}
