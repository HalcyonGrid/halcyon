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
using System.Collections.Concurrent;
using LibreMetaverse;

namespace Halcyon.InventoryServer
{
    /// <summary>A live capability: whose it is, and what the service keeps for it while it lives.</summary>
    public sealed class CapabilityGrant
    {
        public UUID CapabilityId { get; }

        /// <summary>The agent every request on this capability acts as (ADR inventory/0002 point 5).</summary>
        public UUID AgentId { get; }

        /// <summary>The agent's secure session, for the asset ID of an item update that carries an upload (point 9).</summary>
        public UUID SecureSessionId { get; }

        /// <summary>The soft state of the moved fetch capabilities (their failure counts), kept as long as the capability.</summary>
        public FetchFailures Failures { get; }

        /// <summary>At most two fetches of one capability run at once, as the region's per-agent pool of two threads did.</summary>
        public System.Threading.SemaphoreSlim FetchSlots { get; }

        internal DateTime ExpiresUtc { get; }

        /// <param name="renewed">The grant this renews, whose state it carries on; null for a new one.</param>
        internal CapabilityGrant(UUID capabilityId, UUID agentId, UUID secureSessionId, DateTime expiresUtc, CapabilityGrant renewed)
        {
            CapabilityId = capabilityId;
            AgentId = agentId;
            SecureSessionId = secureSessionId;
            ExpiresUtc = expiresUtc;
            Failures = renewed != null ? renewed.Failures : new FetchFailures();
            FetchSlots = renewed != null ? renewed.FetchSlots : new System.Threading.SemaphoreSlim(2, 2);
        }
    }

    /// <summary>
    /// The capabilities the regions registered, in memory: the service's only state (ADR inventory/0002 point 6). A
    /// registration lives for a lease from its last ADDCAP; the regions renew theirs every minute, so a restarted service is
    /// rebuilt within one renewal and a crashed region's capabilities end within one lease. An unknown or expired
    /// capability is not found.
    /// </summary>
    public sealed class CapabilityRegistry
    {
        private readonly ConcurrentDictionary<UUID, CapabilityGrant> m_grants = new ConcurrentDictionary<UUID, CapabilityGrant>();
        private readonly TimeSpan m_lease;
        private readonly Func<DateTime> m_clock;

        public CapabilityRegistry(TimeSpan lease, Func<DateTime> clock = null)
        {
            m_lease = lease;
            m_clock = clock ?? (() => DateTime.UtcNow);
        }

        public int Count { get { return m_grants.Count; } }

        // ----- the registry over a store (ADR 0034): stubs until the change that makes it the registry ----------------------

        public CapabilityRegistry(IRegistrationStore store, TimeSpan lease, TimeSpan cacheFor, TimeProvider time = null)
        {
            throw new NotImplementedException();
        }

        public System.Threading.Tasks.Task AddAsync(UUID capabilityId, UUID agentId, UUID secureSessionId)
        {
            throw new NotImplementedException();
        }

        public System.Threading.Tasks.Task RemoveAsync(UUID capabilityId)
        {
            throw new NotImplementedException();
        }

        public System.Threading.Tasks.Task<CapabilityGrant> FindAsync(UUID capabilityId)
        {
            throw new NotImplementedException();
        }

        public const int MaxCached = 20000;

        public const int MaxUnknown = 2000;

        public int CachedCount { get { throw new NotImplementedException(); } }

        public int UnknownCount { get { throw new NotImplementedException(); } }

        /// <summary>
        /// Registers a capability for an agent, or renews it. A renewal for the same agent and session keeps the
        /// capability's state; one that names another agent or session replaces it.
        /// </summary>
        public void Add(UUID capabilityId, UUID agentId, UUID secureSessionId)
        {
            DateTime expires = m_clock() + m_lease;
            m_grants.AddOrUpdate(capabilityId,
                id => new CapabilityGrant(id, agentId, secureSessionId, expires, null),
                (id, existing) =>
                {
                    // A new object either way, so an expiry check that races a renewal removes only the grant it saw.
                    bool same = existing.AgentId == agentId && existing.SecureSessionId == secureSessionId;
                    return new CapabilityGrant(id, agentId, secureSessionId, expires, same ? existing : null);
                });
        }

        /// <summary>Removes a capability. Removing one that is not registered does nothing.</summary>
        public void Remove(UUID capabilityId)
        {
            CapabilityGrant removed;
            m_grants.TryRemove(capabilityId, out removed);
        }

        /// <summary>The live grant for a capability; false for one that is unknown or whose lease has ended.</summary>
        public bool TryGet(UUID capabilityId, out CapabilityGrant grant)
        {
            if (!m_grants.TryGetValue(capabilityId, out grant))
                return false;

            if (grant.ExpiresUtc <= m_clock())
            {
                // Removed only if it is still the same grant: a renewal that raced this keeps it.
                ((System.Collections.Generic.ICollection<System.Collections.Generic.KeyValuePair<UUID, CapabilityGrant>>)m_grants)
                    .Remove(new System.Collections.Generic.KeyValuePair<UUID, CapabilityGrant>(capabilityId, grant));
                grant = null;
                return false;
            }

            return true;
        }

        /// <summary>Forgets every registration whose lease has ended. Returns how many.</summary>
        public int Sweep()
        {
            DateTime now = m_clock();
            int removed = 0;
            foreach (var pair in m_grants)
            {
                if (pair.Value.ExpiresUtc <= now
                    && ((System.Collections.Generic.ICollection<System.Collections.Generic.KeyValuePair<UUID, CapabilityGrant>>)m_grants).Remove(pair))
                {
                    removed++;
                }
            }
            return removed;
        }
    }
}
