using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.SharedStore;
using log4net;
using OpenSim.Framework.Servers;
using StackExchange.Redis;

namespace OpenSim.Grid.UserServer.Modules
{
    /// <summary>
    /// The registry in this process's memory: one copy of the user server, no shared store. A registration has the same lease as in the shared store (a messaging server renews
    /// every minute), so a server that has stopped is forgotten here too, where before it was called at every notice for as long as the process lived.
    /// </summary>
    public sealed class MemoryMessageServerStore : IMessageServerStore
    {
        private readonly TimeProvider m_time;
        private readonly object m_lock = new object();
        private readonly Dictionary<string, (MessageServerInfo Server, long EndsAt)> m_servers = new Dictionary<string, (MessageServerInfo, long)>(StringComparer.Ordinal);

        public MemoryMessageServerStore(TimeProvider time = null)
        {
            m_time = time ?? TimeProvider.System;
        }

        public void Put(MessageServerInfo server, TimeSpan lease)
        {
            long endsAt = m_time.GetTimestamp() + (long)(lease.TotalSeconds * m_time.TimestampFrequency);
            lock (m_lock)
                m_servers[server.URI] = (Copy(server), endsAt);
        }

        public void Remove(string uri)
        {
            lock (m_lock)
                m_servers.Remove(uri);
        }

        public IReadOnlyList<MessageServerInfo> ListLive()
        {
            long now = m_time.GetTimestamp();
            lock (m_lock)
            {
                foreach (string ended in m_servers.Where(s => s.Value.EndsAt <= now).Select(s => s.Key).ToList())
                    m_servers.Remove(ended);

                // Oldest lease first, as the shared store's index is ordered, so both stores cut an over-long list in the same place.
                return m_servers.Values.OrderBy(s => s.EndsAt).Take(MessageServerRules.MaxServers).Select(s => Copy(s.Server)).ToList();
            }
        }

        /// <summary>Forgets every server, as a store that restarted empty does.</summary>
        public void Clear()
        {
            lock (m_lock)
                m_servers.Clear();
        }

        private static MessageServerInfo Copy(MessageServerInfo server)
        {
            return new MessageServerInfo { URI = server.URI, sendkey = server.sendkey, recvkey = server.recvkey };
        }
    }

    /// <summary>
    /// The registry in the grid's shared store (ADR 0034). One key per messaging server, <c>halcyon:msgsrv:&lt;first 32 hex digits of the SHA-256 of its address&gt;</c>, holds the
    /// address and the two keys as JSON with the lease as its lifetime; the index <c>halcyon:msgsrvidx:0</c>, a sorted set of those ids scored by the end of the lease on the store's
    /// own clock, lets a copy list them without scanning a keyspace that also holds every token and every logged-in agent's capability. A write is one transaction (the key, the
    /// index entry, the pruning of ended entries), so a copy never sees one without the other for longer than a transaction. The values are credentials (the keys): they are
    /// never logged, and what the store returns is parsed strictly: an entry that is not a registration is skipped and nothing of it is quoted.
    ///
    /// The methods block on the store's tasks: every caller is a thread of the user server (the notice thread, an HTTP handler), none runs on a synchronization context.
    /// </summary>
    public sealed class RespMessageServerStore : IMessageServerStore
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The command families it uses beyond strings: the index (sorted sets) and the write (a transaction).</summary>
        public const SharedStoreFeatures RequiredFeatures = SharedStoreFeatures.SortedSets | SharedStoreFeatures.Transactions;

        private readonly SharedStoreConnection m_store;
        private readonly RedisKey m_index = SharedKeys.MessageServerIndex.Key("0");

        public RespMessageServerStore(SharedStoreConnection store)
        {
            m_store = store ?? throw new ArgumentNullException(nameof(store));
        }

        public void Put(MessageServerInfo server, TimeSpan lease)
        {
            string problem = MessageServerRules.Check(server);
            if (problem != null)
                throw new ArgumentException("The registration is not acceptable: " + problem + ".", nameof(server));
            SharedKeys.CheckTtl(lease);
            string json = JsonSerializer.Serialize(new Entry { uri = server.URI, sendkey = server.sendkey, recvkey = server.recvkey });
            SharedKeys.CheckValue(json, SharedKeys.MessageServerMaxValueBytes);
            string id = MessageServerRules.IdOf(server.URI);

            PutAsync(SharedKeys.MessageServer.Key(id), id, json, lease).GetAwaiter().GetResult();
        }

        private async Task PutAsync(RedisKey key, string id, string json, TimeSpan lease)
        {
            // Every time is the store's: a copy whose own clock is off leases for the right time.
            DateTimeOffset now = await m_store.ServerNowAsync();
            double nowMs = now.ToUnixTimeMilliseconds();
            await m_store.Guard(async () =>
            {
                ITransaction transaction = m_store.Database.CreateTransaction();
                _ = transaction.StringSetAsync(key, json, lease);
                _ = transaction.SortedSetAddAsync(m_index, id, nowMs + lease.TotalMilliseconds);
                _ = transaction.SortedSetRemoveRangeByScoreAsync(m_index, double.NegativeInfinity, nowMs);
                _ = transaction.KeyExpireAsync(m_index, lease + lease);
                if (!await transaction.ExecuteAsync())
                    throw new RedisException("The registration transaction did not run.");
            });
        }

        public void Remove(string uri)
        {
            string id = MessageServerRules.IdOf(uri);
            RedisKey key = SharedKeys.MessageServer.Key(id);
            m_store.Guard(async () =>
            {
                ITransaction transaction = m_store.Database.CreateTransaction();
                _ = transaction.KeyDeleteAsync(key);
                _ = transaction.SortedSetRemoveAsync(m_index, id);
                if (!await transaction.ExecuteAsync())
                    throw new RedisException("The deregistration transaction did not run.");
            }).GetAwaiter().GetResult();
        }

        public IReadOnlyList<MessageServerInfo> ListLive()
        {
            return ListAsync().GetAwaiter().GetResult();
        }

        private async Task<IReadOnlyList<MessageServerInfo>> ListAsync()
        {
            DateTimeOffset now = await m_store.ServerNowAsync();
            double nowMs = now.ToUnixTimeMilliseconds();
            return await m_store.Guard(async () =>
            {
                IDatabase db = m_store.Database;
                // An ended lease is not listed (the start is exclusive), and is pruned here as well as at every write.
                await db.SortedSetRemoveRangeByScoreAsync(m_index, double.NegativeInfinity, nowMs);
                RedisValue[] members = await db.SortedSetRangeByScoreAsync(m_index, nowMs, double.PositiveInfinity, Exclude.Start, Order.Ascending, 0, MessageServerRules.MaxServers);

                List<RedisKey> keys = new List<RedisKey>();
                foreach (RedisValue member in members)
                {
                    string id = member.ToString();
                    // An index entry that is not an id this registry would write (planted by hand) names no key.
                    if (id.Length == 32 && IsHex(id))
                        keys.Add(SharedKeys.MessageServer.Key(id));
                }

                List<MessageServerInfo> servers = new List<MessageServerInfo>();
                if (keys.Count == 0)
                    return (IReadOnlyList<MessageServerInfo>)servers;

                RedisValue[] values = await db.StringGetAsync(keys.ToArray());
                int unreadable = 0;
                foreach (RedisValue value in values)
                {
                    if (value.IsNull)
                        continue;
                    MessageServerInfo server = Parse(value.ToString());
                    if (server == null)
                        unreadable++;
                    else
                        servers.Add(server);
                }

                if (unreadable > 0)
                    m_log.DebugFormat("[MSGCONNECTOR]: {0} entries of the registry of message servers are not registrations and were skipped.", unreadable);
                return (IReadOnlyList<MessageServerInfo>)servers;
            });
        }

        /// <summary>A registration, or null when the text is anything else (strict: three string members, and what the registry would accept).</summary>
        private static MessageServerInfo Parse(string json)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(json);
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("uri", out JsonElement uri) || uri.ValueKind != JsonValueKind.String
                    || !root.TryGetProperty("sendkey", out JsonElement send) || send.ValueKind != JsonValueKind.String
                    || !root.TryGetProperty("recvkey", out JsonElement recv) || recv.ValueKind != JsonValueKind.String)
                    return null;

                MessageServerInfo server = new MessageServerInfo { URI = uri.GetString(), sendkey = send.GetString(), recvkey = recv.GetString() };
                return MessageServerRules.Check(server) == null ? server : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static bool IsHex(string text)
        {
            foreach (char c in text)
            {
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                    return false;
            }
            return true;
        }

        private sealed class Entry
        {
            public string uri { get; set; }
            public string sendkey { get; set; }
            public string recvkey { get; set; }
        }
    }
}
