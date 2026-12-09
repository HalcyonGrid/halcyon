namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The numbers and the name of the copy of a neighbour's access data (ADR 0050 point 4, handoff brief 63d-c stage C3). Chosen, not measured; each is one constant.
    /// </summary>
    public static class AccessCopy
    {
        /// <summary>The route of the copy on the grid-key channel: <c>PUT</c> is a push, <c>GET /region2/access/&lt;holder&gt;/&lt;started&gt;/&lt;sequence&gt;</c> the holder's version check.</summary>
        public const string Path = "/region2/access";

        /// <summary>How often the holder asks each neighbour for the version it holds, and how often the owner looks again for a change nothing told it of (a safety net, not a trigger).</summary>
        public const int CheckSeconds = 10;

        /// <summary>A copy not confirmed for this long is dropped (a push, a check that says "the same", or an answer to a check confirms it).</summary>
        public const int ExpirySeconds = 30;

        /// <summary>How long a region left remembers that the region entered refused a rider at its gate (ADR 0050 point 7): the avatar gets no ride-along towards that neighbour for this long, or until the copy of that neighbour has a new version.</summary>
        public const int RefusalMemorySeconds = 10;

        /// <summary>Changes are gathered for this long, in milliseconds: the region pushes at most one snapshot to a neighbour in this time, so terraforming sends one push a second, not one a stroke.</summary>
        public const int GatherMilliseconds = 1000;

        /// <summary>How often the region's timer looks at what is due, in milliseconds: well inside the gathering second, so that a first change is pushed within a quarter of a second of being made.</summary>
        public const int StepMilliseconds = 250;

        /// <summary>How long a request to a neighbour is waited for.</summary>
        public const int RequestTimeoutMilliseconds = 5000;

        /// <summary>The most calls to the route a region takes from one neighbour at once, and the number it earns back each second: a push at most once a second and a check every ten, with the room for a few at start-up.</summary>
        public const int InboundBurst = 8;

        public const int InboundPerSecond = 4;

        /// <summary>The most grid lookups a region makes in a second for a sender it does not yet know (the other regions' limit, the same).</summary>
        public const int UnknownSenderLookupsPerSecond = 4;
    }
}
