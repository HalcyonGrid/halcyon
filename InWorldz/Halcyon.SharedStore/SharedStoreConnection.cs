using System;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using StackExchange.Redis;

namespace Halcyon.SharedStore
{
    /// <summary>
    /// A process's one connection to the shared store (ADR 0034), opened once at its composition root, given to every consumer
    /// in the process and disposed with it. Concrete, not an interface: there is one RESP connection (AGENTS.md rule 2); each
    /// consumer has its own memory implementation behind its own interface.
    /// </summary>
    public sealed class SharedStoreConnection : IDisposable
    {
        public static SharedStoreConnection Open(SharedStoreSettings settings, SharedStoreFeatures features = SharedStoreFeatures.None, string clientName = null)
        {
            throw new NotImplementedException();
        }

        /// <summary>Opens the store <c>[SharedStore]</c> names, or returns null (after one log line saying so) when it names none.</summary>
        public static SharedStoreConnection OpenFromConfig(IConfigSource source, SharedStoreFeatures features = SharedStoreFeatures.None, string clientName = null)
        {
            throw new NotImplementedException();
        }

        internal static SharedStoreConnection Open(string connection, SharedStoreFeatures features, TimeProvider localClock, string clientName = null)
        {
            throw new NotImplementedException();
        }

        /// <summary>A connection over a database the caller supplies, for tests of the guard.</summary>
        internal static SharedStoreConnection ForTesting(IDatabase database)
        {
            throw new NotImplementedException();
        }

        /// <summary>The raw database, for a consumer that needs more than the plumbing's methods; every call goes through <see cref="Guard{T}"/>.</summary>
        public IDatabase Database { get { throw new NotImplementedException(); } }

        /// <summary>The server's address, <c>host:port</c>, for logs.</summary>
        public string Server { get { throw new NotImplementedException(); } }

        /// <summary>The connection's own flag: no round trip. For logs and for a service's status output, never for a health endpoint (AGENTS.md rule 10).</summary>
        public bool IsAvailable { get { throw new NotImplementedException(); } }

        /// <summary>The server's clock (<c>TIME</c>), in whole milliseconds.</summary>
        public Task<DateTimeOffset> ServerNowAsync()
        {
            throw new NotImplementedException();
        }

        public Task<T> Guard<T>(Func<Task<T>> operation, CancellationToken caller = default)
        {
            throw new NotImplementedException();
        }

        public Task Guard(Func<Task> operation, CancellationToken caller = default)
        {
            throw new NotImplementedException();
        }

        internal static Task<T> Run<T>(Func<Task<T>> operation, CancellationToken caller = default)
        {
            throw new NotImplementedException();
        }

        /// <summary>Writes a value with a lifetime (<c>SET PX</c>, or <c>SET XX</c> with <paramref name="when"/>).</summary>
        public Task<bool> SetAsync(RedisKey key, string value, TimeSpan ttl, int maxBytes = SharedKeys.DefaultMaxValueBytes, When when = When.Always, CancellationToken caller = default)
        {
            throw new NotImplementedException();
        }

        public Task<string> GetAsync(RedisKey key, CancellationToken caller = default)
        {
            throw new NotImplementedException();
        }

        /// <summary>The value and the lifetime the store has left for it (<c>GET</c> and <c>PTTL</c> in one round trip); a null value when the key is absent.</summary>
        public Task<(string Value, TimeSpan? Ttl)> GetWithTtlAsync(RedisKey key, CancellationToken caller = default)
        {
            throw new NotImplementedException();
        }

        public Task<bool> DeleteAsync(RedisKey key, CancellationToken caller = default)
        {
            throw new NotImplementedException();
        }

        /// <summary>Gives a key an absolute expiry (<c>PEXPIREAT</c>) so its lifetime does not depend on the writer's clock.</summary>
        public Task<bool> ExpireAtAsync(RedisKey key, DateTimeOffset at, CancellationToken caller = default)
        {
            throw new NotImplementedException();
        }

        /// <summary>Counts one on a counter that lives <paramref name="ttlIfNew"/> from its first count; returns the count.</summary>
        public Task<long> IncrementAsync(RedisKey key, TimeSpan ttlIfNew, CancellationToken caller = default)
        {
            throw new NotImplementedException();
        }

        public void Dispose()
        {
            throw new NotImplementedException();
        }
    }
}
