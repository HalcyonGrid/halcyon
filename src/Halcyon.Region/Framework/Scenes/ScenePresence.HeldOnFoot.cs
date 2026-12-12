using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Physics;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// An avatar on foot whose viewer is late, through several regions (ADR 0048 point 12). A provisional root (ADR 0045) or a standing held avatar (point 3) that reaches a border with a region beyond it no longer
    /// stops there for up to 30 s: it crosses on alone, as a held avatar, in its own grid-key call (<see cref="Scene.SendHeldAvatarAsync"/>) with the held rider entry of point 3 and no vehicle. The region beyond makes it
    /// held, standing, with the velocity it had (<see cref="Scene.IncomingHeldAvatar"/>); this region keeps a forward pointer, and from there the takeover, the redirect, the user server's list and the end at the 30 s
    /// are points 4 to 7, unchanged. A neighbour that does not take the avatar (a region of the previous minor, a refusal, the cap on held avatars) leaves it kept inside at the border, as before.
    /// <para>
    /// A <b>provisional</b> root passes on only once the region left has committed the crossing (it told the viewer to cross), because until then it may still take the avatar back; that is not known here, so the
    /// region left is asked the rider query (point 4): it answers <c>none</c> only once it holds nothing of the session (<see cref="CrossingIsUncommitted"/>). The avatar does not become held in this region first (it would
    /// be shown to the other viewers for a moment, and a refusal could not leave it as it was): it is passed on as it is, and the crossing is recorded as taken (a query from the region left is answered <c>superseded</c>).
    /// A standing <b>held</b> avatar was committed when it was held (it came with a ride), and passes on as a held ride does (<see cref="TryBeginPassOnStanding"/>, <see cref="CompletePassOn"/>).
    /// </para>
    /// </summary>
    public partial class ScenePresence
    {
        /// <summary>1 while the provisional root is being passed on: the viewer's arrival, the time-out and a later crossing's update wait for the outcome (<see cref="WaitForFootPassOn"/>). Set under <see cref="m_posInfo"/>.</summary>
        private int m_footPassing;

        /// <summary>Set when no pass-on of a provisional root is under way.</summary>
        private readonly ManualResetEventSlim m_footPassSettled = new ManualResetEventSlim(true);

        /// <summary>When the border is looked at again (<see cref="ProvisionalClock"/>): once a second at a border, and later after a neighbour that did not take the avatar.</summary>
        private long m_footRetryAt;

        /// <summary>The border the character reached: where it was headed (outside the region) and how fast. The physics keeps the character inside, so it is remembered until it is taken on, or left the edge.</summary>
        private FootBorder m_footBorder;

        /// <summary>When the avatar's crossing out of this region stops being "not committed" (<see cref="ProvisionalClock"/>); 0 for none.</summary>
        private long m_uncommittedUntil;

        private sealed class FootBorder
        {
            public Vector3 Beyond;
            public Vector3 Velocity;
        }

        /// <summary>A border is not left to its neighbour sooner than this: the rest of the 30 s is not worth the cost of the entry.</summary>
        internal static readonly TimeSpan FootMinimumLeft = TimeSpan.FromSeconds(1);

        /// <summary>How long a neighbour that did not take the avatar, or the region left that has not committed yet, is left before it is asked again.</summary>
        internal static readonly TimeSpan FootRetryRefused = TimeSpan.FromSeconds(5);

        /// <summary>How long a viewer's arrival waits for the pass-on of its avatar to the next region: the query of the region left and the call to the neighbour, each bounded.</summary>
        private static readonly TimeSpan FootPassWait = TimeSpan.FromSeconds(25);

        /// <summary>Whether this region has sent the viewer to the next region but may still take the avatar back (the crossing is not committed): the rider query says the avatar is still here (<see cref="IsRiderOfSession"/>).</summary>
        internal bool CrossingIsUncommitted
        {
            get { long until = Volatile.Read(ref m_uncommittedUntil); return until != 0 && ProvisionalClock() < until; }
        }

        /// <summary>The crossing is sent and not committed (<paramref name="uncommitted"/>) or is: set before the avatar is made a child and cleared when the viewer is told to cross or the crossing is rolled back (ADR 0048 point 12).</summary>
        internal void NoteCrossingUncommitted(bool uncommitted)
        {
            Volatile.Write(ref m_uncommittedUntil, uncommitted ? ProvisionalClock() + (long)HeldRules.Timeout.TotalMilliseconds : 0);
        }

        /// <summary>Whether the avatar is being passed on to the next region on foot.</summary>
        internal bool IsBeingPassedOnFoot
        {
            get { return Volatile.Read(ref m_footPassing) != 0 || (m_held?.PassingOn ?? false); }
        }

        /// <summary>Waits, a bounded time, for the pass-on of the provisional root to end: the viewer's arrival is decided on its outcome (it is made a root here, or sent after the avatar).</summary>
        private void WaitForFootPassOn()
        {
            if (Volatile.Read(ref m_footPassing) != 0 && !m_footPassSettled.Wait(FootPassWait))
                m_log.WarnFormat("[CROSSING]: {0} the arrival waited {1} s for the avatar to be passed on: it goes on", UUID, FootPassWait.TotalSeconds);
        }

        private IncomingControlsWindow DiscardIncomingControlsWindow()
        {
            TakeIncomingControlsWindow();
            return null;
        }

        private static bool IsOutsideRegion(Vector3 pos)
        {
            return pos.X < 0 || pos.X >= Constants.OUTSIDE_REGION || pos.Y < Constants.OUTSIDE_REGION_NEGATIVE_EDGE || pos.Y >= Constants.OUTSIDE_REGION;
        }

        private static bool IsNearAnEdge(Vector3 pos, float within)
        {
            float far = Constants.RegionSize - within;
            return pos.X < within || pos.X > far || pos.Y < within || pos.Y > far;
        }

        /// <summary>
        /// Called for a provisional root and for a standing held avatar each heartbeat, before the character is kept inside the region: at a border with a region beyond it, the avatar is passed on alone (ADR 0048 point 12).
        /// The border is remembered once the character has been kept inside, and looked at again once a second until the avatar is taken on, the avatar leaves the edge, or its time is out.
        /// </summary>
        private void ConsiderPassingOnFoot(JoltCharacter pa)
        {
            if (IsBot || Volatile.Read(ref m_footPassing) != 0 || RideAlongInProgress != null)
                return;   // (a rider whose ride is crossing goes with it: PassOnWithRideAsync)

            Vector3 pos = pa.Position;
            Vector3 velocity = pa.Velocity;
            Vector3 ahead = pos + velocity * (0.0156f * 2.0f);   // the interpolation a root's crossing looks ahead by

            // A rider that its ride carries over the line, within the reach and where the neighbour's copy lets it be, starts no crossing of its own: the ride's crossing takes it (ADR 0050 points 5, 8 and 12), as for a root
            UpdateRide();
            WarmAccessFacts();
            if (m_ride != null && !Util.IsValidRegionXY(ahead) && MayStayOutside(ahead) && MayStayOutside(pos))
                return;

            FootBorder border = m_footBorder;
            if (IsOutsideRegion(ahead))
                m_footBorder = border = new FootBorder { Beyond = ahead, Velocity = velocity };
            else if (border != null && !IsNearAnEdge(pos, 2.0f))
                m_footBorder = border = null;   // it left the edge: it is not at a border any more
            if (border == null)
                return;

            long now = ProvisionalClock();
            if (now < Volatile.Read(ref m_footRetryAt))
                return;
            Volatile.Write(ref m_footRetryAt, now + 1000);

            float[] fix = new float[2];
            ulong handle = 0;
            SimpleRegionInfo target = null;
            if (FindNeighbourAcrossBorder(border.Beyond, ref fix, ref handle, ref target) <= 0 || target == null)
                return;   // no region beyond: kept inside, as a root is bounced back
            if (m_scene.HasNoHeldAvatarRoute(handle))
                return;   // a region of the previous minor: it was asked in the last minute

            Vector3 entering = new Vector3(border.Beyond.X + fix[0], border.Beyond.Y + fix[1], border.Beyond.Z);
            Util.ForceValidRegionXYZ(ref entering);
            BeginPassingOnFoot(target, entering, border.Velocity);
        }

        private void BeginPassingOnFoot(SimpleRegionInfo target, Vector3 entering, Vector3 velocity)
        {
            ProvisionalState state = null;
            bool provisional = false;
            lock (m_posInfo)
            {
                if (m_isChildAgent)
                {
                    state = m_provisional;
                    if (state == null || m_footPassing != 0 || m_passedOn || m_requestedSitTargetID != 0 || m_posInfo.Parent != null)
                        return;
                    long leftMilliseconds = state.DeadlineMilliseconds - ProvisionalClock();
                    if (leftMilliseconds < (long)FootMinimumLeft.TotalMilliseconds || !m_scene.ForwardPointers.HasRoom)
                        return;
                    m_footPassing = 1;
                    m_footPassSettled.Reset();
                    provisional = true;
                }
            }

            if (provisional)
            {
                ProvisionalState began = state;
                Task.Run(() => PassOnProvisionalAsync(began, target, entering, velocity));
                return;
            }

            if (m_held != null && TryReservePassOnStanding(out HeldRide hold, out TimeSpan holdLeft, out long measuredAt))
            {
                // marked here, on the heartbeat; the entry (which serialises the attachments) is built off it
                Task.Run(() => PassOnHeldAsync(target, hold, holdLeft, measuredAt, entering, velocity));
            }
        }

        /// <summary>
        /// A provisional root at a border (ADR 0048 point 12): asks the region left whether it committed the crossing, then sends the avatar on to the region beyond. Every end settles the pass-on, so that the viewer's
        /// arrival, which waited, goes on: the avatar is the next region's (the viewer is redirected), or it is still here (the viewer's arrival makes it a root as before).
        /// </summary>
        private async Task<bool> PassOnProvisionalAsync(ProvisionalState state, SimpleRegionInfo target, Vector3 entering, Vector3 velocity)
        {
            bool passed = false;
            try
            {
                IClientAPI viewer = m_controllingClient;
                UUID session = viewer != null ? viewer.SessionId : UUID.Zero;
                if (session == UUID.Zero)
                    return false;

                // The commit: the region left says it holds nothing of the session once it has told the viewer to cross. Any other answer, or none, is "not yet": the avatar stays where it is and the region left is asked again.
                RiderAnswer answer = await m_scene.AskWhereTheRiderIs(state.Sender, UUID, session, 1).ConfigureAwait(false);
                if (answer.Where != RiderWhere.None)
                {
                    Volatile.Write(ref m_footRetryAt, ProvisionalClock() + (long)FootRetryRefused.TotalMilliseconds / 5);
                    return false;
                }

                TimeSpan left = TimeSpan.FromMilliseconds(state.DeadlineMilliseconds - ProvisionalClock());
                HeldRide bag = new HeldRide { Epoch = state.Epoch, Chain = state.Chain, Sender = state.Sender, FirstRegion = state.Sender };   // the region the viewer is live in: the one the provisional avatar crossed from
                lock (m_posInfo)
                {
                    if (!ReferenceEquals(m_provisional, state) || !m_isChildAgent)
                        return false;   // the crossing was replaced or is over: nothing of it is passed on
                    if (left < FootMinimumLeft)
                        return false;
                }

                // Built outside the lock: it serialises the attachments and may reach the user service over the network. The crossing is looked at again under the lock before the avatar is passed on.
                HeldRiderEntry entry = BuildHeldRiderEntry(bag, null, left, Stopwatch.GetTimestamp(), entering);
                if (entry == null)
                    return false;
                entry.State.Velocity = velocity;
                lock (m_posInfo)
                {
                    if (!ReferenceEquals(m_provisional, state) || !m_isChildAgent)
                        return false;
                }

                HeldAvatarReply reply = await m_scene.SendHeldAvatarAsync(target, entry).ConfigureAwait(false);
                if (!reply.Taken)
                {
                    if (reply.OutcomeUnknown)
                        await LetTheRegionBeyondGoAsync(target, entry).ConfigureAwait(false);   // the pass-on stays unsettled until it has
                    else
                        Volatile.Write(ref m_footRetryAt, ProvisionalClock() + (long)FootRetryRefused.TotalMilliseconds);
                    m_log.InfoFormat("[CROSSING]: {0} was not taken on by region {1} ({2}): it stays inside {3}", UUID, target.RegionHandle, reply.Status, m_scene.RegionInfo.RegionName);
                    return false;
                }

                passed = CompleteProvisionalPassOn(state, bag, target.RegionHandle, reply.CapsPath, left);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[CROSSING]: {0} could not be passed on alone from {1}: {2}", UUID, m_scene.RegionInfo.RegionName, e.Message);
                Volatile.Write(ref m_footRetryAt, ProvisionalClock() + (long)FootRetryRefused.TotalMilliseconds);
            }
            finally
            {
                Volatile.Write(ref m_footPassing, 0);
                m_footPassSettled.Set();
                if (passed)
                    m_footBorder = null;
            }
            return passed;
        }

        /// <summary>A standing held avatar at a border (ADR 0048 point 12), reserved by <see cref="TryReservePassOnStanding"/>: the entry is built here, off the heartbeat, sent on, and the outcome is told as for a held ride: <see cref="CompletePassOn"/> or <see cref="AbandonPassOn"/>.</summary>
        private async Task<bool> PassOnHeldAsync(SimpleRegionInfo target, HeldRide hold, TimeSpan left, long measuredAt, Vector3 entering, Vector3 velocity)
        {
            try
            {
                HeldRiderEntry entry = BuildPassOnStanding(hold, left, measuredAt, entering);
                if (entry == null)
                    return false;   // abandoned by the build
                entry.State.Velocity = velocity;

                HeldAvatarReply reply = await m_scene.SendHeldAvatarAsync(target, entry).ConfigureAwait(false);
                if (reply.Taken)
                {
                    CompletePassOn(target.RegionHandle, reply.CapsPath);
                    m_footBorder = null;
                    return true;
                }
                if (reply.OutcomeUnknown)
                    await LetTheRegionBeyondGoAsync(target, entry).ConfigureAwait(false);   // the hold stays marked as passed on until it has
                else
                    Volatile.Write(ref m_footRetryAt, ProvisionalClock() + (long)FootRetryRefused.TotalMilliseconds);
                m_log.InfoFormat("[CROSSING]: {0} (held) was not taken on by region {1} ({2}): it stays inside {3}", UUID, target.RegionHandle, reply.Status, m_scene.RegionInfo.RegionName);
                AbandonPassOn();
                return false;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[CROSSING]: {0} (held) could not be passed on alone from {1}: {2}", UUID, m_scene.RegionInfo.RegionName, e.Message);
                Volatile.Write(ref m_footRetryAt, ProvisionalClock() + (long)FootRetryRefused.TotalMilliseconds);
                AbandonPassOn();
                return false;
            }
        }

        /// <summary>
        /// A rider whose viewer is late goes after its ride into the region the ride has entered (ADR 0050 point 12): the avatar on foot's pass-on of ADR 0048 point 12, started by the ride's crossing instead of by the border
        /// the character reached, with the ride's fields (45 to 48) in the state, which place the avatar on the ride there. A provisional root is passed on only once the region left has committed its crossing, a held one
        /// as it is. Returns whether the region entered took it (it is that region's now, and this one keeps the pointer); otherwise the avatar is still here, and the caller puts it back where it stood.
        /// </summary>
        internal async Task<bool> PassOnWithRideAsync(StandingRider rider, SimpleRegionInfo target, Vector3 entering)
        {
            if (rider.Provisional != null)
            {
                ProvisionalState state = rider.Provisional;
                lock (m_posInfo)
                {
                    if (!m_isChildAgent || !ReferenceEquals(m_provisional, state) || m_footPassing != 0 || m_passedOn || m_posInfo.Parent != null)
                        return false;
                    m_footPassing = 1;
                    m_footPassSettled.Reset();
                }
                return await PassOnProvisionalAsync(state, target, entering, rider.Velocity).ConfigureAwait(false);
            }

            if (m_held != null && TryReservePassOnStanding(out HeldRide hold, out TimeSpan holdLeft, out long measuredAt))
                return await PassOnHeldAsync(target, hold, holdLeft, measuredAt, entering, rider.Velocity).ConfigureAwait(false);
            return false;
        }

        /// <summary>How long the pass-on of an avatar on foot stays unsettled while the region beyond is told to let go of it: below <see cref="FootPassWait"/>, which the viewer's arrival waits.</summary>
        internal static readonly TimeSpan FootUnknownBudget = TimeSpan.FromSeconds(20);

        /// <summary>How long a cancel that could not be delivered is tried again.</summary>
        internal static readonly TimeSpan FootCancelInterval = TimeSpan.FromSeconds(1);

        /// <summary>
        /// The outcome of the entry is unknown (no answer, a time-out, a server error): the region beyond may hold the avatar, shown to the other viewers, with no way for this region to tell. The crossing is cancelled there
        /// (<see cref="CrossingMessageKind.Cancel"/>, with the chain and epoch of the entry): a held avatar of that crossing whose viewer has not arrived is undone, and a cancel that comes before the entry is recorded so that
        /// the entry is refused (<see cref="CrossingAnswer.Removed"/>, <see cref="CrossingAnswer.Recorded"/>); <see cref="CrossingAnswer.Nothing"/> says the region beyond holds nothing of the crossing. A cancel rather than the
        /// rider query because only a cancel is final: the query answers <c>root</c> for a held avatar as for a root, and cannot stop a hold that the entry that was lost is about to make. Once the region beyond has let go,
        /// this region records the epoch it sent (so the next offer is higher: it is refused as stale otherwise) and the avatar stays here, to be offered again later. Until then the pass-on is not settled, so that no viewer is made a root
        /// here (the avatar may be held beyond). When the cancel could not be delivered within <see cref="FootUnknownBudget"/> the avatar stays here and is not offered again, and the cancel is tried again in the background for as long
        /// as the hold could last there; the residual is a copy beyond for up to its 30 s when the region beyond cannot be reached for that long.
        /// </summary>
        private async Task<bool> LetTheRegionBeyondGoAsync(SimpleRegionInfo target, HeldRiderEntry entry)
        {
            if (await TellTheRegionBeyondToLetGoAsync(target, entry, FootUnknownBudget).ConfigureAwait(false))
                return true;

            Volatile.Write(ref m_footRetryAt, ProvisionalClock() + (long)HeldRules.Timeout.TotalMilliseconds);   // not offered again from here: the copy beyond may still be there
            TimeSpan rest = entry.Remaining() + HeldRules.PointerMargin;
            if (rest > TimeSpan.Zero)
                _ = Task.Run(() => TellTheRegionBeyondToLetGoAsync(target, entry, rest));
            return false;
        }

        private async Task<bool> TellTheRegionBeyondToLetGoAsync(SimpleRegionInfo target, HeldRiderEntry entry, TimeSpan budget)
        {
            Stopwatch spent = Stopwatch.StartNew();
            while (true)
            {
                CrossingAnswer answer = CrossingAnswer.Unreachable;
                try
                {
                    answer = await m_scene.SendCrossingMessageAsync(CrossingMessageKind.Cancel, target, UUID, entry.State.AuthorityChain, entry.State.AuthorityEpoch).ConfigureAwait(false);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    m_log.WarnFormat("[CROSSING]: {0} the region beyond could not be told to let go: {1}", UUID, e.Message);
                }

                if (answer == CrossingAnswer.Removed || answer == CrossingAnswer.Recorded || answer == CrossingAnswer.Nothing)
                {
                    Authority.NextForSending(m_scene.RegionInfo.RegionHandle, out _);   // the epoch the entry carried is spent there: the next offer is higher
                    Volatile.Write(ref m_footRetryAt, ProvisionalClock() + (long)FootRetryRefused.TotalMilliseconds);
                    return true;
                }
                if (spent.Elapsed + FootCancelInterval >= budget)
                    return false;
                await Task.Delay(FootCancelInterval).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The region beyond took the provisional root as a held avatar: it is its avatar now. The character is removed and the crossing recorded as taken (the region left, which asks, is told <c>superseded</c>, never <c>unknown</c>,
        /// so it never takes the avatar back), a forward pointer is kept for as long as the hold can last, and the presence stays a child that holds the viewer's circuit and answers its arrival with a redirect
        /// (<see cref="RedirectViewer"/>). This region is listed at the user server for the time left, as a region that holds a ride's circuit is (<see cref="NoteRideCommitted"/>). No tombstone is written: that would answer <c>unknown</c>.
        /// </summary>
        private bool CompleteProvisionalPassOn(ProvisionalState state, HeldRide bag, ulong nextHandle, string capsPathAtNext, TimeSpan left)
        {
            JoltCharacter pa;
            IClientAPI viewer;
            lock (m_posInfo)
            {
                if (!ReferenceEquals(m_provisional, state) || !m_isChildAgent)
                {
                    m_log.WarnFormat("[CROSSING]: {0} was taken on by region {1}, but its provisional state here has changed: the held avatar there ends at its time", UUID, nextHandle);
                    return false;
                }
                m_provisional = null;
                m_arrivalWatch = null;
                viewer = m_controllingClient;
                pa = PhysicsActor;
                if (pa != null)
                {
                    Vector3 where = pa.Position;
                    m_posInfo.SetPosition(where.X, where.Y, where.Z);
                }
                m_scene.TakenCrossings.Record(UUID, state.Sender, state.Chain, state.Epoch);
                m_scene.ForwardPointers.Set(new ForwardPointer
                {
                    AgentId = UUID, SessionId = bag.PassOnSession, SecureSessionId = viewer != null ? viewer.SecureSessionId : UUID.Zero, NextHandle = nextHandle,
                    NextPath = String.IsNullOrEmpty(capsPathAtNext) ? bag.PassOnCapsPath : capsPathAtNext,
                    ReceivedFrom = state.Sender, Chain = state.Chain, ReceivedEpoch = state.Epoch, SentEpoch = bag.PassOnSentEpoch,
                    ExpiresAt = m_scene.ForwardPointers.Clock() + (long)(bag.PassOnLeft + HeldRules.PointerMargin).TotalMilliseconds,
                    Incoming = null,
                });
                m_passedOn = true;
                GameControlModule?.DropState(UUID);   // the avatar went on: what this region held of its controller is stale if it comes back (ADR scripting/0009 point 7.8)
                m_rideCommittedUntil = ProvisionalClock() + (long)bag.PassOnLeft.TotalMilliseconds;
            }

            m_characterIsProvisional = false;
            RemoveProvisionalCharacter(pa);
            CloseIncomingControlsWindow();
            lock (m_forcesList)
                m_forcesList.Clear();
            m_serializedAttachmentData = null;
            m_attachmentsStoppedBySender = null;
            m_scene.StatsReporter?.Measurements.ProvisionalCounted(ProvisionalOutcome.PassedOn);
            m_log.InfoFormat("[CROSSING]: {0} went on alone from {1} to region {2} as a held avatar: a child here again, holding the viewer's circuit", UUID, m_scene.RegionInfo.RegionName, nextHandle);
            if (viewer != null)
                ReportHeld(viewer.SessionId, bag.PassOnLeft);
            return true;
        }
    }
}
