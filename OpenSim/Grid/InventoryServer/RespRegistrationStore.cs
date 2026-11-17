using System;
using System.Threading.Tasks;
using Halcyon.SharedStore;
using LibreMetaverse;

namespace Halcyon.InventoryServer
{
    /// <summary>
    /// The registrations in the grid's shared store (ADR 0034): <c>halcyon:invreg:&lt;capability id&gt;</c>, the value
    /// <c>&lt;agent id&gt;:&lt;secure session id&gt;</c>, written with the lease as the key's lifetime.
    /// </summary>
    public sealed class RespRegistrationStore : IRegistrationStore
    {
        public RespRegistrationStore(SharedStoreConnection connection)
        {
            throw new NotImplementedException();
        }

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
    }
}
