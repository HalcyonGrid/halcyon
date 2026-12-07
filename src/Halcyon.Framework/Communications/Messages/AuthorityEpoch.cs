namespace Halcyon.Framework.Communications.Messages
{
    /// <summary>
    /// The names two regions agree on for the authority epoch of a crossing (ADR 0045 points 1 and 3, ADR 0047 point 7, handoff brief 63c-2).
    /// </summary>
    public static class AuthorityEpoch
    {
        /// <summary>
        /// The response header of the <c>/agent2/</c> answer in which the region entered says it took the update's epoch; its value is that epoch. The answer's status and body are as they always were, so a
        /// region of the previous minor, which never sends the header, is told apart from one that does by its absence: without it the region left does what it does today for that crossing (no forwarding).
        /// </summary>
        public const string AcknowledgementHeader = "X-Halcyon-Authority-Epoch";

        /// <summary>The last segment of <c>/agent2/&lt;agent id&gt;/&lt;region handle&gt;/controls</c>: the viewer's controls forwarded to the region entered.</summary>
        public const string ControlsAction = "controls";
    }
}
