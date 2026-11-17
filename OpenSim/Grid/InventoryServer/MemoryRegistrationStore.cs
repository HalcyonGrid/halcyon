using System;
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
        public MemoryRegistrationStore(TimeProvider time = null)
        {
            throw new NotImplementedException();
        }

        /// <summary>The registrations held, expired ones not yet swept included.</summary>
        public int Count { get { throw new NotImplementedException(); } }

        public Task SetAsync(UUID capabilityId, UUID agentId, UUID secureSessionId, TimeSpan lease)
        {
            throw new NotImplementedException();
        }

        public Task<StoredRegistration> GetAsync(UUID capabilityId)
        {
            throw new NotImplementedException();
        }

        public Task RemoveAsync(UUID capabilityId)
        {
            throw new NotImplementedException();
        }

        /// <summary>Forgets every registration whose lease has ended. Returns how many.</summary>
        public int Sweep()
        {
            throw new NotImplementedException();
        }
    }
}
