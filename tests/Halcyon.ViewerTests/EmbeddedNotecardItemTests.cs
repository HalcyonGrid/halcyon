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
using System.Collections.Concurrent;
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
using OpenSim.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// Reproductions for issues #110 (an item embedded in a notecard) and #163 (task-notecard saves), written for the design in
    /// docs/inventory/adr/0004-notecard-embedded-items.md. They drive a real region the way a viewer does. They are
    /// <c>[Explicit]</c>: several fail on purpose against today's code (each says which and why) and none is part of the suite.
    /// The ones that pass are evidence for the record, not regression pins; the implementation brief writes the real tests.
    /// </summary>
    [TestFixture]
    [Explicit("issue #110/#163 reproduction: some of these fail on purpose until ADR inventory/0004 is implemented")]
    public class EmbeddedNotecardItemTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }
        private static readonly HttpClient s_http = new HttpClient();

        private const uint M = (uint)PermissionMask.Modify;
        private const uint C = (uint)PermissionMask.Copy;
        private const uint T = (uint)PermissionMask.Transfer;
        private const uint V = (uint)PermissionMask.Move;
        private const uint Export = (uint)PermissionMask.Export;
        private const uint Full = (uint)PermissionMask.All;

        // ---- the database, as the other viewer tests read it ----

        private static object Scalar(string sql, params (string Name, object Value)[] parameters)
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

        private static UUID FolderOfType(ViewerAccount account, FolderType type)
        {
            return new UUID(Convert.ToString(Scalar("SELECT folderID FROM inventoryfolders WHERE agentID = @a AND type = @t", ("@a", account.Id.ToString()), ("@t", (int)type))));
        }

        private static UUID Seed(ViewerAccount owner, FolderType folder, UUID asset, AssetType type, InventoryType invType, string name, uint baseMask, uint current, uint next)
        {
            UUID item = UUID.Random();
            Scalar("INSERT INTO inventoryitems (assetID, assetType, inventoryName, inventoryDescription, inventoryNextPermissions, inventoryCurrentPermissions, invType, creatorID, " +
                   "inventoryBasePermissions, inventoryEveryOnePermissions, creationDate, inventoryID, avatarID, parentFolderID, inventoryGroupPermissions, flags) " +
                   "VALUES (@asset, @type, @name, '', @next, @current, @inv, @owner, @base, 0, 1, @item, @owner, @folder, 0, 0)",
                ("@asset", asset.ToString()), ("@type", (int)type), ("@name", name), ("@next", next), ("@current", current), ("@inv", (int)invType),
                ("@owner", owner.Id.ToString()), ("@base", baseMask), ("@item", item.ToString()), ("@folder", FolderOfType(owner, folder).ToString()));
            return item;
        }

        private sealed class Row
        {
            public UUID Id, Asset, Creator;
            public string Name;
            public uint Base, Current, Next, Everyone;
        }

        private static List<Row> Items(ViewerAccount account)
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

        private static string Describe(Row r)
        {
            return string.Format("'{0}' base {1:X} current {2:X} next {3:X} everyone {4:X} creator {5}", r.Name, r.Base, r.Current, r.Next, r.Everyone, r.Creator);
        }

        private static async Task<Row> NewItem(ViewerAccount account, HashSet<UUID> before, string name)
        {
            Row found = null;
            await LoginTests.WaitFor(() => (found = Items(account).FirstOrDefault(i => !before.Contains(i.Id) && i.Name == name)) != null, "a new item '" + name + "' for " + account, 15);
            return found;
        }

        // ---- the notecard asset, in the format a Linden viewer writes (LLNotecard / LLEmbeddedItems / LLInventoryItem::exportLegacyStream) ----

        private sealed class Embedded
        {
            public UUID ItemId, ParentId, Asset, Creator, Owner;
            public string Type = "texture", InvType = "texture", Name = "embedded";
            public uint Base = Full, Owner_ = Full, Next = Full;
        }

        private static byte[] Notecard(string text, params Embedded[] items)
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
        private static async Task<UUID> SaveThroughCapability(ViewerSession viewer, UUID notecardItem, byte[] data)
        {
            LlsdResponse ticket = await viewer.PostCapability("UpdateNotecardAgentInventory", new OSDMap { ["item_id"] = OSD.FromUUID(notecardItem) });
            Assert.That(ticket.Status, Is.EqualTo(HttpStatusCode.OK), ticket.Raw);
            Uri uploader = new Uri(((OSDMap)ticket.Body)["uploader"].AsString());
            using (HttpResponseMessage response = await s_http.PostAsync(uploader, new ByteArrayContent(data)))
            {
                string answer = await response.Content.ReadAsStringAsync();
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), answer);
                OSDMap complete = (OSDMap)OSDParser.DeserializeLLSDXml(answer);
                Assert.That(complete["state"].AsString(), Is.EqualTo("complete"), answer);
                return complete["new_asset"].AsUUID();
            }
        }

        /// <summary>What <c>copy_inventory_from_notecard</c> (llviewerinventory.cpp) posts; the folder is null: "let the sim do that".</summary>
        private static OSDMap CopyRequest(UUID objectId, UUID notecardItem, UUID embeddedItem, int callbackId = 0)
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
        private static (UUID Item, Embedded Record) TextureItem(ViewerAccount owner, string name, uint baseMask, uint current, uint next)
        {
            AssetBase texture = World.AddTexture(name);
            UUID item = Seed(owner, FolderType.Texture, texture.FullID, AssetType.Texture, InventoryType.Texture, name, baseMask, current, next);
            return (item, new Embedded
            {
                ItemId = item, ParentId = FolderOfType(owner, FolderType.Texture), Asset = texture.FullID, Creator = owner.Id, Owner = owner.Id,
                Name = name, Base = baseMask, Owner_ = current, Next = next,
            });
        }

        private static string Unique(string what)
        {
            return what + " " + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        // ---------------------------------------------------------------------------------------------------------------

        /// <summary>
        /// FAILS today (security). The region builds the copy from the notecard's bytes and gives it <c>All | Export</c> whatever
        /// the embedded item's permissions are (InventoryCapsModule.CopyInventoryFromNotecard). A notecard is written by the
        /// viewer, so a modified viewer can embed an item it holds no-modify, no-copy for next owner, and mint full copies with
        /// the export bit. The Linden viewer refuses to embed such an item (handleDragAndDrop: next owner must be
        /// modify/copy/transfer); the server never checks.
        /// </summary>
        [Test]
        public async Task AnEmbeddedItemCopiedOutIsNeverMorePermissiveThanTheItemTheSaverHeld()
        {
            ViewerAccount alice = await World.CreateAccount();
            string texName = Unique("no-mod texture");
            (UUID texItem, Embedded record) = TextureItem(alice, texName, C | T | V, C | T | V, T | V);
            UUID notecard = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, Unique("note"), Full, Full, Full);

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                await SaveThroughCapability(viewer, notecard, Notecard("See: ", record));

                HashSet<UUID> before = new HashSet<UUID>(Items(alice).Select(i => i.Id));
                LlsdResponse copied = await viewer.PostCapability("CopyInventoryFromNotecard", CopyRequest(UUID.Zero, notecard, texItem));
                Row copy = await NewItem(alice, before, texName);
                TestContext.Out.WriteLine("copy status " + copied.Status + "; copy: " + Describe(copy));

                Assert.That(copy.Base & M, Is.EqualTo(0u), "the copy gained modify the item never had: " + Describe(copy));
                Assert.That(copy.Base & Export, Is.EqualTo(0u), "the copy gained export: " + Describe(copy));
            }
        }

        /// <summary>
        /// FAILS today (security). <c>CanCopyObjectInventory</c> answers true for everyone, and the copy reads the notecard's asset
        /// without asking whether the agent may read the notecard. A visitor learns the notecard's item ID from the object's
        /// contents (<c>RequestTaskInventory</c> tells any viewer the item IDs) and copies its embedded item out of another
        /// resident's object, with full permissions.
        /// </summary>
        [Test]
        public async Task AVisitorCannotCopyAnEmbeddedItemOutOfANotecardInSomeoneElsesObject()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            string texName = Unique("vendor texture");
            (UUID texItem, Embedded record) = TextureItem(alice, texName, Full, Full, Full);
            string noteName = Unique("vendor note");
            UUID notecard = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, noteName, Full, Full, Full);

            await using (ViewerSession aliceViewer = await ViewerSession.LogIn(World, alice))
            await using (ViewerSession bobViewer = await ViewerSession.LogIn(World, bob))
            {
                await SaveThroughCapability(aliceViewer, notecard, Notecard("For buyers: ", record));
                Primitive box = await RezBox(aliceViewer, alice);
                DropIntoContents(aliceViewer, box, alice, notecard, noteName);

                UUID taskNotecard = UUID.Zero;
                await LoginTests.WaitFor(() =>
                {
                    LlsdResponse contents = TaskContents(bobViewer, box.ID).GetAwaiter().GetResult();
                    OSDMap entry = ((OSDArray)((OSDMap)contents.Body)["contents"]).Cast<OSDMap>().FirstOrDefault(i => i["name"].AsString() == noteName);
                    if (entry == null)
                        return false;
                    taskNotecard = entry["item_id"].AsUUID();
                    return true;
                }, "the notecard in Alice's box, as Bob's viewer sees the contents", 15);

                HashSet<UUID> before = new HashSet<UUID>(Items(bob).Select(i => i.Id));
                LlsdResponse copied = await bobViewer.PostCapability("CopyInventoryFromNotecard", CopyRequest(box.ID, taskNotecard, texItem));
                await Task.Delay(3000);
                Row taken = Items(bob).FirstOrDefault(i => !before.Contains(i.Id) && i.Name == texName);
                TestContext.Out.WriteLine("copy status " + copied.Status + "; Bob got: " + (taken == null ? "nothing" : Describe(taken)));
                Assert.That(taken, Is.Null, "Bob cannot read the notecard in Alice's object, so he cannot copy what it embeds: " + (taken == null ? "" : Describe(taken)));
            }
        }

        /// <summary>
        /// FAILS today (protocol). The viewer sends <c>callback-id</c> and waits for the created item with that ID to run what it
        /// registered: open the copied notecard (LLEmbeddedNotecardOpener), teleport to or show the copied landmark
        /// (LLEmbeddedLandmarkCopied). The region sends the item with callback 0, so a click on an embedded notecard or landmark
        /// puts a copy in inventory and then does nothing.
        /// </summary>
        [Test]
        public async Task TheCopysCreateUpdateCarriesTheViewersCallbackId()
        {
            ViewerAccount alice = await World.CreateAccount();
            (UUID texItem, Embedded record) = TextureItem(alice, Unique("callback texture"), Full, Full, Full);
            UUID notecard = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, Unique("note"), Full, Full, Full);

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                ConcurrentQueue<uint> callbacks = new ConcurrentQueue<uint>();
                viewer.Client.Network.RegisterCallback(PacketType.UpdateCreateInventoryItem, (s, e) =>
                {
                    foreach (UpdateCreateInventoryItemPacket.InventoryDataBlock block in ((UpdateCreateInventoryItemPacket)e.Packet).InventoryData)
                        if (block.AssetID == record.Asset)
                            callbacks.Enqueue(block.CallbackID);
                });

                await SaveThroughCapability(viewer, notecard, Notecard("Click: ", record));
                await viewer.PostCapability("CopyInventoryFromNotecard", CopyRequest(UUID.Zero, notecard, texItem, 4242));
                await LoginTests.WaitFor(() => !callbacks.IsEmpty, "the created item to reach the viewer", 15);
                Assert.That(callbacks.First(), Is.EqualTo(4242u), "the viewer's callback never runs");
            }
        }

        /// <summary>
        /// PASSES today (evidence for the record). The "nested item still points at the sender's inventory" of #110 describes a
        /// copy that looks the embedded item up by its item ID in the sender's inventory. Halcyon's copy does not: it reads the
        /// asset ID from the notecard, so the recipient's copy works after the sender has deleted the original.
        /// </summary>
        [Test]
        public async Task ARecipientCopiesAnEmbeddedItemAfterTheSenderDeletedTheOriginal()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            string texName = Unique("given texture");
            (UUID texItem, Embedded record) = TextureItem(alice, texName, Full, Full, Full);
            string noteName = Unique("given note");
            UUID notecard = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, noteName, Full, Full, Full);

            await using (ViewerSession aliceViewer = await ViewerSession.LogIn(World, alice))
            await using (ViewerSession bobViewer = await ViewerSession.LogIn(World, bob))
            {
                await SaveThroughCapability(aliceViewer, notecard, Notecard("A gift: ", record));
                HashSet<UUID> bobBefore = new HashSet<UUID>(Items(bob).Select(i => i.Id));
                aliceViewer.Client.Inventory.GiveItem(notecard, noteName, AssetType.Notecard, bob.Id, false);
                Row bobsNote = await NewItem(bob, bobBefore, noteName);

                Scalar("DELETE FROM inventoryitems WHERE inventoryID = @i", ("@i", texItem.ToString()));

                bobBefore = new HashSet<UUID>(Items(bob).Select(i => i.Id));
                LlsdResponse copied = await bobViewer.PostCapability("CopyInventoryFromNotecard", CopyRequest(UUID.Zero, bobsNote.Id, texItem));
                Row copy = await NewItem(bob, bobBefore, texName);
                TestContext.Out.WriteLine("copy status " + copied.Status + "; Bob's copy: " + Describe(copy));
                Assert.That(copy.Asset, Is.EqualTo(record.Asset));
            }
        }

        /// <summary>
        /// PASSES today (evidence). The Linden viewer saves a notecard through the capabilities only when the region offers both
        /// <c>UpdateNotecardAgentInventory</c> and <c>UpdateNotecardTaskInventory</c> (llpreviewnotecard.cpp saveIfNeeded); Halcyon
        /// offers the first only, so every notecard save takes the old path: a UDP upload, then the item update naming the
        /// transaction (AISv3 <c>hash_id</c> where the grid has AISv3). This walks that path for an inventory notecard and reads
        /// the notecard back after a new login, through the inventory-item transfer the viewer uses.
        /// </summary>
        [Test]
        public async Task ANotecardSavedTheWayALindenViewerSavesItHereSurvivesARelog()
        {
            ViewerAccount alice = await World.CreateAccount();
            string noteName = Unique("legacy save");
            UUID notecard = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, noteName, Full, Full, Full);
            byte[] data = Notecard("Saved the old way");
            UUID expected;

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                IDictionary<string, Uri> caps = await viewer.Capabilities("UpdateNotecardAgentInventory", "UpdateNotecardTaskInventory", "InventoryAPIv3");
                TestContext.Out.WriteLine("offered: " + string.Join(", ", caps.Keys.Where(k => k.Contains("Notecard") || k == "InventoryAPIv3")));
                Assert.That(caps.ContainsKey("UpdateNotecardTaskInventory"), Is.False, "the cause of the old path: this capability is not offered");

                UUID transaction = await viewer.Client.Assets.RequestUploadAsync(AssetType.Notecard, data, false, UUID.Random());
                expected = UUID.Combine(transaction, viewer.Client.Self.SecureSessionID);
                using (HttpRequestMessage patch = new HttpRequestMessage(new HttpMethod("PATCH"), caps["InventoryAPIv3"] + "/item/" + notecard))
                {
                    patch.Content = new StringContent(OSDParser.SerializeLLSDXmlString(new OSDMap { ["hash_id"] = OSD.FromUUID(transaction) }), Encoding.UTF8, "application/llsd+xml");
                    using (HttpResponseMessage response = await s_http.SendAsync(patch))
                        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
                }
            }

            Assert.That(Items(alice).Single(i => i.Id == notecard).Asset, Is.EqualTo(expected), "the item names the upload");
            await using (ViewerSession again = await ViewerSession.LogIn(World, alice))
            {
                (int status, int size) = await FetchInventoryAsset(again, alice.Id, UUID.Zero, notecard, expected, AssetType.Notecard);
                Assert.That(status, Is.EqualTo(0), "the notecard after a new login (-2 is the viewer's 'missing from database')");
                Assert.That(size, Is.EqualTo(data.Length));
            }
        }

        /// <summary>
        /// PASSES today (evidence). The same old path for a notecard in an object: the UDP upload, then UDP
        /// <c>UpdateTaskInventory</c> naming the transaction (what onSaveComplete does through updateInventory).
        /// </summary>
        [Test]
        public async Task ATaskNotecardSavedTheWayALindenViewerSavesItHereChangesTheNotecardInTheObject()
        {
            ViewerAccount alice = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                Primitive box = await RezBox(viewer, alice);
                LlsdResponse created = await viewer.PostCapability("CreateTaskInventoryItem", new OSDMap
                {
                    ["object_id"] = OSD.FromUUID(box.ID), ["inventory_type"] = OSD.FromInteger((int)InventoryType.Notecard),
                    ["asset_type"] = OSD.FromInteger((int)AssetType.Notecard), ["sub_type"] = OSD.FromInteger(0), ["name"] = OSD.FromString("Task Note"),
                    ["description"] = OSD.FromString(""), ["params"] = new OSDMap { ["text"] = OSD.FromString("first") },
                    ["permissions"] = new OSDMap { ["base"] = OSD.FromInteger(0x7fffffff), ["owner"] = OSD.FromInteger(0x7fffffff), ["everyone"] = OSD.FromInteger(0), ["group"] = OSD.FromInteger(0), ["next_owner"] = OSD.FromInteger(0x7fffffff) },
                });
                Assert.That(((OSDMap)created.Body)["success"].AsBoolean(), Is.True, created.Raw);
                OSDMap before = ((OSDArray)((OSDMap)(await TaskContents(viewer, box.ID)).Body)["contents"]).Cast<OSDMap>().Single(i => i["name"].AsString() == "Task Note");

                byte[] data = Notecard("second, saved in the object");
                UUID transaction = await viewer.Client.Assets.RequestUploadAsync(AssetType.Notecard, data, false, UUID.Random());
                UUID expected = UUID.Combine(transaction, viewer.Client.Self.SecureSessionID);
                OSDMap perms = (OSDMap)before["permissions"];
                viewer.Client.Network.SendPacket(new UpdateTaskInventoryPacket
                {
                    AgentData = new UpdateTaskInventoryPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                    UpdateData = new UpdateTaskInventoryPacket.UpdateDataBlock { LocalID = box.LocalID, Key = 0 },
                    InventoryData = new UpdateTaskInventoryPacket.InventoryDataBlock
                    {
                        ItemID = before["item_id"].AsUUID(), FolderID = box.ID, CreatorID = alice.Id, OwnerID = alice.Id, GroupID = UUID.Zero,
                        BaseMask = (uint)perms["base_mask"].AsInteger(), OwnerMask = (uint)perms["owner_mask"].AsInteger(), GroupMask = 0, EveryoneMask = 0,
                        NextOwnerMask = (uint)perms["next_owner_mask"].AsInteger(), GroupOwned = false, TransactionID = transaction,
                        Type = (sbyte)AssetType.Notecard, InvType = (sbyte)InventoryType.Notecard, Flags = 0, SaleType = 0, SalePrice = 10,
                        Name = Utils.StringToBytes("Task Note"), Description = Utils.StringToBytes(""), CreationDate = 1, CRC = 0,
                    },
                });

                OSDMap after = null;
                await LoginTests.WaitFor(() =>
                {
                    after = ((OSDArray)((OSDMap)TaskContents(viewer, box.ID).GetAwaiter().GetResult().Body)["contents"]).Cast<OSDMap>().Single(i => i["name"].AsString() == "Task Note");
                    return after["asset_id"].AsUUID() == expected;
                }, "the notecard in the object to name the uploaded asset", 15);
                AssetBase stored = World.Assets.GetAsset(expected, AssetRequestInfo.InternalRequest());
                Assert.That(stored, Is.Not.Null);
                Assert.That(stored.Type, Is.EqualTo((sbyte)AssetType.Notecard));
            }
        }

        // ---- viewer plumbing ----

        private static async Task<Primitive> RezBox(ViewerSession viewer, ViewerAccount account)
        {
            List<Primitive> seen = new List<Primitive>();
            EventHandler<PrimEventArgs> handler = (s, e) =>
            {
                lock (seen)
                    if (e.Prim.OwnerID == account.Id || (e.Prim.Flags & PrimFlags.ObjectYouOwner) != 0)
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

        private static void DropIntoContents(ViewerSession viewer, Primitive box, ViewerAccount owner, UUID item, string name)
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

        private static async Task<LlsdResponse> TaskContents(ViewerSession viewer, UUID taskId)
        {
            Uri cap = await viewer.Capability("RequestTaskInventory");
            return await ViewerSession.GetLlsd(new Uri(cap + "?task_id=" + taskId));
        }

        /// <summary>
        /// The inventory-item asset transfer a viewer makes to open a notecard (TransferRequest, source SimInventoryItem): answers
        /// the TransferInfo status (0 found, -2 the viewer's "missing from database") and the size. A refusal sends nothing; that
        /// is reported as status 1 after 10 seconds.
        /// </summary>
        private static async Task<(int Status, int Size)> FetchInventoryAsset(ViewerSession viewer, UUID owner, UUID task, UUID item, UUID asset, AssetType type)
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
