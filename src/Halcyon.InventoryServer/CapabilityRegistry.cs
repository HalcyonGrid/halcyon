/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.SharedStore;
using LibreMetaverse;

namespace Halcyon.InventoryServer
{
    /// <summary>A live capability: whose it is, and what this copy of the service keeps for it while it lives.</summary>
    public sealed class CapabilityGrant
    {
        public UUID CapabilityId { get; }

        /// <summary>The agent every request on this capability acts as (ADR inventory/0002 point 5).</summary>
        public UUID AgentId { get; }

        /// <summary>The agent's secure session, for the asset ID of an item update that carries an upload (point 9).</summary>
        public UUID SecureSessionId { get; }

        /// <summary>The soft state of the moved fetch capabilities (their failure counts), per copy: kept as long as the entry.</summary>
        public FetchFailures Failures { get; }

        /// <summary>At most two fetches of one capability run at once on a copy, as the region's per-agent pool of two threads did.</summary>
        public SemaphoreSlim FetchSlots { get; }

        /// <param name="renewed">The grant this refreshes, whose state it carries on; null for a new one.</param>
        internal CapabilityGrant(UUID capabilityId, UUID agentId, UUID secureSessionId, CapabilityGrant renewed)
        {
            CapabilityId = capabilityId;
            AgentId = agentId;
            SecureSessionId = secureSessionId;
            Failures = renewed != null ? renewed.Failures : new FetchFailures();
            FetchSlots = renewed != null ? renewed.FetchSlots : new SemaphoreSlim(2, 2);
        }
    }

    /// <summary>
    /// A map of at most a fixed number of entries, oldest out first: a new entry replaces the oldest when it is full. One lock; the
    /// work under it is a dictionary operation, so it is held for nanoseconds.
    /// </summary>
    internal sealed class BoundedMap<TValue>
    {
        private readonly object m_lock = new object();
        private readonly Dictionary<UUID, LinkedListNode<KeyValuePair<UUID, TValue>>> m_index = new Dictionary<UUID, LinkedListNode<KeyValuePair<UUID, TValue>>>();
        private readonly LinkedList<KeyValuePair<UUID, TValue>> m_order = new LinkedList<KeyValuePair<UUID, TValue>>();
        private readonly int m_max;

        public BoundedMap(int max)
        {
            m_max = max;
        }

        public int Count
        {
            get { lock (m_lock) return m_index.Count; }
        }

        public bool TryGet(UUID key, out TValue value)
        {
            lock (m_lock)
            {
                if (m_index.TryGetValue(key, out var node))
                {
                    value = node.Value.Value;
                    return true;
                }
            }

            value = default;
            return false;
        }

        /// <summary>Replaces the value under a key with what <paramref name="change"/> makes of the one there (or of the default), atomically.</summary>
        public TValue Update(UUID key, Func<TValue, TValue> change)
        {
            lock (m_lock)
            {
                if (m_index.TryGetValue(key, out var node))
                {
                    TValue changed = change(node.Value.Value);
                    node.Value = new KeyValuePair<UUID, TValue>(key, changed);
                    return changed;
                }

                TValue created = change(default);
                m_index[key] = m_order.AddLast(new KeyValuePair<UUID, TValue>(key, created));
                while (m_index.Count > m_max)
                {
                    m_index.Remove(m_order.First.Value.Key);
                    m_order.RemoveFirst();
                }
                return created;
            }
        }

        public bool Remove(UUID key)
        {
            lock (m_lock)
            {
                if (!m_index.Remove(key, out var node))
                    return false;
                m_order.Remove(node);
                return true;
            }
        }

        public int RemoveWhere(Func<TValue, bool> condition)
        {
            lock (m_lock)
            {
                int removed = 0;
                for (LinkedListNode<KeyValuePair<UUID, TValue>> node = m_order.First; node != null;)
                {
                    LinkedListNode<KeyValuePair<UUID, TValue>> next = node.Next;
                    if (condition(node.Value.Value))
                    {
                        m_index.Remove(node.Value.Key);
                        m_order.Remove(node);
                        removed++;
                    }
                    node = next;
                }
                return removed;
            }
        }
    }

    /// <summary>
    /// What every request on a capability asks (ADR inventory/0002 point 6, as ADR 0034 and inventory/0003's amendment changed
    /// it): the registrations are in an <see cref="IRegistrationStore"/>, in the grid's shared store when it has one, so any copy
    /// of the service can answer any viewer and no copy holds a registration another lacks. The copy keeps a small cache of what it
    /// read, with bounds that hold across copies and are stated in docs/inventory/scaling.md:
    /// <list type="bullet">
    /// <item>A registration read from the store is kept for <c>cacheFor</c> (<c>[InventoryServer] registration_cache_seconds</c>,
    /// 5 by default) of this process's monotonic time, at most <see cref="MaxCached"/> entries. So a removal through another copy
    /// is honoured here for at most that long, and the lease is never exceeded.</item>
    /// <item>A capability the store did not know is remembered as unknown for <see cref="UnknownMemory"/>, at most
    /// <see cref="MaxUnknown"/>, so the same id asked again costs the store one read a second, not one per request. (A flood of
    /// <i>distinct</i> random ids is not helped by that; it is bounded by the miss limits below.) So a registration made through
    /// another copy is honoured here at once if this copy never asked, and within that second if it did.</item>
    /// <item>Reads for capabilities this copy has not read are limited, per copy, to <see cref="MaxConcurrentMisses"/> in flight and
    /// <see cref="MaxMissesPerSecond"/> started each second; beyond either the call throws <see cref="RegistryBusyException"/> (the
    /// endpoints answer 503 with Retry-After 1) and the store is not touched. Cached hits, refreshes of known entries and health are
    /// not affected.</item>
    /// <item>The copy that takes an ADDCAP or REMCAP updates or drops its own entry when the call finishes, and a read of the store that
    /// was already in flight for that capability is not installed over it (a per-capability generation, striped). So the receiving
    /// copy honours a removal from the moment the REMCAP's answer is sent, except for a request that began before it, which may be
    /// answered once from the old entry.</item>
    /// <item>While the store cannot be reached, an entry is served until the lease the store gave it would have ended; for any
    /// other capability, and for ADDCAP and REMCAP, the call throws <see cref="SharedStoreUnavailableException"/> (the endpoints
    /// answer 503 with Retry-After 5). One warning per outage, and one line when it ends.</item>
    /// </list>
    /// The per-copy soft state (<see cref="CapabilityGrant.Failures"/>, <see cref="CapabilityGrant.FetchSlots"/>) stays in the
    /// entry and is carried over when it is refreshed for the same agent and session; it is dropped when the entry is removed,
    /// replaced by another agent's or evicted. Nothing here logs an agent, a session or a capability id.
    /// </summary>
    public sealed class CapabilityRegistry
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The most entries the cache holds.</summary>
        public const int MaxCached = 20000;

        /// <summary>The most capabilities remembered as unknown.</summary>
        public const int MaxUnknown = 2000;

        /// <summary>The most store reads per second this copy starts for capabilities it has not read before (an unknown id costs one).</summary>
        public const int MaxMissesPerSecond = 500;

        /// <summary>The most such reads in flight at once.</summary>
        public const int MaxConcurrentMisses = 64;

        /// <summary>How long an unknown capability is remembered (fixed).</summary>
        public static readonly TimeSpan UnknownMemory = TimeSpan.FromSeconds(1);

        private sealed class Entry
        {
            public CapabilityGrant Grant;

            /// <summary>The monotonic timestamp at which the store was last asked, or this copy last registered it.</summary>
            public long FetchedAt;

            /// <summary>The monotonic timestamp at which the lease the store gave it would end.</summary>
            public long LeaseEndsAt;
        }

        private readonly IRegistrationStore m_store;
        private readonly TimeSpan m_lease;
        private readonly TimeProvider m_time;
        private readonly long m_cacheTicks;
        private readonly long m_unknownTicks;
        private readonly BoundedMap<Entry> m_entries = new BoundedMap<Entry>(MaxCached);
        private readonly BoundedMap<long> m_unknown = new BoundedMap<long>(MaxUnknown);

        private readonly int m_maxMissesPerSecond;
        private readonly SemaphoreSlim m_missSlots;
        private readonly object m_missLock = new object();
        private long m_missWindowStart;
        private int m_missesInWindow;

        private int m_inOutage;
        private long m_affected;

        /// <param name="store">Where the registrations are kept.</param>
        /// <param name="lease">How long a registration lives after its last ADDCAP.</param>
        /// <param name="cacheFor">How long a read is kept; zero turns the cache, and the memory of unknown capabilities, off.</param>
        /// <param name="time">The clock: wall time for the memory store's leases, a monotonic timestamp for the cache.</param>
        /// <param name="maxMissesPerSecond">The most reads of capabilities this copy has not read before that start in a second; more is <see cref="RegistryBusyException"/>.</param>
        /// <param name="maxConcurrentMisses">The most such reads in flight at once.</param>
        public CapabilityRegistry(IRegistrationStore store, TimeSpan lease, TimeSpan cacheFor, TimeProvider time = null,
            int maxMissesPerSecond = MaxMissesPerSecond, int maxConcurrentMisses = MaxConcurrentMisses)
        {
            m_maxMissesPerSecond = maxMissesPerSecond;
            m_missSlots = new SemaphoreSlim(maxConcurrentMisses, maxConcurrentMisses);
            m_store = store ?? throw new ArgumentNullException(nameof(store));
            if (lease <= TimeSpan.Zero || lease > SharedKeys.MaxTtl)
                throw new ArgumentOutOfRangeException(nameof(lease), "A lease is more than zero and at most " + SharedKeys.MaxTtl.TotalDays + " days (the store's limit).");
            if (cacheFor < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(cacheFor), "A cache life is not negative.");

            m_lease = lease;
            m_time = time ?? TimeProvider.System;
            m_cacheTicks = ToTicks(cacheFor);
            m_unknownTicks = cacheFor > TimeSpan.Zero ? ToTicks(UnknownMemory) : 0;
        }

        /// <summary>The entries the cache holds (what this copy has read or registered, not what the store holds).</summary>
        public int CachedCount
        {
            get { return m_entries.Count; }
        }

        /// <summary>The capabilities remembered as unknown.</summary>
        public int UnknownCount
        {
            get { return m_unknown.Count; }
        }

        private long ToTicks(TimeSpan span)
        {
            return (long)(span.TotalSeconds * m_time.TimestampFrequency);
        }

        /// <summary>
        /// Registers a capability for an agent, or renews it, in the store. A renewal for the same agent and session keeps the
        /// capability's soft state; one that names another agent or session replaces it.
        /// </summary>
        /// <exception cref="SharedStoreUnavailableException">The store cannot be reached: nothing is kept by this copy alone.</exception>
        public async Task AddAsync(UUID capabilityId, UUID agentId, UUID secureSessionId)
        {
            try
            {
                await m_store.SetAsync(capabilityId, agentId, secureSessionId, m_lease);
            }
            catch (SharedStoreUnavailableException)
            {
                NoteOutage();
                throw;
            }

            NoteRecovery();
            Interlocked.Increment(ref m_generations[StripeOf(capabilityId)]);
            m_unknown.Remove(capabilityId);
            Install(capabilityId, agentId, secureSessionId, m_lease, m_time.GetTimestamp());
        }

        /// <summary>Removes a capability from the store, and this copy's own entry at once. Removing one that is not registered does nothing.</summary>
        /// <exception cref="SharedStoreUnavailableException">The store cannot be reached: the lease ends the registration.</exception>
        public async Task RemoveAsync(UUID capabilityId)
        {
            // Even when the store cannot be told, this copy stops honouring it: the logout is real.
            m_entries.Remove(capabilityId);
            try
            {
                await m_store.RemoveAsync(capabilityId);
            }
            catch (SharedStoreUnavailableException)
            {
                NoteOutage();
                throw;
            }
            finally
            {
                // After the store call, so a read that began before it finished is not installed; and the entry once more, in case one
                // that had already passed its check installed it in between.
                Interlocked.Increment(ref m_generations[StripeOf(capabilityId)]);
                m_entries.Remove(capabilityId);
            }

            NoteRecovery();
        }

        /// <summary>The live grant for a capability; null when it is unknown or its lease has ended.</summary>
        /// <exception cref="SharedStoreUnavailableException">
        /// The store cannot be reached and this copy has no entry whose lease is still running: the answer is 503, not 404.
        /// </exception>
        public async Task<CapabilityGrant> FindAsync(UUID capabilityId)
        {
            long now = m_time.GetTimestamp();
            m_entries.TryGet(capabilityId, out Entry entry);
            if (entry != null && m_cacheTicks > 0 && now - entry.FetchedAt < m_cacheTicks && now < entry.LeaseEndsAt)
                return entry.Grant;
            if (m_unknownTicks > 0 && m_unknown.TryGet(capabilityId, out long unknownUntil) && now < unknownUntil)
                return null;

            // A capability this copy has never read (or has forgotten) is the one an unauthenticated viewer can make up, so reads for those
            // are limited, per copy, in how many are in flight and in how many start each second: beyond either the answer is "busy"
            // without the store being touched. A refresh of an entry this copy holds is bounded by the entries it holds and is not limited.
            bool miss = entry == null;
            if (miss && !TryEnterMiss())
                throw new RegistryBusyException();

            // What this copy registers or removes for this capability while the read is in flight must not be undone by the read's older
            // answer: the generation says whether anything was (see m_generations).
            int generation = Volatile.Read(ref m_generations[StripeOf(capabilityId)]);

            StoredRegistration found;
            try
            {
                found = await m_store.GetAsync(capabilityId);
            }
            catch (SharedStoreUnavailableException)
            {
                NoteOutage();

                // The store cannot say, and the entry's lease has not ended: it is exactly the exposure a lost REMCAP already is.
                if (entry != null && now < entry.LeaseEndsAt)
                    return entry.Grant;
                throw;
            }
            finally
            {
                if (miss)
                    m_missSlots.Release();
            }

            NoteRecovery();
            if (Volatile.Read(ref m_generations[StripeOf(capabilityId)]) != generation)
            {
                // An ADDCAP or REMCAP for this capability (or one that shares its stripe) finished while the read was in flight: the
                // answer may be older than it, so it is neither installed nor remembered. What the cache holds now is what that call left.
                return m_entries.TryGet(capabilityId, out Entry current) ? current.Grant : null;
            }

            now = m_time.GetTimestamp();
            if (found == null)
            {
                m_entries.Remove(capabilityId);
                if (m_unknownTicks > 0)
                    m_unknown.Update(capabilityId, _ => now + m_unknownTicks);
                return null;
            }

            return Install(capabilityId, found.AgentId, found.SecureSessionId, found.Remaining, now);
        }

        private const int Stripes = 256;

        /// <summary>
        /// Per capability (striped: a hash of its id, 256 counters), how many times this copy has registered or removed it. A read of the
        /// store installs its answer only if the counter did not move while it was in flight, so a REMCAP or a re-registration for
        /// another agent that finishes first is never overwritten by the older answer. Another copy's change is not seen this way; that
        /// is what the cache life bounds.
        /// </summary>
        private readonly int[] m_generations = new int[Stripes];

        private static int StripeOf(UUID capabilityId)
        {
            return (capabilityId.GetHashCode() & 0x7fffffff) % Stripes;
        }

        /// <summary>Takes a slot for a miss read: false (and no slot held) when too many are in flight or too many started this second.</summary>
        private bool TryEnterMiss()
        {
            long now = m_time.GetTimestamp();
            lock (m_missLock)
            {
                if (now - m_missWindowStart >= m_time.TimestampFrequency)
                {
                    m_missWindowStart = now;
                    m_missesInWindow = 0;
                }

                if (m_missesInWindow >= m_maxMissesPerSecond)
                    return false;
                if (!m_missSlots.Wait(0))
                    return false;
                m_missesInWindow++;
                return true;
            }
        }

        private CapabilityGrant Install(UUID capabilityId, UUID agentId, UUID secureSessionId, TimeSpan remaining, long now)
        {
            // Never longer than a lease: a store that reports more (a planted key, a lease changed since) does not lengthen how long this
            // copy serves from the cache while the store is away.
            if (remaining > m_lease)
                remaining = m_lease;
            if (remaining < TimeSpan.Zero)
                remaining = TimeSpan.Zero;
            long leaseEnds = now + ToTicks(remaining);
            return m_entries.Update(capabilityId, existing =>
            {
                // The soft state carries over only for the same agent and session; the lock makes two refreshes at once agree on one grant.
                bool same = existing != null && existing.Grant.AgentId == agentId && existing.Grant.SecureSessionId == secureSessionId;
                CapabilityGrant grant = same ? existing.Grant : new CapabilityGrant(capabilityId, agentId, secureSessionId, null);
                return new Entry { Grant = grant, FetchedAt = now, LeaseEndsAt = leaseEnds };
            }).Grant;
        }

        /// <summary>
        /// Forgets what this copy holds whose lease has ended (and unknown capabilities whose second is up), and, with the memory
        /// store, the registrations whose lease has ended. Returns how many registrations the memory store forgot.
        /// </summary>
        public int Sweep()
        {
            long now = m_time.GetTimestamp();
            m_entries.RemoveWhere(entry => entry.LeaseEndsAt <= now);
            m_unknown.RemoveWhere(until => until <= now);
            return (m_store as MemoryRegistrationStore)?.Sweep() ?? 0;
        }

        private void NoteOutage()
        {
            Interlocked.Increment(ref m_affected);
            if (Interlocked.CompareExchange(ref m_inOutage, 1, 0) == 0)
            {
                m_log.Warn("[INVENTORY SERVER]: The shared store cannot be reached. Capabilities this copy has read are served until their leases would have ended; "
                    + "any other gets 503 with Retry-After 5, and ADDCAP and REMCAP get 503 (the regions' next renewals repair what was missed). Health is not affected.");
            }
        }

        private void NoteRecovery()
        {
            if (Volatile.Read(ref m_inOutage) == 0)
                return;
            if (Interlocked.CompareExchange(ref m_inOutage, 0, 1) == 1)
                m_log.InfoFormat("[INVENTORY SERVER]: The shared store answers again ({0} operations were affected).", Interlocked.Exchange(ref m_affected, 0));
        }
    }

    /// <summary>This copy is already reading as many unknown capabilities as it allows: the caller is told to try again, and the store was not asked.</summary>
    public sealed class RegistryBusyException : Exception
    {
        public RegistryBusyException()
            : base("This copy is busy reading capabilities it has not seen.")
        {
        }
    }

    /// <summary>The answer while the shared store cannot be reached (decision 6.5): 503, and the viewer's background fetch retries.</summary>
    internal static class StoreOutage
    {
        /// <summary>503 with Retry-After 1: the copy is limiting reads of capabilities it has not seen.</summary>
        public static Microsoft.AspNetCore.Http.IResult Busy(Microsoft.AspNetCore.Http.HttpContext context)
        {
            context.Response.Headers.RetryAfter = "1";
            return Microsoft.AspNetCore.Http.Results.StatusCode(Microsoft.AspNetCore.Http.StatusCodes.Status503ServiceUnavailable);
        }

        /// <summary>The seconds a caller is asked to wait (the same as a MySQL outage, inventory/0002 point 11).</summary>
        public const int RetryAfterSeconds = 5;

        public static Microsoft.AspNetCore.Http.IResult Unavailable(Microsoft.AspNetCore.Http.HttpContext context)
        {
            context.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Microsoft.AspNetCore.Http.Results.StatusCode(Microsoft.AspNetCore.Http.StatusCodes.Status503ServiceUnavailable);
        }
    }
}
