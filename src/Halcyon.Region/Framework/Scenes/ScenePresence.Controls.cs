using System;
using System.Diagnostics;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The controls of an avatar that is crossing a region border follow it (ADR 0045 points 3, 4 and 7, handoff brief 63c-2). The region left keeps what its viewer says while the avatar is in transit and
    /// forwards it to the region entered for a few seconds after the hand-off (<see cref="ControlsForwardingWindow"/>); the region entered takes it only as ADR 0045 point 8 says (<see cref="AcceptForwardedControls"/>).
    /// </summary>
    /// <summary>What a presence does with the viewer's game-controller state (ADR scripting/0009 point 7).</summary>
    public enum GameControlRoute
    {
        /// <summary>The presence takes it: it is a root avatar of this region, not in transit and not held.</summary>
        Take,

        /// <summary>The avatar is in transit (root, not yet handed off): the region keeps the latest state without posting it, and offers it to the forwarding window when one opens (ADR scripting/0009 point 7.1).</summary>
        Keep,

        /// <summary>The presence is a child with a forwarding window open (the hand-off was acknowledged): the region keeps the state and offers it to the window, which sends it to the region entered. It posts nothing.</summary>
        Forward,

        /// <summary>The state is dropped: a held avatar takes no input of its own, and a child with no window open (a neighbour's child, a teleport, a region of 10.0.x) has no authority to forward from.</summary>
        Drop,
    }

    public partial class ScenePresence
    {
        /// <summary>
        /// Where the viewer's game-controller state goes for this presence (ADR scripting/0009 point 7.1), in the order <see cref="HandleAgentUpdate"/> uses for the keys: a held avatar takes no input of its own; a child
        /// forwards it while its window is open and otherwise drops it; an avatar in transit keeps it; a root takes it.
        /// </summary>
        public GameControlRoute GameControlRoute
        {
            get
            {
                if (IsHeld)
                    return GameControlRoute.Drop;
                if (m_isChildAgent)
                    return IsForwardingControls ? GameControlRoute.Forward : GameControlRoute.Drop;
                return IsInTransit ? GameControlRoute.Keep : GameControlRoute.Take;
            }
        }

        /// <summary>
        /// Whether this region holds the avatar's authority for the game controller (ADR scripting/0009 point 7.5): the avatar is not in transit, this region is not forwarding the viewer's input to a region the avatar
        /// went to, and no pointer stands where the avatar was. A region that is not this one's has the state in the module only as a copy to forward.
        /// </summary>
        internal bool HoldsGameControlAuthority
        {
            get { return !IsDeleted && !IsInTransit && !m_passedOn && !IsForwardingControls; }
        }

        /// <summary>The viewer's own <c>GameControlData</c> reached this region: whatever the region it left forwards from now on is older (ADR scripting/0009 point 7.7), as for an <c>AgentUpdate</c>.</summary>
        internal void NoteDirectGameControl()
        {
            m_incomingControls?.CloseForDirectUpdate();
        }

        private IGameControlModule GameControlModule
        {
            get { return m_scene.RequestModuleInterface<IGameControlModule>(); }
        }

        /// <summary>The latest keys this region offered the window, so that a controller offer carries them (ADR scripting/0009 point 7.3).</summary>
        private ControlsSnapshot m_latestKeys;

        /// <summary>What the avatar holds of the viewer's update now: the keys, how the body and head face and where the camera is. What a crossing already carried, for a window that has nothing newer.</summary>
        private ControlsSnapshot KeysOfThePresence()
        {
            lock (m_posInfo)
            {
                return new ControlsSnapshot
                {
                    ControlFlags = m_AgentControlFlags, BodyRotation = m_bodyRot, HeadRotation = m_headrotation, CameraCenter = m_CameraCenter, CameraAtAxis = m_CameraAtAxis, CameraLeftAxis = m_CameraLeftAxis,
                    CameraUpAxis = m_CameraUpAxis, Far = m_DrawDistance, ReceivedAt = Stopwatch.GetTimestamp(),
                };
            }
        }

        /// <summary>
        /// The viewer sent a game-controller state to a child whose window is open and the module kept it: it goes to the window as one snapshot with the latest keys (ADR scripting/0009 points 7.1 and 7.3). A change
        /// goes at once, as a key change does.
        /// </summary>
        internal void OfferGameControlToRegionEntered(GameControlState state)
        {
            ControlsForwardingWindow window = m_outgoingControls;
            if (window == null || !window.IsOpen)
                return;

            ControlsSnapshot keys;
            lock (m_keptLock)
            {
                keys = m_latestKeys;
            }
            ControlsSnapshot snapshot = keys != null ? keys.Copy() : KeysOfThePresence();
            snapshot.GameControl = state;
            snapshot.ReceivedAt = Stopwatch.GetTimestamp();
            lock (m_keptLock)
            {
                m_latestKeys = snapshot;
            }
            window.Offer(snapshot);
        }

        /// <summary>
        /// The crossing opened no forwarding window (a teleport, a region of 10.0.x that sent no acknowledgement, a crossing with no epoch, no room for another window): the region left has no authority to forward from and
        /// drops its per-avatar controller state at once (ADR scripting/0009 points 7.8 to 7.10).
        /// </summary>
        internal void NoteNoControlsForwarding()
        {
            GameControlModule?.DropState(UUID);
        }

        /// <summary>The window of this presence has ended by itself (its time, an answer that ends it): the state it was forwarding is dropped (ADR scripting/0009 point 7.8). A window that was stopped or replaced is not this.</summary>
        private void ControlsWindowEnded(ControlsForwardingWindow window)
        {
            if (!ReferenceEquals(m_outgoingControls, window) || !m_isChildAgent)
                return;
            GameControlModule?.DropState(UUID);
        }

        private readonly object m_keptLock = new object();
        private ControlsSnapshot m_keptControls;
        private long m_keptRevision;
        private long m_sentRevision;
        private volatile ControlsForwardingWindow m_outgoingControls;
        private volatile IncomingControlsWindow m_incomingControls;

        /// <summary>
        /// Keeps the viewer's update of an avatar in transit, <b>unapplied</b> (its physics is suspended): the keys, how the body and head face and where the camera is. The crossing's update takes the freshest
        /// (<see cref="CopyToForRootAgent"/>), and a window that opens after it was written sends what came after.
        /// </summary>
        internal void KeepControlsInTransit(AgentUpdateArgs update)
        {
            ControlsSnapshot snapshot = ControlsSnapshot.Of(update, Stopwatch.GetTimestamp());
            lock (m_keptLock)
            {
                snapshot.Revision = ++m_keptRevision;
                m_keptControls = snapshot;
            }
        }

        /// <summary>
        /// What was kept and is newer than what an update of the avatar's own state holds; null when nothing was. A kept snapshot belongs to one crossing: it is dropped when an update is applied
        /// (<see cref="ApplyAgentUpdate"/>) and when the presence becomes root again (<see cref="MakeRootAgent"/>: it returned, or the crossing was taken back).
        /// </summary>
        internal ControlsSnapshot KeptControls
        {
            get { lock (m_keptLock) return m_keptControls; }
        }

        /// <summary>How many scripts hold registrations of this avatar's controls (tests).</summary>
        internal int ScriptedControlCount
        {
            get { lock (m_scriptedcontrols) return m_scriptedcontrols.Count; }
        }

        private void ClearKeptControls()
        {
            lock (m_keptLock)
            {
                m_keptControls = null;
            }
        }

        /// <summary>The kept controls for the crossing's update, remembering which were put in it.</summary>
        private ControlsSnapshot TakeKeptControlsForUpdate()
        {
            lock (m_keptLock)
            {
                if (m_keptControls != null)
                    m_sentRevision = m_keptControls.Revision;
                return m_keptControls;
            }
        }

        /// <summary>
        /// Called by the region left once the region entered has taken the crossing's update with its epoch and this avatar has become a child (ADR 0045 point 3): opens the window in which the viewer's updates are
        /// forwarded to <paramref name="target"/>, and sends at once what the viewer said after the update was written. No window is opened over <see cref="ControlsForwardingRules.WindowsPerRegion"/> (counted).
        /// </summary>
        /// <param name="initialFlags">The control flags the update of the crossing carried.</param>
        /// <param name="lasts">How long the window is open: <see cref="ControlsForwardingRules.Window"/> unless given (a ride's lasts as long as the hold can, <see cref="ControlsForwardingRules.WindowFor"/>).</param>
        public bool OpenControlsForwarding(SimpleRegionInfo target, uint epoch, uint initialFlags, TimeSpan? lasts = null)
        {
            RegionMeasurements measurements = m_scene.StatsReporter?.Measurements;
            if (target == null || epoch == 0)
            {
                NoteNoControlsForwarding();
                return false;
            }

            if (m_scene.GetScenePresences().Count(p => p != this && p.m_outgoingControls != null && p.m_outgoingControls.IsOpen) >= ControlsForwardingRules.WindowsPerRegion)
            {
                measurements?.ControlsCounted(ControlsDirection.Sent, ControlsOutcome.OverCap);
                NoteNoControlsForwarding();
                return false;
            }

            UUID agent = UUID;
            ControlsForwardingWindow window = null;
            window = new ControlsForwardingWindow(agent, m_scene.RegionInfo.RegionHandle, epoch, initialFlags,
                message => m_scene.SendForwardedControls(target, agent, message), measurements, null, lasts, () => ControlsWindowEnded(window));
            ControlsForwardingWindow replaced = m_outgoingControls;
            m_outgoingControls = window;   // before the old one is stopped: its end is a replacement, not the end of this avatar's forwarding
            replaced?.Stop();
            window.Start();

            ControlsSnapshot late;
            lock (m_keptLock)
            {
                late = m_keptControls != null && m_keptControls.Revision > m_sentRevision ? m_keptControls : null;
            }

            // What the viewer said while the update was on its way goes first, with the controller state the region kept in transit (ADR scripting/0009 point 7.1): one snapshot holds both. With no keys newer than
            // the update the keys the avatar holds go with it, which the region entered already has.
            GameControlState game = GameControlModule?.LatestOf(agent);
            if (late != null || game != null)
            {
                ControlsSnapshot first = late != null ? late.Copy() : KeysOfThePresence();
                first.GameControl = game;
                lock (m_keptLock)
                {
                    m_latestKeys = first;
                }
                window.Offer(first);
            }
            return true;
        }

        private void ForwardControlsToRegionEntered(AgentUpdateArgs update)
        {
            ControlsForwardingWindow window = m_outgoingControls;
            if (window == null)
                return;
            if (!window.IsOpen)
            {
                m_outgoingControls = null;
                if (m_isChildAgent)
                    GameControlModule?.DropState(UUID);   // the window is over (its end handler may find the field already cleared): the region left keeps nothing of the avatar's controller
                return;
            }

            // One snapshot holds both sources: the keys of this update and the latest controller state (ADR scripting/0009 point 7.3).
            ControlsSnapshot snapshot = ControlsSnapshot.Of(update, Stopwatch.GetTimestamp());
            snapshot.GameControl = GameControlModule?.LatestOf(UUID);
            lock (m_keptLock)
            {
                m_latestKeys = snapshot;
            }
            window.Offer(snapshot);
        }

        /// <summary>Ends the forwarding of this avatar's controls (it came back, or its crossing was taken back).</summary>
        internal void StopControlsForwarding()
        {
            ControlsForwardingWindow window = m_outgoingControls;
            m_outgoingControls = null;
            window?.Stop();
            lock (m_keptLock)
            {
                m_latestKeys = null;
            }
        }

        /// <summary>Whether this presence forwards its viewer's updates to a region it crossed into (tests).</summary>
        internal bool IsForwardingControls
        {
            get { ControlsForwardingWindow window = m_outgoingControls; return window != null && window.IsOpen; }
        }

        /// <summary>
        /// The region entered took the update of a crossing with a new epoch: opens the window in which it takes the controls the region left forwards (ADR 0045 points 3 and 7). Over
        /// <see cref="ControlsForwardingRules.WindowsPerRegion"/> windows open in the region no window is opened (counted): the crossing is taken as ever and nothing is forwarded for it.
        /// </summary>
        internal bool OpenIncomingControlsWindow(uint epoch, bool ride = false)
        {
            return OpenIncomingControlsWindow(epoch, Environment.TickCount64, ride);
        }

        internal bool OpenIncomingControlsWindow(uint epoch, long openedAtMilliseconds, bool ride = false)
        {
            if (epoch == 0)
                return false;

            if (m_scene.GetScenePresences().Count(p => p != this && p.m_incomingControls != null && p.m_incomingControls.IsOpen(Environment.TickCount64)) >= ControlsForwardingRules.WindowsPerRegion)
            {
                m_incomingControls = null;
                m_scene.StatsReporter?.Measurements.ControlsCounted(ControlsDirection.Received, ControlsOutcome.OverCap);
                return false;
            }

            m_incomingControls = new IncomingControlsWindow(epoch, openedAtMilliseconds, ControlsForwardingRules.WindowFor(ride));
            return true;
        }

        /// <summary>How long the window this region takes forwarded controls in lasts, from its acceptance (tests); null when none is open.</summary>
        internal TimeSpan? IncomingControlsLast
        {
            get { return m_incomingControls?.Lasts; }
        }

        /// <summary>
        /// The window this region takes forwarded controls in, handed over with its state (the last sequence, the rate) to the forward pointer of an avatar that went on (ADR 0048 point 4): this presence takes no more
        /// forwarded controls, the pointer relays them. Null when none is open.
        /// </summary>
        internal IncomingControlsWindow TakeIncomingControlsWindow()
        {
            IncomingControlsWindow window = m_incomingControls;
            m_incomingControls = null;
            return window;
        }

        internal void CloseIncomingControlsWindow()
        {
            m_incomingControls = null;
        }

        /// <summary>Whether a window is open for forwarded controls to be taken (tests).</summary>
        internal bool HasOpenIncomingControlsWindow
        {
            get { IncomingControlsWindow window = m_incomingControls; return window != null && window.IsOpen(Environment.TickCount64); }
        }

        /// <summary>
        /// What the region entered does with a message the region left forwarded (ADR 0045 points 3, 4 and 8). The checks, in order: the message's epoch is the one this region holds for the avatar, taken from
        /// the sender the message names (<c>403</c>; an older epoch is <c>409</c>); a window of that epoch is open and the viewer's own updates have not come (<c>409</c>); the sequence number is higher than the last
        /// (<c>409</c>); no more than <see cref="ControlsForwardingRules.PerSecond"/> a second (<c>429</c>). Then the values are applied as the avatar's own update would set them. <b>Never a position, a velocity
        /// or a force</b>: nothing of the message goes anywhere near them.
        /// </summary>
        /// <param name="arrivedAt"><see cref="Stopwatch.GetTimestamp"/> when the request reached this region.</param>
        internal ControlsOutcome AcceptForwardedControls(ControlsForwardMessage message, long arrivedAt)
        {
            // A vehicle that came back to the region it was first held in (B, C, B): the region the ride first came from still forwards with the epoch it sent B the first time, which is older than the one
            // the avatar came back with. That window was taken from the pointer this hold replaced, and its keys still drive the vehicle's scripts until the viewer takes the avatar over (ADR 0048 point 4).
            HeldRide alternate = m_held;
            if (alternate != null && alternate.AlternateWindow != null && message.Epoch != 0 && message.Epoch == alternate.AlternateEpoch && message.SenderRegion == alternate.AlternateSender)
                return AdmitForwardedControls(alternate.AlternateWindow, message, arrivedAt);

            uint held = Authority.Read(out ulong recordedSender);
            if (message.Epoch != 0 && message.Epoch < held)
                return ControlsOutcome.StaleEpoch;
            if (message.Epoch == 0 || message.Epoch != held || message.SenderRegion != recordedSender)
                return ControlsOutcome.NotAuthority;

            IncomingControlsWindow window = m_incomingControls;
            if (window == null)
                return ControlsOutcome.WindowClosed;
            if (window.Epoch != message.Epoch)
                return ControlsOutcome.StaleEpoch;

            return AdmitForwardedControls(window, message, arrivedAt);
        }

        private ControlsOutcome AdmitForwardedControls(IncomingControlsWindow window, ControlsForwardMessage message, long arrivedAt)
        {
            uint before = m_AgentControlFlags;
            return window.Admit(message.Sequence, Environment.TickCount64, () =>
            {
                if (ApplyForwardedControls(message))
                    ApplyForwardedGameControl(message);   // the controller's state, as the viewer's own (ADR scripting/0009 point 7.4): the same module call, whether the avatar is a child, a provisional root, a root or held
                if (message.ControlFlags != before || message.Sequence <= 1)
                    m_scene.StatsReporter?.Measurements.RecordControlsDelay(TimeSpan.FromMilliseconds(Math.Max(0f, message.AgeMilliseconds)) + Stopwatch.GetElapsedTime(arrivedAt));
            });
        }

        private void ApplyForwardedGameControl(ControlsForwardMessage message)
        {
            ForwardedGameControl forwarded = message.GameControl;
            if (forwarded == null)
                return;   // an absent field changes nothing
            GameControlModule?.ApplyAsFromViewer(UUID, forwarded.ToState());
        }

        /// <summary>Applies the keys of a forwarded message; false when the message is not taken (a value that is not a number).</summary>
        private bool ApplyForwardedControls(ControlsForwardMessage message)
        {
            AgentUpdateArgs update = new AgentUpdateArgs
            {
                AgentID = UUID,
                ControlFlags = message.ControlFlags,
                BodyRotation = message.BodyRotation,
                HeadRotation = message.HeadRotation,
                CameraCenter = message.CameraCenter,
                CameraAtAxis = message.CameraAtAxis,
                CameraLeftAxis = message.CameraLeftAxis,
                CameraUpAxis = message.CameraUpAxis,
                Far = message.Far,
                State = (byte)m_state,
            };

            if (!IsFinite(update))
                return false;

            if ((!m_isChildAgent && m_held == null) || m_provisional != null)
            {
                // The avatar is already root here, or is run provisionally (ADR 0045 points 2 and 3), and the viewer's own updates have not come yet: what the avatar's own update would do.
                ApplyAgentUpdate(update);
                return true;
            }

            // Not yet root, or held (ADR 0048 point 2: no input, no movement, only the keys to the scripts that took them): the values the root starts from, set as the child agent update of the crossing set them.
            if (m_log.IsDebugEnabled && message.ControlFlags != m_AgentControlFlags)
                m_log.DebugFormat(System.Globalization.CultureInfo.InvariantCulture, "[CROSSING]: {0} controls {1:X} applied at {2}", UUID, message.ControlFlags, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

            // A held rider on a vehicle's seat has scripts that took its controls there: they are given the keys as they would be for a root (the control events, and the keys they
            // took for themselves are not left in what the avatar keeps). Nothing else of a root's update is done: no viewer is attached.
            uint flags = message.ControlFlags;
            bool scripted;
            lock (m_scriptedcontrols)
                scripted = m_scriptedcontrols.Count > 0;
            if (scripted)
            {
                SendControlToScripts(flags);   // with no lock held: the event reaches the scripts while their own tables are iterated
                lock (m_scriptedcontrols)
                    flags = RemoveIgnoredControls(flags, IgnoredControls);
            }

            lock (m_posInfo)
            {
                m_AgentControlFlags = flags;
                m_headrotation = message.HeadRotation;
                m_bodyRot = message.BodyRotation;
                HeadingOf(m_bodyRot);   // the heading a crossing keeps, for the rotation that gives none
                SetCameraFrame(message.CameraCenter, message.CameraAtAxis, message.CameraLeftAxis, message.CameraUpAxis);
                if (message.Far > 0f)
                    m_DrawDistance = message.Far;
            }
            return true;
        }

        private static bool IsFinite(AgentUpdateArgs u)
        {
            return IsFinite(u.BodyRotation) && IsFinite(u.HeadRotation) && u.CameraCenter.IsFinite() && u.CameraAtAxis.IsFinite() && u.CameraLeftAxis.IsFinite() && u.CameraUpAxis.IsFinite() && float.IsFinite(u.Far);
        }

        private static bool IsFinite(Quaternion q)
        {
            return float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);
        }
    }
}
