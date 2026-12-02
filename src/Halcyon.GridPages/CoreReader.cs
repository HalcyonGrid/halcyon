using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using log4net;
using MySqlConnector;

namespace Halcyon.GridPages
{
    /// <summary>
    /// The only things the process reads from the grid's core database, all read-only: the names of the registered regions (the default destination
    /// list) and two counts (the status). <b>Registered is not up</b>: a row of <c>regions</c> stays when a region stops, so the pages say "registered".
    /// <c>agents.agentOnline</c> can stay 1 after a viewer crashes, so the online count is approximate. The service opens its own connection from its own
    /// setting (a service on the host has its own store: docs/service-host.md) and a failure leaves the numbers out, logging the exception's type once a
    /// minute and never its message, which carries SQL and host names.
    /// </summary>
    internal sealed class CoreReader
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(CoreReader));

        /// <summary>Seconds a connection or a statement may take: the status must answer, and the counts are a nicety.</summary>
        private const int TimeoutSeconds = 3;

        private readonly string m_connectionString;
        private readonly RateLimitedLog m_log;

        public CoreReader(string connectionString, TimeProvider time)
        {
            MySqlConnectionStringBuilder builder = new MySqlConnectionStringBuilder(connectionString) { ConnectionTimeout = TimeoutSeconds };
            m_connectionString = builder.ConnectionString;
            m_log = new RateLimitedLog(Log, time);
        }

        /// <summary>The names of up to <see cref="DestinationsFile.MaximumDefaultRegions"/> registered regions, in name order; <c>null</c> when the database could not be read.</summary>
        public async Task<IReadOnlyList<string>> RegisteredRegionsAsync(CancellationToken cancellation)
        {
            try
            {
                await using (MySqlConnection connection = await OpenAsync(cancellation))
                await using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandTimeout = TimeoutSeconds;
                    command.CommandText = "SELECT regionName FROM regions WHERE regionName IS NOT NULL AND regionName <> '' ORDER BY regionName LIMIT " + DestinationsFile.MaximumDefaultRegions;
                    List<string> names = new List<string>();
                    await using (MySqlDataReader reader = await command.ExecuteReaderAsync(cancellation))
                    {
                        while (await reader.ReadAsync(cancellation))
                            names.Add(reader.GetString(0));
                    }

                    return names;
                }
            }
            catch (Exception e) when (!cancellation.IsCancellationRequested)
            {
                m_log.Warn("regions", GridPagesService.LogTag + " The registered regions could not be read from the database (" + e.GetType().Name + ").");
                return null;
            }
        }

        /// <summary>How many regions are registered and how many agents are marked online; <c>null</c> when the database could not be read.</summary>
        public async Task<CoreCounts> CountsAsync(CancellationToken cancellation)
        {
            try
            {
                await using (MySqlConnection connection = await OpenAsync(cancellation))
                {
                    long regions = await ScalarAsync(connection, "SELECT COUNT(*) FROM regions", cancellation);
                    long agents = await ScalarAsync(connection, "SELECT COUNT(*) FROM agents WHERE agentOnline = 1", cancellation);
                    return new CoreCounts(regions, agents);
                }
            }
            catch (Exception e) when (!cancellation.IsCancellationRequested)
            {
                m_log.Warn("counts", GridPagesService.LogTag + " The counts could not be read from the database (" + e.GetType().Name + ").");
                return null;
            }
        }

        private async Task<MySqlConnection> OpenAsync(CancellationToken cancellation)
        {
            MySqlConnection connection = new MySqlConnection(m_connectionString);
            try
            {
                await connection.OpenAsync(cancellation);
                return connection;
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
        }

        private static async Task<long> ScalarAsync(MySqlConnection connection, string sql, CancellationToken cancellation)
        {
            await using (MySqlCommand command = connection.CreateCommand())
            {
                command.CommandTimeout = TimeoutSeconds;
                command.CommandText = sql;
                return Convert.ToInt64(await command.ExecuteScalarAsync(cancellation));
            }
        }
    }
}
