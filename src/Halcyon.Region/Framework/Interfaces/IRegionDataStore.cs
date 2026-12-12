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
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using System;

namespace Halcyon.Region.Framework.Interfaces
{
    public interface IRegionDataStore
    {
        /// <summary>
        /// Initializes the data storage engine
        /// </summary>
        /// <param name="filename">The file to save the database to (may not be applicable).  Alternatively,
        /// a connection string for the database</param>
        void Initialize(string filename);

        /// <summary>
        /// Dispose the database
        /// </summary>
        void Dispose();

        /// <summary>
        /// Efficiently stores a group of objects
        /// </summary>
        /// <param name="group"></param>
        void BulkStoreObjects(IEnumerable<SceneObjectGroup> group);

        /// <summary>
        /// Efficiently removes a group of objects
        /// </summary>
        /// <param name="groups"></param>
        void BulkRemoveObjects(IEnumerable<SceneObjectGroup> groups);

        /// <summary>
        /// Entirely removes the object, including inventory
        /// </summary>
        /// <param name="uuid"></param>
        /// <param name="regionUUID"></param>
        /// <returns></returns>
        void RemoveObject(UUID uuid, UUID regionUUID);

        /// <summary>
        /// Store a prim's inventory
        /// </summary>
        /// <returns></returns>
        //void StorePrimInventory(UUID primID, ICollection<TaskInventoryItem> items);

        /// <summary>
        /// Load persisted objects from region storage.
        /// </summary>
        /// <param name="regionUUID">the Region UUID</param>
        /// <returns>List of loaded groups</returns>        
        List<SceneObjectGroup> LoadObjects(UUID regionUUID);

        /// <summary>
        /// Store a terrain revision in region storage
        /// </summary>
        /// <param name="ter">HeightField data</param>
        /// <param name="regionID">region UUID</param>      
        void StoreTerrain(double[,] terrain, UUID regionID, int revision);
        
        /// <summary>
        /// Load the latest terrain revision from region storage
        /// </summary>
        /// <param name="regionID">the region UUID</param>
        /// <returns>Heightfield data</returns>        
        Tuple<double[,], int> LoadTerrain(UUID regionID);

        /// <summary>Stores the parcel: its land row, its access list and its privacy settings (a row of <c>parcel_privacy</c> only when one is off, none when all three are on).</summary>
        void StoreLandObject(ILandObject Parcel);
        
        /// <summary>
        /// <list type="bullet">
        /// <item>delete from land where UUID=globalID</item>
        /// <item>delete from landaccesslist where LandUUID=globalID</item>
        /// <item>delete from parcel_privacy where parcel_id=globalID</item>
        /// </list>
        /// </summary>
        /// <param name="globalID"></param>     
        void RemoveLandObject(UUID globalID);
        
        /// <summary>The region's parcels, each with its privacy settings (a parcel with no row is open); the rows of the region that no parcel has are removed.</summary>
        List<LandData> LoadLandObjects(UUID regionUUID);

        void StoreRegionSettings(RegionSettings rs);
        RegionSettings LoadRegionSettings(UUID regionUUID);

        string LoadRegionEnvironmentString(UUID regionID);
        void StoreRegionEnvironmentString(UUID regionID, string data);
        void RemoveRegionEnvironment(UUID regionID);

        /// <summary>The region's extended (EEP) environment, or null when none was ever stored (database region upgrade 2: <c>region_environment</c>).</summary>
        StoredEnvironment LoadRegionExtEnvironment(UUID regionID);

        /// <summary>Writes the region's extended environment (insert or replace); the caller sets <see cref="StoredEnvironment.Version"/>.</summary>
        void StoreRegionExtEnvironment(StoredEnvironment environment);

        /// <summary>Every parcel environment of the region (<c>parcel_environment</c>), the rows that hold no day cycle included (they carry the version).</summary>
        List<StoredEnvironment> LoadParcelExtEnvironments(UUID regionID);

        /// <summary>Writes one parcel's extended environment (insert or replace).</summary>
        void StoreParcelExtEnvironment(StoredEnvironment environment);

        /// <summary>Deletes a parcel's row; called when the parcel itself is removed.</summary>
        void RemoveParcelExtEnvironment(UUID parcelID);
        /// <summary>The region's terrain PBR materials and overrides, or null when no row was ever stored (database region upgrade 4: <c>region_terrain_materials</c>). Throws when the table cannot be read.</summary>
        StoredTerrainMaterials LoadTerrainMaterials(UUID regionID);

        /// <summary>Writes the region's terrain materials and overrides in one statement (insert or replace); never touches <c>regionsettings</c>.</summary>
        void StoreTerrainMaterials(UUID regionID, StoredTerrainMaterials value);

        /// <summary>Deletes the region's row (no set and no override: textures, as before).</summary>
        void ClearTerrainMaterials(UUID regionID);

        /// <summary>The region's combat settings, or null when no row was ever stored (database region upgrade 8: <c>regioncombat</c>); null means every default and the "entirely damage-enabled" switch off. Throws when the table cannot be read.</summary>
        RegionCombatSettings LoadRegionCombat(UUID regionID);

        /// <summary>Writes the region's combat settings in one statement (insert or replace); never touches <c>regionsettings</c> (ADR 0047: a region of the previous minor writes that row whole).</summary>
        void StoreRegionCombat(UUID regionID, RegionCombatSettings settings);

        void Shutdown();

        void BulkStoreObjectInventories(IEnumerable<KeyValuePair<UUID, IEnumerable<TaskInventoryItem>>> objectInventories,
            IEnumerable<KeyValuePair<UUID, IEnumerable<UUID>>> deletedInventoryItems);
    }
}
