using System;
using System.Collections.Generic;

namespace Halcyon.ImBridge.Offline
{
    /// <summary>
    /// An instant message with every field the offline protocols carry (the region's XML <c>GridInstantMessage</c> and the offline message service's JSON message object, docs/offline-messages/api.md):
    /// what <c>store</c> takes and a claim returns. <see cref="SavedIm"/> is the reduced form the bridge needs to decide what to do with an IM; this is the form it has to pass on whole.
    /// </summary>
    internal sealed record OfflineIm(Guid FromAgentId, string FromAgentName, Guid ToAgentId, byte Dialog, bool FromGroup, string Message, Guid ImSessionId, byte Offline,
        byte[] BinaryBucket, uint ParentEstateId, Guid RegionId, uint Timestamp, float X, float Y, float Z);

    /// <summary>What an upstream did with a message the bridge asked it to store.</summary>
    internal enum StoreOutcome
    {
        /// <summary>The upstream has it.</summary>
        Stored,

        /// <summary>The upstream answered and said no (a full mailbox, a rate limit, a dialog it does not keep, an unknown recipient).</summary>
        Refused,

        /// <summary>No answer: a timeout, a refused connection, a status that is not a success, a reply that is not the contract. The message may or may not have been stored.</summary>
        Unavailable,
    }

    /// <summary>One message of a claim: its row's id, which an acknowledgement names, and the message, or null when the reply held something the bridge cannot build.</summary>
    internal sealed record ClaimedMessage(long Id, OfflineIm Im);

    /// <summary>What <c>claim</c> returned: the lease's id and the messages leased, in the order the service stored them.</summary>
    internal sealed record Claim(string ClaimId, IReadOnlyList<ClaimedMessage> Messages);
}
