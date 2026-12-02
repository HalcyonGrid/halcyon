using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using LibreMetaverse;

namespace Halcyon.InventoryServer
{
    /// <summary>
    /// The registrations in this process: what a single copy of the service with no shared store uses (ADR 0034). Lazy expiry
    /// (an expired registration is not found and is forgotten when asked for) and a sweep.
    /// </summary>
    public sealed class MemoryRegistrationStore : IRegistrationStore
    {
        private sealed class Row
        {
            public Row(UUID agent, UUID session, DateTimeOffset expires)
            {
                Agent = agent;
                Session = session;
                Expires = expires;
            }

            public UUID Agent { get; }

            public UUID Session { get; }

            public DateTimeOffset Expires { get; }
        }

        private readonly ConcurrentDictionary<UUID, Row> m_rows = new ConcurrentDictionary<UUID, Row>();
        private readonly TimeProvider m_time;

        public MemoryRegistrationStore(TimeProvider time = null)
        {
            m_time = time ?? TimeProvider.System;
        }

        /// <summary>The registrations held, expired ones not yet swept included.</summary>
        public int Count
        {
            get { return m_rows.Count; }
        }

        public Task SetAsync(UUID capabilityId, UUID agentId, UUID secureSessionId, TimeSpan lease)
        {
            m_rows[capabilityId] = new Row(agentId, secureSessionId, m_time.GetUtcNow() + lease);
            return Task.CompletedTask;
        }

        public Task<StoredRegistration> GetAsync(UUID capabilityId)
        {
            if (!m_rows.TryGetValue(capabilityId, out Row row))
                return Task.FromResult<StoredRegistration>(null);

            DateTimeOffset now = m_time.GetUtcNow();
            if (row.Expires <= now)
            {
                // Removed only if it is still the same row: a renewal that raced this keeps its own.
                ((ICollection<KeyValuePair<UUID, Row>>)m_rows).Remove(new KeyValuePair<UUID, Row>(capabilityId, row));
                return Task.FromResult<StoredRegistration>(null);
            }

            return Task.FromResult(new StoredRegistration(row.Agent, row.Session, row.Expires - now));
        }

        public Task RemoveAsync(UUID capabilityId)
        {
            m_rows.TryRemove(capabilityId, out _);
            return Task.CompletedTask;
        }

        /// <summary>Forgets every registration whose lease has ended. Returns how many.</summary>
        public int Sweep()
        {
            DateTimeOffset now = m_time.GetUtcNow();
            int removed = 0;
            foreach (KeyValuePair<UUID, Row> pair in m_rows)
            {
                if (pair.Value.Expires <= now && ((ICollection<KeyValuePair<UUID, Row>>)m_rows).Remove(pair))
                    removed++;
            }
            return removed;
        }
    }
}
