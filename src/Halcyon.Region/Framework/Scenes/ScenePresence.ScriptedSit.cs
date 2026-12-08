using System;
using System.Linq;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// Scripted sitting and the sit flags (handoff brief 123 item B7, ADR scripting/0008 points 5, 6 and 9). <c>llSitOnLink</c> seats an avatar that granted the script <c>HAL_PERMISSION_FORCE_SIT</c> and
    /// <b>marks</b> it as seated by a script; the mark is what makes <c>SIT_FLAG_ALLOW_UNSIT</c> hold it, against its own viewer's requests to leave and against nothing else. <c>SIT_FLAG_SCRIPTED_ONLY</c> keeps a
    /// viewer's sit and a bot's sit off a target. The mark crosses with the avatar in bit 2 of the presence flags of the crossing message.
    /// </summary>
    public partial class ScenePresence
    {
        /// <summary>What an avatar is told when it asks to sit on an object whose free sit targets are scripted-only (ADR scripting/0008 question 5).</summary>
        public const string ScriptedOnlyAlert = "Only a script can seat you on this object.";

        /// <summary>What an avatar is told when its own request to leave a seat that holds it is not acted on, at most once per seating (ADR scripting/0008 question 5).</summary>
        public const string SeatHoldsAlert = "This seat holds you until its object lets you go. You can still teleport.";

        /// <summary>This avatar was seated by <c>llSitOnLink</c> and has not stood since. Set when the avatar is seated that way, cleared by every stand and by leaving the region.</summary>
        private volatile bool m_seatedByScript;

        /// <summary>The avatar has been told, in this seating, that the seat holds it.</summary>
        private volatile bool m_seatHoldTold;

        /// <summary>The mark the crossing message carried, or that a cancelled ride left for its own late arrival: applied when the region seats the arriving avatar again (<see cref="ContinueSitAsRootAgent"/>). Every update of the avatar replaces it.</summary>
        private bool m_arrivingSeatedByScript;

        /// <summary>Whether this avatar was seated by a script and is still on that seat (<c>llSitOnLink</c>).</summary>
        public bool SeatedByScript
        {
            get { return m_seatedByScript; }
        }

        private void ClearSeatMark()
        {
            m_seatedByScript = false;
            m_seatHoldTold = false;
        }

        /// <summary>
        /// The seat that holds this avatar against its own viewer's request to leave, or null. A seat holds an avatar when a script seated it there and the seat's prim does not allow standing
        /// (<c>SIT_FLAG_ALLOW_UNSIT</c> off); the flag is read when the avatar tries, so turning it on frees the avatar at once. The prim read is the sit target the avatar occupies.
        /// </summary>
        private SceneObjectPart HoldingSeat()
        {
            if (!m_seatedByScript)
                return null;

            SceneObjectPart seat = GetSitTargetPart();
            if (seat == null || m_posInfo.Parent == null || !seat.SitDenyUnsit)
                return null;

            return seat;
        }

        /// <summary>
        /// Whether a request of this avatar's own viewer to leave its seat (the stand-up control, a sit request on another target or object, the stand after "release keys") is refused because the seat holds it.
        /// Tells the avatar once per seating. A stand the region makes itself never asks: <c>llUnSit</c>, <c>llSitOnLink</c>, a teleport, a sign-off, the object leaving, an ejection or a ban call <see cref="StandUp(bool, bool)"/>.
        /// </summary>
        private bool SeatRefusesToLetGo()
        {
            if (HoldingSeat() == null)
                return false;

            if (!m_seatHoldTold)
            {
                m_seatHoldTold = true;
                m_controllingClient.SendAgentAlertMessage(SeatHoldsAlert, false);
            }

            return true;
        }

        /// <summary>
        /// The sit target a sit takes (ADR scripting/0008 points 5 and 6). The clicked prim's target if it is active and free, then every other active and free target in link order; a target this avatar occupies
        /// counts as free. For a <b>viewer's sit or a bot's</b> a target with <c>SIT_FLAG_SCRIPTED_ONLY</c> is skipped, and when none is left but a scripted-only target exists (free or taken) the sit is refused
        /// (<paramref name="refusedScriptedOnly"/>); with no scripted-only target the clicked prim is sat on as it always was, target or not. For <b>a script's sit</b> a scripted-only target counts and the answer is
        /// null when no target is free.
        /// </summary>
        private SceneObjectPart FindNextAvailableSitTarget(UUID targetID, bool byScript, out bool refusedScriptedOnly)
        {
            refusedScriptedOnly = false;
            SceneObjectPart targetPart = m_scene.GetSceneObjectPart(targetID);
            if (targetPart == null)
                return null;

            // The originally selected part first, then the rest in link order.
            SceneObjectPart[] partArray = targetPart.ParentGroup.GetParts().ToArray();
            Array.Sort(partArray, delegate (SceneObjectPart p1, SceneObjectPart p2)
            {
                int linkNum1 = p1 == targetPart ? -1 : p1.LinkNum;
                int linkNum2 = p2 == targetPart ? -1 : p2.LinkNum;
                return linkNum1 - linkNum2;
            });

            bool scriptedOnlyTarget = false;
            foreach (SceneObjectPart part in partArray)
            {
                SitTargetInfo sitInfo = part.ParentGroup.SitTargetForPart(part.UUID);
                if (!sitInfo.IsActive)
                    continue;

                if (!byScript && part.SitScriptedOnly)
                {
                    scriptedOnlyTarget = true;
                    continue;
                }

                if (!sitInfo.HasSitter || sitInfo.Sitter == this)
                    return part;
            }

            if (byScript)
                return null;

            if (scriptedOnlyTarget)
            {
                refusedScriptedOnly = true;
                return null;
            }

            // no explicit sit target found - use original target
            return targetPart;
        }

        private SceneObjectPart FindNextAvailableSitTarget(UUID targetID)
        {
            return FindNextAvailableSitTarget(targetID, false, out _);
        }

        /// <summary>
        /// The two refusals a viewer's sit request (and a bot's) meets before the avatar is touched: a seat that holds the avatar, and an object whose free targets are all scripted-only. True when the sit is refused,
        /// the avatar told.
        /// </summary>
        private bool SitRequestRefused(UUID targetID)
        {
            if (SeatRefusesToLetGo())
                return true;

            FindNextAvailableSitTarget(targetID, false, out bool refusedScriptedOnly);
            if (!refusedScriptedOnly)
                return false;

            m_controllingClient.SendAgentAlertMessage(ScriptedOnlyAlert, false);
            return true;
        }

        /// <summary>
        /// Seats this avatar for <c>llSitOnLink</c> (ADR scripting/0008 point 6, last step and "on success"). <paramref name="linkPart"/> is the prim the script named: its sit target if it is active and free, else
        /// every other active and free target of the object in link order; scripted-only targets count. Returns the prim sat on, or null when no target is free (nothing happens to the avatar then).
        /// On success the avatar stands from wherever it is (the ground, another object, or a seat that holds it: the avatar granted this script the permission too) and is seated as a viewer's request seats it: the
        /// target, the prim's sit animation, the camera and <c>changed(CHANGED_LINK)</c>. It is then marked as seated by a script until it stands. An avatar already on the chosen target stays and is marked.
        /// </summary>
        public SceneObjectPart SitByScript(SceneObjectPart linkPart)
        {
            if (linkPart == null || IsChildAgent)
                return null;

            SceneObjectPart seat;
            SitSeating seating;
            lock (m_scene.SyncRoot)
            {
                // The choice of the target, the stand and the seating are one step under the scene lock (two scripts racing for a target cannot both have it). What the viewers are sent is not: it follows the lock,
                // as it does for a viewer's sit. The stand itself sends under the lock, as every stand does. A viewer's stand or sit racing this seating, and a stand that is refused while the seat's object is crossing,
                // are windows of milliseconds that are not closed (ADR scripting/0008, known limits).
                seat = FindNextAvailableSitTarget(linkPart.UUID, true, out _);
                if (seat == null)
                    return null;

                if (m_posInfo.Parent == seat && GetSitTargetPart() == seat)
                {
                    m_seatedByScript = true;   // the same seating: what it was told stays told
                    return seat;
                }

                StandUp(false, true);

                m_nextSitAnimation = String.IsNullOrEmpty(seat.SitAnimation) ? "SIT" : seat.SitAnimation;
                m_requestedSitTargetID = seat.LocalId;
                m_requestedSitTargetUUID = seat.UUID;
                seating = SeatOnTarget(m_controllingClient, seat.UUID, true);   // marks the seating as a script's

                if (seating == null || m_posInfo.Parent != seat)
                    return null;
            }

            SendSeating(m_controllingClient, seating);
            return seat;
        }
    }
}
