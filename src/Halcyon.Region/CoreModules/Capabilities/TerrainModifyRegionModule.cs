// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using log4net;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.CoreModules.Capabilities
{
    /// <summary>
    /// The <c>ModifyRegion</c> capability (handoff brief 61 stage T3, ADR 0043 point 6, docs/pbr-materials.md "Terrain"; Firestorm <c>llpbrterrainfeatures.cpp</c>: <c>LLPBRTerrainFeatures::queryRegionCoro</c>
    /// and <c>modifyRegionCoro</c>): the overrides of the region's four terrain materials. <b>GET</b> answers any agent that holds the capability (root or child: every viewer asks every region it has
    /// a circuit to) <c>{ success, overrides: [four maps] }</c> from memory; <b>POST</b> is the estate rule's (<c>CanIssueEstateCommand</c>), from a root agent standing in the region, one rate-limit unit before
    /// the body is parsed, an LLSD XML body of exactly four maps, all four applied or none. The material ids are not here: they travel in the handshake (<see cref="Halcyon.Region.CoreModules.World.Estate.EstateManagementModule"/>).
    /// Offered, and the two terrain keys of <c>SimulatorFeatures</c> announced (together), only when the region's table could be read.
    /// </summary>
    public class TerrainModifyRegionModule : INonSharedRegionModule
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>A body of more than this is 413, unread (the worst honest body, four maps with every key present, is a little under 7 KiB).</summary>
        public const int MaxPostBytes = 16 * 1024;

        public const int PostsPerMinute = 10;
        public const int GetsPerMinute = 60;

        private Scene m_scene;
        private ISimulatorFeaturesModule m_features;
        private readonly AgentRateLimiter m_reads = new AgentRateLimiter();
        private readonly AgentRateLimiter m_posts = new AgentRateLimiter();

        public string Name { get { return "TerrainModifyRegionModule"; } }

        public Type ReplaceableInterface { get { return null; } }

        public void Initialize(IConfigSource source) { }

        public void AddRegion(Scene scene) { m_scene = scene; }

        public void RegionLoaded(Scene scene)
        {
            scene.EventManager.OnRegisterCaps += OnRegisterCaps;

            // Announced only when the whole path works (the table is readable, so the capability is served): both keys together, or neither.
            if (scene.TerrainMaterials.Available)
            {
                m_features = scene.RequestModuleInterface<ISimulatorFeaturesModule>();
                if (m_features != null)
                {
                    m_features.AddFeature("PBRTerrainEnabled", OSD.FromBoolean(true));
                    m_features.AddFeature("PBRTerrainTransformsEnabled", OSD.FromBoolean(true));
                }
            }
        }

        public void RemoveRegion(Scene scene)
        {
            scene.EventManager.OnRegisterCaps -= OnRegisterCaps;
            if (m_features != null)
            {
                m_features.RemoveFeature("PBRTerrainEnabled");
                m_features.RemoveFeature("PBRTerrainTransformsEnabled");
                m_features = null;
            }
            m_scene = null;
        }

        public void Close() { }

        private void OnRegisterCaps(UUID agentId, Caps caps)
        {
            Scene scene = m_scene;
            if (scene == null || !scene.TerrainMaterials.Available)
                return;

            ModifyRegion handler = new ModifyRegion(scene, agentId, m_reads, m_posts);
            string path = caps.CapsBase + "/" + UUID.Random();
            caps.RegisterHandler("ModifyRegion", new RestStreamHandler("POST", path, handler.HandlePost) { MaxRequestBytes = MaxPostBytes });
            caps.RegisterAdditionalVerb("ModifyRegion", new RestStreamHandler("GET", path, handler.HandleGet) { MaxRequestBytes = RestStreamHandler.BodylessRequestBytes });
        }

        /// <summary>What the capability does for one agent. Public so a test can build one over a scene.</summary>
        public sealed class ModifyRegion
        {
            public sealed class Reply
            {
                public int Status;
                public OSD Body;
            }

            private readonly Scene m_scene;
            private readonly UUID m_agentId;
            private readonly AgentRateLimiter m_reads, m_posts;

            public ModifyRegion(Scene scene, UUID agentId, AgentRateLimiter reads, AgentRateLimiter posts)
            {
                m_scene = scene;
                m_agentId = agentId;
                m_reads = reads;
                m_posts = posts;
            }

            private static Reply Failure(int status, string message)
            {
                return new Reply { Status = status, Body = new OSDMap { ["success"] = OSD.FromBoolean(false), ["message"] = OSD.FromString(message) } };
            }

            /// <summary>
            /// <c>GET {cap}</c>: <c>{ success: true, overrides: [exactly four maps] }</c>, the slot's override in the viewer's short keys and an empty map for a slot with none, from memory: no database, no asset
            /// read. The map is written by <see cref="GltfOverride.ToLlsd"/>, which holds the observer's invariants whatever is stored. 60 a minute per agent.
            /// </summary>
            public Reply Get()
            {
                if (!m_reads.TryTake(m_agentId, GetsPerMinute))
                    return Failure(429, "Too many requests.");

                List<GltfOverride> stored = m_scene.TerrainMaterials.Overrides();
                OSDArray overrides = new OSDArray();
                for (uint slot = 0; slot < 4; slot++)
                {
                    GltfOverride found = stored.Find(o => o.Face == slot);
                    overrides.Add(found == null ? new OSDMap() : found.ToLlsd());
                }
                return new Reply { Status = 200, Body = new OSDMap { ["success"] = OSD.FromBoolean(true), ["overrides"] = overrides } };
            }

            /// <summary>
            /// <c>POST {cap}</c>, in this order: a root agent standing in the region (403); <b>one rate-limit unit before the body is parsed</b> (429, nothing parsed); the estate rule (403, nothing read: a parcel
            /// owner is refused); the body through <see cref="LlsdGuard"/> (XML only, text length 1 KiB) as a map with <c>overrides</c>, an array of exactly four maps (400 with a fixed phrase otherwise); each map
            /// through <see cref="GltfOverride.FromLlsd"/> (its shape and a number that is not finite refuse the whole request); all four or none. Stored whether or not the region has a material set; an unchanged
            /// request is 200 and writes nothing and tells nobody; an effective one sends every agent a handshake; a store failure is 500 and memory is as it was.
            /// </summary>
            public Reply Post(string body)
            {
                ScenePresence presence = m_scene.GetScenePresence(m_agentId);
                if (presence == null || presence.IsDeleted || presence.IsChildAgent)
                    return Failure(403, "You are not permitted to change the terrain.");
                if (!m_posts.TryTake(m_agentId, PostsPerMinute))
                    return Failure(429, "Too many requests.");
                if (!m_scene.Permissions.CanIssueEstateCommand(m_agentId, false))
                    return Failure(403, "You are not permitted to change the terrain.");

                if (!LlsdGuard.TryRead(body, MaxPostBytes, out string text, out bool isXml, out _) || !isXml
                    || !LlsdGuard.TryParse(text, isXml, LlsdGuard.MaxStringLength, out OSD parsed, out _))
                    return Failure(400, "The request is not valid.");

                if (!(parsed is OSDMap map) || !map.TryGetValue("overrides", out OSD list) || !(list is OSDArray array) || array.Count != 4)
                    return Failure(400, "The request must hold four overrides.");

                List<GltfOverride> overrides = new List<GltfOverride>();
                for (int slot = 0; slot < 4; slot++)
                {
                    if (!(array[slot] is OSDMap entry) || !GltfOverride.FromLlsd(entry, out GltfOverride record))
                        return Failure(400, "An override is not valid.");
                    record.Face = (uint)slot;
                    overrides.Add(record);
                }

                switch (m_scene.TerrainMaterials.SetOverrides(overrides))
                {
                    case TerrainChange.Failed:
                        return Failure(500, "The terrain could not be saved.");
                    case TerrainChange.Changed:
                        TellEveryone();
                        break;
                }
                return new Reply { Status = 200, Body = new OSDMap { ["success"] = OSD.FromBoolean(true) } };
            }

            // The viewer's own sequence is POST, handshake, GET: every agent, root and child, is sent the one handshake and answers with a GET (Firestorm on every handshake).
            private void TellEveryone()
            {
                try
                {
                    m_scene.RequestModuleInterface<IEstateModule>()?.sendRegionHandshakeToAll();
                }
                catch (Exception e)
                {
                    m_log.WarnFormat("[TERRAIN MATERIALS]: The handshake after a change by {0} was not sent ({1})", m_agentId, e.GetType().Name);
                }
            }

            public string HandlePost(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                return Answer(httpResponse, () => Post(request));
            }

            public string HandleGet(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                return Answer(httpResponse, Get);
            }

            private string Answer(OSHttpResponse httpResponse, Func<Reply> action)
            {
                try
                {
                    Reply reply = action();
                    httpResponse.StatusCode = reply.Status;
                    httpResponse.ContentType = "application/llsd+xml";
                    return OSDParser.SerializeLLSDXmlString(reply.Body);
                }
                catch (Exception e)
                {
                    // The type only: never the body, a map or a capability URL.
                    m_log.ErrorFormat("[TERRAIN MATERIALS]: ModifyRegion for {0} failed ({1})", m_agentId, e.GetType().Name);
                    httpResponse.StatusCode = 500;
                    httpResponse.ContentType = "application/llsd+xml";
                    return OSDParser.SerializeLLSDXmlString(new OSDMap { ["success"] = OSD.FromBoolean(false), ["message"] = OSD.FromString("The request could not be served.") });
                }
            }
        }
    }
}
