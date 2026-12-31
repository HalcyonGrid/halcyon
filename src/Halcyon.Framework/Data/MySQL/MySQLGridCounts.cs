using System;
using System.Collections.Generic;
using System.Globalization;
using Halcyon.Data.SimpleDB;

namespace Halcyon.Data.MySQL
{
    /// <summary>The viewer logins of one window: how many there were and how many distinct accounts made them.</summary>
    public sealed record LoginCount(long Logins, long Residents);

    /// <summary>
    /// The grid's public figures (ADR 0052 point 6): the agents online, the accounts that are not soft-deleted and the viewer logins of the last day, week and month before <see cref="AsOf"/>.
    /// <see cref="AsOf"/> is UTC, in whole seconds, and says when the figures were read.
    /// </summary>
    public sealed record GridCounts(DateTime AsOf, long Online, long Accounts, LoginCount Day, LoginCount Week, LoginCount Month);

    /// <summary>
    /// Reads <see cref="GridCounts"/> from the core database: three counts in three statements, each a read of one table (<c>agents</c> by its index on <c>agentOnline</c>, <c>users</c>, <c>LoginHistory</c> by its
    /// index on <c>login_time</c>). <c>LoginHistory.login_time</c> is the user server's <b>local</b> time, as <c>MySQLUserData</c> writes it (<see cref="Util.UnixToLocalDateTime(ulong)"/>), so the windows are converted the
    /// same way: on the night a clock changes an hour may be counted twice or not at all. A caller that is asked often keeps the answer (the route caches it for 60 seconds per process).
    /// </summary>
    public sealed class MySQLGridCounts
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private readonly ConnectionFactory m_connections;
        private readonly TimeProvider m_clock;

        /// <param name="connect">The core database's connection string.</param>
        /// <param name="clock">The clock the windows are measured on; the system's when null.</param>
        public MySQLGridCounts(string connect, TimeProvider clock = null)
        {
            m_connections = new ConnectionFactory("MySQL", connect);
            m_clock = clock ?? TimeProvider.System;
        }

        // A soft-deleted account has the address AccountRules.DeletedEmail gives it (the form is exact, so a binary comparison): it is no resident of the grid, and a blocked account is one.
        private const string NotDeleted = "NOT (BINARY `email` <=> BINARY CONCAT('deleted+', LOWER(REPLACE(`UUID`, '-', '')), '@deleted.invalid'))";

        /// <summary>The figures as the database has them now, or null when it cannot be read (the failure is logged by its type, never its message).</summary>
        public GridCounts Read()
        {
            try
            {
                DateTime asOf = m_clock.GetUtcNow().UtcDateTime;
                asOf = new DateTime(asOf.Ticks - asOf.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
                DateTime until = asOf.ToLocalTime();
                DateTime day = asOf.AddDays(-1).ToLocalTime();
                DateTime week = asOf.AddDays(-7).ToLocalTime();
                DateTime month = asOf.AddDays(-30).ToLocalTime();

                using (ISimpleDB conn = m_connections.GetConnection())
                {
                    long online = Number(conn.QueryWithResults("SELECT COUNT(*) AS n FROM `agents` WHERE `agentOnline` = 1"), "n");
                    long accounts = Number(conn.QueryWithResults("SELECT COUNT(*) AS n FROM `users` WHERE " + NotDeleted), "n");

                    List<Dictionary<string, string>> logins = conn.QueryWithResults(
                        "SELECT " +
                        "COUNT(CASE WHEN `login_time` >= ?day THEN 1 END) AS dl, COUNT(DISTINCT CASE WHEN `login_time` >= ?day THEN `user_id` END) AS dr, " +
                        "COUNT(CASE WHEN `login_time` >= ?week THEN 1 END) AS wl, COUNT(DISTINCT CASE WHEN `login_time` >= ?week THEN `user_id` END) AS wr, " +
                        "COUNT(*) AS ml, COUNT(DISTINCT `user_id`) AS mr " +
                        "FROM `LoginHistory` WHERE `login_time` >= ?month AND `login_time` <= ?until",
                        new Dictionary<string, object> { ["?day"] = day, ["?week"] = week, ["?month"] = month, ["?until"] = until });

                    return new GridCounts(asOf, online, accounts,
                        new LoginCount(Number(logins, "dl"), Number(logins, "dr")),
                        new LoginCount(Number(logins, "wl"), Number(logins, "wr")),
                        new LoginCount(Number(logins, "ml"), Number(logins, "mr")));
                }
            }
            catch (Exception e)
            {
                // The type, not the message: a data layer's message can quote its connection.
                m_log.ErrorFormat("[MySQLGridCounts]: Could not read the grid's counts: {0}", e.GetType().Name);
                return null;
            }
        }

        private static long Number(List<Dictionary<string, string>> rows, string column)
        {
            return long.Parse(rows[0][column], NumberStyles.Integer, CultureInfo.InvariantCulture);
        }
    }
}
