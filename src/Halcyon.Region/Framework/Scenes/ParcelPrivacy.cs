using System;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// An avatar's privacy zone and what the sound rule needs of the parcel it is on (ADR 0049 point 1), one small immutable record, replaced whole when it changes: a reader takes one reference and needs no lock.
    /// </summary>
    public sealed class PrivacyRecord
    {
        /// <summary>The open zone: nothing hides the avatar and every avatar sound is allowed. What a region with no land, a child agent with no report and a position that is not a place are in.</summary>
        public static readonly PrivacyRecord Open = new PrivacyRecord(UUID.Zero, UUID.Zero, true, true, UUID.Zero);

        public PrivacyRecord(UUID zone, UUID parcel, bool anyAVSounds, bool groupAVSounds, UUID group)
        {
            Zone = zone;
            Parcel = parcel;
            AnyAVSounds = anyAVSounds;
            GroupAVSounds = groupAVSounds;
            Group = group;
        }

        /// <summary>The global id of the closed parcel the avatar is on below the line, or <see cref="UUID.Zero"/> (the open zone).</summary>
        public UUID Zone { get; }

        /// <summary>The global id of the parcel the avatar is on, at every height (the sound rule has no line).</summary>
        public UUID Parcel { get; }

        /// <summary>The parcel's "allow avatar sounds: everyone".</summary>
        public bool AnyAVSounds { get; }

        /// <summary>The parcel's "allow avatar sounds: group".</summary>
        public bool GroupAVSounds { get; }

        /// <summary>The parcel's group, for the group option (for group-owned land, the owning group).</summary>
        public UUID Group { get; }

        /// <summary>
        /// Whether two records say the same: the zone, its sound options and, when something is restricted, the parcel and its group (not what each was made from). A record of the open zone with every avatar sound
        /// allowed says nothing about its parcel: nothing downstream asks which open parcel an avatar is on, so a walk from one open parcel to another is no change. A neighbour needs to be told, and a viewer's view
        /// changes, only when this differs.
        /// </summary>
        public bool SameContent(PrivacyRecord other)
        {
            if (ReferenceEquals(this, other))
                return true;
            if (other == null)
                return false;
            if (Zone != other.Zone || AnyAVSounds != other.AnyAVSounds || GroupAVSounds != other.GroupAVSounds)
                return false;

            return IsUnrestricted || (Parcel == other.Parcel && Group == other.Group);
        }

        /// <summary>The open zone with every avatar sound allowed: what no field says.</summary>
        private bool IsUnrestricted
        {
            get { return Zone == UUID.Zero && AnyAVSounds && GroupAVSounds; }
        }

        /// <summary>The report a root region sends its neighbours (the <c>parcel_privacy</c> map of <c>AgentPosition</c>), or null when this is unrestricted: no field is the open zone with every avatar sound allowed.</summary>
        public ParcelPrivacyReport ToReport()
        {
            if (IsUnrestricted)
                return null;

            return new ParcelPrivacyReport { Zone = Zone, Parcel = Parcel, AnyAVSounds = AnyAVSounds, GroupAVSounds = GroupAVSounds, Group = Group };
        }

        /// <summary>The record a neighbour's report says; none is the open record.</summary>
        public static PrivacyRecord FromReport(ParcelPrivacyReport report)
        {
            return report == null ? Open : new PrivacyRecord(report.Zone, report.Parcel, report.AnyAVSounds, report.GroupAVSounds, report.Group);
        }

        // What the record was made from, so that a look at the same cell, side of the line and land costs nothing: see ScenePresence.RefreshPrivacy.
        internal int Epoch { get; init; }
        internal int CellX { get; init; }
        internal int CellY { get; init; }
        internal bool BelowLine { get; init; }
    }

    /// <summary>
    /// The one rule of ADR 0049: <b>two avatars see each other exactly when their privacy zones are equal.</b> A zone is the global id of an avatar's parcel when that parcel has "Avatars on other parcels can
    /// see and chat with avatars on this parcel" off and the avatar is below the line (the ground under the avatar and 50 m), and the open zone (<see cref="UUID.Zero"/>) otherwise. The rule is a pure
    /// comparison; the senders of the scene (<c>SceneView</c> and the broadcasts) and the chat ask it, and a guard test keeps every sender that tells a viewer about an avatar on its list.
    /// </summary>
    public static class ParcelPrivacy
    {
        /// <summary>Above the ground under an avatar by this many metres a closed parcel hides no one: Second Life's limit for hiding avatars, the height of the ban line of land that is not public.</summary>
        public const float LineHeight = 50f;

        /// <summary>The zone of a point: the parcel's global id when the parcel is closed and the point is below the line, else the open zone.</summary>
        public static UUID ZoneOf(ILandObject parcel, float z, float groundZ)
        {
            if (parcel == null || parcel.landData.SeeAVs || !(z < groundZ + LineHeight))
                return UUID.Zero;

            return parcel.landData.GlobalID;
        }

        /// <summary>The zone and the parcel's sound options of a point; no parcel is the open record.</summary>
        public static PrivacyRecord RecordOf(ILandObject parcel, float z, float groundZ)
        {
            if (parcel == null)
                return PrivacyRecord.Open;

            LandData land = parcel.landData;
            return new PrivacyRecord(ZoneOf(parcel, z, groundZ), land.GlobalID, land.AnyAVSounds, land.GroupAVSounds, land.GroupID);
        }

        /// <summary>
        /// The record of a position in a region: the parcel the position is in (the nearest one when it is off the region, as for an avatar a step over a border), the ground under it, and the line. A region with no
        /// land, or a position that is not a place, is the open record.
        /// </summary>
        public static PrivacyRecord RecordAt(Scene scene, Vector3 position)
        {
            if (!IsPlace(position))
                return PrivacyRecord.Open;

            Clamp(position, out float x, out float y);
            return RecordAt(scene, x, y, position.Z, GroundAt(scene, x, y), 0, CellOf(x), CellOf(y));
        }

        /// <summary>
        /// The zone of a position in a region, as <see cref="RecordAt(Scene, Vector3)"/> reads it and without making a record: the parcel the position is in, the ground under it, and the line. This is what a script's
        /// object has for a zone (ADR 0049 point 8): read at the call from the root's position, never kept, so nothing about it can be stale. A region with no land and a position that is not a place are open.
        /// </summary>
        public static UUID ZoneAt(Scene scene, Vector3 position)
        {
            if (!IsPlace(position))
                return UUID.Zero;

            ILandChannel land = scene?.LandChannel;
            if (land == null)
                return UUID.Zero;

            Clamp(position, out float x, out float y);
            ILandObject parcel;
            try
            {
                parcel = land.GetLandObject(x, y) ?? land.GetNearestLandObjectInRegion(x, y);
            }
            catch (Exception)
            {
                return UUID.Zero;   // a point that is not a place: no parcel, so no zone
            }

            return ZoneOf(parcel, position.Z, GroundAt(scene, x, y));
        }

        internal static PrivacyRecord RecordAt(Scene scene, float x, float y, float z, float groundZ, int epoch, int cellX, int cellY)
        {
            ILandObject parcel = null;
            ILandChannel land = scene?.LandChannel;
            if (land != null)
            {
                try
                {
                    parcel = land.GetLandObject(x, y) ?? land.GetNearestLandObjectInRegion(x, y);
                }
                catch (Exception)
                {
                    parcel = null;   // a point that is not a place: no parcel, so no zone
                }
            }

            PrivacyRecord record = RecordOf(parcel, z, groundZ);
            return new PrivacyRecord(record.Zone, record.Parcel, record.AnyAVSounds, record.GroupAVSounds, record.Group)
            {
                Epoch = epoch, CellX = cellX, CellY = cellY, BelowLine = z < groundZ + LineHeight,
            };
        }

        internal static bool IsPlace(Vector3 position)
        {
            return !(float.IsNaN(position.X) || float.IsNaN(position.Y) || float.IsNaN(position.Z) || float.IsInfinity(position.X) || float.IsInfinity(position.Y) || float.IsInfinity(position.Z));
        }

        /// <summary>The position forced into the region, as the nearest parcel and the ground there are asked of it.</summary>
        internal static void Clamp(Vector3 position, out float x, out float y)
        {
            x = Math.Min(Math.Max(position.X, 0f), 255.99f);
            y = Math.Min(Math.Max(position.Y, 0f), 255.99f);
        }

        internal static int CellOf(float coordinate)
        {
            return (int)(coordinate * 0.25f);   // a parcel is made of cells of 4 m
        }

        internal static float GroundAt(Scene scene, float x, float y)
        {
            return scene?.Heightmap == null ? 0f : scene.Heightmap.CalculateHeightAt(x, y);
        }

        /// <summary>Whether two zones see each other: they are equal.</summary>
        public static bool MaySee(UUID observerZone, UUID subjectZone)
        {
            return observerZone == subjectZone;
        }

        /// <summary>
        /// Whether the viewer of <paramref name="observer"/> may be told about <paramref name="subject"/>: their zones are equal, and an avatar always sees itself. One reference read on each side and one
        /// comparison, which is all a message about an avatar costs. A child agent's zone is the one its root region reported (none: open).
        /// </summary>
        public static bool MaySee(ScenePresence observer, ScenePresence subject)
        {
            if (ReferenceEquals(observer, subject) || observer.UUID == subject.UUID)
                return true;

            return observer.Privacy.Zone == subject.Privacy.Zone;
        }

        /// <summary>
        /// Whether the viewer of <paramref name="observer"/> may be told about an object: always, unless it is an attachment, which takes its wearer's zone (a HUD is the wearer's alone, as it always was).
        /// Objects are never hidden: the option is about avatars.
        /// </summary>
        public static bool MaySeeAttachment(ScenePresence observer, SceneObjectGroup group)
        {
            if (group == null || !group.IsAttachment)
                return true;

            UUID wearerId = group.AttachedAvatar;
            if (observer.UUID == wearerId)
                return true;

            ScenePresence wearer = observer.Scene.GetScenePresence(wearerId);
            return wearer == null || MaySee(observer, wearer);   // a wearer who is gone is not a zone
        }

        // ---- the sound rule (ADR 0049 point 7): see AvatarSound

        /// <summary>The rule for the sounds of an avatar (a gesture, a sound from inventory): who may hear them. None when there is no speaker.</summary>
        public static AvatarSound SoundOf(Scene scene, ScenePresence speaker)
        {
            return speaker == null ? null : new AvatarSound(scene, speaker);
        }

        /// <summary>
        /// The rule for the sounds of a prim: whether they are avatar sounds at all (<paramref name="isAvatarSound"/>: the prim is part of an attachment, a HUD included, and the wearer is the speaker) and, if
        /// so, the rule. An attachment whose wearer is not in the region has no speaker: it is an avatar sound with no rule, which the caller drops (<c>null</c> with <paramref name="isAvatarSound"/> true). A prim that is not worn is an
        /// object, and its sounds are never affected.
        /// </summary>
        public static AvatarSound SoundOfPart(Scene scene, SceneObjectPart part, out bool isAvatarSound)
        {
            SceneObjectGroup group = part?.ParentGroup;
            isAvatarSound = group != null && group.IsAttachment;
            if (!isAvatarSound)
                return null;

            AvatarSound rule = SoundOf(scene, scene.GetScenePresence(group.AttachedAvatar));
            if (rule != null && group.IsAttachedHUD)
                rule.WearerOnly = true;   // a HUD's sounds reach only its wearer, a triggered one as much as a played one
            return rule;
        }

        /// <summary>Whether the listener hears the sounds of the wearer's attachments: the rule for one listener, which the scene asks when it decides what an object update carries.</summary>
        public static bool MayHear(ScenePresence listener, ScenePresence wearer)
        {
            return new AvatarSound(listener.Scene, wearer).MayHear(listener);
        }

        /// <summary>
        /// Whether the viewer is sent the prim of an attachment <b>without</b> its looping sound: the viewer's avatar may not hear the wearer (<see cref="AvatarSound"/>). A viewer that is no presence here (a tool), a
        /// wearer who is gone and an object that is not worn are as before: the sound is sent. What the viewer was last sent is remembered for each wearer (<see cref="ScenePresence"/>), so that the scene sends the
        /// attachments again, with or without the sound, at the moment the viewer's hearing of the wearer changes (<c>Scene.ReconcileAvatarSounds</c>).
        /// </summary>
        public static bool WithholdsAttachmentSound(SceneObjectGroup group, IClientAPI observer)
        {
            if (group == null || !group.IsAttachment)
                return false;

            Scene scene = group.Scene;
            ScenePresence viewer = scene?.GetScenePresence(observer.AgentId);
            ScenePresence wearer = scene?.GetScenePresence(group.AttachedAvatar);
            if (viewer == null || wearer == null)
                return false;

            bool withheld = !MayHear(viewer, wearer);
            viewer.NoteSoundWithheld(wearer.UUID, withheld);
            return withheld;
        }

        /// <summary>As <see cref="MaySeeAttachment(ScenePresence, SceneObjectGroup)"/>, for a viewer known only by its client.</summary>
        public static bool MaySeeAttachment(SceneObjectGroup group, IClientAPI observer)
        {
            if (group == null || !group.IsAttachment)
                return true;

            UUID wearerId = group.AttachedAvatar;
            if (observer.AgentId == wearerId)
                return true;

            Scene scene = group.Scene;
            ScenePresence viewer = scene?.GetScenePresence(observer.AgentId);
            ScenePresence wearer = scene?.GetScenePresence(wearerId);
            return viewer == null || wearer == null || MaySee(viewer, wearer);   // a viewer that is no presence here (a tool) or a wearer who is gone: as before
        }
    }
}
