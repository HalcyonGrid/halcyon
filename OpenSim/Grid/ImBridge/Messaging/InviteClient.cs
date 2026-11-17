using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.ImBridge.Messaging
{
    internal enum InviteOutcome
    {
        /// <summary>The server made an invite for exactly the name asked: <see cref="InviteResult.Link"/> is what the resident opens.</summary>
        Created,

        /// <summary>The server said the name is reserved (an unredeemed invite has it) or taken (an account has it): draw another.</summary>
        NameUnavailable,

        /// <summary>The server did not make an invite (down, refused, an answer that is not one, a name-less invite).</summary>
        Failed,
    }

    internal sealed record InviteResult(InviteOutcome Outcome, string Link);

    /// <summary>
    /// The one call the bridge makes to the XMPP server's HTTP API: <c>POST /api/generate_invite_with_username</c> with HTTP Basic for the dedicated account whose <c>api_permissions</c>
    /// entry lists only that command (docs/in-world-messaging.md section 7, ADR messaging/0001 Amendment 1). The name is checked before the call and the answer after it.
    /// </summary>
    internal sealed class InviteClient : IDisposable
    {
        public InviteClient(ImBridgeSettings settings, HttpMessageHandler handler = null)
        {
            throw new NotImplementedException();
        }

        /// <summary>Whether the invite API is set up (<c>xmpp_admin_api_url</c>, user and password).</summary>
        public bool IsConfigured { get { throw new NotImplementedException(); } }

        public Task<InviteResult> CreateAsync(string account, CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public void Dispose()
        {
        }
    }
}
