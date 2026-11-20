// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Framework;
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
    /// <c>UpdateSettingsAgentInventory</c> and <c>UpdateSettingsTaskInventory</c> (handoff brief 16 item 3, docs/environment.md): how a viewer saves the sky, water or day cycle of a settings item
    /// in its inventory or in an object. <c>POST { item_id [, task_id] }</c> answers an uploader to send the bytes to once (<c>state: upload</c>), or <c>state: error</c> when the agent may not
    /// change that item; the bytes are checked (size, nesting, format, the viewers' own rules: <see cref="CoreModules.World.LightShare.SettingsAsset"/>) and stored as the checked document; the
    /// uploader answers <c>complete</c> with the new asset only when it was stored and the item now names it. The viewer posts an item in an object to the <b>agent</b> URL (it has a task id in
    /// the body), so the agent capability serves both; the task capability serves the same request. Every URL, uploaders included, is a random UUID and is never logged.
    /// </summary>
    public class SettingsCapsModule : INonSharedRegionModule
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The request for an uploader is a map of two ids: a body of more than this is refused with 413 unread.</summary>
        private const int MaxAskBytes = 16 * 1024;

        private Scene m_scene;

        public string Name { get { return "SettingsCapsModule"; } }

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

        /// <summary>Registers both capabilities for one agent. Public so a test can do it with a scene and a Caps.</summary>
        public static void RegisterCaps(Scene scene, UUID agentId, Caps caps)
        {
            SettingsCaps handler = new SettingsCaps(scene, agentId, caps);
            caps.RegisterHandler("UpdateSettingsAgentInventory", new RestStreamHandler("POST", caps.CapsBase + "/" + UUID.Random(), handler.RequestUpload) { MaxRequestBytes = MaxAskBytes });
            caps.RegisterHandler("UpdateSettingsTaskInventory", new RestStreamHandler("POST", caps.CapsBase + "/" + UUID.Random(), handler.RequestUpload) { MaxRequestBytes = MaxAskBytes });
        }

        /// <summary>What the two capabilities do for one agent, away from the HTTP plumbing.</summary>
        public class SettingsCaps
        {
            private readonly Scene m_scene;
            private readonly UUID m_agentId;
            private readonly Caps m_caps;

            public SettingsCaps(Scene scene, UUID agentId, Caps caps)
            {
                m_scene = scene;
                m_agentId = agentId;
                m_caps = caps;
            }

            private static string Refused()
            {
                return OSDParser.SerializeLLSDXmlString(new OSDMap { ["uploader"] = OSD.FromString(string.Empty), ["state"] = OSD.FromString("error") });
            }

            public string RequestUpload(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                try
                {
                    OSDMap map = OSDParser.DeserializeLLSDXml(request) as OSDMap;
                    if (map == null)
                        return Refused();

                    UUID itemId = map["item_id"].AsUUID();
                    UUID taskId = map.ContainsKey("task_id") ? map["task_id"].AsUUID() : UUID.Zero;

                    IClientAPI client = m_scene.TryGetClientOrNull(m_agentId);
                    if (client == null || itemId == UUID.Zero)
                        return Refused();

                    // The tests run again when the bytes arrive: the item may have moved or changed in between.
                    if (taskId == UUID.Zero)
                    {
                        if (!m_scene.TryFindAgentSettingsToSave(client, itemId, out _))
                            return Refused();
                    }
                    else if (!m_scene.TryFindTaskSettingsToSave(client, taskId, itemId, out _, out _))
                    {
                        return Refused();
                    }

                    Uploader uploader = new Uploader(m_scene, m_agentId, itemId, taskId);

                    return OSDParser.SerializeLLSDXmlString(new OSDMap { ["uploader"] = OSD.FromString(m_caps.RegisterUploader(uploader.Upload, CoreModules.World.LightShare.SettingsAsset.MaxBytes)), ["state"] = OSD.FromString("upload") });
                }
                catch (Exception e)
                {
                    // The type only: nothing in a request is worth logging whole.
                    m_log.ErrorFormat("[SETTINGS]: A settings upload request from {0} failed ({1})", m_agentId, e.GetType().Name);
                    return Refused();
                }
            }
        }

        /// <summary>The uploader: takes the settings' bytes once. Any outcome but a stored asset the item now names is <c>state: error</c>, so the viewer never believes a save that did not happen.</summary>
        private sealed class Uploader
        {
            private readonly Scene m_scene;
            private readonly UUID m_agentId;
            private readonly UUID m_itemId;
            private readonly UUID m_taskId;

            public Uploader(Scene scene, UUID agentId, UUID itemId, UUID taskId)
            {
                m_scene = scene;
                m_agentId = agentId;
                m_itemId = itemId;
                m_taskId = taskId;
            }

            /// <summary>One upload per uploader: the registry has taken the URL away before this runs, so a second post finds nothing.</summary>
            public string Upload(byte[] data)
            {
                try
                {
                    UpdateItemResponse response = m_scene.CapsUpdateSettingsAsset(m_agentId, m_itemId, m_taskId, data);
                    if (response.AssetId != UUID.Zero && response.AssetKind == AssetType.Settings)
                    {
                        return OSDParser.SerializeLLSDXmlString(new OSDMap
                        {
                            ["new_asset"] = OSD.FromString(response.AssetId.ToString()),
                            ["new_inventory_item"] = OSD.FromUUID(m_itemId),
                            ["state"] = OSD.FromString("complete"),
                        });
                    }
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[SETTINGS]: A settings upload from {0} failed ({1})", m_agentId, e.GetType().Name);
                }

                return OSDParser.SerializeLLSDXmlString(new OSDMap { ["uploader"] = OSD.FromString(string.Empty), ["state"] = OSD.FromString("error") });
            }
        }
    }
}
