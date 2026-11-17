using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.OfflineMessages
{
    /// <summary>One position of a message (the viewer's coordinates, as the legacy protocol carries them).</summary>
    public sealed class MessagePosition
    {
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
    }

    /// <summary>The message object of the wire protocol, mirroring <c>GridInstantMessage</c> (docs/offline-messages/api.md). Stub: the tests come first.</summary>
    public class OfflineMessage
    {
        public string FromAgentId { get; set; }
        public string FromAgentName { get; set; }
        public string ToAgentId { get; set; }
        public int Dialog { get; set; }
        public bool FromGroup { get; set; }
        public string Message { get; set; }
        public string ImSessionId { get; set; }
        public int Offline { get; set; }
        public MessagePosition Position { get; set; } = new MessagePosition();
        public string BinaryBucket { get; set; }
        public long ParentEstateId { get; set; }
        public string RegionId { get; set; }
        public long Timestamp { get; set; }
    }

    public sealed class StoreResult
    {
        public bool Stored { get; set; }
        public long Id { get; set; }
        public string Reason { get; set; }
    }

    /// <summary>The service's MySQL access. Stub: the tests come first.</summary>
    public sealed class OfflineStore
    {
        public OfflineStore(OfflineSettings settings) { }

        public Task<StoreResult> StoreAsync(OfflineMessage message, CancellationToken cancellationToken) { throw new NotImplementedException(); }

        /// <summary>Removes every expired message and every rate-counter row older than two hours, in batches. Returns the number of messages removed.</summary>
        public Task<int> PurgeAsync(CancellationToken cancellationToken) { throw new NotImplementedException(); }

        /// <summary>The claim's UPDATE, for the plan test (EXPLAIN).</summary>
        public const string ClaimSql = "";
    }
}
