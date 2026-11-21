// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using log4net;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.CoreModules.Capabilities
{
    /// <summary>
    /// <c>ModifyMaterialParams</c> (handoff brief 17 stage d, ADR 0042 point 5, docs/pbr-materials.md "Applying a material: who may, and which assets"): how a viewer applies a PBR material to a face, removes
    /// it, and sets or clears the face's override (<c>LLGLTFMaterialList::modifyMaterialCoro</c>). <c>POST</c> an LLSD array (XML, <c>requestPostWithLLSD</c>) of at most 255 maps
    /// <c>{ object_id, side, asset_id?, gltf_json? }</c>; each is checked and applied on its own, in order, and the answer is <c>{ success: true }</c> when every one was applied, else
    /// <c>{ success: false, message }</c> with one fixed phrase. The viewer's request is the only way a client changes a face's material (it never sends the <c>0x80</c> extra parameter). A URL is a random
    /// UUID and is never logged.
    /// </summary>
    public class ModifyMaterialParamsModule : INonSharedRegionModule
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The body bound: 255 entries of the largest override (8 KiB of JSON, its quotes escaped in LLSD XML) and room for their keys.</summary>
        public const int MaxRequestBytes = 3 * 1024 * 1024;

        private Scene m_scene;

        public string Name { get { return "ModifyMaterialParamsModule"; } }

        public Type ReplaceableInterface { get { return null; } }

        public void Initialize(IConfigSource source) { }

        public void AddRegion(Scene scene) { m_scene = scene; }

        public void RegionLoaded(Scene scene) { scene.EventManager.OnRegisterCaps += OnRegisterCaps; }

        public void RemoveRegion(Scene scene)
        {
            scene.EventManager.OnRegisterCaps -= OnRegisterCaps;
            m_scene = null;
        }

        public void Close() { }

        private void OnRegisterCaps(UUID agentId, Caps caps)
        {
            RegisterCaps(m_scene, agentId, caps);
        }

        /// <summary>Registers the capability for one agent. Public so a test can do it with a scene and a Caps.</summary>
        public static void RegisterCaps(Scene scene, UUID agentId, Caps caps)
        {
            Handler handler = new Handler(scene, agentId);
            caps.RegisterHandler("ModifyMaterialParams", new RestStreamHandler("POST", caps.CapsBase + "/" + UUID.Random(), handler.Handle) { MaxRequestBytes = MaxRequestBytes });
        }

        /// <summary>What the capability does for one agent, away from the HTTP plumbing.</summary>
        public class Handler
        {
            private readonly Scene m_scene;
            private readonly UUID m_agentId;

            public Handler(Scene scene, UUID agentId)
            {
                m_scene = scene;
                m_agentId = agentId;
            }

            private static string Answer(bool success, string message = null)
            {
                OSDMap map = new OSDMap { ["success"] = OSD.FromBoolean(success) };
                if (message != null)
                    map["message"] = OSD.FromString(message);
                return OSDParser.SerializeLLSDXmlString(map);
            }

            public string Handle(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                try
                {
                    GltfMaterialService service = m_scene.GltfMaterials;

                    // A change is an agent's in this region: one standing in it (a viewer that is only a neighbour's child agent edits nothing here, as by UDP).
                    ScenePresence presence = m_scene.GetScenePresence(m_agentId);
                    if (presence == null || presence.IsDeleted || presence.IsChildAgent)
                    {
                        httpResponse.StatusCode = 403;
                        return Answer(false, "You may not modify that object.");
                    }

                    // Every request costs at least one entry of the agent's limit, taken before the body is read: a request the guard or the entry limit refuses, or an empty array, has cost its one, and an agent over
                    // its limit is refused (429) before anything is parsed, so no one makes the region parse bodies of up to 3 MiB without limit.
                    if (!service.Limiter.TryTake(m_agentId, service.Settings.UpdatesPerAgentPerMinute, 1))
                    {
                        m_log.DebugFormat("[PBR MATERIALS]: Agent {0} is over its limit of material changes", m_agentId);
                        httpResponse.StatusCode = 429;
                        return Answer(false, "Too many requests.");
                    }

                    // The guard measures the bytes before the parser reads them (no DOCTYPE or entity, nesting, node count, the longest text); a body that is not an array of entries is refused whole.
                    OSD parsed = null;
                    if (!LlsdGuard.TryRead(request, MaxRequestBytes, out string body, out bool isXml, out _) || !isXml || !LlsdGuard.TryParse(body, isXml, MaxTextLength, out parsed, out _) || !(parsed is OSDArray entries))
                    {
                        httpResponse.StatusCode = 400;
                        return Answer(false, "The request is not valid.");
                    }

                    if (entries.Count > service.Settings.MaxUpdatesPerRequest)
                    {
                        httpResponse.StatusCode = 400;
                        return Answer(false, "There are too many changes in one request.");
                    }

                    // The rest of the entries (the first was taken above), all of them or none: a flood of refused entries is a flood all the same, and a request whose rest does not fit changes nothing (it keeps its one).
                    if (entries.Count > 1 && !service.Limiter.TryTake(m_agentId, service.Settings.UpdatesPerAgentPerMinute, entries.Count - 1))
                    {
                        m_log.DebugFormat("[PBR MATERIALS]: Agent {0} is over its limit of material changes", m_agentId);
                        httpResponse.StatusCode = 429;
                        return Answer(false, "Too many requests.");
                    }

                    // One rule for the request: it reads each asset it is asked about once and waits for an arriving item once, for all the entries.
                    MaterialAssetUse use = m_scene.NewMaterialAssetUse(m_agentId);
                    string first = null;
                    foreach (OSD entry in entries)
                    {
                        string refusal = Apply(service, use, entry);
                        if (refusal != null && first == null)
                            first = refusal;
                    }

                    return first == null ? Answer(true) : Answer(false, first);
                }
                catch (Exception e)
                {
                    // The type only: nothing in a request is worth logging whole.
                    m_log.ErrorFormat("[PBR MATERIALS]: A material change from {0} failed ({1})", m_agentId, e.GetType().Name);
                    httpResponse.StatusCode = 500;
                    return Answer(false, "The change could not be made.");
                }
            }

            /// <summary>The longest text in a request: twice the checker's limit for an override, so an override that is too long is that entry's refusal and only a text far beyond it refuses the request.</summary>
            private const int MaxTextLength = 2 * GltfMaterialDocument.MaxJsonBytes;

            /// <summary>One entry: its refusal as a fixed phrase, or null when it was applied. Every refusal puts the prim back for the asker, and for no one else.</summary>
            private string Apply(GltfMaterialService service, MaterialAssetUse use, OSD entry)
            {
                OSDMap map = entry as OSDMap;
                if (map == null || !map.TryGetValue("object_id", out OSD objectValue) || objectValue.Type != OSDType.UUID || !map.TryGetValue("side", out OSD sideValue) || sideValue.Type != OSDType.Integer)
                    return "That change is not valid.";

                bool hasAsset = map.TryGetValue("asset_id", out OSD assetValue);
                bool hasJson = map.TryGetValue("gltf_json", out OSD jsonValue);
                if ((hasAsset && assetValue.Type != OSDType.UUID) || (hasJson && jsonValue.Type != OSDType.String) || (!hasAsset && !hasJson))
                    return "That change is not valid.";

                UUID objectId = objectValue.AsUUID();
                int side = sideValue.AsInteger();

                SceneObjectPart part = m_scene.GetSceneObjectPart(objectId);
                if (part == null || part.ParentGroup == null || part.ParentGroup.IsDeleted)
                    return "The object cannot be found.";

                string refusal = Check(service, use, part, side, hasAsset ? assetValue.AsUUID() : UUID.Zero, hasAsset, hasJson ? jsonValue.AsString() : null);
                if (refusal != null)
                {
                    m_log.DebugFormat("[PBR MATERIALS]: Agent {0}: a change to object {1} was refused", m_agentId, objectId);
                    service.SendAsItIs(m_agentId, part);
                }
                return refusal;
            }

            private string Check(GltfMaterialService service, MaterialAssetUse use, SceneObjectPart part, int side, UUID assetId, bool hasAsset, string json)
            {
                // The permission is a texture edit's: the right to modify the object (an attachment's wearer, a friend who was given edit, a god where the grid has them).
                if (!m_scene.Permissions.CanEditObject(part.ParentGroup.UUID, m_agentId, (uint)PermissionMask.Modify))
                    return "You may not modify that object.";

                if (!service.SideIsValid(part, side))
                    return "That face does not exist.";

                if (hasAsset && !use.MayName(part.ParentGroup, assetId))
                    return "That material cannot be used.";

                GltfOverride gltfOverride = null;
                if (!string.IsNullOrEmpty(json))
                {
                    if (!GltfMaterialDocument.TryReadOverride(json, out gltfOverride, out string reason))
                        return "That override cannot be applied: " + reason;
                }

                GltfChange change = hasAsset ? service.SetMaterial(part, side, assetId, gltfOverride) : service.SetOverride(part, side, gltfOverride);
                switch (change)
                {
                    case GltfChange.Applied:
                        return null;
                    case GltfChange.NoMaterialOnFace:
                        return "That face has no material.";
                    case GltfChange.BadFace:
                        return "That face does not exist.";
                    case GltfChange.ObjectGone:
                        return "The object cannot be found.";
                    case GltfChange.BadOverride:
                        return "That override cannot be applied.";
                    default:
                        return "The object cannot hold that.";
                }
            }
        }
    }
}
