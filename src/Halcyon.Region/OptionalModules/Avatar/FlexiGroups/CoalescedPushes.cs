using System;
using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.Region.OptionalModules.Avatar.FlexiGroups
{
    /// <summary>
    /// Pushes of one group's data to its online members, at most one a second for each group, with the last request always honoured
    /// (brief 38 review, item 1). The first request after a quiet second runs at once, on the caller's thread; requests that follow
    /// inside the second are folded into one that runs when the second is over (the trailing edge), so the state the members are sent
    /// is always the final one and a client that sends role packets in a loop costs one push a second, not one a packet.
    /// </summary>
    internal sealed class CoalescedPushes
    {
        private readonly Action<UUID> m_push;
        private readonly TimeSpan m_interval;
        private readonly Func<DateTime> m_clock;
        private readonly Func<Action, TimeSpan, IDisposable> m_schedule;

        private sealed class State
        {
            public DateTime LastPush = DateTime.MinValue;
            public bool Pending;
            public IDisposable Timer;
        }

        private readonly Dictionary<UUID, State> m_groups = new Dictionary<UUID, State>();

        public CoalescedPushes(Action<UUID> push, TimeSpan interval, Func<DateTime> clock, Func<Action, TimeSpan, IDisposable> schedule)
        {
            m_push = push;
            m_interval = interval;
            m_clock = clock;
            m_schedule = schedule;
        }

        public CoalescedPushes(Action<UUID> push) : this(push, TimeSpan.FromSeconds(1), () => DateTime.UtcNow, StartTimer)
        {
        }

        private static IDisposable StartTimer(Action callback, TimeSpan due)
        {
            return new System.Threading.Timer(_ => callback(), null, due, System.Threading.Timeout.InfiniteTimeSpan);
        }

        public void Request(UUID group)
        {
            bool runNow = false;
            if (Tracked > 256)
                Trim();

            lock (m_groups)
            {
                State state;
                if (!m_groups.TryGetValue(group, out state))
                    m_groups[group] = state = new State();

                DateTime now = m_clock();
                TimeSpan since = now - state.LastPush;
                if (state.Timer == null && since >= m_interval)
                {
                    state.LastPush = now;
                    runNow = true;
                }
                else
                {
                    state.Pending = true;
                    if (state.Timer == null)
                    {
                        TimeSpan due = m_interval - since;
                        state.Timer = m_schedule(() => Trailing(group), due < TimeSpan.Zero ? TimeSpan.Zero : due);
                    }
                }
            }

            if (runNow)
                m_push(group);
        }

        private void Trailing(UUID group)
        {
            lock (m_groups)
            {
                State state;
                if (!m_groups.TryGetValue(group, out state))
                    return;
                IDisposable timer = state.Timer;
                state.Timer = null;
                if (timer != null)
                    timer.Dispose();
                if (!state.Pending)
                    return;
                state.Pending = false;
                state.LastPush = m_clock();
            }

            m_push(group);
        }

        /// <summary>How many groups are remembered, for a test; idle groups are dropped once their second is over.</summary>
        public int Tracked
        {
            get { lock (m_groups) { return m_groups.Count; } }
        }

        /// <summary>Forgets groups that have been quiet for longer than the interval; called now and then so the map does not grow with every group ever edited.</summary>
        public void Trim()
        {
            lock (m_groups)
            {
                DateTime cutoff = m_clock() - m_interval;
                List<UUID> idle = new List<UUID>();
                foreach (KeyValuePair<UUID, State> entry in m_groups)
                    if (entry.Value.Timer == null && !entry.Value.Pending && entry.Value.LastPush < cutoff)
                        idle.Add(entry.Key);
                foreach (UUID group in idle)
                    m_groups.Remove(group);
            }
        }
    }
}
