using System;
using System.Globalization;
using System.Threading.Tasks;
using Halcyon.SharedStore;
using LibreMetaverse;

namespace Halcyon.InventoryServer
{
    /// <summary>
    /// The registrations in the grid's shared store (ADR 0034): <c>halcyon:invreg:&lt;capability id&gt;</c>, the value
    /// <c>&lt;agent id&gt;:&lt;secure session id&gt;</c> (both UUIDs in their "D" form), written with <c>SET key value PX &lt;lease&gt;</c>
    /// and removed with <c>DEL</c>. The lease is the key's lifetime, which the store counts, so no clock of this process is
    /// involved. The secure session id is a credential-grade value: it is never logged, and the store must be protected as the
    /// admin API's tokens are (a password or an ACL user, and TLS across hosts: docs/configuration.md).
    /// </summary>
    public sealed class RespRegistrationStore : IRegistrationStore
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The largest a registration is: two UUIDs and a colon, with room to spare.</summary>
        public const int MaxValueBytes = 256;

        private readonly SharedStoreConnection m_connection;

        public RespRegistrationStore(SharedStoreConnection connection)
        {
            m_connection = connection ?? throw new ArgumentNullException(nameof(connection));
        }

        /// <exception cref="SharedStoreUnavailableException">The store cannot be reached.</exception>
        public Task SetAsync(UUID capabilityId, UUID agentId, UUID secureSessionId, TimeSpan lease)
        {
            string value = agentId.ToString() + ":" + secureSessionId.ToString();
            return m_connection.SetAsync(SharedKeys.Registration.Key(capabilityId.Guid), value, lease, MaxValueBytes);
        }

        /// <exception cref="SharedStoreUnavailableException">The store cannot be reached.</exception>
        public async Task<StoredRegistration> GetAsync(UUID capabilityId)
        {
            (string value, TimeSpan? ttl) = await m_connection.GetWithTtlAsync(SharedKeys.Registration.Key(capabilityId.Guid));
            if (value == null)
                return null;

            // A registration always has a lifetime. None reads the same as a key that expired between the GET and the PTTL, which is
            // common at a lease's end, so it is a miss and not worth a warning.
            if (ttl == null)
                return null;

            if (!TryParse(value, out UUID agent, out UUID session))
            {
                // Never the value (it holds a secure session id) and never the capability id.
                m_log.Warn("[INVENTORY SERVER]: A key in the shared store's registration namespace holds something this service did not write; it is treated as not registered.");
                return null;
            }

            return new StoredRegistration(agent, session, ttl.Value);
        }

        /// <exception cref="SharedStoreUnavailableException">The store cannot be reached.</exception>
        public async Task RemoveAsync(UUID capabilityId)
        {
            await m_connection.DeleteAsync(SharedKeys.Registration.Key(capabilityId.Guid));
        }

        /// <summary>
        /// Parses <c>&lt;uuid&gt;:&lt;uuid&gt;</c>: exactly 36 characters each, the "D" form. Anything after the second UUID is ignored as long as it
        /// starts with a colon (ADR 0047: every copy of a major reads what any other minor wrote, so a later minor may append
        /// <c>:&lt;anything&gt;</c>; this writer writes only the two UUIDs).
        /// </summary>
        internal static bool TryParse(string value, out UUID agent, out UUID session)
        {
            agent = UUID.Zero;
            session = UUID.Zero;
            if (value == null || value.Length < 73 || value[36] != ':' || (value.Length > 73 && value[73] != ':'))
                return false;

            if (!Guid.TryParseExact(value.AsSpan(0, 36), "D", out Guid a) || !Guid.TryParseExact(value.AsSpan(37, 36), "D", out Guid s))
                return false;

            agent = new UUID(a);
            session = new UUID(s);
            return true;
        }
    }
}
