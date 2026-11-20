// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Halcyon.Data.SimpleDB;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.DisplayNames
{
    /// <summary>What the grid holds about one account's names.</summary>
    public sealed class AgentNames
    {
        public UUID Id;
        /// <summary>The account's first and last name (the <c>users</c> row): the legacy name.</summary>
        public string First, Last;
        /// <summary>The display name the resident set; empty when they have none (their legacy name shows).</summary>
        public string StoredDisplayName = string.Empty;
        /// <summary>When the next change is allowed, seconds since the epoch by the database's clock; 0 when never changed. <see cref="DisplayNameStore.BlockedAt"/> or more: changes are blocked for this account.</summary>
        public long NextChangeAt;
        /// <summary>The database's clock when this was read, seconds since the epoch.</summary>
        public long Now;

        public string LegacyName { get { return DisplayNameRules.LegacyName(First, Last); } }

        /// <summary>What a viewer shows as the display name: the stored one, or the legacy name.</summary>
        public string EffectiveDisplayName { get { return StoredDisplayName.Length > 0 ? StoredDisplayName : LegacyName; } }

        public bool IsDefault { get { return StoredDisplayName.Length == 0; } }

        public bool IsBlocked { get { return NextChangeAt >= DisplayNameStore.BlockedAt; } }
    }

    /// <summary>
    /// The table <c>display_names</c> (core upgrade 16): one row per account that has ever changed its display name, in the grid's core database, so every region reads the same names at once. The
    /// <c>users</c> table is read for the legacy names and never written. Every write is one conditional statement, so any number of regions may race: the statement's row count says whether this
    /// one won. Time is the database's (<c>UNIX_TIMESTAMP()</c>), so regions whose clocks differ agree on when a change is allowed.
    /// </summary>
    public sealed class DisplayNameStore
    {
        /// <summary>
        /// A <c>next_change_at</c> of this value or more means an operator blocked the account's changes. It is the largest value the column holds, which the viewer reads as "blocked for good"
        /// (a date more than a year away: <c>LLPanelProfileSecondLife::onAvatarNameCacheSetName</c>).
        /// </summary>
        public const long BlockedAt = 4294967295L;

        private readonly ConnectionFactory m_factory;

        public DisplayNameStore(ConnectionFactory factory) { m_factory = factory; }

        /// <summary>Whether the core database has the <c>display_names</c> table (core upgrade 16 has been run). A region asks once, when it loads.</summary>
        public bool TableExists()
        {
            using (ISimpleDB db = m_factory.GetConnection())
            {
                List<Dictionary<string, string>> rows = db.QueryWithResults("SELECT COUNT(*) AS n FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'display_names'");
                return rows.Count > 0 && long.Parse(rows[0]["n"], CultureInfo.InvariantCulture) > 0;
            }
        }

        /// <summary>The names of up to a few hundred accounts, in two reads. An id with no account is not in the result.</summary>
        public Dictionary<UUID, AgentNames> Lookup(IReadOnlyCollection<UUID> ids)
        {
            Dictionary<UUID, AgentNames> found = new Dictionary<UUID, AgentNames>();
            if (ids.Count == 0)
                return found;

            Dictionary<string, object> parms = new Dictionary<string, object>();
            StringBuilder list = new StringBuilder();
            int n = 0;
            foreach (UUID id in ids)
            {
                string key = "?i" + n++;
                parms[key] = id.ToString();
                if (list.Length > 0)
                    list.Append(',');
                list.Append(key);
            }

            using (ISimpleDB db = m_factory.GetConnection())
            {
                foreach (Dictionary<string, string> row in db.QueryWithResults(
                    "SELECT UUID, username, lastname, UNIX_TIMESTAMP() AS now FROM users WHERE UUID IN (" + list + ")", parms))
                {
                    if (!UUID.TryParse(row["UUID"], out UUID id))
                        continue;
                    found[id] = new AgentNames
                    {
                        Id = id,
                        First = row["username"],
                        Last = row["lastname"],
                        Now = long.Parse(row["now"], CultureInfo.InvariantCulture),
                    };
                }

                if (found.Count == 0)
                    return found;

                foreach (Dictionary<string, string> row in db.QueryWithResults(
                    "SELECT agent_id, display_name, next_change_at FROM display_names WHERE agent_id IN (" + list + ")", parms))
                {
                    if (UUID.TryParse(row["agent_id"], out UUID id) && found.TryGetValue(id, out AgentNames names))
                    {
                        names.StoredDisplayName = row["display_name"] ?? string.Empty;
                        names.NextChangeAt = long.Parse(row["next_change_at"], CultureInfo.InvariantCulture);
                    }
                }
            }

            return found;
        }

        /// <summary>
        /// The ids of up to <paramref name="limit"/> accounts whose display name starts with <paramref name="prefix"/> (case and accent blind, as the column compares). The prefix is escaped for LIKE, so
        /// a resident's "%" or "_" is a character and not a pattern. An account with no display name is not listed (its legacy name is what the legacy search finds). <b>The column is not indexed</b>, so this reads
        /// the table: it holds a row for each account that ever changed its name, and the capability that asks is rate limited.
        /// </summary>
        public IReadOnlyList<UUID> FindByDisplayNamePrefix(string prefix, int limit)
        {
            List<UUID> ids = new List<UUID>();
            if (string.IsNullOrEmpty(prefix) || limit < 1)
                return ids;

            // '|' is the escape character, named in the statement, so the SQL mode does not change what it means.
            string pattern = prefix.Replace("|", "||").Replace("%", "|%").Replace("_", "|_") + "%";
            Dictionary<string, object> parms = new Dictionary<string, object> { ["?pattern"] = pattern };

            using (ISimpleDB db = m_factory.GetConnection())
            {
                foreach (Dictionary<string, string> row in db.QueryWithResults(
                    "SELECT agent_id FROM display_names WHERE display_name <> '' AND display_name LIKE ?pattern ESCAPE '|' LIMIT " + limit.ToString(CultureInfo.InvariantCulture), parms))
                {
                    if (UUID.TryParse(row["agent_id"], out UUID id))
                        ids.Add(id);
                }
            }
            return ids;
        }

        /// <summary>One account's names, or null when there is no such account.</summary>
        public AgentNames Get(UUID id)
        {
            return Lookup(new[] { id }).TryGetValue(id, out AgentNames names) ? names : null;
        }

        /// <summary>
        /// Sets the display name and starts the wait before the next change, when the account's stored name is still <paramref name="expectedStored"/> and the wait is over. False when another
        /// change got there first or the wait is not over: nothing was written.
        /// </summary>
        public bool TrySet(UUID id, string expectedStored, string name, int intervalSeconds)
        {
            Dictionary<string, object> parms = new Dictionary<string, object>
            {
                ["?id"] = id.ToString(),
                ["?expected"] = expectedStored,
                ["?name"] = name,
                ["?interval"] = intervalSeconds,
            };

            using (ISimpleDB db = m_factory.GetConnection())
            {
                db.QueryNoResults("INSERT IGNORE INTO display_names (agent_id, display_name, changed_at, next_change_at) VALUES (?id, '', 0, 0)", parms);
                return db.QueryNoResults(
                    "UPDATE display_names SET display_name = ?name, changed_at = UNIX_TIMESTAMP(), next_change_at = UNIX_TIMESTAMP() + ?interval " +
                    "WHERE agent_id = ?id AND display_name = ?expected AND next_change_at <= UNIX_TIMESTAMP()", parms) > 0;
            }
        }

        /// <summary>
        /// Takes the display name away (the legacy name shows again) without touching the wait: a resident cannot change, reset and change again to get round it. False when another change got
        /// there first or an operator blocked the account.
        /// </summary>
        public bool TryReset(UUID id, string expectedStored)
        {
            Dictionary<string, object> parms = new Dictionary<string, object>
            {
                ["?id"] = id.ToString(),
                ["?expected"] = expectedStored,
                ["?blocked"] = BlockedAt,
            };

            using (ISimpleDB db = m_factory.GetConnection())
                return db.QueryNoResults("UPDATE display_names SET display_name = '' WHERE agent_id = ?id AND display_name = ?expected AND next_change_at < ?blocked", parms) > 0;
        }
    }
}
