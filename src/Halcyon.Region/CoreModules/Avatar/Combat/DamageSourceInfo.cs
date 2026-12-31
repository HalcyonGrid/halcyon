// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.Combat
{
    /// <summary>
    /// What <c>llDetectedKey</c> and its kin answer about the source of a damage event (ADR scripting/0010 point 5): taken from the source prim when the event is made, because the prim may be gone when the event is applied (a
    /// damage prim dies with its first hit). Nothing here changes after it is made.
    /// </summary>
    public sealed class DamageSourceInfo
    {
        private const int Active = 2, Passive = 4, Scripted = 8;

        public UUID Key;
        public string Name = string.Empty;
        public UUID Owner;
        public UUID Group;
        public UUID Rezzer;
        public Vector3 Position;
        public Quaternion Rotation = Quaternion.Identity;
        public Vector3 Velocity;
        public int DetectedType;
        public int LinkNumber;

        /// <summary>The key of the root prim of the source's object (the prim's own when it has no object); zero when it is not known.</summary>
        public UUID ObjectRoot;

        /// <summary>The avatar the source's object is worn by; zero when it is not an attachment.</summary>
        public UUID Wearer;

        /// <summary>The source as a prim describes it: the prim's own key and name, its owner and group, the position and rotation of its object (an attachment's is its wearer's), the object's speed and what kind of object it is.</summary>
        public static DamageSourceInfo FromPart(SceneObjectPart part)
        {
            if (part == null)
                return null;

            SceneObjectGroup group = part.ParentGroup;
            SceneObjectPart root = group?.RootPart ?? part;
            Vector3 velocity = root.Velocity;
            bool scripted = group != null && group.IsScripted;

            return new DamageSourceInfo
            {
                Key = part.UUID,
                Name = part.Name,
                Owner = part.OwnerID,
                Group = part.GroupID,
                Rezzer = group == null ? UUID.Zero : group.RezzerId,
                Position = root.GetWorldPosition(),
                Rotation = root.GetWorldRotation(),
                Velocity = velocity,
                DetectedType = scripted ? Active | Scripted : (velocity == Vector3.Zero ? Passive : Active),
                LinkNumber = part.LinkNum,
                ObjectRoot = root.UUID,
                Wearer = group != null && group.IsAttachment ? group.AttachedAvatar : UUID.Zero,
            };
        }
    }
}
