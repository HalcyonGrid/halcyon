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
using System.Collections;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The UDP inventory messages brief 19 retired (docs/legacy-viewer-paths.md item 3): Firestorm's OpenSim build and Cool VL Viewer send them only when the region
    /// offers no AISv3 and no fetch capability, and Kokua never sends them. A region now answers none of them; the same reads are made through the capabilities,
    /// which each test also does, because that is the path the target viewers take.
    /// </summary>
    [TestFixture]
    public class RetiredInventoryUdpTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private static UUID RootOf(ViewerSession viewer)
        {
            Hashtable root = (Hashtable)((ArrayList)viewer.LoginResponse["inventory-root"])[0];
            return new UUID((string)root["folder_id"]);
        }

        /// <summary>
        /// A viewer that keeps sending the retired messages (Firestorm with its HTTP inventory setting off sends a fetch per folder) gets no answer, but it is told once what to switch on, and the
        /// region's log does not fill with one unhandled-packet warning per packet.
        /// </summary>
        [Test]
        public async Task ManyRetiredPacketsGetOneAlertAndNoUnhandledPacketWarning()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                UUID root = RootOf(viewer);
                System.Collections.Concurrent.ConcurrentQueue<string> alerts = new System.Collections.Concurrent.ConcurrentQueue<string>();
                EventHandler<PacketReceivedEventArgs> onAlert = (s, e) => alerts.Enqueue(Utils.BytesToString(((AgentAlertMessagePacket)e.Packet).AlertData.Message));
                viewer.Client.Network.RegisterCallback(PacketType.AgentAlertMessage, onAlert);
                try
                {
                    for (int i = 0; i < 40; i++)
                    {
                        viewer.Client.Network.SendPacket(new FetchInventoryDescendentsPacket
                        {
                            AgentData = new FetchInventoryDescendentsPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                            InventoryData = new FetchInventoryDescendentsPacket.InventoryDataBlock { FolderID = root, OwnerID = account.Id, SortOrder = 0, FetchFolders = true, FetchItems = true },
                        });
                        viewer.Client.Network.SendPacket(new RemoveInventoryObjectsPacket
                        {
                            AgentData = new RemoveInventoryObjectsPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                            FolderData = new RemoveInventoryObjectsPacket.FolderDataBlock[0],
                            ItemData = new[] { new RemoveInventoryObjectsPacket.ItemDataBlock { ItemID = UUID.Random() } },
                        });
                    }
                    await Task.Delay(3000);

                    Assert.That(alerts.Count(a => a.Contains("HTTP inventory")), Is.EqualTo(1), "one alert for the circuit, not one per packet. " + World.Logs());
                    Assert.That(World.Logs(), Does.Not.Contain("unhandled packet FetchInventoryDescendents"));
                    Assert.That(World.Logs(), Does.Not.Contain("unhandled packet RemoveInventoryObjects"));
                }
                finally
                {
                    viewer.Client.Network.UnregisterCallback(PacketType.AgentAlertMessage, onAlert);
                }
            }
        }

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

        private static string FolderName(UUID folder)
        {
            return Convert.ToString(Scalar("SELECT folderName FROM inventoryfolders WHERE folderID = @f", ("@f", folder.ToString())));
        }

        private static string ItemName(UUID item)
        {
            return Convert.ToString(Scalar("SELECT inventoryName FROM inventoryitems WHERE inventoryID = @i", ("@i", item.ToString())));
        }

        private static void Execute(string sql, params (string Name, object Value)[] parameters)
        {
            Scalar(sql, parameters);
        }

        /// <summary>A folder and an item of the account, directly in the database.</summary>
        private static UUID SeedFolder(ViewerAccount owner, UUID parent, string name)
        {
            UUID folder = UUID.Random();
            Execute("INSERT INTO inventoryfolders (folderID, agentID, parentFolderID, folderName, type, version) VALUES (@f, @a, @p, @n, -1, 1)",
                ("@f", folder.ToString()), ("@a", owner.Id.ToString()), ("@p", parent.ToString()), ("@n", name));
            return folder;
        }

        private static UUID SeedItem(ViewerAccount owner, UUID folder, string name)
        {
            UUID item = UUID.Random();
            Execute("INSERT INTO inventoryitems (assetID, assetType, inventoryName, inventoryDescription, inventoryNextPermissions, inventoryCurrentPermissions, invType, creatorID, " +
                "inventoryBasePermissions, inventoryEveryOnePermissions, creationDate, inventoryID, avatarID, parentFolderID, inventoryGroupPermissions, flags) " +
                "VALUES (@asset, 7, @name, '', 2147483647, 2147483647, 7, @owner, 2147483647, 0, 1, @item, @owner, @folder, 0, 0)",
                ("@asset", UUID.Random().ToString()), ("@name", name), ("@owner", owner.Id.ToString()), ("@item", item.ToString()), ("@folder", folder.ToString()));
            return item;
        }

        /// <summary>
        /// The five UDP inventory writers retired after brief 19 (docs/inventory/udp-writers-migration.md): a viewer with its AIS setting off sends them for every change, and a region now
        /// changes nothing: no rename, no removal, no purge. The viewer is told once per circuit what to switch on, and the region's log holds no unhandled-packet warning for any of them.
        /// The same changes made through AISv3 (what the target viewers do with AIS on) work on the same data.
        /// </summary>
        [Test]
        public async Task TheFiveRetiredWritersChangeNothingAreAnsweredWithOneAlertAndTheSameChangesThroughAisWork()
        {
            ViewerAccount account = await World.CreateAccount();
            UUID root = new UUID(Convert.ToString(Scalar("SELECT folderID FROM inventoryfolders WHERE agentID = @a AND parentFolderID = '00000000-0000-0000-0000-000000000000'", ("@a", account.Id.ToString()))));
            UUID objects = FolderOfType(account, FolderType.Object);
            UUID trash = FolderOfType(account, FolderType.Trash);
            UUID folder = SeedFolder(account, objects, "Before");
            UUID item = SeedItem(account, objects, "Before");
            UUID removeMe = SeedItem(account, objects, "Remove me");
            UUID doomedFolder = SeedFolder(account, objects, "Doomed");
            UUID inTrash = SeedItem(account, trash, "In the trash");

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                System.Collections.Concurrent.ConcurrentQueue<string> alerts = new System.Collections.Concurrent.ConcurrentQueue<string>();
                EventHandler<PacketReceivedEventArgs> onAlert = (s, e) => alerts.Enqueue(Utils.BytesToString(((AgentAlertMessagePacket)e.Packet).AlertData.Message));
                viewer.Client.Network.RegisterCallback(PacketType.AgentAlertMessage, onAlert);
                try
                {
                    UUID agent = viewer.Client.Self.AgentID;
                    UUID session = viewer.Client.Self.SessionID;
                    for (int i = 0; i < 20; i++)
                    {
                        viewer.Client.Network.SendPacket(new UpdateInventoryFolderPacket
                        {
                            AgentData = new UpdateInventoryFolderPacket.AgentDataBlock { AgentID = agent, SessionID = session },
                            FolderData = new[] { new UpdateInventoryFolderPacket.FolderDataBlock { FolderID = folder, ParentID = objects, Type = -1, Name = Utils.StringToBytes("After") } },
                        });
                        viewer.Client.Network.SendPacket(new UpdateInventoryItemPacket
                        {
                            AgentData = new UpdateInventoryItemPacket.AgentDataBlock { AgentID = agent, SessionID = session, TransactionID = UUID.Zero },
                            InventoryData = new[]
                            {
                                new UpdateInventoryItemPacket.InventoryDataBlock
                                {
                                    ItemID = item, FolderID = objects, CreatorID = account.Id, OwnerID = account.Id, GroupID = UUID.Zero, BaseMask = 0x7FFFFFFF, OwnerMask = 0x7FFFFFFF,
                                    GroupMask = 0, EveryoneMask = 0, NextOwnerMask = 0x7FFFFFFF, GroupOwned = false, TransactionID = UUID.Zero, Type = 7, InvType = 7, Flags = 0,
                                    SaleType = 0, SalePrice = 0, Name = Utils.StringToBytes("After"), Description = Utils.StringToBytes(""), CreationDate = 1, CRC = 0,
                                },
                            },
                        });
                        viewer.Client.Network.SendPacket(new RemoveInventoryItemPacket
                        {
                            AgentData = new RemoveInventoryItemPacket.AgentDataBlock { AgentID = agent, SessionID = session },
                            InventoryData = new[] { new RemoveInventoryItemPacket.InventoryDataBlock { ItemID = removeMe } },
                        });
                        viewer.Client.Network.SendPacket(new RemoveInventoryFolderPacket
                        {
                            AgentData = new RemoveInventoryFolderPacket.AgentDataBlock { AgentID = agent, SessionID = session },
                            FolderData = new[] { new RemoveInventoryFolderPacket.FolderDataBlock { FolderID = doomedFolder } },
                        });
                        viewer.Client.Network.SendPacket(new PurgeInventoryDescendentsPacket
                        {
                            AgentData = new PurgeInventoryDescendentsPacket.AgentDataBlock { AgentID = agent, SessionID = session },
                            InventoryData = new PurgeInventoryDescendentsPacket.InventoryDataBlock { FolderID = trash },
                        });
                    }
                    await Task.Delay(3000);

                    Assert.That(FolderName(folder), Is.EqualTo("Before"), "a folder update changed nothing. " + World.Logs());
                    Assert.That(ItemName(item), Is.EqualTo("Before"), "an item update changed nothing");
                    Assert.That(ItemName(removeMe), Is.EqualTo("Remove me"), "an item remove removed nothing");
                    Assert.That(FolderName(doomedFolder), Is.EqualTo("Doomed"), "a folder remove removed nothing");
                    Assert.That(ItemName(inTrash), Is.EqualTo("In the trash"), "a purge of the trash purged nothing");
                    Assert.That(alerts.Count(a => a.Contains("HTTP inventory")), Is.EqualTo(1), "one alert for the circuit, not one per packet");
                    foreach (string type in new[] { "UpdateInventoryItem", "UpdateInventoryFolder", "RemoveInventoryItem", "RemoveInventoryFolder", "PurgeInventoryDescendents" })
                        Assert.That(World.Logs(), Does.Not.Contain("unhandled packet " + type), type);

                    // What the target viewers do with AIS on: the same five changes, through the capability, take effect.
                    Uri ais = await viewer.Capability("InventoryAPIv3");
                    string url = ais.ToString().TrimEnd('/');
                    Assert.That((await ViewerSession.SendLlsd(new System.Net.Http.HttpMethod("PATCH"), new Uri(url + "/category/" + folder), new OSDMap { ["name"] = OSD.FromString("After") })).Status, Is.EqualTo(HttpStatusCode.OK));
                    Assert.That((await ViewerSession.SendLlsd(new System.Net.Http.HttpMethod("PATCH"), new Uri(url + "/item/" + item), new OSDMap { ["name"] = OSD.FromString("After") })).Status, Is.EqualTo(HttpStatusCode.OK));
                    Assert.That((await ViewerSession.SendLlsd(new System.Net.Http.HttpMethod("DELETE"), new Uri(url + "/item/" + removeMe))).Status, Is.EqualTo(HttpStatusCode.OK));
                    Assert.That((await ViewerSession.SendLlsd(new System.Net.Http.HttpMethod("DELETE"), new Uri(url + "/category/" + doomedFolder))).Status, Is.EqualTo(HttpStatusCode.OK));
                    Assert.That((await ViewerSession.SendLlsd(new System.Net.Http.HttpMethod("DELETE"), new Uri(url + "/category/" + trash + "/children"))).Status, Is.EqualTo(HttpStatusCode.OK));

                    Assert.That(FolderName(folder), Is.EqualTo("After"));
                    Assert.That(ItemName(item), Is.EqualTo("After"));
                    Assert.That(ItemName(removeMe), Is.Empty, "the item is gone");
                    Assert.That(FolderName(doomedFolder), Is.Empty, "the folder is gone");
                    Assert.That(ItemName(inTrash), Is.Empty, "the trash is empty");
                    Assert.That(FolderName(trash), Is.Not.Empty, "and the trash itself stays");
                    Assert.That(FolderName(root), Is.Not.Empty);
                }
                finally
                {
                    viewer.Client.Network.UnregisterCallback(PacketType.AgentAlertMessage, onAlert);
                }
            }
        }

        [Test]
        public async Task AUdpInventoryFetchIsNotAnsweredAndTheFetchCapabilityIs()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                UUID root = RootOf(viewer);
                int replies = 0;
                EventHandler<PacketReceivedEventArgs> onReply = (s, e) => Interlocked.Increment(ref replies);
                viewer.Client.Network.RegisterCallback(PacketType.InventoryDescendents, onReply);
                viewer.Client.Network.RegisterCallback(PacketType.FetchInventoryReply, onReply);
                try
                {
                    viewer.Client.Network.SendPacket(new FetchInventoryDescendentsPacket
                    {
                        AgentData = new FetchInventoryDescendentsPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                        InventoryData = new FetchInventoryDescendentsPacket.InventoryDataBlock { FolderID = root, OwnerID = account.Id, SortOrder = 0, FetchFolders = true, FetchItems = true },
                    });
                    viewer.Client.Network.SendPacket(new FetchInventoryPacket
                    {
                        AgentData = new FetchInventoryPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                        InventoryData = new[] { new FetchInventoryPacket.InventoryDataBlock { OwnerID = account.Id, ItemID = root } },
                    });
                    await Task.Delay(2500);
                    Assert.That(replies, Is.EqualTo(0), "a retired UDP inventory fetch was answered. " + World.Logs());
                }
                finally
                {
                    viewer.Client.Network.UnregisterCallback(PacketType.InventoryDescendents, onReply);
                    viewer.Client.Network.UnregisterCallback(PacketType.FetchInventoryReply, onReply);
                }

                OSDMap folder = new OSDMap
                {
                    ["folder_id"] = OSD.FromUUID(root),
                    ["owner_id"] = OSD.FromUUID(account.Id),
                    ["fetch_folders"] = OSD.FromBoolean(true),
                    ["fetch_items"] = OSD.FromBoolean(true),
                    ["sort_order"] = OSD.FromInteger(0),
                };
                LlsdResponse response = await viewer.PostCapability("FetchInventoryDescendents2", new OSDMap { ["folders"] = new OSDArray { folder } });
                Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
                Assert.That(((OSDMap)response.Body).ContainsKey("folders"), Is.True, response.Raw);
            }
        }
    }
}
