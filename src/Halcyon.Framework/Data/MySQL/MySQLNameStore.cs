using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Halcyon.Data.SimpleDB;
using Halcyon.Framework.Names;
using MySqlConnector;

namespace Halcyon.Data.MySQL
{
    /// <summary>
    /// The look-alike name tables of the core database (core upgrade 20): <c>name_skeletons</c> (the skeleton keys of the account names and the group names, one row per
    /// key, the primary key <c>(name_set, skeleton_hash)</c> being the race backstop of the uniqueness check) and <c>reserved_name_patterns</c> (the operator's list), and the bounded paged reads of the
    /// name columns the backfill and the conflict report use. Halcyon owns these tables: the website toolkit does not know them, and <c>users</c> is not changed.
    ///
    /// <para>A key is stored as the SHA-256 of the skeleton (64 hexadecimal characters), so the primary key is a fixed 257 bytes however long a skeleton is. Nothing here logs a name. The methods are virtual only
    /// so that a test can stand in for the database.</para>
    /// </summary>
    public class MySQLNameStore
    {
        /// <summary>The most rows one batch of the paged reads returns, and the most a backfill statement writes.</summary>
        public const int MaxBatch = 500;

        private readonly ConnectionFactory m_connections;

        /// <summary>For a test double.</summary>
        protected MySQLNameStore()
        {
        }

        /// <param name="connect">The core database's connection string (the schema that holds <c>users</c>, <c>osgroup</c>, <c>regions</c> and the name tables).</param>
        public MySQLNameStore(string connect)
        {
            m_connections = new ConnectionFactory("MySQL", connect);
        }

        /// <summary>The stored form of a skeleton key: the lower-case hexadecimal SHA-256 of its UTF-8 bytes.</summary>
        public static string HashOf(string key)
        {
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        }

        private static bool IsSkeletonSet(NameSet set)
        {
            return set == NameSet.Account || set == NameSet.Group;
        }

        /// <summary>
        /// The parameters and markers of a statement over the keys of one name. <b>The keys are sorted by their hash</b>: two statements that take several rows of the primary key lock them in the order
        /// they are written, so two creations (or a creation and the backfill) that wrote the same rows in different orders could each hold a lock the other waits for (error 1213, a deadlock); one canonical order cannot.
        /// A deadlock that happens all the same is run again by the data layer (<c>MySQLSimpleDB</c> runs a statement outside a transaction again, three times, after a wait), so there is no second retry here.
        /// </summary>
        internal static Dictionary<string, object> KeyParameters(NameSet set, IReadOnlyList<string> keys, string ownerId, out string markers, bool values)
        {
            Dictionary<string, object> parms = new Dictionary<string, object> { { "?set", (int)set } };
            if (ownerId != null)
                parms["?owner"] = ownerId;

            List<string> hashes = keys.Select(HashOf).Distinct(StringComparer.Ordinal).OrderBy(h => h, StringComparer.Ordinal).ToList();
            List<string> parts = new List<string>();
            for (int i = 0; i < hashes.Count; i++)
            {
                parms["?h" + i.ToString(CultureInfo.InvariantCulture)] = hashes[i];
                parts.Add(values ? "(?set, ?h" + i.ToString(CultureInfo.InvariantCulture) + ", ?owner, UNIX_TIMESTAMP())" : "?h" + i.ToString(CultureInfo.InvariantCulture));
            }

            markers = string.Join(", ", parts);
            return parms;
        }

        // ---- the skeleton keys of the accounts and the groups ----

        /// <summary>Whether another owner already holds one of the keys in the set (the explicit check; the primary key of <see cref="TryClaim"/> is the backstop for a race).</summary>
        public virtual bool IsHeldByAnother(NameSet set, IReadOnlyList<string> keys, string ownerId)
        {
            if (!IsSkeletonSet(set))
                throw new ArgumentOutOfRangeException(nameof(set));
            if (keys == null || keys.Count == 0)
                return false;

            Dictionary<string, object> parms = KeyParameters(set, keys, ownerId, out string markers, false);
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryWithResults("SELECT owner_id FROM name_skeletons WHERE name_set = ?set AND skeleton_hash IN (" + markers + ") AND owner_id <> ?owner LIMIT 1", parms).Count > 0;
            }
        }

        /// <summary>Records the keys as the owner's, all or none (one statement). False when another owner holds one of them (or this owner already does).</summary>
        public virtual bool TryClaim(NameSet set, IReadOnlyList<string> keys, string ownerId)
        {
            if (!IsSkeletonSet(set))
                throw new ArgumentOutOfRangeException(nameof(set));
            if (keys == null || keys.Count == 0)
                return true;

            Dictionary<string, object> parms = KeyParameters(set, keys, ownerId, out string markers, true);
            try
            {
                using (ISimpleDB conn = m_connections.GetConnection())
                {
                    conn.QueryNoResults("INSERT INTO name_skeletons (name_set, skeleton_hash, owner_id, recorded) VALUES " + markers, parms);
                }

                return true;
            }
            catch (MySqlException e) when (e.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
            {
                return false;
            }
        }

        /// <summary>Forgets what the owner holds in the set (a group deleted, an account's claim removed).</summary>
        public virtual void Release(NameSet set, string ownerId)
        {
            if (!IsSkeletonSet(set))
                throw new ArgumentOutOfRangeException(nameof(set));

            using (ISimpleDB conn = m_connections.GetConnection())
            {
                conn.QueryNoResults("DELETE FROM name_skeletons WHERE name_set = ?set AND owner_id = ?owner", new Dictionary<string, object> { { "?set", (int)set }, { "?owner", ownerId } });
            }
        }

        /// <summary>
        /// The claim of an account that already holds keys (a rename, ADR 0052 point 5): records the keys the owner does not hold yet, all or none (one statement), and says which it recorded in <paramref name="claimed"/> (their
        /// hashes), so that a refusal or failure afterwards can release those and no others (<see cref="ReleaseKeys"/>). A key the owner holds already is no clash and is not recorded again; false when another owner holds one of the
        /// keys, with nothing recorded.
        /// </summary>
        public virtual bool ClaimNew(NameSet set, IReadOnlyList<string> keys, string ownerId, out IReadOnlyList<string> claimed)
        {
            claimed = Array.Empty<string>();
            if (!IsSkeletonSet(set))
                throw new ArgumentOutOfRangeException(nameof(set));
            if (keys == null || keys.Count == 0)
                return true;

            Dictionary<string, object> parms = KeyParameters(set, keys, ownerId, out string markers, false);
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> held = conn.QueryWithResults("SELECT skeleton_hash, owner_id FROM name_skeletons WHERE name_set = ?set AND skeleton_hash IN (" + markers + ")", parms);
                if (held.Any(r => !string.Equals(r["owner_id"], ownerId, StringComparison.Ordinal)))
                    return false;

                HashSet<string> mine = new HashSet<string>(held.Select(r => r["skeleton_hash"]), StringComparer.Ordinal);
                string[] fresh = keys.Select(HashOf).Distinct(StringComparer.Ordinal).Where(h => !mine.Contains(h)).OrderBy(h => h, StringComparer.Ordinal).ToArray();
                if (fresh.Length == 0)
                    return true;

                Dictionary<string, object> insert = new Dictionary<string, object> { { "?set", (int)set }, { "?owner", ownerId } };
                List<string> tuples = new List<string>();
                for (int i = 0; i < fresh.Length; i++)
                {
                    insert["?h" + i.ToString(CultureInfo.InvariantCulture)] = fresh[i];
                    tuples.Add("(?set, ?h" + i.ToString(CultureInfo.InvariantCulture) + ", ?owner, UNIX_TIMESTAMP())");
                }

                try
                {
                    conn.QueryNoResults("INSERT INTO name_skeletons (name_set, skeleton_hash, owner_id, recorded) VALUES " + string.Join(", ", tuples), insert);
                }
                catch (MySqlException e) when (e.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
                {
                    // Another owner took a key between the read and the write: the primary key is the backstop, as for a creation.
                    return false;
                }

                claimed = fresh;
                return true;
            }
        }

        /// <summary>Forgets these keys (by hash) of this owner and no others: what a rename that did not finish claimed. The owner's other keys, and any key another owner holds, stay.</summary>
        public virtual void ReleaseKeys(NameSet set, string ownerId, IReadOnlyList<string> hashes)
        {
            if (!IsSkeletonSet(set))
                throw new ArgumentOutOfRangeException(nameof(set));
            if (hashes == null || hashes.Count == 0)
                return;

            Dictionary<string, object> parms = new Dictionary<string, object> { { "?set", (int)set }, { "?owner", ownerId } };
            List<string> markers = new List<string>();
            foreach (string hash in hashes.Distinct(StringComparer.Ordinal))
            {
                string name = "?h" + markers.Count.ToString(CultureInfo.InvariantCulture);
                parms[name] = hash;
                markers.Add(name);
            }

            using (ISimpleDB conn = m_connections.GetConnection())
            {
                conn.QueryNoResults("DELETE FROM name_skeletons WHERE name_set = ?set AND owner_id = ?owner AND skeleton_hash IN (" + string.Join(", ", markers) + ")", parms);
            }
        }

        /// <summary>
        /// Records the keys of existing names, each owner's, leaving a key another owner holds as it is (the backfill: an existing conflict is not changed, only reported). At most <see cref="MaxBatch"/>
        /// owners. Returns how many rows were written.
        /// </summary>
        public virtual int Seed(NameSet set, IReadOnlyList<KeyValuePair<string, string[]>> owners)
        {
            if (!IsSkeletonSet(set))
                throw new ArgumentOutOfRangeException(nameof(set));
            if (owners == null || owners.Count == 0)
                return 0;
            if (owners.Count > MaxBatch)
                throw new ArgumentException("At most " + MaxBatch + " owners are seeded at once.", nameof(owners));

            // One order of the primary key whatever the order of the owners (see KeyParameters); the sort is stable, so for a key two owners share, the first owner of the batch is still the first holder.
            List<KeyValuePair<string, string>> rows = new List<KeyValuePair<string, string>>();
            foreach (KeyValuePair<string, string[]> owner in owners)
            {
                foreach (string key in owner.Value)
                    rows.Add(new KeyValuePair<string, string>(HashOf(key), owner.Key));
            }

            if (rows.Count == 0)
                return 0;

            Dictionary<string, object> parms = new Dictionary<string, object> { { "?set", (int)set } };
            List<string> tuples = new List<string>();
            int n = 0;
            foreach (KeyValuePair<string, string> row in rows.OrderBy(r => r.Key, StringComparer.Ordinal))
            {
                string i = n++.ToString(CultureInfo.InvariantCulture);
                parms["?h" + i] = row.Key;
                parms["?o" + i] = row.Value;
                tuples.Add("(?set, ?h" + i + ", ?o" + i + ", UNIX_TIMESTAMP())");
            }

            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryNoResults("INSERT IGNORE INTO name_skeletons (name_set, skeleton_hash, owner_id, recorded) VALUES " + string.Join(", ", tuples), parms);
            }
        }

        /// <summary>Whether any key of the set is recorded at all (false: the backfill has never run for it).</summary>
        public virtual bool HasKeys(NameSet set)
        {
            if (!IsSkeletonSet(set))
                throw new ArgumentOutOfRangeException(nameof(set));

            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryWithResults("SELECT 1 AS one FROM name_skeletons WHERE name_set = ?set LIMIT 1", new Dictionary<string, object> { { "?set", (int)set } }).Count > 0;
            }
        }

        /// <summary>The owners that hold any of the keys in the set (for the conflict report: an existing name whose key another owner holds is a conflict).</summary>
        public virtual IReadOnlyList<string> OwnersOf(NameSet set, IReadOnlyList<string> keys)
        {
            if (!IsSkeletonSet(set))
                throw new ArgumentOutOfRangeException(nameof(set));
            if (keys == null || keys.Count == 0)
                return Array.Empty<string>();

            Dictionary<string, object> parms = KeyParameters(set, keys, null, out string markers, false);
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryWithResults("SELECT DISTINCT owner_id FROM name_skeletons WHERE name_set = ?set AND skeleton_hash IN (" + markers + ")", parms).Select(r => r["owner_id"]).ToList();
            }
        }

        // ---- names that hold no key, and keys that hold no name ----

        /// <summary>
        /// How many leading characters of a key's hash name it in the API (the key id): 32 hexadecimal characters, 128 bits, which no two keys share. <b>Not the whole hash</b>: 64 characters of hex look like an admin API
        /// token, and the API refuses (and revokes) a token-shaped value in a URL.
        /// </summary>
        public const int KeyIdLength = 32;

        /// <summary>How old a key must be (seconds) before it can be an orphan: a creation that is under way has claimed its key and has not stored its account yet, and that is no orphan.</summary>
        public const int OrphanGraceSeconds = 600;

        // The table that holds the owners of a set, and its id column. The id columns are the three-byte utf8 of the old schemas and name_skeletons.owner_id is utf8mb4: a comparison between them says which
        // side is converted, so that the side that has the index is the one that is not (the probe is converted, never the column that is searched).
        private static (string Table, string Id) OwnerTable(NameSet set)
        {
            switch (set)
            {
                case NameSet.Account: return ("users", "UUID");
                case NameSet.Group: return ("osgroup", "GroupID");
                default: throw new ArgumentOutOfRangeException(nameof(set));
            }
        }

        private static string NoKeyOfItsOwn(NameSet set, string alias)
        {
            return "NOT EXISTS (SELECT 1 FROM name_skeletons s WHERE s.name_set = ?set AND s.owner_id = CONVERT(" + alias + "." + OwnerTable(set).Id + " USING utf8mb4) COLLATE utf8mb4_unicode_520_ci)";
        }

        private static string NoOwner(NameSet set)
        {
            (string table, string id) = OwnerTable(set);
            return "NOT EXISTS (SELECT 1 FROM " + table + " o WHERE o." + id + " = CONVERT(s.owner_id USING utf8mb3))";
        }

        private static int Count(ISimpleDB conn, string sql, Dictionary<string, object> parms)
        {
            return int.Parse(conn.QueryWithResults(sql, parms)[0]["n"], CultureInfo.InvariantCulture);
        }

        /// <summary>How many names the set has (accounts: the rows of <c>users</c>; groups: the rows of <c>osgroup</c>).</summary>
        public virtual int CountNames(NameSet set)
        {
            (string table, _) = OwnerTable(set);
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return Count(conn, "SELECT COUNT(*) AS n FROM " + table, new Dictionary<string, object>());
            }
        }

        /// <summary>
        /// How many names of the set have <b>no key of their own</b> recorded: not yet recorded (a crash halfway through the backfill, an account made by the website toolkit, a grid that ran in <c>warn</c>), or every
        /// one of its keys is held by another name (a look-alike that was never recorded; the conflict report lists it). One count over the whole set, an indexed probe for each name.
        /// </summary>
        public virtual int CountWithoutKey(NameSet set)
        {
            (string table, _) = OwnerTable(set);
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return Count(conn, "SELECT COUNT(*) AS n FROM " + table + " u WHERE " + NoKeyOfItsOwn(set, "u"), new Dictionary<string, object> { { "?set", (int)set } });
            }
        }

        /// <summary>Accounts that hold no key of their own, in id order after <paramref name="afterId"/> (the resumed backfill reads these).</summary>
        public virtual IReadOnlyList<AccountNameRow> AccountsWithoutKeyAfter(string afterId, int limit)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryWithResults("SELECT u.UUID, u.username, u.lastname FROM users u WHERE u.UUID > ?after AND " + NoKeyOfItsOwn(NameSet.Account, "u") + " ORDER BY u.UUID LIMIT " + Bounded(limit),
                    new Dictionary<string, object> { { "?after", afterId ?? string.Empty }, { "?set", (int)NameSet.Account } }).Select(r => new AccountNameRow(r["UUID"], r["username"], r["lastname"])).ToList();
            }
        }

        /// <summary>Groups that hold no key of their own, in id order after <paramref name="afterId"/>.</summary>
        public virtual IReadOnlyList<NamedId> GroupsWithoutKeyAfter(string afterId, int limit)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryWithResults("SELECT u.GroupID, u.Name FROM osgroup u WHERE u.GroupID > ?after AND " + NoKeyOfItsOwn(NameSet.Group, "u") + " ORDER BY u.GroupID LIMIT " + Bounded(limit),
                    new Dictionary<string, object> { { "?after", afterId ?? string.Empty }, { "?set", (int)NameSet.Group } }).Select(r => new NamedId(r["GroupID"], r["Name"])).ToList();
            }
        }

        /// <summary>
        /// Keys whose owner no longer exists (a crash between the claim and the insert of the account or group; an account the website toolkit deleted), at least <see cref="OrphanGraceSeconds"/> old, in the order of
        /// their hash after <paramref name="afterHash"/>. Such a key reads as a look-alike of a name nobody has, for ever, until <see cref="ReleaseOrphan"/> frees it.
        /// </summary>
        public virtual IReadOnlyList<OrphanKey> OrphanKeysAfter(NameSet set, string afterHash, int limit)
        {
            OwnerTable(set);
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryWithResults("SELECT s.skeleton_hash, s.owner_id, s.recorded FROM name_skeletons s WHERE s.name_set = ?set AND s.skeleton_hash > ?after AND s.recorded < UNIX_TIMESTAMP() - ?grace AND " + NoOwner(set)
                    + " ORDER BY s.skeleton_hash LIMIT " + Bounded(limit), new Dictionary<string, object> { { "?set", (int)set }, { "?after", afterHash ?? string.Empty }, { "?grace", OrphanGraceSeconds } })
                    .Select(r => new OrphanKey(r["skeleton_hash"], r["owner_id"], long.Parse(r["recorded"], CultureInfo.InvariantCulture))).ToList();
            }
        }

        /// <summary>How many orphan keys the set has (see <see cref="OrphanKeysAfter"/>).</summary>
        public virtual int CountOrphanKeys(NameSet set)
        {
            OwnerTable(set);
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return Count(conn, "SELECT COUNT(*) AS n FROM name_skeletons s WHERE s.name_set = ?set AND s.recorded < UNIX_TIMESTAMP() - ?grace AND " + NoOwner(set),
                    new Dictionary<string, object> { { "?set", (int)set }, { "?grace", OrphanGraceSeconds } });
            }
        }

        /// <summary>
        /// Frees one orphan key, named by its key id (the first <see cref="KeyIdLength"/> characters of its hash: lower-case hexadecimal, nothing else is accepted). <b>Only an orphan is deleted</b>: the statement carries
        /// the whole test (the owner is gone, the key is older than <see cref="OrphanGraceSeconds"/>), so a key that belongs to an account or a group that exists is never removed by this, whatever id it is given. False
        /// when there is no such orphan.
        /// </summary>
        public virtual bool ReleaseOrphan(NameSet set, string keyId)
        {
            OwnerTable(set);
            if (keyId == null || keyId.Length < KeyIdLength || keyId.Length > 64 || !keyId.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                return false;

            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryNoResults("DELETE s FROM name_skeletons s WHERE s.name_set = ?set AND s.skeleton_hash LIKE ?key AND s.recorded < UNIX_TIMESTAMP() - ?grace AND " + NoOwner(set),
                    new Dictionary<string, object> { { "?set", (int)set }, { "?key", keyId + "%" }, { "?grace", OrphanGraceSeconds } }) > 0;
            }
        }

        // ---- the reserved patterns ----

        /// <summary>The whole list in id order, at most <see cref="ReservedNamePatterns.MaxPatterns"/> + 1 rows (one more than may be stored, to see a list somebody wrote past the limit by hand).</summary>
        public virtual IReadOnlyList<StoredPattern> Patterns()
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryWithResults("SELECT id, pattern, created, created_by FROM reserved_name_patterns ORDER BY id LIMIT " + (ReservedNamePatterns.MaxPatterns + 1), new Dictionary<string, object>())
                    .Select(r => new StoredPattern(long.Parse(r["id"], CultureInfo.InvariantCulture), r["pattern"], long.Parse(r["created"], CultureInfo.InvariantCulture), r["created_by"]))
                    .ToList();
            }
        }

        /// <summary>Adds a pattern (already checked with <see cref="ReservedNamePatterns.IsValidPattern"/>): one statement that counts and inserts, so the list cannot pass its limit.</summary>
        public virtual AddPatternOutcome AddPattern(string pattern, Guid by, out long id)
        {
            id = 0;
            Dictionary<string, object> parms = new Dictionary<string, object>
            {
                { "?pattern", pattern }, { "?by", by.ToString("D") }, { "?max", ReservedNamePatterns.MaxPatterns },
            };

            try
            {
                using (ISimpleDB conn = m_connections.GetConnection())
                {
                    int added = conn.QueryNoResults("INSERT INTO reserved_name_patterns (pattern, created, created_by) SELECT ?pattern, UNIX_TIMESTAMP(), ?by FROM DUAL "
                        + "WHERE (SELECT COUNT(*) FROM reserved_name_patterns) < ?max", parms);
                    if (added == 0)
                        return AddPatternOutcome.ListFull;

                    List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT id FROM reserved_name_patterns WHERE pattern = ?pattern", parms);
                    if (rows.Count > 0)
                        id = long.Parse(rows[0]["id"], CultureInfo.InvariantCulture);
                    return AddPatternOutcome.Added;
                }
            }
            catch (MySqlException e) when (e.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
            {
                return AddPatternOutcome.Duplicate;
            }
        }

        /// <summary>Removes a pattern by its id; false when there is none.</summary>
        public virtual bool RemovePattern(long id)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryNoResults("DELETE FROM reserved_name_patterns WHERE id = ?id", new Dictionary<string, object> { { "?id", id } }) > 0;
            }
        }

        // ---- bounded reads of the names themselves (the backfill, the conflict report, the look-alike search) ----

        /// <summary>Accounts in id order after <paramref name="afterId"/> (empty for the start), at most <paramref name="limit"/> (and <see cref="MaxBatch"/>): the id and the first and last name.</summary>
        public virtual IReadOnlyList<AccountNameRow> AccountsAfter(string afterId, int limit)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryWithResults("SELECT UUID, username, lastname FROM users WHERE UUID > ?after ORDER BY UUID LIMIT " + Bounded(limit), new Dictionary<string, object> { { "?after", afterId ?? string.Empty } })
                    .Select(r => new AccountNameRow(r["UUID"], r["username"], r["lastname"])).ToList();
            }
        }

        /// <summary>Groups in id order after <paramref name="afterId"/>: the id and the name.</summary>
        public virtual IReadOnlyList<NamedId> GroupsAfter(string afterId, int limit)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryWithResults("SELECT GroupID, Name FROM osgroup WHERE GroupID > ?after ORDER BY GroupID LIMIT " + Bounded(limit), new Dictionary<string, object> { { "?after", afterId ?? string.Empty } })
                    .Select(r => new NamedId(r["GroupID"], r["Name"])).ToList();
            }
        }

        /// <summary>Display names that are set, in account id order after <paramref name="afterId"/>: the account's id and the display name.</summary>
        public virtual IReadOnlyList<NamedId> DisplayNamesAfter(string afterId, int limit)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryWithResults("SELECT agent_id, display_name FROM display_names WHERE agent_id > ?after AND display_name <> '' ORDER BY agent_id LIMIT " + Bounded(limit),
                    new Dictionary<string, object> { { "?after", afterId ?? string.Empty } }).Select(r => new NamedId(r["agent_id"], r["display_name"])).ToList();
            }
        }

        /// <summary>The most region or estate names a read returns: far more than a grid has, so the in-memory comparison is bounded.</summary>
        public const int MaxSetNames = 20000;

        /// <summary>The names of the regions: the region definitions and the grid server's registered regions (a region in both is listed twice under one id).</summary>
        public virtual IReadOnlyList<NamedId> RegionNames()
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<NamedId> names = new List<NamedId>();
                names.AddRange(conn.QueryWithResults("SELECT id, name FROM region_definitions LIMIT " + MaxSetNames, new Dictionary<string, object>()).Select(r => new NamedId(r["id"], r["name"])));
                names.AddRange(conn.QueryWithResults("SELECT uuid, regionName FROM regions WHERE regionName IS NOT NULL LIMIT " + MaxSetNames, new Dictionary<string, object>()).Select(r => new NamedId(r["uuid"], r["regionName"])));
                return names;
            }
        }

        /// <summary>The names of the estates, the id as text.</summary>
        public virtual IReadOnlyList<NamedId> EstateNames()
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryWithResults("SELECT EstateID, EstateName FROM estate_settings WHERE EstateName IS NOT NULL LIMIT " + MaxSetNames, new Dictionary<string, object>())
                    .Select(r => new NamedId(r["EstateID"], r["EstateName"])).ToList();
            }
        }

        private static int Bounded(int limit)
        {
            return Math.Max(1, Math.Min(limit, MaxBatch));
        }
    }

    /// <summary>A key whose owner no longer exists: the hash of the skeleton (as stored), the owner's id and when it was recorded (seconds since the epoch).</summary>
    public sealed record OrphanKey(string Hash, string OwnerId, long RecordedUnix);

    /// <summary>An account's id with the first and the last name it is stored with.</summary>
    public sealed record AccountNameRow(string Id, string FirstName, string LastName);
}
