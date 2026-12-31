using System.Collections.Generic;
using System.Threading;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>What the scene's sweep does for a presence that crossed, teleported, came back or was taken over (<see cref="ScenePresence.SettlePrivacy"/>).</summary>
    internal enum PrivacySettling
    {
        /// <summary>Nothing: the presence is where it was.</summary>
        None,

        /// <summary>What is drawn and may not be seen is killed; what may be seen and is not drawn is shown by the arrival, or once the zone is known.</summary>
        HideOnly,

        /// <summary>As <see cref="HideOnly"/>, and what may be seen and is not drawn is shown.</summary>
        Whole,
    }

    /// <summary>The privacy zone of an avatar (ADR 0049 point 1): see <see cref="PrivacyRecord"/> and <see cref="ParcelPrivacy"/>.</summary>
    public partial class ScenePresence
    {
        private volatile PrivacyRecord m_privacy;
        private volatile PrivacyRecord m_reportedPrivacy;

        // What the other viewers were last told this presence's zone was (ADR 0049 point 4): the record the scene's last sweep applied. The sweep compares it with the record now and shows or hides this presence
        // for each viewer whose view changes. Written by the sweep (under the scene's privacy lock) and by the first look at a root.
        private PrivacyRecord m_appliedPrivacy;
        private bool m_appliedAsRoot;

        /// <summary>
        /// The zone record as it was last looked at, one reference and no lock. A root's is made from its position by <see cref="RefreshPrivacy"/>, which the presence's frame runs, which runs before any send
        /// of the avatar's own position and when it becomes a root, and which the first read runs when there is none; a child agent's is what its root region reported (none: the open zone).
        /// </summary>
        public PrivacyRecord Privacy
        {
            get
            {
                if (m_isChildAgent)
                    return m_reportedPrivacy ?? PrivacyRecord.Open;

                return m_privacy ?? RefreshPrivacy();
            }
        }

        /// <summary>
        /// Looks at the avatar's position, the parcel under it and the line again, and returns the record. The position is the avatar's own, never its camera's, and a seated avatar's is its seat's world position.
        /// The look is the position's cell (4 m), the side of the line and the land's epoch against those of the record: only when one differs is the parcel looked up and a new record made, so a frame in which the
        /// avatar did not leave its cell costs a position read, a ground height and three comparisons. <b>When the record's content changed</b> (the zone, the parcel, its sound options or its group) the scene applies
        /// it at once: the viewers that may no longer see the avatar are sent a kill and the ones that may now are shown it, before the update that revealed the change is sent (ADR 0049 point 4,
        /// <see cref="Scene.ApplyPrivacyChanges"/>), and the neighbours are told.
        /// </summary>
        public PrivacyRecord RefreshPrivacy()
        {
            PrivacyRecord record = RefreshPrivacyQuietly(out bool changed);
            if (changed)
                m_scene.ApplyPrivacyChanges();
            return record;
        }

        /// <summary>The look of <see cref="RefreshPrivacy"/> without applying a change: the scene's land hook looks at every root first and applies all the changes together.</summary>
        internal PrivacyRecord RefreshPrivacyQuietly()
        {
            return RefreshPrivacyQuietly(out _);
        }

        private PrivacyRecord RefreshPrivacyQuietly(out bool changed)
        {
            changed = false;
            if (m_isChildAgent)
                return m_reportedPrivacy ?? PrivacyRecord.Open;

            // Another thread (the physics step asks for terse updates) may be looking at the same time: a look that started from an older position must not replace a newer one, so the record is only replaced
            // when it is still the one this look started from, and a look that lost starts again from the position as it is.
            while (true)
            {
                PrivacyRecord current = m_privacy;
                Vector3 position = AbsolutePosition;
                if (!ParcelPrivacy.IsPlace(position))
                    return current ?? PrivacyRecord.Open;   // not a place: the last look stands

                Scene scene = m_scene;
                int epoch = scene.LandEpoch;   // read before the look: a change after it makes the next look new
                ParcelPrivacy.Clamp(position, out float x, out float y);
                int cellX = ParcelPrivacy.CellOf(x), cellY = ParcelPrivacy.CellOf(y);
                float ground = ParcelPrivacy.GroundAt(scene, x, y);
                bool below = position.Z < ground + ParcelPrivacy.LineHeight;

                if (current != null && current.Epoch == epoch && current.CellX == cellX && current.CellY == cellY && current.BelowLine == below)
                    return current;

                PrivacyRecord fresh = ParcelPrivacy.RecordAt(scene, x, y, position.Z, ground, epoch, cellX, cellY);
                if (Interlocked.CompareExchange(ref m_privacy, fresh, current) == current)
                {
                    if (current == null)
                    {
                        // the first look at a root: what the other viewers will be shown is made from this record, so there is nothing to change for them yet
                        m_appliedPrivacy = fresh;
                        m_appliedAsRoot = true;
                    }
                    else if (!current.SameContent(fresh))
                    {
                        changed = true;
                    }
                    return fresh;
                }
            }
        }

        /// <summary>
        /// For the scene's sweep (under its privacy lock): the record the viewers were last told about this presence and the one it has now, and whether the two differ in content. A root that was never looked at, a
        /// presence whose part changed (a child that became a root, or the reverse) and a first sight have nothing to compare: they are taken as they are. A child agent that was never reported is open.
        /// </summary>
        internal bool TakePrivacyChange(out PrivacyRecord was, out PrivacyRecord now)
        {
            bool child = m_isChildAgent;
            now = child ? (m_reportedPrivacy ?? PrivacyRecord.Open) : m_privacy;
            if (now == null)
            {
                was = null;
                return false;   // a root nobody looked at yet
            }

            PrivacyRecord applied = m_appliedPrivacy;
            if (applied != null && m_appliedAsRoot == child)
                applied = null;   // it was the other kind of presence: nothing was told about this one
            if (applied == null)
                applied = child ? PrivacyRecord.Open : now;

            was = applied;
            m_appliedPrivacy = now;
            m_appliedAsRoot = !child;
            return !was.SameContent(now);
        }

        // What a change of region leaves to do for the sweep (a PrivacySettling), kept while the presence is in transit.
        private int m_privacySettling;
        // This presence was a root here, left, and the region entered has not said its zone yet: it is taken as open (ADR 0049 point 1), and nobody is shown to its viewer on the strength of that.
        private volatile bool m_awaitingReport;
        // This presence became a root here and its neighbours are not told yet; the zone they hold for it is the one its last region reported, or unknown (null).
        private bool m_becameRoot;
        private PrivacyRecord m_neighboursHold;

        /// <summary>
        /// Brings what the viewers have drawn in line with the zones after this presence changed its kind or its region (ADR 0049 points 4 and 6): at the end of every transit out of the region, whatever came of it, at an
        /// arrival, at a hold and at its takeover. Its viewer is sent the kill of the avatars it has from this region and may not see now, and the viewers that have it drawn and may not see it are sent its own. What may
        /// be seen and is drawn is left alone.
        /// </summary>
        /// <param name="arriving">The arrival itself shows the scene to the viewer and the avatar to the others: only the kills are to do.</param>
        internal void SettlePrivacy(bool arriving = false)
        {
            if (m_closed)
                return;

            if (m_isChildAgent)
                m_awaitingReport = m_reportedPrivacy == null;
            else
            {
                m_awaitingReport = false;
                m_reportedPrivacy = null;   // a crossing that came to nothing: a report of the region it was for is not this root's
            }
            RefreshPrivacyQuietly();
            AskToSettle(arriving || m_awaitingReport ? PrivacySettling.HideOnly : PrivacySettling.Whole);
        }

        private void AskToSettle(PrivacySettling what)
        {
            int asked = Volatile.Read(ref m_privacySettling);
            while (asked < (int)what)
            {
                int found = Interlocked.CompareExchange(ref m_privacySettling, (int)what, asked);
                if (found == asked)
                    break;
                asked = found;
            }
            m_scene.ApplyPrivacyChanges();
        }

        /// <summary>
        /// For the scene's sweep (under its privacy lock): what there is to settle, taken once; none while the presence is in transit, whose end asks again. <paramref name="tellNeighbours"/> says that this new root's
        /// neighbours hold another zone for it than <paramref name="now"/>, or an unknown one. Two open zones say nothing: a neighbour that is told nothing takes the avatar as open.
        /// </summary>
        internal PrivacySettling TakePrivacySettling(PrivacyRecord now, out bool tellNeighbours)
        {
            tellNeighbours = false;
            if (Volatile.Read(ref m_privacySettling) == 0 || IsInTransit)
                return PrivacySettling.None;

            PrivacySettling settling = (PrivacySettling)Interlocked.Exchange(ref m_privacySettling, 0);
            if (m_becameRoot && !m_isChildAgent)
            {
                m_becameRoot = false;
                tellNeighbours = m_neighboursHold == null || !m_neighboursHold.SameContent(PrivacyRecord.Open) || (now != null && !now.SameContent(PrivacyRecord.Open));
            }
            return settling;
        }

        /// <summary>This presence was just made a root: what its last region reported is over, and its neighbours are to be told when it settles. A root made again by a crossing that failed does not know what they were told.</summary>
        private void NoteBecameRoot()
        {
            m_neighboursHold = IsInTransit ? null : m_reportedPrivacy ?? PrivacyRecord.Open;
            m_reportedPrivacy = null;
            m_awaitingReport = false;
            m_becameRoot = true;
        }

        // The wearers whose looping sounds this viewer was last sent withheld (ADR 0049 point 7): set when an attachment of the wearer was sent to the viewer without its sound, or its attached sound message was not
        // sent to it, and cleared when one is sent with its sound. The scene compares it with what the viewer may hear now and sends the wearer's looping attachments again when the two differ.
        private readonly HashSet<UUID> m_soundWithheldOf = new HashSet<UUID>();

        /// <summary>Remembers that the viewer of this presence is (or is no longer) being sent the looping sounds of the wearer's attachments withheld.</summary>
        internal void NoteSoundWithheld(UUID wearer, bool withheld)
        {
            lock (m_soundWithheldOf)
            {
                if (withheld)
                    m_soundWithheldOf.Add(wearer);
                else
                    m_soundWithheldOf.Remove(wearer);
            }
        }

        /// <summary>Whether the viewer of this presence was last sent the wearer's looping sounds withheld.</summary>
        internal bool SoundWithheldOf(UUID wearer)
        {
            lock (m_soundWithheldOf)
                return m_soundWithheldOf.Contains(wearer);
        }

        /// <summary>Forgets the wearers that left the region: nothing is sent for them again.</summary>
        internal void ForgetSoundWithheldOfWearersThatLeft()
        {
            lock (m_soundWithheldOf)
            {
                if (m_soundWithheldOf.Count > 0)
                    m_soundWithheldOf.RemoveWhere(wearer => m_scene.GetScenePresence(wearer) == null);
            }
        }

        /// <summary>
        /// A child agent's zone, as its root region reported it (ADR 0049 point 6). A reported closed zone is a parcel of another region, so it equals no zone here. The first report after the avatar left this region settles
        /// what it left open; one that comes while this region still has the avatar in transit is kept, and applied when the transit ends (<see cref="SettlePrivacy"/>).
        /// </summary>
        internal void ReportPrivacy(PrivacyRecord reported)
        {
            PrivacyRecord was = m_reportedPrivacy ?? PrivacyRecord.Open;
            m_reportedPrivacy = reported;
            if (!m_isChildAgent)
                return;

            if (m_awaitingReport)
            {
                m_awaitingReport = false;
                AskToSettle(PrivacySettling.Whole);
            }
            else if (!was.SameContent(reported))
                m_scene.ApplyPrivacyChanges();   // the viewer's zone changed: what this region shows it changes at once
        }

        /// <summary>
        /// A report for a presence that is still a root here. The region entered holds a rider from the moment it accepts the crossing, before this region has read its answer and made the avatar a child, so its report may
        /// be the first to come: it is kept for the child the presence is about to be. From any other region it is an old one and is dropped.
        /// </summary>
        internal void ReportPrivacyAheadOfTheHandOff(PrivacyRecord reported, ulong sender)
        {
            if (m_scene.AvatarIsInTransitTo(UUID, sender))
                m_reportedPrivacy = reported;
        }
    }
}
