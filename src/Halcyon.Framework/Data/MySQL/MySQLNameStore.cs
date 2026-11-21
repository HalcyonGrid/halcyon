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
    /// The look-alike name tables of the core database (core upgrade 20, handoff brief 62, part B): <c>name_skeletons</c> (the skeleton keys of the account names and the group names, one row per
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

        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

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

        private static Dictionary<string, object> KeyParameters(NameSet set, IReadOnlyList<string> keys, string ownerId, out string markers, bool values)
        {
            Dictionary<string, object> parms = new Dictionary<string, object> { { "?set", (int)set } };
            if (ownerId != null)
                parms["?owner"] = ownerId;

            List<string> parts = new List<string>();
            for (int i = 0; i < keys.Count; i++)
            {
                parms["?h" + i.ToString(CultureInfo.InvariantCulture)] = HashOf(keys[i]);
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

            Dictionary<string, object> parms = new Dictionary<string, object> { { "?set", (int)set } };
            List<string> tuples = new List<string>();
            int n = 0;
            foreach (KeyValuePair<string, string[]> owner in owners)
            {
                foreach (string key in owner.Value)
                {
                    string i = n++.ToString(CultureInfo.InvariantCulture);
                    parms["?h" + i] = HashOf(key);
                    parms["?o" + i] = owner.Key;
                    tuples.Add("(?set, ?h" + i + ", ?o" + i + ", UNIX_TIMESTAMP())");
                }
            }

            if (tuples.Count == 0)
                return 0;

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

    /// <summary>An account's id with the first and the last name it is stored with.</summary>
    public sealed record AccountNameRow(string Id, string FirstName, string LastName);
}
