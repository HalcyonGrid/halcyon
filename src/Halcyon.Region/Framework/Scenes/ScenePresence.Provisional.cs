using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Physics.Manager;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The provisional root (ADR 0045 points 2 and 6, handoff brief 63c-3): from the acceptance of a crossing's update, the region entered simulates the avatar with a character of its own, run with the controls
    /// the update carried and the ones forwarded, and sends the viewer and the other viewers nothing about it. The presence stays a <b>child</b> (<see cref="IsChildAgent"/> is true: every place that asks it is a
    /// viewer-facing or permission question the avatar is not yet part of; <c>docs/crossings.md</c> lists each decision) until the viewer's <c>CompleteAgentMovement</c> makes it a root, which takes the character
    /// as it is instead of dead reckoning. A cancel from the region left, or no <c>CompleteAgentMovement</c> within <see cref="ProvisionalRules.Timeout"/>, removes the character and keeps the child.
    /// </summary>
    public partial class ScenePresence
    {
        internal sealed class ProvisionalState
        {
            public uint Epoch;
            public ulong Chain;
            public ulong Sender;
            public long AcceptedAt;           // Stopwatch timestamp: the provisional time
            public long DeadlineMilliseconds; // ProvisionalClock
            public CrossingKind Kind;
        }

        /// <summary>An acknowledged crossing that runs no avatar here and is not held (a bot, a ride whose seat is not here): what the time-out of the viewer's arrival needs of it.</summary>
        private sealed class ArrivalWatch
        {
            public uint Epoch;
            public ulong Chain;
            public ulong Sender;
            public long DeadlineMilliseconds; // ProvisionalClock
        }

        private volatile ProvisionalState m_provisional;
        private volatile ArrivalWatch m_arrivalWatch;
        private readonly object m_cancelLock = new object();
        private readonly List<Tombstone> m_tombstones = new List<Tombstone>();
        private bool m_characterIsProvisional;

        /// <summary>The crossings this presence remembers as cancelled or timed out at once; the oldest is dropped past it.</summary>
        internal const int MaxCrossingTombstones = 8;

        /// <summary>A seam for a test: called by a cancel after it has taken the provisional state and before it removes the character, where the viewer's arrival can interleave.</summary>
        internal Action AfterProvisionalCaptured;

        /// <summary>A seam for a test: called by <see cref="CompleteMovement"/> after its first look at the tombstones and before it takes the state, where the heartbeat's time-out can run to its end.</summary>
        internal Action AfterArrivalCheck;

        /// <summary>The clock (milliseconds) the time-out and the life of a recorded cancel are read from; tests set one.</summary>
        internal Func<long> ProvisionalClock = () => Environment.TickCount64;

        /// <summary>Whether damage can hurt this avatar: not while it is provisional or held (no viewer is attached to tell of a death: ADR 0045 point 2, ADR 0048 point 2), nor while it is in transit (a crossing or a teleport carries its health once, and a death there would start a second teleport: review of the damage build, M1), nor while its death action is on its way (L6), the region's rule of where damage is on (<see cref="Halcyon.Region.CoreModules.Avatar.Combat.DamageRules.IsOnAt"/>) and the avatar's invulnerability are asked besides.</summary>
        internal bool CanBeDamaged
        {
            get { return !IsProvisionalRoot && !IsHeld && !IsInTransit && !IsInDeathAction; }
        }

        /// <summary>Whether the region simulates this avatar before its viewer arrived: a child presence with a character, run for a crossing it accepted.</summary>
        public bool IsProvisionalRoot
        {
            get { return m_provisional != null && m_isChildAgent; }
        }

        internal uint ProvisionalEpoch
        {
            get { ProvisionalState state = m_provisional; return state == null ? 0u : state.Epoch; }
        }

        /// <summary>
        /// Starts the provisional root for the crossing whose update <see cref="ChildAgentDataUpdate2"/> has just applied: the character is made at the position the update carried moved on by the suspended time and
        /// the time since receipt (<see cref="CrossingMotion"/>), kept inside the region, run with the update's controls. Returns false, and changes nothing, for an avatar that has no character to make (seated,
        /// a bot, no physics scene).
        /// </summary>
        internal bool BeginProvisionalRoot(uint epoch, ulong chain, ulong sender)
        {
            if (!m_isChildAgent || IsBot || m_requestedSitTargetID != 0 || m_scene.PhysicsScene == null)
                return false;

            // An arrival that names a ride that is here is put on it (ADR 0050 point 6): at the ride's pose now times the place it stood at, and not moved on by the time since (the ride is where it is). A ride that is not here,
            // not physical, or a place that is not on it makes the arrival a walker's.
            UUID rideGroup = m_arrivalRide;
            m_arrivalRide = UUID.Zero;
            Vector3 placed = Vector3.Zero;
            bool onRide = rideGroup != UUID.Zero && TryPlaceOnRide(m_scene, rideGroup, m_arrivalPlace, out placed, out UUID _);
            EndRide();   // the ride of an earlier arrival is not this one's
            if (onRide)
                StartRiding(rideGroup);

            Vector3 pos;
            float suspended, sinceReceipt;
            lock (m_posInfo)
            {
                if (m_posInfo.Parent != null)
                {
                    EndRide();
                    return false;
                }

                ulong now = CrossingClock();
                sinceReceipt = _childAgentUpdateTime != 0 && now > _childAgentUpdateTime ? (float)(now - _childAgentUpdateTime) : 0f;
                suspended = m_crossingSuspendedMilliseconds;
                if (onRide)
                {
                    pos = placed;
                    bool outside = !Util.IsValidRegionXY(pos);
                    KeepInside(ref pos);   // up to the reach outside, where the neighbour's copy allows, a rider is kept where its ride took it; any other position is brought in, and no longer rides
                    if (outside && Util.IsValidRegionXY(pos))
                        EndRide();
                }
                else
                {
                    pos = CrossingMotion.MovedOn(m_posInfo.Position, m_velocity, suspended, sinceReceipt);
                    Util.ForceValidRegionXYZ(ref pos);   // kept inside the region: it starts no second crossing
                    pos = LiftedAboveTerrain(pos);       // and not under the ground, as the root's arrival is not
                }
                m_posInfo.SetPosition(pos.X, pos.Y, pos.Z);
                _childAgentUpdateTime = 0;
                m_crossingSuspendedMilliseconds = 0f;
            }

            bool flying = (m_AgentControlFlags & (uint)AgentManager.ControlFlags.AGENT_CONTROL_FLY) != 0;

            // A retry of the crossing (a higher epoch) while the earlier try's character runs: that state is replaced, and counted as such. Making the new character removes the old one, which zeroes the avatar's
            // velocity: the update's velocity is put back before the new character is made from it.
            Vector3 carried = m_velocity;
            bool replaced;
            lock (m_posInfo)
            {
                replaced = m_provisional != null;
                m_provisional = null;
            }
            if (replaced)
                m_scene.StatsReporter?.Measurements.ProvisionalCounted(ProvisionalOutcome.Replaced);
            if (PhysicsActor != null)
            {
                m_characterIsProvisional = false;
                RemoveFromPhysicalScene();
                m_velocity = carried;
            }
            // An avatar put on its ride is made in contact with it and standing on it, carried from its first step (ADR 0050 point 6)
            AddToPhysicalScene(flying, onRide ? DeckOf(rideGroup)?.RootPart?.PhysActor : null);
            JoltCharacter pa = PhysicsActor;
            if (pa == null)
                return false;
            if (m_forceFly)
                pa.Flying = true;
            else if (m_flyDisabled)
                pa.Flying = false;

            ProvisionalState begun = new ProvisionalState
            {
                Epoch = epoch, Chain = chain, Sender = sender,
                AcceptedAt = Stopwatch.GetTimestamp(),
                DeadlineMilliseconds = ProvisionalClock() + (long)ProvisionalRules.Timeout.TotalMilliseconds,
                Kind = CrossingKind.Avatar,
            };
            lock (m_posInfo)
                m_provisional = begun;
            m_characterIsProvisional = true;
            m_scene.StatsReporter?.Measurements.ProvisionalCounted(ProvisionalOutcome.Started);
            // What the harness reads as the time nobody simulated the avatar: the region left's suspend to its send, then this region's receipt to the character (the way between them is not in it) (docs/crossings.md).
            m_log.DebugFormat(System.Globalization.CultureInfo.InvariantCulture, "[CROSSING]: {0} provisional root started {1:0.0} ms after the suspend in the region left, {2:0.0} ms after the receipt here", UUID, suspended, sinceReceipt);

            // Run it with what the update carried: what the viewer's own first update would do (the first movement call of a new character).
            ApplyAgentUpdate(StoredControls());
            return true;
        }

        private AgentUpdateArgs StoredControls()
        {
            return new AgentUpdateArgs
            {
                AgentID = UUID,
                ControlFlags = m_AgentControlFlags,
                BodyRotation = m_bodyRot,
                HeadRotation = m_headrotation,
                CameraCenter = m_CameraCenter,
                CameraAtAxis = m_CameraAtAxis,
                CameraLeftAxis = m_CameraLeftAxis,
                CameraUpAxis = m_CameraUpAxis,
                Far = m_DrawDistance,
                State = (byte)m_state,
            };
        }

        /// <summary>
        /// Removes the character of a provisional avatar and keeps the child agent (a cancel, a time-out, a presence that closes), and remembers the crossing as cancelled so that a late update of it is refused.
        /// Returns whether there was one.
        /// </summary>
        internal bool CancelProvisionalRoot(ProvisionalOutcome why)
        {
            ProvisionalState state;
            JoltCharacter pa;
            lock (m_posInfo)
            {
                // The state is taken, and "is it still a child" read, under the lock the viewer's arrival also takes it under (CompleteMovement, TakeProvisionalCharacter): one of the two wins, never both.
                state = m_provisional;
                if (state == null || !m_isChildAgent)
                    return false;
                m_provisional = null;
                // The crossing is remembered as cancelled in the same step that takes its state (the lock order is the presence's, then the record's): an arrival that looks under the lock finds either the state or the tombstone.
                RecordCancelled(state.Chain, state.Epoch, state.Sender);

                pa = PhysicsActor;
                if (pa != null)
                {
                    Vector3 where = pa.Position;
                    m_posInfo.SetPosition(where.X, where.Y, where.Z);
                }
            }

            m_characterIsProvisional = false;
            AfterProvisionalCaptured?.Invoke();
            RemoveProvisionalCharacter(pa);
            CloseIncomingControlsWindow();
            lock (m_forcesList)
                m_forcesList.Clear();
            m_scene.StatsReporter?.Measurements.ProvisionalCounted(why);
            m_log.InfoFormat("[CROSSING]: {0} provisional root removed ({1})", UUID, CrossingAuthorityNames.Of(why));
            return true;
        }

        /// <summary>
        /// Removes the character a cancel took, and only that one: when the viewer's arrival has put another in its place (or removed this one with the old), there is nothing of it left to remove, and the root keeps its own.
        /// </summary>
        private void RemoveProvisionalCharacter(JoltCharacter captured)
        {
            if (captured != null && ReferenceEquals(PhysicsActor, captured))
                RemoveFromPhysicalScene();
        }

        private struct Tombstone
        {
            public ulong Sender;
            public ulong Chain;
            public uint Epoch;
            public long AtMilliseconds;
        }

        /// <summary>Remembers the crossing as cancelled or timed out for <see cref="ProvisionalRules.CancelLifetime"/>, keyed by (sender, chain, epoch) as the authority is; at most <see cref="MaxCrossingTombstones"/>, the oldest dropped.</summary>
        private void RecordCancelled(ulong chain, uint epoch, ulong sender)
        {
            lock (m_cancelLock)
            {
                long now = ProvisionalClock();
                long life = (long)ProvisionalRules.CancelLifetime.TotalMilliseconds;
                m_tombstones.RemoveAll(t => now - t.AtMilliseconds > life || (t.Sender == sender && t.Chain == chain && t.Epoch == epoch));
                m_tombstones.Add(new Tombstone { Sender = sender, Chain = chain, Epoch = epoch, AtMilliseconds = now });
                if (m_tombstones.Count > MaxCrossingTombstones)
                    m_tombstones.RemoveAt(0);
            }
        }

        /// <summary>Whether the region left cancelled this crossing (or it timed out here) and the record is still remembered: its update is refused, its arrival is refused, and an epoch query of a child is answered "unknown".</summary>
        internal bool IsCrossingCancelled(ulong chain, uint epoch, ulong sender)
        {
            lock (m_cancelLock)
            {
                long now = ProvisionalClock();
                long life = (long)ProvisionalRules.CancelLifetime.TotalMilliseconds;
                foreach (Tombstone t in m_tombstones)
                    if (now - t.AtMilliseconds <= life && t.Sender == sender && t.Chain == chain && t.Epoch == epoch)
                        return true;
                return false;
            }
        }

        /// <summary>
        /// Whether the viewer's <c>CompleteAgentMovement</c> is the arrival of a crossing this region has cancelled or timed out, so that it must not be made a root: the region left has been, or will be, told <c>unknown</c>
        /// and takes the avatar back, and a root here as well would be two (ADR 0045 point 6). The arrival is dropped as a duplicate one is: no <c>AgentMovementComplete</c>, so the viewer's own region does not change
        /// (ADR 0045 context, point 2) and it stays with the region left.
        /// </summary>
        private bool ArrivalIsRefused()
        {
            if (!m_isChildAgent || (m_locomotionFlags & AgentLocomotionFlags.Crossing) == 0)
                return false;
            uint held = Authority.Read(out ulong sender, out ulong chain);
            if (held == 0 || !IsCrossingCancelled(chain, held, sender))
                return false;

            m_scene.StatsReporter?.Measurements.ProvisionalCounted(ProvisionalOutcome.ArrivalRefused);
            m_log.InfoFormat("[CROSSING]: {0} arrival refused: the crossing from region {1} (epoch {2}) was cancelled or timed out here", UUID, sender, held);
            return true;
        }

        /// <summary>
        /// The region left cancels the crossing of <paramref name="epoch"/> of <paramref name="chain"/>, which it sent as <paramref name="sender"/> (ADR 0045 point 6). A provisional avatar of that crossing is removed;
        /// when the update has not arrived (this region holds no such crossing) the cancel is recorded, so that it is refused when it does; anything else (the viewer has arrived, another epoch) is left alone.
        /// The one root a cancel makes a child is a held rider of that crossing, whose viewer has not arrived (<see cref="UndoHeld"/>, ADR 0048 point 3): a root its viewer has taken over stays one.
        /// </summary>
        internal CrossingAnswer CancelCrossing(ulong sender, ulong chain, uint epoch)
        {
            uint held = Authority.Read(out ulong recordedSender);
            ulong heldChain = Authority.Chain;

            if (held == epoch && heldChain == chain)
            {
                if (recordedSender != sender)
                    return CrossingAnswer.Refused;   // another region than the crossing's sender
                if (CancelProvisionalRoot(ProvisionalOutcome.Cancelled))
                    return CrossingAnswer.Removed;
                if (UndoHeld(chain, epoch, sender))
                    return CrossingAnswer.Removed;   // a held rider: the hold is undone and the presence is a child again (ADR 0048 point 3)
                // The update was taken and nothing is running for it: the viewer has arrived (a root stays one), or the avatar is seated or already cancelled. A child is told it is not this region's any more.
                bool wasChild;
                lock (m_posInfo)
                {
                    wasChild = m_isChildAgent;
                    if (wasChild)
                    {
                        RecordCancelled(chain, epoch, sender);
                        m_arrivalWatch = null;   // the cancel is the tombstone the time-out would have written
                    }
                }
                return CrossingAnswer.Nothing;
            }

            if (held != 0 && heldChain == chain && epoch <= held)
                return CrossingAnswer.Nothing;   // an older crossing of the same chain

            // the update of this crossing has not come: its cancel is recorded
            RecordCancelled(chain, epoch, sender);
            return CrossingAnswer.Recorded;
        }

        /// <summary>
        /// The state of the crossing of <paramref name="epoch"/> of <paramref name="chain"/> from <paramref name="sender"/>, as this region holds it: <c>provisional</c>, <c>root</c>, <c>superseded</c> or <c>unknown</c>.
        /// <c>superseded</c> is a crossing this region took, whose avatar became a root here and has gone on since (the epoch the presence holds is a later one of the chain, or the presence is closed: see
        /// <see cref="TakenCrossings"/>): the region left must take it as done, never as unknown, which would make a second root. <c>unknown</c> is a crossing this region never took, cancelled, or timed out
        /// (a time-out answers it for a minute, <see cref="ProvisionalRules.CancelLifetime"/>); a region that took one and then restarted has forgotten it too, and says the same: the residual of "never two roots".
        /// </summary>
        internal CrossingAnswer QueryCrossing(ulong sender, ulong chain, uint epoch)
        {
            // A held avatar took this crossing when it was accepted, whatever a pass-on has done since to the epoch this region sends with (it is recorded when the entry is built, and stays when the region entered does not
            // take the avatar): the region left, which asks about the epoch it sent, is told the avatar is a root here, never unknown (ADR 0048 point 7).
            HeldRide hold = m_held;
            if (hold != null && hold.Epoch == epoch && hold.Chain == chain && hold.Sender == sender && !m_isChildAgent)
                return CrossingAnswer.Root;

            uint held = Authority.Read(out ulong recordedSender, out ulong heldChain);
            if (held != 0 && held == epoch && heldChain == chain && recordedSender == sender)
            {
                if (!m_isChildAgent)
                    return CrossingAnswer.Root;   // a root is a root: whatever was recorded about the crossing while it was a child, the avatar is here
                if (m_passedOn && m_scene.TakenCrossings.Took(UUID, sender, chain, epoch))
                    return CrossingAnswer.Superseded;   // the avatar went on alone from here while its viewer was late (ADR 0048 point 12): the crossing was taken, and never to be taken back
                if (IsCrossingCancelled(chain, epoch, sender))
                    return CrossingAnswer.Unknown;
                return CrossingAnswer.Provisional;
            }

            // Not the crossing this presence holds now: either it was never taken here, or it was and the avatar crossed or teleported on (a later epoch of the chain). Only the record of the taking tells the two apart.
            return m_scene.TakenCrossings.Took(UUID, sender, chain, epoch) ? CrossingAnswer.Superseded : CrossingAnswer.Unknown;
        }

        /// <summary>The viewer's arrival is making this presence a root by a crossing: remembers, in the region, that the crossing was taken, so that it is still known after the avatar has gone on. Called under the presence's lock.</summary>
        private void RecordCrossingTaken(HeldRide hold = null)
        {
            hold = hold ?? m_held;
            if (hold != null)
            {
                // a held avatar took the crossing it was accepted with: the epoch recorded for sending, which a pass-on advanced, is not that one
                if (hold.Sender != 0 && hold.Sender != m_scene.RegionInfo.RegionHandle)
                    m_scene.TakenCrossings.Record(UUID, hold.Sender, hold.Chain, hold.Epoch);
                return;
            }

            uint held = Authority.Read(out ulong sender, out ulong chain);
            if (held != 0 && sender != 0 && sender != m_scene.RegionInfo.RegionHandle)
                m_scene.TakenCrossings.Record(UUID, sender, chain, held);
        }

        /// <summary>
        /// Starts the time-out of an acknowledged crossing that runs no avatar here: <see cref="ProvisionalRules.Timeout"/> from now, when no <c>CompleteAgentMovement</c> has come, the crossing is remembered as timed out
        /// (a tombstone) exactly as a provisional avatar's is, so that the region left is told <c>unknown</c> and the viewer's late arrival is refused. A later crossing replaces it.
        /// </summary>
        internal void WatchArrival(uint epoch, ulong chain, ulong sender)
        {
            m_arrivalWatch = new ArrivalWatch { Epoch = epoch, Chain = chain, Sender = sender, DeadlineMilliseconds = ProvisionalClock() + (long)ProvisionalRules.Timeout.TotalMilliseconds };
        }

        internal void StopWatchingArrival()
        {
            m_arrivalWatch = null;
        }

        /// <summary>Called by the heartbeat for a child presence that has no character: the time-out of <see cref="WatchArrival"/>. Taken under the lock the arrival takes its decision under, as a provisional avatar's is.</summary>
        private void UpdateArrivalWatch()
        {
            ArrivalWatch watch = m_arrivalWatch;
            if (watch == null || ProvisionalClock() < watch.DeadlineMilliseconds)
                return;

            lock (m_posInfo)
            {
                if (!ReferenceEquals(m_arrivalWatch, watch))
                    return;
                m_arrivalWatch = null;
                if (!m_isChildAgent)
                    return;   // the viewer arrived: a root is never timed out
                RecordCancelled(watch.Chain, watch.Epoch, watch.Sender);
            }

            m_scene.StatsReporter?.Measurements.ProvisionalCounted(ProvisionalOutcome.TimedOut);
            m_log.InfoFormat("[CROSSING]: {0} crossing from region {1} (epoch {2}) timed out: no CompleteAgentMovement came", UUID, watch.Sender, watch.Epoch);
        }

        /// <summary>Called by the heartbeat for a child presence: a provisional avatar is kept inside the region and removed when its viewer has not come in time.</summary>
        private void UpdateProvisional()
        {
            ProvisionalState state = m_provisional;
            if (state == null)
                return;
            // The avatar being passed on to the next region (ADR 0048 point 12): the outcome ends or keeps this state, so neither the time-out nor the cancel runs; the character is still kept inside the region, which a
            // slow or lost answer of the neighbour (up to ten seconds, and the settling of an unknown one) would otherwise let walk out of it.
            bool passing = Volatile.Read(ref m_footPassing) != 0;

            if (!passing && ProvisionalClock() >= state.DeadlineMilliseconds)
            {
                CancelProvisionalRoot(ProvisionalOutcome.TimedOut);
                return;
            }

            JoltCharacter pa = PhysicsActor;
            if (pa == null)
                return;
            if (RideAlongInProgress != null)
                return;   // its ride is crossing and it goes with it (ADR 0050 point 12): the character is suspended, and nothing here moves it

            // At a border with a region beyond it, and the crossing committed, the avatar crosses on alone as a held avatar (ADR 0048 point 12); it is kept inside until that region has taken it.
            ConsiderPassingOnFoot(pa);

            UpdateRide();
            WarmAccessFacts();

            Vector3 pos = pa.Position;
            if (!Util.IsValidRegionXY(pos) && !MayStayOutside(pos))
            {
                // the character is kept inside the region until it is a root, which crosses by the rule of any root (a rider within the reach, that the neighbour's copy lets be there, is kept where its ride took it: ADR 0050 point 5)
                Util.ForceValidRegionXY(ref pos);
                pa.Position = pos;
                pa.ClearCarriedVelocity();
            }

            CopyPositionFromPhysics();
        }

        /// <summary>
        /// The viewer's <c>CompleteAgentMovement</c>: the character of a provisional avatar becomes the root's. Returns its position, or false when there is no provisional character (a teleport, a crossing
        /// of the previous minor, a seated avatar, one that was cancelled): the arrival then dead reckons and adds its character as ever.
        /// </summary>
        private bool TakeProvisionalCharacter(out Vector3 pos)
        {
            pos = Vector3.Zero;
            ProvisionalState state;
            JoltCharacter pa;
            lock (m_posInfo)
            {
                // Under the lock a time-out or a cancel takes the state under: whichever comes first has it (CancelProvisionalRoot).
                state = m_provisional;
                pa = PhysicsActor;
                if (state == null)
                    return false;
                if (pa != null && (m_locomotionFlags & AgentLocomotionFlags.Crossing) != 0)
                    m_provisional = null;
                else
                    state = null;   // below: not this arrival's character
            }

            if (state == null)
            {
                // The last update was a teleport (or none of a crossing), or the character is gone: what is left of an earlier crossing is not this arrival's pose.
                CancelStaleProvisional();
                return false;
            }

            pos = pa.Position;
            if (KeepInside(ref pos))
            {
                pa.Position = pos;
                pa.ClearCarriedVelocity();
            }

            _childAgentUpdateTime = 0;
            m_crossingSuspendedMilliseconds = 0f;
            m_velocity = pa.Velocity;
            m_scene.StatsReporter?.Measurements.ProvisionalCounted(ProvisionalOutcome.Taken);
            CrossingTimer.RecordPhase(m_scene.StatsReporter?.Measurements, state.Kind, UUID, CrossingPhase.Provisional, Stopwatch.GetElapsedTime(state.AcceptedAt));
            return true;
        }

        private void CancelStaleProvisional()
        {
            JoltCharacter pa;
            lock (m_posInfo)
            {
                if (m_provisional == null)
                    return;
                m_provisional = null;
                pa = PhysicsActor;
            }

            m_characterIsProvisional = false;
            RemoveProvisionalCharacter(pa);
            m_scene.StatsReporter?.Measurements.ProvisionalCounted(ProvisionalOutcome.Cancelled);
        }
    }
}
