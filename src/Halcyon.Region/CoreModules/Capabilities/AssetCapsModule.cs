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
using System.Linq;
using System.Net.Http;

using log4net;
using Halcyon.Configuration;

using LibreMetaverse;
using JoltPrim = Halcyon.Physics.JoltPrim;
using LibreMetaverse.StructuredData;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Physics.Manager;
using Halcyon.Framework.Communications.Capabilities;

using Caps = Halcyon.Framework.Communications.Capabilities.Caps;
using OSDMap = LibreMetaverse.StructuredData.OSDMap;
using OSDArray = LibreMetaverse.StructuredData.OSDArray;

namespace Halcyon.Region.CoreModules.Capabilities
{
    public class AssetCapsModule : INonSharedRegionModule
    {
        private static readonly ILog m_log =
            LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private Scene m_Scene;

        private ApertureRegionSettings m_settings;
        private string[] m_explicitInstances;
        private ApertureControl m_control;
        private readonly ApertureTiming m_timing;
        private readonly HttpMessageHandler m_handler;

        // What the region sends Aperture: pinned by ApertureTests, which builds the same requests from these.
        internal const string ADD_CAPS_TOKEN_URL = "/CAPS/HTT/ADDCAP/";
        internal const string REM_CAPS_TOKEN_URL = "/CAPS/HTT/REMCAP/";
        internal const string PAUSE_TOKEN_URL = "/CAPS/HTT/PAUSE/";
        internal const string RESUME_TOKEN_URL = "/CAPS/HTT/RESUME/";
        internal const string LIMIT_TOKEN_URL = "/CAPS/HTT/LIMIT/";

        /// <summary>What follows the base address in the URL a viewer is given: <c>{base}/CAPS/HTT/{capability}</c>.</summary>
        internal const string CAPABILITY_PATH = "/CAPS/HTT/";

        private const string m_uploadBakedTexturePath = "0010/";

        /// <summary>What a viewer is told when the region cannot give an agent a session because no Aperture instance answered: fixed, and no internal detail.</summary>
        public const string ApertureUnavailableReason = "This grid's asset service is unavailable. Please try again later.";

        public AssetCapsModule() : this(null, null)
        {
        }

        /// <param name="timing">Timeouts and retries of the control calls; null for the defaults. For tests.</param>
        /// <param name="handler">The HTTP stack of the control calls; null for the real one. For tests.</param>
        public AssetCapsModule(ApertureTiming timing, HttpMessageHandler handler)
        {
            m_timing = timing;
            m_handler = handler;
        }

#region IRegionModuleBase Members

        public Type ReplaceableInterface
        {
            get { return null; }
        }

        /// <summary>The setting the region cannot do without: Aperture refuses to run without the same token.</summary>
        public const string TokenSetting = ApertureRegionSettings.TokenKey;

        /// <summary>
        /// Says what is missing or wrong in the configuration for the region to drive Aperture, or null when nothing is.
        /// Aperture is mandatory (ADR 0027 point 9): the simulator serves no textures or meshes itself, so a region that
        /// cannot register capabilities with Aperture is a region nobody can see anything in. Besides the token, the optional
        /// settings for several instances (<c>aperture_server_url</c>, <c>aperture_server_control_urls</c>,
        /// <c>aperture_server_resync_seconds</c>) are checked: a value that cannot be used is reported, not guessed at.
        /// </summary>
        public static string ApertureConfigurationProblem(IConfigSource source)
        {
            string problem;
            ApertureRegionSettings.Read(source, out problem);
            return problem;
        }

        public void Initialize(IConfigSource source)
        {
            string problem;
            m_settings = ApertureRegionSettings.Read(source, out problem);
            if (problem != null)
                throw new InvalidOperationException("[APERTURE] " + problem);

            // [Network] public_url and aperture_server_url are both addresses a viewer is handed: an https seed with http textures is a half-secure grid.
            string schemeWarning = PublicUrlSetting.SchemeWarning(PublicUrlSetting.Read(source), "[Startup] " + ApertureRegionSettings.PublicUrlKey,
                m_settings.PublicBaseUrl, "textures and meshes");
            if (schemeWarning != null)
                m_log.Warn("[APERTURE] " + schemeWarning);

            m_explicitInstances = m_settings.ControlUrls.Count > 0 ? m_settings.ControlUrls.ToArray() : null;
            m_control = new ApertureControl(m_settings.Token, m_timing, m_handler);
        }

        public void AddRegion(Scene pScene)
        {
            m_Scene = pScene;
        }

        public void RemoveRegion(Scene scene)
        {
            m_Scene.EventManager.OnRegisterCaps -= RegisterCaps;
            m_Scene.EventManager.OnDeregisterCaps -= DeregisterCaps;
            m_Scene = null;
            m_control?.Dispose();
        }

        public void RegionLoaded(Scene scene)
        {
            m_Scene.EventManager.OnRegisterCaps += RegisterCaps;
            m_Scene.EventManager.OnDeregisterCaps += DeregisterCaps;

            if (m_settings.ResyncSeconds > 0)
                m_control.StartResync(TimeSpan.FromSeconds(m_settings.ResyncSeconds));

            if (m_explicitInstances != null || m_settings.PublicBaseUrl != null)
            {
                m_log.InfoFormat("[APERTURE] {0}: viewers are sent to {1}; control calls go to {2}; capabilities are re-sent every {3}.",
                    scene.RegionInfo.RegionName,
                    m_settings.PublicBaseUrl ?? "this host's Aperture on port " + m_settings.Port,
                    m_explicitInstances != null ? String.Join(", ", m_explicitInstances) : "this host's Aperture on port " + m_settings.Port,
                    m_settings.ResyncSeconds > 0 ? m_settings.ResyncSeconds + " s" : "never");
            }
        }

        public void Close()
        {
            m_control?.Dispose();
        }

        public string Name
        {
            get { return "AssetCapsModule"; }
        }

        #endregion

        /// <summary>The Aperture control calls this module makes (for tests).</summary>
        public ApertureControl Control
        {
            get { return m_control; }
        }

        public void RegisterCaps(UUID agentID, Caps caps)
        {
            UUID capID = UUID.Random();

            // One Aperture capability serves GetTexture, GetMesh and ViewerAsset (ADR 0027 point 8): Aperture's asset
            // route reads which asset type a viewer wants from the query ("?animatn_id=", "?texture_id=", "?mesh_id="), so
            // one capability, one pause queue and one bandwidth limit cover all three. The simulator serves none of it.
            // Aperture is mandatory (ADR 0027): when no instance acknowledges the registration the agent is refused a session
            // (Caps.RefusalReason, read by CapabilitiesModule.CreateCaps) instead of being left with an avatar that cannot load
            // anything, and nothing else is registered for it.
            bool registered = false;
            try
            {
                string localBase = GetApertureBaseURL(caps);
                string[] instances = m_explicitInstances ?? new[] { localBase };
                string externalURL = (m_settings.PublicBaseUrl ?? localBase) + CAPABILITY_PATH + capID.ToString();

                if (m_control.Register(capID, instances))
                {
                    //register this cap url with the server
                    caps.RegisterHandler("GetTexture", externalURL,
                        () => m_control.Pause(capID),
                        () => m_control.Resume(capID),
                        (int bwMax) => m_control.SetLimit(capID, bwMax));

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

                    registered = true;
                }
                else
                {
                    m_log.ErrorFormat("[APERTURE] Aperture could not be reached to register caps on region {0}: agent {1} is refused a session.", caps.RegionName, agentID);
                }
            }
            catch (Exception e)
            {
                m_log.ErrorFormat(
                    "[APERTURE] Could not register caps with Aperture on region {0}: {1}: agent {2} is refused a session.",
                    caps.RegionName, e.Message, agentID);
            }

            if (!registered)
            {
                caps.RefusalReason = ApertureUnavailableReason;
                return;
            }

            IRequestHandler requestHandler;

            // Upload Baked Texture
            UploadBakedTextureHandler uploadHandler = new UploadBakedTextureHandler(m_Scene, caps);
            requestHandler = new RestStreamHandler("POST", "/CAPS/" + caps.CapsObjectPath + m_uploadBakedTexturePath, uploadHandler.UploadBakedTexture) { MaxRequestBytes = Caps.MaxAskBytes };
            caps.RegisterHandler("UploadBakedTexture", requestHandler);

            requestHandler = new RestStreamHandler("POST", caps.CapsBase + "/" + UUID.Random(), GetObjectCostHandler) { MaxRequestBytes = Caps.MaxListAskBytes };
            caps.RegisterHandler("GetObjectCost", requestHandler);

            requestHandler = new RestStreamHandler("POST", caps.CapsBase + "/" + UUID.Random(), ResourceCostsSelected) { MaxRequestBytes = Caps.MaxListAskBytes };
            caps.RegisterHandler("ResourceCostSelected", requestHandler);

            requestHandler = new RestStreamHandler("POST", caps.CapsBase + "/" + UUID.Random(), GetObjectPhysicsDataHandler) { MaxRequestBytes = Caps.MaxListAskBytes };
            caps.RegisterHandler("GetObjectPhysicsData", requestHandler);
        }

        /// <summary>The one Aperture on the region's own host: what the region used before it knew about several.</summary>
        private string GetApertureBaseURL(Caps caps)
        {
            return caps.HostName + ":" + m_settings.Port;
        }

        public void DeregisterCaps(UUID agentID, Caps caps)
        {
            // GetTexture is registered exactly when the capability was acknowledged (and GetMesh and ViewerAsset share its ID);
            // nothing is offered, and so nothing to remove, for an agent that was refused because Aperture could not be reached.
            if (m_control == null || !caps.CapsHandlers.ContainsCap("GetTexture"))
                return;

            string url = caps.CapsHandlers["GetTexture"].ExternalHandlerURL;
            int at = url == null ? -1 : url.LastIndexOf(CAPABILITY_PATH, StringComparison.Ordinal);
            UUID capID;
            if (at >= 0 && UUID.TryParse(url.Substring(at + CAPABILITY_PATH.Length), out capID))
                m_control.Remove(capID);   // queued: this runs inside CapabilitiesModule's lock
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
                    BakedTextureUploader uploader = new BakedTextureUploader(m_Scene, m_Caps, assetCache, layerDecoder);

                    LLSDAssetUploadResponse uploadResponse = new LLSDAssetUploadResponse();
                    uploadResponse.uploader = m_Caps.RegisterUploader(uploader.BakedTextureUploaded, Caps.MaxUploadBytes);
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
                private Scene m_Scene;
                private Caps m_Caps;
                private AssetStore m_assetCache;
                private IJ2KDecoder m_layerDecoder;

                public BakedTextureUploader(Scene scene, Caps caps, AssetStore assetCache, IJ2KDecoder layerDecoder)
                {
                    m_Scene = scene;
                    m_Caps = caps;
                    m_assetCache = assetCache;
                    m_layerDecoder = layerDecoder;
                }

                /// <summary>
                /// Handle raw uploaded baked texture data.
                /// </summary>
                /// <param name="data"></param>
                /// <returns></returns>
                public string BakedTextureUploaded(byte[] data)
                {
                    String result;
                    bool decodeFailed = false;
                    UUID newAssetID = UUID.Random();

                    if (data.Length <= 0)
                    {
                        m_log.ErrorFormat("[CAPS]: Invalid length {0} on UploadBakeRequestPut for {1}", data.Length, m_Caps.AgentID);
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

                        // The viewer asks for its new bake over UDP as soon as this answers, possibly before the AgentSetAppearance that puts the ID in its appearance reaches the
                        // region: the UDP texture path serves it (docs/legacy-viewer-paths.md item 1). Only for an agent now in the scene.
                        if (m_Scene.GetScenePresence(m_Caps.AgentID) != null)
                            m_Scene.BakeUploads.RecordUpload(m_Caps.AgentID, newAssetID);

                        LLSDAssetUploadComplete uploadComplete = new LLSDAssetUploadComplete();
                        uploadComplete.new_asset = newAssetID.ToString();
                        uploadComplete.new_inventory_item = UUID.Zero;
                        uploadComplete.state = "complete";

                        result = LLSDHelpers.SerializeLLSDReply(uploadComplete);
                        // m_log.DebugFormat("[BAKED TEXTURE UPLOADER]: baked texture upload completed for {0}", newAssetID);
                    }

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


        /// <summary>
        /// What the viewer's physics edit shows of a prim: its shape type, density, friction (the static one: the viewer has one), restitution and its real gravity multiplier (the answer was 1.0
        /// whatever it was until decision 10 of ADR physics/0007, when the panel began to set it). Null for a prim with no physics actor.
        /// </summary>
        internal static OSDMap PhysicsDataOf(SceneObjectPart item)
        {
            if (item == null || item.PhysActor == null) return null;

            Physics.Manager.IMaterial material = item.PhysActor.Properties.Material;
            OSDMap object_data = new OSDMap();

            object_data["PhysicsShapeType"] = (byte)item.Shape.PreferredPhysicsShape;
            object_data["Density"] = material.Density;
            object_data["Friction"] = material.StaticFriction;
            object_data["Restitution"] = material.Restitution;
            object_data["GravityMultiplier"] = material.GravityMultiplier;
            return object_data;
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

                OSDMap object_data = PhysicsDataOf(item);
                if (object_data != null)
                {
                    resp[itemId.ToString()] = object_data;
                }
            }

            string response = OSDParser.SerializeLLSDXmlString(resp);
            // m_log.DebugFormat("[ASSETCAPS] Sending a GetObjectPhysicsData Response {0}.", response);
            return response;
        }

    }
}
