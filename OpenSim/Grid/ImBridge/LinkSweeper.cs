using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ImBridge.Data;
using log4net;

namespace Halcyon.ImBridge
{
    /// <summary>
    /// The two sweeps every copy runs, idempotently (brief 41 decisions 6 and 11; AGENTS.md rule 13: a job that must run once says how). <b>Expired pending links:</b> a pending row older than
    /// its invite plus two minutes is deleted by one statement, so any number of copies may run it and each row goes once, and the account name is free again. <b>Blocked accounts:</b> an
    /// active link whose avatar's account the grid's own rule reports as blocked (<see cref="AccountInfo.Blocked"/>), or whose account is gone, is revoked by a conditional update, so only
    /// the copy that changes the row logs it, with the avatar id and nothing else. A pass looks at a bounded batch of active links and the next pass resumes after it (a cursor in this
    /// copy's memory; a restart begins again), so the work per pass is bounded however many links there are. The bound on how long a blocked avatar keeps sending is the 60-second account
    /// cache, not the sweep; the sweep is what ends the link.
    /// </summary>
    internal sealed class LinkSweeper
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(LinkSweeper));

        private readonly ImStore m_store;
        private readonly int m_batch;
        private Guid m_cursor = Guid.Empty;

        public LinkSweeper(ImStore store, int batch = 500)
        {
            m_store = store;
            m_batch = batch;
        }

        /// <summary>One pass: the expired pending rows, then a batch of active links. Returns (pending rows deleted by this call, links revoked by this call).</summary>
        public async Task<(int Deleted, int Revoked)> RunOnceAsync(CancellationToken cancellationToken)
        {
            int deleted = await m_store.SweepExpiredPendingAsync(cancellationToken).ConfigureAwait(false);
            if (deleted > 0)
                Log.Info("[IM BRIDGE] " + deleted + " pending phone link(s) ran out and were removed.");

            IReadOnlyList<Guid> batch = await m_store.ListActiveAvatarsAsync(m_cursor, m_batch, cancellationToken).ConfigureAwait(false);
            int revoked = 0;
            foreach (Guid avatar in batch)
            {
                AccountInfo account = await m_store.GetAccountAsync(avatar, cancellationToken).ConfigureAwait(false);
                if ((account == null || account.Blocked) && await m_store.RevokeAsync(avatar, cancellationToken).ConfigureAwait(false))
                {
                    revoked++;
                    Log.Info("[IM BRIDGE] The phone link of avatar " + avatar + " was revoked: its account is blocked or gone.");
                }
            }

            // A short batch is the end of the table: the next pass starts again at the beginning.
            m_cursor = batch.Count < m_batch ? Guid.Empty : batch[batch.Count - 1];
            return (deleted, revoked);
        }
    }
}
