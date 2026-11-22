// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Materials;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// Which material assets an agent may name when it asks for a face's material (ADR 0042 point 5, docs/pbr-materials.md "Applying a material: who may, and which assets"). The decision is Halcyon's own
    /// rule: an asset id alone is a right nobody holds, so a request may apply
    /// <list type="number">
    /// <item>the null id (remove the material) or the blank material;</item>
    /// <item>an asset some face of the <b>same linkset</b> already has;</item>
    /// <item>an asset a <b>material item in the contents of any prim of the linkset</b> names (the path the viewer takes for a material that is not free: <c>LLSelectMgr::selectionSetGLTFMaterial</c> puts the item in the
    /// object first);</item>
    /// <item>an asset a <b>material item of the agent's own inventory</b> names that the agent owns with copy, modify and transfer in its current permissions (the case the viewer applies without putting the item
    /// in the object), or a material item of the <b>library</b>;</item>
    /// </list>
    /// and the asset must then be <b>stored, of type 57, and pass the checker</b> (<see cref="GltfMaterialDocument.TryReadAsset"/>): a stored asset from before the store checked, or one written outside a region, was
    /// never looked at. Anything else is refused, and a refusal never says whether an id exists.
    /// <para>
    /// <b>One instance is one request.</b> It reads each distinct asset through the asset store once, and the agent's inventory and the library once each (into sets of asset ids: a database read, at most 30 an agent a minute), whatever the number of entries; nothing is kept past the
    /// request (rule 7: no cache of assets). <b>The race:</b> the viewer sends the item it moves into an object (a UDP <c>UpdateTaskInventory</c>) and the capability request independently, so the item may not have
    /// arrived. When no rule holds, the asset is a stored material (so there is something the item may be naming), the request waits for the contents rule, polling the linkset's contents, up to
    /// <see cref="GraceMilliseconds"/> <b>in all</b> for the request, and then refuses: two entries that wait share the one wait.
    /// </para>
    /// </summary>
    public sealed class MaterialAssetUse
    {
        /// <summary>The longest a request waits, in all, for the item the viewer put in the object to arrive (ADR 0042 point 5).</summary>
        public const int GraceMilliseconds = 2000;

        /// <summary>How often the contents are looked at while waiting.</summary>
        public const int PollMilliseconds = 50;

        private readonly Func<ISet<UUID>> m_agentMaterialAssets;
        private readonly Func<ISet<UUID>> m_libraryMaterialAssets;
        private readonly Func<bool> m_mayReadInventory;
        private readonly Func<UUID, bool> m_isStoredMaterial;
        private readonly int m_graceMs;
        private readonly int m_pollMs;
        private readonly Func<bool> m_enterWait;
        private readonly Action m_leaveWait;
        private readonly Dictionary<UUID, bool> m_stored = new Dictionary<UUID, bool>();
        private ISet<UUID> m_agentAssets, m_libraryAssets;
        private Stopwatch m_waitClock;

        /// <param name="agentMaterialAssets">The asset ids of the material items of the agent's own inventory that the agent may use (<see cref="AgentItemMayBeUsed"/>). Asked at most once for the request, and only when an id is a stored material that no cheaper rule names.</param>
        /// <param name="libraryMaterialAssets">The asset ids of the material items of the library (<see cref="LibraryItemMayBeUsed"/>). Asked at most once for the request, at the same time.</param>
        /// <param name="isStoredMaterial">Is the asset stored, of type 57, and does it pass the checker? Asked once for each distinct id.</param>
        /// <param name="enterWait">Asked before each wait for an arriving item (the wait holds a thread of the HTTP server): false refuses the request at once, as if the item never came. Null: always.</param>
        /// <param name="leaveWait">Called when a wait that was entered ends, however it ends.</param>
        /// <param name="mayReadInventory">Asked once, before the agent's inventory and the library are first read for the request (the read is a database read): false and rule 4 does not hold for the request. Null: always.</param>
        public MaterialAssetUse(Func<ISet<UUID>> agentMaterialAssets, Func<ISet<UUID>> libraryMaterialAssets, Func<UUID, bool> isStoredMaterial, int graceMilliseconds = GraceMilliseconds, int pollMilliseconds = PollMilliseconds,
            Func<bool> enterWait = null, Action leaveWait = null, Func<bool> mayReadInventory = null)
        {
            m_agentMaterialAssets = agentMaterialAssets;
            m_libraryMaterialAssets = libraryMaterialAssets;
            m_mayReadInventory = mayReadInventory;
            m_isStoredMaterial = isStoredMaterial;
            m_graceMs = graceMilliseconds;
            m_pollMs = Math.Max(1, pollMilliseconds);
            m_enterWait = enterWait;
            m_leaveWait = leaveWait;
        }

        /// <summary>
        /// May an item of the agent's own inventory let it name its asset (rule 4): the agent's, a material item (asset type 57, inventory type 26), and the agent holds copy, modify and transfer in its current
        /// permissions. An item that lacks one has to go into the object first (rule 3), which is the viewer's own protection.
        /// </summary>
        public static bool AgentItemMayBeUsed(InventoryItemBase item, UUID agentId)
        {
            const uint needed = (uint)(PermissionMask.Copy | PermissionMask.Modify | PermissionMask.Transfer);
            return item != null && item.Owner == agentId && IsMaterialItem(item) && (item.CurrentPermissions & needed) == needed;
        }

        /// <summary>May an item of the library let any agent name its asset (rule 4): a material item whose owner is the library's (ADR inventory/0005). Its permissions play no part: the library is the grid's own.</summary>
        public static bool LibraryItemMayBeUsed(InventoryItemBase item)
        {
            return item != null && LibraryRootFolder.IsLibraryOwner(item.Owner) && IsMaterialItem(item);
        }

        private static bool IsMaterialItem(InventoryItemBase item)
        {
            return item.AssetType == (int)AssetType.Material && item.InvType == Scene.MaterialInventoryType;
        }

        /// <summary>
        /// May an item of the agent's own inventory let it name its asset for a <b>terrain slot</b> (ADR 0043 point 4, the owner's decision of 2026-11-21): the agent's, a material item, and the agent holds
        /// <b>copy</b> in its current permissions. Modify and transfer are not required: land has no next owner to carry restrictions to, a material is shown to everyone in view whatever its permissions, and
        /// Cool VL Viewer's own terrain picker asks for copy alone. The face rule (<see cref="AgentItemMayBeUsed"/>) is unchanged.
        /// </summary>
        public static bool AgentItemMayBeUsedOnLand(InventoryItemBase item, UUID agentId)
        {
            const uint needed = (uint)PermissionMask.Copy;
            return item != null && item.Owner == agentId && IsMaterialItem(item) && (item.CurrentPermissions & needed) == needed;
        }

        /// <summary>
        /// May the caller name this asset in a terrain slot (ADR 0043 point 4)? <b>Every</b> id must be a stored, type 57 material that passes the checker (read once for each distinct id in the message, shared
        /// with the caller's classification: at most one asset read an id, never a second): the blank material and an asset the region's current set (<paramref name="regionHas"/>) already has in any slot are
        /// named without an inventory read, but they are checked too (a held id was checked when it was set, and a store that lost the asset or a hand-edited row can break that; the blank material ships
        /// as a default asset). Any other id also needs either an item of the caller's own with copy or a library item (the inventory and the library are read once for the whole message, from the shared
        /// budget). There is no contents rule, no wait and no gate: there is no object and nothing arrives. The null id is not a material for a slot. A refusal says nothing of whether an id exists.
        /// </summary>
        public bool MayNameOnLand(UUID assetId, IReadOnlyCollection<UUID> regionHas)
        {
            if (assetId == UUID.Zero)
                return false;

            // Whatever names it, it must be a stored material: an id that is not costs one asset read and never an inventory read.
            if (!IsStoredMaterial(assetId))
                return false;

            if (assetId == GltfMaterialDocument.BlankAssetId || (regionHas != null && regionHas.Contains(assetId)))
                return true;

            return OwnRights(assetId);
        }

        /// <summary>May the agent name this asset on a face of the group's prims? Asked once for each entry of a request.</summary>
        public bool MayName(SceneObjectGroup group, UUID assetId)
        {
            if (assetId == UUID.Zero)
                return true;   // removing a material needs no asset

            // The rules that cost nothing are asked first; the asset store, the agent's inventory and the library are read only when they do not settle it.
            if (assetId == GltfMaterialDocument.BlankAssetId || FaceNames(group, assetId) || ContentsName(group, assetId))
                return IsStoredMaterial(assetId);

            // Nothing cheap names it. Whatever else could name it, it must be a stored material: an id that is not costs one asset read and never an inventory read.
            if (!IsStoredMaterial(assetId))
                return false;

            // The agent's own item or the library (rule 4), from the sets read once for the request.
            if (OwnRights(assetId))
                return true;

            // No rule holds. An item the viewer is still putting into the object may be about to give the third; there is something for it to be naming because the asset is a stored material.
            return ContentsArrive(group, assetId);
        }

        /// <summary>
        /// The rule a <b>script</b> is held to (ADR 0042 point 7, stage 17f): rules 1 to 3 only. The null id, the blank material, an asset a face of the linkset has, or a material item in the contents of a prim
        /// of the linkset names; never the agent's own inventory or the library (a script is not an agent at a viewer), and <b>never a wait</b> (a script's item is in its object already). The asset is read from
        /// the store, and only when one of those rules has already named it: an asset nothing names is refused without being read, so a script cannot make the region fetch any id it likes.
        /// </summary>
        public bool MayNameHeld(SceneObjectGroup group, UUID assetId)
        {
            if (assetId == UUID.Zero)
                return true;

            return (assetId == GltfMaterialDocument.BlankAssetId || FaceNames(group, assetId) || ContentsName(group, assetId)) && IsStoredMaterial(assetId);
        }

        private bool IsStoredMaterial(UUID assetId)
        {
            if (!m_stored.TryGetValue(assetId, out bool stored))
                m_stored[assetId] = stored = m_isStoredMaterial(assetId);
            return stored;
        }

        /// <summary>
        /// Rule 4, from two sets read at most once for the request: the asset ids of the agent's usable material items and of the library's. The read is a database read, so the gate
        /// (<c>mayReadInventory</c>) is asked once first; refused, the sets stay empty and rule 4 does not hold for the request.
        /// </summary>
        private bool OwnRights(UUID assetId)
        {
            if (m_agentAssets == null)
            {
                if (m_mayReadInventory == null || m_mayReadInventory())
                {
                    m_agentAssets = m_agentMaterialAssets();
                    m_libraryAssets = m_libraryMaterialAssets();
                }
                else
                {
                    m_agentAssets = m_libraryAssets = new HashSet<UUID>();
                }
            }
            return m_agentAssets.Contains(assetId) || m_libraryAssets.Contains(assetId);
        }

        private static bool FaceNames(SceneObjectGroup group, UUID assetId)
        {
            foreach (SceneObjectPart part in group.GetParts())
            {
                foreach (GltfFaceMaterial face in part.Shape.GltfMaterials)
                {
                    if (face.Asset == assetId)
                        return true;
                }
            }
            return false;
        }

        private static bool ContentsName(SceneObjectGroup group, UUID assetId)
        {
            foreach (SceneObjectPart part in group.GetParts())
            {
                lock (part.TaskInventory)
                {
                    foreach (TaskInventoryItem item in part.TaskInventory.Values)
                    {
                        if (item.AssetID == assetId && item.Type == (int)AssetType.Material && item.InvType == Scene.MaterialInventoryType)
                            return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// Waits for the contents rule to come true: one clock for the whole request, started by its first wait, so the time spent is at most the grace however many entries wait. Each wait goes through the gate
        /// (<see cref="GltfMaterialService.TryEnterWait"/>), which is left in a finally.
        /// </summary>
        private bool ContentsArrive(SceneObjectGroup group, UUID assetId)
        {
            if (m_waitClock == null)
                m_waitClock = Stopwatch.StartNew();

            if (ContentsName(group, assetId))
                return true;
            if (m_graceMs - m_waitClock.ElapsedMilliseconds <= 0)
                return false;
            if (m_enterWait != null && !m_enterWait())
                return false;

            try
            {
                while (true)
                {
                    if (ContentsName(group, assetId))
                        return true;

                    long left = m_graceMs - m_waitClock.ElapsedMilliseconds;
                    if (left <= 0)
                        return false;
                    Thread.Sleep((int)Math.Min(m_pollMs, left));
                }
            }
            finally
            {
                m_leaveWait?.Invoke();
            }
        }
    }
}
