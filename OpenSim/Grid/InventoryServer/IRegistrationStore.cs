using System;
using System.Threading.Tasks;
using LibreMetaverse;

namespace Halcyon.InventoryServer
{
    /// <summary>What a store holds for a capability: whose it is, and the lifetime it has left.</summary>
    public sealed class StoredRegistration
    {
        public StoredRegistration(UUID agentId, UUID secureSessionId, TimeSpan remaining)
        {
            AgentId = agentId;
            SecureSessionId = secureSessionId;
            Remaining = remaining;
        }

        public UUID AgentId { get; }

        /// <summary>The agent's secure session: a credential-grade value, never logged.</summary>
        public UUID SecureSessionId { get; }

        /// <summary>How long the store will keep the registration without a renewal.</summary>
        public TimeSpan Remaining { get; }
    }

    /// <summary>
    /// Where the capabilities the regions registered are kept (ADR 0034, ADR inventory/0003 as amended): in the process
    /// (<see cref="MemoryRegistrationStore"/>, one copy of the service and no shared store) or in the grid's shared store
    /// (<see cref="RespRegistrationStore"/>), so that any copy can answer any viewer. A registration lives for a lease from
    /// its last <see cref="SetAsync"/>. Two implementations, so an interface (AGENTS.md rule 2). Every method may throw
    /// <see cref="Halcyon.SharedStore.SharedStoreUnavailableException"/> (the memory store never does).
    /// </summary>
    public interface IRegistrationStore
    {
        /// <summary>Registers a capability for an agent and session, or renews it; a renewal for another agent or session replaces it.</summary>
        Task SetAsync(UUID capabilityId, UUID agentId, UUID secureSessionId, TimeSpan lease);

        /// <summary>The registration, or null when the capability is unknown, was removed or its lease has ended.</summary>
        Task<StoredRegistration> GetAsync(UUID capabilityId);

        /// <summary>Removes a registration. Removing one that is not there does nothing.</summary>
        Task RemoveAsync(UUID capabilityId);
    }
}
