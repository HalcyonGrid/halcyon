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
