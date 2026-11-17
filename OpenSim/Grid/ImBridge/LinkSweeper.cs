using System;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ImBridge.Data;

namespace Halcyon.ImBridge
{
    /// <summary>The two sweeps every copy runs, idempotently: expired pending links are deleted, and an active link whose avatar's account is blocked (or gone) is revoked.</summary>
    internal sealed class LinkSweeper
    {
        public LinkSweeper(ImStore store, int batch = 500)
        {
            throw new NotImplementedException();
        }

        /// <summary>One pass: the expired pending rows, then a batch of active links. Returns (pending rows deleted by this call, links revoked by this call).</summary>
        public Task<(int Deleted, int Revoked)> RunOnceAsync(CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }
    }
}
