using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Physics;
using Halcyon.Physics.Manager;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// A held avatar (ADR 0048 points 2, 3, 4 and 10): from the acceptance of an acknowledged ride whose vehicle is here until its viewer takes it over, the rider's avatar is a <b>root</b> of this region,
    /// seated on its seat and shown to the other viewers, whose <see cref="ControllingClient"/> is a <see cref="HeldClient"/> of the region's own: every send to "the avatar's client" goes nowhere, nothing comes from it,
    /// and instant messages are kept. The viewer's own circuit (the neighbour circuit the presence had as a child) is <b>parked</b>: kept by the presence, its circuit open, detached from the presence's events but for the
    /// viewer's <c>CompleteAgentMovement</c>, which takes the avatar over (<see cref="TakeOverHeld"/>): the parked client is the avatar's client again and the viewer-facing half of an arrival runs, with nothing changed
    /// for scripts or the other viewers. A cancel from the region left undoes the hold (<see cref="UndoHeld"/>); the 30 s from the acceptance, a log-off from the grid, a kick or a local close end the session as a
    /// logout looks to everyone else (<see cref="EndHeldSession"/>). <c>docs/crossings.md</c> has every place that reads <see cref="IsHeld"/>.
    /// </summary>
    public partial class ScenePresence
    {
        /// <summary>What the hold is for: the seat, the crossing it was accepted for (a retry of the same ride with a higher epoch replaces the epoch) and the end of its time.</summary>
        private sealed class HeldRide
        {
            public UUID PartId;
            public uint Epoch;
            public ulong Chain;
            public ulong Sender;
            /// <summary>The region the viewer was last live in before the ride was first held (ADR 0048 point 6): this hold's sender when the ride was first held here, the entry's word otherwise, carried unchanged at every hop. 0: not known (the entry came from a region that does not carry it), and the 30 s end asks <see cref="Sender"/>.</summary>
            public ulong FirstRegion;
            /// <summary><see cref="ProvisionalClock"/>: the first acceptance plus <see cref="HeldRules.Timeout"/>. A retry does not move it (ADR 0048 point 6: at most 30 s from the first acceptance).</summary>
            public long DeadlineMilliseconds;
            /// <summary>A script that took the controls with <c>pass_on</c> asked, while the avatar was held, for the vehicle controls to be sent again to the viewer: it is done at the takeover.</summary>
            public bool ResendVehicleControlsAtTakeover;
            /// <summary>The estate tools sent the avatar home while it was held (<see cref="DeferTeleportHome"/>): done when the viewer has taken it over.</summary>
            public bool TeleportHomeAtTakeover;
            /// <summary>Set when the hold is complete (the root, the seat, the attachments, the other viewers told): a takeover, a cancel or an end that comes while it is being made waits for it.</summary>
            public readonly ManualResetEventSlim Ready = new ManualResetEventSlim(false);
            /// <summary>The avatar is being passed on with its vehicle (<see cref="TryBeginPassOn"/>): nothing else renews, ends, undoes or takes over the hold until the outcome is known. Under <see cref="m_posInfo"/>.</summary>
            public volatile bool PassingOn;
            /// <summary>Set when no pass-on is under way (the initial state, and after <see cref="CompletePassOn"/> or <see cref="AbandonPassOn"/>).</summary>
            public readonly ManualResetEventSlim PassOnSettled = new ManualResetEventSlim(true);
            /// <summary>The seat the pass-on takes the avatar from.</summary>
            public SceneObjectPart PassOnSeat;
            /// <summary>The pass-on is an avatar on foot crossing alone (ADR 0048 point 12): it has no seat, and no controls are relayed to the region entered.</summary>
            public bool PassOnOnFoot;
            /// <summary>The attachments whose scripts the pass-on stopped to carry them, and the instant messages it copied: given back or let go at the outcome.</summary>
            public List<SceneObjectGroup> PassOnAttachments;
            public List<GridInstantMessage> PassOnMessages;
            /// <summary>What the pass-on sent with the avatar and what the forward pointer needs of it: the capability path chosen for the region entered, the epoch sent, the viewer's session and the time that was left.</summary>
            public string PassOnCapsPath;
            public uint PassOnSentEpoch;
            public UUID PassOnSession;
            public TimeSpan PassOnLeft;
            /// <summary>The forward pointer this hold replaced (this region passed the avatar on earlier and the vehicle has come back with it), kept so that a cancel of the ride back puts it where it was (<see cref="UndoHeld"/>): the avatar is still held in the region it went to.</summary>
            public ForwardPointer ReplacedPointer;
            /// <summary>Whether this presence had passed the avatar on before the hold (<see cref="PassedOn"/>), restored with <see cref="ReplacedPointer"/>.</summary>
            public bool ReplacedPassedOn;
            /// <summary>
            /// The window of the replaced pointer, with the sender and the epoch it was opened for: the region the ride first came from keeps forwarding the viewer's keys to this region with that epoch, which is older than
            /// the one the avatar came back with, and these still reach the vehicle's scripts (<see cref="AcceptForwardedControls"/>).
            /// </summary>
            public ulong AlternateSender;
            public uint AlternateEpoch;
            public IncomingControlsWindow AlternateWindow;
        }

        /// <summary>What <see cref="AttachViewerToHeld"/> made of a viewer's circuit that came to a region that holds its avatar.</summary>
        internal enum HeldAttachment
        {
            /// <summary>The presence is not a held avatar this applies to: the circuit is an ordinary one.</summary>
            NotHeld,
            /// <summary>The circuit is the held avatar's viewer's now: its <c>CompleteAgentMovement</c> takes the avatar over.</summary>
            Attached,
            /// <summary>The circuit is not the held avatar's session, or the avatar's viewer is attached already, or its session is ending: the circuit is closed and never makes a presence.</summary>
            Refused,
        }

        /// <summary>The longest a takeover, an end or an undo waits for the outcome of a pass-on (the region entered answers within the bound of a crossing's request).</summary>
        private static readonly TimeSpan PassOnWait = TimeSpan.FromSeconds(40);

        /// <summary>The held avatar this presence was went on with its vehicle to another region (<see cref="CompletePassOn"/>); cleared when a later crossing or teleport update comes for the presence.</summary>
        private volatile bool m_passedOn;

        /// <summary>The longest a takeover waits for the hold it takes over to be complete (it takes milliseconds; the viewer sends its <c>CompleteAgentMovement</c> once).</summary>
        private static readonly TimeSpan HoldReadyWait = TimeSpan.FromSeconds(5);

        private volatile HeldRide m_held;
        /// <summary>
        /// The forward pointer (and whether the avatar had been passed on) that the update of a crossing to this region removed (<see cref="ChildAgentDataUpdate2"/>): the hold the update leads to keeps it for a cancel
        /// (<see cref="HeldRide.ReplacedPointer"/>), and an entry that is then not taken gives it back (<see cref="RestoreForgottenPointer"/>). Under <see cref="m_posInfo"/>.
        /// </summary>
        private ForwardPointer m_forgottenPointer;
        private bool m_forgottenPassedOn;
        private IClientAPI m_parkedClient;
        /// <summary>The hold is being ended or undone: nothing else ends, renews or takes it over (under <see cref="m_posInfo"/>).</summary>
        private bool m_heldSessionEnding;
        /// <summary>Whether the presence holds one of the region's held slots (<see cref="Scene.TryReserveHeldSlot"/>): 1 from the hold until it is given back, once.</summary>
        private int m_ownsHeldSlot;
        /// <summary>The removal of the presence was claimed (<see cref="ClaimRemoval"/>): a second one does nothing.</summary>
        private bool m_removalClaimed;
        /// <summary>
        /// Taken for the whole of a change of the held state that spans more than one step (the undo, the start of an end, the takeover's swap) and by <see cref="ClaimRemoval"/>, so that a removal never runs in the
        /// middle of one. Taken before <see cref="m_posInfo"/>.
        /// </summary>
        private readonly object m_heldTransition = new object();

        /// <summary>Whether this presence is a held avatar: a root of the region whose client is the region's stand-in while its viewer is late (ADR 0048 point 2). The one new question the region asks.</summary>
        public bool IsHeld
        {
            get { return m_held != null; }
        }

        /// <summary>
        /// Whether the held avatar this presence was has gone on with its vehicle to another region (ADR 0048 point 3): the presence is a child of this region now (the viewer's circuit), or gone, and the viewer's
        /// <c>CompleteAgentMovement</c> here makes no root: the forward pointer sends the viewer on to the region that holds the avatar (<see cref="RedirectViewer"/>).
        /// </summary>
        public bool PassedOn
        {
            get { return m_passedOn; }
        }

        /// <summary>The viewer's own client, parked while the avatar is held (null when there is none, or its circuit closed).</summary>
        internal IClientAPI ParkedClient
        {
            get { lock (m_posInfo) return m_parkedClient; }
        }

        /// <summary>The capability path this region registered for the viewer's circuit (the one the viewer's seed capability for this region carries), or null when there is none.</summary>
        internal string RegisteredCapsPath
        {
            get { return m_connection?.CircuitData?.CapsPath; }
        }

        /// <summary>
        /// The forward pointer that the update of a crossing took away (<see cref="ChildAgentDataUpdate2"/>) is put back: the entry the update came with was not taken as a held avatar, so the avatar is still where the pointer says.
        /// </summary>
        internal void RestoreForgottenPointer()
        {
            lock (m_posInfo)
            {
                if (m_held != null)
                    return;
                ForwardPointer pointer = m_forgottenPointer;
                m_forgottenPointer = null;
                if (m_forgottenPassedOn)
                    m_passedOn = true;
                m_forgottenPassedOn = false;
                if (pointer != null)
                    m_scene.ForwardPointers.Restore(pointer);
            }
        }

        /// <summary>The region the viewer was last live in before the ride was first held, as this hold carries it (0 when not known).</summary>
        internal ulong HeldFirstRegion
        {
            get { return m_held?.FirstRegion ?? 0; }
        }

        /// <summary>
        /// Whether this presence is the rider of <paramref name="session"/> in the sense of the rider query (ADR 0048 point 4): held, or a root with its viewer, and the session is the one of its viewer (its parked circuit
        /// or its stand-in's circuit). A child (a passed-on avatar included) is not here.
        /// </summary>
        internal bool IsRiderOfSession(UUID session)
        {
            if (session == UUID.Zero)
                return false;
            IClientAPI parked;
            lock (m_posInfo)
            {
                if (m_isChildAgent && m_held == null)
                    return CrossingIsUncommitted && m_controllingClient != null && m_controllingClient.SessionId == session;   // the viewer is not yet told to cross: the avatar may still be taken back here (ADR 0048 point 12)
                parked = m_parkedClient;
            }
            IClientAPI client = m_controllingClient;
            return (client != null && client.SessionId == session) || (parked != null && parked.SessionId == session);
        }

        /// <summary>
        /// A viewer's circuit came to this region, which holds its avatar and has none of its viewer's circuit (the redirect of ADR 0048 point 4: the region entered registered the circuit with the entry): when it is the
        /// held avatar's session it is parked as the viewer's, so that its <c>CompleteAgentMovement</c> takes the avatar over, and no second presence is made. A circuit of another session, or one for a held avatar whose viewer
        /// is attached already or whose session is ending, is refused.
        /// </summary>
        internal HeldAttachment AttachViewerToHeld(IClientAPI viewer)
        {
            lock (m_heldTransition)
            {
                lock (m_posInfo)
                {
                    if (m_held == null)
                        return HeldAttachment.NotHeld;
                    if (m_heldSessionEnding || m_parkedClient != null || viewer == null)
                        return HeldAttachment.Refused;
                    IClientAPI standIn = m_controllingClient;
                    if (standIn == null || viewer.SessionId == UUID.Zero || viewer.SessionId != standIn.SessionId)
                        return HeldAttachment.Refused;

                    m_parkedClient = viewer;
                    viewer.OnCompleteMovementToRegion += CompleteMovement;
                    viewer.OnLogout += ParkedViewerLoggedOut;
                }
            }
            m_log.InfoFormat("[CROSSING]: the viewer of the held avatar {0} connected to {1}: its circuit is parked until it takes the avatar over", UUID, m_scene.RegionInfo.RegionName);
            return HeldAttachment.Attached;
        }

        /// <summary>
        /// The acceptance of the ride of <paramref name="epoch"/> of <paramref name="chain"/>, which <paramref name="sender"/> sent, for a rider whose seat is in this region (ADR 0048 point 3): the viewer's client is parked,
        /// the stand-in attached, and the presence becomes a root with a new local id, seated without a <c>changed</c> event, its attachments rezzed from the update, the vehicle's scripts told, and the other viewers sent its
        /// full update; its own viewer is sent nothing. Returns false, and changes nothing, for an avatar this does not apply to (a bot, no seat, a seat that is not here or is going, a presence with no viewer's client).
        /// </summary>
        internal bool BeginHeld(uint epoch, ulong chain, ulong sender, bool slotReserved = false, TimeSpan? timeLeft = null, ulong? firstRegion = null)
        {
            if (!slotReserved && !m_scene.TryReserveHeldSlot())
                return false;   // the region holds as many as it may (ADR 0048 point 2)
            if (!BeginHeldWithSlot(epoch, chain, sender, timeLeft, firstRegion: firstRegion))
            {
                if (!slotReserved)
                    m_scene.ReleaseHeldSlot();
                return false;
            }
            return true;
        }

        /// <summary>
        /// The acceptance of the entry of an avatar on foot that crossed here alone (ADR 0048 point 12): <see cref="BeginHeld"/> for a presence with no seat. The avatar is made a held root standing where the update
        /// put it, with its character moving as it was (nothing reaches it from a viewer), and the slot is the caller's as <see cref="BeginHeld"/>'s is.
        /// </summary>
        internal bool BeginHeldStanding(uint epoch, ulong chain, ulong sender, bool slotReserved = false, TimeSpan? timeLeft = null, ulong? firstRegion = null)
        {
            if (!slotReserved && !m_scene.TryReserveHeldSlot())
                return false;
            if (!BeginHeldWithSlot(epoch, chain, sender, timeLeft, standing: true, firstRegion: firstRegion))
            {
                if (!slotReserved)
                    m_scene.ReleaseHeldSlot();
                return false;
            }
            return true;
        }

        /// <summary><see cref="BeginHeld"/> with the region's slot taken: on true the presence owns it, on false the caller still does.</summary>
        private bool BeginHeldWithSlot(uint epoch, ulong chain, ulong sender, TimeSpan? timeLeft, bool standing = false, ulong? firstRegion = null)
        {
            if (!m_isChildAgent || IsBot || (!standing && m_requestedSitTargetUUID == UUID.Zero) || (standing && m_requestedSitTargetUUID != UUID.Zero))
                return false;

            SceneObjectPart part = standing ? null : GetSitTargetPart();
            SceneObjectGroup group = part == null ? null : part.ParentGroup;
            if (!standing && (group == null || group.IsDeleted || group.IsAttachment))
                return false;

            IClientAPI viewer = m_controllingClient;
            if (viewer == null)
                return false;
            // A presence a held rider entry made in this region has the stand-in as its client already (the region has no circuit of the viewer: nothing to park); any other client that is silent is not a viewer's.
            HeldClient preMade = viewer as HeldClient;
            if (viewer is SilentClient && preMade == null)
                return false;

            HeldClient standIn = preMade ?? HeldClient.StandingInFor(viewer, m_connection?.CircuitData, m_scene, Firstname, Lastname, AbsolutePosition);
            standIn.SessionEnding = EndHeldSession;
            standIn.MessageNotKept = StoreMessageOffline;
            TimeSpan left = timeLeft ?? HeldRules.Timeout;
            HeldRide held = new HeldRide
            {
                PartId = part != null ? part.UUID : UUID.Zero, Epoch = epoch, Chain = chain, Sender = sender, FirstRegion = firstRegion ?? sender,
                DeadlineMilliseconds = ProvisionalClock() + (long)left.TotalMilliseconds,
            };

            lock (m_posInfo)
            {
                if (!m_isChildAgent || m_held != null || m_removalClaimed)
                    return false;   // a presence whose removal has begun is not held
                if (preMade == null)
                {
                    // The swap is the presence's own step: the viewer's events let go, the stand-in's registered. The parked viewer keeps one subscription, its CompleteAgentMovement, which is the takeover.
                    UnregisterFromEvents();
                    m_parkedClient = viewer;
                    m_controllingClient = standIn;
                    RegisterToEvents();
                    viewer.OnCompleteMovementToRegion += CompleteMovement;
                    viewer.OnLogout += ParkedViewerLoggedOut;
                }
                // A region holds the avatar or a pointer for it, never both; the pointer is kept on the hold, so that a cancel of this ride gives it back (the avatar is held in the region it went to).
                ForwardPointer replaced = m_scene.ForwardPointers.Remove(UUID);
                bool wasPassedOn = m_passedOn || replaced != null;
                if (replaced == null)
                {
                    replaced = m_forgottenPointer;
                    wasPassedOn |= m_forgottenPassedOn;
                }
                m_forgottenPointer = null;
                m_forgottenPassedOn = false;
                held.ReplacedPointer = replaced;
                held.ReplacedPassedOn = wasPassedOn;
                if (replaced != null && replaced.Incoming != null)
                {
                    held.AlternateSender = replaced.ReceivedFrom;
                    held.AlternateEpoch = replaced.ReceivedEpoch;
                    held.AlternateWindow = replaced.Incoming;
                }
                m_passedOn = false;
                m_held = held;
                m_heldSessionEnding = false;
                m_ownsHeldSlot = 1;
                m_isChildAgent = false;
                m_arrivalWatch = null;   // the hold has its own end (UpdateHeld)
            }

            try
            {
                MakeHeldRoot(standing);
            }
            finally
            {
                held.Ready.Set();   // the viewer's CompleteAgentMovement may have come meanwhile: its takeover goes on now
            }

            m_log.InfoFormat("[CROSSING]: {0} held {1} at the acceptance (epoch {2}, {3:0} ms left): {4}", UUID, standing ? "standing, having crossed on foot" : "on its seat " + part.UUID, epoch, left.TotalMilliseconds,
                preMade == null ? "the viewer's circuit is parked until it takes the avatar over" : "the region has no circuit of the viewer");
            ReportHeld(standIn.SessionId, left);
            return true;
        }

        /// <summary>
        /// Tells the user server this region holds the avatar (<c>agent_held</c>, ADR 0048 point 5), off the frame and off the crossing's path. <c>stale</c> says the session is not the agent's current one
        /// (a new login came first): what the region holds is dropped at once, as a log-off from the grid drops it. No answer (a user server of 10.0.x, or one that is down) changes nothing: the avatar is held for its time.
        /// </summary>
        private void ReportHeld(UUID session, TimeSpan left)
        {
            Scene scene = m_scene;
            ulong handle = scene.RegionInfo.RegionHandle;
            UUID agent = UUID;
            Util.FireAndForget(o =>
            {
                if (scene.HeldReports.List(agent, session, handle, left) == HeldListing.Stale)
                    EndBecauseTheSessionIsSuperseded(session);
            });
        }

        /// <summary>
        /// A verified arrival of another session of this agent came to the region (the user server's <c>expect_user</c> of a new login, or a child agent): this held avatar may be the old session's. The user server is asked
        /// again (<c>agent_held</c> with the time that is left), off the caller's path; <c>stale</c> ends the hold at once, as for the first report, so that the new viewer's circuit is not refused while the old avatar is
        /// still here. The arriving session is never taken as the newer one on its own word: only the user server's answer ends anything, and no answer changes nothing. The held session itself arriving (a child agent of it) asks nothing.
        /// </summary>
        internal void NoteArrivalOfSession(UUID arrivingSession)
        {
            HeldRide held;
            UUID heldSession;
            long leftMilliseconds;
            lock (m_posInfo)
            {
                held = m_held;
                if (held == null || m_heldSessionEnding || held.PassingOn || arrivingSession == UUID.Zero || !(m_controllingClient is HeldClient standIn))
                    return;
                heldSession = standIn.SessionId;
                leftMilliseconds = held.DeadlineMilliseconds - ProvisionalClock();
            }
            if (heldSession == UUID.Zero || heldSession == arrivingSession || leftMilliseconds <= 0)
                return;
            ReportHeld(heldSession, TimeSpan.FromMilliseconds(leftMilliseconds));
        }

        /// <summary>The user server said the held session is not the current one: ends it here without telling the user server (it said so), and drops a pointer this region kept for it.</summary>
        private void EndBecauseTheSessionIsSuperseded(UUID session)
        {
            m_endedByTheGrid = true;
            ForwardPointer pointer = m_scene.ForwardPointers.Find(UUID, session);
            if (pointer != null)
                m_scene.ForwardPointers.Remove(UUID);
            if (m_controllingClient is HeldClient standIn && standIn.SessionId == session)
                EndHeldSession(HeldRules.SupersededMessage);
        }

        /// <summary>The held avatar's session ended on the grid's say (a <c>logoff_user</c> with its session, or <c>stale</c>): the user server is not told it ended.</summary>
        internal void NoteEndedByTheGrid()
        {
            m_endedByTheGrid = true;
        }

        private volatile bool m_endedByTheGrid;

        /// <summary>When the commit of a ride that left this presence as a child runs out (<see cref="ProvisionalClock"/>); 0 for a presence that did not ride away.</summary>
        private long m_rideCommittedUntil;

        /// <summary>
        /// The viewer was told to cross with an acknowledged ride (ADR 0048 point 5): this region now holds the viewer's circuit as a child while the user server's location moves to the held avatar, so it is listed
        /// (<c>agent_held</c>, the whole of the 30 s), and a deliberate logout of the viewer on this circuit ends the session at the user server.
        /// </summary>
        internal void NoteRideCommitted()
        {
            IClientAPI viewer = m_controllingClient;
            if (viewer == null || !m_isChildAgent)
                return;
            m_rideCommittedUntil = ProvisionalClock() + (long)HeldRules.Timeout.TotalMilliseconds;
            ReportHeld(viewer.SessionId, HeldRules.Timeout);
        }

        /// <summary>A child presence of a ride whose viewer logs out within the 30 s: the session ends at the user server, which drops it everywhere (the logout would find no root here).</summary>
        private void EndTheRidesSession()
        {
            IClientAPI viewer = m_controllingClient;
            if (viewer == null || !m_isChildAgent || m_rideCommittedUntil == 0 || ProvisionalClock() >= m_rideCommittedUntil)
                return;
            m_rideCommittedUntil = 0;
            Scene scene = m_scene;
            UUID agent = UUID;
            UUID session = viewer.SessionId;
            Util.FireAndForget(o => scene.HeldReports.Ended(agent, session, scene.RegionInfo.RegionHandle, String.Empty));
        }

        /// <summary>A message the stand-in does not keep for the viewer goes to the offline store through the region's ordinary offline path (ADR 0048 point 2).</summary>
        private void StoreMessageOffline(GridInstantMessage im)
        {
            m_scene.EventManager.TriggerOnHeldAvatarMessageToStore(im);
        }

        /// <summary>The viewer asked to log out on the circuit parked here: the session ends as at the 30 s, and the user server is told (ADR 0048 point 6).</summary>
        private void ParkedViewerLoggedOut(IClientAPI viewer)
        {
            if (TryBeginEndingHeld(out IClientAPI parked))
                Util.FireAndForget(o => FinishEndingHeld(parked, null, reportEnd: true));
        }

        /// <summary>Tests only: run while the held avatar is being prepared to go on with its vehicle (<see cref="TryBeginPassOn"/>), so that a test can make the pass-on slow on purpose.</summary>
        internal Action PassOnHook;

        /// <summary>Tests only: run, with the kind of change (<c>cancel</c> or <c>end</c>), after the wait for a pass-on and before the locks a change of the held state takes, so that a test can begin a pass-on exactly there.</summary>
        internal Action<string> HeldChangeHook;

        /// <summary>Tests only: run at the start of making the hold (<see cref="MakeHeldRoot"/>), so that a test can make the hold slow on purpose.</summary>
        internal Action HoldMakingHook;

        /// <summary>
        /// Ends the held avatar's session with <paramref name="message"/> to its viewer (an estate ban, a parcel eject: the tools that would send a root away). Returns false, and does nothing, when the avatar is not held.
        /// </summary>
        public bool EndHeldSessionWith(string message)
        {
            if (!IsHeld)
                return false;
            EndHeldSession(message);
            return true;
        }

        /// <summary>The estate tools sent a held avatar home (<see cref="Scene.TeleportClientHome"/>): it is sent home when its viewer has taken it over. Returns false when the avatar is not held.</summary>
        internal bool DeferTeleportHome()
        {
            lock (m_posInfo)
            {
                HeldRide held = m_held;
                if (held == null || m_heldSessionEnding)
                    return false;
                held.TeleportHomeAtTakeover = true;
                return true;
            }
        }

        /// <summary>Waits, a bounded time, for the hold <paramref name="held"/> to be complete: a change of the held state never runs while <see cref="MakeHeldRoot"/> is still making it.</summary>
        private void WaitUntilHoldIsMade(HeldRide held, string what)
        {
            if (held != null && !held.Ready.Wait(HoldReadyWait))
                m_log.WarnFormat("[CROSSING]: {0} the {1} waited {2} s for the hold to be complete: it goes on", UUID, what, HoldReadyWait.TotalSeconds);
        }

        /// <summary>The region's held slot given back, once (the takeover, the undo, the presence's close).</summary>
        private void ReleaseHeldSlotOnce()
        {
            if (Interlocked.Exchange(ref m_ownsHeldSlot, 0) == 1)
                m_scene.ReleaseHeldSlot();
        }

        /// <summary>What a removal of the presence (<see cref="Scene.RemoveClient"/>) is to do.</summary>
        internal enum RemovalClaim
        {
            /// <summary>Remove it: this is the one removal.</summary>
            Remove,
            /// <summary>The viewer's parked circuit closed: the held avatar does not belong to it and stays (its parked client is dropped).</summary>
            KeepHeld,
            /// <summary>Another removal of this presence has begun: nothing more.</summary>
            AlreadyRemoving,
        }

        /// <summary>
        /// Claims the removal of this presence, once (one end, one count). A held avatar whose session is not ending is kept, and the removal is read as its parked circuit closing; a change of
        /// the held state in progress (an undo, the takeover's swap) is waited for, so that the decision is made on a settled state.
        /// </summary>
        internal RemovalClaim ClaimRemoval()
        {
            lock (m_heldTransition)
            {
                lock (m_posInfo)
                {
                    if (m_held != null && !m_heldSessionEnding)
                    {
                        IClientAPI viewer = m_parkedClient;
                        if (viewer != null)
                        {
                            viewer.OnCompleteMovementToRegion -= CompleteMovement;
                            viewer.OnLogout -= ParkedViewerLoggedOut;
                            m_parkedClient = null;
                            m_log.InfoFormat("[CROSSING]: {0} the parked circuit of a held avatar closed: the avatar stays held", UUID);
                        }
                        return RemovalClaim.KeepHeld;
                    }
                    if (m_removalClaimed)
                        return RemovalClaim.AlreadyRemoving;
                    m_removalClaimed = true;
                    return RemovalClaim.Remove;
                }
            }
        }

        /// <summary>The held presence made a root and shown: <see cref="BeginHeld"/>'s second half, outside the presence's lock.</summary>
        private void MakeHeldRoot(bool standing = false)
        {
            HoldMakingHook?.Invoke();
            // The root, as an arriving rider is made one (MakeRootAgent's seated branch): the location reported (SetRootAgentScene), a new local id, seated without a changed event, AvatarsToExpect counted down and
            // changed(CHANGED_REGION) when it is the last (ADR 0048 point 1), and the vehicle's scripts told (OnCrossedAvatarReady), so that they take the controls again from the permission they kept.
            // An avatar on foot that names its ride (ADR 0050 point 12: a late rider that crossed with it) is put on the ride where it is now, as a provisional root is (BeginProvisionalRoot): at the ride's pose times the place
            // it stood at, not moved on by the time since, and kept where the ride took it up to the reach outside the region.
            Vector3 at = AbsolutePosition;
            UUID rideGroup = standing ? m_arrivalRide : UUID.Zero;
            m_arrivalRide = UUID.Zero;
            bool onRide = rideGroup != UUID.Zero && TryPlaceOnRide(m_scene, rideGroup, m_arrivalPlace, out at, out UUID _);
            EndRide();
            if (onRide)
            {
                StartRiding(rideGroup);
                bool outside = !Util.IsValidRegionXY(at);
                KeepInside(ref at);
                if (outside && Util.IsValidRegionXY(at))
                    EndRide();   // the neighbour's copy does not let it be there: it stands where the region's edge is
                _childAgentUpdateTime = 0;
                m_crossingSuspendedMilliseconds = 0f;
            }
            else
                at = AbsolutePosition;
            MakeRootAgent(at);
            if (standing)
            {
                // An avatar on foot has a character of its own, which keeps the motion it came with (a held avatar takes no input: the region left's forwarded controls are not taken for it).
                bool flying = (m_AgentControlFlags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_FLY) != 0;
                AddToPhysicalScene(flying, onRide ? DeckOf(rideGroup)?.RootPart?.PhysActor : null);
                if (PhysicsActor != null && m_forceFly)
                    PhysicsActor.Flying = true;
                else if (PhysicsActor != null && m_flyDisabled)
                    PhysicsActor.Flying = false;
            }
            RezAttachmentsFromUpdate();

            // Shown to the other viewers as any root (the avatar's own client is the stand-in: nothing reaches its viewer, ADR 0048 context, viewers point 6).
            AgentInRegion = AgentInRegionFlags.FullyInRegion;
            SettlePrivacy(arriving: true);   // the region left is told the zone now, not at the takeover: the viewers there still have the avatar drawn
            SceneView.SendInitialFullUpdateToAllClients();
            SendAnimPack();
        }

        /// <summary>Whether an update of <paramref name="chain"/> from <paramref name="sender"/> for <paramref name="seat"/> is a ride this presence is held for.</summary>
        internal bool IsRetryOfHeld(ulong chain, ulong sender, UUID seat)
        {
            HeldRide held = m_held;
            return held != null && held.Chain == chain && held.Sender == sender && held.PartId == seat;
        }

        /// <summary>
        /// A retry of the held ride (a higher epoch of the same chain from the same sender, the same seat): the hold stays as it is, with its first deadline, and the retry's epoch is the one held (ADR 0048 point 6).
        /// Returns false when the update is not a retry of the held ride.
        /// </summary>
        internal bool RenewHeld(uint epoch, ulong chain, ulong sender, UUID seat)
        {
            lock (m_posInfo)
            {
                HeldRide held = m_held;
                if (held == null || m_heldSessionEnding || held.PassingOn || held.Chain != chain || held.Sender != sender || held.PartId != seat || epoch <= held.Epoch)
                    return false;
                held.Epoch = epoch;
                return true;
            }
        }

        /// <summary>The attachments the crossing's update carried, rezzed with their scripts started as a crossing starts them (<see cref="PostProcessMakeRootAgent"/>'s step, done at the hold).</summary>
        private void RezAttachmentsFromUpdate()
        {
            if (m_serializedAttachmentData == null)
                return;

            long attachmentsTimestamp = Stopwatch.GetTimestamp();
            bool attachedByCrossing = (m_locomotionFlags & AgentLocomotionFlags.Crossing) != 0;

            m_log.InfoFormat("[SCENE PRESENCE]: Rezzing {0} attachments for {1}", m_serializedAttachmentData.Count, UUID);

            HashSet<UUID> itemsThisUpdate = new HashSet<UUID>();
            List<byte[]> incoming = LimitIncomingAttachments(m_serializedAttachmentData);
            for (int index = 0; index < incoming.Count; index++)
            {
                // What the previous region sent is checked before it is rezzed.
                if (!TryAcceptIncomingAttachment(incoming[index], out SceneObjectGroup attachment, itemsThisUpdate))
                    continue;

                attachment.ScriptsStoppedByCrossing = CrossingStop.From(m_attachmentsStoppedBySender, index, m_attachmentsReceivedTimestamp);

                if (m_scene.AddSceneObjectFromOtherRegion(attachment.UUID, attachment, (m_locomotionFlags & AgentLocomotionFlags.Teleport) != 0))
                {
                    UUID itemID = attachment.GetFromItemID();
                    UUID assetID = attachment.UUID;

                    if (!attachment.IsTempAttachment)
                        m_appearance.SetAttachment(attachment.AttachmentPoint, false, itemID, assetID);

                    attachment.CreateScriptInstances(0, ScriptStartFlags.FromCrossing, m_scene.DefaultScriptEngine, (int)ScriptStateSource.PrimData, null);
                    attachment.ScriptsStoppedByCrossing = null;   // each script's load request holds it now
                }
            }

            m_serializedAttachmentData = null;
            m_attachmentsStoppedBySender = null;

            if (attachedByCrossing)
                CrossingTimer.RecordPhase(Scene.StatsReporter?.Measurements, m_requestedSitTargetID != 0 ? CrossingKind.AvatarSeated : CrossingKind.Avatar, UUID, CrossingPhase.Attachments, Stopwatch.GetElapsedTime(attachmentsTimestamp));
        }

        /// <summary>
        /// The viewer's <c>CompleteAgentMovement</c> reached a held avatar (ADR 0048 point 4, the takeover): the parked client is attached in place of the stand-in (its events registered, the stand-in's let go, <see cref="IsHeld"/>
        /// cleared), and the viewer-facing half of an arrival runs: <c>AgentMovementComplete</c> once, the region's initial data, its own avatar's full update (seated: the seat is its parent), the other avatars, the vehicle
        /// controls a script asked to resend, the kept instant messages, and the child agents of the root's neighbours (<c>OnMakeRootAgent</c>). The local id, the seat, the attachments, the scripts' controls and what the
        /// other viewers see do not change. Returns false when the presence is not held (the ordinary arrival goes on); true when the call was the held avatar's, taken over or not.
        /// </summary>
        private bool TakeOverHeld()
        {
            WaitForFootPassOn();   // an avatar on foot that is being passed on to the next region (ADR 0048 point 12): the viewer's arrival is decided on its outcome
            HeldRide begun = m_held;
            if (begun == null)
            {
                // Only the viewer of the session whose avatar went on is sent after it: a new login of the same account is an arrival of its own, even where the old session's pointer is still kept.
                IClientAPI arriving = m_controllingClient;
                UUID session = arriving != null ? arriving.SessionId : UUID.Zero;
                if (m_passedOn || (session != UUID.Zero && m_scene.ForwardPointers.Find(UUID, session) != null))
                {
                    // The held avatar went on with its vehicle: the viewer's arrival here makes no root and is not answered with AgentMovementComplete. Its forward pointer sends the viewer to the region that holds the avatar now.
                    RedirectViewer();
                    return true;
                }
                return false;
            }

            IClientAPI viewer;
            HeldClient standIn;
            bool resend;
            bool teleportHome;
            List<GridInstantMessage> kept;
            for (;;)
            {
                WaitUntilHoldIsMade(begun, "takeover");
                if (!WaitForPassOn(begun, "takeover"))
                {
                    RedirectViewer();   // the avatar went on with its vehicle meanwhile: the viewer is sent after it
                    return true;
                }

                // A resident banned from the estate (or blacklisted) while it was held does not arrive inside it: the session ends, and the parked circuit is told why.
                if (!m_scene.HeldMayArrive(UUID, out string refusal))
                {
                    if (TryBeginEndingHeld(out IClientAPI refused))
                    {
                        m_log.InfoFormat("[CROSSING]: {0} not taken over: {1}", UUID, refusal);
                        Util.FireAndForget(o => FinishEndingHeld(refused, refusal, reportEnd: true));
                        return true;
                    }
                    return m_held != null;
                }

                viewer = null;
                standIn = null;
                resend = false;
                teleportHome = false;
                kept = null;
                bool passing = false;
                bool wentOn = false;
                lock (m_heldTransition)
                {
                    lock (m_posInfo)
                    {
                        HeldRide held = m_held;
                        if (held == null)
                        {
                            // What was decided before the lock is not what holds in it: a pass-on may have begun and ended between the wait and here, and the avatar is another region's.
                            if (!m_passedOn)
                                return false;
                            wentOn = true;
                        }
                        else if (held.PassingOn)
                        {
                            passing = true;   // a pass-on began after the wait: it is waited for outside the locks, and the whole is decided again
                            begun = held;
                        }
                        else
                        {
                            if (m_heldSessionEnding)
                                return true;   // the session is ending: the viewer is told so on its circuit
                            viewer = m_parkedClient;
                            if (viewer == null)
                            {
                                // No viewer's circuit here (it closed): nothing can take the avatar over in this stage; a client a redirect makes comes with the crossing of a held avatar onward (ADR 0048 point 4).
                                m_log.WarnFormat("[CROSSING]: {0} CompleteAgentMovement for a held avatar with no parked circuit: ignored", UUID);
                                return true;
                            }

                            viewer.OnCompleteMovementToRegion -= CompleteMovement;
                            viewer.OnLogout -= ParkedViewerLoggedOut;
                            standIn = m_controllingClient as HeldClient;
                            UnregisterFromEvents();
                            m_controllingClient = viewer;
                            m_parkedClient = null;
                            RegisterToEvents();
                            m_held = null;
                            m_incomingControls?.CloseForDirectUpdate();   // from here the viewer's own updates come: whatever is forwarded after is older
                            held.AlternateWindow?.CloseForDirectUpdate();
                            resend = held.ResendVehicleControlsAtTakeover;
                            teleportHome = held.TeleportHomeAtTakeover;
                            RecordCrossingTaken(held);   // a region left that asks later is told superseded, never unknown
                            // In the same step as the swap: a message, a kick or a freeze sent to the stand-in from now on reaches the viewer.
                            kept = standIn != null ? standIn.Retire(viewer) : new List<GridInstantMessage>();
                        }
                    }
                }
                if (wentOn)
                {
                    RedirectViewer();
                    return true;
                }
                if (!passing)
                    break;
            }
            ReleaseHeldSlotOnce();

            long takeoverTimestamp = Stopwatch.GetTimestamp();
            long acceptedAt = Interlocked.Exchange(ref CrossingAcceptedAt, 0);
            if (acceptedAt != 0)
                CrossingTimer.RecordPhase(Scene.StatsReporter?.Measurements, CrossingKind.AvatarSeated, UUID, CrossingPhase.ViewerArrival, Stopwatch.GetElapsedTime(acceptedAt));
            m_log.InfoFormat("[CROSSING]: {0} taken over by its viewer in {1}", UUID, Scene.RegionInfo.RegionName);

            // What the scene view sent to the stand-in was sent to nobody: the viewer is sent the scene from the start.
            ClearSceneView();
            SettlePrivacy(arriving: true);   // the viewer still has what it saw from next door before the hold: what the avatar's zone hides is killed
            m_scene.EventManager.TriggerOnMakeRootAgent(this);   // the modules that keep a root's viewer (neighbours' child agents, wind, the map, offline messages) learn of it now, with its viewer

            viewer.MoveAgentIntoRegion(m_regionInfo, AbsolutePosition, Velocity);
            if (resend)
                ResendVehicleControls();
            foreach (GridInstantMessage im in kept)
                viewer.SendInstantMessage(im);
            // A freeze of the parcel tools holds for the avatar across the takeover: the viewer is frozen as it arrives.
            if (standIn != null && standIn.TakeFreeze(out UUID frozenBy, out string frozenByName))
                viewer.FreezeMe(0, frozenBy, frozenByName);
            ConfirmHandoff(true);

            Util.FireAndForget(delegate (object o)
            {
                try
                {
                    Scene.CommsManager.UserService.GetUserProfile(UUID, true);   // force a cache refresh, as an arrival does
                    IClientAPI client = m_controllingClient;
                    if (client == null)
                        return;
                    SendAvatarData(client, true);   // its own avatar, seated: the seat is its parent
                    foreach (ScenePresence other in Scene.GetScenePresences())
                    {
                        if (other != this)
                            SceneView?.SendPresenceToUs(other);
                    }
                    SendAnimPackToClient(client);
                    Scene.EventManager.TriggerOnCompletedMovementToNewRegion(this);

                    Thread.Sleep(250);
                    if (m_controllingClient != null)
                        m_scene.LandChannel?.RefreshParcelInfo(m_controllingClient, true);
                    AgentInRegion |= AgentInRegionFlags.ParcelInfoSent;

                    // The estate tools sent the avatar home while it was held: now that its viewer is here, it goes.
                    if (teleportHome && m_controllingClient != null)
                    {
                        m_controllingClient.SendTeleportLocationStart();
                        m_scene.TeleportClientHome(UUID, m_controllingClient);
                    }
                }
                catch (Exception e)
                {
                    m_log.WarnFormat("[CROSSING]: the takeover of {0} could not send everything to its viewer: {1}", UUID, e.Message);
                }
            });

            CrossingTimer.RecordPhase(Scene.StatsReporter?.Measurements, CrossingKind.AvatarSeated, UUID, CrossingPhase.CompleteMovement, Stopwatch.GetElapsedTime(takeoverTimestamp));
            return true;
        }

        /// <summary>
        /// A cancel from the region left of the held ride (ADR 0048 point 3: a failure before the commit): the held avatar is removed (the viewers here are sent its kill) and the presence is a child again, with the
        /// crossing remembered as cancelled (its late arrival is refused). The scripts let go of its controls as the crossing left them (<see cref="OnMustWithdrawControls"/>), the seat is left without a
        /// <c>changed</c> event, the attachments rezzed at the hold go unsaved (the region left still has the avatar's), and what recorded the location the hold reported forgets it, without announcing anything.
        /// <para>
        /// The stand-in stays the presence's client until the presence is a child: the parked client is given back in the same step that makes it one, so nothing of its own avatar (the unseat, the kill, the
        /// attachments) reaches the viewer, and the kept instant messages go to it after. With no parked client (its circuit closed) there is no viewer to give the child back to, and the presence is removed.
        /// A cancel that comes while the hold is still being made waits for it. Returns whether there was a hold of that crossing to undo.
        /// </para>
        /// </summary>
        internal bool UndoHeld(ulong chain, uint epoch, ulong sender)
        {
            for (;;)
            {
                HeldRide begun = m_held;
                if (begun == null)
                    return false;
                WaitUntilHoldIsMade(begun, "cancel");
                if (!WaitForPassOn(begun, "cancel"))
                    return false;   // the avatar went on with its vehicle: an acknowledged ride is never rolled back after the commit
                HeldChangeHook?.Invoke("cancel");

                bool passing;
                bool undone = TryUndoHeld(chain, epoch, sender, out passing);
                if (!passing)
                    return undone;
                // a pass-on began after the wait and before the lock: the wait is made again, outside every lock, and the whole is decided again
            }
        }

        private bool TryUndoHeld(ulong chain, uint epoch, ulong sender, out bool passing)
        {
            passing = false;
            HeldRide held;
            IClientAPI viewer;
            HeldClient standIn;
            Vector3 where;
            List<GridInstantMessage> kept;
            lock (m_heldTransition)
            {
                lock (m_posInfo)
                {
                    held = m_held;
                    if (held == null || m_heldSessionEnding || held.Chain != chain || held.Epoch != epoch || held.Sender != sender)
                        return false;
                    if (held.PassingOn)
                    {
                        passing = true;
                        return false;
                    }
                    m_heldSessionEnding = true;   // nothing else ends, renews or takes over the hold while it is undone
                    RecordCancelled(chain, epoch, sender);

                    viewer = m_parkedClient;
                    m_parkedClient = null;
                    if (viewer != null)
                    {
                        viewer.OnCompleteMovementToRegion -= CompleteMovement;
                        viewer.OnLogout -= ParkedViewerLoggedOut;
                    }
                    standIn = m_controllingClient as HeldClient;
                    where = AbsolutePosition;   // the world position, with the seat still its parent
                }

                uint rootId = m_localId;
                WithdrawFromSeat(held.PartId);
                RemoveFromPhysicalScene();   // a held avatar unseated meanwhile stood with a character of its own

                // Gone from the other viewers, as the kill of a removed avatar; its attachments with it.
                m_scene.Broadcast(delegate (IClientAPI client)
                {
                    if (client.AgentId != UUID)
                        client.SendKillObject(m_scene.RegionInfo.RegionHandle, rootId);
                });
                List<SceneObjectGroup> attachments = GetAttachments();
                foreach (SceneObjectGroup attachment in attachments)
                    m_scene.DeleteAttachment(attachment);
                lock (m_attachments)
                    m_attachments.Clear();
                m_animations.Clear(false);

                lock (m_posInfo)
                {
                    m_posInfo.Position = where;
                    m_posInfo.Parent = null;
                    m_posInfo.m_parentPos = Vector3.Zero;
                    AgentInRegion = AgentInRegionFlags.None;
                    m_isChildAgent = true;
                    m_scene.SwapRootAgentCount(true);
                    currentParcelUUID = UUID.Zero;

                    // A child now: the viewer's client is the presence's again, in the same step.
                    if (viewer != null)
                    {
                        UnregisterFromEvents();
                        m_controllingClient = viewer;
                        RegisterToEvents();
                    }
                    // A child is seated by nothing. The mark of the ride stays as the arrival's own, for the vehicle's later arrival by the old path (the sit request stays), and a later update replaces it.
                    m_arrivingSeatedByScript = m_seatedByScript;
                    ClearSeatMark();
                    m_held = null;
                    m_heldSessionEnding = false;
                    // The ride this hold replaced the pointer of is cancelled: the avatar is held in the region it went to, and this region still points there.
                    m_passedOn = held.ReplacedPassedOn;
                    if (held.ReplacedPointer != null)
                        m_scene.ForwardPointers.Restore(held.ReplacedPointer);
                    kept = standIn != null ? standIn.Retire(viewer) : new List<GridInstantMessage>();
                }
                ReleaseHeldSlotOnce();

                // The object counts the rider as on its way again: a later arrival of the ride by the old path counts it down (the sit request stays, ADR 0047 point 7).
                SceneObjectPart part = m_scene.GetSceneObjectPart(held.PartId);
                if (part != null && part.ParentGroup != null && !part.ParentGroup.IsDeleted)
                    part.ParentGroup.RidingAvatarExpectedAgain();

                // No module was told of a root at the hold (OnMakeRootAgent waits for the takeover), so none is told of a child, and nothing announces a leave. Only what recorded the location the hold reported
                // forgets it, so that a later arrival here is reported again; the region left states its own (it keeps the avatar).
                m_scene.ForgetRootAgentScene(UUID);
                ClearSceneView(m_localId);

                if (viewer == null)
                {
                    foreach (GridInstantMessage im in kept)
                        standIn?.HandOverNotKept(im);
                    m_log.InfoFormat("[CROSSING]: {0} hold undone by a cancel (epoch {1}) with no parked circuit: the presence is removed", UUID, epoch);
                    m_scene.RemoveClient(UUID);
                    return true;
                }
            }

            SettlePrivacy();
            foreach (GridInstantMessage im in kept)
                viewer.SendInstantMessage(im);

            m_log.InfoFormat("[CROSSING]: {0} hold undone by a cancel (epoch {1}): a child again, its seat and its scripts' controls let go", UUID, epoch);
            return true;
        }

        /// <summary>
        /// Waits, a bounded time, for the outcome of a pass-on under way for <paramref name="held"/>. Returns false when the held avatar has gone on with its vehicle (there is no hold here to change any more), true when
        /// it is still held here (no pass-on, or one that was abandoned).
        /// </summary>
        private bool WaitForPassOn(HeldRide held, string what)
        {
            if (held.PassingOn && !held.PassOnSettled.Wait(PassOnWait))
                m_log.WarnFormat("[CROSSING]: {0} the {1} waited {2} s for the vehicle's crossing to end: it goes on", UUID, what, PassOnWait.TotalSeconds);
            return !m_passedOn;
        }

        /// <summary>
        /// The vehicle this held avatar sits on is crossing on (ADR 0048 point 3): prepares the avatar to go inside the vehicle's own message. Returns false, and changes nothing, for an avatar that does not go: one that is
        /// not on this vehicle (a held avatar that was unseated stands and waits where it is), whose time has run out, whose session is ending, or that is already being passed on. Otherwise the avatar is marked
        /// <b>being passed on</b> (a takeover, an end or an undo that comes now waits for the outcome), and the entry is built: its state as a crossing's update with the next epoch of its chain (recorded here, as for any
        /// crossing), its attachments serialized with their scripts stopped, the circuit data with a new capability path for the region entered, the time left of the 30 s as a duration, and a copy of the queued instant
        /// messages. The caller then sends the entry with the vehicle and says the outcome with <see cref="CompletePassOn"/> or <see cref="AbandonPassOn"/>.
        /// </summary>
        internal bool TryBeginPassOn(SceneObjectGroup group, out HeldRiderEntry entry)
        {
            entry = null;
            HeldRide begun = m_held;
            if (begun == null)
                return false;
            WaitUntilHoldIsMade(begun, "pass-on");

            HeldRide held;
            SceneObjectPart seat;
            TimeSpan left;
            long measuredAt = Stopwatch.GetTimestamp();
            lock (m_heldTransition)
            {
                lock (m_posInfo)
                {
                    held = m_held;
                    if (held == null || m_heldSessionEnding || held.PassingOn || m_isChildAgent)
                        return false;
                    seat = m_posInfo.Parent;
                    if (seat == null || seat.ParentGroup != group)
                        return false;   // standing: a held avatar that is not on this vehicle does not cross with it
                    long leftMilliseconds = held.DeadlineMilliseconds - ProvisionalClock();
                    if (leftMilliseconds <= 0)
                        return false;   // its time is out: the heartbeat ends the session
                    if (!m_scene.ForwardPointers.HasRoom)
                        return false;   // nothing could say where it went: it is not carried, and stands where the seat was (ADR 0048 point 4)
                    left = TimeSpan.FromMilliseconds(leftMilliseconds);
                    held.PassingOn = true;
                    held.PassOnSettled.Reset();
                    held.PassOnSeat = seat;
                }
            }

            try
            {
                PassOnHook?.Invoke();
                entry = BuildHeldRiderEntry(held, seat, left, measuredAt);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[CROSSING]: {0} could not be prepared to go on with its vehicle: {1}", UUID, e.Message);
                entry = null;
            }

            if (entry == null)
            {
                AbandonPassOn();
                return false;
            }
            return true;
        }

        private HeldRiderEntry BuildHeldRiderEntry(HeldRide held, SceneObjectPart seat, TimeSpan left, long measuredAt, Vector3? enteringAt = null)
        {
            IClientAPI client = m_controllingClient;
            AgentData state = new AgentData();
            CopyToForRootAgent(state);
            state.SessionID = client.SessionId;
            ulong chain;
            if (enteringAt.HasValue)
            {
                // An avatar on foot that crosses alone (ADR 0048 point 12): one more than the epoch held, not recorded here, so that the region left, which asks about the crossing it sent, finds the epoch it sent while the
                // neighbour has not taken the avatar; once it has, the crossing is a taken one (TakenCrossings) and is answered superseded. It stands where it enters, and nothing it was pressing goes with it.
                state.AuthorityEpoch = Authority.PeekNextForSending(out chain);
                if (state.AuthorityEpoch == 0)
                    return null;
                state.Position = enteringAt.Value;
                state.ControlFlags &= (uint)AgentManager.ControlFlags.AGENT_CONTROL_FLY;
                held.PassOnOnFoot = true;
            }
            else
            {
                // One more than the epoch this region holds for the avatar, recorded at once (a retry, or a crossing back, is higher again). The region entered says in its answer whether it took the entry.
                state.AuthorityEpoch = Authority.NextForSending(m_scene.RegionInfo.RegionHandle, out chain);
            }
            state.AuthorityChain = chain;
            held.PassOnSentEpoch = state.AuthorityEpoch;
            held.PassOnSession = client.SessionId;
            held.PassOnLeft = left;
            state.LocomotionState = 1;
            state.LocomotionFlags = AgentLocomotionFlags.Crossing;
            state.CallbackURI = null;   // no region waits for a release: the region left committed when it told the viewer to cross (ADR 0048 point 7)
            state.AgentDataCreatedOn = Util.GetLongTickCount();

            List<SceneObjectGroup> attachments = CollectAttachmentsForCrossing();
            List<byte[]> serialized = new List<byte[]>();
            List<long> started = new List<long>();
            if (attachments.Count > 0)
            {
                ISerializationEngine engine = ProviderRegistry.Instance.Get<ISerializationEngine>();
                if (engine == null)
                {
                    m_log.ErrorFormat("[CROSSING]: {0} cannot go on with its vehicle: the serialization engine is missing", UUID);
                    return null;
                }
                List<SceneObjectGroup> stopped = new List<SceneObjectGroup>();
                held.PassOnAttachments = stopped;
                foreach (SceneObjectGroup attachment in attachments)
                {
                    // Marked in transit, with the scripts stopped to be written; a failure of the crossing starts them again (AbandonPassOn).
                    attachment.StartTransit();
                    stopped.Add(attachment);
                    started.Add(attachment.TransitStartedTimestamp);
                    serialized.Add(engine.SceneObjectSerializer.SerializeGroupToBytes(attachment, SerializationFlags.FromCrossing | SerializationFlags.StopScripts));
                }
            }
            else if (enteringAt.HasValue && m_serializedAttachmentData != null)
            {
                // A provisional avatar's attachments are not rezzed yet: what the update carried goes on as it is, its scripts still stopped, and the time they have been stopped goes on counting.
                double sinceReceipt = m_attachmentsReceivedTimestamp != 0 ? Stopwatch.GetElapsedTime(m_attachmentsReceivedTimestamp).TotalMilliseconds : 0;
                long nowTimestamp = Stopwatch.GetTimestamp();
                for (int i = 0; i < m_serializedAttachmentData.Count; i++)
                {
                    serialized.Add(m_serializedAttachmentData[i]);
                    double stopped = (m_attachmentsStoppedBySender != null && i < m_attachmentsStoppedBySender.Count ? m_attachmentsStoppedBySender[i] : 0) + sinceReceipt;
                    started.Add(nowTimestamp - (long)(stopped * Stopwatch.Frequency / 1000.0));
                }
            }
            state.SerializedAttachments = serialized;
            state.AttachmentTransitStartedTimestamps = started;

            AgentCircuitData own = m_connection?.CircuitData;
            AgentCircuitData circuit = new AgentCircuitData
            {
                AgentID = UUID,
                SessionID = client.SessionId,
                SecureSessionID = own != null && own.SecureSessionID != UUID.Zero ? own.SecureSessionID : client.SecureSessionId,
                CircuitCode = own != null && own.CircuitCode != 0 ? own.CircuitCode : client.CircuitCode,
                FirstName = Firstname,
                LastName = Lastname,
                ClientVersion = own != null && !String.IsNullOrEmpty(own.ClientVersion) ? own.ClientVersion : "Unknown",
                CapsPath = CapsUtil.GetRandomCapsObjectPath(),   // the capability path the region entered registers: chosen here, as a root chooses one for a new neighbour
                child = false,
            };

            held.PassOnCapsPath = circuit.CapsPath;

            List<GridInstantMessage> messages = (client as HeldClient)?.PeekQueuedMessages() ?? new List<GridInstantMessage>();
            held.PassOnMessages = messages;

            return new HeldRiderEntry
            {
                AgentId = UUID, SessionId = client.SessionId, SeatPart = seat != null ? seat.UUID : UUID.Zero, State = state, Circuit = circuit, TimeLeft = left, MeasuredAt = measuredAt,
                Messages = new List<GridInstantMessage>(messages),
                FirstRegion = held.FirstRegion,   // carried unchanged at every hop (ADR 0048 point 6)
            };
        }

        /// <summary>
        /// The held avatar on foot reached a border with a region beyond it (ADR 0048 point 12): <see cref="TryBeginPassOn"/> for an avatar that is not on a seat. The avatar is marked <b>being passed on</b>, and the
        /// entry is built to enter the neighbour at <paramref name="enteringAt"/>. The caller sends it as its own call and says the outcome with <see cref="CompletePassOn"/> or <see cref="AbandonPassOn"/>.
        /// </summary>
        internal bool TryBeginPassOnStanding(Vector3 enteringAt, out HeldRiderEntry entry)
        {
            entry = null;
            if (!TryReservePassOnStanding(out HeldRide held, out TimeSpan left, out long measuredAt))
                return false;
            entry = BuildPassOnStanding(held, left, measuredAt, enteringAt);
            return entry != null;
        }

        /// <summary>
        /// The first half of <see cref="TryBeginPassOnStanding"/>, cheap enough for the heartbeat: the hold is checked and marked <b>being passed on</b>. The caller builds the entry (<see cref="BuildPassOnStanding"/>) off the
        /// heartbeat, since that serialises the attachments, and says the outcome with <see cref="CompletePassOn"/> or <see cref="AbandonPassOn"/>.
        /// </summary>
        private bool TryReservePassOnStanding(out HeldRide held, out TimeSpan left, out long measuredAt)
        {
            held = null;
            left = TimeSpan.Zero;
            measuredAt = Stopwatch.GetTimestamp();
            HeldRide begun = m_held;
            if (begun == null)
                return false;
            WaitUntilHoldIsMade(begun, "pass-on");

            lock (m_heldTransition)
            {
                lock (m_posInfo)
                {
                    held = m_held;
                    if (held == null || m_heldSessionEnding || held.PassingOn || m_isChildAgent || m_posInfo.Parent != null || IsBot)
                        return false;
                    long leftMilliseconds = held.DeadlineMilliseconds - ProvisionalClock();
                    if (leftMilliseconds < (long)FootMinimumLeft.TotalMilliseconds)
                        return false;   // its time is nearly out: the heartbeat ends the session
                    if (!m_scene.ForwardPointers.HasRoom)
                        return false;   // nothing could say where it went: it stays inside
                    left = TimeSpan.FromMilliseconds(leftMilliseconds);
                    held.PassingOn = true;
                    held.PassOnSettled.Reset();
                    held.PassOnSeat = null;
                }
            }
            return true;
        }

        /// <summary>The second half of <see cref="TryBeginPassOnStanding"/>: the entry of a hold that <see cref="TryReservePassOnStanding"/> marked. A failure abandons the pass-on and returns null.</summary>
        private HeldRiderEntry BuildPassOnStanding(HeldRide held, TimeSpan left, long measuredAt, Vector3 enteringAt)
        {
            HeldRiderEntry entry = null;
            try
            {
                PassOnHook?.Invoke();
                CopyPositionFromPhysics();
                entry = BuildHeldRiderEntry(held, null, left, measuredAt, enteringAt);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[CROSSING]: {0} could not be prepared to go on alone: {1}", UUID, e.Message);
                entry = null;
            }

            if (entry == null)
                AbandonPassOn();
            return entry;
        }

        /// <summary>
        /// The region entered took the held avatar's entry and the vehicle is on its way out: the avatar leaves this region with it (ADR 0048 point 3). The attachments that went are removed, the seat is left without a
        /// <c>changed</c> event (a crossing fires none for a rider), the scripts' controls are let go, the viewers here are sent the avatar's kill, and the crossing is recorded as taken (a query from the region left
        /// is answered <c>superseded</c>). The stand-in is retired and the viewer's parked circuit is the presence's client again: the presence is a <b>child</b> of this region, which holds the viewer's circuit and answers
        /// its arrival with a redirect along the avatar's forward pointer (<see cref="PassedOn"/>, <see cref="RedirectViewer"/>). With no parked circuit there is nothing to keep and the presence is removed. The forward pointer
        /// (ADR 0048 point 4) is kept for as long as the hold can last, with the window this region took forwarded controls in, which it now relays to <paramref name="nextHandle"/>.
        /// </summary>
        /// <param name="capsPathAtNext">The capability path the region entered says it registered for the viewer (it may have kept a child of the viewer's with a path of its own, and then the path of the entry is not the one): the pointer carries it. Null: the path of the entry.</param>
        internal void CompletePassOn(ulong nextHandle, string capsPathAtNext = null)
        {
            HeldRide held;
            IClientAPI viewer;
            HeldClient standIn;
            Vector3 where;
            List<GridInstantMessage> kept;
            lock (m_heldTransition)
            {
                lock (m_posInfo)
                {
                    held = m_held;
                    if (held == null || !held.PassingOn)
                        return;
                    m_heldSessionEnding = true;   // nothing else ends or takes over the hold while it is given up
                    viewer = m_parkedClient;
                    m_parkedClient = null;
                    if (viewer != null)
                    {
                        viewer.OnCompleteMovementToRegion -= CompleteMovement;
                        viewer.OnLogout -= ParkedViewerLoggedOut;
                    }
                    standIn = m_controllingClient as HeldClient;
                    where = AbsolutePosition;   // the world position, with the seat still its parent
                    // The crossing this region took, as it took it: the epoch it holds now is the one it sent with the avatar, which is the next region's to tell of.
                    m_scene.TakenCrossings.Record(UUID, held.Sender, held.Chain, held.Epoch);
                    m_scene.ForwardPointers.Set(new ForwardPointer
                    {
                        AgentId = UUID, SessionId = held.PassOnSession, SecureSessionId = m_controllingClient != null ? m_controllingClient.SecureSessionId : UUID.Zero, NextHandle = nextHandle, NextPath = String.IsNullOrEmpty(capsPathAtNext) ? held.PassOnCapsPath : capsPathAtNext,
                        ReceivedFrom = held.Sender, Chain = held.Chain, ReceivedEpoch = held.Epoch, SentEpoch = held.PassOnSentEpoch,
                        ExpiresAt = m_scene.ForwardPointers.Clock() + (long)(held.PassOnLeft + HeldRules.PointerMargin).TotalMilliseconds,
                        Incoming = held.PassOnOnFoot ? DiscardIncomingControlsWindow() : TakeIncomingControlsWindow(),   // nothing reaches an avatar on foot that is held: no controls are relayed to the region entered
                    });
                }

                uint rootId = m_localId;
                if (held.PassOnAttachments != null)
                {
                    foreach (SceneObjectGroup attachment in held.PassOnAttachments)
                        attachment.EndTransit(true);
                }
                AttachmentsCrossedToNewRegion();
                held.PassOnSeat?.RemoveSeatedAvatar(this, false);
                lock (m_scriptedcontrols)
                {
                    m_scriptedcontrols.Clear();
                    IgnoredControls = ScriptControlled.CONTROL_ZERO;
                }
                RemoveFromPhysicalScene();

                m_scene.Broadcast(delegate (IClientAPI client)
                {
                    if (client.AgentId != UUID)
                        client.SendKillObject(m_scene.RegionInfo.RegionHandle, rootId);
                });
                m_animations.Clear(false);

                lock (m_posInfo)
                {
                    m_posInfo.Position = where;
                    m_posInfo.Parent = null;
                    m_posInfo.m_parentPos = Vector3.Zero;
                    AgentInRegion = AgentInRegionFlags.None;
                    m_isChildAgent = true;
                    m_scene.SwapRootAgentCount(true);
                    currentParcelUUID = UUID.Zero;
                    m_requestedSitTargetID = 0;
                    m_requestedSitTargetUUID = UUID.Zero;
                    ClearSeatMark();   // the ride went on with the vehicle: nothing of it stays on the child

                    if (viewer != null)
                    {
                        UnregisterFromEvents();
                        m_controllingClient = viewer;
                        RegisterToEvents();
                    }
                    m_held = null;
                    m_heldSessionEnding = false;
                    m_passedOn = true;
                    GameControlModule?.DropState(UUID);   // the avatar went on with its vehicle: what this region held of its controller is stale if it comes back (ADR scripting/0009 point 7.8)
                    kept = standIn != null ? standIn.Retire(viewer) : new List<GridInstantMessage>();
                }
                ReleaseHeldSlotOnce();
                held.PassingOn = false;
                held.PassOnSettled.Set();

                if (!IsBot)
                    m_scene.CommsManager.UserService.UnmakeLocalUser(m_uuid);
                m_scene.ForgetRootAgentScene(UUID);
                ClearSceneView(m_localId);

                // What went with the entry is the region entered's now; a message that reached the stand-in after it was copied is not lost with it.
                foreach (GridInstantMessage im in kept)
                {
                    if (held.PassOnMessages == null || !held.PassOnMessages.Contains(im))
                        standIn?.HandOverNotKept(im);
                }
            }

            m_log.InfoFormat("[CROSSING]: {0} went on with its vehicle: {1}", UUID, viewer != null ? "a child here again, holding the viewer's circuit" : "no circuit of the viewer here: the presence is removed");
            if (viewer == null)
                m_scene.RemoveClient(UUID);
            else
                SettlePrivacy();
        }

        /// <summary>
        /// The viewer of an avatar this region passed on arrived (ADR 0048 point 4): no <c>AgentMovementComplete</c> is sent. The forward pointer sends the viewer on, with <c>TeleportFinish</c>, to the region that holds the
        /// avatar now (<see cref="Scene.RedirectViewerAlongPointer"/>); the viewer's client here stays as it was. A viewer that arrives twice in a second is sent once; one with no pointer (it lapsed) is dropped.
        /// </summary>
        private void RedirectViewer()
        {
            IClientAPI client = m_controllingClient;
            ForwardPointer pointer = m_scene.ForwardPointers.Find(UUID, client != null ? client.SessionId : UUID.Zero);
            if (pointer == null)
            {
                m_log.InfoFormat("[CROSSING]: {0} CompleteAgentMovement for an avatar that went on with its vehicle, and no pointer is left for it: dropped", UUID);
                return;
            }
            long now = m_scene.ForwardPointers.Clock();
            lock (pointer)
            {
                if (pointer.LastRedirectAt != long.MinValue && now - pointer.LastRedirectAt < 1000)
                    return;
                pointer.LastRedirectAt = now;
            }
            Util.FireAndForget(o => m_scene.RedirectViewerAlongPointer(pointer).FireAndForget());
        }

        /// <summary>
        /// The vehicle's crossing did not take the avatar with it (the region entered took no entry, or the crossing failed): the avatar is held here as it was. The attachments whose scripts were stopped to be carried are
        /// started again, and what waited for the outcome goes on.
        /// </summary>
        internal void AbandonPassOn()
        {
            HeldRide held;
            List<SceneObjectGroup> stopped;
            lock (m_posInfo)
            {
                held = m_held;
                if (held == null || !held.PassingOn)
                    return;
                stopped = held.PassOnAttachments;
                held.PassOnAttachments = null;
                held.PassOnMessages = null;
                held.PassOnSeat = null;
            }

            if (stopped != null)
            {
                foreach (SceneObjectGroup attachment in stopped)
                    attachment.EndTransit(false);
            }

            lock (m_posInfo)
                held.PassingOn = false;
            held.PassOnSettled.Set();
        }

        /// <summary>
        /// The vehicle this held avatar sits on has gone on without it (the region entered took no entry for it, or it had no time left): it stands where the seat was, held here as a standing held avatar is (ADR 0048
        /// point 3, "When its seat goes"; point 8). A held avatar that is not on <paramref name="vehicle"/> is left as it is.
        /// </summary>
        internal void StandAfterTheVehicleLeft(SceneObjectGroup vehicle)
        {
            SceneObjectPart seat = GetPosInfo()?.Parent;
            if (!IsHeld || seat == null || seat.ParentGroup != vehicle)
                return;
            StandUp(false, false, seat);
        }

        /// <summary>
        /// The region left cancelled the vehicle's crossing (its answer was lost, so it deletes the copy here: ADR 0045 point 6): the held avatar this region took with the object is undone as a cancel of its own ride
        /// does (<see cref="UndoHeld"/>). Returns false when the avatar is not held.
        /// </summary>
        internal bool UndoHeldOfCancelledObject()
        {
            HeldRide held = m_held;
            if (held == null)
                return false;
            return UndoHeld(held.Chain, held.Epoch, held.Sender);
        }

        /// <summary>
        /// Ends the held avatar's session (ADR 0048 point 6, the region's part): at the 30 s, at a log-off from the grid with its session, at a kick or a local close (each reaches <see cref="HeldClient.Close"/>). The avatar
        /// is removed as a logout looks to everyone else (it stands up: <c>changed(CHANGED_LINK)</c>; its attachments are saved and taken off; the viewers here are sent its kill), without
        /// <c>logout_of_simulator</c>; the crossing is recorded as taken (a query is answered <c>superseded</c>, point 7); and the viewer's parked circuit, if any, is told <paramref name="message"/> and closed (<see cref="TellTheParkedViewerTheSessionEnded"/>).
        /// </summary>
        private void EndHeldSession(string message)
        {
            if (TryBeginEndingHeld(out IClientAPI viewer))
                FinishEndingHeld(viewer, message, reportEnd: message != null);   // a kick has a reason; a close with none (this region shutting down) says nothing the grid should act on
        }

        /// <summary>
        /// Begins the end of the held session, once: from here nothing undoes, renews or takes over the hold, and the parked client, if any, is taken for <see cref="FinishEndingHeld"/>. An end that comes while the
        /// hold is still being made waits for it. Returns false when there is no hold, or its end or undo has begun.
        /// </summary>
        private bool TryBeginEndingHeld(out IClientAPI viewer)
        {
            viewer = null;
            for (;;)
            {
                HeldRide begun = m_held;
                if (begun == null)
                    return false;
                WaitUntilHoldIsMade(begun, "end of the session");
                if (!WaitForPassOn(begun, "end of the session"))
                    return false;   // the avatar went on with its vehicle: its session is the holder's now
                HeldChangeHook?.Invoke("end");

                bool passing = false;
                lock (m_heldTransition)
                {
                    lock (m_posInfo)
                    {
                        if (m_held == null || m_heldSessionEnding)
                            return false;
                        if (m_held.PassingOn)
                            passing = true;   // a pass-on began after the wait and before the lock: it is waited for outside the locks, and the whole is decided again
                        else
                        {
                            m_heldSessionEnding = true;
                            viewer = m_parkedClient;
                            m_parkedClient = null;
                            if (viewer != null)
                            {
                                viewer.OnCompleteMovementToRegion -= CompleteMovement;
                                viewer.OnLogout -= ParkedViewerLoggedOut;
                            }
                            RecordCrossingTaken();
                            return true;
                        }
                    }
                }
                if (!passing)
                    return false;
            }
        }

        private void FinishEndingHeld(IClientAPI viewer, string message, bool timedOut = false, ulong regionLeft = 0, bool reportEnd = false)
        {
            HeldClient standIn = m_controllingClient as HeldClient;
            UUID session = standIn != null ? standIn.SessionId : viewer != null ? viewer.SessionId : UUID.Zero;

            // At the 30 s the viewer is told why only where it is certain that the rider is not in the region it left (ADR 0048's amendment of 2026-12-07): the region left is asked, along its pointers, while this avatar
            // is still here to be found by a query that comes back to this region. The same certainty decides whether the user server is told the session ended: ending it logs out the circuits of the region left too.
            RiderAnswer left = RiderAnswer.NoAnswer;
            if (timedOut && regionLeft != 0 && session != UUID.Zero)
                left = AskTheRegionLeft(regionLeft, session);
            bool certain = !timedOut || HeldRules.ParkedViewerAtTheTimeOut(left, m_scene.RegionInfo.RegionHandle) == ParkedViewerAtTheEnd.Kick;

            // the kept instant messages go to the offline store, as for any avatar who is not online (without telling the senders: they were told the message was delivered)
            if (standIn != null)
            {
                foreach (GridInstantMessage im in standIn.TakeQueuedMessages())
                    standIn.HandOverNotKept(im);
            }

            m_log.InfoFormat("[CROSSING]: {0} held session ended{1}", UUID, message == null ? String.Empty : ": " + message);
            m_scene.RemoveClient(UUID);

            // The user server drops the session everywhere else (ADR 0048 point 6): when this end is certain and did not come from the user server itself. At the 30 s a rider who may be live in the region left is not ended:
            // the entries lapse instead.
            if ((reportEnd || timedOut) && certain && !m_endedByTheGrid && session != UUID.Zero)
            {
                Scene scene = m_scene;
                UUID agent = UUID;
                string reason = message ?? String.Empty;
                Util.FireAndForget(o => scene.HeldReports.Ended(agent, session, scene.RegionInfo.RegionHandle, reason));
            }

            if (viewer != null)
                TellTheParkedViewerTheSessionEnded(viewer, message, timedOut, left);
        }

        private RiderAnswer AskTheRegionLeft(ulong regionLeft, UUID session)
        {
            try
            {
                return m_scene.AskWhereTheRiderIs(regionLeft, UUID, session, 1).GetAwaiter().GetResult();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                return RiderAnswer.NoAnswer;
            }
        }

        /// <summary>
        /// What the viewer's parked circuit is told when the held session ends. An end that is certain (a log-off from the grid with the session, an estate or god kick, a ban, an eject, a ban found at the takeover)
        /// kicks with its reason (<c>KickEvenIfChild</c>: the presence it was parked from is gone, and <c>Kick</c> would not send to a child's circuit), then closes. The end at the 30 s closes without a kick
        /// (<see cref="HeldRules.ParkedViewerAtTheTimeOut"/>): the region entered cannot tell whether the ride committed, and a viewer does not check which region a kick comes from (Firestorm's
        /// <c>process_kick_user</c>), so a kick then could log out a resident who is live in the region left (its cancel, or its answer and the cancel after it, lost). The reason comes back when the region entered
        /// can ask the region left that the rider is not there (ADR 0048's amendment of 2026-12-07).
        /// </summary>
        private void TellTheParkedViewerTheSessionEnded(IClientAPI viewer, string message, bool timedOut, RiderAnswer regionLeft = null)
        {
            bool tell = message != null && (!timedOut || HeldRules.ParkedViewerAtTheTimeOut(regionLeft ?? RiderAnswer.NoAnswer, m_scene.RegionInfo.RegionHandle) == ParkedViewerAtTheEnd.Kick);
            if (tell)
                viewer.KickEvenIfChild(message);
            viewer.Close();
        }

        /// <summary>
        /// The heartbeat of a held avatar: its time runs out at <see cref="HeldRules.Timeout"/> from the acceptance, and a held avatar standing (its seat gone, or unsat) is kept inside the region, standing still, as
        /// a provisional root is (ADR 0048 point 3). It does not cross and sends no parcel or module updates.
        /// </summary>
        private void UpdateHeld()
        {
            HeldRide held = m_held;
            if (held == null)
                return;
            if (held.PassingOn)
            {
                // An avatar being passed on is not ended or moved: the heartbeat after the outcome does it. A standing one is still kept inside the region while the neighbour answers (ADR 0048 point 12).
                JoltCharacter walking = PhysicsActor;
                if (walking != null && GetPosInfo()?.Parent == null)
                    KeepTheCharacterInside(walking);
                return;
            }

            if (ProvisionalClock() >= held.DeadlineMilliseconds)
            {
                if (!TryBeginEndingHeld(out IClientAPI viewer))
                    return;
                m_scene.StatsReporter?.Measurements.ProvisionalCounted(ProvisionalOutcome.TimedOut);
                m_log.InfoFormat("[CROSSING]: {0} held ride from region {1} (epoch {2}) timed out: its viewer did not take it over", UUID, held.Sender, held.Epoch);
                Util.FireAndForget(o => FinishEndingHeld(viewer, HeldRules.TimedOutMessage, timedOut: true, regionLeft: HeldRules.RegionToAskAtTheEnd(held.FirstRegion, held.Sender, m_scene.RegionInfo.RegionHandle)));   // off the heartbeat: the removal saves the attachments
                return;
            }

            JoltCharacter pa = PhysicsActor;
            if (pa == null)
                return;

            if (RideAlongInProgress != null)
                return;   // its ride is crossing and it goes with it (ADR 0050 point 12): the character is suspended, and nothing here moves it

            // A standing held avatar that has come to a border with a region beyond it crosses on alone (ADR 0048 point 12); the character is kept inside until the neighbour has taken it.
            if (GetPosInfo()?.Parent == null)
                ConsiderPassingOnFoot(pa);   // (a held avatar that stands on a ride rides it: ConsiderPassingOnFoot brings the ride up to date, and the ride's crossing takes it along)

            KeepTheCharacterInside(pa);
        }

        /// <summary>The character of a presence that is not a root yet, or is held, is kept inside the region (it crosses by the rule of any root once it is one), and the presence's position follows it.</summary>
        private void KeepTheCharacterInside(JoltCharacter pa)
        {
            Vector3 pos = pa.Position;
            if (!Util.IsValidRegionXY(pos) && !MayStayOutside(pos))   // a rider that its ride keeps outside, within the reach, is kept where the ride took it (ADR 0050 points 5 and 12)
            {
                Util.ForceValidRegionXY(ref pos);
                pa.Position = pos;
                pa.ClearCarriedVelocity();
            }
            CopyPositionFromPhysics();
        }

        /// <summary>A script asked for the vehicle controls to be sent to the viewer while the avatar is held: done at the takeover. Returns false when the avatar is not held.</summary>
        private bool DeferResendVehicleControls()
        {
            lock (m_posInfo)   // the lock the takeover takes the hold under: the flag is never set on a hold that has just been taken over
            {
                HeldRide held = m_held;
                if (held == null)
                    return false;
                held.ResendVehicleControlsAtTakeover = true;
                return true;
            }
        }

        /// <summary>
        /// The seat goes first and the controls after it, so that a script that checked the seat just before and registers just after (<c>LSLSystemAPI.OnGroupCrossedAvatarReady</c>, which looks once more when it has
        /// registered) is either swept here or rolls itself back: no script is left holding the controls of an avatar that is not on the seat.
        /// </summary>
        private void WithdrawFromSeat(UUID partId)
        {
            SceneObjectPart part = m_scene.GetSceneObjectPart(partId);
            if (part != null && part.ParentGroup != null)
            {
                part.RemoveSeatedAvatar(this, false);
                WithdrawScriptedControlsOf(part.ParentGroup);
            }
            else
            {
                // the object is gone from the scene: the controls its scripts held are dropped with it, and a registration that is still here for a part of it is dropped now
                WithdrawScriptedControlsOf(null);
            }
        }

        /// <summary>
        /// Every script of the object that took this avatar's controls lets go of them without giving up its permission or the controls in its state, and a registration that is still here for a part of the object is
        /// dropped, so that no script of it holds the avatar's controls once this returns. <paramref name="group"/> is null when the object is no longer in the scene: what is left of its registrations is dropped.
        /// </summary>
        private void WithdrawScriptedControlsOf(SceneObjectGroup group)
        {
            if (group != null)
            {
                foreach (SceneObjectPart prim in group.GetParts())
                {
                    TaskInventoryDictionary items = prim.TaskInventory;
                    if (items == null)
                        continue;
                    List<TaskInventoryItem> scripts;
                    lock (items)
                        scripts = items.Values.ToList();
                    foreach (TaskInventoryItem item in scripts)
                        TriggerOnWithdrawControls(this, prim, item, true);   // the handler checks that the script is the one for this prim and this avatar
                }
            }

            List<ScriptControllers> registered;
            lock (m_scriptedcontrols)
                registered = m_scriptedcontrols.Values.ToList();
            List<UUID> left = new List<UUID>();
            foreach (ScriptControllers c in registered)
            {
                SceneObjectPart owner = m_scene.GetSceneObjectPart(c.objID);
                if (group == null ? owner == null : (owner != null && owner.ParentGroup == group))
                    left.Add(c.itemID);
            }
            if (left.Count > 0)
            {
                lock (m_scriptedcontrols)
                {
                    foreach (UUID item in left)
                        m_scriptedcontrols.Remove(item);
                    IgnoredControls = ScriptControlled.CONTROL_ZERO;
                    foreach (ScriptControllers remaining in m_scriptedcontrols.Values)
                        IgnoredControls |= remaining.ignoreControls;
                }
            }
        }
    }
}
