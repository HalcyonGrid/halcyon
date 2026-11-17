using System;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Halcyon.ImBridge.Data;
using Halcyon.ImBridge.Grid;
using Halcyon.ImBridge.Offline;

namespace Halcyon.ImBridge.Messaging
{
    /// <summary>
    /// Placeholder so the messaging tests compile and fail for the right reason (brief 41 stage 1 item 4: tests first). Replaced by the real logic in the next commit.
    /// </summary>
    internal sealed class BridgeMessenger
    {
        public BridgeMessenger(ImBridgeSettings settings, ImStore store, GridClient grid, Func<XElement, Task<bool>> send, TimeProvider time)
        {
        }

        public Task<bool> AvatarToPhoneAsync(SavedIm im, CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public Task HandleStanzaAsync(XElement stanza)
        {
            throw new NotImplementedException();
        }

        public Task WhenIdleAsync()
        {
            throw new NotImplementedException();
        }
    }
}
