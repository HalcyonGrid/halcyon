// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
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

        public readonly ScriptFriendsCache Friends;

        /// <summary>The wiki's observed allowance for <c>llRequestUserKey</c>: a burst of 20 and an average of 1.9 a second, for one owner in one region (all of the owner's objects share it).</summary>
        public const double UserKeyBurst = 20;
        public const double UserKeyPerSecond = 1.9;

        /// <summary>The most owners the allowance table holds: beyond it the oldest entry goes (an owner that comes back starts with a full allowance, which is the burst and no more).</summary>
        private const int MaxOwners = 4096;

        private readonly Dictionary<UUID, TokenBucket> m_userKeyBuckets = new Dictionary<UUID, TokenBucket>();

        /// <summary>
        /// The script thread time RSA calls may use, in milliseconds of estimated cost (<see cref="LSLSystemAPI.RsaCostMs"/>: the size of the key): an owner's allowance refills at a quarter of a second a second (a quarter of
        /// one script thread: an honest 4096-bit signature, about 270 ms, about once a second; a 2048-bit one about seven times a second) with a burst of one second (three 4096-bit signatures); the region's
        /// refills at half a second a second (half of the thread, however many owners) with a burst of two seconds (two owners' bursts: a third has to wait). The calls are synchronous on the script thread, which one region has.
        /// </summary>
        public const double RsaOwnerBurstMs = 1000;
        public const double RsaOwnerMsPerSecond = 250;
        public const double RsaRegionBurstMs = 2000;
        public const double RsaRegionMsPerSecond = 500;

        private readonly Dictionary<UUID, TokenBucket> m_rsaBuckets = new Dictionary<UUID, TokenBucket>();
        private TokenBucket m_rsaRegion;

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

        /// <summary>Spends <paramref name="costMs"/> of <paramref name="owner"/>'s and the region's allowance of RSA time; false (nothing spent) when either is used up.</summary>
        public bool TryTakeRsa(UUID owner, double costMs)
        {
            lock (m_rsaBuckets)
            {
                long nowMs = Clock();
                m_rsaRegion ??= new TokenBucket(RsaRegionBurstMs, RsaRegionMsPerSecond, nowMs);
                if (!m_rsaBuckets.TryGetValue(owner, out TokenBucket bucket))
                {
                    if (m_rsaBuckets.Count >= MaxOwners)
                    {
                        UUID oldest = m_rsaBuckets.OrderBy(kv => kv.Value.LastUsedMs).First().Key;
                        m_rsaBuckets.Remove(oldest);
                    }
                    bucket = new TokenBucket(RsaOwnerBurstMs, RsaOwnerMsPerSecond, nowMs);
                    m_rsaBuckets[owner] = bucket;
                }
                if (!bucket.TryTake(nowMs, costMs))
                    return false;
                if (!m_rsaRegion.TryTake(nowMs, costMs))
                {
                    bucket.Refund(costMs);
                    return false;
                }
                return true;
            }
        }
    }

    /// <summary>A token bucket: <c>capacity</c> tokens at most, refilled at <c>perSecond</c>. Not thread safe: its owner locks.</summary>
    internal sealed class TokenBucket
    {
        private readonly double m_capacity;
        private readonly double m_perSecond;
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
                if (!fresh && !busy && now >= entry.RetryAfterMs && TakeQuery(now))
                {
                    entry.Refreshing = true;
                    entry.RefreshStartedMs = now;
                    start = true;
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

        private static void Finish(Entry entry, HashSet<UUID> list, long startedMs)
        {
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
