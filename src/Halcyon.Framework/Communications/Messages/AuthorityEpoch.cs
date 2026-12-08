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

        /// <summary>
        /// The fourth segment of <c>DELETE</c> and <c>GET /agent2/&lt;agent id&gt;/&lt;region handle&gt;/crossing/&lt;sender handle&gt;/&lt;chain&gt;/&lt;epoch&gt;</c>: the region an avatar left cancels the crossing, or asks the region
        /// entered what it holds of it (ADR 0045 points 6 and 7, handoff brief 63c-3). Nothing is in a body: the sender, the chain and the epoch are in the path, the key is in the headers.
        /// </summary>
        public const string CrossingAction = "crossing";

        /// <summary>
        /// The fourth segment of <c>GET /agent2/&lt;agent id&gt;/&lt;region handle&gt;/rider/&lt;session id&gt;</c> (ADR 0048 point 4): a region asks another where a rider is, or whether it holds it. The answer's body is one
        /// of <c>held</c>, <c>passed &lt;region handle&gt; &lt;capability path&gt;</c>, <c>none</c> or <c>unknown</c> (the region asked could not ask on). Nothing is in a request body.
        /// </summary>
        public const string RiderAction = "rider";

        /// <summary>
        /// The request header of the rider query that counts the regions the question has passed through: a region that is asked and has only a pointer asks the next region with one more, and answers
        /// <c>unknown</c> when the count is at <see cref="MaxChainDepth"/>. Absent means 0. A region of the previous minor ignores it.
        /// </summary>
        public const string RiderHopsHeader = "X-Halcyon-Rider-Hops";

        /// <summary>
        /// The last segment of <c>POST /agent2/&lt;agent id&gt;/&lt;region handle&gt;/held</c> (ADR 0048 point 12): an avatar on foot whose viewer is late, held, crosses on alone. The body is a <see cref="HeldRiderMessage"/>
        /// with no seat; the answer is <c>200</c> with the agent's id in <see cref="HeldRiderWire.ConfirmationHeader"/> when the region took it.
        /// </summary>
        public const string HeldAction = "held";

        /// <summary>How deep a chain of forward pointers is followed by the rider query and by the forwarded controls (ADR 0048 point 4).</summary>
        public const int MaxChainDepth = 8;
    }
}
