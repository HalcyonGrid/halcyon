// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using Halcyon.Physics;
using Halcyon.Physics.Manager;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.Combat
{
    /// <summary>
    /// What a collision does to damage and to the rez flags (handoff brief 123 item B6 stage 4, ADR scripting/0010 point 9 and Amendments A1, A3, A4 and A8). <see cref="Intercept"/> is called on the physics thread for
    /// every collision update of a prim: it only reads, and hands what it decided to the damage module's inbox; the region's frame delivers the damage and deletes the object (deleting never happens on the physics
    /// thread). A touch that can deliver damage is claimed by the prim's object, once, and the prim's scripts do not hear it.
    /// </summary>
    public static class CollisionRules
    {
        /// <summary>
        /// Looks at one collision update of <paramref name="part"/>. True when the update is a damage delivery that was claimed (the caller drops the script event for it): the touch begins a collision of a prim with
        /// damage and something that can take it. An object that dies on a collision, and a touch that delivers nothing, are not claimed (the touch is an ordinary collision).
        /// </summary>
        internal static bool Intercept(SceneObjectPart part, CollisionEventUpdate update)
        {
            SceneObjectGroup group = part.ParentGroup;
            Scene scene = group?.Scene;
            DamageModule module = scene?.Damage;
            if (module == null || group.IsDeleted)
                return false;

            // The prims that care: one with damage, and any prim of an object that dies on a collision (the flag is the root's).
            bool deals = part.Damage != 0f && !part.DamageIsBarred;
            bool dies = group.RootPart != null && group.RootPart.DieOnCollide;
            if (!deals && !dies)
                return false;

            ScenePresence avatar = null;
            SceneObjectPart other = null;
            switch (update.Type)
            {
                case CollisionEventUpdateType.CharacterCollisionBegan:
                    avatar = scene.GetScenePresence(update.OtherColliderLocalId);
                    if (avatar == null)
                        return false;
                    break;

                case CollisionEventUpdateType.CollisionBegan:
                    other = scene.GetSceneObjectPart(update.OtherColliderLocalId);
                    if (other == null && update.OtherColliderUUID != UUID.Zero)
                        other = scene.GetSceneObjectPart(update.OtherColliderUUID);
                    if (other == null || ReferenceEquals(other.ParentGroup, group))
                        return false;
                    break;

                case CollisionEventUpdateType.LandCollisionBegan:
                    break;

                default:
                    return false;
            }

            // A touch the rez flags say is no collision is neither damage nor a death (its event is dropped where the scripts hear it)
            if ((avatar != null && KeepsApart(part, avatar)) || (other != null && KeepsApart(part, other)))
                return false;

            // The touch can deliver: the object claims its one delivery (the first touch that can take damage, not the first touch: a plain object touched before an avatar in the same frame is only a collision, A8), the
            // frame delivers it and deletes the object, and the prim's scripts hear nothing of it. A later touch of an object that is on its way out is not heard either.
            // The ban list is not asked here: this runs on the physics thread, which only reads, and the list may take a call to the user service. The frame asks it before it delivers and gives the claim back (review of the damage build, L4).
            bool takes = deals && ((avatar != null && CanHit(scene, part, avatar, checkBans: false)) || (other != null && CanHit(scene, part, other, checkBans: false)));
            if (takes && group.TryClaimDamageDelivery())
                module.PostCollision(part, avatar, avatar == null ? other : null);

            // An object that dies on a collision dies at its first touch of any kind, whether or not it delivered anything; the frame deletes it
            if (dies)
                module.PostDeletion(group);

            return takes;
        }

        /// <summary>
        /// Whether a prim with damage may hurt an avatar by touching it now (ADR scripting/0010 points 6 and 9 and Amendments A1 and A4): the prim is a body that delivers (not phantom, not volume detect, not an attachment,
        /// whose owner is not invulnerable), the avatar is a root avatar damage can reach that is on its feet (a seated avatar has no body: its seat takes the hit), damage is on where it stands and no ban stops it
        /// (unless <paramref name="checkBans"/> is false, which the physics thread says: it does not ask the ban list). The region's frame asks it again, with the ban list, before it delivers.
        /// </summary>
        internal static bool CanHit(Scene scene, SceneObjectPart source, ScenePresence avatar, bool checkBans = true)
        {
            if (!IsDeliveringBody(scene, source) || avatar == null || avatar.IsChildAgent || !avatar.CanBeDamaged || avatar.IsInvulnerable || avatar.IsInTransit)
                return false;

            if (avatar.GetSitTargetPart() != null)
                return false;

            Vector3 where = avatar.AbsolutePosition;
            return DamageRules.IsOnAt(scene, where) && (!checkBans || !DamageRules.BansStopDamage(scene, avatar.UUID, where, source.OwnerID));
        }

        /// <summary>
        /// Whether a prim with damage may hurt an object by touching it now (ADR scripting/0010 point 6 and Amendment A1): the object has a handler for <c>on_damage</c> or <c>final_damage</c>, or avatars sit on it
        /// (the hit is the object's, and its riders take none of it), damage is on at its root and no ban of the source's owner there stops it. A plain object, and the object's own prims, take nothing.
        /// </summary>
        internal static bool CanHit(Scene scene, SceneObjectPart source, SceneObjectPart target, bool checkBans = true)
        {
            SceneObjectGroup group = target?.ParentGroup;
            if (!IsDeliveringBody(scene, source) || group == null || group.IsDeleted || group.RootPart == null || group.IsAttachment || ReferenceEquals(group, source.ParentGroup))
                return false;

            if ((group.GroupScriptEvents & (ScriptEvents.on_damage | ScriptEvents.final_damage)) == 0 && !group.HasSittingAvatars)
                return false;

            Vector3 where = group.RootPart.GetWorldPosition();
            return DamageRules.IsOnAt(scene, where) && (!checkBans || !DamageRules.BansStopDamage(scene, UUID.Zero, where, source.OwnerID));
        }

        private static bool IsDeliveringBody(Scene scene, SceneObjectPart source)
        {
            SceneObjectGroup group = source?.ParentGroup;
            if (group == null || group.IsDeleted || group.IsAttachment || source.Damage == 0f || source.DamageIsBarred)
                return false;

            if (source.IsPhantom || source.VolumeDetectActive || (group.RootPart != null && (group.RootPart.IsPhantom || group.RootPart.VolumeDetectActive)))
                return false;

            return !DamageRules.OwnerIsInvulnerable(scene, source.OwnerID);
        }

        /// <summary>
        /// Whether the rez flags keep two objects from colliding (the bodies still collide; it is the collision events and the damage that are not): either one's root says <c>NO_COLLIDE_FAMILY</c> and the other was
        /// rezzed by the same rezzer, or is the rezzer. Nothing for an object and itself.
        /// </summary>
        internal static bool KeepsApart(SceneObjectPart a, SceneObjectPart b)
        {
            SceneObjectGroup ga = a?.ParentGroup, gb = b?.ParentGroup;
            if (ga == null || gb == null || ReferenceEquals(ga, gb) || ga.RootPart == null || gb.RootPart == null)
                return false;

            if (!ga.RootPart.NoCollideFamily && !gb.RootPart.NoCollideFamily && !ga.RootPart.NoCollideOwner && !gb.RootPart.NoCollideOwner)
                return false;

            if (InTheFamilyOf(ga, gb) || InTheFamilyOf(gb, ga))
                return true;

            // an attachment hears for its wearer: a prim that may not collide with its owner does not collide with the owner's attachments either
            return (ga.IsAttachment && KeepsApartFromWearer(gb, ga)) || (gb.IsAttachment && KeepsApartFromWearer(ga, gb));
        }

        private static bool InTheFamilyOf(SceneObjectGroup flagged, SceneObjectGroup other)
        {
            if (!flagged.RootPart.NoCollideFamily)
                return false;

            UUID rezzer = flagged.RezzerId;
            return rezzer != UUID.Zero && (other.RezzerId == rezzer || other.UUID == rezzer || other.RootPart.UUID == rezzer);
        }

        private static bool KeepsApartFromWearer(SceneObjectGroup flagged, SceneObjectGroup attachment)
        {
            Scene scene = flagged.Scene;
            ScenePresence wearer = scene?.GetScenePresence(attachment.AttachedAvatar);
            return wearer != null && KeepsApart(flagged.RootPart, wearer);
        }

        /// <summary>
        /// Whether the rez flags keep a prim and an avatar from colliding: the prim's object says <c>NO_COLLIDE_OWNER</c> and the avatar is its owner, or says <c>NO_COLLIDE_FAMILY</c> and the avatar rezzed it.
        /// </summary>
        internal static bool KeepsApart(SceneObjectPart part, ScenePresence avatar)
        {
            SceneObjectGroup group = part?.ParentGroup;
            SceneObjectPart root = group?.RootPart;
            if (root == null || avatar == null)
                return false;

            if (root.NoCollideOwner && part.OwnerID == avatar.UUID)
                return true;

            return root.NoCollideFamily && group.RezzerId != UUID.Zero && group.RezzerId == avatar.UUID;
        }
    }
}
