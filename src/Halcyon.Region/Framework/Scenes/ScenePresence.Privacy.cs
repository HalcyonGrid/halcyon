using System.Collections.Generic;
using System.Threading;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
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

        /// <summary>A child agent's zone, as its root region reported it (ADR 0049 point 6): none is the open zone. A reported closed zone is a parcel of another region, so it equals no zone here.</summary>
        internal void ReportPrivacy(PrivacyRecord reported)
        {
            PrivacyRecord was = m_reportedPrivacy ?? PrivacyRecord.Open;
            m_reportedPrivacy = reported;
            if (m_isChildAgent && !was.SameContent(reported ?? PrivacyRecord.Open))
                m_scene.ApplyPrivacyChanges();   // the viewer's zone changed: what this region shows it changes at once
        }
    }
}
