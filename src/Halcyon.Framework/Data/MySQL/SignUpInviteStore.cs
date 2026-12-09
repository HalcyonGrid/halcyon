using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Halcyon.Data.SimpleDB;
using MySqlConnector;

namespace Halcyon.Data.MySQL
{
    /// <summary>What a code can still do, at a moment (ADR 0051 decision 5): the first that applies of revoked, used up, expired, partly used, live.</summary>
    public enum InviteState
    {
        Live,
        PartlyUsed,
        UsedUp,
        Expired,
        Revoked,
    }

    /// <summary>The one definition of a code's state in code (the SQL of the store says the same in its predicates).</summary>
    public static class InviteStates
    {
        /// <summary>The state at <paramref name="now"/> (seconds since the epoch): revoked first, then used up, expired, partly used, live. <paramref name="expires"/> 0 is "never"; <paramref name="maxUses"/> null is unlimited.</summary>
        public static InviteState Of(long revoked, int uses, int? maxUses, long expires, long now)
        {
            if (revoked > 0)
                return InviteState.Revoked;
            if (maxUses != null && uses >= maxUses.Value)
                return InviteState.UsedUp;
            if (expires > 0 && expires <= now)
                return InviteState.Expired;
            return uses > 0 ? InviteState.PartlyUsed : InviteState.Live;
        }

        /// <summary>The word the admin API, the account service and the commands use for a state: <c>live</c>, <c>partly_used</c>, <c>used_up</c>, <c>expired</c>, <c>revoked</c>.</summary>
        public static string Word(InviteState state)
        {
            switch (state)
            {
                case InviteState.PartlyUsed: return "partly_used";
                case InviteState.UsedUp: return "used_up";
                case InviteState.Expired: return "expired";
                case InviteState.Revoked: return "revoked";
                default: return "live";
            }
        }

        /// <summary>True for a state in which a code can still be used: live and partly used.</summary>
        public static bool CanBeUsed(InviteState state)
        {
            return state == InviteState.Live || state == InviteState.PartlyUsed;
        }
    }

    /// <summary>The state a bulk action or a list chooses by; <see cref="All"/> is every state.</summary>
    public enum InviteStateFilter
    {
        All,
        Live,
        PartlyUsed,
        UsedUp,
        Expired,
        Revoked,
    }

    /// <summary>Which codes a list or a bulk action means: those in a state, made by one account, made before a time (seconds since the epoch).</summary>
    public sealed record InviteFilter(InviteStateFilter State, Guid? CreatedBy = null, long? CreatedBefore = null);

    /// <summary>A code to store: only its hash. <see cref="Expires"/> is a time in seconds since the epoch, 0 for none; <see cref="MaxUses"/> is null for unlimited.</summary>
    public sealed record NewInvite(Guid Id, string CodeHash, Guid CreatedBy, long Created, long Expires, int? MaxUses, string Label, string ForFirst, string ForLast);

    /// <summary>A code as a list shows it: never the code, never its hash.</summary>
    public sealed record InviteRow(Guid Id, Guid CreatedBy, long Created, long Expires, int? MaxUses, int Uses, long Revoked, string Label, string ForFirst, string ForLast, InviteState State);

    public sealed record InvitePage(IReadOnlyList<InviteRow> Items, string Next);

    public enum InviteRevokeResult
    {
        Revoked,
        /// <summary>The code was ended already (revoked, used up or expired): nothing changed.</summary>
        AlreadyEnded,
        NotFound,
    }

    public enum InviteClearResult
    {
        Cleared,
        /// <summary>The code can still be used: revoke it first (only a code that can no longer be used is cleared).</summary>
        StillUsable,
        NotFound,
    }

    /// <summary>How many codes, and how many use records with them, an action removed.</summary>
    public sealed record InviteClearCount(int Codes, int Uses);

    /// <summary>
    /// The tables <c>signup_invites</c> and <c>signup_invite_uses</c> of the core database (core upgrade 22, ADR 0051 decisions 5 and 15). A code is stored as the SHA-256 of the code and nothing else that could
    /// give it back; <see cref="InviteRow"/> and every answer of the store have no code and no hash. The one state a code has is the first that applies of revoked, used up, expired, partly used, live
    /// (<see cref="InviteStates.Of"/>; the predicates below say the same in SQL, evaluated by the database's own clock, <c>UNIX_TIMESTAMP()</c>, so that copies of the user server with clocks that differ agree).
    /// <b>A use is one conditional statement</b> (<see cref="TryUse"/>): the count is raised only where the code is not revoked, not used up and not expired, so that however many sign-ups race, no more than the code's
    /// uses are taken. Nothing here logs a code, a hash or a name. The methods are virtual so that a test can stand in for the database.
    /// </summary>
    public class SignUpInviteStore
    {
        /// <summary>The most codes one statement of a bulk clear or a sweep deletes (and so how long its locks are held).</summary>
        private const int Batch = 500;

        // The predicates of the states, over the columns of signup_invites (no alias).
        private const string Usable = "(revoked = 0 AND (max_uses IS NULL OR uses < max_uses) AND (expires = 0 OR expires > UNIX_TIMESTAMP()))";
        private const string UsedUpNow = "(revoked = 0 AND max_uses IS NOT NULL AND uses >= max_uses)";
        private const string ExpiredNow = "(revoked = 0 AND (max_uses IS NULL OR uses < max_uses) AND expires > 0 AND expires <= UNIX_TIMESTAMP())";

        private readonly ConnectionFactory m_connections;

        /// <summary>For a test double.</summary>
        protected SignUpInviteStore()
        {
        }

        /// <param name="coreConnection">The core database's connection string.</param>
        public SignUpInviteStore(string coreConnection)
        {
            m_connections = new ConnectionFactory("MySQL", coreConnection);
        }

        private static string Text(Guid id)
        {
            return id.ToString("D");
        }

        private static string StatePredicate(InviteStateFilter state)
        {
            switch (state)
            {
                case InviteStateFilter.Live: return Usable + " AND uses = 0";
                case InviteStateFilter.PartlyUsed: return Usable + " AND uses > 0";
                case InviteStateFilter.UsedUp: return UsedUpNow;
                case InviteStateFilter.Expired: return ExpiredNow;
                case InviteStateFilter.Revoked: return "revoked > 0";
                default: return "1 = 1";
            }
        }

        /// <summary>The conditions a filter says, as one SQL fragment over the table's columns, with its parameters.</summary>
        private static string Where(InviteFilter filter, Dictionary<string, object> parms)
        {
            List<string> conditions = new List<string> { "(" + StatePredicate(filter.State) + ")" };
            if (filter.CreatedBy != null)
            {
                conditions.Add("created_by = ?filterBy");
                parms["?filterBy"] = Text(filter.CreatedBy.Value);
            }

            if (filter.CreatedBefore != null)
            {
                conditions.Add("created < ?filterBefore");
                parms["?filterBefore"] = filter.CreatedBefore.Value;
            }

            return string.Join(" AND ", conditions);
        }

        private static string InList(IReadOnlyList<string> ids, Dictionary<string, object> parms)
        {
            List<string> markers = new List<string>();
            for (int i = 0; i < ids.Count; i++)
            {
                string name = "?id" + i.ToString(CultureInfo.InvariantCulture);
                parms[name] = ids[i];
                markers.Add(name);
            }

            return string.Join(", ", markers);
        }

        private const string Columns = "id, created_by, created, expires, IFNULL(max_uses, -1) AS max_uses, uses, revoked, label, for_first, for_last, UNIX_TIMESTAMP() AS db_now";

        private static InviteRow Row(Dictionary<string, string> r)
        {
            long now = long.Parse(r["db_now"], CultureInfo.InvariantCulture);
            long expires = long.Parse(r["expires"], CultureInfo.InvariantCulture);
            long revoked = long.Parse(r["revoked"], CultureInfo.InvariantCulture);
            int uses = int.Parse(r["uses"], CultureInfo.InvariantCulture);
            long rawMax = long.Parse(r["max_uses"], CultureInfo.InvariantCulture);
            int? maxUses = rawMax < 0 ? null : (int)rawMax;
            return new InviteRow(Guid.Parse(r["id"]), Guid.Parse(r["created_by"]), long.Parse(r["created"], CultureInfo.InvariantCulture), expires, maxUses, uses, revoked,
                r["label"] ?? string.Empty, r["for_first"] ?? string.Empty, r["for_last"] ?? string.Empty, InviteStates.Of(revoked, uses, maxUses, expires, now));
        }

        /// <summary>Stores a code (its hash). Throws on a hash or an id already there (the unique keys).</summary>
        public virtual void Make(NewInvite invite)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                conn.QueryNoResults(
                    "INSERT INTO signup_invites (id, code_hash, created_by, created, expires, max_uses, uses, revoked, label, for_first, for_last) VALUES (?id, ?hash, ?by, ?created, ?expires, ?max, 0, 0, ?label, ?first, ?last)",
                    new Dictionary<string, object>
                    {
                        ["?id"] = Text(invite.Id),
                        ["?hash"] = invite.CodeHash,
                        ["?by"] = Text(invite.CreatedBy),
                        ["?created"] = invite.Created,
                        ["?expires"] = invite.Expires,
                        ["?max"] = (object)invite.MaxUses ?? DBNull.Value,
                        ["?label"] = invite.Label ?? string.Empty,
                        ["?first"] = invite.ForFirst ?? string.Empty,
                        ["?last"] = invite.ForLast ?? string.Empty,
                    });
            }
        }

        /// <summary>
        /// Takes one use of the code with this hash, or null for a code that cannot be used (not there, revoked, used up, expired, or for another name: all alike). One conditional <c>UPDATE</c>: the use is taken or it is
        /// not, whatever else runs at the same time. A code bound to a name serves only that exact spelling: compared ordinally (<c>utf8mb4_bin</c>, not the column's case and accent folding), because an account is stored with
        /// the case and the letters it was made with (ADR 0044: the skeleton keys are for uniqueness, not for the name) and an approval is for the name an operator saw. <paramref name="forFirst"/> and
        /// <paramref name="forLast"/> are the name an account would be stored with, composed to NFC as the name rules do (the caller does it).
        /// </summary>
        public virtual Guid? TryUse(string codeHash, string forFirst, string forLast)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                Dictionary<string, object> parms = new Dictionary<string, object> { ["?hash"] = codeHash ?? string.Empty, ["?first"] = forFirst ?? string.Empty, ["?last"] = forLast ?? string.Empty };
                int taken = conn.QueryNoResults(
                    "UPDATE signup_invites SET uses = uses + 1 WHERE code_hash = ?hash AND " + Usable + " AND (for_first = '' OR (for_first = ?first COLLATE utf8mb4_bin AND for_last = ?last COLLATE utf8mb4_bin))", parms);
                if (taken == 0)
                    return null;

                List<Dictionary<string, string>> found = conn.QueryWithResults("SELECT id FROM signup_invites WHERE code_hash = ?hash", new Dictionary<string, object> { ["?hash"] = codeHash });
                return found.Count == 0 ? null : Guid.Parse(found[0]["id"]);
            }
        }

        /// <summary>
        /// Stores a code only if its maker holds fewer than <paramref name="limit"/> unused codes that can still be used, in <b>one conditional statement</b>: the count and the insert cannot be separated by another call, so
        /// however many calls race, no more than the limit are made (review L7). False when the maker is at the limit. A deadlock between racing callers is run again a few times, then thrown.
        /// </summary>
        public virtual bool MakeWithinLimit(NewInvite invite, int limit)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using (ISimpleDB conn = m_connections.GetConnection())
                    {
                        return conn.QueryNoResults(
                            "INSERT INTO signup_invites (id, code_hash, created_by, created, expires, max_uses, uses, revoked, label, for_first, for_last) "
                            + "SELECT ?id, ?hash, ?by, ?created, ?expires, ?max, 0, 0, ?label, ?first, ?last FROM DUAL "
                            + "WHERE (SELECT COUNT(*) FROM signup_invites WHERE created_by = ?by AND uses = 0 AND " + Usable + ") < ?limit",
                            new Dictionary<string, object>
                            {
                                ["?id"] = Text(invite.Id),
                                ["?hash"] = invite.CodeHash,
                                ["?by"] = Text(invite.CreatedBy),
                                ["?created"] = invite.Created,
                                ["?expires"] = invite.Expires,
                                ["?max"] = (object)invite.MaxUses ?? DBNull.Value,
                                ["?label"] = invite.Label ?? string.Empty,
                                ["?first"] = invite.ForFirst ?? string.Empty,
                                ["?last"] = invite.ForLast ?? string.Empty,
                                ["?limit"] = limit,
                            }) > 0;
                    }
                }
                catch (MySqlException e) when (attempt < 8 && (e.ErrorCode == MySqlErrorCode.LockDeadlock || e.ErrorCode == MySqlErrorCode.LockWaitTimeout))
                {
                    Thread.Sleep(Random.Shared.Next(5, 40) * attempt);
                }
            }
        }

        /// <summary>Stops, by id, every one of these codes that can still be used (a partly used one too); returns how many. A code that has ended is left as it was. One conditional statement per batch.</summary>
        public virtual int RevokeMany(IReadOnlyList<Guid> ids)
        {
            if (ids == null || ids.Count == 0)
                return 0;

            int revoked = 0;
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                for (int start = 0; start < ids.Count; start += Batch)
                {
                    Dictionary<string, object> parms = new Dictionary<string, object>();
                    string markers = InList(ids.Skip(start).Take(Batch).Select(Text).ToList(), parms);
                    revoked += conn.QueryNoResults("UPDATE signup_invites SET revoked = UNIX_TIMESTAMP() WHERE id IN (" + markers + ") AND " + Usable, parms);
                }
            }

            return revoked;
        }

        /// <summary>Records who was made with a use already taken. Writing it twice for one account is one record.</summary>
        public virtual void RecordUse(Guid inviteId, Guid userId)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                conn.QueryNoResults("INSERT IGNORE INTO signup_invite_uses (invite_id, user_id, used) VALUES (?invite, ?user, UNIX_TIMESTAMP())",
                    new Dictionary<string, object> { ["?invite"] = Text(inviteId), ["?user"] = Text(userId) });
            }
        }

        /// <summary>Gives back a use taken for an account that was not made. Never below zero.</summary>
        public virtual void GiveBack(Guid inviteId)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                conn.QueryNoResults("UPDATE signup_invites SET uses = uses - 1 WHERE id = ?id AND uses > 0", new Dictionary<string, object> { ["?id"] = Text(inviteId) });
            }
        }

        public virtual InviteRow Find(Guid id)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT " + Columns + " FROM signup_invites WHERE id = ?id", new Dictionary<string, object> { ["?id"] = Text(id) });
                return rows.Count == 0 ? null : Row(rows[0]);
            }
        }

        /// <summary>One page, oldest first, of the codes the filter names: <paramref name="after"/> is the id the last page ended at. An unknown <paramref name="after"/> (a code cleared since) is the end.</summary>
        public virtual InvitePage List(InviteFilter filter, int limit, string after)
        {
            Dictionary<string, object> parms = new Dictionary<string, object>();
            string where = Where(filter, parms);
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                if (!string.IsNullOrEmpty(after))
                {
                    List<Dictionary<string, string>> anchor = conn.QueryWithResults("SELECT created FROM signup_invites WHERE id = ?after", new Dictionary<string, object> { ["?after"] = after });
                    if (anchor.Count == 0)
                        return new InvitePage(new List<InviteRow>(), null);
                    parms["?afterCreated"] = long.Parse(anchor[0]["created"], CultureInfo.InvariantCulture);
                    parms["?afterId"] = after;
                    where += " AND (created > ?afterCreated OR (created = ?afterCreated AND id > ?afterId))";
                }

                parms["?limit"] = limit + 1;
                List<InviteRow> rows = conn.QueryWithResults("SELECT " + Columns + " FROM signup_invites WHERE " + where + " ORDER BY created, id LIMIT ?limit", parms).Select(Row).ToList();
                string next = rows.Count > limit ? Text(rows[limit - 1].Id) : null;
                return new InvitePage(rows.Take(limit).ToList(), next);
            }
        }

        /// <summary>Stops a code that can still be used. With <paramref name="madeBy"/> only that account's codes are found.</summary>
        public virtual InviteRevokeResult Revoke(Guid id, Guid? madeBy)
        {
            Dictionary<string, object> parms = new Dictionary<string, object> { ["?id"] = Text(id) };
            string maker = "";
            if (madeBy != null)
            {
                maker = " AND created_by = ?by";
                parms["?by"] = Text(madeBy.Value);
            }

            using (ISimpleDB conn = m_connections.GetConnection())
            {
                if (conn.QueryNoResults("UPDATE signup_invites SET revoked = UNIX_TIMESTAMP() WHERE id = ?id" + maker + " AND " + Usable, parms) > 0)
                    return InviteRevokeResult.Revoked;
                return conn.QueryWithResults("SELECT id FROM signup_invites WHERE id = ?id" + maker, parms).Count > 0 ? InviteRevokeResult.AlreadyEnded : InviteRevokeResult.NotFound;
            }
        }

        /// <summary>Deletes one code that can no longer be used, with its records of uses. With <paramref name="madeBy"/> only that account's codes are found.</summary>
        public virtual InviteClearResult ClearOne(Guid id, Guid? madeBy)
        {
            Dictionary<string, object> parms = new Dictionary<string, object> { ["?id"] = Text(id) };
            string maker = "";
            if (madeBy != null)
            {
                maker = " AND created_by = ?by";
                parms["?by"] = Text(madeBy.Value);
            }

            using (ISimpleDB conn = m_connections.GetConnection())
            using (ITransaction transaction = conn.BeginTransaction())
            {
                List<Dictionary<string, string>> found = conn.QueryWithResults("SELECT IF(" + Usable + ", 1, 0) AS usable FROM signup_invites WHERE id = ?id" + maker + " FOR UPDATE", parms);
                if (found.Count == 0)
                    return InviteClearResult.NotFound;
                if (found[0]["usable"] == "1")
                    return InviteClearResult.StillUsable;

                conn.QueryNoResults("DELETE FROM signup_invite_uses WHERE invite_id = ?id", new Dictionary<string, object> { ["?id"] = Text(id) });
                conn.QueryNoResults("DELETE FROM signup_invites WHERE id = ?id", new Dictionary<string, object> { ["?id"] = Text(id) });
                transaction.Commit();
                return InviteClearResult.Cleared;
            }
        }

        /// <summary>Stops every code the filter names that can still be used (a partly used one too); returns how many. A code that has ended is left as it was.</summary>
        public virtual int Retire(InviteFilter filter)
        {
            Dictionary<string, object> parms = new Dictionary<string, object>();
            string where = Where(filter, parms);
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryNoResults("UPDATE signup_invites SET revoked = UNIX_TIMESTAMP() WHERE " + where + " AND " + Usable, parms);
            }
        }

        /// <summary>Deletes every code the filter names that can no longer be used, with its records of uses, a batch at a time; returns how many of each. A code that can still be used is never deleted.</summary>
        public virtual InviteClearCount Clear(InviteFilter filter)
        {
            Dictionary<string, object> filterParms = new Dictionary<string, object>();
            string where = Where(filter, filterParms) + " AND NOT " + Usable;
            return DeleteBatches(where, filterParms, int.MaxValue);
        }

        /// <summary>How many codes an account holds that have never been used and can still be: what a resident's limit counts.</summary>
        public virtual int HeldBy(Guid creator)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT COUNT(*) AS n FROM signup_invites WHERE created_by = ?by AND uses = 0 AND " + Usable, new Dictionary<string, object> { ["?by"] = Text(creator) });
                return int.Parse(rows[0]["n"], CultureInfo.InvariantCulture);
            }
        }

        /// <summary>
        /// Deletes the codes that ended more than <paramref name="historyDays"/> days ago, with their uses, at most <paramref name="limit"/> of them. A code ended when it was revoked, when its time passed or when its last use
        /// was taken, whichever was first. Safe to run on every copy of the server at once: each batch locks the rows it deletes.
        /// </summary>
        public virtual InviteClearCount Sweep(int historyDays, int limit)
        {
            const string Never = "9223372036854775807";
            string endedAt = "LEAST(IF(revoked > 0, revoked, " + Never + "), IF(expires > 0, expires, " + Never + "), IF(max_uses IS NOT NULL AND uses >= max_uses, IFNULL((SELECT MAX(u.used) FROM signup_invite_uses u WHERE u.invite_id = signup_invites.id), created), " + Never + "))";
            Dictionary<string, object> parms = new Dictionary<string, object> { ["?cutoff"] = (long)historyDays * 86400L };
            return DeleteBatches("NOT " + Usable + " AND " + endedAt + " < UNIX_TIMESTAMP() - ?cutoff", parms, limit);
        }

        private InviteClearCount DeleteBatches(string where, Dictionary<string, object> parms, int limit)
        {
            int codes = 0;
            int uses = 0;
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                while (codes < limit)
                {
                    int take = Math.Min(Batch, limit - codes);
                    Dictionary<string, object> batch = new Dictionary<string, object>(parms) { ["?take"] = take };
                    using (ITransaction transaction = conn.BeginTransaction())
                    {
                        List<string> ids = conn.QueryWithResults("SELECT id FROM signup_invites WHERE " + where + " ORDER BY id LIMIT ?take FOR UPDATE", batch).Select(r => r["id"]).ToList();
                        if (ids.Count == 0)
                            break;

                        Dictionary<string, object> idParms = new Dictionary<string, object>();
                        string markers = InList(ids, idParms);
                        uses += conn.QueryNoResults("DELETE FROM signup_invite_uses WHERE invite_id IN (" + markers + ")", idParms);
                        codes += conn.QueryNoResults("DELETE FROM signup_invites WHERE id IN (" + markers + ")", idParms);
                        transaction.Commit();
                        if (ids.Count < take)
                            break;
                    }
                }
            }

            return new InviteClearCount(codes, uses);
        }
    }
}
