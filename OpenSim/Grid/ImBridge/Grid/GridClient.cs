using System;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.ImBridge.Grid
{
    /// <summary>
    /// Placeholder so the grid-side tests compile and fail for the right reason (brief 41 stage 1 item 3: tests first). Replaced by the real clients in the next commit.
    /// </summary>
    internal sealed class GridClient : IDisposable
    {
        public GridClient(string userServerUrl, string gridServerUrl, TimeSpan callTimeout, TimeSpan regionTimeout)
        {
        }

        public Task<AvatarName> GetUserByNameAsync(string first, string last, CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public Task<AvatarName> GetUserByIdAsync(Guid id, CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public Task<AgentState> GetAgentAsync(Guid id, CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public Task<RegionAddress> GetRegionAsync(ulong handle, CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public Task<DeliveryResult> DeliverAsync(GridIm im, CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public void Dispose()
        {
        }
    }
}
