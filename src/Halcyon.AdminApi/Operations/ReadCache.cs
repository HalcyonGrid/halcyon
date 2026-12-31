using System;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.AdminApi.Operations
{
    /// <summary>
    /// The answer of an expensive read, kept for <see cref="Window"/> by this process, with one caller at a time computing it (the rest wait for that answer instead of each running their own). A read that fails
    /// (an exception) or comes back empty (null) is not kept, so the next caller tries again. The bound on how stale an answer may be is the window, <b>per process</b>, so it holds across copies of a service
    /// (AGENTS.md rule 13). Used by the reads that are scans of whole tables and are asked often: the password statistics and the grid's counts.
    /// </summary>
    internal sealed class ReadCache<T> where T : class
    {
        private readonly Func<T> m_read;
        private readonly TimeProvider m_clock;
        private readonly SemaphoreSlim m_gate = new SemaphoreSlim(1, 1);
        private readonly object m_lock = new object();
        private T m_value;
        private DateTimeOffset m_at;

        public ReadCache(Func<T> read, TimeProvider clock, TimeSpan window)
        {
            m_read = read ?? throw new ArgumentNullException(nameof(read));
            m_clock = clock ?? throw new ArgumentNullException(nameof(clock));
            Window = window;
        }

        public TimeSpan Window { get; }

        private T Fresh()
        {
            lock (m_lock)
                return m_value != null && m_clock.GetUtcNow() - m_at < Window ? m_value : null;
        }

        public async Task<T> GetAsync()
        {
            T value = Fresh();
            if (value != null)
                return value;

            await m_gate.WaitAsync();
            try
            {
                value = Fresh();
                if (value != null)
                    return value;

                value = await Task.Run(m_read);
                if (value != null)
                {
                    lock (m_lock)
                    {
                        m_value = value;
                        m_at = m_clock.GetUtcNow();
                    }
                }

                return value;
            }
            finally
            {
                m_gate.Release();
            }
        }
    }
}
