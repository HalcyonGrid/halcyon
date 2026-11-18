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
        public void StoreTerrain(double[,] terrain, UUID regionID, int revision) { m_inner.StoreTerrain(terrain, regionID, revision); }
        public Tuple<double[,], int> LoadTerrain(UUID regionID) { return m_inner.LoadTerrain(regionID); }
        public void StoreLandObject(ILandObject Parcel) { m_inner.StoreLandObject(Parcel); }
        public void RemoveLandObject(UUID globalID) { m_inner.RemoveLandObject(globalID); }
        public List<LandData> LoadLandObjects(UUID regionUUID) { return m_inner.LoadLandObjects(regionUUID); }
        public void StoreRegionSettings(RegionSettings rs) { m_inner.StoreRegionSettings(rs); }
        public RegionSettings LoadRegionSettings(UUID regionUUID) { return m_inner.LoadRegionSettings(regionUUID); }
        public string LoadRegionEnvironmentString(UUID regionID) { return m_inner.LoadRegionEnvironmentString(regionID); }
        public void StoreRegionEnvironmentString(UUID regionID, string data) { m_inner.StoreRegionEnvironmentString(regionID, data); }
        public void RemoveRegionEnvironment(UUID regionID) { m_inner.RemoveRegionEnvironment(regionID); }
        public void Shutdown() { m_inner.Shutdown(); }

        public void BulkStoreObjectInventories(IEnumerable<KeyValuePair<UUID, IEnumerable<TaskInventoryItem>>> objectInventories, IEnumerable<KeyValuePair<UUID, IEnumerable<UUID>>> deletedInventoryItems)
        {
            m_inner.BulkStoreObjectInventories(objectInventories, deletedInventoryItems);
        }
    }
}
