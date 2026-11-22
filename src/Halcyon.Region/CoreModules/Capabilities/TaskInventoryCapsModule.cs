/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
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
using System.Net;
using System.Reflection;
using System.Text;

using Halcyon.Configuration;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using log4net;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;

using Caps = Halcyon.Framework.Communications.Capabilities.Caps;
using OSDMap = LibreMetaverse.StructuredData.OSDMap;
using OSDArray = LibreMetaverse.StructuredData.OSDArray;

namespace Halcyon.Region.CoreModules.Capabilities
{
    /// <summary>
    /// The task (prim) inventory capabilities the current viewers use in place of the UDP and Xfer path
    /// (brief 14 item 7; ADR 0022; the wire format is in docs/viewer-support.md):
    /// <list type="bullet">
    /// <item><c>RequestTaskInventory</c>: <c>GET {cap}?task_id={prim}[&amp;inventory_serial={n}]</c>. The answer is an LLSD map
    /// with <c>inventory_serial</c> and <c>contents</c>, the items as the Xfer file describes them; <c>304</c> if the viewer
    /// already has that serial. Replaces RequestTaskInventory, ReplyTaskInventory and the Xfer of the inventory file.</item>
    /// <item><c>CreateTaskInventoryItem</c>: <c>POST</c> an LLSD map to make a new script or notecard in a prim. Replaces
    /// the UDP RezScript for a script made from nothing, and is the only way a viewer makes a notecard there.</item>
    /// </list>
    /// The UDP messages stay (brief 19 decides their removal), and the two paths give the same answers: the same items, the same
    /// fields, and the asset ID and description hidden from anyone who does not own the item.
    /// </summary>
    public class TaskInventoryCapsModule : INonSharedRegionModule
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The largest notecard text a viewer may start a notecard with (a notecard's own limit).</summary>
        public const int MaxNotecardTextBytes = 65536;

        /// <summary>The most bytes of a <c>CreateTaskInventoryItem</c> request: a notecard's text at its limit with every character escaped as an XML entity, and the map around it.</summary>
        public const int MaxCreateBytes = 512 * 1024;

        // A name and a description are as long as the viewer lets them be.
        public const int MaxNameLength = 63;
        public const int MaxDescriptionLength = 127;

        private Scene m_Scene;

        #region INonSharedRegionModule

        public string Name { get { return "TaskInventoryCapsModule"; } }

        public Type ReplaceableInterface { get { return null; } }

        public void Initialize(IConfigSource source) { }

        public void AddRegion(Scene scene)
        {
            m_Scene = scene;
        }

        public void RegionLoaded(Scene scene)
        {
            m_Scene.EventManager.OnRegisterCaps += OnRegisterCaps;
        }

        public void RemoveRegion(Scene scene)
        {
            m_Scene.EventManager.OnRegisterCaps -= OnRegisterCaps;
            m_Scene = null;
        }

        public void Close() { }

        #endregion

        private void OnRegisterCaps(UUID agentID, Caps caps)
        {
            RegisterCaps(m_Scene, agentID, caps);
        }

        /// <summary>Registers both capabilities for one agent. Public so a test can do it with a scene and a Caps.</summary>
        public static void RegisterCaps(Scene scene, UUID agentID, Caps caps)
        {
            TaskInventoryCaps handler = new TaskInventoryCaps(scene, agentID);

            caps.RegisterHandler("RequestTaskInventory",
                new RestStreamHandler("GET", caps.CapsBase + "/" + UUID.Random(), handler.RequestTaskInventory) { MaxRequestBytes = RestStreamHandler.BodylessRequestBytes });
            caps.RegisterHandler("CreateTaskInventoryItem",
                new RestStreamHandler("POST", caps.CapsBase + "/" + UUID.Random(), handler.CreateTaskInventoryItem) { MaxRequestBytes = MaxCreateBytes });
        }

        /// <summary>What the two capabilities do for one agent, away from the HTTP plumbing.</summary>
        public class TaskInventoryCaps
        {
            private readonly Scene m_scene;
            private readonly UUID m_agentID;

            public TaskInventoryCaps(Scene scene, UUID agentID)
            {
                m_scene = scene;
                m_agentID = agentID;
            }

            #region RequestTaskInventory

            public string RequestTaskInventory(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                try
                {
                    UUID taskId;
                    if (!UUID.TryParse(httpRequest.QueryString["task_id"] ?? String.Empty, out taskId))
                    {
                        httpResponse.StatusCode = (int)HttpStatusCode.BadRequest;
                        return Error("task_id is required");
                    }

                    int knownSerial;
                    bool hasSerial = Int32.TryParse(httpRequest.QueryString["inventory_serial"], out knownSerial);

                    OSDMap reply;
                    switch (Describe(taskId, hasSerial ? (int?)knownSerial : null, out reply))
                    {
                        case TaskInventoryStatus.NotFound:
                            httpResponse.StatusCode = (int)HttpStatusCode.NotFound;
                            return Error("No such object");
                        case TaskInventoryStatus.NotModified:
                            httpResponse.StatusCode = (int)HttpStatusCode.NotModified;
                            return String.Empty;
                        default:
                            httpResponse.ContentType = "application/llsd+xml";
                            return OSDParser.SerializeLLSDXmlString(reply);
                    }
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[TASK INVENTORY]: RequestTaskInventory failed: {0}", e);
                    httpResponse.StatusCode = (int)HttpStatusCode.InternalServerError;
                    return Error("The task inventory could not be read");
                }
            }

            /// <summary>
            /// The inventory of one prim as the viewer reads it. <paramref name="knownSerial"/> is the serial the viewer already has
            /// (compared as the 16-bit number the Xfer path sent).
            /// </summary>
            public TaskInventoryStatus Describe(UUID taskId, int? knownSerial, out OSDMap reply)
            {
                reply = null;
                SceneObjectPart part = m_scene.GetSceneObjectPart(taskId);
                if (part == null)
                    return TaskInventoryStatus.NotFound;

                uint inventorySerial = part.InventorySerial;
                short serial = (short)inventorySerial;

                if (knownSerial.HasValue && (short)knownSerial.Value == serial)
                    return TaskInventoryStatus.NotModified;

                OSDArray contents = new OSDArray();

                // No serial means nothing has ever been in it (the Xfer path sent no file then either).
                if (inventorySerial > 0)
                {
                    TaskInventoryDictionary items = part.TaskInventory;
                    List<TaskInventoryItem> snapshot;
                    lock (items)
                    {
                        snapshot = new List<TaskInventoryItem>(items.Values);
                    }

                    // The engine is asked outside the lock, once for every script in the prim.
                    IDictionary<UUID, bool> running = ScriptsRunning(snapshot);
                    foreach (TaskInventoryItem item in snapshot)
                    {
                        bool isRunning = false;
                        bool known = running != null && running.TryGetValue(item.ItemID, out isRunning);
                        contents.Add(DescribeItem(item, part, m_agentID, known ? (bool?)isRunning : null));
                    }
                }

                reply = new OSDMap
                {
                    ["inventory_serial"] = OSD.FromInteger(serial),
                    ["contents"] = contents,
                };
                return TaskInventoryStatus.Ok;
            }

            // Which of the prim's scripts are running, from the script engine; null when there is no engine or it did not answer.
            private IDictionary<UUID, bool> ScriptsRunning(IEnumerable<TaskInventoryItem> items)
            {
                List<UUID> scripts = new List<UUID>();
                foreach (TaskInventoryItem item in items)
                {
                    if (item.InvType == (int)InventoryType.LSL)
                        scripts.Add(item.ItemID);
                }
                if (scripts.Count == 0)
                    return null;

                IScriptModule[] engines = m_scene.RequestModuleInterfaces<IScriptModule>();
                // With no engine the lookup answers one empty entry, not an empty list.
                return engines != null && engines.Length > 0 && engines[0] != null ? engines[0].GetScriptsRunning(scripts) : null;
            }

            /// <summary>
            /// One item, with the fields and the secrecy of <c>SceneObjectPartInventory.RequestInventoryFile</c>: only the item's
            /// owner is told the asset ID and the description. A script also carries <c>running</c> (whether the engine runs it
            /// now; the viewer reads it into the item in <c>LLViewerInventoryItem::unpackMessage</c>) and <c>faulted</c>, which
            /// is always false: the engine has no such state. Both are left out when <paramref name="running"/> is null (no engine,
            /// or it did not answer), and the viewer then keeps its default, false.
            /// </summary>
            public static OSDMap DescribeItem(TaskInventoryItem item, SceneObjectPart part, UUID requestingAgent, bool? running = null)
            {
                bool isOwner = item.OwnerID == requestingAgent;

                OSDMap permissions = new OSDMap
                {
                    ["creator_id"] = OSD.FromUUID(item.CreatorID),
                    ["owner_id"] = OSD.FromUUID(item.OwnerID),
                    ["last_owner_id"] = OSD.FromUUID(item.LastOwnerID),
                    ["group_id"] = OSD.FromUUID(item.GroupID),
                    ["base_mask"] = Mask(item.BasePermissions),
                    ["owner_mask"] = Mask(item.CurrentPermissions),
                    ["group_mask"] = Mask(item.GroupPermissions),
                    ["everyone_mask"] = Mask(item.EveryonePermissions),
                    ["next_owner_mask"] = Mask(item.NextPermissions),
                };

                OSDMap described = new OSDMap
                {
                    ["item_id"] = OSD.FromUUID(item.ItemID),
                    ["parent_id"] = OSD.FromUUID(part.UUID),
                    ["permissions"] = permissions,
                    ["asset_id"] = OSD.FromUUID(isOwner ? item.AssetID : UUID.Zero),
                    ["type"] = Name(TaskInventoryItem.Types, item.Type),
                    ["inv_type"] = Name(TaskInventoryItem.InvTypes, item.InvType),
                    ["flags"] = Mask(item.Flags),
                    ["sale_info"] = new OSDMap
                    {
                        ["sale_type"] = OSD.FromString("not"),
                        ["sale_price"] = OSD.FromInteger(0),
                    },
                    ["name"] = OSD.FromString(item.Name),
                    ["desc"] = OSD.FromString(isOwner ? item.Description : "(not owner)"),
                    ["created_at"] = OSD.FromInteger(unchecked((int)item.CreationDate)),
                };

                if (running.HasValue && item.InvType == (int)InventoryType.LSL)
                {
                    described["running"] = OSD.FromBoolean(running.Value);
                    described["faulted"] = OSD.FromBoolean(false);
                }

                return described;
            }

            // A permission or flag mask is a 32-bit pattern; LLSD has only signed integers (the viewer reads them back as bits).
            private static OSD Mask(uint mask)
            {
                return OSD.FromInteger(unchecked((int)mask));
            }

            // The name the viewer's type tables use; an index they do not have is sent as the number.
            private static OSD Name(string[] names, int index)
            {
                if (index >= 0 && index < names.Length && !String.IsNullOrEmpty(names[index]))
                    return OSD.FromString(names[index]);
                return OSD.FromInteger(index);
            }

            #endregion

            #region CreateTaskInventoryItem

            public string CreateTaskInventoryItem(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                OSDMap body;
                try
                {
                    body = OSDParser.Deserialize(request) as OSDMap;
                }
                catch (Exception)
                {
                    body = null;
                }

                if (body == null)
                {
                    httpResponse.StatusCode = (int)HttpStatusCode.BadRequest;
                    return Error("The request is not an LLSD map");
                }

                httpResponse.ContentType = "application/llsd+xml";
                try
                {
                    string message;
                    TaskInventoryItem created = Create(body, out message);
                    if (created == null)
                        return Failure(message);

                    return OSDParser.SerializeLLSDXmlString(new OSDMap
                    {
                        ["success"] = OSD.FromBoolean(true),
                        ["item_id"] = OSD.FromUUID(created.ItemID),
                        ["name"] = OSD.FromString(created.Name),
                    });
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[TASK INVENTORY]: CreateTaskInventoryItem failed: {0}", e);
                    httpResponse.StatusCode = (int)HttpStatusCode.InternalServerError;
                    return Failure("The item could not be created");
                }
            }

            /// <summary>
            /// Makes the item the request describes in the prim it names, or says why not. Only a script (LSL, started unless the
            /// request says otherwise) and a notecard (empty, or with the text given) can be made.
            /// </summary>
            /// <returns>The new item, or null with the reason in <paramref name="message"/>.</returns>
            public TaskInventoryItem Create(OSDMap body, out string message)
            {
                message = null;

                SceneObjectPart part = m_scene.GetSceneObjectPart(body["object_id"].AsUUID());
                if (part == null || part.ParentGroup == null)
                {
                    message = "No such object";
                    return null;
                }

                int assetType = body["asset_type"].AsInteger();
                int inventoryType = body["inventory_type"].AsInteger();
                bool isScript = assetType == (int)AssetType.LSLText && inventoryType == (int)InventoryType.LSL;
                bool isNotecard = assetType == (int)AssetType.Notecard && inventoryType == (int)InventoryType.Notecard;
                if (!isScript && !isNotecard)
                {
                    message = "Only scripts and notecards can be created here";
                    return null;
                }

                OSDMap parameters = body["params"] as OSDMap ?? new OSDMap();

                if (isScript)
                {
                    // Phlox runs LSL only: no Lua (LuaScriptsEnabled is not announced in SimulatorFeatures).
                    string vm = parameters["vm"].AsString();
                    if (body["sub_type"].AsInteger() != 0 || (vm.Length != 0 && vm != "mono" && vm != "lsl2"))
                    {
                        message = "Only LSL scripts are supported";
                        return null;
                    }
                }

                string name = Truncate(Clean(body["name"].AsString()), MaxNameLength);
                if (name.Length == 0)
                {
                    message = "A name is required";
                    return null;
                }
                string description = Truncate(Clean(body["description"].AsString()), MaxDescriptionLength);

                if (!m_scene.Permissions.CanEditObjectInventory(part.ParentGroup.UUID, m_agentID)
                    || !m_scene.Permissions.CanCreateObjectInventory(inventoryType, part.ParentGroup.UUID, m_agentID))
                {
                    message = "You do not have permission to change this object's contents";
                    return null;
                }

                byte[] data;
                if (isScript)
                {
                    data = Encoding.UTF8.GetBytes("default\n{\n    state_entry()\n    {\n        llSay(0, \"Script running\");\n    }\n}");
                }
                else
                {
                    string text = parameters["text"].AsString();
                    int textLength = Encoding.UTF8.GetByteCount(text);
                    if (textLength > MaxNotecardTextBytes)
                    {
                        message = "The notecard text is too long";
                        return null;
                    }
                    data = Encoding.UTF8.GetBytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length "
                        + textLength + "\n" + text + "}\n");
                }

                AssetBase asset = new AssetBase(UUID.Random(), name);
                asset.Description = description;
                asset.Type = (sbyte)assetType;
                asset.Data = data;

                // A notecard made here embeds nothing: recorded as checked, before it is stored (ADR inventory/0004 decision 3).
                if (isNotecard)
                {
                    ScenePresence saver = m_scene.GetScenePresence(m_agentID);
                    if (!m_scene.RecordNotecardMadeByTheServer(saver?.ControllingClient, m_agentID, asset.FullID))
                    {
                        message = "The item could not be created. Please try again later.";
                        return null;
                    }
                }

                try
                {
                    m_scene.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.GenericNetRequest());
                }
                catch (AssetServerException e)
                {
                    m_log.ErrorFormat("[TASK INVENTORY]: Unable to create a new {0}: the asset write failed: {1}", isScript ? "script" : "notecard", e);
                    message = "The asset could not be stored. Please try again later.";
                    return null;
                }

                // The permission masks are the creator's preferences and nothing more: only the bits that exist, and the creator
                // made it, so the item is theirs in full (as a script rezzed from nothing is over UDP). The group mask is the
                // viewer's "share with group" default for new scripts and notecards (the request's "group", sent whenever the
                // viewer sends permissions); a request with no such field leaves it 0.
                OSDMap permissions = body["permissions"] as OSDMap ?? new OSDMap();
                uint all = (uint)PermissionMask.All;

                TaskInventoryItem item = new TaskInventoryItem();
                item.ResetIDs(part.UUID);
                item.ParentID = part.UUID;
                item.CreationDate = (uint)Util.UnixTimeSinceEpoch();
                item.Name = name;
                item.Description = description;
                item.Type = assetType;
                item.InvType = inventoryType;
                item.OwnerID = part.OwnerID;
                item.CreatorID = m_agentID;
                item.BasePermissions = all;
                item.CurrentPermissions = all;
                item.EveryonePermissions = unchecked((uint)permissions["everyone"].AsInteger()) & all;
                item.NextPermissions = unchecked((uint)permissions["next_owner"].AsInteger()) & all;
                item.GroupID = part.GroupID;
                item.GroupPermissions = unchecked((uint)permissions["group"].AsInteger()) & all;
                item.Flags = 0;
                item.PermsGranter = UUID.Zero;
                item.PermsMask = 0;
                item.AssetID = asset.FullID;

                part.Inventory.AddInventoryItem(item, false, true);

                ScenePresence presence = m_scene.GetScenePresence(m_agentID);
                if (presence != null)
                    part.GetProperties(presence.ControllingClient);

                if (isScript && (!parameters.ContainsKey("enabled") || parameters["enabled"].AsBoolean()))
                    part.Inventory.CreateScriptInstance(item, 0, ScriptStartFlags.None, m_scene.DefaultScriptEngine, 0, null);

                return item;
            }

            // The viewer's inventory names are one line, and "|" ends a field in the legacy inventory text.
            private static string Clean(string text)
            {
                StringBuilder clean = new StringBuilder(text.Length);
                foreach (char c in text)
                    clean.Append(Char.IsControl(c) || c == '|' ? ' ' : c);
                return clean.ToString().Trim();
            }

            private static string Truncate(string text, int length)
            {
                return text.Length <= length ? text : text.Substring(0, length);
            }

            private static string Failure(string message)
            {
                return OSDParser.SerializeLLSDXmlString(new OSDMap
                {
                    ["success"] = OSD.FromBoolean(false),
                    ["message"] = OSD.FromString(message),
                });
            }

            #endregion

            private static string Error(string message)
            {
                return OSDParser.SerializeLLSDXmlString(new OSDMap { ["message"] = OSD.FromString(message) });
            }
        }

        public enum TaskInventoryStatus
        {
            Ok,
            NotFound,
            NotModified,
        }
    }
}
