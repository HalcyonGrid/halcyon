using System;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>The numbers of the provisional root (ADR 0045 points 2, 6 and 7, handoff brief 63c-3). Parameters of the design, not settings an operator touches.</summary>
    public static class ProvisionalRules
    {
        /// <summary>At most this many provisional avatars in one region: a crossing over the cap is refused before anything changes, so the region left bounces it.</summary>
        public const int PerRegion = 64;

        /// <summary>
        /// A provisional avatar whose viewer has not sent <c>CompleteAgentMovement</c> this long after the acceptance is removed (the child agent stays) and the crossing is remembered as timed out
        /// (<see cref="CancelLifetime"/>): the region left is told <c>unknown</c> about it, and the viewer's late arrival is refused. <b>Longer than the region left's whole decision window
        /// (<see cref="CommitRules.DecisionWindow"/>)</b>, which starts a little after the acceptance: while the region left is still deciding, this region answers <c>provisional</c> or <c>root</c> and never a
        /// premature <c>unknown</c> (a test pins the order; ADR 0045 point 6 said 10 s, which the region left's own 10 s release wait made too short to keep).
        /// </summary>
        public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        /// <summary>How long a cancel that came before its update, or a time-out, is remembered (a tombstone): the sender's update timeout is far shorter, and a late update or arrival is not worth refusing after this.</summary>
        public static readonly TimeSpan CancelLifetime = TimeSpan.FromSeconds(60);

        /// <summary>
        /// How long a region remembers that it took a crossing and the avatar became a root here (<see cref="TakenCrossings"/>), after the avatar has gone on or its presence has closed: the region left asks for up to its
        /// whole decision window, and a crossing that was taken must never be answered <c>unknown</c> (the region left would take the avatar back: two roots). Several times that window.
        /// </summary>
        public static readonly TimeSpan TakenLifetime = TimeSpan.FromSeconds(60);

        /// <summary>At most this many crossings are remembered as taken in one region, the oldest dropped: a bound, not a setting.</summary>
        public const int MaxTakenCrossings = 256;
    }

    /// <summary>
    /// The bounds of a held avatar (ADR 0048 points 2 and 6): a rider's avatar that is present, seated and shown to everyone while its viewer is late. They are the provisional root's, not settings.
    /// </summary>
    public static class HeldRules
    {
        /// <summary>At most this many held avatars in one region (the provisional root's bound): a ride over the cap is refused before anything changes, so the region left bounces it.</summary>
        public const int PerRegion = ProvisionalRules.PerRegion;

        /// <summary>The longest a ride is held from its acceptance: when its viewer has not taken the avatar over by then, the session ends (ADR 0048 point 6).</summary>
        public static readonly TimeSpan Timeout = ProvisionalRules.Timeout;

        /// <summary>Why a held avatar's session ended when the user server says a newer session has begun (<c>stale</c>, ADR 0048 point 5).</summary>
        public const string SupersededMessage = "You logged in from another location, so this session was ended.";

        /// <summary>
        /// Why a held avatar's session ended at its time (ADR 0048 point 6): logged, and sent to the viewer only where <see cref="ParkedViewerAtTheTimeOut"/> says it is certain that the rider is not in the region it left.
        /// </summary>
        public const string TimedOutMessage = "Your viewer did not reach the region your vehicle had gone into in time, so you were logged out. Please log in again.";

        /// <summary>
        /// What the viewer's parked circuit is sent when the held session ends at its time (ADR 0048's amendment of 2026-12-07). The region entered cannot tell by itself whether the ride committed, and a viewer does not check
        /// which region a kick comes from, so a kick could log out a resident who is live in the region left. The region entered therefore asks the region left (along its pointers) where the rider is: only the answer that the
        /// rider is not there (<c>none</c>, or a <c>passed</c> that names this very region) is a certain end, and the viewer is kicked with <see cref="TimedOutMessage"/>; every other answer, and any failure to get one, closes
        /// the circuit silently. The ends that are certain without asking (a log-off from the grid, a kick, a ban, an eject) kick with their reason (<c>ScenePresence.TellTheParkedViewerTheSessionEnded</c>).
        /// </summary>
        /// <summary>
        /// The region a holder asks, at the 30 s, whether the rider is there (ADR 0048 point 6, the owner's answer of 2026-12-08): the region the rider's viewer was last live in before the ride was first held, carried in the
        /// entry. An entry without it (a region of this minor before the field, none of 10.0.x), or one that names this region itself, keeps the first-hop rule: the region it was sent by.
        /// </summary>
        public static ulong RegionToAskAtTheEnd(ulong firstRegion, ulong sender, ulong thisRegion)
        {
            return firstRegion != 0 && firstRegion != thisRegion ? firstRegion : sender;
        }

        public static ParkedViewerAtTheEnd ParkedViewerAtTheTimeOut(RiderAnswer regionLeft, ulong thisRegion)
        {
            if (regionLeft == null)
                return ParkedViewerAtTheEnd.CloseSilently;
            switch (regionLeft.Where)
            {
                case RiderWhere.None:
                    return ParkedViewerAtTheEnd.Kick;   // the region left says the rider is not there: it is here and nowhere else
                case RiderWhere.Passed:
                    return regionLeft.Handle == thisRegion ? ParkedViewerAtTheEnd.Kick : ParkedViewerAtTheEnd.CloseSilently;   // the region left's pointer leads to this region itself: nowhere else
                default:
                    return ParkedViewerAtTheEnd.CloseSilently;   // held there, or no certain answer: a kick could log out a resident who is live in the region left
            }
        }

        /// <summary>How long a forward pointer outlasts the hold it was made for: a viewer that is still on its way when the 30 s run out is still sent on (ADR 0048 point 4).</summary>
        public static readonly TimeSpan PointerMargin = TimeSpan.FromSeconds(10);

        /// <summary>At most this many forward pointers in one region: a pass-on over the cap leaves the rider behind (ADR 0048 point 4).</summary>
        public const int PointersPerRegion = 64;

        /// <summary>The longest the rider query (and the walk it takes along the pointers) is waited for, all in all (ADR 0048 point 4).</summary>
        public static readonly TimeSpan QueryBound = TimeSpan.FromSeconds(2);
    }

    /// <summary>What the viewer's parked circuit is sent when a held session ends.</summary>
    public enum ParkedViewerAtTheEnd
    {
        /// <summary>A kick with the reason (the viewer shows it and logs out), then the circuit is closed.</summary>
        Kick,
        /// <summary>The circuit is closed and nothing is sent: a viewer live in another region is not logged out by it.</summary>
        CloseSilently,
    }

    /// <summary>
    /// What the region left waits and asks after it has told the viewer to cross (ADR 0045 point 6, handoff brief 63c-3 and its review): the release wait, then a query, retried while the region entered gives no
    /// answer and repeated while it says <c>provisional</c>. These durations sit beside <see cref="ProvisionalRules.Timeout"/> because the two must stay ordered: <see cref="DecisionWindow"/> is less than the region
    /// entered's time-out.
    /// </summary>
    public static class CommitRules
    {
        /// <summary>How long the release from the region entered is waited for (<c>InTransitAvatar.WaitForRelease</c>).</summary>
        public static readonly TimeSpan ReleaseWait = TimeSpan.FromSeconds(10);

        /// <summary>How many times a query is tried while the region entered gives no answer, before the region left gives up.</summary>
        public const int QueryAttempts = 3;

        /// <summary>The pause between two tries of a query that was not answered, and between two queries of a region that answered <c>provisional</c>.</summary>
        public static readonly TimeSpan QueryInterval = TimeSpan.FromSeconds(2);

        /// <summary>How long one query may take (the bound of <c>RegionClient</c>'s cancel and query calls).</summary>
        public static readonly TimeSpan QueryCallBound = TimeSpan.FromMilliseconds(Halcyon.Framework.Communications.Clients.RegionClient.CONTROLS_TIMEOUT);

        /// <summary>The longest the region left spends from the queueing of <c>CrossedRegion</c> to its decision when the region entered does not answer: the release wait, then every attempt and the pauses between.</summary>
        public static TimeSpan DecisionWindow
        {
            get { return ReleaseWait + QueryAttempts * QueryCallBound + (QueryAttempts - 1) * QueryInterval; }
        }

        /// <summary>
        /// How many times the region left asks again while the region entered says <c>provisional</c>: enough to outlast <see cref="ProvisionalRules.Timeout"/> (after which that region says <c>unknown</c>, with a
        /// few seconds over), so that the asking ends in an answer and not in this bound.
        /// </summary>
        public static int MaxProvisionalPolls
        {
            get { return (int)Math.Ceiling((ProvisionalRules.Timeout + TimeSpan.FromSeconds(5)) / QueryInterval); }
        }
    }

    /// <summary>What became of one provisional avatar, or of a crossing that would have been one: the attribute of <c>halcyon.region.crossing.provisional</c>.</summary>
    public enum ProvisionalOutcome
    {
        /// <summary>The crossing's update was taken and the avatar's character started.</summary>
        Started,
        /// <summary>The viewer's <c>CompleteAgentMovement</c> came: the avatar is a root and took the character as it was.</summary>
        Taken,
        /// <summary>The region left cancelled the crossing: the character was removed.</summary>
        Cancelled,
        /// <summary>No <c>CompleteAgentMovement</c> within <see cref="ProvisionalRules.Timeout"/>: the character was removed.</summary>
        TimedOut,
        /// <summary>The region held <see cref="ProvisionalRules.PerRegion"/> already: the crossing was refused.</summary>
        OverCap,
        /// <summary>A late update of a crossing the region left had already cancelled: refused.</summary>
        RefusedAfterCancel,
        /// <summary>The viewer's <c>CompleteAgentMovement</c> of a crossing this region had cancelled or timed out: refused (no <c>AgentMovementComplete</c>), the avatar stays a child here.</summary>
        ArrivalRefused,
        /// <summary>A retry of the crossing (a higher epoch) replaced the provisional state of the earlier try: its character was removed and a new one made.</summary>
        Replaced,
        /// <summary>The region left's rollback found the avatar already a root here, or come back here by a later crossing, and did not make it a root again, restart the attachments' scripts or drop the other region's presence.</summary>
        RollbackSkipped,
        /// <summary>An avatar on foot reached a border before its viewer arrived, the crossing into this region was committed, and it went on alone to the region beyond as a held avatar (ADR 0048 point 12): the character was removed.</summary>
        PassedOn,
    }

    public enum CrossingMessageKind
    {
        Cancel,
        Query,
    }

    /// <summary>What a cancel or a query came to, by one short fixed list: the attribute of <c>halcyon.region.crossing.authority_messages</c>.</summary>
    public enum CrossingAnswer
    {
        /// <summary>Cancel received: a provisional avatar was removed.</summary>
        Removed,
        /// <summary>Cancel received before its update: recorded, so that the update is refused.</summary>
        Recorded,
        /// <summary>Cancel received for something that is not a provisional avatar of that crossing (a root, another epoch, nothing): nothing was done.</summary>
        Nothing,
        /// <summary>Query: the crossing was accepted and the avatar is not yet a root here.</summary>
        Provisional,
        /// <summary>Query: the avatar is a root here, by that crossing.</summary>
        Root,
        /// <summary>
        /// Query: this region took that crossing and the avatar became a root here, and it has since gone on (a crossing to another region or back, a teleport, a closed presence): the crossing is done, so the region left
        /// must never take the avatar back (<see cref="ProvisionalRules.TakenLifetime"/>).
        /// </summary>
        Superseded,
        /// <summary>Query: this region has no such crossing (or cancelled it): the region left may roll back.</summary>
        Unknown,
        /// <summary>A check failed (the sender is not a registered neighbour or is not the crossing's sender, the epoch or chain is zero); nothing was recorded. As a sent message's answer: the region entered refused it.</summary>
        Refused,
        /// <summary>Sent: no answer (the region entered could not be reached, or answered something that is not an answer to that message).</summary>
        Unreachable,
    }

    public static class CrossingAuthorityNames
    {
        public static readonly int AnswerCount = Enum.GetValues(typeof(CrossingAnswer)).Length;

        public static string Of(ProvisionalOutcome outcome)
        {
            switch (outcome)
            {
                case ProvisionalOutcome.Started: return "started";
                case ProvisionalOutcome.Taken: return "taken";
                case ProvisionalOutcome.Cancelled: return "cancelled";
                case ProvisionalOutcome.TimedOut: return "timed_out";
                case ProvisionalOutcome.OverCap: return "over_cap";
                case ProvisionalOutcome.ArrivalRefused: return "arrival_refused";
                case ProvisionalOutcome.Replaced: return "replaced";
                case ProvisionalOutcome.RollbackSkipped: return "rollback_skipped";
                case ProvisionalOutcome.PassedOn: return "passed_on";
                default: return "refused_after_cancel";
            }
        }

        public static string Of(CrossingAnswer answer)
        {
            switch (answer)
            {
                case CrossingAnswer.Removed: return "removed";
                case CrossingAnswer.Recorded: return "recorded";
                case CrossingAnswer.Nothing: return "nothing";
                case CrossingAnswer.Provisional: return "provisional";
                case CrossingAnswer.Root: return "root";
                case CrossingAnswer.Superseded: return "superseded";
                case CrossingAnswer.Unknown: return "unknown";
                case CrossingAnswer.Refused: return "refused";
                default: return "unreachable";
            }
        }

        public static string Of(CrossingMessageKind kind)
        {
            return kind == CrossingMessageKind.Cancel ? "cancel" : "query";
        }

        /// <summary>The word of an answer's body.</summary>
        public static string WordOf(CrossingAnswer answer)
        {
            return Of(answer);
        }

        /// <summary>The status of an answer: <c>403</c> for a check that failed, <c>200</c> for any other.</summary>
        public static int StatusOf(CrossingAnswer answer)
        {
            return answer == CrossingAnswer.Refused ? 403 : 200;
        }

        /// <summary>
        /// What the region entered said to a cancel or a query of this kind: an answer that message can have, <see cref="CrossingAnswer.Refused"/> for its <c>403</c>, and <see cref="CrossingAnswer.Unreachable"/> for anything
        /// else (no answer, a time-out, a region of the previous minor reading the call as something it knows: <c>400</c>, a <c>200</c> of <c>True</c> to its wait for a presence).
        /// </summary>
        public static CrossingAnswer Read(CrossingMessageKind kind, int status, string word)
        {
            if (status == 403 && word == "refused")
                return CrossingAnswer.Refused;
            if (status != 200)
                return CrossingAnswer.Unreachable;

            if (kind == CrossingMessageKind.Cancel)
            {
                foreach (CrossingAnswer answer in new[] { CrossingAnswer.Removed, CrossingAnswer.Recorded, CrossingAnswer.Nothing })
                    if (word == Of(answer))
                        return answer;
            }
            else
            {
                foreach (CrossingAnswer answer in new[] { CrossingAnswer.Provisional, CrossingAnswer.Root, CrossingAnswer.Superseded, CrossingAnswer.Unknown })
                    if (word == Of(answer))
                        return answer;
            }

            return CrossingAnswer.Unreachable;
        }
    }
}
