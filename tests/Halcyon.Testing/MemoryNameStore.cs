using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Names;

namespace Halcyon.Testing
{
    /// <summary>
    /// The look-alike name tables in memory (a stand-in for <see cref="MySQLNameStore"/> with the same rules: a key is held by one owner, a pattern list has a limit and no duplicates, the paged reads are in id order).
    /// Tests fill <see cref="Accounts"/>, <see cref="Groups"/>, <see cref="DisplayNames"/>, <see cref="Regions"/> and <see cref="Estates"/> as the tables would be. The SQL is tested against MySQL in the integration tests.
    /// </summary>
    public sealed class MemoryNameStore : MySQLNameStore
    {
        private readonly object m_lock = new object();
        private readonly Dictionary<(NameSet, string), string> m_keys = new Dictionary<(NameSet, string), string>();
        private readonly List<StoredPattern> m_patterns = new List<StoredPattern>();
        private long m_nextPatternId = 1;

        public List<AccountNameRow> Accounts { get; } = new List<AccountNameRow>();

        public List<NamedId> Groups { get; } = new List<NamedId>();

        public List<NamedId> DisplayNames { get; } = new List<NamedId>();

        public List<NamedId> Regions { get; } = new List<NamedId>();

        public List<NamedId> Estates { get; } = new List<NamedId>();

        /// <summary>How many calls asked the store anything (a cache is seen by this not growing).</summary>
        public int Reads { get; private set; }

        /// <summary>Makes every call fail, as a database that is away does.</summary>
        public bool Failing { get; set; }

        private void Touch()
        {
            if (Failing)
                throw new InvalidOperationException("The database is away.");
        }

        public override bool IsHeldByAnother(NameSet set, IReadOnlyList<string> keys, string ownerId)
        {
            lock (m_lock)
            {
                Touch();
                Reads++;
                return keys.Any(k => m_keys.TryGetValue((set, HashOf(k)), out string holder) && holder != ownerId);
            }
        }

        public override bool TryClaim(NameSet set, IReadOnlyList<string> keys, string ownerId)
        {
            lock (m_lock)
            {
                Touch();
                if (keys.Any(k => m_keys.ContainsKey((set, HashOf(k)))))
                    return false;
                foreach (string key in keys)
                    m_keys[(set, HashOf(key))] = ownerId;
                return true;
            }
        }

        public override void Release(NameSet set, string ownerId)
        {
            lock (m_lock)
            {
                Touch();
                foreach (var key in m_keys.Where(k => k.Key.Item1 == set && k.Value == ownerId).Select(k => k.Key).ToList())
                    m_keys.Remove(key);
            }
        }

        public override int Seed(NameSet set, IReadOnlyList<KeyValuePair<string, string[]>> owners)
        {
            lock (m_lock)
            {
                Touch();
                int written = 0;
                foreach (KeyValuePair<string, string[]> owner in owners)
                {
                    foreach (string key in owner.Value)
                    {
                        if (m_keys.TryAdd((set, HashOf(key)), owner.Key))
                            written++;
                    }
                }

                return written;
            }
        }

        public override bool HasKeys(NameSet set)
        {
            lock (m_lock)
            {
                Touch();
                return m_keys.Keys.Any(k => k.Item1 == set);
            }
        }

        public override IReadOnlyList<string> OwnersOf(NameSet set, IReadOnlyList<string> keys)
        {
            lock (m_lock)
            {
                Touch();
                return keys.Where(k => m_keys.ContainsKey((set, HashOf(k)))).Select(k => m_keys[(set, HashOf(k))]).Distinct().ToList();
            }
        }

        /// <summary>The owner of a key (null when none), for a test that looks at what was recorded.</summary>
        public string OwnerOfKey(NameSet set, string key)
        {
            lock (m_lock)
                return m_keys.TryGetValue((set, HashOf(key)), out string owner) ? owner : null;
        }

        /// <summary>How many keys are recorded in the set.</summary>
        public int KeyCount(NameSet set)
        {
            lock (m_lock)
                return m_keys.Count(k => k.Key.Item1 == set);
        }

        public override IReadOnlyList<StoredPattern> Patterns()
        {
            lock (m_lock)
            {
                Touch();
                Reads++;
                return m_patterns.Take(ReservedNamePatterns.MaxPatterns + 1).ToList();
            }
        }

        public override AddPatternOutcome AddPattern(string pattern, Guid by, out long id)
        {
            lock (m_lock)
            {
                Touch();
                id = 0;
                if (m_patterns.Count >= ReservedNamePatterns.MaxPatterns)
                    return AddPatternOutcome.ListFull;
                // The column is utf8mb4_unicode_520_ci: case does not matter, nor do trailing spaces.
                if (m_patterns.Any(p => string.Equals(p.Pattern.TrimEnd(' '), pattern.TrimEnd(' '), StringComparison.OrdinalIgnoreCase)))
                    return AddPatternOutcome.Duplicate;
                id = m_nextPatternId++;
                m_patterns.Add(new StoredPattern(id, pattern, 1, by.ToString("D")));
                return AddPatternOutcome.Added;
            }
        }

        public override bool RemovePattern(long id)
        {
            lock (m_lock)
            {
                Touch();
                return m_patterns.RemoveAll(p => p.Id == id) > 0;
            }
        }

        /// <summary>Puts patterns in the list as a migration would seed them.</summary>
        public void SeedPatterns(params string[] patterns)
        {
            foreach (string pattern in patterns)
                AddPattern(pattern, Guid.Empty, out _);
        }

        public override IReadOnlyList<AccountNameRow> AccountsAfter(string afterId, int limit)
        {
            lock (m_lock)
                return Accounts.Where(a => string.CompareOrdinal(a.Id, afterId ?? string.Empty) > 0).OrderBy(a => a.Id, StringComparer.Ordinal).Take(Math.Min(limit, MaxBatch)).ToList();
        }

        public override IReadOnlyList<NamedId> GroupsAfter(string afterId, int limit)
        {
            lock (m_lock)
                return Groups.Where(a => string.CompareOrdinal(a.Id, afterId ?? string.Empty) > 0).OrderBy(a => a.Id, StringComparer.Ordinal).Take(Math.Min(limit, MaxBatch)).ToList();
        }

        public override IReadOnlyList<NamedId> DisplayNamesAfter(string afterId, int limit)
        {
            lock (m_lock)
                return DisplayNames.Where(a => string.CompareOrdinal(a.Id, afterId ?? string.Empty) > 0).OrderBy(a => a.Id, StringComparer.Ordinal).Take(Math.Min(limit, MaxBatch)).ToList();
        }

        public override IReadOnlyList<NamedId> RegionNames()
        {
            lock (m_lock)
            {
                Touch();
                return Regions.ToList();
            }
        }

        public override IReadOnlyList<NamedId> EstateNames()
        {
            lock (m_lock)
            {
                Touch();
                return Estates.ToList();
            }
        }
    }
}
