namespace Halcyon.Framework.Communications
{
    /// <summary>What the user server said to a region that told it of a held avatar (<c>agent_held</c>, ADR 0048 point 5).</summary>
    public enum HeldListing
    {
        /// <summary>The region is on the session's list.</summary>
        Listed,

        /// <summary>The session is not the agent's current one (a new login came first): the region drops what it holds of it at once.</summary>
        Stale,

        /// <summary>The user server could not be asked or did not understand the question (a user server of 10.0.x answers a fault: ADR 0048 point 8): the region carries on as if it were not listed.</summary>
        NoAnswer,
    }
}
