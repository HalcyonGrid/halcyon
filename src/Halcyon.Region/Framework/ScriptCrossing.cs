using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.Framework
{
    /// <summary>
    /// What the region left knows of an object's crossing that its scripts need (handoff brief 109 Part 2): which region the object entered, under which crossing identifier, and whether that region said it will
    /// take what reaches the scripts afterwards. Set on the object by the sender of the crossing's message once the region entered has taken the object, and read by the script engine when it unloads the object's
    /// scripts: a script unloaded for a crossing does not cancel its requests, and what reaches it from then on goes to the region entered.
    /// </summary>
    public sealed class ScriptCrossing
    {
        /// <summary>
        /// The crossing of an object to a region that took it and did not say it takes forwarded events (a region of the previous minor, ADR 0047 point 7): the object crossed, nothing is forwarded, and what reaches the
        /// scripts here is dropped and their requests are cancelled, as before.
        /// </summary>
        public static readonly ScriptCrossing NotForwarded = new ScriptCrossing(null, UUID.Zero, 0);

        /// <summary>The region the object entered, as the crossing's message reached it. Null for <see cref="NotForwarded"/>.</summary>
        public SimpleRegionInfo Target { get; }

        /// <summary>The crossed object, whose id is in the path of every forwarded message.</summary>
        public UUID ObjectId { get; }

        /// <summary>The crossing's identifier, which the region entered recorded and acknowledged.</summary>
        public long CrossingId { get; }

        /// <summary>Whether the region entered acknowledged forwarding for this crossing.</summary>
        public bool Forwards { get { return Target != null; } }

        public ScriptCrossing(SimpleRegionInfo target, UUID objectId, long crossingId)
        {
            Target = target;
            ObjectId = objectId;
            CrossingId = crossingId;
        }
    }
}
