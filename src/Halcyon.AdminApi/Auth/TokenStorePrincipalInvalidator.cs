using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Halcyon.AdminApi.Tokens;
using Halcyon.Security;
using LibreMetaverse;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>
    /// The permission-change hook (brief 10 stage 3 item 4) on the token store: writes the user's not-valid-before marker, so
    /// every token they hold, and every service token they made, is refused from now on in every process sharing the store.
    ///
    /// <para><b>When the store cannot be reached</b> (review F4) the revocation is not dropped. The change is already stored,
    /// so the hook records <i>when</i> it was made (this process's clock) in <see cref="IPendingRevocations"/> (the core
    /// database, so a restart of this process does not lose it) and retries, every <see cref="DefaultRetryInterval"/> and once at
    /// start-up, writing the marker with <b>that original time</b> through <see cref="ITokenStore.RevokeAllAtAsync"/>. The marker
    /// only moves forward, so applying it late is safe: it refuses what was issued before the change and leaves a login made
    /// after the change valid. The gap that remains is the time between the store coming back and the retry landing (up to
    /// the retry interval, plus the store's own start-up), during which a token issued before the change is judged by its old
    /// permissions; while the store is down no token can be validated at all (validation reads the token from the store:
    /// <c>BearerHandler</c> answers <c>503</c>), so nothing is accepted in the meantime. The marker's time is this
    /// process's clock, which is judged against the store's: the store warns at start-up when they are more than a minute
    /// apart.</para>
    ///
    /// <para>The calls here are synchronous, on whatever thread changed the permission, so each waits at most
    /// <see cref="DefaultStoreTimeout"/> for the store (review F12): a store that is reachable but hung is treated as
    /// unreachable.</para>
    /// </summary>
    public sealed class TokenStorePrincipalInvalidator : IPrincipalInvalidator, IDisposable
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The longest a hook waits for the store.</summary>
        public static readonly TimeSpan DefaultStoreTimeout = TimeSpan.FromSeconds(2);

        /// <summary>How often a recorded revocation is retried while the store is away.</summary>
        public static readonly TimeSpan DefaultRetryInterval = TimeSpan.FromSeconds(5);

        /// <summary>
        /// How often a running process looks for revocations that something else recorded (ADR 0036 point 7): the server-side
        /// <c>hc-database</c> tool has no token store connection, so after removing an account's scopes it records the revocation in the
        /// core database, and the API processes write the marker. One tiny query per process per interval.
        /// </summary>
        public static readonly TimeSpan DefaultCollectInterval = TimeSpan.FromSeconds(10);

        private readonly ITokenStore m_store;
        private readonly IPendingRevocations m_durable;
        private readonly TimeSpan m_storeTimeout;
        private readonly TimeSpan m_retryInterval;
        private readonly TimeProvider m_clock;

        private readonly object m_lock = new object();
        private readonly Dictionary<Guid, DateTimeOffset> m_pending = new Dictionary<Guid, DateTimeOffset>();
        private readonly object m_applying = new object();
        private readonly TimeSpan m_collectInterval;
        private Timer m_timer;
        private Timer m_collectTimer;
        private bool m_disposed;

        /// <param name="store">The token store to write markers to.</param>
        /// <param name="durable">Where a revocation is kept while the store is away; null: in this process's memory only (it is then lost by a restart, and the log says so).</param>
        /// <param name="storeTimeout">How long a hook waits for the store; null: <see cref="DefaultStoreTimeout"/>.</param>
        /// <param name="retryInterval">How often to retry; null: <see cref="DefaultRetryInterval"/>; <see cref="Timeout.InfiniteTimeSpan"/>: never on a timer (tests call <see cref="ApplyPending"/>).</param>
        /// <param name="collectInterval">How often to look in <paramref name="durable"/> for revocations recorded by another process or by the server-side tool; null: <see cref="DefaultCollectInterval"/>, or never when <paramref name="retryInterval"/> is <see cref="Timeout.InfiniteTimeSpan"/> (a test that drives the timers itself).</param>
        public TokenStorePrincipalInvalidator(ITokenStore store, IPendingRevocations durable = null, TimeSpan? storeTimeout = null,
            TimeSpan? retryInterval = null, TimeProvider clock = null, TimeSpan? collectInterval = null)
        {
            m_store = store ?? throw new ArgumentNullException(nameof(store));
            m_durable = durable;
            m_storeTimeout = storeTimeout ?? DefaultStoreTimeout;
            m_retryInterval = retryInterval ?? DefaultRetryInterval;
            m_clock = clock ?? TimeProvider.System;
            m_collectInterval = collectInterval ?? (m_retryInterval == Timeout.InfiniteTimeSpan ? Timeout.InfiniteTimeSpan : DefaultCollectInterval);
        }

        /// <summary>How many revocations are waiting for the store.</summary>
        public int PendingCount
        {
            get
            {
                lock (m_lock)
                    return m_pending.Count;
            }
        }

        /// <summary>
        /// The start-up pass: reads what a previous run of any process recorded and could not apply, and tries to apply it, on a
        /// pool thread (a store that is down at start-up must not hold start-up). Does not throw.
        /// </summary>
        public void Start()
        {
            if (m_durable == null)
                return;

            try
            {
                IReadOnlyList<PendingRevocation> recorded = m_durable.Load();
                lock (m_lock)
                {
                    foreach (PendingRevocation p in recorded)
                        Remember(p.UserId, p.At);
                }

                if (recorded.Count > 0)
                {
                    m_log.WarnFormat("[ADMIN API]: {0} token revocation(s) recorded by an earlier run are still waiting for the token store; applying them.", recorded.Count);
                    ThreadPool.QueueUserWorkItem(_ => ApplyPending());
                    StartTimer();
                }

                StartCollecting();
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[ADMIN API]: Could not read the pending token revocations at start-up ({0}); ones recorded before a restart are not applied.", e.GetType().Name);
            }
        }

        public RevocationOutcome InvalidateUser(UUID userId, string reason)
        {
            DateTimeOffset at = TokenRules.Truncate(m_clock.GetUtcNow());
            try
            {
                DateTimeOffset marker = BoundedWait.Run(m_store.RevokeAllAsync(userId.Guid), m_storeTimeout);
                m_log.InfoFormat("[ADMIN API]: Revoked the tokens of {0} issued before {1:O}: {2}.", userId, marker, reason);
                return RevocationOutcome.Applied;
            }
            catch (Exception e) when (e is TokenStoreUnavailableException || e is TimeoutException)
            {
                Defer(userId.Guid, at, reason);
                return RevocationOutcome.Recorded;
            }
        }

        private void Defer(Guid userId, DateTimeOffset at, string reason)
        {
            bool durable = false;
            if (m_durable != null)
            {
                try
                {
                    m_durable.Record(userId, at);
                    durable = true;
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[ADMIN API]: Could not record the pending revocation of the tokens of {0} ({1}).", userId, e.GetType().Name);
                }
            }

            lock (m_lock)
                Remember(userId, at);
            StartTimer();

            m_log.ErrorFormat("[ADMIN API]: {0} of {1}, but the token store cannot be reached. The revocation is {2}; it is applied as soon as the "
                + "store answers (retried every {3} seconds{4}). No token can be validated while the store is down, so none is accepted in the "
                + "meantime. If this keeps happening, revoke by hand: POST /v1/tokens/revoke-all?user={1}.",
                reason, userId,
                durable ? "recorded in the core database" : "kept in memory only, so a restart of this process before then loses it",
                (int)m_retryInterval.TotalSeconds,
                durable ? ", and by every process at its next start" : String.Empty);
        }

        private void StartCollecting()
        {
            if (m_collectInterval == Timeout.InfiniteTimeSpan)
                return;

            lock (m_lock)
            {
                if (m_collectTimer == null && !m_disposed)
                    m_collectTimer = new Timer(_ => CollectRecorded(), null, m_collectInterval, m_collectInterval);
            }
        }

        /// <summary>
        /// Reads what has been recorded in the durable store since (by <c>hc-database</c> after it removed an account's scopes, or by another
        /// process that could not reach the token store) and applies it, with each one's recorded time. Returns how many are still waiting.
        /// Does not throw.
        /// </summary>
        public int CollectRecorded()
        {
            if (m_durable == null)
                return PendingCount;

            try
            {
                IReadOnlyList<PendingRevocation> recorded = m_durable.Load();
                if (recorded.Count > 0)
                {
                    lock (m_lock)
                    {
                        foreach (PendingRevocation p in recorded)
                            Remember(p.UserId, p.At);
                    }
                }
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[ADMIN API]: Could not look for recorded token revocations ({0}); trying again.", e.GetType().Name);
                return PendingCount;
            }

            return ApplyPending();
        }

        private void Remember(Guid userId, DateTimeOffset at)
        {
            if (!m_pending.TryGetValue(userId, out DateTimeOffset existing) || existing < at)
                m_pending[userId] = at;
        }

        private void StartTimer()
        {
            if (m_retryInterval == Timeout.InfiniteTimeSpan)
                return;

            lock (m_lock)
            {
                if (m_timer == null && !m_disposed)
                    m_timer = new Timer(_ => ApplyPending(), null, m_retryInterval, m_retryInterval);
            }
        }

        /// <summary>
        /// Tries to write the marker of every waiting revocation with its original time; stops at the first the store does not
        /// answer. Returns how many are still waiting. Does not throw.
        /// </summary>
        public int ApplyPending()
        {
            lock (m_applying)
            {
                List<KeyValuePair<Guid, DateTimeOffset>> waiting;
                lock (m_lock)
                    waiting = m_pending.ToList();

                foreach (KeyValuePair<Guid, DateTimeOffset> item in waiting)
                {
                    try
                    {
                        DateTimeOffset marker;
                        try
                        {
                            marker = BoundedWait.Run(m_store.RevokeAllAtAsync(item.Key, item.Value), m_storeTimeout);
                        }
                        catch (ArgumentException)
                        {
                            // The time recorded is further ahead of the store's clock than any marker may be: this process's clock was
                            // wrong. Revoke up to the store's now instead: a login made since the change is lost with it, which is safe.
                            m_log.WarnFormat("[ADMIN API]: The recorded time of the revocation of the tokens of {0} is ahead of the token store's clock; revoking up to the store's time instead.", item.Key);
                            marker = BoundedWait.Run(m_store.RevokeAllAsync(item.Key), m_storeTimeout);
                        }

                        Applied(item.Key, item.Value);
                        m_log.InfoFormat("[ADMIN API]: Applied the recorded revocation of the tokens of {0}: tokens issued before {1:O} are refused.", item.Key, marker);
                    }
                    catch (Exception e) when (e is TokenStoreUnavailableException || e is TimeoutException)
                    {
                        break;
                    }
                    catch (Exception e)
                    {
                        m_log.ErrorFormat("[ADMIN API]: Could not apply the recorded revocation of the tokens of {0} ({1}); it stays recorded.", item.Key, e.GetType().Name);
                    }
                }

                lock (m_lock)
                {
                    if (m_pending.Count == 0 && m_timer != null)
                    {
                        m_timer.Dispose();
                        m_timer = null;
                    }

                    return m_pending.Count;
                }
            }
        }

        private void Applied(Guid userId, DateTimeOffset at)
        {
            lock (m_lock)
            {
                // A later change for the same user, recorded meanwhile, still waits.
                if (m_pending.TryGetValue(userId, out DateTimeOffset latest) && latest <= at)
                    m_pending.Remove(userId);
            }

            if (m_durable == null)
                return;
            try
            {
                m_durable.Forget(userId, at);
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[ADMIN API]: Could not clear the recorded revocation of {0} after applying it ({1}); it is applied again at the next start, which does no harm.", userId, e.GetType().Name);
            }
        }

        public void Dispose()
        {
            lock (m_lock)
            {
                m_disposed = true;
                m_timer?.Dispose();
                m_timer = null;
                m_collectTimer?.Dispose();
                m_collectTimer = null;
            }
        }
    }
}
