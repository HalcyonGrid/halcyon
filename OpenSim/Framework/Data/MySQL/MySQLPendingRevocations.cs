using System;
using System.Collections.Generic;
using System.Globalization;
using Halcyon.Security;
using OpenSim.Data.SimpleDB;

namespace OpenSim.Data.MySQL
{
    /// <summary>
    /// The pending token revocations (review F4) in the core database's <c>adminapi_pending_revocations</c> table (core upgrade
    /// 4), so a revocation that could not reach the token store survives a restart of the process that tried it, and any
    /// process of the grid can finish it. One row per user, holding the latest time recorded (milliseconds since the Unix epoch,
    /// the clock of the process that made the permission change). Nothing here holds a name, a token or a hash.
    /// </summary>
    public sealed class MySQLPendingRevocations : IPendingRevocations
    {
        private readonly ConnectionFactory m_connections;

        /// <param name="connect">The core database's connection string.</param>
        public MySQLPendingRevocations(string connect)
        {
            m_connections = new ConnectionFactory("MySQL", connect);
        }

        public void Record(Guid userId, DateTimeOffset at)
        {
            Dictionary<string, object> parms = new Dictionary<string, object>
            {
                ["?user"] = userId.ToString("D"),
                ["?at"] = at.ToUnixTimeMilliseconds(),
            };

            // GREATEST keeps the later of two recordings for one user: a later time revokes everything an earlier one does.
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                conn.QueryNoResults(
                    "INSERT INTO adminapi_pending_revocations (userId, notBefore, recorded) VALUES (?user, ?at, UTC_TIMESTAMP()) "
                    + "ON DUPLICATE KEY UPDATE notBefore = GREATEST(notBefore, ?at)", parms);
            }
        }

        public IReadOnlyList<PendingRevocation> Load()
        {
            List<PendingRevocation> pending = new List<PendingRevocation>();
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                foreach (Dictionary<string, string> row in conn.QueryWithResults("SELECT userId, notBefore FROM adminapi_pending_revocations ORDER BY notBefore"))
                {
                    if (Guid.TryParse(row["userId"], out Guid user)
                        && long.TryParse(row["notBefore"], NumberStyles.Integer, CultureInfo.InvariantCulture, out long at))
                        pending.Add(new PendingRevocation(user, DateTimeOffset.FromUnixTimeMilliseconds(at)));
                }
            }

            return pending;
        }

        public void Forget(Guid userId, DateTimeOffset at)
        {
            Dictionary<string, object> parms = new Dictionary<string, object>
            {
                ["?user"] = userId.ToString("D"),
                ["?at"] = at.ToUnixTimeMilliseconds(),
            };

            using (ISimpleDB conn = m_connections.GetConnection())
                conn.QueryNoResults("DELETE FROM adminapi_pending_revocations WHERE userId = ?user AND notBefore <= ?at", parms);
        }
    }
}
