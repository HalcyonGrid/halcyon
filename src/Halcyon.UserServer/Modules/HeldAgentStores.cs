using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Threading.Tasks;
using Halcyon.SharedStore;
using LibreMetaverse;
using log4net;
using StackExchange.Redis;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>One region on an agent's list of held sessions: the region's handle and the session it holds something of.</summary>
    public readonly struct HeldRegion
    {
        public HeldRegion(ulong handle, UUID session)
        {
            Handle = handle;
            Session = session;
        }

        public ulong Handle { get; }

        public UUID Session { get; }
    }

    /// <summary>The numbers of the list of held sessions (ADR 0048 point 5).</summary>
    public static class HeldAgentRules
    {
        /// <summary>The most a held avatar has left of its 30 s: a region that says more is taken to say this (a bound on what one call can keep).</summary>
        public static readonly TimeSpan MaxTimeLeft = TimeSpan.FromSeconds(30);

        /// <summary>An entry lives for the time left plus this: a region that passed the avatar on keeps a pointer and perhaps a parked circuit for as long.</summary>
        public static readonly TimeSpan ExtraLife = TimeSpan.FromSeconds(30);

        /// <summary>The most an entry can live: the most time left plus the extra life. A store holds a longer lifetime to this, so that the key of the shared store, set to this at every add, never ends before a field of it.</summary>
        public static readonly TimeSpan MaxLifetime = MaxTimeLeft + ExtraLife;

        /// <summary>The most regions one agent's list holds; a call that would add another is not kept (the oldest entry stays: the regions that hold the vehicle's first hops are the ones a login must reach).</summary>
        public const int MaxRegions = 64;

        /// <summary>The longest <c>message</c> of <c>agent_session_ended</c>, in characters; a longer one is cut.</summary>
        public const int MaxMessageCharacters = 256;

        /// <summary>The most bytes of a request to <c>agent_held</c> or <c>agent_session_ended</c> that is read (a few hundred are sent): <c>413</c> over it.</summary>
        public const long RequestBytes = 16 * 1024;
    }

    /// <summary>
    /// The user server's list, for each agent, of the regions that hold something of its session that its viewer is not attached to as a root (ADR 0048 point 5, ADR 0032 and 0034): kept in this process's
    /// memory (<see cref="MemoryHeldAgentStore"/>) when the grid runs one copy of everything and has no store, and in the grid's shared store (<see cref="RespHeldAgentStore"/>) otherwise. Each entry has an expiry.
    /// </summary>
    public interface IHeldAgentStore
    {
        /// <summary>Lists <paramref name="regionHandle"/> for <paramref name="agent"/>'s <paramref name="session"/> for <paramref name="lifetime"/> (at most <see cref="HeldAgentRules.MaxLifetime"/>); a second call for the same region replaces the first.</summary>
        void Add(UUID agent, UUID session, ulong regionHandle, TimeSpan lifetime);

        /// <summary>The regions listed for the agent whose entries have not ended, one entry for each region.</summary>
        IReadOnlyList<HeldRegion> List(UUID agent);

        /// <summary>Takes away every entry of the agent's <paramref name="session"/>; another session's entries stay.</summary>
        void Remove(UUID agent, UUID session);
    }

    /// <summary>The list in this process's memory: one copy of the user server, no shared store.</summary>
    public sealed class MemoryHeldAgentStore : IHeldAgentStore
    {
        private readonly TimeProvider m_time;
        private readonly object m_lock = new object();
        private readonly Dictionary<UUID, Dictionary<ulong, (UUID Session, long EndMs)>> m_agents = new Dictionary<UUID, Dictionary<ulong, (UUID, long)>>();

        /// <summary>How often the whole list is swept for agents whose entries have all lapsed. An agent that is never asked about again (the usual end of a ride that worked) would otherwise stay for as long as the process runs.</summary>
        private static readonly long SweepIntervalMs = (long)HeldAgentRules.MaxLifetime.TotalMilliseconds;

        private long m_nextSweepMs;

        public MemoryHeldAgentStore(TimeProvider time = null)
        {
            m_time = time ?? TimeProvider.System;
            m_nextSweepMs = NowMs() + SweepIntervalMs;
        }

        /// <summary>How many agents the store tracks now, lapsed ones not yet swept included (tests).</summary>
        internal int AgentCount
        {
            get { lock (m_lock) return m_agents.Count; }
        }

        private long NowMs()
        {
            return m_time.GetUtcNow().ToUnixTimeMilliseconds();
        }

        public void Add(UUID agent, UUID session, ulong regionHandle, TimeSpan lifetime)
        {
            if (lifetime > HeldAgentRules.MaxLifetime)
                lifetime = HeldAgentRules.MaxLifetime;
            long now = NowMs();
            lock (m_lock)
            {
                Sweep(now);
                if (!m_agents.TryGetValue(agent, out Dictionary<ulong, (UUID Session, long EndMs)> regions))
                    m_agents[agent] = regions = new Dictionary<ulong, (UUID, long)>();
                Prune(regions, now);
                if (!regions.ContainsKey(regionHandle) && regions.Count >= HeldAgentRules.MaxRegions)
                    return;
                regions[regionHandle] = (session, now + (long)lifetime.TotalMilliseconds);
            }
        }

        public IReadOnlyList<HeldRegion> List(UUID agent)
        {
            long now = NowMs();
            lock (m_lock)
            {
                if (!m_agents.TryGetValue(agent, out Dictionary<ulong, (UUID Session, long EndMs)> regions))
                    return Array.Empty<HeldRegion>();
                Prune(regions, now);
                if (regions.Count == 0)
                {
                    m_agents.Remove(agent);
                    return Array.Empty<HeldRegion>();
                }
                List<HeldRegion> found = new List<HeldRegion>(regions.Count);
                foreach (KeyValuePair<ulong, (UUID Session, long EndMs)> entry in regions)
                    found.Add(new HeldRegion(entry.Key, entry.Value.Session));
                return found;
            }
        }

        public void Remove(UUID agent, UUID session)
        {
            lock (m_lock)
            {
                if (!m_agents.TryGetValue(agent, out Dictionary<ulong, (UUID Session, long EndMs)> regions))
                    return;
                List<ulong> drop = new List<ulong>();
                foreach (KeyValuePair<ulong, (UUID Session, long EndMs)> entry in regions)
                {
                    if (entry.Value.Session == session)
                        drop.Add(entry.Key);
                }
                foreach (ulong handle in drop)
                    regions.Remove(handle);
                if (regions.Count == 0)
                    m_agents.Remove(agent);
            }
        }

        /// <summary>Forgets the agents whose entries have all lapsed, once every <see cref="SweepIntervalMs"/> (called with the lock held, by <see cref="Add"/>). An entry lives for at most that long, so the agents kept are those added within the last two intervals.</summary>
        private void Sweep(long now)
        {
            if (now < m_nextSweepMs)
                return;
            m_nextSweepMs = now + SweepIntervalMs;
            List<UUID> lapsed = null;
            foreach (KeyValuePair<UUID, Dictionary<ulong, (UUID Session, long EndMs)>> agent in m_agents)
            {
                Prune(agent.Value, now);
                if (agent.Value.Count == 0)
                    (lapsed ?? (lapsed = new List<UUID>())).Add(agent.Key);
            }
            if (lapsed != null)
            {
                foreach (UUID agent in lapsed)
                    m_agents.Remove(agent);
            }
        }

        private static void Prune(Dictionary<ulong, (UUID Session, long EndMs)> regions, long now)
        {
            List<ulong> ended = null;
            foreach (KeyValuePair<ulong, (UUID Session, long EndMs)> entry in regions)
            {
                if (entry.Value.EndMs <= now)
                    (ended ?? (ended = new List<ulong>())).Add(entry.Key);
            }
            if (ended != null)
            {
                foreach (ulong handle in ended)
                    regions.Remove(handle);
            }
        }
    }

    /// <summary>
    /// The list in the grid's shared store: <c>halcyon:held:&lt;agent id&gt;</c>, a hash of region handle to <c>&lt;session id&gt;|&lt;end, milliseconds on the store's clock&gt;</c>, the key's lifetime always the most an entry can have (<see cref="HeldAgentRules.MaxLifetime"/>), set at every add.
    /// The methods block on the store's tasks: every caller is a thread of the user server (an HTTP handler), none runs on a synchronization context. An entry that is not one this store would write (planted by hand)
    /// is skipped, and what it says is never quoted.
    /// </summary>
    public sealed class RespHeldAgentStore : IHeldAgentStore
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The command family it uses beyond strings: a hash.</summary>
        public const SharedStoreFeatures RequiredFeatures = SharedStoreFeatures.Hashes;

        private readonly SharedStoreConnection m_store;

        public RespHeldAgentStore(SharedStoreConnection store)
        {
            m_store = store ?? throw new ArgumentNullException(nameof(store));
        }

        public void Add(UUID agent, UUID session, ulong regionHandle, TimeSpan lifetime)
        {
            SharedKeys.CheckTtl(lifetime);
            if (lifetime > HeldAgentRules.MaxLifetime)
                lifetime = HeldAgentRules.MaxLifetime;
            AddAsync(agent, session, regionHandle, lifetime).GetAwaiter().GetResult();
        }

        private async Task AddAsync(UUID agent, UUID session, ulong regionHandle, TimeSpan lifetime)
        {
            RedisKey key = SharedKeys.Held.Key(agent.Guid);
            long nowMs = (await m_store.ServerNowAsync()).ToUnixTimeMilliseconds();
            await m_store.Guard(async () =>
            {
                IDatabase db = m_store.Database;
                (List<HeldRegion> valid, List<RedisValue> dead) = Read(await db.HashGetAllAsync(key), nowMs);
                if (dead.Count > 0)
                    await db.HashDeleteAsync(key, dead.ToArray());

                bool listed = valid.Exists(r => r.Handle == regionHandle);
                if (!listed && valid.Count >= HeldAgentRules.MaxRegions)
                    return;

                long end = nowMs + (long)lifetime.TotalMilliseconds;
                await db.HashSetAsync(key, regionHandle.ToString(CultureInfo.InvariantCulture), session.ToString() + "|" + end.ToString(CultureInfo.InvariantCulture));

                // The key lives for the most an entry can: one PEXPIRE, never a read of the time left and then a write (another call between the two could have shortened the key below a field of its own). No field
                // outlives the key, and a key that outlives its last field is empty for up to a minute and then gone.
                await db.KeyExpireAsync(key, HeldAgentRules.MaxLifetime);
            });
        }

        public IReadOnlyList<HeldRegion> List(UUID agent)
        {
            return ListAsync(agent).GetAwaiter().GetResult();
        }

        private async Task<IReadOnlyList<HeldRegion>> ListAsync(UUID agent)
        {
            RedisKey key = SharedKeys.Held.Key(agent.Guid);
            long nowMs = (await m_store.ServerNowAsync()).ToUnixTimeMilliseconds();
            return await m_store.Guard(async () =>
            {
                IDatabase db = m_store.Database;
                (List<HeldRegion> valid, List<RedisValue> dead) = Read(await db.HashGetAllAsync(key), nowMs);
                if (dead.Count > 0)
                    await db.HashDeleteAsync(key, dead.ToArray());
                return (IReadOnlyList<HeldRegion>)valid;
            });
        }

        public void Remove(UUID agent, UUID session)
        {
            RemoveAsync(agent, session).GetAwaiter().GetResult();
        }

        private async Task RemoveAsync(UUID agent, UUID session)
        {
            RedisKey key = SharedKeys.Held.Key(agent.Guid);
            await m_store.Guard(async () =>
            {
                IDatabase db = m_store.Database;
                HashEntry[] all = await db.HashGetAllAsync(key);
                List<RedisValue> drop = new List<RedisValue>();
                foreach (HashEntry entry in all)
                {
                    if (TryParse(entry, out UUID held, out _, out _) && held == session)
                        drop.Add(entry.Name);
                }
                if (drop.Count > 0)
                    await db.HashDeleteAsync(key, drop.ToArray());
            });
        }

        /// <summary>The entries that are entries and have not ended, and the fields to take away (ended, or not an entry).</summary>
        private static (List<HeldRegion> Valid, List<RedisValue> Dead) Read(HashEntry[] all, long nowMs)
        {
            List<HeldRegion> valid = new List<HeldRegion>();
            List<RedisValue> dead = new List<RedisValue>();
            bool noted = false;
            foreach (HashEntry entry in all)
            {
                if (!TryParse(entry, out UUID session, out ulong handle, out long end))
                {
                    if (!noted)
                    {
                        m_log.Warn("[HELD]: the list of held sessions in the shared store has an entry this user server did not write; it is skipped");
                        noted = true;
                    }
                    continue;   // planted or damaged: skipped, and left for the key's lifetime to take
                }
                if (end <= nowMs)
                    dead.Add(entry.Name);
                else
                    valid.Add(new HeldRegion(handle, session));
            }
            return (valid, dead);
        }

        private static bool TryParse(HashEntry entry, out UUID session, out ulong handle, out long end)
        {
            session = UUID.Zero;
            end = 0;
            handle = 0;
            if (!ulong.TryParse((string)entry.Name, NumberStyles.None, CultureInfo.InvariantCulture, out handle))
                return false;
            string value = (string)entry.Value;
            if (value == null)
                return false;
            int bar = value.IndexOf('|');
            if (bar <= 0 || bar == value.Length - 1)
                return false;
            return UUID.TryParse(value.AsSpan(0, bar).ToString(), out session)
                && long.TryParse(value.AsSpan(bar + 1), NumberStyles.None, CultureInfo.InvariantCulture, out end);
        }
    }
}
