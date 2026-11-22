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
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// What a recipient ends up with when they are given an object and rez it (ADR inventory/0002 point 12, handoff brief
    /// 28), end to end: real viewers make the object, take it, give it (an inventory offer), edit the item through AIS (<c>PATCH /item</c>),
    /// rez it, wear it, and read the object's permissions back (<c>ObjectProperties</c>).
    ///
    /// Point 12 landed before these tests were written; they pin the behaviour it gave. Where brief 28 changes something
    /// after them (the UDP item update moving onto <c>InventoryItemRules</c>), the test says so.
    /// </summary>
    [TestFixture]
    public class TransferPermissionsTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private const uint T = (uint)PermissionMask.Transfer;
        private const uint M = (uint)PermissionMask.Modify;
        private const uint C = (uint)PermissionMask.Copy;
        private const uint Mct = M | C | T;
        private const uint SlamBit = 0x8;
        private const uint SlamFlag = (uint)InventoryItemFlags.ObjectSlamPerm;

        private const string WornMessage = "To change an attachment's permissions, you must first drop it or detach it.";

        /// <summary>An item's masks and flags, as stored.</summary>
        private sealed class StoredItem
        {
            public UUID Id;
            public string Name;
            public uint Base, Current, Next, Everyone, Group, Flags;
            public int AssetType, InvType, SalePrice;
            public UUID Folder, Creator;
        }

        /// <summary>An object's masks, as the region tells its owner's viewer (<c>ObjectProperties</c>).</summary>
        private sealed class ObjectMasks
        {
            public string Name;
            public uint Base, Owner, Group, Everyone, Next;

            public override string ToString()
            {
                return string.Format("{0}: base {1:X}, owner {2:X}, group {3:X}, everyone {4:X}, next {5:X}", Name, Base, Owner, Group, Everyone, Next);
            }
        }

        /// <summary>A logged-in viewer and what the region has told it: its objects, their properties, alerts.</summary>
        private sealed class Avatar : IAsyncDisposable
        {
            public ViewerAccount Account { get; private set; }
            public ViewerSession Viewer { get; private set; }
            private GridClient Client { get { return Viewer.Client; } }
            private Simulator Sim { get { return Viewer.Client.Network.CurrentSim; } }

            private readonly ConcurrentDictionary<UUID, Primitive> m_objects = new ConcurrentDictionary<UUID, Primitive>();
            private readonly ConcurrentDictionary<UUID, ObjectMasks> m_properties = new ConcurrentDictionary<UUID, ObjectMasks>();
            private readonly ConcurrentDictionary<UUID, ObjectMasks> m_lastSeen = new ConcurrentDictionary<UUID, ObjectMasks>();
            private readonly ConcurrentQueue<string> m_alerts = new ConcurrentQueue<string>();
            private readonly ConcurrentDictionary<uint, bool> m_killed = new ConcurrentDictionary<uint, bool>();

            public static async Task<Avatar> LogIn(ViewerAccount account)
            {
                Avatar avatar = new Avatar { Account = account };
                avatar.Viewer = await ViewerSession.LogIn(World, account);
                avatar.Listen();
                return avatar;
            }

            private void Listen()
            {
                Client.Objects.ObjectUpdate += (s, e) =>
                {
                    // The owner is in the update only for an object with a sound; the flags say whose it is.
                    if (e.Prim.OwnerID == Account.Id || (e.Prim.Flags & PrimFlags.ObjectYouOwner) != 0)
                        m_objects[e.Prim.ID] = e.Prim;
                };
                Client.Objects.ObjectProperties += (s, e) => Seen(e.Properties);
                Client.Objects.ObjectPropertiesUpdated += (s, e) => Seen(e.Properties);
                Client.Network.RegisterCallback(PacketType.AlertMessage, (s, e) =>
                    m_alerts.Enqueue(Utils.BytesToString(((AlertMessagePacket)e.Packet).AlertData.Message)));
                Client.Network.RegisterCallback(PacketType.AgentAlertMessage, (s, e) =>
                    m_alerts.Enqueue(Utils.BytesToString(((AgentAlertMessagePacket)e.Packet).AlertData.Message)));
                Client.Network.RegisterCallback(PacketType.KillObject, (s, e) =>
                {
                    foreach (KillObjectPacket.ObjectDataBlock block in ((KillObjectPacket)e.Packet).ObjectData)
                        m_killed[block.ID] = true;
                });
            }

            private void Seen(Primitive.ObjectProperties properties)
            {
                ObjectMasks masks = new ObjectMasks
                {
                    Name = properties.Name,
                    Base = (uint)properties.Permissions.BaseMask, Owner = (uint)properties.Permissions.OwnerMask,
                    Group = (uint)properties.Permissions.GroupMask, Everyone = (uint)properties.Permissions.EveryoneMask,
                    Next = (uint)properties.Permissions.NextOwnerMask,
                };
                m_properties[properties.ObjectID] = masks;
                m_lastSeen[properties.ObjectID] = masks;
            }

            private async Task<List<Primitive>> WaitForNewObjects(HashSet<UUID> before, int count, Func<Primitive, bool> which, string what)
            {
                List<Primitive> found = null;
                await LoginTests.WaitFor(() =>
                {
                    found = m_objects.Values.Where(p => !before.Contains(p.ID) && !m_killed.ContainsKey(p.LocalID) && which(p)).ToList();
                    return found.Count >= count;
                }, what);
                return found;
            }

            /// <summary>Rezzes a new box, names it, and sets its next-owner mask (from the full mask a new prim has).</summary>
            public async Task<Primitive> BuildBox(string name, uint next)
            {
                HashSet<UUID> before = new HashSet<UUID>(m_objects.Keys);
                Vector3 position = Client.Self.SimPosition + new Vector3(1.5f, 0, 0.5f);
                Client.Objects.AddPrim(Sim, Box(), UUID.Zero, position, new Vector3(0.5f, 0.5f, 0.5f), Quaternion.Identity);
                Primitive box = (await WaitForNewObjects(before, 1, p => p.ParentID == 0, "the new box " + name)).First();

                Client.Network.SendPacket(new ObjectNamePacket
                {
                    AgentData = new ObjectNamePacket.AgentDataBlock { AgentID = Client.Self.AgentID, SessionID = Client.Self.SessionID },
                    ObjectData = new[] { new ObjectNamePacket.ObjectDataBlock { LocalID = box.LocalID, Name = Utils.StringToBytes(name) } },
                });
                uint clear = Mct & ~next;
                if (clear != 0)
                    Client.Objects.SetPermissions(Sim, new List<uint> { box.LocalID }, PermissionWho.NextOwner, (PermissionMask)clear, false);

                await PropertiesOf(box, m => (m.Next & Mct) == (next & Mct), "the box " + name + " with next owner " + next.ToString("X"));
                return box;
            }

            /// <summary>Puts an item of this avatar's inventory into an object's contents (a drag and drop).</summary>
            public void DropIntoContents(Primitive box, StoredItem item)
            {
                UpdateTaskInventoryPacket packet = new UpdateTaskInventoryPacket
                {
                    AgentData = new UpdateTaskInventoryPacket.AgentDataBlock { AgentID = Client.Self.AgentID, SessionID = Client.Self.SessionID },
                    UpdateData = new UpdateTaskInventoryPacket.UpdateDataBlock { LocalID = box.LocalID, Key = 0 },
                    InventoryData = Block<UpdateTaskInventoryPacket.InventoryDataBlock>(item),
                };
                Client.Network.SendPacket(packet);
            }

            /// <summary>Asks the region for an object's properties until they satisfy <paramref name="condition"/>.</summary>
            public async Task<ObjectMasks> PropertiesOf(Primitive prim, Func<ObjectMasks, bool> condition, string what)
            {
                ObjectMasks masks = null;
                DateTime nextAsk = DateTime.MinValue;
                await Until(() =>
                {
                    if (m_properties.TryGetValue(prim.ID, out masks) && condition(masks))
                        return true;
                    if (DateTime.UtcNow > nextAsk)
                    {
                        m_properties.TryRemove(prim.ID, out _);
                        Client.Objects.SelectObject(Sim, prim.LocalID);
                        Client.Objects.DeselectObject(Sim, prim.LocalID);
                        nextAsk = DateTime.UtcNow + TimeSpan.FromSeconds(2);
                    }
                    return false;
                }, () => what + " (last seen: " + (m_lastSeen.TryGetValue(prim.ID, out ObjectMasks last) ? last.ToString() : "nothing") +
                    "; alerts: " + string.Join(" | ", m_alerts) + ")");
                return masks;
            }

            /// <summary>An object's properties, whatever they are.</summary>
            public Task<ObjectMasks> PropertiesOf(Primitive prim)
            {
                return PropertiesOf(prim, m => true, "the properties of " + prim.ID);
            }

            /// <summary>Takes objects into inventory in one request (two or more make a coalesced item) and returns the new item.</summary>
            public async Task<StoredItem> Take(params Primitive[] objects)
            {
                HashSet<UUID> before = new HashSet<UUID>(Items(Account).Select(i => i.Id));
                DeRezObjectPacket packet = new DeRezObjectPacket
                {
                    AgentData = new DeRezObjectPacket.AgentDataBlock { AgentID = Client.Self.AgentID, SessionID = Client.Self.SessionID },
                    AgentBlock = new DeRezObjectPacket.AgentBlockBlock
                    {
                        GroupID = UUID.Zero, Destination = 4 /* take */, DestinationID = ObjectsFolder(Account),
                        TransactionID = UUID.Random(), PacketCount = 1, PacketNumber = 0,
                    },
                    ObjectData = objects.Select(o => new DeRezObjectPacket.ObjectDataBlock { ObjectLocalID = o.LocalID }).ToArray(),
                };
                Client.Network.SendPacket(packet);

                StoredItem taken = null;
                await LoginTests.WaitFor(() => (taken = Items(Account).FirstOrDefault(i => !before.Contains(i.Id) && i.AssetType == (int)AssetType.Object)) != null,
                    "the taken object in " + Account + "'s inventory");
                return taken;
            }

            /// <summary>Offers an item to another avatar; the region puts it in their inventory at once. Returns their item.</summary>
            public async Task<StoredItem> Give(StoredItem item, Avatar recipient)
            {
                HashSet<UUID> before = new HashSet<UUID>(Items(recipient.Account).Select(i => i.Id));
                Client.Inventory.GiveItem(item.Id, item.Name, (AssetType)item.AssetType, recipient.Account.Id, false);
                StoredItem given = null;
                await LoginTests.WaitFor(() => (given = Items(recipient.Account).FirstOrDefault(i => !before.Contains(i.Id) && i.Name == item.Name)) != null,
                    "the item " + item.Name + " given to " + recipient.Account);
                return given;
            }

            /// <summary>Rezzes an item from inventory on the ground and returns the objects that appear.</summary>
            public async Task<List<Primitive>> Rez(StoredItem item, int objects = 1)
            {
                HashSet<UUID> before = new HashSet<UUID>(m_objects.Keys);
                Vector3 position = Client.Self.SimPosition + new Vector3(-1.5f, 0, 0.5f);
                RezObjectPacket packet = new RezObjectPacket
                {
                    AgentData = new RezObjectPacket.AgentDataBlock { AgentID = Client.Self.AgentID, SessionID = Client.Self.SessionID, GroupID = UUID.Zero },
                    RezData = new RezObjectPacket.RezDataBlock
                    {
                        FromTaskID = UUID.Zero, BypassRaycast = 1, RayStart = position, RayEnd = position, RayTargetID = UUID.Zero,
                        RayEndIsIntersection = false, RezSelected = false, RemoveItem = false,
                    },
                    InventoryData = Block<RezObjectPacket.InventoryDataBlock>(item),
                };
                Client.Network.SendPacket(packet);
                return await WaitForNewObjects(before, objects, p => p.ParentID == 0, objects + " object(s) rezzed from " + item.Name);
            }

            /// <summary>Wears an object item (RezSingleAttachmentFromInv, on the chest) and returns the attachment.</summary>
            public async Task<Primitive> Wear(StoredItem item)
            {
                HashSet<UUID> before = new HashSet<UUID>(m_objects.Keys);
                RezSingleAttachmentFromInvPacket packet = new RezSingleAttachmentFromInvPacket
                {
                    AgentData = new RezSingleAttachmentFromInvPacket.AgentDataBlock { AgentID = Client.Self.AgentID, SessionID = Client.Self.SessionID },
                    ObjectData = new RezSingleAttachmentFromInvPacket.ObjectDataBlock
                    {
                        ItemID = item.Id, OwnerID = Account.Id, AttachmentPt = (byte)AttachmentPoint.Chest | 0x80,
                        Name = Utils.StringToBytes(item.Name), Description = Utils.StringToBytes(""),
                    },
                };
                Client.Network.SendPacket(packet);
                uint self = Client.Self.LocalID;
                return (await WaitForNewObjects(before, 1, p => p.ParentID == self, item.Name + " worn")).First();
            }

            /// <summary>Takes an attachment off into inventory and waits until it is gone from the region.</summary>
            public async Task TakeOff(StoredItem item, Primitive attachment)
            {
                DetachAttachmentIntoInvPacket packet = new DetachAttachmentIntoInvPacket
                {
                    ObjectData = new DetachAttachmentIntoInvPacket.ObjectDataBlock { AgentID = Client.Self.AgentID, ItemID = item.Id },
                };
                Client.Network.SendPacket(packet);
                await LoginTests.WaitFor(() => m_killed.ContainsKey(attachment.LocalID), item.Name + " taken off");
            }

            /// <summary>The fields of an item a test changes in an update; the rest are sent as stored.</summary>
            public sealed class ItemEdit
            {
                public string Name;
                public uint EveryoneMask, NextOwnerMask, Flags;
                public int SalePrice;
            }

            /// <summary>
            /// Updates an item as a viewer does through AISv3 (the UDP <c>UpdateInventoryItem</c> was retired: docs/legacy-viewer-paths.md item 3): a
            /// <c>PATCH /item/{id}</c> to the real <c>InventoryAPIv3</c> capability carrying every field of the item, with the changes made by
            /// <paramref name="change"/>, as Firestorm's <c>LLViewerInventoryItem::updateServer</c> sends the whole item (<c>asLLSD</c>, without the asset id).
            /// Returns the service's answer: a refusal is its status, not an alert.
            /// </summary>
            public async Task<LlsdResponse> Update(StoredItem item, Action<ItemEdit> change)
            {
                ItemEdit edit = new ItemEdit { Name = item.Name, EveryoneMask = item.Everyone, NextOwnerMask = item.Next, Flags = item.Flags & ~SlamFlag, SalePrice = item.SalePrice };
                change(edit);
                OSDMap body = new OSDMap
                {
                    ["name"] = OSD.FromString(edit.Name),
                    ["desc"] = OSD.FromString(""),
                    ["type"] = OSD.FromInteger(item.AssetType),
                    ["inv_type"] = OSD.FromInteger(item.InvType),
                    ["flags"] = OSD.FromInteger(unchecked((int)edit.Flags)),
                    ["created_at"] = OSD.FromInteger(1),
                    ["permissions"] = new OSDMap
                    {
                        ["base_mask"] = OSD.FromInteger(unchecked((int)item.Base)),
                        ["owner_mask"] = OSD.FromInteger(unchecked((int)(item.Current & ~SlamBit))),
                        ["group_mask"] = OSD.FromInteger(unchecked((int)item.Group)),
                        ["everyone_mask"] = OSD.FromInteger(unchecked((int)edit.EveryoneMask)),
                        ["next_owner_mask"] = OSD.FromInteger(unchecked((int)edit.NextOwnerMask)),
                        ["creator_id"] = OSD.FromUUID(item.Creator),
                        ["owner_id"] = OSD.FromUUID(Account.Id),
                        ["group_id"] = OSD.FromUUID(UUID.Zero),
                        ["is_owner_group"] = OSD.FromBoolean(false),
                    },
                    ["sale_info"] = new OSDMap { ["sale_price"] = OSD.FromInteger(edit.SalePrice), ["sale_type"] = OSD.FromInteger(0) },
                };
                Uri ais = await Viewer.Capability("InventoryAPIv3");
                return await ViewerSession.SendLlsd(new HttpMethod("PATCH"), new Uri(ais.ToString().TrimEnd('/') + "/item/" + item.Id), body);
            }

            /// <summary>An update the service is expected to take.</summary>
            public async Task UpdateOk(StoredItem item, Action<ItemEdit> change)
            {
                LlsdResponse response = await Update(item, change);
                Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw + "\n" + World.Logs());
            }

            /// <summary>Waits for an alert containing the text, and says whether one came.</summary>
            public async Task<bool> AlertArrives(string text, int seconds = 10)
            {
                DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
                while (DateTime.UtcNow < deadline)
                {
                    if (m_alerts.Any(a => a.Contains(text)))
                        return true;
                    await Task.Delay(100);
                }
                return false;
            }

            /// <summary>An inventory block of any of the three packets, filled from the stored item the way a viewer fills it.</summary>
            private TBlock Block<TBlock>(StoredItem item) where TBlock : new()
            {
                dynamic block = new TBlock();
                block.ItemID = item.Id;
                block.FolderID = item.Folder;
                block.CreatorID = item.Creator;
                block.OwnerID = Account.Id;
                block.GroupID = UUID.Zero;
                block.BaseMask = item.Base;
                block.OwnerMask = item.Current & ~SlamBit;
                block.GroupMask = item.Group;
                block.EveryoneMask = item.Everyone;
                block.NextOwnerMask = item.Next;
                block.GroupOwned = false;
                block.TransactionID = UUID.Zero;
                block.Type = (sbyte)item.AssetType;
                block.InvType = (sbyte)item.InvType;
                block.Flags = item.Flags & ~SlamFlag;
                block.SaleType = (byte)0;
                block.SalePrice = item.SalePrice;
                block.Name = Utils.StringToBytes(item.Name);
                block.Description = Utils.StringToBytes("");
                block.CreationDate = 1;
                block.CRC = 0u;
                return (TBlock)block;
            }

            public async ValueTask DisposeAsync()
            {
                await Viewer.DisposeAsync();
            }
        }

        /// <summary>Waits for the condition; the failure message is made when it fails, so it can say what was last seen.</summary>
        private static async Task Until(Func<bool> condition, Func<string> what, int seconds = 30)
        {
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline)
                    Assert.Fail("Timed out waiting for " + what() + ".\n" + World.Logs());
                await Task.Delay(100);
            }
        }

        private static Primitive.ConstructionData Box()
        {
            return new Primitive.ConstructionData
            {
                PCode = PCode.Prim, Material = Material.Wood, ProfileCurve = ProfileCurve.Square, PathCurve = PathCurve.Line,
                ProfileBegin = 0f, ProfileEnd = 1f, PathBegin = 0f, PathEnd = 1f, PathScaleX = 1f, PathScaleY = 1f, PathRevolutions = 1f,
            };
        }

        private static UUID ObjectsFolder(ViewerAccount account)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT folderID FROM inventoryfolders WHERE agentID = @a AND type = 6", connection))
                {
                    command.Parameters.AddWithValue("@a", account.Id.ToString());
                    return new UUID(Convert.ToString(command.ExecuteScalar()));
                }
            }
        }

        /// <summary>Every item of the account, as stored.</summary>
        private static List<StoredItem> Items(ViewerAccount account, UUID? only = null)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                string sql = "SELECT inventoryID, inventoryName, inventoryBasePermissions, inventoryCurrentPermissions, inventoryNextPermissions, " +
                    "inventoryEveryOnePermissions, inventoryGroupPermissions, flags, assetType, invType, parentFolderID, creatorID, salePrice " +
                    "FROM inventoryitems WHERE avatarID = @a" + (only.HasValue ? " AND inventoryID = @i" : "");
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    command.Parameters.AddWithValue("@a", account.Id.ToString());
                    if (only.HasValue)
                        command.Parameters.AddWithValue("@i", only.Value.ToString());
                    List<StoredItem> items = new List<StoredItem>();
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            items.Add(new StoredItem
                            {
                                Id = new UUID(Convert.ToString(reader.GetValue(0))), Name = reader.GetString(1),
                                Base = Convert.ToUInt32(reader.GetValue(2)), Current = Convert.ToUInt32(reader.GetValue(3)), Next = Convert.ToUInt32(reader.GetValue(4)),
                                Everyone = Convert.ToUInt32(reader.GetValue(5)), Group = Convert.ToUInt32(reader.GetValue(6)), Flags = Convert.ToUInt32(reader.GetValue(7)),
                                AssetType = reader.GetInt32(8), InvType = reader.GetInt32(9), Folder = new UUID(Convert.ToString(reader.GetValue(10))), Creator = new UUID(Convert.ToString(reader.GetValue(11))), SalePrice = reader.GetInt32(12),
                            });
                        }
                    }
                    return items;
                }
            }
        }

        private static StoredItem Stored(ViewerAccount account, UUID item)
        {
            return Items(account, item).SingleOrDefault();
        }

        /// <summary>Puts a notecard in the account's inventory (before it logs in): full for its owner, the given next-owner mask.</summary>
        private static StoredItem AddNotecard(ViewerAccount owner, string name, uint next)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                string folder;
                using (MySqlCommand command = new MySqlCommand("SELECT folderID FROM inventoryfolders WHERE agentID = @a AND type = 7", connection))
                {
                    command.Parameters.AddWithValue("@a", owner.Id.ToString());
                    folder = Convert.ToString(command.ExecuteScalar());
                }

                UUID item = UUID.Random();
                using (MySqlCommand command = new MySqlCommand(
                    "INSERT INTO inventoryitems (assetID, assetType, inventoryName, inventoryDescription, inventoryNextPermissions, inventoryCurrentPermissions, invType, creatorID, " +
                    "inventoryBasePermissions, inventoryEveryOnePermissions, creationDate, inventoryID, avatarID, parentFolderID, inventoryGroupPermissions) " +
                    "VALUES (@asset, 7, @name, '', @next, @full, 7, @owner, @full, 0, 1, @item, @owner, @folder, 0)", connection))
                {
                    command.Parameters.AddWithValue("@asset", UUID.Random().ToString());
                    command.Parameters.AddWithValue("@name", name);
                    command.Parameters.AddWithValue("@next", next);
                    command.Parameters.AddWithValue("@full", (uint)PermissionMask.All);
                    command.Parameters.AddWithValue("@owner", owner.Id.ToString());
                    command.Parameters.AddWithValue("@item", item.ToString());
                    command.Parameters.AddWithValue("@folder", folder);
                    command.ExecuteNonQuery();
                }

                return Stored(owner, item);
            }
        }

        private static string Unique(string what)
        {
            return what + " " + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        /// <summary>Waits until the region's stored attachment list names (or no longer names) the item: what the inventory service reads as "worn".</summary>
        private static async Task WornListHas(ViewerAccount account, UUID item, bool worn)
        {
            await Until(() =>
            {
                using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
                {
                    connection.Open();
                    using (MySqlCommand command = new MySqlCommand("SELECT COUNT(*) FROM avatarattachments WHERE UUID = @a AND item = @i", connection))
                    {
                        command.Parameters.AddWithValue("@a", account.Id.ToString());
                        command.Parameters.AddWithValue("@i", item.ToString());
                        return (Convert.ToInt64(command.ExecuteScalar()) > 0) == worn;
                    }
                }
            }, () => "the stored attachment list " + (worn ? "to name " : "to stop naming ") + item);
        }

        /// <summary>Waits until the stored item satisfies the condition and returns it.</summary>
        private static async Task<StoredItem> StoredWhen(ViewerAccount account, UUID item, Func<StoredItem, bool> condition, string what)
        {
            StoredItem stored = null;
            await Until(() => (stored = Stored(account, item)) != null && condition(stored),
                () => what + " (stored: " + (stored == null ? "nothing" : string.Format("'{0}' base {1:X} current {2:X} next {3:X} everyone {4:X} flags {5:X}",
                    stored.Name, stored.Base, stored.Current, stored.Next, stored.Everyone, stored.Flags)) + ")");
            return stored;
        }

        /// <summary>The creator makes a box with the given next-owner mask, takes it, and returns the item.</summary>
        private static async Task<StoredItem> MakeObject(Avatar creator, string name, uint next)
        {
            Primitive box = await creator.BuildBox(name, next);
            return await creator.Take(box);
        }

        // ---------------------------------------------------------------------------------------------------------------
        // The scenarios of brief 28 item 4.

        [Test]
        public async Task NoEditTheRecipientGetsTheNextOwnerPermissions()
        {
            await using Avatar creator = await Avatar.LogIn(await World.CreateAccount());
            await using Avatar recipient = await Avatar.LogIn(await World.CreateAccount());

            StoredItem made = await MakeObject(creator, Unique("no edit"), C | T);
            StoredItem given = await creator.Give(made, recipient);
            Assert.That(given.Base & Mct, Is.EqualTo(C | T), "the give reduced the item: " + given.Base.ToString("X"));
            Assert.That(given.Current & Mct, Is.EqualTo(C | T));

            Primitive rezzed = (await recipient.Rez(given)).Single();
            ObjectMasks masks = await recipient.PropertiesOf(rezzed);
            Assert.That(masks.Owner & Mct, Is.EqualTo(C | T), masks.ToString());
            Assert.That(masks.Base & Mct, Is.EqualTo(C | T), masks.ToString());
            Assert.That(masks.Next & Mct, Is.EqualTo(C | T), masks.ToString());
        }

        [Test]
        public async Task TheSenderEditedNextOwnerBeforeGivingTheSlamGivesIt()
        {
            await using Avatar creator = await Avatar.LogIn(await World.CreateAccount());
            await using Avatar recipient = await Avatar.LogIn(await World.CreateAccount());

            StoredItem made = await MakeObject(creator, Unique("sender slam"), Mct);
            await creator.UpdateOk(made, b => b.NextOwnerMask = made.Next & ~M);
            made = await StoredWhen(creator.Account, made.Id, i => (i.Next & M) == 0, "the creator's next-owner edit");
            Assert.That(made.Current & SlamBit, Is.Not.EqualTo(0u), "the edit set the slam bit");

            StoredItem given = await creator.Give(made, recipient);
            Primitive rezzed = (await recipient.Rez(given)).Single();
            ObjectMasks masks = await recipient.PropertiesOf(rezzed);
            Assert.That(masks.Owner & Mct, Is.EqualTo(C | T), masks.ToString());
            Assert.That(masks.Next & Mct, Is.EqualTo(C | T), "the slam set the parts' next-owner mask from the item: " + masks);
        }

        [Test]
        public async Task TheRecipientEditsNextOwnerBeforeRezzingAndKeepsTheirOwnPermissions()
        {
            await using Avatar creator = await Avatar.LogIn(await World.CreateAccount());
            await using Avatar recipient = await Avatar.LogIn(await World.CreateAccount());

            StoredItem given = await creator.Give(await MakeObject(creator, Unique("recipient edit"), Mct), recipient);

            // Allowed: before point 12 the region refused it ("until it has been rezzed in-world by you at least once").
            await recipient.UpdateOk(given, b => b.NextOwnerMask = given.Next & ~M);
            given = await StoredWhen(recipient.Account, given.Id, i => (i.Next & M) == 0, "the recipient's next-owner edit to be stored");

            Primitive rezzed = (await recipient.Rez(given)).Single();
            ObjectMasks masks = await recipient.PropertiesOf(rezzed);
            Assert.That(masks.Owner & Mct, Is.EqualTo(Mct), "the recipient keeps modify (before point 12 their own object lost it): " + masks);
            Assert.That(masks.Next & Mct, Is.EqualTo(C | T), "their choice, for whoever gets it next: " + masks);
        }

        [Test]
        public async Task AChainKeepsEveryReductionAndTheMiddleOwnerKeepsTheirs()
        {
            await using Avatar a = await Avatar.LogIn(await World.CreateAccount());
            await using Avatar b = await Avatar.LogIn(await World.CreateAccount());
            await using Avatar c = await Avatar.LogIn(await World.CreateAccount());

            // A's object: next owner may not modify. B, before rezzing, takes copy away from the next owner too.
            StoredItem forB = await a.Give(await MakeObject(a, Unique("chain"), C | T), b);
            await b.UpdateOk(forB, blk => blk.NextOwnerMask = forB.Next & ~C);
            forB = await StoredWhen(b.Account, forB.Id, i => (i.Next & C) == 0, "B's next-owner edit");

            ObjectMasks bMasks = await b.PropertiesOf((await b.Rez(forB)).Single());
            Assert.That(bMasks.Owner & Mct, Is.EqualTo(C | T), "B keeps copy: B's own edit does not cut B: " + bMasks);

            // The item is copyable, so B still has it and gives C a copy.
            StoredItem forC = await b.Give(Stored(b.Account, forB.Id), c);
            Assert.That(forC.Base & Mct, Is.EqualTo(T), "C's item has A's and B's reductions");
            ObjectMasks cMasks = await c.PropertiesOf((await c.Rez(forC)).Single());
            Assert.That(cMasks.Owner & Mct, Is.EqualTo(T), "C gets A's and B's reductions: " + cMasks);
            Assert.That(cMasks.Base & Mct, Is.EqualTo(T), cMasks.ToString());
        }

        [Test]
        public async Task RestrictiveContentsMakeTheRecipientsPartsNoCopyAtTheFirstRez()
        {
            ViewerAccount creatorAccount = await World.CreateAccount();
            StoredItem notecard = AddNotecard(creatorAccount, Unique("no-copy note"), M | T | (uint)PermissionMask.Move);
            await using Avatar creator = await Avatar.LogIn(creatorAccount);
            await using Avatar recipient = await Avatar.LogIn(await World.CreateAccount());

            string name = Unique("restrictive contents");
            Primitive box = await creator.BuildBox(name, Mct);
            creator.DropIntoContents(box, notecard);
            await LoginTests.WaitFor(() => Stored(creatorAccount, notecard.Id) != null, "the notecard to stay in the creator's inventory (it is copyable for them)", 5);
            await Task.Delay(1000);   // the region adds the notecard on its own thread; the take below reads the contents
            StoredItem made = await creator.Take(box);
            Assert.That(made.Next & C, Is.EqualTo(0u), "the take folded the notecard's next-owner no-copy into the item: " + made.Next.ToString("X"));

            StoredItem given = await creator.Give(made, recipient);
            Assert.That(given.Base & C, Is.EqualTo(0u));

            ObjectMasks masks = await recipient.PropertiesOf((await recipient.Rez(given)).Single());
            // The parts' own masks (ObjectProperties reports the parts, not the folded contents): no copy, the one change of
            // point 12. Before, without a slam, the parts kept copy and only the notecard became no-copy.
            Assert.That(masks.Base & C, Is.EqualTo(0u), masks.ToString());
            Assert.That(masks.Owner & C, Is.EqualTo(0u), masks.ToString());
            Assert.That(masks.Owner & (M | T), Is.EqualTo(M | T), masks.ToString());
        }

        [Test]
        public async Task ACopyableItemRezzedThreeTimesAndEditedBetweenIsRightEveryTime()
        {
            await using Avatar creator = await Avatar.LogIn(await World.CreateAccount());
            await using Avatar recipient = await Avatar.LogIn(await World.CreateAccount());

            StoredItem given = await creator.Give(await MakeObject(creator, Unique("copyable"), Mct), recipient);

            ObjectMasks first = await recipient.PropertiesOf((await recipient.Rez(given)).Single());
            Assert.That(first.Owner & Mct, Is.EqualTo(Mct), first.ToString());
            Assert.That(first.Next & Mct, Is.EqualTo(Mct), first.ToString());

            // The asset still names the creator (a copyable rez leaves item and asset as they were); before point 12 every
            // edit was refused for ever.
            await recipient.UpdateOk(given, b => b.NextOwnerMask = given.Next & ~M);
            given = await StoredWhen(recipient.Account, given.Id, i => (i.Next & Mct) == (C | T), "the first edit");
            ObjectMasks second = await recipient.PropertiesOf((await recipient.Rez(given)).Single());
            Assert.That(second.Owner & Mct, Is.EqualTo(Mct), second.ToString());
            Assert.That(second.Next & Mct, Is.EqualTo(C | T), second.ToString());

            await recipient.UpdateOk(given, b => b.NextOwnerMask = given.Next & ~C);
            given = await StoredWhen(recipient.Account, given.Id, i => (i.Next & Mct) == T, "the second edit");
            ObjectMasks third = await recipient.PropertiesOf((await recipient.Rez(given)).Single());
            Assert.That(third.Owner & Mct, Is.EqualTo(Mct), third.ToString());
            Assert.That(third.Next & Mct, Is.EqualTo(T), third.ToString());
        }

        [Test]
        public async Task WearingAsTheFirstRezCutsAsARezOnTheGround()
        {
            await using Avatar creator = await Avatar.LogIn(await World.CreateAccount());
            await using Avatar recipient = await Avatar.LogIn(await World.CreateAccount());

            StoredItem made = await MakeObject(creator, Unique("worn first"), C | T);
            StoredItem toWear = await creator.Give(made, recipient);
            StoredItem toRez = await creator.Give(made, recipient);

            ObjectMasks worn = await recipient.PropertiesOf(await recipient.Wear(toWear));
            ObjectMasks ground = await recipient.PropertiesOf((await recipient.Rez(toRez)).Single());

            Assert.That(worn.Owner & Mct, Is.EqualTo(C | T), worn.ToString());
            Assert.That(worn.Base & Mct, Is.EqualTo(ground.Base & Mct), "worn " + worn + "; on the ground " + ground);
            Assert.That(worn.Owner & Mct, Is.EqualTo(ground.Owner & Mct));
            Assert.That(worn.Next & Mct, Is.EqualTo(ground.Next & Mct));
        }

        [Test]
        public async Task ACoalescedObjectOfTwoGetsTheItemsPermissionsOnEach()
        {
            await using Avatar creator = await Avatar.LogIn(await World.CreateAccount());
            await using Avatar recipient = await Avatar.LogIn(await World.CreateAccount());

            // Two objects, one full for the next owner and one no-modify; taken together.
            Primitive full = await creator.BuildBox(Unique("coalesced full"), Mct);
            Primitive noMod = await creator.BuildBox(Unique("coalesced no-mod"), C | T);
            StoredItem coalesced = await creator.Take(full, noMod);
            Assert.That(coalesced.Next & Mct, Is.EqualTo(C | T), "a coalesced item's next-owner mask is the intersection");

            StoredItem given = await creator.Give(coalesced, recipient);
            Assert.That(given.Base & Mct, Is.EqualTo(C | T));

            List<Primitive> rezzed = await recipient.Rez(given, 2);
            Assert.That(rezzed.Count, Is.EqualTo(2));
            foreach (Primitive part in rezzed)
            {
                // Each object's stored block is cut by the item's permissions: the full one is no-modify too (what the
                // recipient's inventory shows). Before point 12 it kept modify, more than the item showed.
                ObjectMasks masks = await recipient.PropertiesOf(part);
                Assert.That(masks.Owner & Mct, Is.EqualTo(C | T), masks.ToString());
                Assert.That(masks.Base & Mct, Is.EqualTo(C | T), masks.ToString());
            }
        }

        /// <summary>
        /// Brief 28 review finding 1: a recipient's next-owner edit of a coalesced item is not ignored at the first rez (the slam
        /// bit is on the item, the objects' stored blocks never have it), and it only narrows each object's own block.
        /// </summary>
        [Test]
        public async Task ARecipientsNextOwnerEditOfACoalescedItemReachesEachObject()
        {
            await using Avatar creator = await Avatar.LogIn(await World.CreateAccount());
            await using Avatar recipient = await Avatar.LogIn(await World.CreateAccount());

            Primitive first = await creator.BuildBox(Unique("coalesced edit a"), Mct);
            Primitive second = await creator.BuildBox(Unique("coalesced edit b"), Mct);
            StoredItem given = await creator.Give(await creator.Take(first, second), recipient);

            // Transfer only for whoever gets them next: the objects' blocks say copy, modify and transfer.
            await recipient.UpdateOk(given, b => b.NextOwnerMask = T);
            given = await StoredWhen(recipient.Account, given.Id, i => (i.Next & Mct) == T, "the recipient's next-owner edit to be stored");
            Assert.That(given.Current & SlamBit, Is.Not.EqualTo(0u), "the edit set the slam bit on the item");

            List<Primitive> rezzed = await recipient.Rez(given, 2);
            foreach (Primitive part in rezzed)
            {
                ObjectMasks masks = await recipient.PropertiesOf(part);
                Assert.That(masks.Owner & Mct, Is.EqualTo(Mct), "the recipient keeps their own permissions: " + masks);
                Assert.That(masks.Next & Mct, Is.EqualTo(T), "the edit reached the object (before the fix the block's copy, modify and transfer was kept): " + masks);
            }
        }

        /// <summary>
        /// Brief 28 review finding 8: a recipient's edit of the everyone mask before the first rez (the slam path for everyone) reaches
        /// the rezzed object, limited by what the item's current mask allows.
        /// </summary>
        [Test]
        public async Task TheRecipientEditsEveryoneBeforeRezzingAndTheObjectGetsIt()
        {
            await using Avatar creator = await Avatar.LogIn(await World.CreateAccount());
            await using Avatar recipient = await Avatar.LogIn(await World.CreateAccount());

            StoredItem given = await creator.Give(await MakeObject(creator, Unique("everyone edit"), Mct), recipient);
            Assert.That(given.Everyone, Is.EqualTo(0u), "a give clears everyone");

            await recipient.UpdateOk(given, b => b.EveryoneMask = C);
            given = await StoredWhen(recipient.Account, given.Id, i => i.Everyone == C, "the recipient's everyone edit to be stored");

            ObjectMasks masks = await recipient.PropertiesOf((await recipient.Rez(given)).Single());
            Assert.That(masks.Everyone & Mct, Is.EqualTo(C), "anyone can copy, as the recipient set: " + masks);
            Assert.That(masks.Owner & Mct, Is.EqualTo(Mct), masks.ToString());
        }

        /// <summary>
        /// The possible UDP rename bug the first review could not settle (STATUS, Brief 28 review): name a box over UDP, take it, rename
        /// the item through AIS, asserting the name at each step so a failure says which step drops it.
        /// </summary>
        [Test]
        public async Task ANameIsKeptByTheObjectTheTakenItemAndAnItemRenameThroughAis()
        {
            await using Avatar owner = await Avatar.LogIn(await World.CreateAccount());

            string name = Unique("named box");
            Primitive box = await owner.BuildBox(name, Mct);
            // Asked again until the name shows (the properties BuildBox waited on may predate the name), so a name that never arrives fails here.
            ObjectMasks properties = await owner.PropertiesOf(box, m => m.Name == name, "step 1: the box named " + name + " (ObjectName then ObjectProperties)");
            Assert.That(properties.Name, Is.EqualTo(name), "step 1: ObjectName then ObjectProperties");

            StoredItem item = await owner.Take(box);
            Assert.That(item.Name, Is.EqualTo(name), "step 2: the item taken from the named box");

            string renamed = Unique("renamed item");
            await owner.UpdateOk(item, b => b.Name = renamed);
            await StoredWhen(owner.Account, item.Id, i => i.Name == renamed, "step 3: the item renamed through AIS");
        }

        [Test]
        public async Task AWornItemsPermissionChangeIsRefusedAndAllowedAfterTakingItOff()
        {
            await using Avatar owner = await Avatar.LogIn(await World.CreateAccount());

            StoredItem item = await MakeObject(owner, Unique("worn edit"), Mct);
            Primitive attachment = await owner.Wear(item);
            item = Stored(owner.Account, item.Id);
            // The service knows what is worn from the attachment list the region stores, about three seconds after an attach or a detach (ADR inventory/0002
            // point 3, which accepts the lag); the retired UDP update asked the live appearance. So the test waits for the list, as a person's next edit does.
            await WornListHas(owner.Account, item.Id, true);

            // Through AIS a refusal is the service's answer, not the alert the retired UDP update sent: a 403 with the same words and the item as stored.
            LlsdResponse refused = await owner.Update(item, b => b.NextOwnerMask = item.Next & ~M);
            Assert.That(refused.Status, Is.EqualTo(HttpStatusCode.Forbidden), refused.Raw);
            Assert.That(((OSDMap)refused.Body)["message"].AsString(), Is.EqualTo(WornMessage), "the refusal's message");
            Assert.That(((OSDMap)refused.Body)["item_id"].AsUUID(), Is.EqualTo(item.Id), "and the item as stored");
            Assert.That(Stored(owner.Account, item.Id).Next & M, Is.Not.EqualTo(0u), "the worn item's permissions are unchanged");

            await owner.TakeOff(item, attachment);
            await Task.Delay(1000);   // the detach stores the object on its own thread
            await WornListHas(owner.Account, item.Id, false);
            item = Stored(owner.Account, item.Id);
            await owner.UpdateOk(item, b => b.NextOwnerMask = item.Next & ~M);
            await StoredWhen(owner.Account, item.Id, i => (i.Next & M) == 0, "the same change after taking it off");
        }

        /// <summary>
        /// Changed by brief 28 item 2: the region's UDP update applies <c>InventoryItemRules</c>, where a mask of 0 means none.
        /// Before, an everyone mask of 0 meant "no change", so a viewer could not clear the everyone permissions.
        /// </summary>
        [Test]
        public async Task ClearingTheEveryoneMaskThroughAisStoresZero()
        {
            await using Avatar owner = await Avatar.LogIn(await World.CreateAccount());

            StoredItem item = await MakeObject(owner, Unique("everyone"), Mct);
            await owner.UpdateOk(item, b => b.EveryoneMask = C);
            item = await StoredWhen(owner.Account, item.Id, i => i.Everyone == C, "everyone set to copy");

            // The sale price changes with it, so the test knows when the region has handled the update.
            await owner.UpdateOk(item, b => { b.EveryoneMask = 0; b.SalePrice = 10; });
            item = await StoredWhen(owner.Account, item.Id, i => i.SalePrice == 10, "the update clearing everyone");
            Assert.That(item.Everyone, Is.EqualTo(0u), "a mask of 0 is none (before brief 28 item 2 it was read as no change)");
        }

        /// <summary>
        /// Changed by brief 28 item 2: a permission change on an object stores the slam flag with the slam bit, whatever
        /// flags the viewer sent (InventoryItemRules). Before, the viewer's flags overwrote the flag the region had just set.
        /// </summary>
        [Test]
        public async Task APermissionChangeOnAnObjectStoresTheSlamBitAndFlag()
        {
            await using Avatar owner = await Avatar.LogIn(await World.CreateAccount());

            StoredItem item = await MakeObject(owner, Unique("slam flag"), Mct);
            await owner.UpdateOk(item, b => { b.NextOwnerMask = item.Next & ~M; b.Flags = 0; });
            item = await StoredWhen(owner.Account, item.Id, i => (i.Next & M) == 0, "the next-owner edit");
            Assert.That(item.Current & SlamBit, Is.Not.EqualTo(0u), "the slam bit, which the rez reads");
            Assert.That(item.Flags & SlamFlag, Is.Not.EqualTo(0u), "the slam flag is stored with the bit (before brief 28 item 2 the viewer's flags overwrote it)");
        }
    }
}
