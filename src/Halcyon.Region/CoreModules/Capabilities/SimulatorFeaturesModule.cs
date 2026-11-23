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
using log4net;
using Halcyon.Configuration;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Services;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.World.Estate;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;

using OSD = LibreMetaverse.StructuredData.OSD;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.CoreModules.Capabilities
{
    /// <summary>
    /// SimulatorFeatures capability.
    /// </summary>
    /// <remarks>
    /// This is required for uploading Mesh.
    /// Since is accepts an open-ended response, we also send more information
    /// for viewers that care to interpret it.
    /// 
    /// NOTE: Part of this code was adapted from the Aurora project, specifically
    /// the normal part of the response in the capability handler.
    /// </remarks>
    public class SimulatorFeaturesModule : ISharedRegionModule, ISimulatorFeaturesModule
    {
        private static readonly ILog m_log =
            LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// The module is shared by every region of the process, so each region's capability handler is made for its own scene: what a region
        /// answers (its prim limits, its currency) is that region's, never the last region added (handoff brief 53 D2).
        /// </summary>
        private readonly System.Collections.Generic.Dictionary<Scene, EventManager.RegisterCapsEvent> m_registrations = new System.Collections.Generic.Dictionary<Scene, EventManager.RegisterCapsEvent>();

        /// <summary>
        /// Simulator features: the part that is the same for every region of the process.
        /// </summary>
        private OSDMap m_features = new OSDMap();

        private string m_MapImageServerURL = String.Empty;
        private string m_SearchURL = String.Empty;
        private bool m_MeshEnabled = true;
        private bool m_PhysicsMaterialsEnabled = true;
        private float m_RenderMaterialsCapability = 1.0f;
        private int m_MaxMaterialsPerTransaction = 50;
        private bool m_DynamicPathfindingEnabled = false;
        private bool m_ExportSupported = true;
        private int m_whisperdistance = 10;
        private int m_saydistance = 30;
        private int m_shoutdistance = 100;
        private bool m_MeshUploadAllowed = true;
        private bool m_RenderMaterialsEnabled = true;
        private string m_GridName = String.Empty;
        private string m_GridNick = String.Empty;
        private string m_GridURL = String.Empty;
        private string m_CurrencyBaseURI = String.Empty;
        private string m_DestinationGuideURL = String.Empty;
        private AnimatedObjectSettings m_animatedObjects = new AnimatedObjectSettings();
        #region ISharedRegionModule Members

        public void Initialize(IConfigSource source)
        {
            IConfig config = source.Configs["SimulatorFeatures"];
            if (config != null)
            {
                m_MapImageServerURL = config.GetString("MapImageServerURI", String.Empty);
                if (!String.IsNullOrEmpty(m_MapImageServerURL))
                {
                    m_MapImageServerURL = m_MapImageServerURL.Trim();
                    if (!m_MapImageServerURL.EndsWith("/", StringComparison.Ordinal))
                        m_MapImageServerURL = m_MapImageServerURL + "/";
                }

                m_SearchURL = config.GetString("SearchServerURI", String.Empty);
                m_MeshEnabled = config.GetBoolean("MeshEnabled", m_MeshEnabled);
                m_PhysicsMaterialsEnabled = config.GetBoolean("PhysicsMaterialsEnabled", m_MeshEnabled);
                m_RenderMaterialsCapability = config.GetFloat("RenderMaterialsCapability", m_RenderMaterialsCapability);
                m_MaxMaterialsPerTransaction = config.GetInt("MaxMaterialsPerTransaction", m_MaxMaterialsPerTransaction);
                m_DynamicPathfindingEnabled = config.GetBoolean("DynamicPathfindingEnabled", m_DynamicPathfindingEnabled);
                m_ExportSupported = config.GetBoolean("ExportSupported", m_ExportSupported);
                m_DestinationGuideURL = config.GetString("DestinationGuideURI", String.Empty).Trim();
            }

            // With the grid pages process set up ([GridPages] public_url) its destination guide is offered, unless the operator named one.
            string pagesGuide = GridPagesUrls.DestinationGuide(source, out string guideNote);
            if (guideNote != null)
                m_log.Info("[SimulatorFeatures]: " + guideNote);
            if (String.IsNullOrEmpty(m_DestinationGuideURL) && pagesGuide != null)
                m_DestinationGuideURL = pagesGuide;

            // Mesh can be uploaded only where MeshUploadFlagModule registers the capability, which reads this same key.
            config = source.Configs["Mesh"];
            if (config != null)
                m_MeshUploadAllowed = config.GetBoolean("AllowMeshUpload", m_MeshUploadAllowed);

            // Animated mesh: the limits the region holds objects to ([AnimatedObjects], the same settings the region reads).
            m_animatedObjects = AnimatedObjectSettings.FromConfig(source);

            // The materials capability is there only when RenderMaterialsModule runs, which it does unless switched off.
            config = source.Configs["RenderMaterials"];
            if (config != null)
                m_RenderMaterialsEnabled = config.GetBoolean("Enabled", m_RenderMaterialsEnabled);

            // What the grid calls itself and where its services are, for the viewer's OpenSimExtras.
            config = source.Configs["GridInfo"];
            if (config != null)
            {
                m_GridName = config.GetString("gridname", String.Empty).Trim();
                m_GridNick = config.GetString("gridnick", String.Empty).Trim();
                m_GridURL = config.GetString("login", String.Empty).Trim();
                m_CurrencyBaseURI = config.GetString("economy", String.Empty).Trim();
            }

            // Now the chat params to be returned by the SimulatorFeatures response
            config = source.Configs["Chat"];
            if (config != null)
            {
                m_whisperdistance = config.GetInt("whisper_distance", m_whisperdistance);
                m_saydistance = config.GetInt("say_distance", m_saydistance);
                m_shoutdistance = config.GetInt("shout_distance", m_shoutdistance);
            }

            AddDefaultFeatures();
        }

        public void AddRegion(Scene s)
        {
            s.RegisterModuleInterface<ISimulatorFeaturesModule>(this);

            EventManager.RegisterCapsEvent registration = (agentID, caps) => RegisterCaps(s, agentID, caps);
            lock (m_registrations)
                m_registrations[s] = registration;
            s.EventManager.OnRegisterCaps += registration;
        }

        public void RemoveRegion(Scene s)
        {
            EventManager.RegisterCapsEvent registration;
            lock (m_registrations)
            {
                if (!m_registrations.TryGetValue(s, out registration))
                    return;
                m_registrations.Remove(s);
            }
            s.EventManager.OnRegisterCaps -= registration;
        }

        public void RegionLoaded(Scene s)
        {
        }

        public void PostInitialize()
        {
        }

        public void Close() 
        { 
        }

        public string Name 
        { 
            get { return "SimulatorFeaturesModule"; } 
        }

        public Type ReplaceableInterface
        {
            get { return null; }
        }

        #endregion

        /// <summary>
        /// Add default features
        /// </summary>
        /// <remarks>
        /// TODO: These should be added from other modules rather than hardcoded.
        /// </remarks>
        private void AddDefaultFeatures()
        {
            lock (m_features)
            {
                m_features["MeshRezEnabled"] = m_MeshEnabled;
                m_features["MeshUploadEnabled"] = m_MeshEnabled && m_MeshUploadAllowed;
                m_features["MeshXferEnabled"] = m_MeshEnabled;
                m_features["PhysicsMaterialsEnabled"] = m_PhysicsMaterialsEnabled;
                if (m_RenderMaterialsEnabled)
                {
                    m_features["RenderMaterialsCapability"] = m_RenderMaterialsCapability;
                    m_features["MaxMaterialsPerTransaction"] = m_MaxMaterialsPerTransaction;
                }
                m_features["DynamicPathfindingEnabled"] = m_DynamicPathfindingEnabled;
                m_features["AvatarHoverHeightEnabled"] = true;
                // Bakes on Mesh (handoff brief 15): the viewer, told so, bakes eleven slots and sends all of them in AgentSetAppearance and the
                // cached texture requests; the region stores them with the appearance and hands them to every observer (docs/bakes-on-mesh.md).
                m_features["BakesOnMeshEnabled"] = true;
                // PBR materials (handoff brief 17 stage d, ADR 0042 point 4): the viewer's own swatch preview of a material. The material editor and the PBR tab are offered by the UpdateMaterial*
                // capabilities (llmaterialeditor.cpp, capabilitiesAvailable), not by this; GLTFEnabled is the glTF scene switch and is not announced. The terrain keys (PBRTerrainEnabled, PBRTerrainTransformsEnabled) are added by TerrainModifyRegionModule, together, only when the terrain path works (handoff brief 61).
                m_features["PBRMaterialSwatchEnabled"] = true;
                // Animated mesh (handoff brief 15 session 2): the two limits Firestorm reads from this map (llagentbenefits.cpp and llviewerobject.cpp); announced only while the region does it.
                if (m_animatedObjects.Enabled)
                {
                    OSDMap animated = new OSDMap();
                    animated["AnimatedObjectMaxTris"] = m_animatedObjects.MaxTriangles;
                    animated["MaxAgentAnimatedObjectAttachments"] = m_animatedObjects.MaxAgentAttachments;
                    m_features["AnimatedObjects"] = animated;
                }
    
                OSDMap typesMap = new OSDMap();
                typesMap["convex"] = true;
                typesMap["none"] = true;
                typesMap["prim"] = true;
                m_features["PhysicsShapeTypes"] = typesMap;
    
                // Extra information for viewers that want to use it
                OSDMap extras = new OSDMap();
                if (!String.IsNullOrEmpty(m_MapImageServerURL))
                    extras["map-server-url"] = OSD.FromString(m_MapImageServerURL);
                if (!String.IsNullOrEmpty(m_SearchURL))
                    extras["search-server-url"] = OSD.FromString(m_SearchURL);
                if (!String.IsNullOrEmpty(m_DestinationGuideURL))
                    extras["destination-guide-url"] = OSD.FromString(m_DestinationGuideURL);
                if (!String.IsNullOrEmpty(m_CurrencyBaseURI))
                    extras["currency-base-uri"] = OSD.FromString(m_CurrencyBaseURI);
                if (!String.IsNullOrEmpty(m_GridName))
                    extras["GridName"] = OSD.FromString(m_GridName);
                if (!String.IsNullOrEmpty(m_GridNick))
                    extras["GridNick"] = OSD.FromString(m_GridNick);
                if (!String.IsNullOrEmpty(m_GridURL))
                    extras["GridURL"] = OSD.FromString(m_GridURL);
                extras["ExportSupported"] = m_ExportSupported;
                extras["whisper-range"] = m_whisperdistance;
                extras["say-range"] = m_saydistance;
                extras["shout-range"] = m_shoutdistance;
                m_features["OpenSimExtras"] = extras;

                m_log.InfoFormat("[SimulatorFeatures]: mesh={0} meshUpload={1} physMat={2} exp={3} map='{4}' search='{5}'", m_MeshEnabled, m_MeshEnabled && m_MeshUploadAllowed, m_PhysicsMaterialsEnabled, m_ExportSupported, m_MapImageServerURL, m_SearchURL);
            }
        }

        public void RegisterCaps(Scene scene, UUID agentID, Caps caps)
        {
            // The first SimulatorFeatures request of this agent's capabilities proves the viewer holds every capability the seed gave it (it requests this one after ModifyRegion): a region with
            // a terrain material set then sends that agent alone one more handshake, which the viewer follows with a GET of the overrides (handoff brief 61, ADR 0043 point 5).
            int asked = 0;
            GenericHTTPMethod method = request =>
            {
                if (System.Threading.Interlocked.Exchange(ref asked, 1) == 0)
                    SendTerrainHandshake(scene, agentID);
                return HandleSimulatorFeaturesRequest(scene, request);
            };
            IRequestHandler reqHandler
                = new RestHTTPHandler("GET", "/CAPS/" + UUID.Random(), method) { MaxRequestBytes = RestStreamHandler.BodylessRequestBytes };

            caps.RegisterHandler("SimulatorFeatures", reqHandler);
        }

        private void SendTerrainHandshake(Scene scene, UUID agentID)
        {
            try
            {
                if (scene == null || !scene.TerrainMaterials.HasMaterials)
                    return;

                ScenePresence presence = scene.GetScenePresence(agentID);
                EstateManagementModule estate = scene.RequestModuleInterface<IEstateModule>() as EstateManagementModule;
                if (presence != null && !presence.IsDeleted && estate != null)
                    estate.sendRegionHandshake(presence.ControllingClient);
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[SimulatorFeatures]: The terrain handshake for {0} was not sent ({1})", agentID, e.GetType().Name);
            }
        }

        public bool MeshEnabled { get { return m_MeshEnabled; } }
        public bool PhysicsMaterialsEnabled { get { return m_PhysicsMaterialsEnabled; } }

        public void AddFeature(string name, OSD value)
        {
            lock (m_features)
                m_features[name] = value;
        }

        public bool RemoveFeature(string name)
        {
            lock (m_features)
                return m_features.Remove(name);
        }

        public bool TryGetFeature(string name, out OSD value)
        {
            lock (m_features)
                return m_features.TryGetValue(name, out value);
        }

        public OSDMap GetFeatures()
        {
            // A copy made key by key: new OSDMap(m_features) binds to a constructor that returns an empty map.
            OSDMap copy = new OSDMap();
            lock (m_features)
            {
                foreach (System.Collections.Generic.KeyValuePair<string, OSD> feature in m_features)
                    copy[feature.Key] = feature.Value;
            }
            return copy;
        }

        /// <summary>
        /// What a viewer in <paramref name="scene"/> is told: the process-wide features, with the region's own keys added to a copy of
        /// <c>OpenSimExtras</c> as the request arrives (handoff brief 53). Nothing region-specific is kept in the shared map.
        /// The prim limits are read from the scene now, because a region definition overrides the process setting and the owner can
        /// change either: <c>MinPrimScale</c> is the smallest size any part is ever given (<see cref="SceneObjectPart.MIN_PART_SCALE"/>),
        /// <c>MaxPrimScale</c> the region's non-physical maximum and <c>MaxPhysPrimScale</c> its physical one. Documented for Firestorm 7.2.5
        /// (<c>lfsimfeaturehandler.cpp</c>, <c>LFSimFeatureHandler::setSupportedFeatures</c>): the edit tool clamps to the first two only and the region
        /// info floater shows the third. <c>currency</c> is the symbol the region's money module uses in its messages, so the two cannot differ; a
        /// region with no money module announces the default, never leaves the viewer to its own <c>OS$</c>.
        /// </summary>
        public OSDMap GetFeaturesFor(Scene scene)
        {
            OSDMap features = GetFeatures();
            if (scene == null)
                return features;

            OSDMap extras = new OSDMap();
            OSD shared;
            if (features.TryGetValue("OpenSimExtras", out shared) && shared is OSDMap sharedExtras)
            {
                foreach (System.Collections.Generic.KeyValuePair<string, OSD> extra in sharedExtras)
                    extras[extra.Key] = extra.Value;
            }

            extras["MinPrimScale"] = OSD.FromReal((double)(decimal)SceneObjectPart.MIN_PART_SCALE);
            extras["MaxPrimScale"] = OSD.FromReal(scene.m_maxNonphys);
            extras["MaxPhysPrimScale"] = OSD.FromReal(scene.m_maxPhys);

            IMoneyModule money = scene.RequestModuleInterface<IMoneyModule>();
            string symbol = (money == null) ? ConfigSettings.DefaultCurrencySymbol : money.GetCurrencySymbol();
            if (!String.IsNullOrEmpty(symbol))
                extras["currency"] = OSD.FromString(symbol);

            features["OpenSimExtras"] = extras;
            return features;
        }

        private Hashtable HandleSimulatorFeaturesRequest(Scene scene, Hashtable mDhttpMethod)
        {
//            m_log.DebugFormat("[SIMULATOR FEATURES MODULE]: SimulatorFeatures request");

            //Send back data
            Hashtable responsedata = new Hashtable();
            responsedata["int_response_code"] = 200; 
            responsedata["content_type"] = "text/plain";

            responsedata["str_response_string"] = OSDParser.SerializeLLSDXmlString(GetFeaturesFor(scene));

            return responsedata;
        }
    }
}
