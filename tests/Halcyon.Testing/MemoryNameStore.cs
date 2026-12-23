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
        private readonly Dictionary<(NameSet, string), long> m_recorded = new Dictionary<(NameSet, string), long>();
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

        /// <summary>Makes only <see cref="Release"/> fail (the database went away between the claim and the release).</summary>
        public bool ReleaseFails { get; set; }

        /// <summary>How many times <see cref="Release"/> was asked for, whether it worked or not.</summary>
        public int ReleaseCalls { get; private set; }

        /// <summary>Makes only the claims (<see cref="TryClaim"/> and <see cref="IsHeldByAnother"/>) fail with a database error, as a database that has not had core upgrade 20 does.</summary>
        public bool ClaimsFail { get; set; }

        /// <summary>The clock a key's recording time is read from, seconds since the epoch (a test moves it to age a key past the orphan grace).</summary>
        public Func<long> UnixNow { get; set; } = () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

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
                if (ClaimsFail)
                    throw new InvalidOperationException("Table 'name_skeletons' doesn't exist.");
                Reads++;
                return keys.Any(k => m_keys.TryGetValue((set, HashOf(k)), out string holder) && holder != ownerId);
            }
        }

        public override bool TryClaim(NameSet set, IReadOnlyList<string> keys, string ownerId)
        {
            lock (m_lock)
            {
                Touch();
                if (ClaimsFail)
                    throw new InvalidOperationException("Table 'name_skeletons' doesn't exist.");
                if (keys.Any(k => m_keys.ContainsKey((set, HashOf(k)))))
                    return false;
                foreach (string key in keys)
                {
                    m_keys[(set, HashOf(key))] = ownerId;
                    m_recorded[(set, HashOf(key))] = UnixNow();
                }

                return true;
            }
        }

        public override bool ClaimNew(NameSet set, IReadOnlyList<string> keys, string ownerId, out IReadOnlyList<string> claimed)
        {
            lock (m_lock)
            {
                Touch();
                claimed = Array.Empty<string>();
                if (ClaimsFail)
                    throw new InvalidOperationException("Table 'name_skeletons' doesn't exist.");
                if (keys.Any(k => m_keys.TryGetValue((set, HashOf(k)), out string holder) && holder != ownerId))
                    return false;

                List<string> fresh = new List<string>();
                foreach (string hash in keys.Select(HashOf).Distinct(StringComparer.Ordinal))
                {
                    if (m_keys.ContainsKey((set, hash)))
                        continue;
                    m_keys[(set, hash)] = ownerId;
                    m_recorded[(set, hash)] = UnixNow();
                    fresh.Add(hash);
                }

                claimed = fresh;
                return true;
            }
        }

        public override void ReleaseKeys(NameSet set, string ownerId, IReadOnlyList<string> hashes)
        {
            lock (m_lock)
            {
                Touch();
                foreach (string hash in hashes.Distinct(StringComparer.Ordinal))
                {
                    if (m_keys.TryGetValue((set, hash), out string holder) && holder == ownerId)
                    {
                        m_keys.Remove((set, hash));
                        m_recorded.Remove((set, hash));
                    }
                }
            }
        }

        public override void Release(NameSet set, string ownerId)
        {
            lock (m_lock)
            {
                Touch();
                ReleaseCalls++;
                if (ReleaseFails)
                    throw new TimeoutException("The database is away (release).");
                foreach (var key in m_keys.Where(k => k.Key.Item1 == set && k.Value == ownerId).Select(k => k.Key).ToList())
                {
                    m_keys.Remove(key);
                    m_recorded.Remove(key);
                }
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
                        {
                            m_recorded[(set, HashOf(key))] = UnixNow();
                            written++;
                        }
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

        /// <summary>Records one key under an owner as it stood at <paramref name="recordedUnix"/> (a test makes an old key, or a key whose owner is gone).</summary>
        public void PutKey(NameSet set, string key, string ownerId, long recordedUnix)
        {
            lock (m_lock)
            {
                m_keys[(set, HashOf(key))] = ownerId;
                m_recorded[(set, HashOf(key))] = recordedUnix;
            }
        }

        private bool OwnerExists(NameSet set, string ownerId)
        {
            return set == NameSet.Account
                ? Accounts.Any(a => string.Equals(a.Id, ownerId, StringComparison.OrdinalIgnoreCase))
                : Groups.Any(g => string.Equals(g.Id, ownerId, StringComparison.OrdinalIgnoreCase));
        }

        private bool HoldsAKey(NameSet set, string id)
        {
            return m_keys.Any(k => k.Key.Item1 == set && string.Equals(k.Value, id, StringComparison.OrdinalIgnoreCase));
        }

        public override int CountNames(NameSet set)
        {
            lock (m_lock)
            {
                Touch();
                return set == NameSet.Account ? Accounts.Count : Groups.Count;
            }
        }

        public override int CountWithoutKey(NameSet set)
        {
            lock (m_lock)
            {
                Touch();
                return (set == NameSet.Account ? Accounts.Select(a => a.Id) : Groups.Select(g => g.Id)).Count(id => !HoldsAKey(set, id));
            }
        }

        public override IReadOnlyList<AccountNameRow> AccountsWithoutKeyAfter(string afterId, int limit)
        {
            lock (m_lock)
            {
                Touch();
                return Accounts.Where(a => string.CompareOrdinal(a.Id, afterId ?? string.Empty) > 0 && !HoldsAKey(NameSet.Account, a.Id)).OrderBy(a => a.Id, StringComparer.Ordinal).Take(Math.Min(limit, MaxBatch)).ToList();
            }
        }

        public override IReadOnlyList<NamedId> GroupsWithoutKeyAfter(string afterId, int limit)
        {
            lock (m_lock)
            {
                Touch();
                return Groups.Where(g => string.CompareOrdinal(g.Id, afterId ?? string.Empty) > 0 && !HoldsAKey(NameSet.Group, g.Id)).OrderBy(g => g.Id, StringComparer.Ordinal).Take(Math.Min(limit, MaxBatch)).ToList();
            }
        }

        private IEnumerable<KeyValuePair<(NameSet, string), string>> Orphans(NameSet set)
        {
            long now = UnixNow();
            return m_keys.Where(k => k.Key.Item1 == set && !OwnerExists(set, k.Value) && m_recorded[k.Key] < now - OrphanGraceSeconds);
        }

        public override IReadOnlyList<OrphanKey> OrphanKeysAfter(NameSet set, string afterHash, int limit)
        {
            lock (m_lock)
            {
                Touch();
                return Orphans(set).Where(k => string.CompareOrdinal(k.Key.Item2, afterHash ?? string.Empty) > 0).OrderBy(k => k.Key.Item2, StringComparer.Ordinal).Take(Math.Min(limit, MaxBatch))
                    .Select(k => new OrphanKey(k.Key.Item2, k.Value, m_recorded[k.Key])).ToList();
            }
        }

        public override int CountOrphanKeys(NameSet set)
        {
            lock (m_lock)
            {
                Touch();
                return Orphans(set).Count();
            }
        }

        public override bool ReleaseOrphan(NameSet set, string keyId)
        {
            lock (m_lock)
            {
                Touch();
                if (keyId == null || keyId.Length < KeyIdLength || keyId.Length > 64 || !keyId.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                    return false;

                List<(NameSet, string)> found = Orphans(set).Where(k => k.Key.Item2.StartsWith(keyId, StringComparison.Ordinal)).Select(k => k.Key).ToList();
                foreach ((NameSet, string) key in found)
                {
                    m_keys.Remove(key);
                    m_recorded.Remove(key);
                }

                return found.Count > 0;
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
