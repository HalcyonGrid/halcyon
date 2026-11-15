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

using System.Collections.Generic;
using LibreMetaverse;
using OpenSim.Framework;

namespace OpenSim.Data
{
    /// <summary>
    /// The folders every account has: the one definition of the account skeleton (brief 27 item 2). A new account is
    /// made from it (<see cref="Create"/>), and a login adds any of <see cref="ViewerFolders"/> an older account lacks
    /// (<see cref="InventoryAccountMaintenance"/>). The viewer asks the server for these by type, and since Firestorm
    /// 6.6.16 can no longer create them itself (it has no UDP message for a new folder).
    /// </summary>
    public static class InventorySkeleton
    {
        public const string RootName = "My Inventory";

        /// <summary>The names and types of the folders directly under the root. Every type here is a singleton: an account has one.</summary>
        public readonly record struct SkeletonFolder(string Name, short Type);

        /// <summary>The 14 folders an account has had since the start, directly under the root.</summary>
        public static readonly IReadOnlyList<SkeletonFolder> OriginalFolders = new[]
        {
            new SkeletonFolder("Animations", (short)FolderType.Animation),
            new SkeletonFolder("Body Parts", (short)FolderType.BodyPart),
            new SkeletonFolder("Calling Cards", (short)FolderType.CallingCard),
            new SkeletonFolder("Clothing", (short)FolderType.Clothing),
            new SkeletonFolder("Gestures", (short)FolderType.Gesture),
            new SkeletonFolder("Landmarks", (short)FolderType.Landmark),
            new SkeletonFolder("Lost And Found", (short)FolderType.LostAndFound),
            new SkeletonFolder("Notecards", (short)FolderType.Notecard),
            new SkeletonFolder("Objects", (short)FolderType.Object),
            new SkeletonFolder("Photo Album", (short)FolderType.Snapshot),
            new SkeletonFolder("Scripts", (short)FolderType.LSLText),
            new SkeletonFolder("Sounds", (short)FolderType.Sound),
            new SkeletonFolder("Textures", (short)FolderType.Texture),
            new SkeletonFolder("Trash", (short)FolderType.Trash),
        };

        /// <summary>
        /// The six the viewer creates when it does not find them (LLInventoryModel::createCommonSystemCategories), with
        /// the names it uses. Older viewers sent a CreateInventoryFolder message; Firestorm 6.6.16 and later cannot,
        /// so the server creates them.
        /// </summary>
        public static readonly IReadOnlyList<SkeletonFolder> ViewerFolders = new[]
        {
            new SkeletonFolder("Favorites", (short)FolderType.Favorites),
            new SkeletonFolder("Current Outfit", (short)FolderType.CurrentOutfit),
            new SkeletonFolder("My Outfits", (short)FolderType.MyOutfits),
            new SkeletonFolder("Received Items", (short)FolderType.Inbox),
            new SkeletonFolder("Settings", (short)FolderType.Settings),
            new SkeletonFolder("Materials", (short)FolderType.Material),
        };

        /// <summary>The root's type.</summary>
        public const short RootType = (short)FolderType.Root;

        /// <summary>
        /// The 20 folders directly under the root, in the order a new account gets them.
        /// </summary>
        public static IEnumerable<SkeletonFolder> AllFolders
        {
            get
            {
                foreach (SkeletonFolder folder in OriginalFolders) yield return folder;
                foreach (SkeletonFolder folder in ViewerFolders) yield return folder;
            }
        }

        /// <summary>
        /// Whether an account has at most one folder of this type directly under its root: any type the skeleton
        /// has. (The root's own type is not a system folder type; the root is a thing of its own.)
        /// </summary>
        public static bool IsSystemFolderType(short type)
        {
            return s_systemTypes.Contains(type);
        }

        private static readonly HashSet<short> s_systemTypes = BuildSystemTypes();

        private static HashSet<short> BuildSystemTypes()
        {
            HashSet<short> types = new HashSet<short>();
            foreach (SkeletonFolder folder in AllFolders) types.Add(folder.Type);
            return types;
        }

        /// <summary>One new folder.</summary>
        public static InventoryFolderBase NewFolder(UUID owner, UUID parent, string name, short type)
        {
            InventoryFolderBase folder = new InventoryFolderBase();
            folder.ParentID = parent;
            folder.Owner = owner;
            folder.ID = UUID.Random();
            folder.Name = name;
            folder.Type = type;
            folder.Version = 1;
            return folder;
        }

        /// <summary>
        /// The folders of a new account, root first: the root, the 14 original folders and the six the viewer creates,
        /// 21 in all. Nothing is stored.
        /// </summary>
        public static List<InventoryFolderBase> Create(UUID owner)
        {
            List<InventoryFolderBase> folders = new List<InventoryFolderBase>();
            InventoryFolderBase root = NewFolder(owner, UUID.Zero, RootName, RootType);
            folders.Add(root);
            foreach (SkeletonFolder folder in AllFolders)
                folders.Add(NewFolder(owner, root.ID, folder.Name, folder.Type));
            return folders;
        }
    }
}
