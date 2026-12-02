// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Framework.Materials;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;
using log4net;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>What a change to the region's terrain materials came to.</summary>
    public enum TerrainChange
    {
        /// <summary>The change would change nothing: nothing was written.</summary>
        Unchanged,
        /// <summary>Stored and held in memory.</summary>
        Changed,
        /// <summary>Refused (not a valid set, or the feature is unavailable) or the store failed: memory is as it was.</summary>
        Failed,
    }

    /// <summary>
    /// The region's four terrain PBR materials and the overrides of the four slots, in memory and in their one row (handoff brief 61 stage T2, ADR 0043 points 1 and 3; model:
    /// <see cref="GltfMaterialService"/>). Loaded when the region starts and <b>never read per request</b>; the one writer of the row of <c>region_terrain_materials</c> (the store first, then the
    /// memory swapped: a store failure leaves the memory as it was and is reported to the caller). A change that changes nothing writes nothing. It holds <b>no permission and no
    /// asset rule</b>: whoever calls it has checked who may and which assets (<see cref="MaterialAssetUse.MayNameOnLand"/>). It never touches <c>regionsettings</c>: the legacy terrain textures
    /// are the region's own and never hold a material id.
    /// <para>
    /// Two locks, as <c>EnvironmentState</c> has (review of brief 61 stage b). <c>m_lock</c> guards the published state and a reader holds it for a copy, never across a store write: the handshake of every
    /// login and every broadcast and the <c>ModifyRegion</c> GET read here, and a slow database must not stall them. <c>m_writeLock</c> serialises the changes (and <see cref="Load"/>, so a reload cannot
    /// interleave with a write: a change that started from the state a reload replaced cannot publish over it): a change reads the state it starts from, prepares the new state, writes the store with no
    /// reader waiting and only then publishes under <c>m_lock</c>. A change is visible only after it is stored; a store failure publishes nothing.
    /// </para>
    /// </summary>
    public sealed class TerrainMaterialService
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private readonly Scene m_scene;
        private readonly object m_lock = new object();
        private readonly object m_writeLock = new object();
        private UUID[] m_ids;
        private List<GltfOverride> m_overrides = new List<GltfOverride>();
        private bool m_available;

        public TerrainMaterialService(Scene scene)
        {
            m_scene = scene;
        }

        /// <summary>
        /// True when the region's table could be read when the region started: terrain materials are offered, announced and stored only then. A region whose database has not had region upgrade 4
        /// is unavailable, with one error line that says what to run, and everything else about it is as before.
        /// </summary>
        public bool Available
        {
            get { lock (m_lock) return m_available; }
        }

        /// <summary>True when the region has a set of four materials (all four ids non-null).</summary>
        public bool HasMaterials
        {
            get { lock (m_lock) return m_ids != null; }
        }

        private IRegionDataStore Store { get { return m_scene.StorageManager?.DataStore; } }

        /// <summary>
        /// Reads the region's row. A table that cannot be read is <b>one</b> error line that says to run <c>hc-database --upgrade --type rdb</c> and <see cref="Available"/> false (the exception's type
        /// only: never its text). Returns <see cref="Available"/>.
        /// </summary>
        public bool Load()
        {
            lock (m_writeLock)
            {
                StoredTerrainMaterials stored;
                try
                {
                    IRegionDataStore store = Store;
                    if (store == null)
                        throw new InvalidOperationException("no region store");
                    stored = store.LoadTerrainMaterials(m_scene.RegionInfo.RegionID);
                }
                catch (Exception e)
                {
                    lock (m_lock)
                    {
                        m_available = false;
                        m_ids = null;
                        m_overrides = new List<GltfOverride>();
                    }
                    m_log.ErrorFormat("[TERRAIN MATERIALS]: The terrain material table of region {0} could not be read ({1}). Terrain PBR is off for this region. Run 'hc-database --upgrade --type rdb' on its database.",
                        m_scene.RegionInfo.RegionID, e.GetType().Name);
                    return false;
                }

                UUID[] ids = stored != null && stored.HasMaterials ? (UUID[])stored.Materials.Clone() : null;
                List<GltfOverride> overrides = stored == null ? new List<GltfOverride>() : stored.Overrides.Select(o => o.Copy()).ToList();
                lock (m_lock)
                {
                    m_available = true;
                    m_ids = ids;
                    m_overrides = overrides;
                }
                return true;
            }
        }

        /// <summary>A copy of the four material ids, or null when the region has no set.</summary>
        public UUID[] Ids()
        {
            lock (m_lock)
                return m_ids == null ? null : (UUID[])m_ids.Clone();
        }

        /// <summary>True when the region's current set has this id in any slot (the null id is never held).</summary>
        public bool Holds(UUID id)
        {
            lock (m_lock)
                return id != UUID.Zero && m_ids != null && Array.IndexOf(m_ids, id) >= 0;
        }

        /// <summary>Copies of the overrides, the slot in <see cref="GltfOverride.Face"/>, in slot order (held whether or not the region has a set).</summary>
        public List<GltfOverride> Overrides()
        {
            lock (m_lock)
                return m_overrides.Select(o => o.Copy()).ToList();
        }

        /// <summary>Makes <paramref name="ids"/> the set (all four non-null ids, or it is refused), keeping the overrides.</summary>
        public TerrainChange SetMaterials(UUID[] ids)
        {
            if (!IsSet(ids))
                return TerrainChange.Failed;
            UUID[] set = (UUID[])ids.Clone();
            return Change((current, overrides) => (set, overrides));
        }

        /// <summary>Makes <paramref name="overrides"/> the overrides (each normalised on a copy; a slot of 4 or more, an empty record and a repeated slot are left out), keeping the set.</summary>
        public TerrainChange SetOverrides(IReadOnlyList<GltfOverride> overrides)
        {
            List<GltfOverride> clean = StoredTerrainMaterials.Sanitise(overrides);
            return Change((current, overrides) => (current, clean));
        }

        /// <summary>Removes the set and the overrides, and the row.</summary>
        public TerrainChange Clear()
        {
            return Change((current, overrides) => (null, new List<GltfOverride>()));
        }

        /// <summary>Replaces the set (null for none) and the overrides together, in one write (an archive's entry).</summary>
        public TerrainChange Replace(UUID[] ids, IReadOnlyList<GltfOverride> overrides)
        {
            if (ids != null && !IsSet(ids))
                return TerrainChange.Failed;
            List<GltfOverride> clean = StoredTerrainMaterials.Sanitise(overrides);
            UUID[] set = ids == null ? null : (UUID[])ids.Clone();
            return Change((current, overrides) => (set, clean));
        }

        private static bool IsSet(UUID[] ids)
        {
            return ids != null && ids.Length == StoredTerrainMaterials.Slots && ids.All(id => id != UUID.Zero);
        }

        // The one writer. Under the write lock only: it reads the published state (nothing else changes it), asks <paramref name="next"/> for the whole new state, writes the store with m_lock free and
        // publishes under m_lock.
        private TerrainChange Change(Func<UUID[], List<GltfOverride>, (UUID[] Ids, List<GltfOverride> Overrides)> next)
        {
            lock (m_writeLock)
            {
                UUID[] currentIds;
                List<GltfOverride> currentOverrides;
                lock (m_lock)
                {
                    if (!m_available)
                        return TerrainChange.Failed;
                    currentIds = m_ids;
                    currentOverrides = m_overrides;
                }

                (UUID[] ids, List<GltfOverride> overrides) = next(currentIds, currentOverrides);
                bool sameIds = (currentIds == null && ids == null) || (currentIds != null && ids != null && currentIds.SequenceEqual(ids));
                if (sameIds && currentOverrides.SequenceEqual(overrides))
                    return TerrainChange.Unchanged;

                StoredTerrainMaterials value = new StoredTerrainMaterials { Materials = ids, Overrides = overrides };
                try
                {
                    IRegionDataStore store = Store;
                    if (store == null)
                        throw new InvalidOperationException("no region store");
                    if (value.IsEmpty)
                        store.ClearTerrainMaterials(m_scene.RegionInfo.RegionID);
                    else
                        store.StoreTerrainMaterials(m_scene.RegionInfo.RegionID, value);
                }
                catch (Exception e)
                {
                    // The type only, never the text (it may carry a connection string), and no ids.
                    m_log.WarnFormat("[TERRAIN MATERIALS]: The terrain materials of region {0} could not be stored ({1}): nothing changed", m_scene.RegionInfo.RegionID, e.GetType().Name);
                    return TerrainChange.Failed;
                }

                lock (m_lock)
                {
                    m_ids = ids;
                    m_overrides = overrides;
                }
                return TerrainChange.Changed;
            }
        }
    }
}
