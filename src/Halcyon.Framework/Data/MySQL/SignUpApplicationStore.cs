using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Halcyon.Data.SimpleDB;
using MySqlConnector;

namespace Halcyon.Data.MySQL
{
    /// <summary>Where an application is (ADR 0051 decision 6): waiting for an operator, approved (its code is an invitation for that one name) or rejected. The numbers are the column's.</summary>
    public enum ApplicationState
    {
        Waiting = 1,
        Approved = 2,
        Rejected = 3,
    }

    /// <summary>Which applications a list means.</summary>
    public enum ApplicationStateFilter
    {
        All,
        Waiting,
        Approved,
        Rejected,
    }

    /// <summary>
    /// An application to store: the hash of its code (never the code), the name as an account would be stored (composed, a first name alone being the placeholder last name), the hashes of the name's two skeleton keys, the
    /// operator's note and how long it waits. No password and no address.
    /// </summary>
    public sealed record NewApplication(Guid Id, string CodeHash, string FirstName, string LastName, string KeyA, string KeyB, string Note, long LifetimeSeconds);

    /// <summary>An application as a list shows it: never the code and never its hash.</summary>
    public sealed record ApplicationRow(Guid Id, string FirstName, string LastName, string Note, long Applied, long Expires, ApplicationState State, long Decided, Guid? DecidedBy);

    /// <summary>Which applications a bulk action means: those in a state (only <see cref="ApplicationStateFilter.Waiting"/> can be rejected), applied after and before a time (seconds since the epoch, both exclusive).</summary>
    public sealed record ApplicationFilter(ApplicationStateFilter State, long? AppliedBefore = null, long? AppliedAfter = null);

    public sealed record ApplicationPage(IReadOnlyList<ApplicationRow> Items, string Next);

    public enum ApplicationApplyResult
    {
        Stored,
        /// <summary>Another live application holds the name or a look-alike of it.</summary>
        NameHeld,
        /// <summary>The queue is at its cap.</summary>
        Full,
    }

    public enum ApplicationDecideResult
    {
        /// <summary>The application changed state now.</summary>
        Decided,
        /// <summary>It was in that state already: nothing changed.</summary>
        AlreadyDecided,
        /// <summary>It was decided the other way.</summary>
        Conflict,
        /// <summary>No such application, or it lapsed.</summary>
        NotFound,
    }

    /// <summary>
    /// The table <c>signup_applications</c> of the core database (core upgrade 23, ADR 0051 decisions 6 and 15). An application is stored as the hash of its code, the name, the hashes of the name's two skeleton keys and the
    /// note: <b>no password and no address</b>. Every time is the database's own clock (<c>UNIX_TIMESTAMP()</c>), so that copies of the user server with clocks that differ agree. <b>A row that lapsed is ignored by every
    /// read</b> and is replaced by an application that wants its name, so nothing depends on the sweep. A decision is one conditional <c>UPDATE</c>; the cap on the queue is one conditional <c>INSERT</c>. Nothing here
    /// logs a name, a note, a code or a hash. The methods are virtual so that a test can stand in for the database.
    /// </summary>
    public class SignUpApplicationStore
    {
        // A row that has not lapsed.
        private const string Alive = "expires > UNIX_TIMESTAMP()";

        private const string Columns = "id, first_name, last_name, note, applied, expires, state, decided, decided_by";

        private readonly ConnectionFactory m_connections;

        /// <summary>For a test double.</summary>
        protected SignUpApplicationStore()
        {
        }

        /// <param name="coreConnection">The core database's connection string.</param>
        public SignUpApplicationStore(string coreConnection)
        {
            m_connections = new ConnectionFactory("MySQL", coreConnection);
        }

        private static string Text(Guid id)
        {
            return id.ToString("D");
        }

        private static ApplicationRow Row(Dictionary<string, string> r)
        {
            r.TryGetValue("decided_by", out string by);   // NULL while waiting: a null column is not in the row
            return new ApplicationRow(Guid.Parse(r["id"]), r["first_name"], r["last_name"], r["note"] ?? string.Empty, long.Parse(r["applied"], CultureInfo.InvariantCulture),
                long.Parse(r["expires"], CultureInfo.InvariantCulture), (ApplicationState)int.Parse(r["state"], CultureInfo.InvariantCulture), long.Parse(r["decided"], CultureInfo.InvariantCulture),
                string.IsNullOrEmpty(by) ? (Guid?)null : Guid.Parse(by));
        }

        /// <summary>
        /// Stores an application unless the name (or a look-alike) is held by a live one or the queue is full. A lapsed application that holds the name's keys or the code is deleted first. The cap is one conditional
        /// <c>INSERT</c> (waiting applications that have not lapsed, fewer than <paramref name="pendingMax"/>); two applications for the same name at once are told apart by the unique keys, one stored and the other
        /// <see cref="ApplicationApplyResult.NameHeld"/>. A deadlock between applicants is run again a few times, then thrown.
        /// </summary>
        public virtual ApplicationApplyResult Apply(NewApplication application, int pendingMax)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return TryApply(application, pendingMax);
                }
                catch (MySqlException e) when (attempt < 5 && (e.ErrorCode == MySqlErrorCode.LockDeadlock || e.ErrorCode == MySqlErrorCode.LockWaitTimeout))
                {
                    Thread.Sleep(Random.Shared.Next(5, 40) * attempt);
                }
            }
        }

        private ApplicationApplyResult TryApply(NewApplication a, int pendingMax)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                // Statements of their own, not one transaction: a transaction would hold the gaps its first statement looked at until it ended, and two applicants would wait on each other.
                Dictionary<string, object> keys = new Dictionary<string, object> { ["?a"] = a.KeyA, ["?b"] = a.KeyB, ["?hash"] = a.CodeHash };
                conn.QueryNoResults("DELETE FROM signup_applications WHERE NOT (" + Alive + ") AND (key_a IN (?a, ?b) OR key_b IN (?a, ?b) OR code_hash = ?hash)", keys);

                if (conn.QueryWithResults("SELECT id FROM signup_applications WHERE key_a IN (?a, ?b) OR key_b IN (?a, ?b) OR code_hash = ?hash OR id = ?id LIMIT 1",
                    new Dictionary<string, object>(keys) { ["?id"] = Text(a.Id) }).Count > 0)
                {
                    return ApplicationApplyResult.NameHeld;
                }

                try
                {
                    int stored = conn.QueryNoResults(
                        "INSERT INTO signup_applications (id, code_hash, first_name, last_name, key_a, key_b, note, applied, expires, state, decided, decided_by) "
                        + "SELECT ?id, ?hash, ?first, ?last, ?a, ?b, ?note, UNIX_TIMESTAMP(), UNIX_TIMESTAMP() + ?life, 1, 0, NULL FROM DUAL "
                        + "WHERE (SELECT COUNT(*) FROM signup_applications WHERE state = 1 AND " + Alive + ") < ?max",
                        new Dictionary<string, object>
                        {
                            ["?id"] = Text(a.Id), ["?hash"] = a.CodeHash, ["?first"] = a.FirstName, ["?last"] = a.LastName, ["?a"] = a.KeyA, ["?b"] = a.KeyB,
                            ["?note"] = a.Note ?? string.Empty, ["?life"] = a.LifetimeSeconds, ["?max"] = pendingMax,
                        });
                    return stored > 0 ? ApplicationApplyResult.Stored : ApplicationApplyResult.Full;
                }
                catch (MySqlException e) when (e.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
                {
                    // Another application for the same name won the race.
                    return ApplicationApplyResult.NameHeld;
                }
            }
        }

        /// <summary>The application whose code has this hash, or null (none, or it lapsed).</summary>
        public virtual ApplicationRow FindByCodeHash(string codeHash)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT " + Columns + " FROM signup_applications WHERE code_hash = ?hash AND " + Alive, new Dictionary<string, object> { ["?hash"] = codeHash ?? string.Empty });
                return rows.Count == 0 ? null : Row(rows[0]);
            }
        }

        /// <summary>The hash of the application's code (what approval turns into an invitation's), or null for none or a lapsed one. It never leaves the server's own code.</summary>
        public virtual string CodeHashOf(Guid id)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT code_hash FROM signup_applications WHERE id = ?id AND " + Alive, new Dictionary<string, object> { ["?id"] = Text(id) });
                return rows.Count == 0 ? null : rows[0]["code_hash"];
            }
        }

        public virtual ApplicationRow Find(Guid id)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT " + Columns + " FROM signup_applications WHERE id = ?id AND " + Alive, new Dictionary<string, object> { ["?id"] = Text(id) });
                return rows.Count == 0 ? null : Row(rows[0]);
            }
        }

        /// <summary>One page, oldest first, of the applications in a state that have not lapsed: <paramref name="after"/> is the id the last page ended at. An unknown <paramref name="after"/> is the end.</summary>
        public virtual ApplicationPage List(ApplicationStateFilter state, int limit, string after)
        {
            Dictionary<string, object> parms = new Dictionary<string, object>();
            string where = Alive;
            if (state != ApplicationStateFilter.All)
            {
                where += " AND state = ?state";
                parms["?state"] = (int)state;
            }

            using (ISimpleDB conn = m_connections.GetConnection())
            {
                if (!string.IsNullOrEmpty(after))
                {
                    List<Dictionary<string, string>> anchor = conn.QueryWithResults("SELECT applied FROM signup_applications WHERE id = ?after", new Dictionary<string, object> { ["?after"] = after });
                    if (anchor.Count == 0)
                        return new ApplicationPage(new List<ApplicationRow>(), null);
                    parms["?afterApplied"] = long.Parse(anchor[0]["applied"], CultureInfo.InvariantCulture);
                    parms["?afterId"] = after;
                    where += " AND (applied > ?afterApplied OR (applied = ?afterApplied AND id > ?afterId))";
                }

                parms["?limit"] = limit + 1;
                List<ApplicationRow> rows = conn.QueryWithResults("SELECT " + Columns + " FROM signup_applications WHERE " + where + " ORDER BY applied, id LIMIT ?limit", parms).Select(Row).ToList();
                string next = rows.Count > limit ? Text(rows[limit - 1].Id) : null;
                return new ApplicationPage(rows.Take(limit).ToList(), next);
            }
        }

        public virtual ApplicationDecideResult Approve(Guid id, Guid by, long keepSeconds)
        {
            return Decide(id, by, keepSeconds, ApplicationState.Approved);
        }

        public virtual ApplicationDecideResult Reject(Guid id, Guid by, long keepSeconds)
        {
            return Decide(id, by, keepSeconds, ApplicationState.Rejected);
        }

        /// <summary>One conditional update from waiting to the state; when it changed nothing, what the row is now says whether it was decided this way already or the other way.</summary>
        private ApplicationDecideResult Decide(Guid id, Guid by, long keepSeconds, ApplicationState to)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                int changed = conn.QueryNoResults(
                    "UPDATE signup_applications SET state = ?to, decided = UNIX_TIMESTAMP(), decided_by = ?by, expires = UNIX_TIMESTAMP() + ?keep WHERE id = ?id AND state = 1 AND " + Alive,
                    new Dictionary<string, object> { ["?to"] = (int)to, ["?by"] = Text(by), ["?keep"] = keepSeconds, ["?id"] = Text(id) });
                if (changed > 0)
                    return ApplicationDecideResult.Decided;

                List<Dictionary<string, string>> now = conn.QueryWithResults("SELECT state FROM signup_applications WHERE id = ?id AND " + Alive, new Dictionary<string, object> { ["?id"] = Text(id) });
                if (now.Count == 0)
                    return ApplicationDecideResult.NotFound;
                return int.Parse(now[0]["state"], CultureInfo.InvariantCulture) == (int)to ? ApplicationDecideResult.AlreadyDecided : ApplicationDecideResult.Conflict;
            }
        }

        /// <summary>Rejects up to <paramref name="limit"/> waiting applications the filter names, each by the one conditional update of <see cref="Reject"/>; returns the ids it rejected.</summary>
        public virtual IReadOnlyList<Guid> RejectWaiting(ApplicationFilter filter, Guid by, long keepSeconds, int limit)
        {
            if (filter == null)
                throw new ArgumentNullException(nameof(filter));
            if (filter.State != ApplicationStateFilter.Waiting)
                throw new ArgumentException("Only waiting applications can be rejected.", nameof(filter));

            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return TryRejectWaiting(filter, by, keepSeconds, Math.Max(1, limit));
                }
                catch (MySqlException e) when (attempt < 8 && (e.ErrorCode == MySqlErrorCode.LockDeadlock || e.ErrorCode == MySqlErrorCode.LockWaitTimeout))
                {
                    // Another copy rejected or approved some of the same rows at the same moment: nothing here was changed (the transaction rolled back); look again.
                    Thread.Sleep(Random.Shared.Next(5, 40) * attempt);
                }
            }
        }

        private IReadOnlyList<Guid> TryRejectWaiting(ApplicationFilter filter, Guid by, long keepSeconds, int limit)
        {
            string where = "state = 1 AND " + Alive;
            Dictionary<string, object> parms = new Dictionary<string, object>();
            if (filter.AppliedBefore.HasValue)
            {
                where += " AND applied < ?before";
                parms["?before"] = filter.AppliedBefore.Value;
            }

            if (filter.AppliedAfter.HasValue)
            {
                where += " AND applied > ?after";
                parms["?after"] = filter.AppliedAfter.Value;
            }

            parms["?limit"] = limit;
            using (ISimpleDB conn = m_connections.GetConnection())
            using (ITransaction transaction = conn.BeginTransaction())
            {
                // The rows are locked as they are chosen, so the ones this returns are exactly the ones it changed.
                List<string> ids = conn.QueryWithResults("SELECT id FROM signup_applications WHERE " + where + " ORDER BY applied, id LIMIT ?limit FOR UPDATE", parms).Select(r => r["id"]).ToList();
                if (ids.Count == 0)
                    return new List<Guid>();

                Dictionary<string, object> update = new Dictionary<string, object> { ["?by"] = Text(by), ["?keep"] = keepSeconds };
                List<string> marks = new List<string>();
                for (int i = 0; i < ids.Count; i++)
                {
                    marks.Add("?id" + i.ToString(CultureInfo.InvariantCulture));
                    update[marks[i]] = ids[i];
                }

                conn.QueryNoResults(
                    "UPDATE signup_applications SET state = 3, decided = UNIX_TIMESTAMP(), decided_by = ?by, expires = UNIX_TIMESTAMP() + ?keep WHERE id IN (" + string.Join(", ", marks) + ") AND state = 1",
                    update);
                transaction.Commit();
                return ids.Select(Guid.Parse).ToList();
            }
        }

        /// <summary>Deletes one application; true when there was one (finishing the account, or the name was taken meanwhile).</summary>
        public virtual bool Delete(Guid id)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryNoResults("DELETE FROM signup_applications WHERE id = ?id", new Dictionary<string, object> { ["?id"] = Text(id) }) > 0;
            }
        }

        /// <summary>Deletes the applications that lapsed, at most <paramref name="limit"/> of them; returns how many. Safe on every copy at once.</summary>
        public virtual int Sweep(int limit)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryNoResults("DELETE FROM signup_applications WHERE NOT (" + Alive + ") ORDER BY expires LIMIT " + Math.Max(1, limit).ToString(CultureInfo.InvariantCulture));
            }
        }

        /// <summary>How many applications are waiting and have not lapsed: what the cap counts.</summary>
        public virtual int PendingCount()
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return int.Parse(conn.QueryWithResults("SELECT COUNT(*) AS n FROM signup_applications WHERE state = 1 AND " + Alive)[0]["n"], CultureInfo.InvariantCulture);
            }
        }
    }
}
