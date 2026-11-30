// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Scripting
{
    /// <summary>
    /// What scripts of one region share to keep a loop from becoming a flood to the user server (handoff brief 105 batch S1-2): the friends cache <c>llIsFriend</c> asks, the per-owner
    /// allowance <c>llRequestUserKey</c> spends, and the allowances of script thread time <c>llSignRSA</c> and <c>llVerifyRSA</c> spend. One per region (scaling: per-instance state of a region process, ADR 0032 does not apply to a region), made on first use. Nothing is stored.
    /// </summary>
    internal sealed class ScriptRegionLimits
    {
        private static readonly ConditionalWeakTable<Scene, ScriptRegionLimits> s_byRegion = new ConditionalWeakTable<Scene, ScriptRegionLimits>();

        public static ScriptRegionLimits For(Scene scene)
        {
            return s_byRegion.GetValue(scene, s => new ScriptRegionLimits(s));
        }

        /// <summary>The clock the limits read, in milliseconds: the process's tick count, and a test's own.</summary>
        public Func<long> Clock = () => Environment.TickCount64;

        /// <summary>
        /// A test seam: what a call that held the script thread for <c>elapsedMs</c> milliseconds of the wall clock is charged, in milliseconds. Production charges the time as it was (the identity); a test that is
        /// about the allowances, not about how fast the machine is, gives a meter whose answer does not depend on how busy the machine was (a call that ran into its budget costs the budget, a short one a
        /// nominal sliver), so that a thread the machine descheduled for a while is not charged for the wait.
        /// </summary>
        public Func<double, double> Meter = elapsedMs => elapsedMs;

        /// <summary>The thread time a call that started <paramref name="used"/> has taken, as the limits charge it (<see cref="Meter"/>).</summary>
        public double UsedMs(Stopwatch used)
        {
            return Meter(used.Elapsed.TotalMilliseconds);
        }

        public readonly ScriptFriendsCache Friends;

        /// <summary>The wiki's observed allowance for <c>llRequestUserKey</c>: a burst of 20 and an average of 1.9 a second, for one owner in one region (all of the owner's objects share it).</summary>
        public const double UserKeyBurst = 20;
        public const double UserKeyPerSecond = 1.9;

        /// <summary>The most owners the allowance table holds: beyond it the oldest entry goes (an owner that comes back starts with a full allowance, which is the burst and no more).</summary>
        private const int MaxOwners = 4096;

        private readonly Dictionary<UUID, TokenBucket> m_userKeyBuckets = new Dictionary<UUID, TokenBucket>();

        /// <summary>
        /// The script thread time the heavy calls (<c>llSignRSA</c>, <c>llVerifyRSA</c>, <c>llFindNotecardTextSync</c>, <c>llFindNotecardTextCount</c>) may use, in milliseconds of the time they take:
        /// the calls are synchronous on the script thread, which one region has. Three allowances, so that neither one owner nor a few can take the thread from the rest:
        /// <list type="bullet">
        /// <item>an owner's **cap**: <see cref="OwnerMsPerSecond"/> (a quarter of a thread) with a burst of <see cref="OwnerBurstMs"/> (one second of thread time);</item>
        /// <item>an owner's **own share** of the region's: <see cref="GuaranteeMsPerSecond"/> (3 percent) with a burst of <see cref="GuaranteeBurstMs"/> (one 4096-bit call), spendable by that owner alone: an owner who asks a
        /// little is served whatever the others do;</item>
        /// <item>the **shared** pool of the region: <see cref="SharedMsPerSecond"/> (30 percent) with a small burst of <see cref="SharedBurstMs"/> (a stock would let a few hogs spend the whole ceiling for seconds), which an owner spends
        /// when its own share is used up, within its cap: owners who ask for more than their share compete for it;</item>
        /// <item>and the **ceiling** over both (below).</item>
        /// </list>
        /// A call is admitted when the cap and a payer have the time and charged either before (a fixed estimate: <see cref="TryTakeThreadTime"/>) or after, for the time it used
        /// (<see cref="TryBeginThreadTime"/> and <see cref="ChargeThreadTime"/>: the balance may go below zero by one call, and the next is refused until it is back).
        /// </summary>
        public const double OwnerBurstMs = 1000;
        public const double OwnerMsPerSecond = 250;
        public const double GuaranteeBurstMs = 300;
        public const double GuaranteeMsPerSecond = 30;
        public const double SharedBurstMs = 300;
        public const double SharedMsPerSecond = 300;

        /// <summary>
        /// The **ceiling** over the owners' own shares and the shared pool together (all four heavy calls): at most half a script thread, <see cref="CeilingMsPerSecond"/> with a burst of
        /// <see cref="CeilingBurstMs"/>. A call paid from the shared pool needs its whole cost free in the ceiling. **A call paid from the own share of an owner that has been quiet does not**
        /// (its share is at least nine tenths full: an owner that spends its share as it comes has none to spare): many owners taking small bites keep the ceiling below the cost of one honest call, and the honest owner's
        /// share must still pay for it; it is admitted while the ceiling's debt is above <see cref="CeilingDebtFloorMs"/> and goes into that debt, which the ceiling's refill pays off. An overrun (a garbage collection
        /// inside one honest call, say) is charged to the ceiling as well and refuses the region's calls for about as long as it was: at worst four seconds for the region (the floor), and for the owner that made it four
        /// (its cap's debt). **The shares are sized so that they and the pool fit the ceiling**: the owners' shares together are at most <see cref="ShareBudgetMsPerSecond"/>, the ceiling less
        /// the pool, so the region's use stays at half a thread however many owners ask: an owner's share is <see cref="GuaranteeMsPerSecond"/> while few owners are active and shrinks, to all the active owners'
        /// share of the budget, as more are (a quiet owner's burst of <see cref="GuaranteeBurstMs"/> is its own, whatever the rate).
        /// </summary>
        public const double CeilingBurstMs = 1000;
        public const double CeilingMsPerSecond = 500;

        /// <summary>How far into debt the ceiling goes for the calls its quiet owners' shares pay: twice its burst. At worst the whole region waits this long (four seconds) to be out of it.</summary>
        public const double CeilingDebtFloorMs = 2000;

        /// <summary>What the ceiling leaves for the owners' own shares, all together, after the pool.</summary>
        public const double ShareBudgetMsPerSecond = CeilingMsPerSecond - SharedMsPerSecond;

        /// <summary>An owner is quiet, and its own share may pay when the ceiling is short, while the share is at least this full: one that spends it as it comes has none to spare, and each of many hogs may take only a tenth of its share before that is so.</summary>
        private const double QuietShareFraction = 0.9;

        /// <summary>An owner counts as active for its share's rate for this long after its last call.</summary>
        private const long ActiveWindowMs = 10_000;

        private long m_ratesSetAtMs;

        public enum ThreadTimePayer { None, OwnShare, Shared }

        private sealed class ThreadTimeOwner
        {
            public TokenBucket Cap;
            public TokenBucket Share;
        }

        private readonly Dictionary<UUID, ThreadTimeOwner> m_threadTime = new Dictionary<UUID, ThreadTimeOwner>();
        private TokenBucket m_shared;
        private TokenBucket m_ceiling;

        private ScriptRegionLimits(Scene scene)
        {
            Friends = new ScriptFriendsCache(() => Clock(), owner =>
            {
                List<FriendListItem> list = scene.CommsManager.GetUserFriendList(owner);
                return list == null ? Enumerable.Empty<UUID>() : list.Select(f => f.Friend).ToList();
            });
        }

        /// <summary>Spends one request of <paramref name="owner"/>'s allowance of user key lookups; false when it is used up.</summary>
        public bool TryTakeUserKeyRequest(UUID owner)
        {
            lock (m_userKeyBuckets)
            {
                long nowMs = Clock();
                if (!m_userKeyBuckets.TryGetValue(owner, out TokenBucket bucket))
                {
                    if (m_userKeyBuckets.Count >= MaxOwners)
                    {
                        UUID oldest = m_userKeyBuckets.OrderBy(kv => kv.Value.LastUsedMs).First().Key;
                        m_userKeyBuckets.Remove(oldest);
                    }
                    bucket = new TokenBucket(UserKeyBurst, UserKeyPerSecond, nowMs);
                    m_userKeyBuckets[owner] = bucket;
                }
                return bucket.TryTake(nowMs);
            }
        }

        private ThreadTimeOwner ThreadTimeOf(UUID owner, long nowMs)
        {
            m_shared ??= new TokenBucket(SharedBurstMs, SharedMsPerSecond, nowMs);
            m_ceiling ??= new TokenBucket(CeilingBurstMs, CeilingMsPerSecond, nowMs);
            if (!m_threadTime.TryGetValue(owner, out ThreadTimeOwner t))
            {
                if (m_threadTime.Count >= MaxOwners)
                {
                    UUID oldest = m_threadTime.OrderBy(kv => kv.Value.Cap.LastUsedMs).First().Key;
                    m_threadTime.Remove(oldest);
                }
                t = new ThreadTimeOwner { Cap = new TokenBucket(OwnerBurstMs, OwnerMsPerSecond, nowMs), Share = new TokenBucket(GuaranteeBurstMs, m_shareRate, nowMs) };
                m_threadTime[owner] = t;
            }
            return t;
        }

        private double m_shareRate = GuaranteeMsPerSecond;

        /// <summary>
        /// Once a second, sizes the owners' shares so that all of them together fit <see cref="ShareBudgetMsPerSecond"/>: each active owner's share rate is the budget over the number of active owners, at most
        /// <see cref="GuaranteeMsPerSecond"/>. An owner is active for ten seconds after its last call. Caller holds the lock.
        /// </summary>
        private void SizeTheShares(long nowMs)
        {
            if (nowMs - m_ratesSetAtMs < 1000 && m_ratesSetAtMs != 0)
                return;
            m_ratesSetAtMs = nowMs;
            int active = Math.Max(1, m_threadTime.Values.Count(o => nowMs - o.Cap.LastUsedMs <= ActiveWindowMs));
            m_shareRate = Math.Min(GuaranteeMsPerSecond, ShareBudgetMsPerSecond / active);
            foreach (ThreadTimeOwner o in m_threadTime.Values)
                o.Share.SetRate(nowMs, m_shareRate);
        }

        /// <summary>Spends <paramref name="costMs"/> of <paramref name="owner"/>'s thread time; false (nothing spent) when the owner's cap, or its own share and the shared pool, cannot pay it.</summary>
        public bool TryTakeThreadTime(UUID owner, double costMs, out ThreadTimePayer payer)
        {
            lock (m_threadTime)
            {
                long nowMs = Clock();
                ThreadTimeOwner t = ThreadTimeOf(owner, nowMs);
                SizeTheShares(nowMs);
                payer = ThreadTimePayer.None;
                if (!t.Cap.TryTake(nowMs, costMs))
                    return false;

                // The owner's own share first. An owner that has been quiet (a share at least half full) is admitted whatever the ceiling holds, while its debt is above the floor, and the call goes into that debt;
                // one that spends its share as it comes needs the cost free in the ceiling like the pool's calls.
                double ceiling = m_ceiling.Available(nowMs);
                bool quiet = t.Share.Available(nowMs) >= GuaranteeBurstMs * QuietShareFraction;
                if ((quiet ? ceiling > -CeilingDebtFloorMs : ceiling >= costMs) && t.Share.TryTake(nowMs, costMs))
                {
                    m_ceiling.Debit(nowMs, costMs, -CeilingDebtFloorMs);
                    payer = ThreadTimePayer.OwnShare;
                    return true;
                }

                // Then the shared pool, which needs the whole cost free in the ceiling.
                if (m_shared.TryTake(nowMs, costMs))
                {
                    if (m_ceiling.TryTake(nowMs, costMs))
                    {
                        payer = ThreadTimePayer.Shared;
                        return true;
                    }
                    m_shared.Refund(costMs);
                }
                t.Cap.Refund(costMs);
                return false;
            }
        }

        /// <summary>Gives back what <see cref="TryTakeThreadTime"/> took, for a call that did nothing.</summary>
        public void RefundThreadTime(UUID owner, double costMs, ThreadTimePayer payer)
        {
            lock (m_threadTime)
            {
                if (!m_threadTime.TryGetValue(owner, out ThreadTimeOwner t))
                    return;
                t.Cap.Refund(costMs);
                if (payer == ThreadTimePayer.OwnShare)
                    t.Share.Refund(costMs);
                else if (payer == ThreadTimePayer.Shared)
                    m_shared.Refund(costMs);
                m_ceiling.Refund(costMs);
            }
        }

        /// <summary>
        /// Settles a call that was charged <paramref name="reservedMs"/> up front (<see cref="TryTakeThreadTime"/>) with the time it really took: the difference is given back, or charged on top (the balance may go
        /// into debt, which refuses the owner's next calls until it is paid).
        /// </summary>
        public void SettleThreadTime(UUID owner, double reservedMs, double usedMs, ThreadTimePayer payer)
        {
            double difference = reservedMs - usedMs;
            if (difference > 0)
                RefundThreadTime(owner, difference, payer);
            else if (difference < 0)
                ChargeThreadTime(owner, -difference);
        }

        /// <summary>True when <paramref name="owner"/> has thread time to spend (a positive balance in its cap and in its own share or the shared pool): the call that follows is charged for what it uses.</summary>
        public bool TryBeginThreadTime(UUID owner)
        {
            lock (m_threadTime)
            {
                long nowMs = Clock();
                ThreadTimeOwner t = ThreadTimeOf(owner, nowMs);
                SizeTheShares(nowMs);
                double ceiling = m_ceiling.Available(nowMs);
                double share = t.Share.Available(nowMs);
                bool shareCan = share > 0 && (share >= GuaranteeBurstMs * QuietShareFraction ? ceiling > -CeilingDebtFloorMs : ceiling > 0);
                return t.Cap.Available(nowMs) > 0 && (shareCan || (m_shared.Available(nowMs) > 0 && ceiling > 0));
            }
        }

        /// <summary>Charges <paramref name="owner"/> the time a call used: against its cap, and against its own share while that has any, else against the shared pool.</summary>
        public void ChargeThreadTime(UUID owner, double usedMs)
        {
            lock (m_threadTime)
            {
                long nowMs = Clock();
                ThreadTimeOwner t = ThreadTimeOf(owner, nowMs);
                t.Cap.Debit(nowMs, usedMs);
                if (t.Share.Available(nowMs) > 0)
                    t.Share.Debit(nowMs, usedMs);
                else
                    m_shared.Debit(nowMs, usedMs);
                m_ceiling.Debit(nowMs, usedMs, -CeilingDebtFloorMs);
            }
        }
    }

    /// <summary>A token bucket: <c>capacity</c> tokens at most, refilled at <c>perSecond</c>. Not thread safe: its owner locks.</summary>
    internal sealed class TokenBucket
    {
        private readonly double m_capacity;
        private double m_perSecond;
        private double m_tokens;
        private long m_lastMs;

        public TokenBucket(double capacity, double perSecond, long nowMs)
        {
            m_capacity = capacity;
            m_perSecond = perSecond;
            m_tokens = capacity;
            m_lastMs = nowMs;
        }

        public long LastUsedMs { get { return m_lastMs; } }

        public bool TryTake(long nowMs)
        {
            return TryTake(nowMs, 1.0);
        }

        /// <summary>Takes <paramref name="cost"/> tokens (a cost above the capacity is taken from a full bucket, as the bucket allows nothing larger than it is).</summary>
        public bool TryTake(long nowMs, double cost)
        {
            if (nowMs > m_lastMs)
            {
                m_tokens = Math.Min(m_capacity, m_tokens + (nowMs - m_lastMs) / 1000.0 * m_perSecond);
                m_lastMs = nowMs;
            }
            cost = Math.Min(cost, m_capacity);
            if (m_tokens < cost)
                return false;
            m_tokens -= cost;
            return true;
        }

        /// <summary>The tokens now (after the refill); negative when a debit left it in debt.</summary>
        public double Available(long nowMs)
        {
            if (nowMs > m_lastMs)
            {
                m_tokens = Math.Min(m_capacity, m_tokens + (nowMs - m_lastMs) / 1000.0 * m_perSecond);
                m_lastMs = nowMs;
            }
            return m_tokens;
        }

        /// <summary>Takes what was used, whatever is left: the bucket may go into debt, by at most its capacity, and is refused until it is out of it.</summary>
        public void Debit(long nowMs, double amount)
        {
            Debit(nowMs, amount, -m_capacity);
        }

        /// <summary>As <see cref="Debit(long, double)"/> with a floor of its own.</summary>
        public void Debit(long nowMs, double amount, double floor)
        {
            Available(nowMs);
            m_tokens = Math.Max(floor, m_tokens - amount);
        }

        /// <summary>Changes the refill rate from now on (the tokens up to now are counted at the old one).</summary>
        public void SetRate(long nowMs, double perSecond)
        {
            Available(nowMs);
            m_perSecond = perSecond;
        }

        public void Refund(double cost)
        {
            m_tokens = Math.Min(m_capacity, m_tokens + Math.Min(cost, m_capacity));
        }
    }

    /// <summary>
    /// The friends of script owners, for <c>llIsFriend</c>: one list per owner, kept <see cref="LifetimeMs"/> (so a friendship made or ended shows to scripts within that, in this region), asked of the
    /// user server by one caller at a time per owner, at most <see cref="QueriesPerSecond"/> times a second for the whole region; what cannot be asked is answered from the last list, or with no
    /// friends when there is none. A user server that fails is not asked again for <see cref="FailureBackoffMs"/>.
    /// <para>
    /// **A call never waits for the user server** (the independent review of batch S1-2, finding B3: the question is a synchronous XML-RPC call, and the script thread is the region's only one): a
    /// list that is missing or stale is asked for on a pool thread (<see cref="Run"/>), and the call answers from what the cache holds at that moment: the stale list while it is refreshed, or no friends
    /// when no list has ever been read (the first call of an owner after the region started, or after the cache let the owner go), so a friend is answered FALSE by that call and TRUE by the next
    /// after the list arrived (the user server's own time, a few milliseconds when it is well).
    /// </para>
    /// </summary>
    internal sealed class ScriptFriendsCache
    {
        public const long LifetimeMs = 30_000;
        public const long FailureBackoffMs = 10_000;
        public const int QueriesPerSecond = 5;

        /// <summary>The most questions to the user server in flight at once, for the whole region: each holds a pool thread until the user server answers (or gives up), so a slow one cannot take the pool.</summary>
        public const int MaxConcurrentQueries = 8;

        /// <summary>A question to the user server that has not come back in this long is given up on (the next call may ask again); the call itself has a limit of its own, this is the cache's.</summary>
        public const long GiveUpMs = 60_000;
        private const int MaxOwners = 2048;

        private sealed class Entry
        {
            public HashSet<UUID> Friends;       // null until a list was read
            public long ReadAtMs;
            public long RetryAfterMs;
            public bool Refreshing;             // one query for an owner at a time
            public long RefreshStartedMs;
        }

        private readonly Func<long> m_clock;
        private readonly Dictionary<UUID, Entry> m_entries = new Dictionary<UUID, Entry>();
        private readonly TokenBucket m_queries;
        private int m_inFlight;

        /// <summary>Where a list comes from: the user server, and a test's own.</summary>
        public Func<UUID, IEnumerable<UUID>> Source;

        /// <summary>Where a query runs: on a pool thread (<see cref="OnThreadPool"/>), and in a test, where it may run on the spot.</summary>
        public Action<Action> Run = OnThreadPool;

        public static void OnThreadPool(Action work)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ => work(), null);
        }

        public ScriptFriendsCache(Func<long> clock, Func<UUID, IEnumerable<UUID>> source)
        {
            m_clock = clock;
            Source = source;
            m_queries = new TokenBucket(QueriesPerSecond, QueriesPerSecond, clock());
        }

        public bool IsFriend(UUID owner, UUID other)
        {
            Entry entry = EntryFor(owner);
            long now = m_clock();
            bool start = false;
            lock (entry)
            {
                bool fresh = entry.Friends != null && now - entry.ReadAtMs < LifetimeMs;
                bool busy = entry.Refreshing && now - entry.RefreshStartedMs < GiveUpMs;
                if (!fresh && !busy && now >= entry.RetryAfterMs)
                {
                    // The place among the fetches in flight is taken in one step (the count and the cap are not looked at apart), and given back when the region's allowance of reads says no.
                    if (Interlocked.Increment(ref m_inFlight) <= MaxConcurrentQueries && TakeQuery(now))
                    {
                        entry.Refreshing = true;
                        entry.RefreshStartedMs = now;
                        start = true;
                    }
                    else
                    {
                        Interlocked.Decrement(ref m_inFlight);
                    }
                }
            }

            if (start)
            {
                try
                {
                    Run(() => Refresh(entry, owner, now));
                }
                catch (Exception)
                {
                    Finish(entry, null, now);   // the pool would not take it: as a failure
                }
            }

            lock (entry)
                return entry.Friends != null && entry.Friends.Contains(other);
        }

        private void Refresh(Entry entry, UUID owner, long startedMs)
        {
            HashSet<UUID> list = null;
            try
            {
                list = new HashSet<UUID>(Source(owner) ?? Enumerable.Empty<UUID>());
            }
            catch (Exception)
            {
                // a failure: the stale list (if any) stands and the user server is left alone for a while
            }
            Finish(entry, list, startedMs);
        }

        private void Finish(Entry entry, HashSet<UUID> list, long startedMs)
        {
            Interlocked.Decrement(ref m_inFlight);
            lock (entry)
            {
                entry.Refreshing = false;
                if (list != null)
                {
                    entry.Friends = list;
                    entry.ReadAtMs = startedMs;
                }
                else
                {
                    entry.RetryAfterMs = startedMs + FailureBackoffMs;
                }
            }
        }

        private bool TakeQuery(long now)
        {
            lock (m_queries)
                return m_queries.TryTake(now);
        }

        private Entry EntryFor(UUID owner)
        {
            lock (m_entries)
            {
                if (m_entries.TryGetValue(owner, out Entry entry))
                    return entry;
                if (m_entries.Count >= MaxOwners)
                {
                    UUID oldest = m_entries.OrderBy(kv => kv.Value.ReadAtMs).First().Key;
                    m_entries.Remove(oldest);
                }
                entry = new Entry();
                m_entries[owner] = entry;
                return entry;
            }
        }
    }
}
