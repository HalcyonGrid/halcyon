using System;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Threading;
using LibreMetaverse;
using log4net;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>What crossed: a walking or flying avatar, an avatar seated on an object that crosses with it, or an object (the object's own crossing, whatever sits on it).</summary>
    public enum CrossingKind
    {
        Avatar,
        AvatarSeated,
        Object,
    }

    /// <summary>
    /// The phases of a crossing, each measured in the region that does the work (docs/crossings.md). The first five are the region the crossing leaves, in order;
    /// the next five are the region it arrives in; <see cref="Suspend"/> and <see cref="Flush"/> split the leaving region's <see cref="Prepare"/> for an avatar.
    /// </summary>
    public enum CrossingPhase
    {
        /// <summary>The checks, the stop of traffic to the avatar, and, for a seated avatar, the wait for the object to exist on the other side.</summary>
        Prepare,
        /// <summary>Establishing the avatar's child presence in the neighbour, when it has none yet.</summary>
        ChildPresence,
        /// <summary>The child agent update: the avatar's state and attachments serialized and sent, and the neighbour's answer.</summary>
        ChildUpdate,
        /// <summary>From the viewer being told (CrossedRegion) to the neighbour saying the viewer has arrived: the viewer's own time is in it.</summary>
        Handoff,
        /// <summary>The source's clean-up after the release: attachments, the avatar's presence reset.</summary>
        Finish,
        /// <summary>The neighbour's handling of the child agent update (authorization and applying the state).</summary>
        Receive,
        /// <summary>From the neighbour accepting the child agent update (and telling the source to let the avatar go) to the viewer's CompleteAgentMovement reaching it: the time the avatar is in no region's hands but the viewer's.</summary>
        ViewerArrival,
        /// <summary>The neighbour turning the child presence into a root presence and the work that follows it.</summary>
        Upgrade,
        /// <summary>The neighbour rezzing the avatar's attachments from what the source sent.</summary>
        Attachments,
        /// <summary>The neighbour's whole handling of the viewer's CompleteAgentMovement.</summary>
        CompleteMovement,
        /// <summary>An avatar's crossing, the first part of <see cref="Prepare"/>: from the start (the checks, and for a seated avatar the wait for the object) to the avatar's physics being told to suspend and its capability traffic paused.</summary>
        Suspend,
        /// <summary>An avatar's crossing, the second part of <see cref="Prepare"/>: the awaited <c>PauseUpdatesAndFlush</c> of the viewer's circuit, the wait for its next queue-empty callback.</summary>
        Flush,
        /// <summary>The region entered, an avatar on foot or in flight: from accepting the crossing's update (the character starts to be simulated) to the avatar becoming a root with the viewer's <c>CompleteAgentMovement</c> (handoff brief 63c-3).</summary>
        Provisional,
    }

    public enum CrossingOutcome
    {
        Completed,
        /// <summary>It did not happen and nothing had to be undone (a precheck refused it).</summary>
        Failed,
        /// <summary>It began, went wrong, and the source took the avatar or object back.</summary>
        RolledBack,
        /// <summary>An object that failed to cross too many times and was returned to its owner.</summary>
        ReturnedHome,
    }

    /// <summary>The class of the reason a crossing did not complete: a fixed list, never a message.</summary>
    public enum CrossingReason
    {
        None,
        Precheck,
        Presence,
        Denied,
        Unavailable,
        UpdateFailed,
        Queue,
        Timeout,
        ObjectFailed,
        Error,
        /// <summary>After the hand-off the release did not come and the region entered could not be asked: the avatar stays a child here (ADR 0045 point 6).</summary>
        Unreachable,
    }

    /// <summary>The fixed words that are the attribute values of the crossing instruments (docs/metrics.md).</summary>
    internal static class CrossingNames
    {
        public static string Of(CrossingKind kind)
        {
            switch (kind)
            {
                case CrossingKind.Avatar: return "avatar";
                case CrossingKind.AvatarSeated: return "avatar_seated";
                default: return "object";
            }
        }

        public static string Of(CrossingPhase phase)
        {
            switch (phase)
            {
                case CrossingPhase.Prepare: return "prepare";
                case CrossingPhase.ChildPresence: return "child_presence";
                case CrossingPhase.ChildUpdate: return "child_update";
                case CrossingPhase.Handoff: return "handoff";
                case CrossingPhase.Finish: return "finish";
                case CrossingPhase.Receive: return "receive";
                case CrossingPhase.ViewerArrival: return "viewer_arrival";
                case CrossingPhase.Upgrade: return "upgrade";
                case CrossingPhase.Attachments: return "attachments";
                case CrossingPhase.Suspend: return "suspend";
                case CrossingPhase.Flush: return "flush";
                case CrossingPhase.Provisional: return "provisional";
                default: return "complete_movement";
            }
        }

        public static string Of(CrossingOutcome outcome)
        {
            switch (outcome)
            {
                case CrossingOutcome.Completed: return "completed";
                case CrossingOutcome.Failed: return "failed";
                case CrossingOutcome.RolledBack: return "rolled_back";
                default: return "returned_home";
            }
        }

        public static string Of(CrossingReason reason)
        {
            switch (reason)
            {
                case CrossingReason.None: return "none";
                case CrossingReason.Precheck: return "precheck";
                case CrossingReason.Presence: return "presence";
                case CrossingReason.Denied: return "denied";
                case CrossingReason.Unavailable: return "unavailable";
                case CrossingReason.UpdateFailed: return "update_failed";
                case CrossingReason.Queue: return "queue";
                case CrossingReason.Timeout: return "timeout";
                case CrossingReason.ObjectFailed: return "object_failed";
                case CrossingReason.Unreachable: return "unreachable";
                default: return "error";
            }
        }
    }

    /// <summary>
    /// The clock of one crossing (handoff brief 63): <see cref="EndPhase"/> says a phase just ended, and what has passed since the last mark is its duration;
    /// <see cref="Complete"/> or <see cref="Fail"/> ends the crossing and records its total. Every phase and the end are recorded as metrics
    /// (<see cref="RegionMeasurements"/>) and written as a debug line that carries the agent's id (or the object's) and nothing else about who it is. A timer
    /// for a scene with no measurements (a test) records nothing. The end is recorded once: a second call is ignored.
    /// </summary>
    public sealed class CrossingTimer
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private readonly RegionMeasurements m_region;
        private readonly CrossingKind m_kind;
        private readonly UUID m_subject;
        private readonly Func<long> m_timestamp;
        private readonly double m_ticksPerMillisecond;
        private readonly long m_start;
        private long m_mark;
        private int m_ended;

        public CrossingTimer(RegionMeasurements region, CrossingKind kind, UUID subject)
            : this(region, kind, subject, Stopwatch.GetTimestamp, Stopwatch.Frequency)
        {
        }

        public CrossingTimer(RegionMeasurements region, CrossingKind kind, UUID subject, Func<long> timestamp, long ticksPerSecond)
        {
            m_region = region;
            m_kind = kind;
            m_subject = subject;
            m_timestamp = timestamp;
            m_ticksPerMillisecond = ticksPerSecond / 1000.0;
            m_start = m_timestamp();
            m_mark = m_start;
        }

        private TimeSpan Since(long from, long to)
        {
            return TimeSpan.FromMilliseconds((to - from) / m_ticksPerMillisecond);
        }

        /// <summary>
        /// The phase that began at the last mark (or the start) ends now. An avatar's <see cref="CrossingPhase.Suspend"/> and <see cref="CrossingPhase.Flush"/> are the two halves of what
        /// <see cref="CrossingPhase.Prepare"/> has always been, so ending the flush records <c>prepare</c> as well, from the start to now: a sum over the phases of one crossing counts it twice.
        /// </summary>
        public void EndPhase(CrossingPhase phase)
        {
            long now = m_timestamp();
            TimeSpan duration = Since(Interlocked.Exchange(ref m_mark, now), now);

            RecordPhase(m_region, m_kind, m_subject, phase, duration);
            if (phase == CrossingPhase.Flush)
                RecordPhase(m_region, m_kind, m_subject, CrossingPhase.Prepare, Since(m_start, now));
        }

        /// <summary>A phase that the caller timed itself (the arriving region's phases, which are not in order with a timer of their own): recorded and logged as <see cref="EndPhase"/> does.</summary>
        public static void RecordPhase(RegionMeasurements region, CrossingKind kind, UUID subject, CrossingPhase phase, TimeSpan duration)
        {
            region?.RecordCrossingPhase(kind, phase, duration);
            m_log.DebugFormat(CultureInfo.InvariantCulture, "[CROSSING]: {0} {1} phase {2} took {3:0.0} ms",
                subject, CrossingNames.Of(kind), CrossingNames.Of(phase), duration.TotalMilliseconds);
        }

        /// <summary>The crossing is done.</summary>
        public void Complete()
        {
            End(CrossingOutcome.Completed, CrossingReason.None);
        }

        /// <summary>The crossing did not complete. <paramref name="rolledBack"/> is whether the source had to put the avatar or object back.</summary>
        public void Fail(CrossingReason reason, bool rolledBack)
        {
            End(rolledBack ? CrossingOutcome.RolledBack : CrossingOutcome.Failed, reason);
        }

        private void End(CrossingOutcome outcome, CrossingReason reason)
        {
            if (Interlocked.Exchange(ref m_ended, 1) != 0)
                return;

            TimeSpan total = Since(m_start, m_timestamp());
            m_region?.RecordCrossing(m_kind, outcome, reason, total);
            m_log.DebugFormat(CultureInfo.InvariantCulture, "[CROSSING]: {0} {1} {2} ({3}) after {4:0.0} ms",
                m_subject, CrossingNames.Of(m_kind), CrossingNames.Of(outcome), CrossingNames.Of(reason), total.TotalMilliseconds);
        }
    }
}
