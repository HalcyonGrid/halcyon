using System;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Halcyon.ImBridge.Data;
using Halcyon.ImBridge.Grid;

namespace Halcyon.ImBridge.Messaging
{
    internal sealed class PresenceRelay
    {
        public PresenceRelay(ImBridgeSettings settings, ImStore store, Func<XElement, Task<bool>> send)
        {
        }

        public Task RunOnceAsync(CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public Task AnswerAsync(string phone, string contactAddress, Guid owner, AvatarName friend, bool subscribe, CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }
    }
}
