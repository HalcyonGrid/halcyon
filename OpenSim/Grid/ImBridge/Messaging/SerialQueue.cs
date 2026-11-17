using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using log4net;

namespace Halcyon.ImBridge.Messaging
{
    /// <summary>
    /// Work handled one after another per key (a phone account, an avatar), so a resident's messages and commands arrive and act in the order sent, and nothing else waits: the queue
    /// holds a task per key that has work and forgets the key when it is done. A failure is logged by type and never reaches the caller (the XMPP stream or the HTTP request that
    /// handed the work over must not end because one message could not be handled).
    /// </summary>
    internal sealed class SerialQueue
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(SerialQueue));

        private readonly object m_lock = new object();
        private readonly Dictionary<string, Task> m_chains = new Dictionary<string, Task>();
        private readonly string m_failure;

        public SerialQueue(string failureLine, int maxPending = int.MaxValue)
        {
            m_failure = failureLine;
        }

        public void Enqueue(string key, Func<Task> work, string label = null)
        {
            lock (m_lock)
            {
                Task previous = m_chains.TryGetValue(key, out Task last) ? last : Task.CompletedTask;
                Task chained = previous.ContinueWith(_ => RunSafely(work), TaskScheduler.Default).Unwrap();
                m_chains[key] = chained;
                chained.ContinueWith(done =>
                {
                    lock (m_lock)
                    {
                        if (m_chains.TryGetValue(key, out Task current) && ReferenceEquals(current, done))
                            m_chains.Remove(key);
                    }
                }, TaskScheduler.Default);
            }
        }

        private async Task RunSafely(Func<Task> work)
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                Log.Warn(m_failure + " (" + e.GetType().Name + ").");
            }
        }

        /// <summary>Completes when every piece of work accepted so far has been handled (a clean stop waits on it; so do the tests).</summary>
        public async Task WhenIdleAsync()
        {
            while (true)
            {
                Task[] pending;
                lock (m_lock)
                    pending = m_chains.Values.ToArray();
                if (pending.Length == 0)
                    return;
                await Task.WhenAll(pending).ConfigureAwait(false);
            }
        }
    }
}
