using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using log4net;
using Microsoft.Extensions.Hosting;

namespace Halcyon.OfflineMessages
{
    /// <summary>
    /// The expiry purge: every <c>purge_interval_seconds</c> (plus up to ten per cent of jitter, so copies do not all start at the same second) it removes
    /// the expired messages and the old rate counters. It runs on <b>every copy</b>, which is safe because the purge is idempotent and walks an index in batches
    /// (<see cref="OfflineStore.PurgeAsync"/>), and correctness never depends on it: every read already ignores an expired row. It is a hosted service
    /// that never faults: a failed pass is one warning with the exception's type and the next pass tries again (a database that is away is not a reason to
    /// restart the process, AGENTS.md rule 10). The first pass is one interval after start-up, not at once.
    /// </summary>
    public sealed class OfflinePurgeService : BackgroundService
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        private const string LogTag = "OFFLINE MESSAGES";

        private readonly OfflineStore m_store;
        private readonly OfflineSettings m_settings;

        public OfflinePurgeService(OfflineStore store, OfflineSettings settings)
        {
            m_store = store;
            m_settings = settings;
        }

        private TimeSpan NextDelay()
        {
            return m_settings.PurgeInterval + TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * 0.1 * m_settings.PurgeInterval.TotalMilliseconds);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    await Task.Delay(NextDelay(), stoppingToken);

                    try
                    {
                        int removed = await m_store.PurgeAsync(stoppingToken);
                        if (removed > 0)
                            m_log.InfoFormat("[{0}]: Purged {1} expired message(s)", LogTag, removed);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception e)
                    {
                        // The type only: a database error carries SQL and values.
                        m_log.WarnFormat("[{0}]: The purge of expired messages failed ({1}); it will try again", LogTag, e.GetType().Name);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Stopping.
            }
        }
    }
}
