using System;
using System.Collections.Generic;
using OpenSim.Framework.Servers;

namespace OpenSim.Grid.UserServer.Modules
{
    /// <summary>Where the messaging servers that registered with the user server are kept (handoff brief 35 stage 3). Two implementations: this process's memory and the grid's shared store.</summary>
    public interface IMessageServerStore
    {
        /// <summary>Writes or renews one server for <paramref name="lease"/>.</summary>
        /// <exception cref="Halcyon.SharedStore.SharedStoreUnavailableException">The store cannot be reached.</exception>
        void Put(MessageServerInfo server, TimeSpan lease);

        /// <summary>Forgets one server (no error when it is not there).</summary>
        /// <exception cref="Halcyon.SharedStore.SharedStoreUnavailableException">The store cannot be reached.</exception>
        void Remove(string uri);

        /// <summary>Every server whose lease has not ended, at most <see cref="MessageServerRules.MaxServers"/>.</summary>
        /// <exception cref="Halcyon.SharedStore.SharedStoreUnavailableException">The store cannot be reached.</exception>
        IReadOnlyList<MessageServerInfo> ListLive();
    }

    /// <summary>What a registration may hold, in one place for both stores.</summary>
    public static class MessageServerRules
    {
        public const int MaxServers = 64;

        public static string Check(MessageServerInfo server)
        {
            throw new NotImplementedException();
        }

        public static string IdOf(string uri)
        {
            throw new NotImplementedException();
        }
    }

    public enum RegistryOutcome
    {
        Done,
        Invalid,
        Unavailable,
    }

    /// <summary>The list of registered messaging servers a copy of the user server sends its notices to: leases, a short cache over the store, and what happens while the store is away.</summary>
    public sealed class MessageServerRegistry
    {
        public MessageServerRegistry(IMessageServerStore store, TimeSpan lease, TimeSpan cacheFor, TimeProvider time = null)
        {
            throw new NotImplementedException();
        }

        public RegistryOutcome Register(MessageServerInfo server)
        {
            throw new NotImplementedException();
        }

        public RegistryOutcome Deregister(string uri)
        {
            throw new NotImplementedException();
        }

        public IReadOnlyList<MessageServerInfo> Current()
        {
            throw new NotImplementedException();
        }
    }
}
