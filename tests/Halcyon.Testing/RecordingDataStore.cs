using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Testing
{
    /// <summary>
    /// A region store that remembers which objects were stored, can be told to fail, and can run a hook when a store is called (to make an edit "in the gap" between two persists).
    /// Everything else is the null store's.
    /// </summary>
    public sealed class RecordingDataStore : IRegionDataStore
    {
        private readonly Halcyon.Data.Null.NullDataStore m_inner = new Halcyon.Data.Null.NullDataStore();
        private readonly object m_lock = new object();
        private readonly List<UUID> m_stored = new List<UUID>();
        private int m_calls;

        /// <summary>While true every store of objects throws (a database that is away).</summary>
        public volatile bool Failing;

        /// <summary>The number of calls to store objects (failed ones included).</summary>
        public int StoreCalls
        {
            get { return System.Threading.Volatile.Read(ref m_calls); }
        }

        /// <summary>Runs at the start of each store call, with the call's number (1, 2, ...), before it fails or stores.</summary>
        public Action<int> OnStore;

        public List<UUID> Stored
        {
            get { lock (m_lock) return m_stored.ToList(); }
        }

        public void Initialize(string filename) { m_inner.Initialize(filename); }
        public void Dispose() { m_inner.Dispose(); }

        public void BulkStoreObjects(IEnumerable<SceneObjectGroup> group)
        {
            List<SceneObjectGroup> groups = group.ToList();
            int call = System.Threading.Interlocked.Increment(ref m_calls);
            OnStore?.Invoke(call);
            if (Failing)
                throw new InvalidOperationException("the store is away");
            lock (m_lock)
                m_stored.AddRange(groups.Select(g => g.UUID));
        }

        public void BulkRemoveObjects(IEnumerable<SceneObjectGroup> groups) { m_inner.BulkRemoveObjects(groups); }
        public void RemoveObject(UUID uuid, UUID regionUUID) { m_inner.RemoveObject(uuid, regionUUID); }
        public List<SceneObjectGroup> LoadObjects(UUID regionUUID) { return m_inner.LoadObjects(regionUUID); }
        /// <summary>The terrain the last <see cref="StoreTerrain"/> call stored (a copy), with its revision; null before any.</summary>
        public Tuple<double[,], int> LastTerrain { get { lock (m_lock) return m_terrain; } }

        private Tuple<double[,], int> m_terrain;

        public void StoreTerrain(double[,] terrain, UUID regionID, int revision)
        {
            lock (m_lock)
                m_terrain = Tuple.Create((double[,])terrain.Clone(), revision);
            m_inner.StoreTerrain(terrain, regionID, revision);
        }

        public Tuple<double[,], int> LoadTerrain(UUID regionID) { return m_inner.LoadTerrain(regionID); }
        public void StoreLandObject(ILandObject Parcel) { m_inner.StoreLandObject(Parcel); }
        public void RemoveLandObject(UUID globalID) { m_inner.RemoveLandObject(globalID); }
        public List<LandData> LoadLandObjects(UUID regionUUID) { return m_inner.LoadLandObjects(regionUUID); }
        public void StoreRegionSettings(RegionSettings rs) { System.Threading.Interlocked.Increment(ref m_settingsStores); m_inner.StoreRegionSettings(rs); }
        public RegionSettings LoadRegionSettings(UUID regionUUID) { return m_inner.LoadRegionSettings(regionUUID); }
        public string LoadRegionEnvironmentString(UUID regionID) { return m_inner.LoadRegionEnvironmentString(regionID); }
        public void StoreRegionEnvironmentString(UUID regionID, string data) { m_inner.StoreRegionEnvironmentString(regionID, data); }
        public void RemoveRegionEnvironment(UUID regionID) { m_inner.RemoveRegionEnvironment(regionID); }
        public StoredEnvironment LoadRegionExtEnvironment(UUID regionID) { return m_inner.LoadRegionExtEnvironment(regionID); }
        public void StoreRegionExtEnvironment(StoredEnvironment environment) { m_inner.StoreRegionExtEnvironment(environment); }
        public List<StoredEnvironment> LoadParcelExtEnvironments(UUID regionID) { return m_inner.LoadParcelExtEnvironments(regionID); }
        public void StoreParcelExtEnvironment(StoredEnvironment environment) { m_inner.StoreParcelExtEnvironment(environment); }
        public void RemoveParcelExtEnvironment(UUID parcelID) { m_inner.RemoveParcelExtEnvironment(parcelID); }
        /// <summary>While true every call about the terrain materials throws (a table that cannot be read, a database that is away).</summary>
        public volatile bool TerrainMaterialsFailing;

        /// <summary>The calls to the terrain material methods (failed ones included).</summary>
        public int TerrainMaterialLoads { get { return System.Threading.Volatile.Read(ref m_terrainLoads); } }
        public int TerrainMaterialStores { get { return System.Threading.Volatile.Read(ref m_terrainStores); } }
        public int TerrainMaterialClears { get { return System.Threading.Volatile.Read(ref m_terrainClears); } }

        private int m_terrainLoads;
        private int m_terrainStores;
        private int m_terrainClears;

        /// <summary>The calls to <see cref="StoreRegionSettings"/> (the legacy terrain textures are saved there).</summary>
        public int RegionSettingsStores { get { return System.Threading.Volatile.Read(ref m_settingsStores); } }

        private int m_settingsStores;

        public StoredTerrainMaterials LoadTerrainMaterials(UUID regionID)
        {
            System.Threading.Interlocked.Increment(ref m_terrainLoads);
            if (TerrainMaterialsFailing)
                throw new InvalidOperationException("the terrain materials cannot be read");
            return m_inner.LoadTerrainMaterials(regionID);
        }

        /// <summary>Run at the start of every write of the terrain materials, before it fails or reaches the inner store (a test holds a write in the store with it).</summary>
        public Action BeforeTerrainWrite { get; set; }

        public void StoreTerrainMaterials(UUID regionID, StoredTerrainMaterials value)
        {
            BeforeTerrainWrite?.Invoke();
            System.Threading.Interlocked.Increment(ref m_terrainStores);
            if (TerrainMaterialsFailing)
                throw new InvalidOperationException("the terrain materials cannot be written");
            m_inner.StoreTerrainMaterials(regionID, value);
        }

        public void ClearTerrainMaterials(UUID regionID)
        {
            BeforeTerrainWrite?.Invoke();
            System.Threading.Interlocked.Increment(ref m_terrainClears);
            if (TerrainMaterialsFailing)
                throw new InvalidOperationException("the terrain materials cannot be written");
            m_inner.ClearTerrainMaterials(regionID);
        }

        /// <summary>The region's combat settings as the store has them (null: none stored).</summary>
        public Halcyon.Region.Framework.Interfaces.RegionCombatSettings LoadRegionCombat(UUID regionID) { return m_inner.LoadRegionCombat(regionID); }

        /// <summary>How many times the region's combat settings were written.</summary>
        public int RegionCombatStores { get { return System.Threading.Volatile.Read(ref m_combatStores); } }
        private int m_combatStores;

        /// <summary>While true every write of the combat settings throws (a database that is away).</summary>
        public volatile bool RegionCombatFailing;

        public void StoreRegionCombat(UUID regionID, Halcyon.Region.Framework.Interfaces.RegionCombatSettings settings)
        {
            System.Threading.Interlocked.Increment(ref m_combatStores);
            if (RegionCombatFailing)
                throw new InvalidOperationException("the combat settings cannot be written");
            m_inner.StoreRegionCombat(regionID, settings);
        }

        public void Shutdown() { m_inner.Shutdown(); }

        public void BulkStoreObjectInventories(IEnumerable<KeyValuePair<UUID, IEnumerable<TaskInventoryItem>>> objectInventories, IEnumerable<KeyValuePair<UUID, IEnumerable<UUID>>> deletedInventoryItems)
        {
            m_inner.BulkStoreObjectInventories(objectInventories, deletedInventoryItems);
        }
    }
}
