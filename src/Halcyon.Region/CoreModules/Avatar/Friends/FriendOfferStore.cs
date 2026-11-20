// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Globalization;
using Halcyon.Data.SimpleDB;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.Friends
{
    /// <summary>
    /// The table <c>friend_offers</c> (core upgrade 17, <c>docs/invitations.md</c>): the friendship offers that wait for an answer, one row per (recipient, offering account), in the grid's core
    /// database so that every region reads the same offers. A friendship needs an offer on record: <see cref="Record"/> when it is made, <see cref="TryTake"/> when it is answered. The answer
    /// is the statement's row count (<c>DELETE ... WHERE to_agent_id = ? AND from_agent_id = ? AND offered_at &gt; ?</c>), so an offer is answered once however many regions or requests race
    /// for it, only by the account it was made to, and never after its life. Time is the database's (<c>UNIX_TIMESTAMP()</c>), so regions whose clocks differ agree.
    /// </summary>
    public sealed class FriendOfferStore
    {
        private readonly ConnectionFactory m_factory;

        public FriendOfferStore(ConnectionFactory factory) { m_factory = factory; }

        /// <summary>Whether the core database has the <c>friend_offers</c> table (core upgrade 17 has been run). A region asks once, when it loads.</summary>
        public bool TableExists()
        {
            using (ISimpleDB db = m_factory.GetConnection())
            {
                List<Dictionary<string, string>> rows = db.QueryWithResults("SELECT COUNT(*) AS n FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'friend_offers'");
                return rows.Count > 0 && long.Parse(rows[0]["n"], CultureInfo.InvariantCulture) > 0;
            }
        }

        /// <summary>
        /// Writes (or renews) the offer from <paramref name="from"/> to <paramref name="to"/>, drops that recipient's expired offers and, when the recipient holds more than
        /// <paramref name="maxPerRecipient"/>, the oldest of the others: the new offer is never the one that goes. An offer to oneself or involving the null id is not written.
        /// </summary>
        public void Record(UUID from, UUID to, int ttlSeconds, int maxPerRecipient)
        {
            if (from == to || from == UUID.Zero || to == UUID.Zero)
                return;

            Dictionary<string, object> parms = new Dictionary<string, object>
            {
                ["?from"] = from.ToString(),
                ["?to"] = to.ToString(),
                ["?ttl"] = ttlSeconds,
            };

            using (ISimpleDB db = m_factory.GetConnection())
            {
                db.QueryNoResults(
                    "INSERT INTO friend_offers (to_agent_id, from_agent_id, offered_at) VALUES (?to, ?from, UNIX_TIMESTAMP()) ON DUPLICATE KEY UPDATE offered_at = UNIX_TIMESTAMP()", parms);
                db.QueryNoResults("DELETE FROM friend_offers WHERE to_agent_id = ?to AND offered_at <= UNIX_TIMESTAMP() - ?ttl", parms);

                // Keep the newest (maxPerRecipient - 1) of the other offers; the new one is the last.
                parms["?keep"] = Math.Max(0, maxPerRecipient - 1);
                List<Dictionary<string, string>> excess = db.QueryWithResults(
                    "SELECT from_agent_id FROM friend_offers WHERE to_agent_id = ?to AND from_agent_id <> ?from ORDER BY offered_at DESC, from_agent_id LIMIT 18446744073709551615 OFFSET ?keep", parms);
                foreach (Dictionary<string, string> row in excess)
                {
                    parms["?old"] = row["from_agent_id"];
                    db.QueryNoResults("DELETE FROM friend_offers WHERE to_agent_id = ?to AND from_agent_id = ?old", parms);
                }

                // The same for the sender: an account cannot make offers to any number of recipients and leave a row for each. The newest (maxPerRecipient - 1) of its other offers stay.
                List<Dictionary<string, string>> sent = db.QueryWithResults(
                    "SELECT to_agent_id FROM friend_offers WHERE from_agent_id = ?from AND to_agent_id <> ?to ORDER BY offered_at DESC, to_agent_id LIMIT 18446744073709551615 OFFSET ?keep", parms);
                foreach (Dictionary<string, string> row in sent)
                {
                    parms["?old"] = row["to_agent_id"];
                    db.QueryNoResults("DELETE FROM friend_offers WHERE from_agent_id = ?from AND to_agent_id = ?old", parms);
                }
            }
        }

        /// <summary>
        /// Answers the offer made to <paramref name="to"/> by <paramref name="from"/>: true, and the offer is gone, when there was one that has not expired; false when there was none (never made,
        /// made to someone else, already answered, expired), in which case nothing is written. One statement: of any number of answers made at the same moment exactly one is true.
        /// </summary>
        public bool TryTake(UUID to, UUID from, int ttlSeconds)
        {
            if (from == to || from == UUID.Zero || to == UUID.Zero)
                return false;

            Dictionary<string, object> parms = new Dictionary<string, object>
            {
                ["?from"] = from.ToString(),
                ["?to"] = to.ToString(),
                ["?ttl"] = ttlSeconds,
            };

            using (ISimpleDB db = m_factory.GetConnection())
                return db.QueryNoResults("DELETE FROM friend_offers WHERE to_agent_id = ?to AND from_agent_id = ?from AND offered_at > UNIX_TIMESTAMP() - ?ttl", parms) > 0;
        }

        /// <summary>Deletes expired offers, at most <paramref name="limit"/> rows; returns how many went. The same statement is safe to run from every region at once.</summary>
        public int DeleteExpired(int ttlSeconds, int limit)
        {
            Dictionary<string, object> parms = new Dictionary<string, object> { ["?ttl"] = ttlSeconds, ["?limit"] = limit };
            using (ISimpleDB db = m_factory.GetConnection())
                return db.QueryNoResults("DELETE FROM friend_offers WHERE offered_at <= UNIX_TIMESTAMP() - ?ttl LIMIT ?limit", parms);
        }
    }
}
