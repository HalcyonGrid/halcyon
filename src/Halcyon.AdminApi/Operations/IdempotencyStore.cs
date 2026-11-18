using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.SharedStore;
using StackExchange.Redis;

namespace Halcyon.AdminApi.Operations
{
    /// <summary>
    /// What is recorded for an idempotency key (ADR 0037 decision 9): the hash of the body it was first used with, and either "being served" or the
    /// answer given (status, JSON body, <c>Location</c>), so a repeat gets the same answer, the same job id included.
    /// </summary>
    public sealed record IdempotencyRecord(string BodyHash, bool Done, int Status, string Body, string Location);

    /// <summary>
    /// Where the answers of operations are recorded for <see cref="Lifetime"/> (24 hours). Two implementations with the same semantics, as ADR 0019 point 4
    /// asks of every piece of shared state: <see cref="MemoryIdempotencyStore"/> for one process (and the memory token store) and
    /// <see cref="RespIdempotencyStore"/> on the grid's shared store, so any copy of an API-hosting service sees a key. The key is the hex SHA-256 of the
    /// administrator's id, the route and the client's key, built by <see cref="AdminOperations"/>: nothing here sees a name, a token or a body.
    /// </summary>
    public interface IIdempotencyStore : IDisposable
    {
        /// <summary>How long an answer is kept.</summary>
        public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

        /// <summary>How long a key stays "being served" if its request never completes or releases it (a crash).</summary>
        public static readonly TimeSpan PendingLifetime = TimeSpan.FromSeconds(60);

        /// <summary>
        /// Reserves <paramref name="key"/> for a request about to be served (<c>SET NX PX</c>): null when the caller now owns it, otherwise the record
        /// already there (still being served, or answered). Throws <see cref="SharedStoreUnavailableException"/> when a shared store cannot be reached.
        /// </summary>
        Task<IdempotencyRecord> TryReserveAsync(string key, string bodyHash);

        /// <summary>Records the answer of the request that holds the reservation, for <see cref="Lifetime"/>.</summary>
        Task CompleteAsync(string key, string bodyHash, int status, string body, string location);

        /// <summary>Frees a reservation whose request did not produce an answer worth keeping (a refusal, a failure): the client may retry with the same key.</summary>
        Task ReleaseAsync(string key);
    }

    /// <summary>
    /// The memory store is full of requests that are being served: nothing can be evicted to make room. The operation is refused (<c>503</c>) and nothing was done; the caller retries.
    /// </summary>
    public sealed class IdempotencyStoreFullException : Exception
    {
        public IdempotencyStoreFullException()
            : base("The idempotency records of this process are full of requests in progress.")
        {
        }
    }

    /// <summary>
    /// Records in this process's memory: for the memory token store, which is single-process by definition (ADR 0019 point 4). Bounded: past <see cref="DefaultMaxEntries"/> the
    /// expired records go first, then the oldest answered one; a request in progress is never evicted, and with only those left a new one is refused with
    /// <see cref="IdempotencyStoreFullException"/>.
    /// </summary>
    public sealed class MemoryIdempotencyStore : IIdempotencyStore
    {
        public const int DefaultMaxEntries = 100_000;

        private readonly int m_maxEntries;
        private readonly TimeProvider m_clock;
        private readonly object m_lock = new object();
        private readonly Dictionary<string, (IdempotencyRecord Record, DateTimeOffset Expires)> m_records = new Dictionary<string, (IdempotencyRecord, DateTimeOffset)>(StringComparer.Ordinal);

        public MemoryIdempotencyStore(TimeProvider clock = null, int maxEntries = DefaultMaxEntries)
        {
            if (maxEntries < 1)
                throw new ArgumentOutOfRangeException(nameof(maxEntries));
            m_clock = clock ?? TimeProvider.System;
            m_maxEntries = maxEntries;
        }

        public Task<IdempotencyRecord> TryReserveAsync(string key, string bodyHash)
        {
            lock (m_lock)
            {
                DateTimeOffset now = m_clock.GetUtcNow();
                if (m_records.TryGetValue(key, out var existing) && existing.Expires > now)
                    return Task.FromResult(existing.Record);

                if (m_records.Count >= m_maxEntries)
                {
                    foreach (string old in m_records.Where(r => r.Value.Expires <= now).Select(r => r.Key).ToList())
                        m_records.Remove(old);
                }

                if (m_records.Count >= m_maxEntries)
                {
                    // The oldest answered record goes (it is the one a retry is least likely to still send); one in progress is a request being served and never does.
                    string oldest = m_records.Where(r => r.Value.Record.Done).OrderBy(r => r.Value.Expires).Select(r => r.Key).FirstOrDefault();
                    if (oldest == null)
                        throw new IdempotencyStoreFullException();
                    m_records.Remove(oldest);
                }

                m_records[key] = (new IdempotencyRecord(bodyHash, false, 0, null, null), now + IIdempotencyStore.PendingLifetime);
                return Task.FromResult<IdempotencyRecord>(null);
            }
        }

        public Task CompleteAsync(string key, string bodyHash, int status, string body, string location)
        {
            lock (m_lock)
                m_records[key] = (new IdempotencyRecord(bodyHash, true, status, body, location), m_clock.GetUtcNow() + IIdempotencyStore.Lifetime);
            return Task.CompletedTask;
        }

        public Task ReleaseAsync(string key)
        {
            lock (m_lock)
                m_records.Remove(key);
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// Records on the grid's shared store (Valkey, Garnet): <c>SET key json NX PX ttl</c> reserves (hypothesis H7: plain commands only, so both servers
    /// work in their default configuration), a plain <c>SET ... PX</c> records the answer, <c>DEL</c> frees a reservation. The key lives in
    /// <see cref="SharedKeys.AdminIdempotency"/>.
    /// </summary>
    public sealed class RespIdempotencyStore : IIdempotencyStore
    {
        private static readonly JsonSerializerOptions s_json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        private readonly SharedStoreConnection m_shared;

        /// <param name="connection">The process's connection, opened with at least <see cref="SharedStoreFeatures.Counters"/> (<c>SET NX PX</c>). The store does not dispose it.</param>
        public RespIdempotencyStore(SharedStoreConnection connection)
        {
            m_shared = connection ?? throw new ArgumentNullException(nameof(connection));
        }

        public async Task<IdempotencyRecord> TryReserveAsync(string key, string bodyHash)
        {
            RedisKey redisKey = SharedKeys.AdminIdempotency.Key(key);
            string pending = JsonSerializer.Serialize(new IdempotencyRecord(bodyHash, false, 0, null, null), s_json);
            if (await m_shared.SetAsync(redisKey, pending, IIdempotencyStore.PendingLifetime, when: When.NotExists))
                return null;

            string existing = await m_shared.GetAsync(redisKey);
            if (existing == null)
            {
                // It lapsed or was freed between the two commands: reserve again (once; a second loss is the other request's).
                if (await m_shared.SetAsync(redisKey, pending, IIdempotencyStore.PendingLifetime, when: When.NotExists))
                    return null;
                existing = await m_shared.GetAsync(redisKey);
            }

            IdempotencyRecord record = null;
            try
            {
                record = existing == null ? null : JsonSerializer.Deserialize<IdempotencyRecord>(existing, s_json);
            }
            catch (JsonException)
            {
            }

            // Something that is not ours under the key: treat it as being served, so nothing runs on its word.
            return record ?? new IdempotencyRecord(bodyHash, false, 0, null, null);
        }

        public Task CompleteAsync(string key, string bodyHash, int status, string body, string location)
        {
            string json = JsonSerializer.Serialize(new IdempotencyRecord(bodyHash, true, status, body, location), s_json);
            return m_shared.SetAsync(SharedKeys.AdminIdempotency.Key(key), json, IIdempotencyStore.Lifetime);
        }

        public Task ReleaseAsync(string key)
        {
            return m_shared.DeleteAsync(SharedKeys.AdminIdempotency.Key(key));
        }

        public void Dispose()
        {
        }
    }
}
