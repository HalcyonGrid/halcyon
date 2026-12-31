using System.Collections.Generic;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The sound rule of ADR 0049 point 7, for one avatar sound: who is the speaker, and which listeners hear it. An avatar sound is a sound whose source is an avatar (a gesture, a sound played from inventory,
    /// the snapshot sound, and every sound of a prim of an attachment, a HUD included); a sound of an object that is not worn is an object sound and has no rule.
    /// <para>
    /// <b>A listener hears the speaker's sound only when it may see the speaker</b> (a hidden avatar's sounds are not delivered to the viewers it is hidden from: <see cref="ParcelPrivacy.MaySee(ScenePresence, ScenePresence)"/>),
    /// <b>and the parcel the speaker is on allows it, and the parcel the listener is on allows it.</b> A parcel allows a speaker when its "allow avatar sounds: everyone" is on, or its "group" is on, it has a group and the
    /// speaker is a member of it (any membership: the client's list of groups, as for the parcel's group access, never the active group). The speaker's parcel is Second Life's "allow sounds to be played by" and
    /// the listener's is Firestorm's "heard in the parcel"; requiring both is never weaker than either. No height line applies, and no person is exempt: the land owner's sounds are muted by "no one" like anyone's.
    /// A child agent listener is on the parcel its root region reports (none: a parcel that allows everyone).
    /// </para>
    /// <para>
    /// One instance is made for one sound. It reads the speaker's record once and the speaker's membership of a parcel's group at most once for each distinct group, whatever the number of listeners: a sound to 64
    /// listeners on four parcels asks four group questions at most, and none when every parcel allows everyone.
    /// </para>
    /// </summary>
    public sealed class AvatarSound
    {
        private readonly Scene m_scene;
        private readonly ScenePresence m_speaker;
        private readonly bool m_speakerParcelAllows;
        private Dictionary<UUID, bool> m_memberOf;

        internal AvatarSound(Scene scene, ScenePresence speaker)
        {
            m_scene = scene;
            m_speaker = speaker;
            m_speakerParcelAllows = Allows(speaker.Privacy);
        }

        /// <summary>Set for the sound of a HUD: only the wearer can hear it, whatever the parcels allow the others.</summary>
        internal bool WearerOnly { get; set; }

        /// <summary>The avatar whose sound it is.</summary>
        public ScenePresence Speaker
        {
            get { return m_speaker; }
        }

        /// <summary>Whether a parcel (the record of the avatar on it) allows the speaker's sounds.</summary>
        private bool Allows(PrivacyRecord parcel)
        {
            if (parcel.AnyAVSounds)
                return true;
            if (!parcel.GroupAVSounds || parcel.Group == UUID.Zero)
                return false;

            return IsMemberOf(parcel.Group);
        }

        private bool IsMemberOf(UUID group)
        {
            m_memberOf ??= new Dictionary<UUID, bool>(2);
            if (!m_memberOf.TryGetValue(group, out bool member))
            {
                member = m_scene.FastConfirmGroupMember(m_speaker, group);
                m_memberOf[group] = member;
            }
            return member;
        }

        /// <summary>Whether the listener hears the sound: it may see the speaker, and both parcels allow the speaker.</summary>
        public bool MayHear(ScenePresence listener)
        {
            if (!m_speakerParcelAllows)
                return false;
            if (WearerOnly && listener.UUID != m_speaker.UUID)
                return false;
            if (!ParcelPrivacy.MaySee(listener, m_speaker))
                return false;

            return Allows(listener.Privacy);
        }
    }
}
