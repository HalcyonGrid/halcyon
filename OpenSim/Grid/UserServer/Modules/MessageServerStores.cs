using System;
using System.Collections.Generic;
using Halcyon.SharedStore;
using OpenSim.Framework.Servers;

namespace OpenSim.Grid.UserServer.Modules
{
    /// <summary>The registry in this process's memory: one copy of the user server, no shared store.</summary>
    public sealed class MemoryMessageServerStore : IMessageServerStore
    {
        public MemoryMessageServerStore(TimeProvider time = null)
        {
            throw new NotImplementedException();
        }

        public void Put(MessageServerInfo server, TimeSpan lease)
        {
            throw new NotImplementedException();
        }

        public void Remove(string uri)
        {
            throw new NotImplementedException();
        }

        public IReadOnlyList<MessageServerInfo> ListLive()
        {
            throw new NotImplementedException();
        }

        /// <summary>Forgets every server, as a store that restarted empty does.</summary>
        public void Clear()
        {
            throw new NotImplementedException();
        }
    }

    /// <summary>The registry in the grid's shared store (ADR 0034): <c>halcyon:msgsrv:&lt;id&gt;</c> and its index.</summary>
    public sealed class RespMessageServerStore : IMessageServerStore
    {
        public const SharedStoreFeatures RequiredFeatures = SharedStoreFeatures.SortedSets | SharedStoreFeatures.Transactions;

        public RespMessageServerStore(SharedStoreConnection store)
        {
            throw new NotImplementedException();
        }

        public void Put(MessageServerInfo server, TimeSpan lease)
        {
            throw new NotImplementedException();
        }

        public void Remove(string uri)
        {
            throw new NotImplementedException();
        }

        public IReadOnlyList<MessageServerInfo> ListLive()
        {
            throw new NotImplementedException();
        }
    }
}
