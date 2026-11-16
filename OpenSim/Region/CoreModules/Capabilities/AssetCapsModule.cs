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
using System.Collections;
using System.Reflection;
using System.Net;

using log4net;
using Halcyon.Configuration;

using LibreMetaverse;
using JoltPrim = Halcyon.Physics.JoltPrim;
using LibreMetaverse.StructuredData;
using OpenSim.Framework;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Physics.Manager;
using OpenSim.Framework.Communications.Capabilities;

using Caps = OpenSim.Framework.Communications.Capabilities.Caps;
using OSDMap = LibreMetaverse.StructuredData.OSDMap;
using OSDArray = LibreMetaverse.StructuredData.OSDArray;

namespace OpenSim.Region.CoreModules.Capabilities
{
    public class AssetCapsModule : INonSharedRegionModule
    {
        private static readonly ILog m_log =
            LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private Scene m_Scene;
        private AssetStore m_AssetCache;

        private string m_apPort;
        private string m_apToken;

        private const string ADD_CAPS_TOKEN_URL = "/CAPS/HTT/ADDCAP/";
        private const string REM_CAPS_TOKEN_URL = "/CAPS/HTT/REMCAP/";
        private const string PAUSE_TOKEN_URL = "/CAPS/HTT/PAUSE/";
        private const string RESUME_TOKEN_URL = "/CAPS/HTT/RESUME/";
        private const string LIMIT_TOKEN_URL = "/CAPS/HTT/LIMIT/";

        private const string m_uploadBakedTexturePath = "0010/";

#region IRegionModuleBase Members

        public Type ReplaceableInterface
        {
            get { return null; }
        }

        /// <summary>The setting the region cannot do without: Aperture refuses to run without the same token.</summary>
        public const string TokenSetting = "aperture_server_caps_token";

        /// <summary>
        /// Says what is missing from the configuration for the region to drive Aperture, or null when nothing is. Aperture
        /// is mandatory (ADR 0027 point 9): the simulator serves no textures or meshes itself, so a region that cannot
        /// register capabilities with Aperture is a region nobody can see anything in.
        /// </summary>
        public static string ApertureConfigurationProblem(IConfigSource source)
        {
            IConfig startupConfig = source.Configs["Startup"];
            if (startupConfig == null || String.IsNullOrEmpty(startupConfig.GetString(TokenSetting, String.Empty)))
            {
                return "Aperture is required and [Startup] " + TokenSetting + " is not set. Set it to the AdminToken of the " +
                    "Aperture that runs on this host (and [Startup] aperture_server_port if that Aperture does not listen on 8000); " +
                    "see docs/aperture/README.md.";
            }

            return null;
        }

        public void Initialize(IConfigSource source)
        {
            string problem = ApertureConfigurationProblem(source);
            if (problem != null)
                throw new InvalidOperationException("[APERTURE] " + problem);

            IConfig startupConfig = source.Configs["Startup"];
            m_apPort = startupConfig.GetString("aperture_server_port", "8000");
            m_apToken = startupConfig.GetString(TokenSetting, String.Empty);
        }

        public void AddRegion(Scene pScene)
        {
            m_Scene = pScene;
            m_AssetCache = m_Scene.CommsManager.AssetCache;
        }

        public void RemoveRegion(Scene scene)
        {
            m_Scene.EventManager.OnRegisterCaps -= RegisterCaps;
            m_Scene.EventManager.OnDeregisterCaps -= DeregisterCaps;
            m_Scene = null;
            m_AssetCache = null;
        }

        public void RegionLoaded(Scene scene)
        {
            m_Scene.EventManager.OnRegisterCaps += RegisterCaps;
            m_Scene.EventManager.OnDeregisterCaps += DeregisterCaps;
        }

        public void Close() 
        { 
        }

        public string Name 
        { 
            get { return "AssetCapsModule"; } 
        }

        #endregion

        public void RegisterCaps(UUID agentID, Caps caps)
        {
            UUID capID = UUID.Random();

            // One Aperture capability serves GetTexture, GetMesh and ViewerAsset (ADR 0027 point 8): Aperture's asset
            // route reads which asset type a viewer wants from the query ("?animatn_id=", "?texture_id=", "?mesh_id="), so
            // one capability, one pause queue and one bandwidth limit cover all three. The simulator serves none of it,
            // and when Aperture cannot be reached none of them is offered.
            try
            {
                string externalBaseURL = GetApertureBaseURL(caps);
                string externalURL = GetApertureHttUrl(caps, capID);
                string addCapURL = externalBaseURL + ADD_CAPS_TOKEN_URL + m_apToken + "/" + capID.ToString();

                WebRequest req = WebRequest.Create(addCapURL);
                HttpWebResponse response = (HttpWebResponse)req.GetResponse();

                if (response.StatusCode != HttpStatusCode.OK)
                {
                    throw new Exception("Got response '" + response.StatusDescription + "' while trying to register CAPS with HTT");
                }

                //register this cap url with the server
                caps.RegisterHandler("GetTexture", externalURL,
                    () => this.PauseAperture(caps, capID),
                    () => this.ResumeAperture(caps, capID),
                    (int bwMax) => this.SetApertureBandwidth(caps, capID, bwMax));

                // Registered whether or not meshes are enabled, because a viewer with ViewerAsset fetches sounds,
                // animations and the rest through it.
                caps.RegisterHandler("ViewerAsset", externalURL);

                ISimulatorFeaturesModule SimulatorFeatures = m_Scene.RequestModuleInterface<ISimulatorFeaturesModule>();
                if ((SimulatorFeatures != null) && (SimulatorFeatures.MeshEnabled == true))
                {
                    // The same cap ID for mesh and textures: the token bucket in Aperture balances the available
                    // bandwidth between them, and pausing the texture capability pauses meshes as well.
                    caps.RegisterHandler("GetMesh", externalURL);
                }
            }
            catch (Exception e)
            {
                m_log.ErrorFormat(
                    "[APERTURE] Could not contact the aperture texture server to register caps on region {0}. Server returned error {1}",
                    caps.RegionName, e.Message);
            }

            IRequestHandler requestHandler;

            // Upload Baked Texture
            UploadBakedTextureHandler uploadHandler = new UploadBakedTextureHandler(m_Scene, caps);
            requestHandler = new RestStreamHandler("POST", "/CAPS/" + caps.CapsObjectPath + m_uploadBakedTexturePath, uploadHandler.UploadBakedTexture);
            caps.RegisterHandler("UploadBakedTexture", requestHandler);

            requestHandler = new RestStreamHandler("POST", caps.CapsBase + "/" + UUID.Random(), GetObjectCostHandler);
            caps.RegisterHandler("GetObjectCost", requestHandler);

            requestHandler = new RestStreamHandler("POST", caps.CapsBase + "/" + UUID.Random(), ResourceCostsSelected);
            caps.RegisterHandler("ResourceCostSelected", requestHandler);

            requestHandler = new RestStreamHandler("POST", caps.CapsBase + "/" + UUID.Random(), GetObjectPhysicsDataHandler);
            caps.RegisterHandler("GetObjectPhysicsData", requestHandler);
        }

        private void SetApertureBandwidth(Caps caps, UUID capID, int bwMax)
        {
            string externalBaseURL = GetApertureBaseURL(caps);
            string addCapURL = externalBaseURL + LIMIT_TOKEN_URL + m_apToken + "/" + capID.ToString() + "/" + bwMax.ToString();

            WebRequest req = WebRequest.Create(addCapURL);
            HttpWebResponse response = (HttpWebResponse)req.GetResponse();

            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new Exception("Got response '" + response.StatusDescription + "' while trying to limit aperture services");
            }
        }

        private void ResumeAperture(Caps caps, UUID capID)
        {
            string externalBaseURL = GetApertureBaseURL(caps);
            string addCapURL = externalBaseURL + RESUME_TOKEN_URL + m_apToken + "/" + capID.ToString();

            WebRequest req = WebRequest.Create(addCapURL);
            HttpWebResponse response = (HttpWebResponse)req.GetResponse();

            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new Exception("Got response '" + response.StatusDescription + "' while trying to resume aperture services");
            }
        }

        private void PauseAperture(Caps caps, UUID capID)
        {
            string externalBaseURL = GetApertureBaseURL(caps);
            string addCapURL = externalBaseURL + PAUSE_TOKEN_URL + m_apToken + "/" + capID.ToString();

            WebRequest req = WebRequest.Create(addCapURL);
            HttpWebResponse response = (HttpWebResponse)req.GetResponse();

            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new Exception("Got response '" + response.StatusDescription + "' while trying to pause aperture services");
            }
        }

        private string GetApertureHttUrl(Caps caps, UUID capID)
        {
            string externalURL = GetApertureBaseURL(caps) + "/CAPS/HTT/" + capID.ToString();
            return externalURL;
        }

        private string GetApertureBaseURL(Caps caps)
        {
            string externalBaseURL = caps.HostName + ":" + m_apPort;
            return externalBaseURL;
        }

        public void DeregisterCaps(UUID agentID, Caps caps)
        {
            string[] deregister = {"GetTexture", "GetMesh"};

            foreach (string which in deregister)
            {
                // GetMesh is not offered when meshes are disabled, and neither is offered when Aperture was down at login.
                if (caps.CapsHandlers.ContainsCap(which))
                    DoDeregisterSingleApertureCap(caps, which);
            }
        }

        private void DoDeregisterSingleApertureCap(Caps caps, string which)
        {
            try
            {
                string externalBaseURL = caps.HostName + ":" + m_apPort;
                string externalURL = caps.CapsHandlers[which].ExternalHandlerURL;
                string capuuid = externalURL.Replace(externalBaseURL + "/CAPS/HTT/", String.Empty);
                UUID capID = UUID.Zero;

                // parse the path and search for the avatar with it registered
                if (UUID.TryParse(capuuid, out capID))
                {
                    string remCapURL = externalBaseURL + REM_CAPS_TOKEN_URL + m_apToken + "/" + capID.ToString();
                    WebRequest req = WebRequest.Create(remCapURL);
                    HttpWebResponse response = (HttpWebResponse)req.GetResponse();

                    if (response.StatusCode != HttpStatusCode.OK)
                    {
                        throw new Exception("Got response '" + response.StatusDescription + "' while trying to deregister CAPS with HTT");
                    }
                }
            }
            catch (Exception e)
            {
                m_log.ErrorFormat(
                    "[APERTURE] Could not contact the aperture texture server to deregister caps on region {0}. Server returned error {1}",
                    caps.RegionName, e.Message);
            }
        }

        protected class UploadBakedTextureHandler
        {
//            private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

            private Scene m_Scene;
            private Caps m_Caps;

            public UploadBakedTextureHandler(Scene scene, Caps caps)
            {
                m_Scene = scene;
                m_Caps = caps;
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
            public string UploadBakedTexture(
                string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                try
                {
                    AssetStore assetCache = m_Scene.CommsManager.AssetCache;
                    IJ2KDecoder layerDecoder = m_Scene.RequestModuleInterface<IJ2KDecoder>();
                    String uploaderPath = m_Caps.CapsBase + "/" + UUID.Random();
                    BakedTextureUploader uploader = new BakedTextureUploader(m_Caps, uploaderPath, assetCache, layerDecoder);
                    m_Caps.HttpListener.AddStreamHandler(new BinaryStreamHandler("POST", uploaderPath, uploader.BakedTextureUploaded));

                    string uploaderURL = m_Caps.HttpListener.ServerURI + uploaderPath;
                    LLSDAssetUploadResponse uploadResponse = new LLSDAssetUploadResponse();
                    uploadResponse.uploader = uploaderURL;
                    uploadResponse.state = "upload";
                    return LLSDHelpers.SerializeLLSDReply(uploadResponse);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[UPLOAD BAKED TEXTURE HANDLER]: {0}{1}", e.Message, e.StackTrace);
                }

                return null;
            }

            protected class BakedTextureUploader
            {
                private Caps m_Caps;
                private string m_uploaderPath;
                private AssetStore m_assetCache;
                private IJ2KDecoder m_layerDecoder;

                public BakedTextureUploader(Caps caps, string path, AssetStore assetCache, IJ2KDecoder layerDecoder)
                {
                    m_uploaderPath = path;
                    m_Caps = caps;
                    m_assetCache = assetCache;
                    m_layerDecoder = layerDecoder;
                }

                /// <summary>
                /// Handle raw uploaded baked texture data.
                /// </summary>
                /// <param name="data"></param>
                /// <param name="path"></param>
                /// <param name="param"></param>
                /// <returns></returns>
                public string BakedTextureUploaded(byte[] data, string path, string param)
                {
                    String result;
                    bool decodeFailed = false;
                    UUID newAssetID = UUID.Random();

                    if (data.Length <= 0)
                    {
                        m_log.ErrorFormat("[CAPS]: Invalid length {0} on UploadBakeRequestPut for {1}", data.Length, path);
                        decodeFailed = true;
                    }
                    else if (m_layerDecoder != null)
                    {
                        decodeFailed = (m_layerDecoder.Decode(newAssetID, data) == false);
                    }

                    if (decodeFailed)
                    {
                        Hashtable badReply = new Hashtable();
                        badReply["state"] = "error";
                        badReply["new_asset"] = UUID.Zero;
                        result = LLSDHelpers.SerializeLLSDReply(badReply);
                    }
                    else
                    {
                        AssetBase asset = new AssetBase(newAssetID, "Baked Texture", (sbyte)AssetType.Texture, m_Caps.AgentID.ToString());
                        asset.Data = data;
                        //Persist baked textures as we will use them in the baked texture cache
                        //asset.Temporary = true;
                        asset.Local = true;
                        m_assetCache.AddAsset(asset, AssetRequestInfo.GenericNetRequest());

                        LLSDAssetUploadComplete uploadComplete = new LLSDAssetUploadComplete();
                        uploadComplete.new_asset = newAssetID.ToString();
                        uploadComplete.new_inventory_item = UUID.Zero;
                        uploadComplete.state = "complete";

                        result = LLSDHelpers.SerializeLLSDReply(uploadComplete);
                        // m_log.DebugFormat("[BAKED TEXTURE UPLOADER]: baked texture upload completed for {0}", newAssetID);
                    }

                    m_Caps.HttpListener.RemoveStreamHandler("POST", m_uploaderPath);
                    return (result);
                }
            }
        }

        protected string GetObjectCostHandler(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            // m_log.DebugFormat("[ASSETCAPS] Got a GetObjectCost Packet {0}.", request);

            OSDMap resp = new OSDMap();
            OSDMap requestmap = (OSDMap)OSDParser.DeserializeLLSDXml(Utils.StringToBytes(request));
            OSDArray itemsRequested = (OSDArray)requestmap["object_ids"];

            foreach (OSDUUID osdItemId in itemsRequested)
            {
                UUID itemId = osdItemId.AsUUID();
                SceneObjectPart item = m_Scene.GetSceneObjectPart(itemId);
                JoltPrim physActor;

                if (item != null)
                {
                    SceneObjectGroup parent = item.ParentGroup;
                    OSDMap object_data = new OSDMap();

                    object_data["linked_set_resource_cost"] = parent.LandImpact;
                    object_data["resource_cost"] = item.ServerWeight;

                    physActor = item.PhysActor;
                    if (physActor != null)
                        object_data["physics_cost"] = (float)physActor.TotalComplexity;
                    else
                        object_data["physics_cost"] = 0.0; 
                    
                    physActor = parent.RootPart.PhysActor;
                    if (physActor != null)
                        object_data["linked_set_physics_cost"] = (float)physActor.TotalComplexity;
                    else
                        object_data["linked_set_physics_cost"] = 0.0;

                    resp[itemId.ToString()] = object_data;
                }
            }

            string response = OSDParser.SerializeLLSDXmlString(resp);
            // m_log.DebugFormat("[ASSETCAPS] Sending a GetObjectCost Response {0}.", response);
            return response;
        }

        protected string ResourceCostsSelected(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            //m_log.DebugFormat("[ASSETCAPS] Got a ResourceCostsSelected Packet {0}.", request);
            OSDMap resp = new OSDMap();
            OSDMap requestmap = (OSDMap)OSDParser.DeserializeLLSDXml(Utils.StringToBytes(request));

            float streaming_cost = 0.0f;
            float simulation_cost = 0.0f;
            float physics_cost = 0.0f;

            // I dont see selected_prims ever sent but we cover our ass just in case
            string[] tags = { "selected_roots", "selected_prims" };
            foreach (string value in tags)
            {
                if (requestmap.ContainsKey(value) == false)
                    continue;

                OSDArray itemsRequested = (OSDArray)requestmap[value];
                foreach (OSDUUID osdItemId in itemsRequested)
                {
                    UUID itemId = osdItemId.AsUUID();
                    SceneObjectPart item = m_Scene.GetSceneObjectPart(itemId);
                    JoltPrim physActor;

                    if (item != null)
                    {
                        SceneObjectGroup parent = item.ParentGroup;

                        physActor = parent.RootPart.PhysActor;
                        if (physActor != null)
                            physics_cost += (float)physActor.TotalComplexity;
                        streaming_cost += parent.StreamingCost;
                        simulation_cost += parent.ServerWeight;
                    }
                }
            }

            OSDMap object_data = new OSDMap();
            object_data["physics"] = physics_cost;
            object_data["streaming"] = streaming_cost;
            object_data["simulation"] = simulation_cost;
            resp["selected"] = object_data;

            string response = OSDParser.SerializeLLSDXmlString(resp);
            //m_log.DebugFormat("[ASSETCAPS] Sending a ResourceCostsSelected Response {0}.", response);
            return response;
        } 


        protected string GetObjectPhysicsDataHandler(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            // m_log.DebugFormat("[ASSETCAPS] Got a GetObjectPhysicsData Packet {0}.", request);

            OSDMap resp = new OSDMap();
            OSDMap requestmap = (OSDMap)OSDParser.DeserializeLLSDXml(Utils.StringToBytes(request));
            OSDArray itemsRequested = (OSDArray)requestmap["object_ids"];

            foreach (OSDUUID osdItemId in itemsRequested)
            {
                UUID itemId = osdItemId.AsUUID();
                SceneObjectPart item = m_Scene.GetSceneObjectPart(itemId);

                if ((item != null) && (item.PhysActor != null))
                {
                    Physics.Manager.IMaterial material = item.PhysActor.Properties.Material;
                    OSDMap object_data = new OSDMap();

                    object_data["PhysicsShapeType"] = (byte)item.Shape.PreferredPhysicsShape;       // obj.PhysicsShapeType;
                    object_data["Density"] = material.Density;                                      // obj.Density;
                    object_data["Friction"] = material.StaticFriction;                              // obj.Friction;
                    object_data["Restitution"] = material.Restitution;                              // obj.Restitution;
                    object_data["GravityMultiplier"] = 1.0f;                                        // material.obj.GravityModifier;

                    resp[itemId.ToString()] = object_data;
                }
            }

            string response = OSDParser.SerializeLLSDXmlString(resp);
            // m_log.DebugFormat("[ASSETCAPS] Sending a GetObjectPhysicsData Response {0}.", response);
            return response;
        }

    }
}
