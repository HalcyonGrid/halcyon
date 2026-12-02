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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using log4net;
using LibreMetaverse;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;

namespace Halcyon.Data
{
    /// <summary>What <see cref="DefaultOutfit.Apply"/> did.</summary>
    public enum DefaultOutfitOutcome
    {
        /// <summary>The outfit is in the account's inventory and its appearance is stored.</summary>
        Applied,
        /// <summary>The grid chose no default outfit (<c>[Library] default_outfit = ""</c>).</summary>
        Disabled,
        /// <summary>The account already had an appearance or a worn item: nothing was added.</summary>
        AlreadyDressed,
        /// <summary>The library folder cannot be used (missing, too big, not an outfit): nothing was written.</summary>
        Refused,
        /// <summary>A write failed: whatever was written stays (nothing is deleted), the appearance is not stored.</summary>
        Failed,
    }

    /// <summary>The result of <see cref="DefaultOutfit.Apply"/>: what happened and, for a refusal or a failure, the text of the one warning that was logged.</summary>
    public sealed class DefaultOutfitResult
    {
        public DefaultOutfitOutcome Outcome { get; }
        public string Message { get; }
        /// <summary>How many library items were copied into the account.</summary>
        public int ItemsCopied { get; }

        public DefaultOutfitResult(DefaultOutfitOutcome outcome, string message = null, int itemsCopied = 0)
        {
            Outcome = outcome;
            Message = message;
            ItemsCopied = itemsCopied;
        }
    }

    /// <summary>
    /// The outfit a new account is dressed in (handoff brief 49): a folder of the library (<c>[Library] default_outfit</c>, a path
    /// below the library root such as <c>Initial Outfits/Default</c>) whose wearable items are copied into the new account, linked
    /// from its Current Outfit folder and from a folder of My Outfits, and written as its stored appearance, so that its first
    /// login hands a viewer a dressed avatar and not a cloud.
    ///
    /// The outfit is data: the library folder and the assets its items name. Nothing here knows what the outfit looks like.
    /// A library item of the folder is a wearable (inventory type 18; asset type 13 body part for wearable types 0 to 3, 5 clothing for the rest) whose <c>flags</c>
    /// key is its wearable type alone (0 shape, 1 skin, 2 hair, 3 eyes, 4 shirt, 5 pants, ...; any other bit refuses the outfit), as an inventory wearable's flags are.
    /// The folder, and its direct subfolders (two levels, nothing deeper), are read; at most <see cref="MaxItems"/> items; one
    /// item of each wearable type; shape, skin, hair and eyes are required.
    ///
    /// Soft: every way the outfit cannot be applied is a result and one warning that names the setting, never an exception to the
    /// caller (the account exists and is undressed, as accounts were before). Nothing is ever deleted. Bounded and idempotent: an
    /// account that has an appearance or any item in its Current Outfit folder is left as it is.
    /// </summary>
    public sealed class DefaultOutfit
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The setting that names the folder, for messages.</summary>
        public const string SettingName = "[Library] default_outfit";

        /// <summary>The folder the shipped library keeps its default outfit in, and what an unset setting means.</summary>
        public const string ShippedFolder = "Initial Outfits/Default";

        /// <summary>The most items an outfit folder (with its subfolders) may hold; a bigger folder is refused.</summary>
        public const int MaxItems = 32;

        /// <summary>The most segments of the setting's path.</summary>
        public const int MaxPathSegments = 4;

        private const uint Allowed = (uint)(PermissionMask.Copy | PermissionMask.Modify | PermissionMask.Transfer | PermissionMask.Move);

        private readonly Func<LibraryRootFolder> m_library;
        private readonly object m_loadLock = new object();
        private LibraryRootFolder m_loaded;

        /// <summary>The library path of the outfit folder, as validated (segments joined by "/").</summary>
        public string FolderPath { get; }

        /// <param name="library">Gives the library; asked on first use only and kept (a grid whose files are not there yet at start-up still works later).</param>
        /// <param name="folderPath">A path from <see cref="ParseSetting"/>.</param>
        public DefaultOutfit(Func<LibraryRootFolder> library, string folderPath)
        {
            m_library = library ?? throw new ArgumentNullException(nameof(library));
            FolderPath = folderPath ?? throw new ArgumentNullException(nameof(folderPath));
        }

        /// <summary>An outfit read from the library files a process loads: <paramref name="librariesXml"/> and the library's name.</summary>
        public static DefaultOutfit FromLibraryFiles(string librariesXml, string libraryName, string folderPath)
        {
            return new DefaultOutfit(() => new LibraryRootFolder(librariesXml, libraryName), folderPath);
        }

        /// <summary>
        /// Reads <c>[Library] default_outfit</c>: the key unset is <see cref="ShippedFolder"/>; set to nothing is null (a grid that wants no
        /// default outfit); anything else is a path of 1 to <see cref="MaxPathSegments"/> names with "/" between them. A bad path throws
        /// <see cref="InvalidOperationException"/> naming the setting (a start-up problem).
        /// </summary>
        public static string ParseSetting(IConfig library)
        {
            if (library == null || !library.Contains("default_outfit"))
                return ShippedFolder;
            return ParseValue(library.GetString("default_outfit", String.Empty));
        }

        /// <summary>The value of the setting; see <see cref="ParseSetting"/>.</summary>
        public static string ParseValue(string value)
        {
            if (String.IsNullOrWhiteSpace(value))
                return null;

            string[] segments = value.Trim().Split('/');
            if (segments.Length > MaxPathSegments)
                throw new InvalidOperationException(SettingName + " names " + segments.Length + " levels; it must be 1 to " + MaxPathSegments + " folder names separated by \"/\".");
            foreach (string segment in segments)
            {
                if (segment.Length == 0 || segment != segment.Trim() || segment == "." || segment == ".." || segment.Any(Char.IsControl))
                    throw new InvalidOperationException(SettingName + " is not a path of folder names separated by \"/\" (an empty name, \".\", \"..\", a control character or a space at either end of a name is not allowed).");
            }
            return String.Join("/", segments);
        }

        /// <summary>
        /// Dresses a new account. Never throws for a reason of the outfit or of the store (it logs one warning and says so in the result).
        /// </summary>
        /// <param name="owner">The account; its skeleton exists.</param>
        /// <param name="storage">The inventory store.</param>
        /// <param name="readAppearance">The stored appearance of an account, or null when it has none.</param>
        /// <param name="writeAppearance">Stores an appearance.</param>
        public DefaultOutfitResult Apply(UUID owner, IInventoryStorage storage, Func<UUID, AvatarAppearance> readAppearance, Action<UUID, AvatarAppearance> writeAppearance)
        {
            Progress progress = new Progress();
            try
            {
                return ApplyInner(owner, storage, readAppearance, writeAppearance, progress);
            }
            catch (Exception e)
            {
                // The type and, for the store's own exceptions, their fixed text: never the message of a driver, which can carry a connection string.
                string detail = e is InventoryStorageException ? e.GetType().Name + ": " + e.Message : e.GetType().Name;
                return Warn(DefaultOutfitOutcome.Failed, owner, "the outfit could not be applied (" + detail + ")" + progress.Describe());
            }
        }

        /// <summary>What a failed apply left in the account, for the one warning: counts only, never names.</summary>
        private sealed class Progress
        {
            public int Total;
            public int Copied;
            public int CofLinks;
            public bool Writing;

            public string Describe()
            {
                return Writing
                    ? "; the account was created; " + Copied + " of " + Total + " items copied, " + CofLinks + " COF links written, no appearance row"
                    : String.Empty;
            }
        }

        private DefaultOutfitResult ApplyInner(UUID owner, IInventoryStorage storage, Func<UUID, AvatarAppearance> readAppearance, Action<UUID, AvatarAppearance> writeAppearance, Progress progress)
        {
            if (readAppearance(owner) != null)
                return new DefaultOutfitResult(DefaultOutfitOutcome.AlreadyDressed);

            List<InventoryFolderBase> top = storage.GetTopLevelFolders(owner);
            InventoryFolderBase root = top.FirstOrDefault(f => f.ParentID == UUID.Zero && f.Type == InventorySkeleton.RootType);
            InventoryFolderBase bodyParts = Under(top, root, FolderType.BodyPart);
            InventoryFolderBase clothing = Under(top, root, FolderType.Clothing);
            InventoryFolderBase cof = Under(top, root, FolderType.CurrentOutfit);
            InventoryFolderBase outfits = Under(top, root, FolderType.MyOutfits);
            if (root == null || bodyParts == null || clothing == null || cof == null || outfits == null)
                return Warn(DefaultOutfitOutcome.Failed, owner, "the account's inventory lacks the Body Parts, Clothing, Current Outfit or My Outfits folder");

            if (storage.GetItemsInFolders(new[] { cof.ID }).Count > 0)
                return new DefaultOutfitResult(DefaultOutfitOutcome.AlreadyDressed);

            // Everything that can be wrong with the outfit is found before the first write.
            LibraryRootFolder library;
            lock (m_loadLock)
                library = m_loaded ??= m_library();
            InventoryFolderImpl folder = library.FindFolderByPath(FolderPath);
            if (folder == null || ReferenceEquals(folder, library))
                return Warn(DefaultOutfitOutcome.Refused, owner, "the library has no folder \"" + FolderPath + "\"");

            List<InventoryItemBase> items = new List<InventoryItemBase>(folder.Items);
            Dictionary<UUID, InventoryFolderImpl> all = library.RequestSelfAndDescendentFolders();
            foreach (InventoryFolderImpl sub in all.Values.Where(f => f.ParentID == folder.ID).OrderBy(f => f.Name, StringComparer.Ordinal))
                items.AddRange(sub.Items);

            if (items.Count == 0)
                return Warn(DefaultOutfitOutcome.Refused, owner, "the library folder \"" + FolderPath + "\" holds no items");
            if (items.Count > MaxItems)
                return Warn(DefaultOutfitOutcome.Refused, owner, "the library folder \"" + FolderPath + "\" holds " + items.Count + " items; an outfit may hold at most " + MaxItems);

            Dictionary<int, InventoryItemBase> byType = new Dictionary<int, InventoryItemBase>();
            foreach (InventoryItemBase item in items)
            {
                if (item.InvType != (int)InventoryType.Wearable || (item.AssetType != (int)AssetType.Bodypart && item.AssetType != (int)AssetType.Clothing) || item.Flags >= (uint)AvatarWearable.MAX_WEARABLES)
                    return Warn(DefaultOutfitOutcome.Refused, owner, "an item of the library folder \"" + FolderPath + "\" is not a wearable with a wearable type (and no other bit) in its flags");
                int type = (int)item.Flags;
                // Shape, skin, hair and eyes are body parts; every other wearable type is clothing.
                int wantedAssetType = type <= AvatarWearable.EYES ? (int)AssetType.Bodypart : (int)AssetType.Clothing;
                if (item.AssetType != wantedAssetType)
                    return Warn(DefaultOutfitOutcome.Refused, owner, "the wearable of type " + type + " in the library folder \"" + FolderPath + "\" has asset type " + item.AssetType + " (it must be " + wantedAssetType + ")");
                if (item.AssetID == UUID.Zero)
                    return Warn(DefaultOutfitOutcome.Refused, owner, "an item of the library folder \"" + FolderPath + "\" names no asset");
                if (byType.ContainsKey(type))
                    return Warn(DefaultOutfitOutcome.Refused, owner, "the library folder \"" + FolderPath + "\" holds two wearables of type " + type);
                byType.Add(type, item);
            }
            foreach (int required in new[] { AvatarWearable.BODY, AvatarWearable.SKIN, AvatarWearable.HAIR, AvatarWearable.EYES })
            {
                if (!byType.ContainsKey(required))
                    return Warn(DefaultOutfitOutcome.Refused, owner, "the library folder \"" + FolderPath + "\" lacks a wearable of required type " + required + " (shape 0, skin 1, hair 2, eyes 3)");
            }

            // Writes: the copies, the links in the Current Outfit folder, a folder of My Outfits with its own links, and last the appearance.
            // A failed write leaves what was written (nothing is deleted) and the appearance unwritten.
            int created = Util.UnixTimeSinceEpoch();
            progress.Total = byType.Count;
            progress.Writing = true;
            List<AvatarWearable> wearables = new List<AvatarWearable>();
            List<InventoryItemBase> copies = new List<InventoryItemBase>();
            foreach (KeyValuePair<int, InventoryItemBase> pair in byType.OrderBy(p => p.Key))
            {
                InventoryItemBase source = pair.Value;
                InventoryItemBase copy = new InventoryItemBase
                {
                    ID = UUID.Random(),
                    Owner = owner,
                    CreatorId = source.CreatorId,
                    AssetID = source.AssetID,
                    AssetType = source.AssetType,
                    InvType = source.InvType,
                    Name = source.Name,
                    Description = source.Description,
                    Flags = (uint)pair.Key,
                    Folder = source.AssetType == (int)AssetType.Bodypart ? bodyParts.ID : clothing.ID,
                    CreationDate = created,
                    BasePermissions = source.BasePermissions & Allowed,
                    CurrentPermissions = source.CurrentPermissions & source.BasePermissions & Allowed,
                    GroupPermissions = 0,
                    EveryOnePermissions = 0,
                    NextPermissions = source.NextPermissions & source.BasePermissions & Allowed,
                };
                storage.CreateItem(copy);
                progress.Copied++;
                copies.Add(copy);
                wearables.Add(new AvatarWearable(pair.Key, copy.ID, copy.AssetID));
            }

            foreach (InventoryItemBase copy in copies)
            {
                storage.CreateItem(Link(owner, copy, cof.ID, created));
                progress.CofLinks++;
            }

            InventoryFolderBase outfit = InventorySkeleton.NewFolder(owner, outfits.ID, folder.Name, (short)FolderType.Outfit);
            storage.CreateFolder(outfit);
            foreach (InventoryItemBase copy in copies)
                storage.CreateItem(Link(owner, copy, outfit.ID, created));

            AvatarAppearance appearance = new AvatarAppearance(owner);
            appearance.SetWearables(wearables);
            appearance.Serial = 1;
            writeAppearance(owner, appearance);
            AvatarAppearance stored = readAppearance(owner);
            if (stored == null || stored.Serial != 1)
                return Warn(DefaultOutfitOutcome.Failed, owner, "the appearance could not be stored" + progress.Describe());

            m_log.InfoFormat("[DEFAULT OUTFIT]: Dressed new account {0} with the library folder \"{1}\" ({2} items)", owner, FolderPath, copies.Count);
            return new DefaultOutfitResult(DefaultOutfitOutcome.Applied, null, copies.Count);
        }

        private static InventoryFolderBase Under(List<InventoryFolderBase> top, InventoryFolderBase root, FolderType type)
        {
            return root == null ? null : top.FirstOrDefault(f => f.ParentID == root.ID && f.Type == (short)type);
        }

        /// <summary>A link to a worn item, as the region makes one when a viewer wears an item (AvatarFactoryModule): its AssetID is the item's id.</summary>
        private static InventoryItemBase Link(UUID owner, InventoryItemBase target, UUID folder, int created)
        {
            return new InventoryItemBase
            {
                ID = UUID.Random(),
                Owner = owner,
                CreatorId = owner.ToString(),
                AssetID = target.ID,
                AssetType = (int)AssetType.Link,
                InvType = (int)InventoryType.Wearable,
                Name = target.Name,
                Description = target.Description,
                Flags = target.Flags,
                Folder = folder,
                CreationDate = created,
                BasePermissions = (uint)(PermissionMask.All | PermissionMask.Export),
                CurrentPermissions = (uint)(PermissionMask.All | PermissionMask.Export),
                GroupPermissions = (uint)PermissionMask.None,
                EveryOnePermissions = (uint)PermissionMask.None,
                NextPermissions = (uint)PermissionMask.All,
            };
        }

        private DefaultOutfitResult Warn(DefaultOutfitOutcome outcome, UUID owner, string what)
        {
            string message = "New account " + owner + " is not dressed: " + what + ". Check " + SettingName + " (" + (outcome == DefaultOutfitOutcome.Failed ? "the inventory store" : "the library files") + ").";
            m_log.Warn("[DEFAULT OUTFIT]: " + message);
            return new DefaultOutfitResult(outcome, message);
        }
    }
}
