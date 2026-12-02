using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ImBridge.Data;
using Halcyon.SharedStore;
using log4net;

namespace Halcyon.ImBridge.Messaging
{
    /// <summary>
    /// What the bridge counts (docs/in-world-messaging.md section 9, brief 41 decision 11), over <see cref="IRateCounters"/>: per linked account IMs a minute and a day and first contacts
    /// with a new recipient an hour, per avatar <c>phone</c> commands an hour, and per source address a pairing flood limit. A counter that cannot be read (the shared store is down)
    /// <b>refuses</b>: the bound is a limit on abuse, and a bound that opens in an outage is none. Windows are fixed windows that start at their first count, so a burst across the end
    /// of one window and the start of the next can be up to twice the limit; a refusal in the minute is not counted against the day.
    /// </summary>
    internal sealed class RateLimits
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(RateLimits));
        private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1), Hour = TimeSpan.FromHours(1), Day = TimeSpan.FromDays(1);

        // The outage line is logged at most this often, so a store that is down does not turn every message into a log line.
        private static long s_lastOutageLog = long.MinValue;

        private readonly ImBridgeSettings m_settings;
        private readonly IRateCounters m_counters;

        public RateLimits(ImBridgeSettings settings, IRateCounters counters)
        {
            m_settings = settings;
            m_counters = counters;
        }

        /// <summary>Counts one message of an account against the minute and then the day; false when either limit is reached.</summary>
        public Task<bool> TryMessageAsync(string account, CancellationToken cancellationToken)
        {
            string id = Part(account);
            return Safe(async () => await m_counters.TryCountAsync("m-" + id, Minute, m_settings.RatePerMinute, cancellationToken).ConfigureAwait(false)
                && await m_counters.TryCountAsync("d-" + id, Day, m_settings.RatePerDay, cancellationToken).ConfigureAwait(false));
        }

        /// <summary>Whether the account may message this recipient: one it has messaged within a day always may; a new one counts against <c>new_recipients_per_hour</c>.</summary>
        public Task<bool> TryRecipientAsync(string account, Guid recipient, CancellationToken cancellationToken)
        {
            string id = Part(account);
            string known = "k-" + id + "-" + recipient.ToString("N");
            return Safe(async () =>
            {
                if (await m_counters.IsMarkedAsync(known, cancellationToken).ConfigureAwait(false))
                    return true;

                // Count first and remember the recipient only after a count that was within the limit. Two copies that both find the recipient new both count, so a race can count one
                // too many and refuse the second; it can never let one through. A refused recipient is never remembered, so a retry counts again, and nothing is ever rolled back.
                if (!await m_counters.TryCountAsync("n-" + id, Hour, m_settings.NewRecipientsPerHour, cancellationToken).ConfigureAwait(false))
                    return false;
                await m_counters.MarkAsync(known, Day, cancellationToken).ConfigureAwait(false);
                return true;
            });
        }

        /// <summary>Counts one <c>phone</c> command of an avatar against <c>phone_commands_per_hour</c>.</summary>
        public Task<bool> TryPhoneCommandAsync(Guid avatar, CancellationToken cancellationToken)
        {
            return Safe(() => m_counters.TryCountAsync("p-" + avatar.ToString("D"), Hour, m_settings.PhoneCommandsPerHour, cancellationToken));
        }

        /// <summary>Counts one <c>phone</c> command that would make an invite, from a source address, against <c>pairing_flood_per_hour</c>. The address is hashed into the key, never written.</summary>
        public Task<bool> TryPairingFloodAsync(string source, CancellationToken cancellationToken)
        {
            return Safe(() => m_counters.TryCountAsync("f-" + Hash(source ?? String.Empty), Hour, m_settings.PairingFloodPerHour, cancellationToken));
        }

        /// <summary>Counts one presence request (a <c>subscribe</c> or a <c>probe</c>) of an account against <c>presence_requests_per_minute</c>.</summary>
        public Task<bool> TryPresenceAsync(string account, CancellationToken cancellationToken)
        {
            return Safe(() => m_counters.TryCountAsync("pr-" + Part(account), Minute, m_settings.PresenceRequestsPerMinute, cancellationToken));
        }

        /// <summary>Counts one <c>status</c>, <c>unlink</c>, <c>help</c> (or any other word) to the service avatar against <c>command_rate_per_minute</c>.</summary>
        public Task<bool> TryCommandAsync(Guid avatar, CancellationToken cancellationToken)
        {
            return Safe(() => m_counters.TryCountAsync("c-" + avatar.ToString("D"), Minute, m_settings.CommandRatePerMinute, cancellationToken));
        }

        /// <summary>
        /// Counts one IM for a linked phone against the sender and recipient together (<c>inbound_rate_per_pair_per_minute</c>) and then against the recipient from every sender
        /// (<c>inbound_rate_per_recipient_per_minute</c>); a message refused for the pair does not spend the recipient's. The keys hold hashes and ids, never a name.
        /// </summary>
        public Task<bool> TryInboundAsync(Guid sender, Guid recipient, CancellationToken cancellationToken)
        {
            return Safe(async () => await m_counters.TryCountAsync("ip-" + Hash(sender.ToString("N") + recipient.ToString("N")), Minute, m_settings.InboundRatePerPairPerMinute, cancellationToken).ConfigureAwait(false)
                && await m_counters.TryCountAsync("ir-" + recipient.ToString("N"), Minute, m_settings.InboundRatePerRecipientPerMinute, cancellationToken).ConfigureAwait(false));
        }

        private static async Task<bool> Safe(Func<Task<bool>> count)
        {
            try
            {
                return await count().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                long now = Environment.TickCount64;
                long last = Interlocked.Read(ref s_lastOutageLog);
                if ((last == long.MinValue || now - last >= 30000) && Interlocked.CompareExchange(ref s_lastOutageLog, now, last) == last)
                    Log.Warn("[IM BRIDGE] A rate counter could not be read (" + e.GetType().Name + "): requests that need it are refused until it can.");
                return false;
            }
        }

        /// <summary>An id as a key part: itself when it is word-like and short, otherwise a hash of it, so no key ever holds a character the store's rule refuses.</summary>
        private static string Part(string id)
        {
            if (!String.IsNullOrEmpty(id) && id.Length <= 64 && id.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_' || c == '-'))
                return id;
            return "h" + Hash(id ?? String.Empty);
        }

        private static string Hash(string text)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).Substring(0, 32).ToLowerInvariant();
        }
    }

    /// <summary>
    /// The counters under <see cref="RateLimits"/>, with two implementations (AGENTS.md rule 2): <see cref="MemoryRateCounters"/> (one copy of the bridge, or the bound is the limit times the copies)
    /// and <see cref="SharedRateCounters"/> (the grid's shared store, one bound for every copy). A key is a short word-like id (the store's <c>imrate</c> namespace takes letters, digits,
    /// underscore and hyphen, 128 at most).
    /// </summary>
    internal interface IRateCounters
    {
        /// <summary>Counts one on <paramref name="key"/>, a fixed window that starts at its first count and lasts <paramref name="window"/>; true when the count is within <paramref name="limit"/>.</summary>
        Task<bool> TryCountAsync(string key, TimeSpan window, int limit, CancellationToken cancellationToken);

        /// <summary>Whether <paramref name="key"/> is remembered (read only).</summary>
        Task<bool> IsMarkedAsync(string key, CancellationToken cancellationToken);

        /// <summary>Remembers <paramref name="key"/> for <paramref name="lifetime"/>, whether or not it was.</summary>
        Task MarkAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken);
    }

    /// <summary>Counters in this copy's memory, on the injected clock. Expired entries are dropped (at most once a minute), so the table is bounded by what was counted within the longest window.</summary>
    internal sealed class MemoryRateCounters : IRateCounters
    {
        private readonly object m_lock = new object();
        private readonly Dictionary<string, (long Expires, int Count)> m_entries = new Dictionary<string, (long, int)>();
        private readonly TimeProvider m_time;
        private long m_lastPrune;

        public MemoryRateCounters(TimeProvider time)
        {
            m_time = time;
            m_lastPrune = Now;
        }

        private long Now { get { return m_time.GetUtcNow().ToUnixTimeSeconds(); } }

        /// <summary>How many keys are held (windows and remembered keys), for the test that shows the table is bounded.</summary>
        public int EntryCount
        {
            get
            {
                lock (m_lock)
                    return m_entries.Count;
            }
        }

        public Task<bool> TryCountAsync(string key, TimeSpan window, int limit, CancellationToken cancellationToken)
        {
            lock (m_lock)
            {
                long now = Now;
                Prune(now);
                (long expires, int count) = m_entries.TryGetValue(key, out var entry) && entry.Expires > now ? entry : (now + (long)window.TotalSeconds, 0);
                count++;
                m_entries[key] = (expires, count);
                return Task.FromResult(count <= limit);
            }
        }

        public Task<bool> IsMarkedAsync(string key, CancellationToken cancellationToken)
        {
            lock (m_lock)
                return Task.FromResult(m_entries.TryGetValue(key, out var entry) && entry.Expires > Now);
        }

        public Task MarkAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken)
        {
            lock (m_lock)
                m_entries[key] = (Now + (long)lifetime.TotalSeconds, 1);
            return Task.CompletedTask;
        }

        private void Prune(long now)
        {
            if (now - m_lastPrune < 60)
                return;
            m_lastPrune = now;
            foreach (string key in m_entries.Where(e => e.Value.Expires <= now).Select(e => e.Key).ToList())
                m_entries.Remove(key);
        }
    }

    /// <summary>
    /// Counters in the grid's shared store (<c>halcyon:imrate:&lt;key&gt;</c>, brief 34): a counter is the library's one-transaction increment with the window as its lifetime, a remembered key is
    /// <c>SET NX</c> with a lifetime, so one bound holds for every copy. Every failure is the library's one <c>SharedStoreUnavailableException</c> (it logs the type and never a key or a
    /// message), which <see cref="RateLimits"/> turns into a refusal.
    /// </summary>
    internal sealed class SharedRateCounters : IRateCounters
    {
        private readonly SharedStoreConnection m_connection;

        public SharedRateCounters(SharedStoreConnection connection)
        {
            m_connection = connection ?? throw new ArgumentNullException(nameof(connection));
        }

        /// <exception cref="SharedStoreUnavailableException">The store cannot be reached.</exception>
        public async Task<bool> TryCountAsync(string key, TimeSpan window, int limit, CancellationToken cancellationToken)
        {
            (long count, _) = await m_connection.IncrementAsync(SharedKeys.ImRate.Key(key), window, cancellationToken).ConfigureAwait(false);
            return count <= limit;
        }

        /// <exception cref="SharedStoreUnavailableException">The store cannot be reached.</exception>
        public async Task<bool> IsMarkedAsync(string key, CancellationToken cancellationToken)
        {
            return await m_connection.GetAsync(SharedKeys.ImRate.Key(key), cancellationToken).ConfigureAwait(false) != null;
        }

        /// <exception cref="SharedStoreUnavailableException">The store cannot be reached.</exception>
        public async Task MarkAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken)
        {
            await m_connection.SetAsync(SharedKeys.ImRate.Key(key), "1", lifetime, 8, StackExchange.Redis.When.Always, cancellationToken).ConfigureAwait(false);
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

        /// <summary>Forgets every answer (a test's; nothing in the process needs it).</summary>
        public void Clear()
        {
            m_entries.Clear();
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
