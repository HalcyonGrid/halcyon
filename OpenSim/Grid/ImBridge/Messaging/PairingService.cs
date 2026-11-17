using System;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Halcyon.ImBridge.Data;
using Halcyon.ImBridge.Grid;
using Halcyon.ImBridge.Offline;

namespace Halcyon.ImBridge.Messaging
{
    /// <summary>The service avatar's commands and the activation of a pending link (brief 41 stage 1 item 6).</summary>
    internal sealed class PairingService
    {
        public PairingService(ImBridgeSettings settings, ImStore store, GridClient grid, InviteClient invites, RateLimits rates, AccountStateCache accounts, Func<XElement, Task<bool>> send,
            TimeProvider time, Func<string> nameGenerator)
        {
            throw new NotImplementedException();
        }

        /// <summary>The local part a phone writes to to finish a link (the service avatar's contact, by id).</summary>
        public string ServiceContactLocal { get { throw new NotImplementedException(); } }

        /// <summary>Whether this IM is a command to the service avatar (an IM to it of dialog <c>MessageFromAgent</c>, not from a group).</summary>
        public bool IsCommand(SavedIm im)
        {
            throw new NotImplementedException();
        }

        /// <summary>Takes a command: it is handled behind the sender's earlier ones and the reply goes out as an IM from the service avatar. Returns at once.</summary>
        public void Accept(SavedIm im, string source)
        {
            throw new NotImplementedException();
        }

        public Task WhenIdleAsync()
        {
            throw new NotImplementedException();
        }

        /// <summary>A stanza from exactly this pending account: makes the link active (once, whichever copy sees it), tells the avatar and the phone. Returns the link as it is after.</summary>
        public Task<ImLink> ActivateAsync(ImLink pending, CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }
    }
}
