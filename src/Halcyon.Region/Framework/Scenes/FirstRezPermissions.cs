/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>A part's five permission masks.</summary>
    public struct PartPermissionMasks
    {
        public uint Base;
        public uint Owner;
        public uint Group;
        public uint Everyone;
        public uint Next;
    }

    /// <summary>
    /// The first rez after a transfer (ADR inventory/0002 point 12): when the object asset still names another owner, the
    /// parts get the permissions the recipient's item shows. A transfer already reduced the item (base to base and next,
    /// current to current and next), so the item's masks are what the recipient was given; the item's next-owner mask is
    /// the recipient's own choice for whoever they pass the object on to, and does not cut their own copy.
    ///
    /// Every step intersects with what the part has, except the slam, which sets the next-owner and everyone masks from the
    /// item as it always has (the viewer asked for it when the item's permissions were edited) and is then cut like the
    /// rest; so no base or owner permission is ever raised, and everyone is raised only by the slam, to what the item says.
    /// The next-owner mask is never cut by the item and is raised only by the slam (the recipient's own choice, limited by the
    /// item's base when they made it); for an object of a coalesced item it is intersected, never replaced.
    /// </summary>
    public static class FirstRezPermissions
    {
        private const uint Export = (uint)PermissionMask.Export;
        private const uint InventoryItemSlamBit = 0x00000008;   // ScenePermBits.SLAM

        /// <summary>
        /// Whether the first rez applies the slam: the bit is in the item's current permissions, or (for one object of a
        /// coalesced item) in the object's own stored block. The viewer's edit sets it on the item, never in the block.
        /// </summary>
        public static bool IsSlammed(uint itemCurrent, uint blockCurrent)
        {
            return (itemCurrent & InventoryItemSlamBit) != 0 || (blockCurrent & InventoryItemSlamBit) != 0;
        }

        /// <param name="part">The part's masks as stored in the asset.</param>
        /// <param name="itemBase">The item's base permissions (for a coalesced object, the item's and the object's own stored block, intersected).</param>
        /// <param name="itemCurrent">The item's current (owner) permissions, likewise; the slam bit in it is not a permission.</param>
        /// <param name="slam">Whether the item's slam bit is set: its everyone and next-owner masks replace the part's.</param>
        /// <param name="itemEveryone">The item's everyone mask, used when <paramref name="slam"/>.</param>
        /// <param name="itemNext">The item's next-owner mask, used when <paramref name="slam"/>.</param>
        /// <param name="coalesced">The part is in one object of a coalesced item: its own next-owner (and, under a slam, everyone) mask is intersected with the item's, never replaced, and also cut without a slam.</param>
        public static PartPermissionMasks Apply(PartPermissionMasks part, uint itemBase, uint itemCurrent, bool slam, uint itemEveryone, uint itemNext, bool coalesced = false)
        {
            PartPermissionMasks result = part;

            if (slam)
            {
                // As before the change: the item's everyone and next-owner masks replace the part's, and group is cleared.
                // For one object of a coalesced item the object's own stored masks are intersected with the item's instead:
                // they were set when it was taken and a give does not reduce them, so an edit of the item can narrow them,
                // never widen them.
                result.Everyone = coalesced ? part.Everyone & itemEveryone : itemEveryone;
                result.Next = coalesced ? part.Next & itemNext : itemNext;
                result.Group = 0;
            }
            else if (coalesced)
            {
                // Without a slam the item still shows its next-owner mask; each object gets no more than that.
                result.Next &= itemNext;
            }

            // The export bit keeps the rule the rez always had: kept where the part's everyone mask has it, cleared elsewhere.
            uint export = result.Everyone & Export;
            // The base is also cut by the item's current mask: a copy bought or taken from someone else's object folds the contents'
            // next-owner restrictions into current but not into base (GetNewItemPermissions), and an owner-mask edit is capped by the base.
            // Cutting here only narrows, and also covers the items already stored; changing GetNewItemPermissions would not.
            uint baseCut = (itemBase & itemCurrent & ~Export) | export;
            uint currentCut = (itemCurrent & ~Export) | export;

            result.Base &= baseCut;
            result.Owner &= currentCut;
            result.Everyone &= currentCut;

            return result;
        }
    }
}
