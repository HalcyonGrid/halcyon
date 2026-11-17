using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.ImBridge.Offline
{
    internal sealed class OfflineServiceClient : IDisposable
    {
        public OfflineServiceClient(string baseUrl, string token)
        {
        }

        public Task<StoreOutcome> StoreAsync(OfflineIm im, CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public Task<Claim> ClaimAsync(Guid agent, CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public Task<bool> AckAsync(Guid agent, string claimId, IReadOnlyCollection<long> delivered, IReadOnlyCollection<long> failed, CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public void Dispose()
        {
        }
    }
}
