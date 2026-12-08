// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System.Text;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// What a script's transfer of an object (<c>llTransferOwnership</c>, brief 123 item B3, SECURITY) knows about the object at one moment: who owns it, what it and everything in it may be done with, whether
    /// it is still a plain object of the world, and its layout. The transfer reads the recipient's inventory, serialises the object and writes an asset, all slow and none of it under a lock, so it takes the fence
    /// before the slow part and again after, and goes on only if the object was allowed to be given at both moments and is the same object at both. The layout is the list of the object's prims with each prim's
    /// inventory serial; a serial only ever rises, so an item added and removed again in between is seen too, and what was serialised is known to be what the first fence described.
    /// </summary>
    internal sealed class TransferFence
    {
        public UUID Owner { get; private set; }
        public UUID Group { get; private set; }
        public uint Effective { get; private set; }
        public bool IsDeleted { get; private set; }
        public bool IsAttachment { get; private set; }
        public bool InTransit { get; private set; }
        private string m_layout;

        public static TransferFence Of(SceneObjectGroup group)
        {
            SceneObjectPart root = group.RootPart;
            StringBuilder layout = new StringBuilder();
            foreach (SceneObjectPart part in group.GetParts())
                layout.Append(part.UUID).Append(':').Append(((SceneObjectPartInventory)part.Inventory).Serial).Append(';');

            return new TransferFence
            {
                Owner = root.OwnerID,
                Group = root.GroupID,
                Effective = group.GetEffectivePermissions(true),
                IsDeleted = group.IsDeleted,
                IsAttachment = group.IsAttachment,
                InTransit = group.InTransit,
                m_layout = layout.ToString(),
            };
        }

        /// <summary>The object is a plain object of an avatar's, in the world, that may be transferred (and copied, for a copy) with everything it holds. Whether it is hidden is a separate question: a take hides it itself.</summary>
        public bool Allows(bool copy)
        {
            if (Owner == UUID.Zero || Owner == Group || IsAttachment || InTransit)
                return false;
            if ((Effective & (uint)PermissionMask.Transfer) == 0)
                return false;
            return !copy || (Effective & (uint)PermissionMask.Copy) != 0;
        }

        /// <summary>The same owner, the same permissions and the same prims with the same contents as when <paramref name="earlier"/> was taken.</summary>
        public bool SameObjectAs(TransferFence earlier)
        {
            return Owner == earlier.Owner && Effective == earlier.Effective && m_layout == earlier.m_layout;
        }
    }
}
