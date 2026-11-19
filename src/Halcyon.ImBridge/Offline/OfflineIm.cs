using System;

namespace Halcyon.ImBridge.Offline
{
    /// <summary>
    /// An instant message with every field the offline protocols carry (the region's XML <c>GridInstantMessage</c>): what the bridge
    /// builds for a phone's message to an offline avatar and writes with <see cref="GridImXml.SaveBody"/>. <see cref="SavedIm"/> is the reduced form the bridge needs to decide what to do with an IM.
    /// </summary>
    internal sealed record OfflineIm(Guid FromAgentId, string FromAgentName, Guid ToAgentId, byte Dialog, bool FromGroup, string Message, Guid ImSessionId, byte Offline,
        byte[] BinaryBucket, uint ParentEstateId, Guid RegionId, uint Timestamp, float X, float Y, float Z);

    /// <summary>What an upstream did with a message the bridge asked it to store.</summary>
    internal enum StoreOutcome
    {
        /// <summary>The upstream has it.</summary>
        Stored,

        /// <summary>The upstream answered and said no (a full mailbox, a rate limit, an unknown recipient).</summary>
        Refused,

        /// <summary>No answer: a timeout, a refused connection, a status that is not a success, a reply that is not the contract. The message may or may not have been stored.</summary>
        Unavailable,
    }
}
