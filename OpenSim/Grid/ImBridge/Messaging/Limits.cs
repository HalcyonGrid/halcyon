using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ImBridge.Data;

namespace Halcyon.ImBridge.Messaging
{
    /// <summary>
    /// What the bridge counts per linked account (docs/in-world-messaging.md section 9, brief 41 decision 11): messages a minute and a day, and first contacts with a new
    /// recipient an hour. <b>In memory, per copy</b> (a grid with several copies and no shared store gets the limit times the number of copies; the shared-store counters are the
    /// next session's, and the docs state the bound). Fixed windows read from the injected clock, so a test moves time; a burst at the edge of a window can be twice the limit.
    /// Entries are dropped when their window has gone, so the table is bounded by the accounts that sent within the last day.
    /// </summary>
    internal sealed class RateLimits
    {
        private sealed class Window
        {
            public long Start;
            public int Count;
        }

        private readonly ConcurrentDictionary<string, Window> m_windows = new ConcurrentDictionary<string, Window>();
        private readonly ConcurrentDictionary<string, long> m_knownRecipients = new ConcurrentDictionary<string, long>();
        private readonly TimeProvider m_time;
        private readonly ImBridgeSettings m_settings;
        private long m_lastSweep;

        public RateLimits(ImBridgeSettings settings, TimeProvider time)
        {
            m_settings = settings;
            m_time = time;
        }

        private long Now { get { return m_time.GetUtcNow().ToUnixTimeSeconds(); } }

        /// <summary>Counts one message of an account against the minute and the day; false (and nothing counted) when either limit is reached.</summary>
        public bool TryMessage(string account)
        {
            Sweep();
            lock (m_windows)
            {
                if (!Peek("m:" + account, 60, m_settings.RatePerMinute) || !Peek("d:" + account, 86400, m_settings.RatePerDay))
                    return false;
                Take("m:" + account, 60);
                Take("d:" + account, 86400);
                return true;
            }
        }

        /// <summary>
        /// Whether the account may message this recipient: a recipient it has messaged before (since this copy started, within a day) always may; a new one counts against
        /// <c>new_recipients_per_hour</c>.
        /// </summary>
        public bool TryRecipient(string account, Guid recipient)
        {
            string key = account + ":" + recipient.ToString("N");
            long now = Now;
            lock (m_windows)
            {
                if (m_knownRecipients.TryGetValue(key, out long seen) && now - seen < 86400)
                    return true;

                if (!Peek("n:" + account, 3600, m_settings.NewRecipientsPerHour))
                    return false;
                Take("n:" + account, 3600);
                m_knownRecipients[key] = now;
                return true;
            }
        }

        private bool Peek(string key, int seconds, int limit)
        {
            long now = Now;
            if (m_windows.TryGetValue(key, out Window window) && now - window.Start < seconds)
                return window.Count < limit;
            return limit > 0;
        }

        private void Take(string key, int seconds)
        {
            long now = Now;
            Window window = m_windows.GetOrAdd(key, _ => new Window { Start = now });
            if (now - window.Start >= seconds)
            {
                window.Start = now;
                window.Count = 0;
            }
            window.Count++;
        }

        private void Sweep()
        {
            long now = Now;
            if (now - Interlocked.Read(ref m_lastSweep) < 300)
                return;
            Interlocked.Exchange(ref m_lastSweep, now);
            lock (m_windows)
            {
                foreach (var pair in m_windows)
                {
                    if (now - pair.Value.Start >= 86400)
                        m_windows.TryRemove(pair.Key, out _);
                }
                foreach (var pair in m_knownRecipients)
                {
                    if (now - pair.Value >= 86400)
                        m_knownRecipients.TryRemove(pair.Key, out _);
                }
            }
        }
    }

    /// <summary>
    /// An account's state held for at most <c>account_state_cache_seconds</c> (60): the bound on how long a blocked avatar keeps sending, which holds with any number of copies
    /// because it is a lifetime, not an invalidation (ADR messaging/0001 point 7). Never the database on every message.
    /// </summary>
    internal sealed class AccountStateCache
    {
        private readonly ConcurrentDictionary<Guid, (AccountInfo Info, long Expires)> m_entries = new ConcurrentDictionary<Guid, (AccountInfo, long)>();
        private readonly TimeProvider m_time;
        private readonly long m_lifetimeSeconds;

        public AccountStateCache(TimeSpan lifetime, TimeProvider time)
        {
            m_lifetimeSeconds = (long)lifetime.TotalSeconds;
            m_time = time;
        }

        /// <summary>The account, from the cache while it is fresh, otherwise from <paramref name="read"/>. Null when there is no such account (not cached: a new account must be seen).</summary>
        public async Task<AccountInfo> GetAsync(Guid id, Func<Guid, Task<AccountInfo>> read)
        {
            long now = m_time.GetUtcNow().ToUnixTimeSeconds();
            if (m_entries.TryGetValue(id, out var entry) && entry.Expires > now)
                return entry.Info;

            AccountInfo info = await read(id).ConfigureAwait(false);
            if (info != null && m_lifetimeSeconds > 0)
            {
                if (m_entries.Count > 10000)
                    m_entries.Clear();
                m_entries[id] = (info, now + m_lifetimeSeconds);
            }

            return info;
        }
    }
}
