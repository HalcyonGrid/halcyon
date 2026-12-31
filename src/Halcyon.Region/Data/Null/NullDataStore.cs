/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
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
using System.Linq;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using System;

namespace Halcyon.Data.Null
{
    /// <summary>
    /// NULL DataStore, do not store anything (but the extended environments, which it keeps in memory)
    /// </summary>
    public class NullDataStore : IRegionDataStore
    {
        public void Initialize(string dbfile)
        {
            return;
        }

        public void Dispose()
        {
        }

        public void StoreRegionSettings(RegionSettings rs)
        {
        }

        public RegionSettings LoadRegionSettings(UUID regionUUID)
        {
            return null;
        }

        public void RemoveObject(UUID obj, UUID regionUUID)
        {
        }

        // see IRegionDatastore

        public List<SceneObjectGroup> LoadObjects(UUID regionUUID)
        {
            return new List<SceneObjectGroup>();
        }

        public void StoreTerrain(double[,] ter, UUID regionID, int rev)
        {
        }

        public Tuple<double[,], int> LoadTerrain(UUID regionID)
        {
            return null;
        }

        public void RemoveLandObject(UUID globalID)
        {
        }

        public void StoreLandObject(ILandObject land)
        {
        }

        public List<LandData> LoadLandObjects(UUID regionUUID)
        {
            return new List<LandData>();
        }

        public void Shutdown()
        {
        }

        #region IRegionDataStore Members


        public void BulkStoreObjects(IEnumerable<SceneObjectGroup> group)
        {
            throw new System.NotImplementedException();
        }

        #endregion

        #region IRegionDataStore Members


        public void BulkRemoveObjects(IEnumerable<SceneObjectGroup> groups)
        {
            throw new System.NotImplementedException();
        }

        #endregion

        #region IRegionDataStore Members


        public void BulkStoreObjectInventories(IEnumerable<KeyValuePair<UUID, IEnumerable<TaskInventoryItem>>> objectInventories)
        {
            throw new System.NotImplementedException();
        }

        #endregion

        #region IRegionDataStore Members


        public void BulkStoreObjectInventories(IEnumerable<KeyValuePair<UUID, IEnumerable<TaskInventoryItem>>> objectInventories, IEnumerable<KeyValuePair<UUID, IEnumerable<UUID>>> deletedInventoryItems)
        {
            
        }

        // The legacy Windlight settings are kept in memory too, as the extended environments are below.
        private readonly Dictionary<UUID, string> m_legacyEnvironments = new Dictionary<UUID, string>();

        public string LoadRegionEnvironmentString(UUID regionID)
        {
            lock (m_legacyEnvironments)
                return m_legacyEnvironments.TryGetValue(regionID, out string text) ? text : null;
        }
        public void StoreRegionEnvironmentString(UUID regionID, string data)
        {
            lock (m_legacyEnvironments)
                m_legacyEnvironments[regionID] = data;
        }

        public void RemoveRegionEnvironment(UUID regionID)
        {
            lock (m_legacyEnvironments)
                m_legacyEnvironments.Remove(regionID);
        }

        // The extended (EEP) environments are kept in memory: a region with no database still answers what was set, until it restarts.
        private readonly object m_environmentLock = new object();
        private readonly Dictionary<UUID, StoredEnvironment> m_regionEnvironments = new Dictionary<UUID, StoredEnvironment>();
        private readonly Dictionary<UUID, StoredEnvironment> m_parcelEnvironments = new Dictionary<UUID, StoredEnvironment>();

        public StoredEnvironment LoadRegionExtEnvironment(UUID regionID)
        {
            lock (m_environmentLock)
                return m_regionEnvironments.TryGetValue(regionID, out StoredEnvironment found) ? found.Clone() : null;
        }

        public void StoreRegionExtEnvironment(StoredEnvironment environment)
        {
            lock (m_environmentLock)
                m_regionEnvironments[environment.RegionId] = environment.Clone();
        }

        public List<StoredEnvironment> LoadParcelExtEnvironments(UUID regionID)
        {
            lock (m_environmentLock)
                return m_parcelEnvironments.Values.Where(e => e.RegionId == regionID).Select(e => e.Clone()).ToList();
        }

        public void StoreParcelExtEnvironment(StoredEnvironment environment)
        {
            lock (m_environmentLock)
                m_parcelEnvironments[environment.ParcelId] = environment.Clone();
        }

        public void RemoveParcelExtEnvironment(UUID parcelID)
        {
            lock (m_environmentLock)
                m_parcelEnvironments.Remove(parcelID);
        }

        private readonly Dictionary<UUID, StoredTerrainMaterials> m_terrainMaterials = new Dictionary<UUID, StoredTerrainMaterials>();

        public StoredTerrainMaterials LoadTerrainMaterials(UUID regionID)
        {
            lock (m_terrainMaterials)
                return m_terrainMaterials.TryGetValue(regionID, out StoredTerrainMaterials found) ? found.Clone() : null;
        }

        public void StoreTerrainMaterials(UUID regionID, StoredTerrainMaterials value)
        {
            lock (m_terrainMaterials)
                m_terrainMaterials[regionID] = value.Clone();
        }

        public void ClearTerrainMaterials(UUID regionID)
        {
            lock (m_terrainMaterials)
                m_terrainMaterials.Remove(regionID);
        }

        private readonly Dictionary<UUID, RegionCombatSettings> m_regionCombat = new Dictionary<UUID, RegionCombatSettings>();

        public RegionCombatSettings LoadRegionCombat(UUID regionID)
        {
            lock (m_regionCombat)
                return m_regionCombat.TryGetValue(regionID, out RegionCombatSettings found) ? found.Clone() : null;
        }

        public void StoreRegionCombat(UUID regionID, RegionCombatSettings settings)
        {
            lock (m_regionCombat)
                m_regionCombat[regionID] = settings.Clone();
        }

        #endregion
    }
}
