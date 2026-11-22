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

using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using log4net;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Framework.Serialization;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Data;

namespace Halcyon.Region.CoreModules.World.Archiver
{
    /// <summary>
    /// Prepare to write out an archive.
    /// </summary>
    public class ArchiveWriteRequestPreparation
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        protected Scene m_scene;
        protected Stream m_saveStream;
        protected Guid m_requestId;
        protected bool m_storeAssets = true;
        protected C5.HashSet<UUID> m_allowedCreatorIds = new C5.HashSet<UUID>();

        public bool MustCheckCreatorIds
        {
            get
            {
                return m_allowedCreatorIds.Count > 0;
            }
        }

        public ArchiveWriteRequestPreparation(Scene scene, string savePath, Guid requestId, bool storeAssets, 
            IEnumerable<UUID> allowedCreatorIds) : this(scene, savePath, requestId, storeAssets)
        {
            foreach (UUID creatorId in allowedCreatorIds)
            {
                m_allowedCreatorIds.Add(creatorId);
            }
        }

        /// <summary>
        /// Constructor. The archive is written to a temporary file next to <paramref name="savePath"/> and renamed over it when it is complete (<see cref="AtomicFile"/>), replacing what is there:
        /// a save that fails leaves the old file as it was, and no half-written file is ever under the name.
        /// </summary>
        public ArchiveWriteRequestPreparation(Scene scene, string savePath, Guid requestId, bool storeAssets)
            : this(scene, savePath, requestId, storeAssets, true, default)
        {
        }

        /// <param name="overwrite">Whether the finished file may replace one that is there: false, an existing file stays and the save fails with <see cref="IOException"/> (two saves to one name: one wins).</param>
        /// <param name="cancel">Cancelling abandons the save and removes the temporary file; once the file is in place a cancel changes nothing.</param>
        public ArchiveWriteRequestPreparation(Scene scene, string savePath, Guid requestId, bool storeAssets, bool overwrite, CancellationToken cancel)
        {
            m_scene = scene;
            m_finalPath = Path.GetFullPath(savePath);
            m_tempPath = AtomicFile.TemporaryPathFor(m_finalPath);
            m_overwrite = overwrite;
            m_cancel = cancel;
            m_saveStream = new GZipStream(new FileStream(m_tempPath, FileMode.CreateNew), CompressionMode.Compress);
            m_requestId = requestId;
            m_storeAssets = storeAssets;
        }

        /// <summary>The creators whose assets the archive may carry (a portable archive): empty means every creator.</summary>
        public void AllowCreators(IEnumerable<UUID> creatorIds)
        {
            foreach (UUID creatorId in creatorIds)
                m_allowedCreatorIds.Add(creatorId);
        }

        /// <summary>
        /// Completes when the archive is written and, for a file, in place under its name; faults with the error that stopped it, and is cancelled when it was cancelled first. Set by
        /// <see cref="ArchiveRegion"/>, possibly before it returns (an archive with no assets is finished at once).
        /// </summary>
        public Task<ArchiveSaveResult> Completion
        {
            get { return m_completion.Task; }
        }

        private readonly string m_finalPath;
        private readonly string m_tempPath;
        private readonly bool m_overwrite = true;
        private readonly CancellationToken m_cancel;
        private readonly TaskCompletionSource<ArchiveSaveResult> m_completion = new TaskCompletionSource<ArchiveSaveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object m_gate = new object();
        private TarArchiveWriter m_archiveWriter;
        private volatile bool m_aborted;
        private bool m_committed;

        /// <summary>Abandons the save: closes the stream, removes the temporary file. Does nothing once the file is in place.</summary>
        private void Abort()
        {
            lock (m_gate)
            {
                if (m_committed || m_aborted)
                    return;
                m_aborted = true;
            }

            try
            {
                if (m_archiveWriter != null)
                    m_archiveWriter.Close();
                else
                    m_saveStream.Dispose();
            }
            catch (Exception e)
            {
                m_log.DebugFormat("[ARCHIVER]: Closing an abandoned archive: {0}", e.GetType().Name);
            }

            AtomicFile.Discard(m_tempPath);
        }
        
        /// <summary>
        /// Constructor.
        /// </summary>
        /// <param name="scene"></param>
        /// <param name="saveStream">The stream to which to save data.</param>
        /// <param name="requestId">The id associated with this request</param>
        public ArchiveWriteRequestPreparation(Scene scene, Stream saveStream, Guid requestId)
        {
            m_scene = scene;
            m_saveStream = saveStream;
            m_requestId = requestId;
        }

        private bool ExportIsAllowed(UUID creatorId)
        {
            if (m_allowedCreatorIds.IsEmpty)
            {
                return true;
            }
            else
            {
                return m_allowedCreatorIds.Contains(creatorId);
            }
        }

        protected void AddObjectUsersToList(List<UUID> userlist, SceneObjectGroup grp)
        {
            foreach (SceneObjectPart part in grp.GetParts())
            {
                if (!userlist.Contains(part.OwnerID))
                    userlist.Add(part.OwnerID);
                if (!userlist.Contains(part.CreatorID))
                    userlist.Add(part.CreatorID);
                foreach (TaskInventoryItem item in part.TaskInventory.Values)
                {
                    if (!userlist.Contains(item.CreatorID))
                        userlist.Add(item.CreatorID);
                }
            }
        }

        /// <summary>
        /// Archive the region requested.
        /// </summary>
        /// <exception cref="System.IO.IOException">if there was an io problem with creating the file</exception>
        public void ArchiveRegion()
        {
            CancellationTokenRegistration registration = default;
            try
            {
                m_cancel.ThrowIfCancellationRequested();
                registration = m_cancel.Register(() =>
                {
                    // Once the file is in place (m_committed, set under m_gate together with the result) a cancel changes nothing: neither the file nor what the save reports.
                    bool committed;
                    lock (m_gate)
                        committed = m_committed;
                    Abort();
                    if (!committed)
                        m_completion.TrySetCanceled(m_cancel);
                });
                ArchiveRegionCore();
            }
            catch (OperationCanceledException)
            {
                Abort();
                m_completion.TrySetCanceled(m_cancel);
                throw;
            }
            catch (Exception e)
            {
                Abort();
                m_completion.TrySetException(e);
                throw;
            }
            finally
            {
                // A save still waiting for assets keeps its registration until it ends: the registration is released when the completion is.
                if (m_completion.Task.IsCompleted)
                    registration.Dispose();
                else
                    m_completion.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);
            }
        }

        private void ArchiveRegionCore()
        {
            Dictionary<UUID, int> assetUuids = new Dictionary<UUID, int>();

            List<EntityBase> entities = m_scene.GetEntities();
            List<SceneObjectGroup> sceneObjects = new List<SceneObjectGroup>();
            List<UUID> userlist = new List<UUID>();

            // Filter entities so that we only have scene objects.
            // FIXME: Would be nicer to have this as a proper list in SceneGraph, since lots of methods
            // end up having to do this
            foreach (EntityBase entity in entities)
            {
                if (entity is SceneObjectGroup)
                {
                    SceneObjectGroup sceneObject = (SceneObjectGroup)entity;

                    // If storing assets, assume cross-grid and include the user list file
                    if (m_storeAssets)
                    {
                        AddObjectUsersToList(userlist, sceneObject);
                    }
                    if (MustCheckCreatorIds)
                    {
                        bool failedCreatorCheck = false;
                        foreach (SceneObjectPart part in sceneObject.GetParts())
                        {
                            if (!ExportIsAllowed(part.CreatorID))
                            {
                                failedCreatorCheck = true;
                                break;
                            }
                        }

                        if (failedCreatorCheck)
                        {
                            continue;
                        }
                    }

                    if (!sceneObject.IsDeleted && !sceneObject.IsAttachment)
                        sceneObjects.Add(sceneObject);
                }
            }

            if (m_storeAssets)
            {
                UuidGatherer assetGatherer = new UuidGatherer(m_scene.CommsManager.AssetCache);

                foreach (SceneObjectGroup sceneObject in sceneObjects)
                {
                    assetGatherer.GatherAssetUuids(sceneObject, assetUuids);
                }
            }

            // Make sure that we also request terrain texture assets
            RegionSettings regionSettings = m_scene.RegionInfo.RegionSettings;

            if (m_storeAssets)
            {
                if (regionSettings.TerrainTexture1 != RegionSettings.DEFAULT_TERRAIN_TEXTURE_1)
                    assetUuids[regionSettings.TerrainTexture1] = 1;

                if (regionSettings.TerrainTexture2 != RegionSettings.DEFAULT_TERRAIN_TEXTURE_2)
                    assetUuids[regionSettings.TerrainTexture2] = 1;

                if (regionSettings.TerrainTexture3 != RegionSettings.DEFAULT_TERRAIN_TEXTURE_3)
                    assetUuids[regionSettings.TerrainTexture3] = 1;

                if (regionSettings.TerrainTexture4 != RegionSettings.DEFAULT_TERRAIN_TEXTURE_4)
                    assetUuids[regionSettings.TerrainTexture4] = 1;
            }

            // The terrain's PBR materials, the textures inside them and the textures each override names (brief 61, ADR 0043 point 9).
            if (m_storeAssets)
            {
                UuidGatherer terrainGatherer = new UuidGatherer(m_scene.CommsManager.AssetCache);
                UUID[] terrainMaterials = m_scene.TerrainMaterials.Ids();
                if (terrainMaterials != null)
                {
                    foreach (UUID material in terrainMaterials)
                        terrainGatherer.GatherAssetUuids(material, AssetType.Material, assetUuids);
                }
                foreach (Halcyon.Framework.Materials.GltfOverride terrainOverride in m_scene.TerrainMaterials.Overrides())
                {
                    foreach (Guid texture in new[] { terrainOverride.BaseColorTexture, terrainOverride.NormalTexture, terrainOverride.MetallicRoughnessTexture, terrainOverride.EmissiveTexture }
                        .Where(t => t.HasValue && t.Value != Guid.Empty && t.Value != Halcyon.Framework.Materials.GltfOverride.OverrideToNoTexture).Select(t => t.Value))
                        assetUuids[new UUID(texture)] = 1;
                }
            }

            if (MustCheckCreatorIds)
            {
                int originalCount = assetUuids.Count;

                m_log.DebugFormat(
                    "[ARCHIVER]: Filtering {0} asset IDs for {1} allowed creators",
                    originalCount, m_allowedCreatorIds.Count);

                C5.HashSet<UUID> assetsCreatedByAllowedUsers = this.CollectCreatedAssetIdsFromUserInventories();

                IEnumerable<UUID> uuids = new List<UUID>(assetUuids.Keys);
                assetUuids.Clear();

                foreach (UUID assetId in uuids)
                {
                    if (assetsCreatedByAllowedUsers.Contains(assetId))
                    {
                        assetUuids.Add(assetId, 1);
                    }
                }

                m_log.DebugFormat(
                    "[ARCHIVER]: Allowing export of {0} of {1} assets",
                    assetUuids.Count, originalCount);
            }

            m_log.DebugFormat(
                "[ARCHIVER]: {0} scene objects to serialize requiring save of {1} assets",
                sceneObjects.Count, assetUuids.Count);

            TarArchiveWriter archiveWriter = new TarArchiveWriter(m_saveStream);
            m_archiveWriter = archiveWriter;
            
            // Asynchronously request all the assets required to perform this archive operation
            ArchiveWriteRequestExecution awre
                = new ArchiveWriteRequestExecution(
                    sceneObjects,
                    m_scene.RequestModuleInterface<ITerrainModule>(),
                    m_scene.RequestModuleInterface<IRegionSerializerModule>(),
                    m_scene,
                    archiveWriter,
                    m_requestId);

            // Write out archive.xml control file first
            archiveWriter.WriteFile(ArchiveConstants.CONTROL_FILE_PATH, awre.CreateControlFile(assetUuids.Count > 0));
            m_log.InfoFormat("[ARCHIVER]: Added {0} control file to archive.", ArchiveConstants.CONTROL_FILE_PATH);

            // Now include the user list file (only if assets are being saved and it produced a list).
            if (userlist.Count > 0)
            {
                StringBuilder sb = new StringBuilder();
                foreach (UUID id in userlist)
                {
                    String name = m_scene.CommsManager.UserService.Key2Name(id, false);
                    if (!String.IsNullOrWhiteSpace(name))
                        sb.AppendFormat("{0} {1}{2}", id, name, Environment.NewLine);
                }
                String userlistContents = sb.ToString();
                if (!String.IsNullOrWhiteSpace(userlistContents))
                {
                    archiveWriter.WriteFile(ArchiveConstants.USERLIST_FILE_PATH, userlistContents);
                    m_log.InfoFormat("[ARCHIVER]: Added {0} file to archive.", ArchiveConstants.USERLIST_FILE_PATH);
                }
            }

            new AssetsRequest(
                new AssetsArchiver(archiveWriter, m_scene, () => m_aborted), assetUuids.Keys, 
                m_scene.CommsManager.AssetCache, (found, notFound) => FinishArchive(awre, found, notFound)).Execute();
        }

        /// <summary>Everything but the assets is written; puts the file in place and completes the request (or discards it, if the save was abandoned or failed).</summary>
        private void FinishArchive(ArchiveWriteRequestExecution awre, ICollection<UUID> found, ICollection<UUID> notFound)
        {
            try
            {
                if (m_aborted)
                    return;
                m_cancel.ThrowIfCancellationRequested();

                int objects = awre.ReceivedAllAssets(found, notFound, m_cancel);

                lock (m_gate)
                {
                    // The point of no return: from here a cancel changes nothing, the file is in place.
                    if (m_aborted)
                        return;
                    if (m_tempPath != null)
                        AtomicFile.Publish(m_tempPath, m_finalPath, m_overwrite);
                    m_committed = true;
                    // The result is set under the same lock: a cancel that comes after the file is in place finds it committed and completed, never "cancelled" with the file under its name.
                    m_completion.TrySetResult(new ArchiveSaveResult(objects, found.Count, notFound.Count));
                }

                awre.TriggerSaved();
            }
            catch (OperationCanceledException)
            {
                Abort();
                m_completion.TrySetCanceled(m_cancel);
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[ARCHIVER]: Terminating archive creation with {0}", e);
                Abort();
                m_completion.TrySetException(e);
            }
        }

        private C5.HashSet<UUID> CollectCreatedAssetIdsFromUserInventories()
        {
            C5.HashSet<UUID> retAssets = new C5.HashSet<UUID>();

            foreach (UUID creatorId in m_allowedCreatorIds)
            {
                this.CollectCreatedAssetIdsFromUserInventory(creatorId, retAssets);
            }

            return retAssets;
        }

        private void CollectCreatedAssetIdsFromUserInventory(UUID creatorId, C5.HashSet<UUID> retAssets)
        {
            InventoryProviders selector = ProviderRegistry.Instance.Get<InventoryProviders>();
            IInventoryStorage provider = selector.GetProvider();

            List<InventoryFolderBase> skel = provider.GetInventorySkeleton(creatorId);
            foreach (InventoryFolderBase folder in skel)
            {
                InventoryFolderBase fullFolder = provider.GetFolder(folder.ID);
                foreach (InventoryItemBase item in fullFolder.Items)
                {
                    if (m_allowedCreatorIds.Contains(item.CreatorIdAsUuid))
                    {
                        retAssets.Add(item.AssetID);
                    }
                }
            }
        }
    }
}
