// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Names;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>What a destination path came to against an account's folders.</summary>
    internal enum GiftPathOutcome
    {
        /// <summary>The path is usable: the deepest folder that exists, and how many of its folders already do.</summary>
        Ok,
        /// <summary>The path names a folder a script may not fill (the trash, the calling cards, the outfits and the like), or the root itself.</summary>
        BadRoot,
        /// <summary>The account has no root folder to put anything under.</summary>
        NoRoot,
    }

    /// <summary>
    /// The destination path of <c>llGiveAgentInventory</c> (brief 123 item B3, SECURITY: what a script may put into another resident's inventory, and where). Pure: it reads the folders it is given and changes
    /// nothing. The wiki's rules: levels are separated by "|", the path has at most four folders, a folder that exists is reused and one that does not is made, and some system folders (the trash is the
    /// wiki's example) are never filled. Halcyon's reading of "some": the folders that hold what a viewer or the region manages for itself (trash, calling cards, lost and found, favorites, the current outfit,
    /// the outfits, the received items), the names a viewer reserves (Outbox, Marketplace Listings) and the root's own name, and every name that begins with <c>#RLV</c> (a viewer treats the folder of that name at the root as
    /// the place its restrictions and outfits are read from, and Halcyon delivers without asking the resident first: an acceptance step would be the only thing between a script and a restriction); the folders
    /// that hold a kind of thing (objects, notecards, textures and the like) may be filled, and any ordinary folder the resident made. Names are compared by their look-alike skeleton
    /// (<see cref="ConfusableSkeleton"/>, the one that keeps account names from impersonating each other), so a Cyrillic letter, an accent, a full width letter or an invisible character does not make a
    /// reserved name pass. Control and format characters are taken out of every name (the zero width joiner and non-joiner stay: an emoji sequence and a Persian word need them, and the skeleton ignores them), a
    /// name is at most <see cref="MaxNameLength"/> characters, and a level that is nothing is an invalid path.
    /// </summary>
    internal static class GiftFolderPath
    {
        public const int MaxSegments = 4;
        public const int MaxNameLength = 63;

        private static readonly HashSet<short> s_fillable = new HashSet<short>
        {
            (short)FolderType.Animation, (short)FolderType.BodyPart, (short)FolderType.Clothing, (short)FolderType.Gesture, (short)FolderType.Landmark, (short)FolderType.Notecard,
            (short)FolderType.Object, (short)FolderType.Snapshot, (short)FolderType.LSLText, (short)FolderType.Sound, (short)FolderType.Texture, (short)FolderType.Settings, (short)FolderType.Material,
        };

        /// <summary>The names a script may not give a folder directly under the root, as the look-alike keys of each (see <see cref="Keys"/>).</summary>
        private static readonly HashSet<string> s_reservedKeys = BuildReservedKeys();

        /// <summary>A name that begins with this, however it is written (the look-alike keys of "#RLV"), is a viewer's own and is never made by a script.</summary>
        private const string RlvPrefix = "#RLV";

        private static readonly string[] s_rlvKeys = Keys(RlvPrefix);

        private static HashSet<string> BuildReservedKeys()
        {
            List<string> names = new List<string> { InventorySkeleton.RootName, "Inbox", "Outbox", "Marketplace Listings" };
            foreach (InventorySkeleton.SkeletonFolder folder in InventorySkeleton.AllFolders)
            {
                if (!s_fillable.Contains(folder.Type))
                    names.Add(folder.Name);
            }

            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in names)
            {
                foreach (string key in Keys(name))
                    keys.Add(key);
            }
            return keys;
        }

        /// <summary>
        /// The keys two names are compared by: the look-alike skeletons with the combining marks taken off (an accent does not make another name), of the name as written and of the name lower-cased first.
        /// A name too long for the skeleton (a folder name from an account that was made elsewhere) has a key of its own, which no reserved name equals.
        /// </summary>
        private static string[] Keys(string name)
        {
            try
            {
                string asWritten = ConfusableSkeleton.ForPatterns(name, false);
                string folded = ConfusableSkeleton.ForPatterns(name, true);
                return string.Equals(asWritten, folded, StringComparison.Ordinal) ? new[] { asWritten } : new[] { asWritten, folded };
            }
            catch (ArgumentException)
            {
                return new[] { "\u0000" + name };
            }
        }

        /// <summary>A folder of this type directly under the root may be filled by a script (a system type that holds a kind of thing).</summary>
        public static bool IsFillableSystemType(short type)
        {
            return s_fillable.Contains(type);
        }

        /// <summary>
        /// A name with its control and format characters taken out (the zero width space, a soft hyphen, a right to left override, a byte order mark, a tag character: all invisible, and none a reason for two
        /// folders to look alike; the zero width joiner and non-joiner stay), an unpaired surrogate made the replacement character, trimmed and cut to <see cref="MaxNameLength"/> characters (never in the middle of a
        /// surrogate pair); empty when nothing is left.
        /// </summary>
        public static string CleanName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return string.Empty;

            StringBuilder kept = new StringBuilder(name.Length);
            foreach (Rune rune in name.EnumerateRunes())
            {
                UnicodeCategory category = Rune.GetUnicodeCategory(rune);
                if (category == UnicodeCategory.Control)
                    continue;
                if (category == UnicodeCategory.Format && rune.Value != 0x200D && rune.Value != 0x200C)
                    continue;
                kept.Append(rune.ToString());
            }

            string clean = kept.ToString().Trim();
            if (clean.Length > MaxNameLength)
            {
                int cut = MaxNameLength;
                if (char.IsHighSurrogate(clean[cut - 1]))
                    cut--;
                clean = clean.Substring(0, cut).TrimEnd();
            }
            return clean;
        }

        /// <summary>The levels of a path ("a|b|c"), each cleaned. False when the path is empty, has a level that is nothing, or has more than <see cref="MaxSegments"/> levels.</summary>
        public static bool TryParse(string path, out List<string> segments)
        {
            segments = new List<string>();
            if (string.IsNullOrWhiteSpace(path))
                return false;

            foreach (string raw in path.Split('|'))
            {
                string clean = CleanName(raw);
                if (clean.Length == 0)
                    return false;
                segments.Add(clean);
            }
            return segments.Count <= MaxSegments;
        }

        /// <summary>
        /// Whether a name is one a script may not use for a folder directly under the root: a name a viewer or the region keeps for itself, or one that looks like it (by the skeleton), or one that begins
        /// like <c>#RLV</c>. The name is cleaned first by the caller (<see cref="CleanName"/>).
        /// </summary>
        public static bool IsReservedRootName(string name)
        {
            foreach (string key in Keys(name))
            {
                if (s_reservedKeys.Contains(key))
                    return true;
                foreach (string rlv in s_rlvKeys)
                {
                    if (key.StartsWith(rlv, StringComparison.Ordinal))
                        return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Whether a new folder of this name may not be made directly under the root of <paramref name="skeleton"/> (the account's folders): a reserved name (<see cref="IsReservedRootName"/>), or one that is,
        /// or looks like, the name of a folder under the root that the region or the viewer manages for itself (the trash under whatever name the resident gave it).
        /// </summary>
        public static bool IsBarredUnderRoot(IList<InventoryFolderBase> skeleton, string name)
        {
            if (IsReservedRootName(name))
                return true;

            InventoryFolderBase root = skeleton.FirstOrDefault(f => f.ParentID == UUID.Zero && f.Type == InventorySkeleton.RootType) ?? skeleton.FirstOrDefault(f => f.ParentID == UUID.Zero);
            if (root == null)
                return false;

            string[] keys = Keys(name);
            foreach (InventoryFolderBase child in skeleton.Where(f => f.ParentID == root.ID && InventorySkeleton.IsSystemFolderType(f.Type) && !IsFillableSystemType(f.Type)))
            {
                if (ConfusableSkeleton.AreAlike(keys, Keys((child.Name ?? string.Empty).Trim())))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Walks <paramref name="segments"/> down from the root of <paramref name="skeleton"/> (every folder of the account). <paramref name="parentId"/> is the deepest folder that exists and
        /// <paramref name="existing"/> how many levels of the path it covers; the levels after those do not exist and are to be made. No levels: the root.
        /// </summary>
        public static GiftPathOutcome Resolve(IList<InventoryFolderBase> skeleton, IList<string> segments, out UUID parentId, out int existing)
        {
            parentId = UUID.Zero;
            existing = 0;

            InventoryFolderBase root = skeleton.FirstOrDefault(f => f.ParentID == UUID.Zero && f.Type == InventorySkeleton.RootType) ?? skeleton.FirstOrDefault(f => f.ParentID == UUID.Zero);
            if (root == null)
                return GiftPathOutcome.NoRoot;
            parentId = root.ID;

            ILookup<UUID, InventoryFolderBase> children = skeleton.ToLookup(f => f.ParentID);
            foreach (string segment in segments)
            {
                List<InventoryFolderBase> named = children[parentId].Where(f => string.Equals((f.Name ?? string.Empty).Trim(), segment, StringComparison.OrdinalIgnoreCase)).ToList();
                bool atRoot = existing == 0;

                if (atRoot)
                {
                    // directly under the root: a folder the region or the viewer manages for itself is never filled, whatever case or look-alike letters the path spells it in, and a name that is reserved is not made
                    if (named.Any(f => InventorySkeleton.IsSystemFolderType(f.Type) && !IsFillableSystemType(f.Type)) || IsBarredUnderRoot(skeleton, segment))
                        return GiftPathOutcome.BadRoot;
                }

                if (named.Count == 0)
                    break;

                parentId = (named.FirstOrDefault(f => f.Name == segment) ?? named.OrderBy(f => f.ID.ToString(), StringComparer.Ordinal).First()).ID;
                existing++;
            }
            return GiftPathOutcome.Ok;
        }
    }
}
