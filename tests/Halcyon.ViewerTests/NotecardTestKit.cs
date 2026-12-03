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
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Assets;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// What the notecard tests share (handoff brief 48): the database as the other viewer tests read it, a notecard asset in the format a
    /// Linden viewer writes, the requests a viewer makes to save one and to copy an item out of one, and the pieces to put a notecard in an object.
    /// </summary>
    public static class NotecardTestKit
    {
        public static ViewerWorld World { get { return ViewerWorld.Current; } }
        public static readonly HttpClient Http = new HttpClient();

        public const uint M = (uint)PermissionMask.Modify;
        public const uint C = (uint)PermissionMask.Copy;
        public const uint T = (uint)PermissionMask.Transfer;
        public const uint V = (uint)PermissionMask.Move;
        public const uint Export = (uint)PermissionMask.Export;
        public const uint Full = (uint)PermissionMask.All;

        // ---- the database, as the other viewer tests read it ----

        public static object Scalar(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    return command.ExecuteScalar();
                }
            }
        }

        public static UUID FolderOfType(ViewerAccount account, FolderType type)
        {
            return new UUID(Convert.ToString(Scalar("SELECT folderID FROM inventoryfolders WHERE agentID = @a AND type = @t", ("@a", account.Id.ToString()), ("@t", (int)type))));
        }

        public static UUID Seed(ViewerAccount owner, FolderType folder, UUID asset, AssetType type, InventoryType invType, string name, uint baseMask, uint current, uint next, UUID creator = default)
        {
            UUID item = UUID.Random();
            Scalar("INSERT INTO inventoryitems (assetID, assetType, inventoryName, inventoryDescription, inventoryNextPermissions, inventoryCurrentPermissions, invType, creatorID, " +
                   "inventoryBasePermissions, inventoryEveryOnePermissions, creationDate, inventoryID, avatarID, parentFolderID, inventoryGroupPermissions, flags) " +
                   "VALUES (@asset, @type, @name, '', @next, @current, @inv, @creator, @base, 0, 1, @item, @owner, @folder, 0, 0)",
                ("@asset", asset.ToString()), ("@type", (int)type), ("@name", name), ("@next", next), ("@current", current), ("@inv", (int)invType),
                ("@owner", owner.Id.ToString()), ("@creator", (creator == UUID.Zero ? owner.Id : creator).ToString()), ("@base", baseMask), ("@item", item.ToString()), ("@folder", FolderOfType(owner, folder).ToString()));
            return item;
        }

        public sealed class Row
        {
            public UUID Id, Asset, Creator;
            public string Name;
            public uint Base, Current, Next, Everyone;
        }

        public static List<Row> Items(ViewerAccount account)
        {
            List<Row> rows = new List<Row>();
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT inventoryID, assetID, creatorID, inventoryName, inventoryBasePermissions, inventoryCurrentPermissions, " +
                    "inventoryNextPermissions, inventoryEveryOnePermissions FROM inventoryitems WHERE avatarID = @a", connection))
                {
                    command.Parameters.AddWithValue("@a", account.Id.ToString());
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                            rows.Add(new Row
                            {
                                Id = new UUID(Convert.ToString(reader.GetValue(0))), Asset = new UUID(Convert.ToString(reader.GetValue(1))), Creator = new UUID(Convert.ToString(reader.GetValue(2))),
                                Name = reader.GetString(3), Base = Convert.ToUInt32(reader.GetValue(4)), Current = Convert.ToUInt32(reader.GetValue(5)),
                                Next = Convert.ToUInt32(reader.GetValue(6)), Everyone = Convert.ToUInt32(reader.GetValue(7)),
                            });
                    }
                }
            }
            return rows;
        }

        public static string Describe(Row r)
        {
            return string.Format("'{0}' base {1:X} current {2:X} next {3:X} everyone {4:X} creator {5}", r.Name, r.Base, r.Current, r.Next, r.Everyone, r.Creator);
        }

        public static async Task<Row> NewItem(ViewerAccount account, HashSet<UUID> before, string name)
        {
            Row found = null;
            await LoginTests.WaitFor(() => (found = Items(account).FirstOrDefault(i => !before.Contains(i.Id) && i.Name == name)) != null, "a new item '" + name + "' for " + account, 15);
            return found;
        }

        // ---- the notecard asset, in the format a Linden viewer writes (LLNotecard / LLEmbeddedItems / LLInventoryItem::exportLegacyStream) ----

        public sealed class Embedded
        {
            public UUID ItemId, ParentId, Asset, Creator, Owner;
            public string Type = "texture", InvType = "texture", Name = "embedded";
            public uint Base = Full, Owner_ = Full, Next = Full;
        }

        public static byte[] Notecard(string text, params Embedded[] items)
        {
            StringBuilder s = new StringBuilder();
            s.Append("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount ").Append(items.Length).Append('\n');
            for (int i = 0; i < items.Length; i++)
            {
                Embedded e = items[i];
                s.Append("{\next char index ").Append(i).Append('\n');
                s.Append("\tinv_item\t0\n\t{\n");
                s.Append("\t\titem_id\t").Append(e.ItemId).Append('\n');
                s.Append("\t\tparent_id\t").Append(e.ParentId).Append('\n');
                s.Append("\tpermissions 0\n\t{\n");
                s.Append("\t\tbase_mask\t").Append(e.Base.ToString("x8")).Append('\n');
                s.Append("\t\towner_mask\t").Append(e.Owner_.ToString("x8")).Append('\n');
                s.Append("\t\tgroup_mask\t00000000\n\t\teveryone_mask\t00000000\n");
                s.Append("\t\tnext_owner_mask\t").Append(e.Next.ToString("x8")).Append('\n');
                s.Append("\t\tcreator_id\t").Append(e.Creator).Append('\n');
                s.Append("\t\towner_id\t").Append(e.Owner).Append('\n');
                s.Append("\t\tlast_owner_id\t").Append(e.Owner).Append('\n');
                s.Append("\t\tgroup_id\t").Append(UUID.Zero).Append('\n');
                s.Append("\t}\n");
                s.Append("\t\tasset_id\t").Append(e.Asset).Append('\n');
                s.Append("\t\ttype\t").Append(e.Type).Append('\n');
                s.Append("\t\tinv_type\t").Append(e.InvType).Append('\n');
                s.Append("\t\tflags\t00000000\n");
                s.Append("\tsale_info\t0\n\t{\n\t\tsale_type\tnot\n\t\tsale_price\t10\n\t}\n");
                s.Append("\t\tname\t").Append(e.Name).Append("|\n");
                s.Append("\t\tdesc\t|\n");
                s.Append("\t\tcreation_date\t1\n");
                s.Append("\t}\n}\n");
            }
            s.Append("}\n");
            // An embedded item is a character of the text: U+100000 + its index (LLTextEditor FIRST_EMBEDDED_CHAR).
            string body = text + string.Concat(Enumerable.Range(0, items.Length).Select(i => char.ConvertFromUtf32(0x100000 + i)));
            int length = Encoding.UTF8.GetByteCount(body);
            s.Append("Text length ").Append(length).Append('\n').Append(body).Append("}\n");
            byte[] data = Encoding.UTF8.GetBytes(s.ToString());

            // The region decodes with the same library: make sure it sees what we meant.
            AssetNotecard check = new AssetNotecard(UUID.Zero, data);
            check.Decode();
            Assert.That(check.EmbeddedItems?.Count ?? 0, Is.EqualTo(items.Length), "the test's notecard does not decode as intended");
            for (int i = 0; i < items.Length; i++)
                Assert.That(check.EmbeddedItems[i].AssetUUID, Is.EqualTo(items[i].Asset));
            return data;
        }

        /// <summary>Saves a notecard in the agent's inventory through <c>UpdateNotecardAgentInventory</c>: the item, then the bytes.</summary>
        public static async Task<UUID> SaveThroughCapability(ViewerSession viewer, UUID notecardItem, byte[] data)
        {
            LlsdResponse ticket = await viewer.PostCapability("UpdateNotecardAgentInventory", new OSDMap { ["item_id"] = OSD.FromUUID(notecardItem) });
            Assert.That(ticket.Status, Is.EqualTo(HttpStatusCode.OK), ticket.Raw);
            Uri uploader = new Uri(((OSDMap)ticket.Body)["uploader"].AsString());
            using (HttpResponseMessage response = await Http.PostAsync(uploader, new ByteArrayContent(data)))
            {
                string answer = await response.Content.ReadAsStringAsync();
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), answer);
                OSDMap complete = (OSDMap)OSDParser.DeserializeLLSDXml(answer);
                Assert.That(complete["state"].AsString(), Is.EqualTo("complete"), answer);
                return complete["new_asset"].AsUUID();
            }
        }

        // ---- notecards and scripts in an object (the capabilities Linden-derived viewers use) ----

        private static OSDMap TaskItemRequest(UUID box, InventoryType invType, AssetType assetType, string name, string text, uint nextOwner = 0x7fffffff, uint groupMask = 0)
        {
            return new OSDMap
            {
                ["object_id"] = OSD.FromUUID(box), ["inventory_type"] = OSD.FromInteger((int)invType),
                ["asset_type"] = OSD.FromInteger((int)assetType), ["sub_type"] = OSD.FromInteger(0), ["name"] = OSD.FromString(name),
                ["description"] = OSD.FromString(""), ["params"] = new OSDMap { ["text"] = OSD.FromString(text) },
                ["permissions"] = new OSDMap { ["base"] = OSD.FromInteger(0x7fffffff), ["owner"] = OSD.FromInteger(0x7fffffff), ["everyone"] = OSD.FromInteger(0), ["group"] = OSD.FromInteger((int)groupMask), ["next_owner"] = OSD.FromInteger((int)nextOwner) },
            };
        }

        /// <summary>A notecard made in the object as the viewer's "New Note" does (<c>CreateTaskInventoryItem</c>): its item ID.</summary>
        public static async Task<UUID> CreateTaskNotecard(ViewerSession viewer, UUID box, string name, string text = "first", uint nextOwner = 0x7fffffff, uint groupMask = 0)
        {
            LlsdResponse created = await viewer.PostCapability("CreateTaskInventoryItem", TaskItemRequest(box, InventoryType.Notecard, AssetType.Notecard, name, text, nextOwner, groupMask));
            Assert.That(((OSDMap)created.Body)["success"].AsBoolean(), Is.True, created.Raw);
            return ((OSDMap)created.Body)["item_id"].AsUUID();
        }

        /// <summary>A script made in the object as the viewer's "New Script" does: its item ID.</summary>
        public static async Task<UUID> CreateTaskScript(ViewerSession viewer, UUID box, string name)
        {
            LlsdResponse created = await viewer.PostCapability("CreateTaskInventoryItem", TaskItemRequest(box, InventoryType.LSL, AssetType.LSLText, name, ""));
            Assert.That(((OSDMap)created.Body)["success"].AsBoolean(), Is.True, created.Raw);
            return ((OSDMap)created.Body)["item_id"].AsUUID();
        }

        /// <summary>The object's contents entry for an item, as <c>RequestTaskInventory</c> tells the viewer.</summary>
        public static async Task<OSDMap> TaskEntry(ViewerSession viewer, UUID box, UUID item)
        {
            LlsdResponse contents = await TaskContents(viewer, box);
            return ((OSDArray)((OSDMap)contents.Body)["contents"]).Cast<OSDMap>().Single(i => i["item_id"].AsUUID() == item);
        }

        public static async Task<UUID> TaskAsset(ViewerSession viewer, UUID box, UUID item)
        {
            return (await TaskEntry(viewer, box, item))["asset_id"].AsUUID();
        }

        /// <summary>
        /// A viewer's save through a notecard or script update capability that takes a task: the request for an uploader, then the bytes. Returns the
        /// last answer (the uploader's, or the refusal at the request when there is no uploader): <c>state</c> is <c>complete</c> when the save went through.
        /// </summary>
        public static async Task<OSDMap> UploadThroughTaskCapability(ViewerSession viewer, string capability, UUID taskId, UUID item, byte[] data)
        {
            LlsdResponse ticket = await viewer.PostCapability(capability, new OSDMap { ["task_id"] = OSD.FromUUID(taskId), ["item_id"] = OSD.FromUUID(item), ["is_script_running"] = OSD.FromInteger(0) });
            OSDMap offered = ticket.Body as OSDMap;
            if (ticket.Status != HttpStatusCode.OK || offered == null || offered["state"].AsString() != "upload")
                return offered ?? new OSDMap { ["state"] = OSD.FromString("http " + (int)ticket.Status) };
            using (HttpResponseMessage response = await Http.PostAsync(new Uri(offered["uploader"].AsString()), new ByteArrayContent(data)))
            {
                string answer = await response.Content.ReadAsStringAsync();
                return OSDParser.DeserializeLLSDXml(answer) as OSDMap ?? new OSDMap { ["state"] = OSD.FromString("http " + (int)response.StatusCode) };
            }
        }

        /// <summary>
        /// The UDP <c>UpdateTaskInventory</c> a viewer sends for an item already in an object: with a transaction it names an upload as the item's new asset, without one
        /// it changes the item's fields. <paramref name="ownerMask"/> replaces the item's owner mask when given.
        /// </summary>
        public static void SendTaskItemUpdate(ViewerSession viewer, Primitive box, OSDMap entry, UUID transaction, AssetType type, InventoryType invType, uint? ownerMask = null, uint? groupMask = null)
        {
            OSDMap perms = (OSDMap)entry["permissions"];
            viewer.Client.Network.SendPacket(new UpdateTaskInventoryPacket
            {
                AgentData = new UpdateTaskInventoryPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                UpdateData = new UpdateTaskInventoryPacket.UpdateDataBlock { LocalID = box.LocalID, Key = 0 },
                InventoryData = new UpdateTaskInventoryPacket.InventoryDataBlock
                {
                    ItemID = entry["item_id"].AsUUID(), FolderID = box.ID, CreatorID = perms["creator_id"].AsUUID(), OwnerID = perms["owner_id"].AsUUID(), GroupID = perms["group_id"].AsUUID(),
                    BaseMask = (uint)perms["base_mask"].AsInteger(), OwnerMask = ownerMask ?? (uint)perms["owner_mask"].AsInteger(), GroupMask = groupMask ?? (uint)perms["group_mask"].AsInteger(), EveryoneMask = (uint)perms["everyone_mask"].AsInteger(),
                    NextOwnerMask = (uint)perms["next_owner_mask"].AsInteger(), GroupOwned = false, TransactionID = transaction,
                    Type = (sbyte)type, InvType = (sbyte)invType, Flags = 0, SaleType = 0, SalePrice = 10,
                    Name = Utils.StringToBytes(entry["name"].AsString()), Description = Utils.StringToBytes(""), CreationDate = 1, CRC = 0,
                },
            });
        }

        /// <summary>The asset the object's item names, once it has changed from <paramref name="before"/> (or <paramref name="before"/> after the time to change has gone).</summary>
        public static async Task<UUID> TaskAssetAfterChange(ViewerSession viewer, UUID box, UUID item, UUID before, int seconds = 6)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
            UUID now = before;
            while (DateTime.UtcNow < deadline && (now = await TaskAsset(viewer, box, item)) == before)
                await Task.Delay(200);
            return now;
        }

        /// <summary>A save through <c>UpdateNotecardAgentInventory</c> whose answer is returned whatever it is (<see cref="SaveThroughCapability"/> asserts <c>complete</c>).</summary>
        public static async Task<OSDMap> UploadThroughAgentCapability(ViewerSession viewer, UUID item, byte[] data)
        {
            LlsdResponse ticket = await viewer.PostCapability("UpdateNotecardAgentInventory", new OSDMap { ["item_id"] = OSD.FromUUID(item) });
            OSDMap offered = (OSDMap)ticket.Body;
            using (HttpResponseMessage response = await Http.PostAsync(new Uri(offered["uploader"].AsString()), new ByteArrayContent(data)))
                return (OSDMap)OSDParser.DeserializeLLSDXml(await response.Content.ReadAsStringAsync());
        }

        /// <summary>The save went through: the uploader said <c>complete</c> and named an asset.</summary>
        public static bool Completed(OSDMap answer)
        {
            return answer["state"].AsString() == "complete" && answer["new_asset"].AsUUID() != UUID.Zero;
        }

        public static async Task<Row> CopyOut(ViewerSession viewer, ViewerAccount account, UUID notecardItem, UUID embeddedItem, string name, UUID objectId = default)
        {
            HashSet<UUID> before = new HashSet<UUID>(Items(account).Select(i => i.Id));
            await viewer.PostCapability("CopyInventoryFromNotecard", CopyRequest(objectId, notecardItem, embeddedItem));
            return await NewItem(account, before, name);
        }

        public static async Task<bool> RefusedCopy(ViewerSession viewer, ViewerAccount account, UUID notecardItem, UUID embeddedItem, string name, UUID objectId = default)
        {
            HashSet<UUID> before = new HashSet<UUID>(Items(account).Select(i => i.Id));
            LlsdResponse copied = await viewer.PostCapability("CopyInventoryFromNotecard", CopyRequest(objectId, notecardItem, embeddedItem));
            await Task.Delay(2500);
            bool nothing = !Items(account).Any(i => !before.Contains(i.Id) && i.Name == name);
            return nothing && copied.Status == HttpStatusCode.NotFound;
        }

        /// <summary>What <c>copy_inventory_from_notecard</c> (llviewerinventory.cpp) posts; the folder is null: "let the sim do that".</summary>
        public static OSDMap CopyRequest(UUID objectId, UUID notecardItem, UUID embeddedItem, int callbackId = 0)
        {
            return new OSDMap
            {
                ["notecard-id"] = OSD.FromUUID(notecardItem),
                ["object-id"] = OSD.FromUUID(objectId),
                ["item-id"] = OSD.FromUUID(embeddedItem),
                ["folder-id"] = OSD.FromUUID(UUID.Zero),
                ["callback-id"] = OSD.FromInteger(callbackId),
            };
        }

        /// <summary>A texture item of the owner's and an embedded record that names it as a viewer writes one.</summary>
        public static (UUID Item, Embedded Record) TextureItem(ViewerAccount owner, string name, uint baseMask, uint current, uint next)
        {
            AssetBase texture = World.AddTexture(name);
            UUID item = Seed(owner, FolderType.Texture, texture.FullID, AssetType.Texture, InventoryType.Texture, name, baseMask, current, next);
            return (item, new Embedded
            {
                ItemId = item, ParentId = FolderOfType(owner, FolderType.Texture), Asset = texture.FullID, Creator = owner.Id, Owner = owner.Id,
                Name = name, Base = baseMask, Owner_ = current, Next = next,
            });
        }

        public static string Unique(string what)
        {
            return what + " " + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        // ---- viewer plumbing ----

        /// <summary>
        /// The objects the viewer has been told about so far. A box rezzed by the harness is the first <b>new</b> one the region sends: an object update that arrives late for a
        /// box rezzed before (the region sends more than one) must not be taken for the new box, or a test that rezzes two boxes holds the same object twice.
        /// </summary>
        public static HashSet<UUID> KnownPrims(ViewerSession viewer)
        {
            return new HashSet<UUID>(viewer.Client.Network.CurrentSim.ObjectsPrimitives.Values.Select(p => p.ID));
        }

        public static async Task<Primitive> RezBox(ViewerSession viewer, ViewerAccount account)
        {
            List<Primitive> seen = new List<Primitive>();
            HashSet<UUID> known = KnownPrims(viewer);
            EventHandler<PrimEventArgs> handler = (s, e) =>
            {
                lock (seen)
                    if (!known.Contains(e.Prim.ID) && (e.Prim.OwnerID == account.Id || (e.Prim.Flags & PrimFlags.ObjectYouOwner) != 0))
                        seen.Add(e.Prim);
            };
            viewer.Client.Objects.ObjectUpdate += handler;
            try
            {
                viewer.Client.Objects.AddPrim(viewer.Client.Network.CurrentSim, RegionTests.Box(), UUID.Zero,
                    viewer.Client.Self.SimPosition + new Vector3(1.5f, 0, 0.5f), new Vector3(0.5f, 0.5f, 0.5f), Quaternion.Identity);
                await LoginTests.WaitFor(() => { lock (seen) return seen.Count > 0; }, "the rezzed box");
                lock (seen)
                    return seen.First();
            }
            finally
            {
                viewer.Client.Objects.ObjectUpdate -= handler;
            }
        }

        public static void DropIntoContents(ViewerSession viewer, Primitive box, ViewerAccount owner, UUID item, string name)
        {
            viewer.Client.Network.SendPacket(new UpdateTaskInventoryPacket
            {
                AgentData = new UpdateTaskInventoryPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                UpdateData = new UpdateTaskInventoryPacket.UpdateDataBlock { LocalID = box.LocalID, Key = 0 },
                InventoryData = new UpdateTaskInventoryPacket.InventoryDataBlock
                {
                    ItemID = item, FolderID = FolderOfType(owner, FolderType.Notecard), CreatorID = owner.Id, OwnerID = owner.Id, GroupID = UUID.Zero,
                    BaseMask = Full, OwnerMask = Full, GroupMask = 0, EveryoneMask = 0, NextOwnerMask = Full, GroupOwned = false, TransactionID = UUID.Zero,
                    Type = (sbyte)AssetType.Notecard, InvType = (sbyte)InventoryType.Notecard, Flags = 0, SaleType = 0, SalePrice = 10,
                    Name = Utils.StringToBytes(name), Description = Utils.StringToBytes(""), CreationDate = 1, CRC = 0,
                },
            });
        }

        public static async Task<LlsdResponse> TaskContents(ViewerSession viewer, UUID taskId)
        {
            Uri cap = await viewer.Capability("RequestTaskInventory");
            return await ViewerSession.GetLlsd(new Uri(cap + "?task_id=" + taskId));
        }

        /// <summary>
        /// The inventory-item asset transfer a viewer makes to open a notecard (TransferRequest, source SimInventoryItem): answers
        /// the TransferInfo status (0 found, -2 the viewer's "missing from database") and the size. A refusal sends nothing; that
        /// is reported as status 1 after 10 seconds.
        /// </summary>
        public static async Task<(int Status, int Size)> FetchInventoryAsset(ViewerSession viewer, UUID owner, UUID task, UUID item, UUID asset, AssetType type)
        {
            UUID transfer = UUID.Random();
            TaskCompletionSource<(int, int)> answer = new TaskCompletionSource<(int, int)>();
            EventHandler<PacketReceivedEventArgs> handler = (s, e) =>
            {
                TransferInfoPacket info = (TransferInfoPacket)e.Packet;
                if (info.TransferInfo.TransferID == transfer)
                    answer.TrySetResult((info.TransferInfo.Status, info.TransferInfo.Size));
            };
            viewer.Client.Network.RegisterCallback(PacketType.TransferInfo, handler);
            try
            {
                byte[] parameters = new byte[100];
                viewer.Client.Self.AgentID.ToBytes(parameters, 0);
                viewer.Client.Self.SessionID.ToBytes(parameters, 16);
                owner.ToBytes(parameters, 32);
                task.ToBytes(parameters, 48);
                item.ToBytes(parameters, 64);
                asset.ToBytes(parameters, 80);
                Utils.IntToBytes((int)type).CopyTo(parameters, 96);
                viewer.Client.Network.SendPacket(new TransferRequestPacket
                {
                    TransferInfo = new TransferRequestPacket.TransferInfoBlock
                    {
                        TransferID = transfer, ChannelType = 2, SourceType = 3, Priority = 101f, Params = parameters,
                    },
                });
                Task done = await Task.WhenAny(answer.Task, Task.Delay(10000));
                return done == answer.Task ? answer.Task.Result : (1, 0);
            }
            finally
            {
                viewer.Client.Network.UnregisterCallback(PacketType.TransferInfo, handler);
            }
        }
    }
}
