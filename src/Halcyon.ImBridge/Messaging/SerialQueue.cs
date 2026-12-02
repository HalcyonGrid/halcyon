using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using log4net;

namespace Halcyon.ImBridge.Messaging
{
    /// <summary>
    /// Work handled one after another per key (a phone account, an avatar), so a resident's messages and commands arrive and act in the order sent, and nothing else waits: a key that has work
    /// has one pump running its items in order, and is forgotten when it is empty. A failure is logged by type and never reaches the caller (the XMPP stream or the HTTP request that handed
    /// the work over must not end because one message could not be handled). <b>A key holds at most <c>maxPending</c> items that have not started</b>: one more drops the oldest of them, so one
    /// avatar or one phone that sends faster than its work can be done cannot grow the process without bound; the drops of a burst are one log line, with the label the caller gave
    /// (an avatar's id: never a handle, a name or a text).
    /// </summary>
    internal sealed class SerialQueue
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(SerialQueue));

        private sealed class Lane
        {
            public readonly Queue<Func<Task>> Waiting = new Queue<Func<Task>>();
            public Task Pump;
            public int Dropped;
            public string Label;
        }

        private readonly object m_lock = new object();
        private readonly Dictionary<string, Lane> m_lanes = new Dictionary<string, Lane>();
        private readonly string m_failure;
        private readonly int m_maxPending;

        public SerialQueue(string failureLine, int maxPending = int.MaxValue)
        {
            m_failure = failureLine;
            m_maxPending = maxPending;
        }

        /// <param name="label">What the log may say about this key when work is dropped: an id, never a handle or a name; null says "a queue".</param>
        public void Enqueue(string key, Func<Task> work, string label = null)
        {
            lock (m_lock)
            {
                if (!m_lanes.TryGetValue(key, out Lane lane))
                {
                    lane = new Lane { Label = label };
                    m_lanes[key] = lane;
                    lane.Waiting.Enqueue(work);
                    lane.Pump = Task.Run(() => PumpAsync(key, lane));
                    return;
                }

                lane.Waiting.Enqueue(work);
                while (lane.Waiting.Count > m_maxPending)
                {
                    lane.Waiting.Dequeue();
                    lane.Dropped++;
                }
            }
        }

        private async Task PumpAsync(string key, Lane lane)
        {
            while (true)
            {
                Func<Task> work;
                lock (m_lock)
                {
                    if (lane.Waiting.Count == 0)
                    {
                        m_lanes.Remove(key);
                        if (lane.Dropped > 0)
                            Log.Warn("[IM BRIDGE] " + (lane.Label ?? "A queue") + ": " + lane.Dropped + " queued item(s) were dropped because more than " + m_maxPending + " were waiting.");
                        return;
                    }

                    work = lane.Waiting.Dequeue();
                }

                try
                {
                    await work().ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    Log.Warn(m_failure + " (" + e.GetType().Name + ").");
                }
            }
        }

        /// <summary>Completes when every piece of work accepted so far has been handled (a clean stop waits on it; so do the tests).</summary>
        public async Task WhenIdleAsync()
        {
            while (true)
            {
                Task[] pending;
                lock (m_lock)
                    pending = m_lanes.Values.Select(l => l.Pump).Where(p => p != null).ToArray();
                if (pending.Length == 0)
                    return;
                await Task.WhenAll(pending).ConfigureAwait(false);
            }
        }
    }
}
