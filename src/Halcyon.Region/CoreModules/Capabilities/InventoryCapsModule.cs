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
 *     * Neither the name of the OpenSimulator Project nor the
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
using System.Reflection;
using System.Text;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

using log4net;
using Halcyon.Configuration;

using LibreMetaverse;
using LibreMetaverse.Messages.Linden;
using LibreMetaverse.StructuredData;
using LibreMetaverse.Assets;

using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Framework.Communications.Capabilities;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;

using Halcyon.Physics.Manager;

using Caps = Halcyon.Framework.Communications.Capabilities.Caps;
using OSDMap = LibreMetaverse.StructuredData.OSDMap;
using OSDArray = LibreMetaverse.StructuredData.OSDArray;

namespace Halcyon.Region.CoreModules.Capabilities
{
    public delegate void UpLoadedAsset(
        string assetName, string description, UUID assetID, UUID inventoryItem, UUID parentFolder,
        byte[] data, string inventoryType, string assetType, PermissionMask nextOwnerPerm, PermissionMask groupPerm, PermissionMask everyonePerm);

    public delegate UpdateItemResponse UpdateItem(UUID itemID, byte[] data);

    public delegate UpdateItemResponse UpdateTaskScript(UUID itemID, UUID primID, bool isScriptRunning, byte[] data); 

    public class InventoryCapsModule : INonSharedRegionModule
    {

        private static readonly ILog m_log =
            LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private Scene m_Scene;

        #region INonSharedRegionModule

        public string Name
        {
            get { return "InventoryCapsModule"; }
        }

        public Type ReplaceableInterface
        {
            get { return null; }
        }

        public void Initialize(IConfigSource source)
        {
        }

        public void Close()
        {
        }

        public void AddRegion(Scene scene)
        {
            m_Scene = scene;
        }

        public void RemoveRegion(Scene scene)
        {
            m_Scene.EventManager.OnRegisterCaps -= OnRegisterCaps;
            m_Scene.EventManager.OnDeregisterCaps -= OnDeregisterCaps;
        }

        public void RegionLoaded(Scene scene)
        {
            m_Scene.EventManager.OnRegisterCaps += OnRegisterCaps;
            m_Scene.EventManager.OnDeregisterCaps += OnDeregisterCaps;
        }

        public void PostInitialize()
        {
        }

        #endregion

        private Dictionary<UUID, InventoryCapsHandler> m_userInventoryHandlers = new Dictionary<UUID, InventoryCapsHandler>();

        private void OnRegisterCaps(UUID agentID, Caps caps)
        {
            InventoryCapsHandler handler = new InventoryCapsHandler(m_Scene, agentID, caps);
            handler.RegisterHandlers();

            lock (m_userInventoryHandlers)
            {
                m_userInventoryHandlers[agentID] = handler;
            }
        }

        private void OnDeregisterCaps(UUID agentID, Caps caps)
        {
            InventoryCapsHandler handler;
            lock (m_userInventoryHandlers)
            {
                if (m_userInventoryHandlers.TryGetValue(agentID, out handler))
                {
                    m_userInventoryHandlers.Remove(agentID);
                }
            }

            if (handler != null)
            {
                handler.Close();
            }
        }



        protected class InventoryCapsHandler
        {
            private static readonly string m_notecardUpdatePath = "0004/";
            private static readonly string m_notecardTaskUpdatePath = "0005/";
            private static readonly string m_taskNotecardUpdatePath = "0006/";

            private UUID m_agentID;
            private Caps m_Caps;
            private Scene m_Scene;
            private IHttpServer m_httpServer;
            private string m_regionName;
            private AssetStore m_assetCache;
            private InventoryProviders m_inventoryProviderSelector;
            private ICheckedInventoryStorage m_checkedStorageProvider;

            public InventoryCapsHandler(Scene scene, UUID agentID, Caps caps)
            {
                m_agentID = agentID;
                m_Caps = caps;
                m_Scene = scene;
                m_httpServer = m_Caps.HttpListener;
                m_regionName = m_Scene.RegionInfo.RegionName;
                m_assetCache = m_Scene.CommsManager.AssetCache;
                m_inventoryProviderSelector = ProviderRegistry.Instance.Get<InventoryProviders>();
                m_checkedStorageProvider = m_inventoryProviderSelector.GetCheckedProvider();
            }

            /// <summary>
            /// Register a bunch of CAPS http service handlers
            /// </summary>
            public void RegisterHandlers()
            {
                try
                {
                    IRequestHandler requestHandler;

                    requestHandler = new RestStreamHandler("POST", m_Caps.CapsBase + m_notecardTaskUpdatePath, ScriptTaskInventory);
                    m_Caps.RegisterHandler("UpdateScriptTask", requestHandler);

                    requestHandler = new RestStreamHandler("POST", m_Caps.CapsBase + m_notecardUpdatePath, NoteCardAgentInventory);
                    m_Caps.RegisterHandler("UpdateNotecardAgentInventory", requestHandler);
                    m_Caps.RegisterHandler("UpdateScriptAgent", requestHandler);

                    // Its own handler, never the script task handler above: a notecard in an object is stored as a notecard, checked and recorded (ADR inventory/0004).
                    requestHandler = new RestStreamHandler("POST", m_Caps.CapsBase + m_taskNotecardUpdatePath, NotecardTaskInventory);
                    m_Caps.RegisterHandler("UpdateNotecardTaskInventory", requestHandler);

                    requestHandler = new RestStreamHandler("POST", m_Caps.CapsBase + "/NewFileAgentInventory/", NewAgentInventoryRequest);
                    m_Caps.RegisterHandler("NewFileAgentInventory", requestHandler);

                    // FetchInventoryDescendents2, FetchLibDescendents2, FetchInventory2 and FetchLib2 are served by the
                    // inventory service (InventoryServiceModule hands out their URLs; ADR inventory/0002 point 2).

                    requestHandler = new RestStreamHandler("POST", "/CAPS/" + UUID.Random(), CopyInventoryFromNotecard);
                    m_Caps.RegisterHandler("CopyInventoryFromNotecard", requestHandler);
                }
                catch (Exception e)
                {
                    m_log.Error("[CAPS]: " + e.ToString());
                }
            }

            /// <summary>
            /// Called when new asset data for an agent inventory item update has been uploaded.
            /// </summary>
            /// <param name="itemID">Item to update</param>
            /// <param name="data">New asset data</param>
            /// <returns></returns>
            public UpdateItemResponse ItemUpdated(UUID itemID, byte[] data)
            {
                return (m_Scene.CapsUpdateInventoryItemAsset(m_Caps.AgentID, itemID, data));
            }


            /// <summary>
            /// Handle a request from the client for a Uri to upload a baked texture.
            /// </summary>
            /// <param name="request"></param>
            /// <param name="path"></param>
            /// <param name="param"></param>
            /// <param name="httpRequest"></param>
            /// <param name="httpResponse"></param>
            /// <returns>The upload response if the request is successful, null otherwise.</returns>
            public string ScriptTaskInventory(
                string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                m_log.Debug("[CAPS]: ScriptTaskInventory Request in region: " + m_regionName);
                //m_log.DebugFormat("[CAPS]: request: {0}, path: {1}, param: {2}", request, path, param);

                try
                {
                    string capsBase = m_Caps.CapsBase;
                    string uploaderPath = Util.RandomClass.Next(5000, 8000).ToString("0000");

                    Hashtable hash = (Hashtable)LLSD.LLSDDeserialize(Utils.StringToBytes(request));
                    LLSDTaskScriptUpdate llsdUpdateRequest = new LLSDTaskScriptUpdate();
                    LLSDHelpers.DeserializeOSDMap(hash, llsdUpdateRequest);

                    TaskInventoryScriptUpdater uploader =
                        new TaskInventoryScriptUpdater(
                            llsdUpdateRequest.item_id,
                            llsdUpdateRequest.task_id,
                            llsdUpdateRequest.is_script_running,
                            capsBase + uploaderPath,
                            m_httpServer);

                    uploader.OnUpLoad += TaskScriptUpdated;

                    m_httpServer.AddStreamHandler(new BinaryStreamHandler("POST", capsBase + uploaderPath, uploader.uploaderCaps));

                    string uploaderURL = m_httpServer.PublicServerURI + capsBase + uploaderPath;
                    LLSDAssetUploadResponse uploadResponse = new LLSDAssetUploadResponse();
                    uploadResponse.uploader = uploaderURL;
                    uploadResponse.state = "upload";

                    // m_log.InfoFormat("[CAPS]: " +"ScriptTaskInventory response: {0}", LLSDHelpers.SerializeLLSDReply(uploadResponse)));

                    return LLSDHelpers.SerializeLLSDReply(uploadResponse);

                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[UPLOAD SCRIPT TASK HANDLER]: {0}{1}", e.Message, e.StackTrace);
                }

                return null;
            }

            /// <summary>
            /// Called when new asset data for an agent inventory item update has been uploaded.
            /// </summary>
            /// <param name="itemID">Item to update</param>
            /// <param name="primID">Prim containing item to update</param>
            /// <param name="isScriptRunning">Signals whether the script to update is currently running</param>
            /// <param name="data">New asset data</param>
            public UpdateItemResponse TaskScriptUpdated(UUID itemID, UUID primID, bool isScriptRunning, byte[] data)
            {
                return (m_Scene.CapsUpdateTaskInventoryScriptAsset(m_agentID, itemID, primID, isScriptRunning, data));
            }

            /// <summary>
            /// Called by the notecard update handler.  Provides a URL to which the client can upload a new asset.
            /// </summary>
            /// <param name="request"></param>
            /// <param name="path"></param>
            /// <param name="param"></param>
            /// <returns></returns>
            public string NoteCardAgentInventory(string request, string path, string param,
                                                 OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                //m_log.Debug("[CAPS]: NoteCardAgentInventory Request in region: " + m_regionName + "\n" + request);
                //m_log.Debug("[CAPS]: NoteCardAgentInventory Request is: " + request);

                //LibreMetaverse.StructuredData.OSDMap hash = (LibreMetaverse.StructuredData.OSDMap)LibreMetaverse.StructuredData.LLSDParser.DeserializeBinary(Utils.StringToBytes(request));
                Hashtable hash = (Hashtable)LLSD.LLSDDeserialize(Utils.StringToBytes(request));
                LLSDItemUpdate llsdRequest = new LLSDItemUpdate();
                LLSDHelpers.DeserializeOSDMap(hash, llsdRequest);

                string capsBase = m_Caps.CapsBase;
                string uploaderPath = Util.RandomClass.Next(5000, 8000).ToString("0000");

                ItemUpdater uploader =
                    new ItemUpdater(llsdRequest.item_id, capsBase + uploaderPath, m_httpServer);

                uploader.OnUpLoad += ItemUpdated;

                m_httpServer.AddStreamHandler(new BinaryStreamHandler("POST", capsBase + uploaderPath, uploader.uploaderCaps));
                string uploaderURL = m_httpServer.PublicServerURI + capsBase + uploaderPath;

                LLSDAssetUploadResponse uploadResponse = new LLSDAssetUploadResponse();
                uploadResponse.uploader = uploaderURL;
                uploadResponse.state = "upload";

                //            m_log.InfoFormat("[CAPS]: " +
                //                             "NoteCardAgentInventory response: {0}",
                //                             LLSDHelpers.SerializeLLSDReply(uploadResponse)));

                return LLSDHelpers.SerializeLLSDReply(uploadResponse);
            }

            /// <summary>
            /// <c>UpdateNotecardTaskInventory</c>: the viewer saves a notecard in an object through this and <c>UpdateNotecardAgentInventory</c> when it is offered both
            /// (and over UDP when it is not: that path stays). The request names the object (<c>task_id</c>) and the item (<c>item_id</c>); the answer is an uploader to
            /// send the bytes to, or <c>state: error</c> when the item may not be saved by this agent. The permission tests run again when the bytes arrive.
            /// </summary>
            public string NotecardTaskInventory(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                try
                {
                    OSDMap map = (OSDMap)OSDParser.DeserializeLLSDXml(request);
                    UUID itemID = map["item_id"].AsUUID();
                    UUID taskID = map["task_id"].AsUUID();

                    IClientAPI client = m_Scene.TryGetClientOrNull(m_agentID);
                    SceneObjectPart part;
                    TaskInventoryItem item;
                    if (client == null || !m_Scene.TryFindTaskNotecardToSave(client, taskID, itemID, out part, out item))
                        return TaskNotecardRefused();

                    string uploaderPath = m_Caps.CapsBase + UUID.Random();
                    TaskNotecardUpdater uploader = new TaskNotecardUpdater(itemID, taskID, uploaderPath, m_httpServer, TaskNotecardUpdated);
                    m_httpServer.AddStreamHandler(new BinaryStreamHandler("POST", uploaderPath, uploader.uploaderCaps));

                    return OSDParser.SerializeLLSDXmlString(new OSDMap { ["uploader"] = OSD.FromString(m_httpServer.PublicServerURI + uploaderPath), ["state"] = OSD.FromString("upload") });
                }
                catch (Exception e)
                {
                    // The type only: nothing in a request is worth logging whole.
                    m_log.ErrorFormat("[UPLOAD NOTECARD TASK HANDLER]: {0} for {1}", e.GetType().Name, m_agentID);
                }

                return TaskNotecardRefused();
            }

            private static string TaskNotecardRefused()
            {
                return OSDParser.SerializeLLSDXmlString(new OSDMap { ["uploader"] = OSD.FromString(String.Empty), ["state"] = OSD.FromString("error") });
            }

            /// <summary>Called when the bytes of a task notecard have been uploaded.</summary>
            public UpdateItemResponse TaskNotecardUpdated(UUID itemID, UUID primID, byte[] data)
            {
                return m_Scene.CapsUpdateTaskInventoryNotecardAsset(m_agentID, itemID, primID, data);
            }

            /// <summary>
            /// Calculate (possibly variable priced) charges.
            /// </summary>
            /// <param name="asset_type"></param>
            /// <param name="map"></param>
            /// <param name="charge"></param>
            /// <param name="resourceCost"></param>
            /// <returns>upload charge to user</returns>
            private void CalculateCosts(IMoneyModule mm, string asset_type, OSDMap map, out int uploadCost, out int resourceCost)
            {
                uploadCost = 0;
                resourceCost = 0;

                if (mm != null)
                {
                    int upload_price = mm.GetEconomyData().PriceUpload;

                    if (asset_type == "texture" ||
                        asset_type == "animation" ||
                        asset_type == "snapshot" ||
                        asset_type == "sound")
                    {
                        uploadCost = upload_price;
                        resourceCost = 0;
                    }
                    else if (asset_type == "mesh" ||
                             asset_type == "object")
                    {
                        OSDMap meshMap = (OSDMap)map["asset_resources"];
                        int meshCount = meshMap.ContainsKey("mesh_list") ?
                            ((OSDArray)meshMap["mesh_list"]).Count : 0;
                        int textureCount = meshMap.ContainsKey("texture_list") ?
                            ((OSDArray)meshMap["texture_list"]).Count : 0;

                        uploadCost = mm.MeshUploadCharge(meshCount, textureCount);

                        // simplified resource cost, for now
                        // see http://wiki.secondlife.com/wiki/Mesh/Mesh_physics for LL implementation
                        resourceCost = meshCount * upload_price;
                    }
                }
            }

            private void ApplyMeshCharges(UUID agentID, int meshCount, int textureCount)
            {
                IMoneyModule mm = m_Scene.RequestModuleInterface<IMoneyModule>();

                if (mm != null)
                    mm.ApplyMeshUploadCharge(agentID, meshCount, textureCount);
            }

            /// <summary>
            /// Handle the NewAgentInventory Upload request.
            /// </summary>
            /// <param name="request"></param>
            /// <param name="path"></param>
            /// <param name="param"></param>
            /// <param name="httpRequest"></param>
            /// <param name="httpResponse"></param>
            /// <returns></returns>
            public string NewAgentInventoryRequest(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                OSDMap map = (OSDMap)OSDParser.DeserializeLLSDXml(Utils.StringToBytes(request));
                
                string asset_type = map["asset_type"].AsString();
                int uploadCost = 0;
                int resourceCost = 0;

                // Check to see if mesh uploads are enabled.
                if (asset_type == "mesh")
                {
                    ISimulatorFeaturesModule m_SimulatorFeatures = m_Scene.RequestModuleInterface<ISimulatorFeaturesModule>();
                    if ((m_SimulatorFeatures == null) || (m_SimulatorFeatures.MeshEnabled == false))
                    {
                        OSDMap errorResponse = new OSDMap();
                        errorResponse["uploader"] = String.Empty;
                        errorResponse["state"] = "error";
                        return (errorResponse);
                    }
                }

                string assetName = map["name"].AsString();
                string assetDes = map["description"].AsString();
                UUID parentFolder = map["folder_id"].AsUUID();
                string inventory_type = map["inventory_type"].AsString();

                PermissionMask nextOwnerPerm = PermissionMask.All;
                if (map.ContainsKey("next_owner_mask")) nextOwnerPerm = (PermissionMask)map["next_owner_mask"].AsUInteger();
                PermissionMask groupPerm = PermissionMask.None;
                if (map.ContainsKey("group_mask")) groupPerm = (PermissionMask)map["group_mask"].AsUInteger();
                PermissionMask everyonePerm = PermissionMask.None;
                if (map.ContainsKey("everyone_mask")) everyonePerm = (PermissionMask)map["everyone_mask"].AsUInteger();

                UUID newAsset = UUID.Random();
                UUID newInvItem = UUID.Random();

                IMoneyModule mm = m_Scene.RequestModuleInterface<IMoneyModule>();
                CalculateCosts(mm, asset_type, map, out uploadCost, out resourceCost);

                IClientAPI client = m_Scene.SceneContents.GetControllingClient(m_agentID);
                if ((mm == null) || !mm.AmountCovered(client.AgentId, uploadCost))
                {
                    if (client != null)
                    {
                        if (mm == null)
                            client.SendAgentAlertMessage("Unable to upload asset. Missing money module.", false);
                        else
                            client.SendAgentAlertMessage("Unable to upload asset. Insufficient funds.", false);
                    }

                    OSDMap errorResponse = new OSDMap();
                    errorResponse["uploader"] = String.Empty;
                    errorResponse["state"] = "error";
                    return OSDParser.SerializeLLSDXmlString(errorResponse);
                }
                
                // Build the response
                OSDMap uploadResponse = new OSDMap();

                try
                {
                    // Handle mesh asset "data" block
                    if (asset_type == "mesh")
                    {
                        OSDMap meshMap = (OSDMap)map["asset_resources"];

                        OSDArray mesh_list = (OSDArray)meshMap["mesh_list"];
                        OSDArray instance_list = (OSDArray)meshMap["instance_list"];
                        float streaming_cost = 0.0f;
                        float server_weight = 0.0f;

                        for (int i = 0; i < mesh_list.Count; i++)
                        {
                            OSDMap inner_instance_list = (OSDMap)instance_list[i];
                            byte[] mesh_data = mesh_list[i].AsBinary();
                            Vector3 scale = inner_instance_list["scale"].AsVector3();

                            int vertex_count = 0;
                            int hibytes = 0;
                            int midbytes = 0;
                            int lowbytes = 0;
                            int lowestbytes = 0;

                            SceneObjectPartMeshCost.GetMeshVertexCount(mesh_data, out vertex_count);
                            SceneObjectPartMeshCost.GetMeshLODByteCounts(mesh_data, out hibytes, out midbytes, out lowbytes, out lowestbytes);

                            server_weight += PrimitiveBaseShape.GetServerWeight(vertex_count);
                            streaming_cost += PrimitiveBaseShape.GetStreamingCost(scale, hibytes, midbytes, lowbytes, lowestbytes);
                        }

                        OSDMap data = new OSDMap();
                        data["resource_cost"] = Math.Min(server_weight, streaming_cost);
                        data["model_streaming_cost"] = streaming_cost;
                        data["simulation_cost"] = server_weight;
                        data["physics_cost"] = 0.0f;

                        uploadResponse["data"] = data;
                    }
                }
                catch (Exception)
                {
                    OSDMap errorResponse = new OSDMap();
                    errorResponse["uploader"] = String.Empty;
                    errorResponse["state"] = "error";
                    return OSDParser.SerializeLLSDXmlString(errorResponse);
                }

                string uploaderPath = Util.RandomClass.Next(5000, 8000).ToString("0000");
                string uploaderURL = m_Caps.HttpListener.PublicServerURI + m_Caps.CapsBase + uploaderPath;
                AssetUploader uploader =
                    new AssetUploader(assetName, assetDes, newAsset, newInvItem, parentFolder, inventory_type,
                                      asset_type, nextOwnerPerm, groupPerm, everyonePerm, 
                                      m_Caps.CapsBase + uploaderPath, m_Caps.HttpListener);
                uploader.OnUpLoad += UploadCompleteHandler;

                m_Caps.HttpListener.AddStreamHandler(
                    new BinaryStreamHandler("POST", m_Caps.CapsBase + uploaderPath, uploader.uploaderCaps));

                uploadResponse["uploader"] = uploaderURL;
                uploadResponse["state"] = "upload";
                uploadResponse["resource_cost"] = resourceCost;
                uploadResponse["upload_price"] = uploadCost;

                return OSDParser.SerializeLLSDXmlString(uploadResponse);
            }

            /// <summary>
            /// Upload Complete CAP handler. Instantiated from the upload request above.
            /// </summary>
            /// <param name="assetName"></param>
            /// <param name="assetDescription"></param>
            /// <param name="assetID"></param>
            /// <param name="inventoryItem"></param>
            /// <param name="parentFolder"></param>
            /// <param name="data"></param>
            /// <param name="inventoryType"></param>
            /// <param name="assetType"></param>
            public void UploadCompleteHandler(string assetName, string assetDescription, UUID assetID,
                                              UUID inventoryItem, UUID parentFolder, byte[] data, string inventoryType,
                                              string assetType, PermissionMask nextOwnerPerm, PermissionMask groupPerm, PermissionMask everyonePerm)


            {
                sbyte assType = (sbyte)AssetType.Texture;
                sbyte inType = (sbyte)InventoryType.Texture;
                int meshCount = 0, textureCount = 0;   // of a mesh upload: billed after the item is stored, below

                if (inventoryType == "sound")
                {
                    inType = (sbyte)InventoryType.Sound;
                    assType = (sbyte)AssetType.Sound;
                }
                else if (inventoryType == "animation")
                {
                    inType = (sbyte)InventoryType.Animation;
                    assType = (sbyte)AssetType.Animation;
                }
                else if (inventoryType == "snapshot")
                {
                    inType = (sbyte)InventoryType.Snapshot;
                    assType = (sbyte)AssetType.Texture;
                }
                else if (inventoryType == "wearable")
                {
                    inType = (sbyte)InventoryType.Wearable;
                    switch (assetType)
                    {
                        case "bodypart":
                            assType = (sbyte)AssetType.Bodypart;
                            break;
                        case "clothing":
                            assType = (sbyte)AssetType.Clothing;
                            break;
                    }
                }
                else if (inventoryType == "object")
                {   
                    inType = (sbyte)InventoryType.Object;
                    assType = (sbyte)AssetType.Object;
                    data = ObjectUploadComplete(assetName, data, out meshCount, out textureCount);
                }

                AssetBase asset;
                asset = new AssetBase();
                asset.FullID = assetID;
                asset.Type = assType;
                asset.Name = assetName;
                asset.Data = data;

                try
                {
                    if (m_assetCache != null)
                    {
                        m_assetCache.AddAsset(asset, AssetRequestInfo.InternalRequest());
                    }
                }
                catch (AssetServerException e)
                {
                    m_log.ErrorFormat("[CAPS UPLOAD] Asset write failed: {0}", e);
                    return;
                }

                InventoryItemBase item = new InventoryItemBase();
                item.Owner = m_Caps.AgentID;
                item.CreatorId = m_Caps.AgentID.ToString();
                item.ID = inventoryItem;
                item.AssetID = asset.FullID;
                item.Description = assetDescription;
                item.Name = assetName;
                item.AssetType = assType;
                item.InvType = inType;
                item.Folder = parentFolder;

                item.CreationDate = Util.UnixTimeSinceEpoch();

                item.BasePermissions = (uint)(PermissionMask.All | PermissionMask.Export);
                item.CurrentPermissions = (uint)(PermissionMask.All | PermissionMask.Export);
                item.GroupPermissions = (uint)groupPerm;
                item.EveryOnePermissions = (uint)everyonePerm;
                item.NextPermissions = (uint)nextOwnerPerm;

                IClientAPI client = m_Scene.TryGetClientOrNull(m_Caps.AgentID);

                // An item the store did not complete is logged and the viewer told, nothing is sent as created, and nothing is
                // charged: the upload is billed after the asset and the item are stored (owner decision, review of brief 36, A5).
                bool stored = false;
                if (!InventoryWriteGuard.Run(client, "Storing the uploaded item " + item.ID + " for " + m_Caps.AgentID, () => stored = m_Scene.AddInventoryItem(m_Caps.AgentID, item)) || !stored)
                    return;

                // Bill for upload (mesh is separately billed). The charge cannot say it failed; an exception from it is the
                // asset-write failure path: logged (the type only), the viewer told, and the upload stands.
                IMoneyModule mm = m_Scene.RequestModuleInterface<IMoneyModule>();
                bool meshUpload = meshCount > 0 || textureCount > 0;
                if (mm != null && (meshUpload || mm.UploadChargeApplies((AssetType)assType)))
                {
                    try
                    {
                        if (meshUpload)
                            ApplyMeshCharges(m_Caps.AgentID, meshCount, textureCount);   // also notifies the user
                        else
                            mm.ApplyUploadCharge(m_Caps.AgentID);
                    }
                    catch (Exception e)
                    {
                        m_log.ErrorFormat("[CAPS UPLOAD] The upload charge for {0} failed after the item {1} was stored: {2}", m_Caps.AgentID, item.ID, e.GetType().Name);
                        if (client != null) client.SendAgentAlertMessage("The upload charge could not be applied.", false);
                    }
                }

                if (client != null)
                    client.SendInventoryItemCreateUpdate(item,0);
            }

            private byte[] ObjectUploadComplete(string assetName, byte[] data, out int meshCountOut, out int textureCountOut)
            {
                meshCountOut = 0;
                textureCountOut = 0;
                List<Vector3> positions = new List<Vector3>();
                List<Quaternion> rotations = new List<Quaternion>();
                OSDMap request = (OSDMap)OSDParser.DeserializeLLSDXml(data); 
                
                OSDArray instance_list = (OSDArray)request["instance_list"];
                OSDArray mesh_list = (OSDArray)request["mesh_list"];
                OSDArray texture_list = (OSDArray)request["texture_list"];
                SceneObjectGroup grp = null;

                InventoryFolderBase textureFolder = 
                    m_checkedStorageProvider.FindFolderForType(m_Caps.AgentID, AssetType.Texture);

                ScenePresence avatar;
                IClientAPI remoteClient = null;
                if (m_Scene.TryGetAvatar(m_Caps.AgentID, out avatar))
                    remoteClient = avatar.ControllingClient;

                List<UUID> textures = new List<UUID>();
                for (int i = 0; i < texture_list.Count; i++)
                {
                    AssetBase textureAsset = new AssetBase(UUID.Random(), assetName, (sbyte)AssetType.Texture, String.Empty);
                    textureAsset.Data = texture_list[i].AsBinary();

                    try
                    {
                        m_assetCache.AddAsset(textureAsset, AssetRequestInfo.GenericNetRequest());
                    }
                    catch (AssetServerException)
                    {
                        if (remoteClient != null) remoteClient.SendAgentAlertMessage("Unable to upload asset. Please try again later.", false);
                        throw;
                    }

                    textures.Add(textureAsset.FullID);

                    if (textureFolder == null)
                        continue;

                    InventoryItemBase item = 
                        new InventoryItemBase(UUID.Random(), m_Caps.AgentID)
                        {
                            AssetType = (int)AssetType.Texture,
                            AssetID = textureAsset.FullID,
                            CreatorId = m_Caps.AgentID.ToString(),
                            CreationDate = Util.UnixTimeSinceEpoch(),
                            Folder = textureFolder.ID,
                            InvType = (int)InventoryType.Texture,
                            Name = assetName + " - " + i.ToString(),
                            BasePermissions = (uint)(PermissionMask.All | PermissionMask.Export),
                            CurrentPermissions = (uint)(PermissionMask.All | PermissionMask.Export),
                            GroupPermissions = (uint)PermissionMask.None,
                            EveryOnePermissions = (uint)PermissionMask.None,
                            NextPermissions =  (uint)PermissionMask.All
                        };

                    // A texture of a mesh upload that the store did not complete is logged and the viewer told; the rest go on.
                    bool texStored = false;
                    if (!InventoryWriteGuard.Run(remoteClient, "Storing the uploaded texture item " + item.ID + " for " + m_Caps.AgentID, () => texStored = m_Scene.AddInventoryItem(m_Caps.AgentID, item)) || !texStored)
                        continue;

                    if (remoteClient != null)
                        remoteClient.SendBulkUpdateInventory(item);
                }

                for (int i = 0; i < mesh_list.Count; i++)
                {
                    PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();

                    Primitive.TextureEntry textureEntry
                        = new Primitive.TextureEntry(Primitive.TextureEntry.WHITE_TEXTURE);
                    OSDMap inner_instance_list = (OSDMap)instance_list[i];
                    byte[] mesh_data = mesh_list[i].AsBinary();

                    OSDArray face_list = (OSDArray)inner_instance_list["face_list"];
                    for (uint face = 0; face < face_list.Count; face++)
                    {
                        OSDMap faceMap = (OSDMap)face_list[(int)face];
                        Primitive.TextureEntryFace f = pbs.Textures.CreateFace(face);
                        if (faceMap.ContainsKey("fullbright"))
                            f.Fullbright = faceMap["fullbright"].AsBoolean();
                        if (faceMap.ContainsKey("diffuse_color"))
                            f.RGBA = faceMap["diffuse_color"].AsColor4();

                        int textureNum = faceMap["image"].AsInteger();
                        float imagerot = faceMap["imagerot"].AsInteger();
                        float offsets = (float)faceMap["offsets"].AsReal();
                        float offsett = (float)faceMap["offsett"].AsReal();
                        float scales = (float)faceMap["scales"].AsReal();
                        float scalet = (float)faceMap["scalet"].AsReal();

                        if (imagerot != 0)
                            f.Rotation = imagerot;
                        if (offsets != 0)
                            f.OffsetU = offsets;
                        if (offsett != 0)
                            f.OffsetV = offsett;
                        if (scales != 0)
                            f.RepeatU = scales;
                        if (scalet != 0)
                            f.RepeatV = scalet;

                        if (textures.Count > textureNum)
                            f.TextureID = textures[textureNum];
                        else
                            f.TextureID = Primitive.TextureEntry.WHITE_TEXTURE;

                        textureEntry.FaceTextures[face] = f;
                    }
                    pbs.Textures = textureEntry;

                    AssetBase meshAsset = new AssetBase(UUID.Random(), assetName, (sbyte)AssetType.Mesh, String.Empty);
                    meshAsset.Data = mesh_data;

                    try
                    {
                        m_assetCache.AddAsset(meshAsset, AssetRequestInfo.GenericNetRequest());
                    }
                    catch (AssetServerException)
                    {
                        if (remoteClient != null) remoteClient.SendAgentAlertMessage("Unable to upload asset. Please try again later.", false);
                        throw;
                    }

                    pbs.SculptEntry = true;
                    pbs.SculptType = (byte)SculptType.Mesh;
                    pbs.SculptTexture = meshAsset.FullID;
                    pbs.SculptData = mesh_data;
                    pbs.Scale = inner_instance_list["scale"].AsVector3();

                    int vertex_count = 0;
                    int hibytes = 0;
                    int midbytes = 0;
                    int lowbytes = 0;
                    int lowestbytes = 0;

                    SceneObjectPartMeshCost.GetMeshVertexCount(mesh_data, out vertex_count);
                    SceneObjectPartMeshCost.GetMeshLODByteCounts(mesh_data, out hibytes, out midbytes, out lowbytes, out lowestbytes);

                    pbs.VertexCount = vertex_count;
                    pbs.HighLODBytes = hibytes;
                    pbs.MidLODBytes = midbytes;
                    pbs.LowLODBytes = lowbytes;
                    pbs.LowestLODBytes = lowestbytes;

                    Vector3 position = inner_instance_list["position"].AsVector3();
                    Quaternion rotation = inner_instance_list["rotation"].AsQuaternion();

                    UUID owner_id = m_Caps.AgentID;
                    
                    //m_log.DebugFormat("[MESH] Meshing high_lod returned vertex count of {0} at index {1}", vertex_count, i);
                    SceneObjectPart prim = new SceneObjectPart(owner_id, pbs, position, Quaternion.Identity, Vector3.Zero, false);

                    prim.Name = assetName;
                    prim.Description = String.Empty;

                    rotations.Add(rotation);
                    positions.Add(position);

                    prim.UUID = UUID.Random();
                    prim.CreatorID = owner_id;
                    prim.OwnerID = owner_id;
                    prim.GroupID = UUID.Zero;
                    prim.LastOwnerID = prim.OwnerID;
                    prim.CreationDate = Util.UnixTimeSinceEpoch();
                    prim.ServerWeight = pbs.GetServerWeight();
                    prim.StreamingCost = pbs.GetStreamingCost();

                    if (grp == null)
                        grp = new SceneObjectGroup(prim);
                    else
                        grp.AddPart(prim);
                }

                Vector3 rootPos = positions[0];
                // Fix first link number
                if (mesh_list.Count > 1)
                {
                    Quaternion rootRotConj = Quaternion.Conjugate(rotations[0]);
                    Quaternion tmprot;
                    Vector3 offset;

                    // Fix child rotations and positions
                    foreach (SceneObjectPart part in grp.GetParts())
                    {
                        // The part values are likely to come out of order from the collection,
                        // but the positions and rotations arrays are ordered by link number.
                        int i = part.LinkNum;
                        if (i > 0) i--; // need to convert to 0-based except for single-prim
                        if (i == 0)
                            continue;   // the root prim does not need an adjustment
                        tmprot = rotations[i];
                        tmprot = rootRotConj * tmprot;
                        part.RotationOffset = tmprot;
                        offset = positions[i] - rootPos;
                        offset *= rootRotConj;
                        part.OffsetPosition = offset;
                    }

                    grp.AbsolutePosition = rootPos;
                    grp.UpdateGroupRotation(rotations[0], false);
                }
                else
                {
                    grp.AbsolutePosition = rootPos;
                    grp.UpdateGroupRotation(rotations[0], false);
                }

                // The counts are billed by the caller after the asset and the item are stored (final review of brief 36, item 1).
                meshCountOut = mesh_list.Count;
                textureCountOut = texture_list.Count;

                ISerializationEngine engine;
                if (ProviderRegistry.Instance.TryGet<ISerializationEngine>(out engine))
                {
                    return engine.InventoryObjectSerializer.SerializeGroupToInventoryBytes(grp, SerializationFlags.None);
                }
                else
                {
                    return Utils.StringToBytes(SceneObjectSerializer.ToOriginalXmlFormat(grp, StopScriptReason.None));
                }
            }

            public void Close()
            {
            }

            /// <summary>
            /// Called by the CopyInventoryFromNotecard caps handler: a click on an item embedded in a notecard. The notecard must be one the
            /// agent may read (the tests the transfer of the notecard's own asset applies), the item must be one it names, and the copy is made as
            /// a give would (ADR inventory/0004 point 4). The viewer's <c>callback-id</c> comes back on the created item, which is what makes a
            /// copied notecard or landmark open. Never logs a name or text: ids only.
            /// </summary>
            public string CopyInventoryFromNotecard(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                Hashtable response = new Hashtable();
                response["int_response_code"] = 404;
                response["content_type"] = "text/plain";
                response["str_response_string"] = String.Empty;
                httpResponse.StatusCode = 404;   // every way out but the copy itself is a refusal or a failure

                IClientAPI client = m_Scene.TryGetClientOrNull(m_Caps.AgentID);
                if (client == null)
                    return LLSDHelpers.SerializeLLSDReply(response);

                try
                {
                    OSDMap content = (OSDMap)OSDParser.DeserializeLLSDXml(request);
                    UUID objectID = content["object-id"].AsUUID();
                    UUID notecardID = content["notecard-id"].AsUUID();
                    UUID folderID = content["folder-id"].AsUUID();
                    UUID itemID = content["item-id"].AsUUID();
                    uint callbackID = content.ContainsKey("callback-id") ? content["callback-id"].AsUInteger() : 0;

                    // m_log.InfoFormat("[CAPS]: CopyInventoryFromNotecard, FolderID:{0}, ItemID:{1}, NotecardID:{2}, ObjectID:{3}", folderID, itemID, notecardID, objectID);

                    UUID notecardAssetID;
                    UUID notecardCreator;
                    bool library;
                    if (!TryOpenNotecard(objectID, notecardID, out notecardAssetID, out notecardCreator, out library))
                    {
                        m_log.WarnFormat("[CAPS]: CopyInventoryFromNotecard refused: {0} may not read notecard {1} (object {2})", m_agentID, notecardID, objectID);
                        client.SendAlertMessage("Failed to retrieve item");
                        return LLSDHelpers.SerializeLLSDReply(response);
                    }

                    // The record made when the notecard was saved decides, never the notecard's bytes (ADR inventory/0004 point 4). Only a notecard saved
                    // before the record existed is read, once, by the bridge.
                    AssetStore assetCache = m_Scene.CommsManager.AssetCache;
                    NotecardCopySource source = m_Scene.NotecardRecords.FindForCopy(notecardAssetID, itemID, notecardCreator, library,
                        () =>
                        {
                            return NotecardRecordKeeper.LegacyNotecardBytes(assetCache.GetAsset(notecardAssetID, AssetRequestInfo.InternalRequest()));
                        },
                        id => m_Scene.CommsManager.LibraryRoot.FindItem(id));

                    if (source.Refusal == NotecardCopyRefusal.TryLater)
                    {
                        client.SendAlertMessage("That item could not be copied right now. Please try again later.");
                        return LLSDHelpers.SerializeLLSDReply(response);
                    }

                    if (source.Row == null)
                    {
                        client.SendAlertMessage("That item is not available from this notecard.");
                        return LLSDHelpers.SerializeLLSDReply(response);
                    }

                    InventoryItemBase item = m_Scene.NewItemFromNotecardRow(m_agentID, source.Row, OwnFolderOrDefault(folderID));

                    bool copied = false;
                    if (!InventoryWriteGuard.Run(client, "Copying a notecard item " + item.ID + " for " + m_Caps.AgentID, () => copied = m_Scene.AddInventoryItem(m_Caps.AgentID, item)) || !copied)
                    {
                        // The guard has logged it and alerted the viewer; the reply is the one of the failure case below.
                        return LLSDHelpers.SerializeLLSDReply(response);
                    }
                    // m_log.InfoFormat("[CAPS]: SendInventoryItemCreateUpdate ItemID:{0}, AssetID:{1}", item.ID, item.AssetID);
                    client.SendInventoryItemCreateUpdate(item, callbackID);
                    response["int_response_code"] = 200;
                    httpResponse.StatusCode = 200;
                    return LLSDHelpers.SerializeLLSDReply(response);
                }
                catch (Exception e)
                {
                    // The type only: the exception's text can carry the notecard's.
                    m_log.ErrorFormat("[CAPS]: CopyInventoryFromNotecard for {0} failed: {1}", m_agentID, e.GetType().Name);
                }

                // Failure case
                client.SendAlertMessage("Failed to retrieve item");
                return LLSDHelpers.SerializeLLSDReply(response);
            }

            /// <summary>
            /// The notecard is one the agent may read, by the tests that serve its asset (<c>LLClientView.HandleTransferRequest</c>): an
            /// inventory notecard (the agent's own, or the library's) passes <c>CanViewNotecard</c>, a notecard in an object exists there and
            /// passes <c>CanEditNotecard</c> for that object. Either way the item is of notecard type.
            /// </summary>
            private bool TryOpenNotecard(UUID objectID, UUID notecardID, out UUID assetID, out UUID creator, out bool library)
            {
                assetID = UUID.Zero;
                creator = UUID.Zero;
                library = false;

                if (objectID != UUID.Zero)
                {
                    SceneObjectPart part = m_Scene.GetSceneObjectPart(objectID);
                    TaskInventoryItem taskItem = part?.Inventory.GetInventoryItem(notecardID);
                    if (taskItem == null || taskItem.Type != (int)AssetType.Notecard || taskItem.InvType != (int)InventoryType.Notecard)
                        return false;
                    if (!m_Scene.Permissions.CanEditNotecard(notecardID, objectID, m_agentID))
                        return false;

                    assetID = taskItem.AssetID;
                    creator = taskItem.CreatorID;
                    return true;
                }

                CachedUserInfo userInfo = m_Scene.CommsManager.UserService.GetUserDetails(m_agentID);
                InventoryItemBase notecardItem = userInfo?.FindItem(notecardID, true);
                if (notecardItem == null)
                {
                    notecardItem = m_Scene.CommsManager.LibraryRoot.FindItem(notecardID);
                    library = notecardItem != null;
                }
                if (notecardItem == null || notecardItem.AssetType != (int)AssetType.Notecard || notecardItem.InvType != (int)InventoryType.Notecard)
                    return false;
                if (!m_Scene.Permissions.CanViewNotecard(notecardID, UUID.Zero, m_agentID))
                    return false;

                assetID = notecardItem.AssetID;
                UUID.TryParse(notecardItem.CreatorId, out creator);

                // A notecard copied out of the library into the agent's inventory still has the library owner as its creator: it is bridged against the library.
                library = NotecardRecordKeeper.IsLibraryNotecard(library, creator, m_Scene.CommsManager.LibraryRoot.Owner);
                return true;
            }

            /// <summary>The folder the viewer named when it is one of the agent's, else none: the store then picks the type's default folder.</summary>
            private UUID OwnFolderOrDefault(UUID requestedFolder)
            {
                if (requestedFolder == UUID.Zero)
                    return UUID.Zero;
                try
                {
                    CachedUserInfo userInfo = m_Scene.CommsManager.UserService.GetUserDetails(m_agentID);
                    InventoryFolderBase folder = userInfo?.GetFolderAttributesChecked(requestedFolder);
                    return folder != null && folder.Owner == m_agentID ? requestedFolder : UUID.Zero;
                }
                catch (InventoryStorageException)
                {
                    return UUID.Zero;
                }
            }

            public class AssetUploader
            {
                public event UpLoadedAsset OnUpLoad;
                private UpLoadedAsset handlerUpLoad = null;

                private string uploaderPath = String.Empty;
                private UUID newAssetID;
                private UUID inventoryItemID;
                private UUID parentFolder;
                private IHttpServer httpListener;
                private string m_assetName = String.Empty;
                private string m_assetDes = String.Empty;

                private string m_invType = String.Empty;
                private string m_assetType = String.Empty;

                private PermissionMask m_nextOwnerMask = PermissionMask.All;
                private PermissionMask m_groupMask = PermissionMask.None;
                private PermissionMask m_everyoneMask = PermissionMask.None;

                public AssetUploader(string assetName, string description, UUID assetID, UUID inventoryItem,
                                     UUID parentFolderID, string invType, string assetType, 
                                     PermissionMask nextOwnerPerm, PermissionMask groupPerm, PermissionMask everyonePerm,
                                     string path, IHttpServer httpServer)
                {
                    m_assetName = assetName;
                    m_assetDes = description;
                    newAssetID = assetID;
                    inventoryItemID = inventoryItem;
                    uploaderPath = path;
                    httpListener = httpServer;
                    parentFolder = parentFolderID;
                    m_assetType = assetType;
                    m_invType = invType;
                    m_nextOwnerMask = nextOwnerPerm;
                    m_groupMask = groupPerm;
                    m_everyoneMask = everyonePerm;
                }

                /// <summary>
                ///
                /// </summary>
                /// <param name="data"></param>
                /// <param name="path"></param>
                /// <param name="param"></param>
                /// <returns></returns>
                public string uploaderCaps(byte[] data, string path, string param)
                {
                    UUID inv = inventoryItemID;
                    string res = String.Empty;
                    LLSDAssetUploadComplete uploadComplete = new LLSDAssetUploadComplete();
                    uploadComplete.new_asset = newAssetID.ToString();
                    uploadComplete.new_inventory_item = inv;
                    uploadComplete.state = "complete";

                    res = LLSDHelpers.SerializeLLSDReply(uploadComplete);

                    httpListener.RemoveStreamHandler("POST", uploaderPath);

                    handlerUpLoad = OnUpLoad;
                    if (handlerUpLoad != null)
                    {
                        handlerUpLoad(m_assetName, m_assetDes, newAssetID, inv, parentFolder, data, m_invType, m_assetType, m_nextOwnerMask, m_groupMask, m_everyoneMask);
                    }

                    return res;
                }
            }

            /// <summary>
            /// The uploader of <c>UpdateNotecardTaskInventory</c>: takes the notecard's bytes once. It answers <c>complete</c> with the new asset only when the notecard was
            /// stored, recorded and the item now names it; any other outcome is <c>state: error</c>, so the viewer never believes a save that did not happen.
            /// </summary>
            public class TaskNotecardUpdater
            {
                private readonly UUID m_itemID;
                private readonly UUID m_primID;
                private readonly string m_uploaderPath;
                private readonly IHttpServer m_httpListener;
                private readonly Func<UUID, UUID, byte[], UpdateItemResponse> m_update;

                public TaskNotecardUpdater(UUID itemID, UUID primID, string path, IHttpServer httpServer, Func<UUID, UUID, byte[], UpdateItemResponse> update)
                {
                    m_itemID = itemID;
                    m_primID = primID;
                    m_uploaderPath = path;
                    m_httpListener = httpServer;
                    m_update = update;
                }

                public string uploaderCaps(byte[] data, string path, string param)
                {
                    // One upload per request for an uploader: a second post to the same URL finds nothing.
                    m_httpListener.RemoveStreamHandler("POST", m_uploaderPath);

                    try
                    {
                        UpdateItemResponse response = m_update(m_itemID, m_primID, data);
                        if (response.AssetId != UUID.Zero && response.AssetKind == AssetType.Notecard)
                        {
                            return OSDParser.SerializeLLSDXmlString(new OSDMap
                            {
                                ["new_asset"] = OSD.FromString(response.AssetId.ToString()),
                                ["new_inventory_item"] = OSD.FromUUID(m_itemID),
                                ["state"] = OSD.FromString("complete"),
                            });
                        }
                    }
                    catch (Exception e)
                    {
                        m_log.ErrorFormat("[UPLOAD NOTECARD TASK HANDLER]: {0}", e.GetType().Name);
                    }

                    return TaskNotecardRefused();
                }
            }

            /// <summary>
            /// This class is a callback invoked when a client sends asset data to
            /// an agent inventory notecard update url
            /// </summary>
            public class ItemUpdater
            {
                public event UpdateItem OnUpLoad;

                private UpdateItem handlerUpdateItem = null;

                private string uploaderPath = String.Empty;
                private UUID inventoryItemID;
                private IHttpServer httpListener;

                public ItemUpdater(UUID inventoryItem, string path, IHttpServer httpServer)
                {
                    inventoryItemID = inventoryItem;
                    uploaderPath = path;
                    httpListener = httpServer;
                }

                /// <summary>
                ///
                /// </summary>
                /// <param name="data"></param>
                /// <param name="path"></param>
                /// <param name="param"></param>
                /// <returns></returns>
                public string uploaderCaps(byte[] data, string path, string param)
                {
                    UUID inv = inventoryItemID;
                    string res = String.Empty;

                    UpdateItemResponse response = new UpdateItemResponse();
                    handlerUpdateItem = OnUpLoad;
                    if (handlerUpdateItem != null)
                    {
                        response = handlerUpdateItem(inv, data);
                    }

                    if (response.AssetId == UUID.Zero)
                    {
                        // Nothing was saved (refused, or the store failed: the viewer has been told why). It used to be answered "complete" with a zero asset, which a
                        // viewer takes for a saved notecard or script.
                        httpListener.RemoveStreamHandler("POST", uploaderPath);
                        return OSDParser.SerializeLLSDXmlString(new OSDMap { ["uploader"] = OSD.FromString(String.Empty), ["state"] = OSD.FromString("error") });
                    }

                    if (response.AssetKind == AssetType.LSLText)
                    {
                        if (response.SaveErrors != null && response.SaveErrors.Count > 0)
                        {
                            LLSDScriptCompileFail compFail = new LLSDScriptCompileFail();
                            compFail.new_asset = response.AssetId.ToString();
                            compFail.new_inventory_item = inv;
                            compFail.state = "complete";

                            foreach (string str in response.SaveErrors)
                            {
                                compFail.errors.Array.Add(str);
                            }

                            res = LLSDHelpers.SerializeLLSDReply(compFail);
                        }
                        else
                        {
                            LLSDScriptCompileSuccess compSuccess = new LLSDScriptCompileSuccess();
                            compSuccess.new_asset = response.AssetId.ToString();
                            compSuccess.new_inventory_item = inv;
                            compSuccess.state = "complete";

                            res = LLSDHelpers.SerializeLLSDReply(compSuccess);
                        }
                    }
                    else
                    {
                        LLSDAssetUploadComplete uploadComplete = new LLSDAssetUploadComplete();
                        uploadComplete.new_asset = response.AssetId.ToString();
                        uploadComplete.new_inventory_item = inv;
                        uploadComplete.state = "complete";

                        res = LLSDHelpers.SerializeLLSDReply(uploadComplete);
                    }

                    httpListener.RemoveStreamHandler("POST", uploaderPath);

                    return res;
                }
            }

        }

        /// <summary>
        /// This class is a callback invoked when a client sends asset data to
        /// a task inventory script update url
        /// </summary>
        protected class TaskInventoryScriptUpdater
        {
            public event UpdateTaskScript OnUpLoad;

            private UpdateTaskScript handlerUpdateTaskScript = null;

            private string uploaderPath = String.Empty;
            private UUID inventoryItemID;
            private UUID primID;
            private bool isScriptRunning;
            private IHttpServer httpListener;

            public TaskInventoryScriptUpdater(UUID inventoryItemID, UUID primID, int isScriptRunning,
                                                string path, IHttpServer httpServer)
            {
                this.inventoryItemID = inventoryItemID;
                this.primID = primID;

                // This comes in over the packet as an integer, but actually appears to be treated as a bool
                this.isScriptRunning = (0 == isScriptRunning ? false : true);

                uploaderPath = path;
                httpListener = httpServer;
            }

            /// <summary>
            ///
            /// </summary>
            /// <param name="data"></param>
            /// <param name="path"></param>
            /// <param name="param"></param>
            /// <returns></returns>
            public string uploaderCaps(byte[] data, string path, string param)
            {
                try
                {
                    //                    m_log.InfoFormat("[CAPS]: " +
                    //                                     "TaskInventoryScriptUpdater received data: {0}, path: {1}, param: {2}",
                    //                                     data, path, param));

                    string res = String.Empty;

                    UpdateItemResponse response = new UpdateItemResponse();

                    handlerUpdateTaskScript = OnUpLoad;
                    if (handlerUpdateTaskScript != null)
                    {
                        response = handlerUpdateTaskScript(inventoryItemID, primID, isScriptRunning, data);
                    }

                    if (response.AssetKind == AssetType.LSLText)
                    {
                        if (response.SaveErrors != null && response.SaveErrors.Count > 0)
                        {
                            LLSDScriptCompileFail compFail = new LLSDScriptCompileFail();
                            compFail.new_asset = response.AssetId.ToString();
                            compFail.state = "complete";

                            foreach (string str in response.SaveErrors)
                            {
                                compFail.errors.Array.Add(str);
                            }

                            res = LLSDHelpers.SerializeLLSDReply(compFail);
                        }
                        else
                        {
                            LLSDScriptCompileSuccess compSuccess = new LLSDScriptCompileSuccess();
                            compSuccess.new_asset = response.AssetId.ToString();
                            compSuccess.state = "complete";

                            res = LLSDHelpers.SerializeLLSDReply(compSuccess);
                        }
                    }
                    else
                    {
                        LLSDAssetUploadComplete uploadComplete = new LLSDAssetUploadComplete();
                        uploadComplete.new_asset = response.AssetId.ToString();
                        uploadComplete.state = "complete";

                        res = LLSDHelpers.SerializeLLSDReply(uploadComplete);
                    }

                    httpListener.RemoveStreamHandler("POST", uploaderPath);

                    // m_log.InfoFormat("[CAPS]: TaskInventoryScriptUpdater.uploaderCaps res: {0}", res);

                    return res;
                }
                catch (Exception e)
                {
                    m_log.Error("[CAPS]: " + e.ToString());
                }

                // XXX Maybe this should be some meaningful error packet
                return null;
            }

        }

    }
}
