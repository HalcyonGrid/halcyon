using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// A seated rider's crossing, from the acceptance of its update to the viewer's arrival (ADR 0045 point 5, handoff brief 63c-4 item 1). A vehicle crosses first and starts simulating at once; its riders cross after
    /// it. The region entered used to put a rider on its seat and tell the object's scripts only when the viewer arrived (<see cref="ContinueSitAsRootAgent"/>), about four one-way delays after the crossing began, so the
    /// driver's controls that the region left forwards (<see cref="AcceptForwardedControls"/>) found no script that had taken them. For a crossing it acknowledged, with the object already here, the region entered now does
    /// both <b>at the acceptance</b>: the rider is on its seat and the scripts' crossed-avatar handling runs, which registers the controls they took (<c>LSLSystemAPI.OnGroupCrossedAvatarReady</c>).
    /// <para>
    /// The rider is still a <b>child</b> (no viewer is attached, so no character and no viewer-facing message: "The provisional root" in <c>docs/crossings.md</c>), with the arrival watch, the tombstone and the cancel of
    /// any crossing that runs no character. What the acceptance did is undone by whatever ends the crossing before the viewer arrives (<see cref="UndoSeatedArrival"/>: a cancel, the time-out, a replacement that is not a
    /// ride): the rider leaves the seat and the scripts let go of its controls, so no script holds the controls of an avatar that is not here. A crossing the region left did not get acknowledged (a region of the previous
    /// minor, a window over the cap) does none of this and is as it was: the root does it all (ADR 0047 point 7).
    /// </para>
    /// </summary>
    public partial class ScenePresence
    {
        /// <summary>What the acceptance registered: the seat, and the crossing it was for (a retry of the same ride with a higher epoch keeps the registration and replaces the epoch).</summary>
        private sealed class SeatedArrival
        {
            public UUID PartId;
            public uint Epoch;
            public ulong Chain;
            public ulong Sender;
            /// <summary>A script that took the controls with <c>pass_on</c> asked, while this avatar was a child, for the vehicle controls to be sent again to the viewer: it is done when the viewer arrives.</summary>
            public bool ResendVehicleControlsAtRoot;
        }

        private volatile SeatedArrival m_seatedArrival;

        /// <summary>Whether the acceptance of a crossing has put this child on the seat of a vehicle that is here and told its scripts (tests, and the readers that decide on it).</summary>
        internal bool IsSeatedByAcceptance
        {
            get { return m_seatedArrival != null; }
        }

        /// <summary>
        /// The acceptance of the crossing of <paramref name="epoch"/> of <paramref name="chain"/>, which <paramref name="sender"/> sent, for a rider whose seat is in this region: registers the rider on the seat and
        /// triggers the scripts' crossed-avatar handling, once for a ride. Returns false, and changes nothing, for an avatar this does not apply to (a bot, no seat, a seat that is not here or is being deleted).
        /// </summary>
        internal bool BeginSeatedArrival(uint epoch, ulong chain, ulong sender)
        {
            if (!m_isChildAgent || IsBot || m_requestedSitTargetUUID == UUID.Zero)
                return false;

            SceneObjectPart part = GetSitTargetPart();
            SceneObjectGroup group = part == null ? null : part.ParentGroup;
            if (group == null || group.IsDeleted || group.IsAttachment)
                return false;

            SeatedArrival held = m_seatedArrival;
            if (held != null && held.PartId == part.UUID)
            {
                // the same ride tried again: the scripts have been told, and there is one registration
                held.Epoch = epoch;
                held.Chain = chain;
                held.Sender = sender;
                return true;
            }
            if (held != null)
                UndoSeatedArrival();   // another seat: the first is not this ride's

            m_seatedArrival = new SeatedArrival { PartId = part.UUID, Epoch = epoch, Chain = chain, Sender = sender };
            part.AddSeatedAvatar(this, false);
            m_scene.EventManager.TriggerOnCrossedAvatarReady(part, UUID);
            m_log.DebugFormat("[CROSSING]: {0} on its seat {1} at the acceptance (epoch {2}), its scripts told", UUID, part.UUID, epoch);
            return true;
        }

        /// <summary>
        /// Takes back what <see cref="BeginSeatedArrival"/> registered, when the crossing ends before the viewer arrives: the avatar leaves the seat (without a <c>changed</c> event: none was sent when it sat), and then the
        /// scripts of the object that took its controls let go of them <b>without</b> giving up the permission they hold or the controls their state records (<see cref="OnMustWithdrawControls"/>), so that a later
        /// arrival of the same ride, by the path a crossing that was not acknowledged takes, finds the script as the crossing left it and takes the controls again (ADR 0047 point 7), and a cancel before the script was ready
        /// and one after it end the same way. Returns whether there was a registration to take back. A root is never touched: the viewer's arrival has made the registration its own.
        /// </summary>
        internal bool UndoSeatedArrival()
        {
            return UndoSeatedArrival(false);
        }

        /// <summary>
        /// The object a child is waiting to arrive on is being deleted, returned or crossing away: what the acceptance registered is undone, and the rider's seat request goes with the object, so that the viewer's
        /// arrival makes a standing root where the vehicle was and does not look for a seat that is gone. Not a stand: a child has no body to give one.
        /// </summary>
        internal void LeaveTheSeatOfAnObjectThatIsGoing()
        {
            UndoSeatedArrival();
            lock (m_posInfo)
            {
                if (m_isChildAgent && m_requestedSitTargetUUID != UUID.Zero)
                    LeaveTheSeatAsAChild(GetPosInfo());
            }
        }

        private bool UndoSeatedArrival(bool evenARoot)
        {
            SeatedArrival held;
            lock (m_posInfo)
            {
                // taken under the lock the viewer's arrival decides under (CompleteMovement): one of the two wins, never both
                held = m_seatedArrival;
                if (held == null || (!m_isChildAgent && !evenARoot))
                    return false;
                m_seatedArrival = null;
            }

            WithdrawFromSeat(held.PartId);
            m_log.InfoFormat("[CROSSING]: {0} taken off its seat {1} and its scripts' controls withdrawn: the crossing (epoch {2}) did not finish here", UUID, held.PartId, held.Epoch);
            return true;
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

        /// <summary>
        /// The viewer has arrived and the seat is taken for good (<see cref="ContinueSitAsRootAgent"/>): consumes the registration of the acceptance. True when the acceptance had registered the seat and told the
        /// scripts, so that the root does not tell them again; the vehicle controls a script asked to have sent to the viewer are sent now.
        /// </summary>
        private bool TakeSeatedArrival(SceneObjectPart part)
        {
            SeatedArrival held;
            bool resend;
            lock (m_posInfo)
            {
                // the flag a script sets while this is a child (ResendVehicleControls) is set under this lock too, so it is read after the record is taken, never lost between the two
                held = m_seatedArrival;
                m_seatedArrival = null;
                resend = held != null && held.ResendVehicleControlsAtRoot;
            }
            if (held == null)
                return false;
            if (held.PartId != part.UUID)
            {
                // the seat is not the one the acceptance registered (it was replaced by a later update that sat the avatar elsewhere): the old one is undone here and the root does the new one's whole
                WithdrawFromSeat(held.PartId);
                return false;
            }

            if (resend)
                ResendVehicleControls();
            return true;
        }

        /// <summary>The local id of this presence has changed (a child becoming a root takes a new one): the seat a rider was put on at the acceptance knows it by the new id.</summary>
        private void RenumberSeatedArrival(uint oldLocalId)
        {
            SeatedArrival held = m_seatedArrival;
            if (held == null)
                return;
            SceneObjectPart part = m_scene.GetSceneObjectPart(held.PartId);
            part?.RenumberSeatedAvatar(this, oldLocalId);
        }
    }
}
