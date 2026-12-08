using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Physics.Manager;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// A held avatar (ADR 0048 points 2, 3, 4 and 10; A8 stage 1): from the acceptance of an acknowledged ride whose vehicle is here until its viewer takes it over, the rider's avatar is a <b>root</b> of this region,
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
            /// <summary><see cref="ProvisionalClock"/>: the first acceptance plus <see cref="HeldRules.Timeout"/>. A retry does not move it (ADR 0048 point 6: at most 30 s from the first acceptance).</summary>
            public long DeadlineMilliseconds;
            /// <summary>A script that took the controls with <c>pass_on</c> asked, while the avatar was held, for the vehicle controls to be sent again to the viewer: it is done at the takeover.</summary>
            public bool ResendVehicleControlsAtTakeover;
            /// <summary>The estate tools sent the avatar home while it was held (<see cref="DeferTeleportHome"/>): done when the viewer has taken it over.</summary>
            public bool TeleportHomeAtTakeover;
            /// <summary>Set when the hold is complete (the root, the seat, the attachments, the other viewers told): a takeover, a cancel or an end that comes while it is being made waits for it.</summary>
            public readonly ManualResetEventSlim Ready = new ManualResetEventSlim(false);
        }

        /// <summary>The longest a takeover waits for the hold it takes over to be complete (it takes milliseconds; the viewer sends its <c>CompleteAgentMovement</c> once).</summary>
        private static readonly TimeSpan HoldReadyWait = TimeSpan.FromSeconds(5);

        private volatile HeldRide m_held;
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

        /// <summary>The viewer's own client, parked while the avatar is held (null when there is none, or its circuit closed).</summary>
        internal IClientAPI ParkedClient
        {
            get { lock (m_posInfo) return m_parkedClient; }
        }

        /// <summary>
        /// The acceptance of the ride of <paramref name="epoch"/> of <paramref name="chain"/>, which <paramref name="sender"/> sent, for a rider whose seat is in this region (ADR 0048 point 3): the viewer's client is parked,
        /// the stand-in attached, and the presence becomes a root with a new local id, seated without a <c>changed</c> event, its attachments rezzed from the update, the vehicle's scripts told, and the other viewers sent its
        /// full update; its own viewer is sent nothing. Returns false, and changes nothing, for an avatar this does not apply to (a bot, no seat, a seat that is not here or is going, a presence with no viewer's client).
        /// </summary>
        internal bool BeginHeld(uint epoch, ulong chain, ulong sender, bool slotReserved = false)
        {
            if (!slotReserved && !m_scene.TryReserveHeldSlot())
                return false;   // the region holds as many as it may (ADR 0048 point 2)
            if (!BeginHeldWithSlot(epoch, chain, sender))
            {
                if (!slotReserved)
                    m_scene.ReleaseHeldSlot();
                return false;
            }
            return true;
        }

        /// <summary><see cref="BeginHeld"/> with the region's slot taken: on true the presence owns it, on false the caller still does.</summary>
        private bool BeginHeldWithSlot(uint epoch, ulong chain, ulong sender)
        {
            if (!m_isChildAgent || IsBot || m_requestedSitTargetUUID == UUID.Zero)
                return false;

            SceneObjectPart part = GetSitTargetPart();
            SceneObjectGroup group = part == null ? null : part.ParentGroup;
            if (group == null || group.IsDeleted || group.IsAttachment)
                return false;

            IClientAPI viewer = m_controllingClient;
            if (viewer == null || viewer is SilentClient)
                return false;

            HeldClient standIn = HeldClient.StandingInFor(viewer, m_connection?.CircuitData, m_scene, Firstname, Lastname, AbsolutePosition);
            standIn.SessionEnding = EndHeldSession;
            HeldRide held = new HeldRide
            {
                PartId = part.UUID, Epoch = epoch, Chain = chain, Sender = sender,
                DeadlineMilliseconds = ProvisionalClock() + (long)HeldRules.Timeout.TotalMilliseconds,
            };

            lock (m_posInfo)
            {
                if (!m_isChildAgent || m_held != null || m_removalClaimed)
                    return false;   // a presence whose removal has begun is not held
                // The swap is the presence's own step: the viewer's events let go, the stand-in's registered. The parked viewer keeps one subscription, its CompleteAgentMovement, which is the takeover.
                UnregisterFromEvents();
                m_parkedClient = viewer;
                m_controllingClient = standIn;
                RegisterToEvents();
                viewer.OnCompleteMovementToRegion += CompleteMovement;
                m_held = held;
                m_heldSessionEnding = false;
                m_ownsHeldSlot = 1;
                m_isChildAgent = false;
                m_arrivalWatch = null;   // the hold has its own end (UpdateHeld)
            }

            try
            {
                MakeHeldRoot();
            }
            finally
            {
                held.Ready.Set();   // the viewer's CompleteAgentMovement may have come meanwhile: its takeover goes on now
            }

            m_log.InfoFormat("[CROSSING]: {0} held on its seat {1} at the acceptance (epoch {2}): the viewer's circuit is parked until it takes the avatar over", UUID, part.UUID, epoch);
            return true;
        }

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
        /// Claims the removal of this presence, once (the review of A8 stage 1: one end, one count). A held avatar whose session is not ending is kept, and the removal is read as its parked circuit closing; a change of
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
        private void MakeHeldRoot()
        {
            HoldMakingHook?.Invoke();
            // The root, as an arriving rider is made one (MakeRootAgent's seated branch): the location reported (SetRootAgentScene), a new local id, seated without a changed event, AvatarsToExpect counted down and
            // changed(CHANGED_REGION) when it is the last (ADR 0048 point 1), and the vehicle's scripts told (OnCrossedAvatarReady), so that they take the controls again from the permission they kept.
            MakeRootAgent(AbsolutePosition);
            RezAttachmentsFromUpdate();

            // Shown to the other viewers as any root (the avatar's own client is the stand-in: nothing reaches its viewer, ADR 0048 context, viewers point 6).
            AgentInRegion = AgentInRegionFlags.FullyInRegion;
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
                if (held == null || m_heldSessionEnding || held.Chain != chain || held.Sender != sender || held.PartId != seat || epoch <= held.Epoch)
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
                // What the previous region sent is checked before it is rezzed (handoff brief 64 stage b, item 2).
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
                    attachment.ScriptsStoppedByCrossing = null;   // each script's load request holds it now (handoff brief 109)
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
            HeldRide begun = m_held;
            if (begun == null)
                return false;
            WaitUntilHoldIsMade(begun, "takeover");

            // A resident banned from the estate (or blacklisted) while it was held does not arrive inside it: the session ends, and the parked circuit is told why (the review of A8 stage 1).
            if (!m_scene.HeldMayArrive(UUID, out string refusal))
            {
                if (TryBeginEndingHeld(out IClientAPI refused))
                {
                    m_log.InfoFormat("[CROSSING]: {0} not taken over: {1}", UUID, refusal);
                    Util.FireAndForget(o => FinishEndingHeld(refused, refusal));
                    return true;
                }
                return m_held != null;
            }

            IClientAPI viewer;
            HeldClient standIn;
            bool resend;
            bool teleportHome;
            List<GridInstantMessage> kept;
            lock (m_heldTransition)
            {
                lock (m_posInfo)
                {
                    HeldRide held = m_held;
                    if (held == null)
                        return false;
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
                    standIn = m_controllingClient as HeldClient;
                    UnregisterFromEvents();
                    m_controllingClient = viewer;
                    m_parkedClient = null;
                    RegisterToEvents();
                    m_held = null;
                    resend = held.ResendVehicleControlsAtTakeover;
                    teleportHome = held.TeleportHomeAtTakeover;
                    RecordCrossingTaken();   // a region left that asks later is told superseded, never unknown
                    // In the same step as the swap: a message, a kick or a freeze sent to the stand-in from now on reaches the viewer.
                    kept = standIn != null ? standIn.Retire(viewer) : new List<GridInstantMessage>();
                }
            }
            ReleaseHeldSlotOnce();

            long takeoverTimestamp = Stopwatch.GetTimestamp();
            long acceptedAt = Interlocked.Exchange(ref CrossingAcceptedAt, 0);
            if (acceptedAt != 0)
                CrossingTimer.RecordPhase(Scene.StatsReporter?.Measurements, CrossingKind.AvatarSeated, UUID, CrossingPhase.ViewerArrival, Stopwatch.GetElapsedTime(acceptedAt));
            m_log.InfoFormat("[CROSSING]: {0} taken over by its viewer in {1}", UUID, Scene.RegionInfo.RegionName);

            // What the scene view sent to the stand-in was sent to nobody: the viewer is sent the scene from the start.
            ClearSceneView();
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
            HeldRide begun = m_held;
            if (begun == null)
                return false;
            WaitUntilHoldIsMade(begun, "cancel");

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
                    m_heldSessionEnding = true;   // nothing else ends, renews or takes over the hold while it is undone
                    RecordCancelled(chain, epoch, sender);

                    viewer = m_parkedClient;
                    m_parkedClient = null;
                    if (viewer != null)
                        viewer.OnCompleteMovementToRegion -= CompleteMovement;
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
                    m_held = null;
                    m_heldSessionEnding = false;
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
                ClearSceneView();

                if (viewer == null)
                {
                    foreach (GridInstantMessage im in kept)
                        standIn?.HandOverNotKept(im);
                    m_log.InfoFormat("[CROSSING]: {0} hold undone by a cancel (epoch {1}) with no parked circuit: the presence is removed", UUID, epoch);
                    m_scene.RemoveClient(UUID);
                    return true;
                }
            }

            foreach (GridInstantMessage im in kept)
                viewer.SendInstantMessage(im);

            m_log.InfoFormat("[CROSSING]: {0} hold undone by a cancel (epoch {1}): a child again, its seat and its scripts' controls let go", UUID, epoch);
            return true;
        }

        /// <summary>
        /// Ends the held avatar's session (ADR 0048 point 6, the region's part): at the 30 s, at a log-off from the grid with its session, at a kick or a local close (each reaches <see cref="HeldClient.Close"/>). The avatar
        /// is removed as a logout looks to everyone else (it stands up: <c>changed(CHANGED_LINK)</c>; its attachments are saved and taken off; the viewers here are sent its kill), without
        /// <c>logout_of_simulator</c>; the crossing is recorded as taken (a query is answered <c>superseded</c>, point 7); and the viewer's parked circuit, if any, is told <paramref name="message"/> and closed (<see cref="TellTheParkedViewerTheSessionEnded"/>).
        /// </summary>
        private void EndHeldSession(string message)
        {
            if (TryBeginEndingHeld(out IClientAPI viewer))
                FinishEndingHeld(viewer, message);
        }

        /// <summary>
        /// Begins the end of the held session, once: from here nothing undoes, renews or takes over the hold, and the parked client, if any, is taken for <see cref="FinishEndingHeld"/>. An end that comes while the
        /// hold is still being made waits for it. Returns false when there is no hold, or its end or undo has begun.
        /// </summary>
        private bool TryBeginEndingHeld(out IClientAPI viewer)
        {
            viewer = null;
            HeldRide begun = m_held;
            if (begun == null)
                return false;
            WaitUntilHoldIsMade(begun, "end of the session");

            lock (m_heldTransition)
            {
                lock (m_posInfo)
                {
                    if (m_held == null || m_heldSessionEnding)
                        return false;
                    m_heldSessionEnding = true;
                    viewer = m_parkedClient;
                    m_parkedClient = null;
                    if (viewer != null)
                        viewer.OnCompleteMovementToRegion -= CompleteMovement;
                    RecordCrossingTaken();
                    return true;
                }
            }
        }

        private void FinishEndingHeld(IClientAPI viewer, string message, bool timedOut = false)
        {
            // A8 stage 4's seam: the kept instant messages go to the offline store (HeldClient.MessageNotKept), and the user server is told the session ended (agent_session_ended). Until then they are logged and dropped.
            if (m_controllingClient is HeldClient standIn)
            {
                foreach (GridInstantMessage im in standIn.TakeQueuedMessages())
                    standIn.HandOverNotKept(im);
            }

            m_log.InfoFormat("[CROSSING]: {0} held session ended{1}", UUID, message == null ? String.Empty : ": " + message);
            m_scene.RemoveClient(UUID);

            if (viewer != null)
                TellTheParkedViewerTheSessionEnded(viewer, message, timedOut);
        }

        /// <summary>
        /// What the viewer's parked circuit is told when the held session ends. An end that is certain (a log-off from the grid with the session, an estate or god kick, a ban, an eject, a ban found at the takeover)
        /// kicks with its reason (<c>KickEvenIfChild</c>: the presence it was parked from is gone, and <c>Kick</c> would not send to a child's circuit), then closes. The end at the 30 s closes without a kick
        /// (<see cref="HeldRules.ParkedViewerAtTheTimeOut"/>): the region entered cannot tell whether the ride committed, and a viewer does not check which region a kick comes from (Firestorm's
        /// <c>process_kick_user</c>), so a kick then could log out a resident who is live in the region left (its cancel, or its answer and the cancel after it, lost). The reason comes back when the region entered
        /// can ask the region left that the rider is not there (ADR 0048's amendment of 2026-12-07).
        /// </summary>
        private void TellTheParkedViewerTheSessionEnded(IClientAPI viewer, string message, bool timedOut)
        {
            bool tell = message != null && (!timedOut || HeldRules.ParkedViewerAtTheTimeOut == ParkedViewerAtTheEnd.Kick);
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

            if (ProvisionalClock() >= held.DeadlineMilliseconds)
            {
                if (!TryBeginEndingHeld(out IClientAPI viewer))
                    return;
                m_scene.StatsReporter?.Measurements.ProvisionalCounted(ProvisionalOutcome.TimedOut);
                m_log.InfoFormat("[CROSSING]: {0} held ride from region {1} (epoch {2}) timed out: its viewer did not take it over", UUID, held.Sender, held.Epoch);
                Util.FireAndForget(o => FinishEndingHeld(viewer, HeldRules.TimedOutMessage, timedOut: true));   // off the heartbeat: the removal saves the attachments
                return;
            }

            JoltCharacter pa = PhysicsActor;
            if (pa == null)
                return;

            Vector3 pos = pa.Position;
            if (!Util.IsValidRegionXY(pos))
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
