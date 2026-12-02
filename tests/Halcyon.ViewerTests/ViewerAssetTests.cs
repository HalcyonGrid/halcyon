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
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;
using Halcyon.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// <c>ViewerAsset</c>, the capability modern viewers fetch every asset by ID through (ADR 0022, ADR 0027 point 8). The
    /// simulator only registers it, as the same Aperture URL as GetTexture and GetMesh (brief 14 item 6); Aperture serves
    /// it. These tests are the round trip the Aperture tests cannot make: the region's RegisterCaps, the seed
    /// capability, the URL a viewer builds from it, and the bytes that come back.
    /// </summary>
    [TestFixture]
    public class ViewerAssetTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        // Not a real mesh, and Aperture never looks inside one: it checks the asset's type against the parameter.
        private static readonly byte[] MeshBytes = Enumerable.Range(0, 300).Select(i => (byte)(i * 7 + 3)).ToArray();
        private static readonly byte[] AnimationBytes = Enumerable.Range(0, 200).Select(i => (byte)(i * 11 + 5)).ToArray();

        [Test]
        public async Task TheSeedOffersViewerAssetAsTheSameUrlAsGetTextureAndGetMesh()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Uri viewerAsset = await viewer.Capability("ViewerAsset");
                Uri getTexture = await viewer.Capability("GetTexture");
                Uri getMesh = await viewer.Capability("GetMesh");

                Assert.That(viewerAsset, Is.Not.Null, "The region did not offer ViewerAsset. " + World.Logs());
                Assert.That(viewerAsset, Is.EqualTo(getTexture), "One capability ID, so one bandwidth limit and one pause.");
                Assert.That(viewerAsset, Is.EqualTo(getMesh));
                // Aperture's route (docs/aperture/api.md), not a path on the simulator.
                Assert.That(viewerAsset.AbsolutePath, Does.StartWith("/CAPS/HTT/"));
                Assert.That(viewerAsset.Port, Is.Not.EqualTo(World.SimulatorPort), "ViewerAsset must be served by Aperture, not by the simulator.");
            }
        }

        [Test]
        public async Task ATextureAMeshAndAnAnimationAreFetchedThroughViewerAsset()
        {
            AssetBase texture = World.AddTexture();
            AssetBase mesh = World.AddAsset(AssetType.Mesh, MeshBytes, "viewer test mesh");
            AssetBase animation = World.AddAsset(AssetType.Animation, AnimationBytes, "viewer test animation");
            AssetBase notecard = World.AddAsset(AssetType.Notecard, new byte[] { 1, 2, 3 }, "viewer test notecard");

            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                string cap = (await viewer.Capability("ViewerAsset")).ToString().TrimEnd('/');

                using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
                {
                    // What Firestorm and Linden Lab's viewer send: the capability, "/?{asset type name}_id=" and the ID.
                    using (HttpResponseMessage response = await http.GetAsync(cap + "/?texture_id=" + texture.FullID))
                    {
                        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), World.Logs());
                        Assert.That(response.Content.Headers.ContentType.MediaType, Is.EqualTo("image/x-j2c"));
                        Assert.That(await response.Content.ReadAsByteArrayAsync(), Is.EqualTo(texture.Data));
                    }

                    // A discard level is a ranged request for the first bytes.
                    HttpRequestMessage ranged = new HttpRequestMessage(HttpMethod.Get, cap + "/?texture_id=" + texture.FullID);
                    ranged.Headers.TryAddWithoutValidation("Range", "bytes=0-99");
                    using (HttpResponseMessage part = await http.SendAsync(ranged))
                    {
                        Assert.That(part.StatusCode, Is.EqualTo(HttpStatusCode.PartialContent));
                        Assert.That(await part.Content.ReadAsByteArrayAsync(), Is.EqualTo(texture.Data.Take(100).ToArray()));
                    }

                    using (HttpResponseMessage response = await http.GetAsync(cap + "/?mesh_id=" + mesh.FullID))
                    {
                        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), World.Logs());
                        Assert.That(response.Content.Headers.ContentType.MediaType, Is.EqualTo("application/vnd.ll.mesh"));
                        Assert.That(await response.Content.ReadAsByteArrayAsync(), Is.EqualTo(MeshBytes));
                    }

                    // Cool VL Viewer sends no slash before the query.
                    using (HttpResponseMessage response = await http.GetAsync(cap + "?mesh_id=" + mesh.FullID))
                        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));

                    using (HttpResponseMessage response = await http.GetAsync(cap + "/?animatn_id=" + animation.FullID))
                    {
                        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), World.Logs());
                        Assert.That(await response.Content.ReadAsByteArrayAsync(), Is.EqualTo(AnimationBytes));
                    }

                    // Unknown IDs are 404; so is a notecard, which needs an inventory permission check Aperture cannot make.
                    using (HttpResponseMessage response = await http.GetAsync(cap + "/?texture_id=" + UUID.Random()))
                        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
                    using (HttpResponseMessage response = await http.GetAsync(cap + "/?notecard_id=" + notecard.FullID))
                        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
                    // The parameter names the kind: a mesh asked for as a texture is not served.
                    using (HttpResponseMessage response = await http.GetAsync(cap + "/?texture_id=" + mesh.FullID))
                        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
                }
            }
        }

        /// <summary>
        /// The UDP transfer of an asset by ID is retired (docs/legacy-viewer-paths.md item 2): the viewers that still have it use it only when the region offers no
        /// <c>ViewerAsset</c>. A viewer that sends one is told the asset is missing (TransferInfo status -2, the viewer's "missing from database"), also for an asset the
        /// region holds, and the same asset is served through <c>ViewerAsset</c>, the path a target viewer takes.
        /// </summary>
        [Test]
        public async Task AnAssetByIdIsNotSentOverUdpAndIsServedThroughViewerAsset()
        {
            AssetBase animation = World.AddAsset(AssetType.Animation, AnimationBytes, "udp transfer test animation");

            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                // The viewer has read its capabilities (it has ViewerAsset), so it is told no; before that the region serves it (the next test).
                Assert.That(await viewer.Capability("ViewerAsset"), Is.Not.Null);

                UUID transfer = UUID.Random();
                TaskCompletionSource<int> status = new TaskCompletionSource<int>();
                int dataPackets = 0;
                EventHandler<PacketReceivedEventArgs> onInfo = (s, e) =>
                {
                    TransferInfoPacket info = (TransferInfoPacket)e.Packet;
                    if (info.TransferInfo.TransferID == transfer)
                        status.TrySetResult(info.TransferInfo.Status);
                };
                EventHandler<PacketReceivedEventArgs> onData = (s, e) =>
                {
                    if (((TransferPacketPacket)e.Packet).TransferData.TransferID == transfer)
                        System.Threading.Interlocked.Increment(ref dataPackets);
                };
                viewer.Client.Network.RegisterCallback(PacketType.TransferInfo, onInfo);
                viewer.Client.Network.RegisterCallback(PacketType.TransferPacket, onData);
                try
                {
                    byte[] parameters = new byte[20];
                    animation.FullID.ToBytes(parameters, 0);
                    Utils.IntToBytes((int)AssetType.Animation).CopyTo(parameters, 16);
                    viewer.Client.Network.SendPacket(new TransferRequestPacket
                    {
                        TransferInfo = new TransferRequestPacket.TransferInfoBlock
                        {
                            TransferID = transfer, ChannelType = 2, SourceType = (int)SourceType.Asset, Priority = 101f, Params = parameters,
                        },
                    });

                    Task done = await Task.WhenAny(status.Task, Task.Delay(10000));
                    Assert.That(done, Is.SameAs(status.Task), "the region answered an asset transfer with nothing. " + World.Logs());
                    Assert.That(status.Task.Result, Is.EqualTo(-2), "the retired transfer is answered with the missing-asset error");
                    await Task.Delay(500);
                    Assert.That(dataPackets, Is.EqualTo(0), "no data may follow the error");
                }
                finally
                {
                    viewer.Client.Network.UnregisterCallback(PacketType.TransferInfo, onInfo);
                    viewer.Client.Network.UnregisterCallback(PacketType.TransferPacket, onData);
                }

                string cap = (await viewer.Capability("ViewerAsset")).ToString().TrimEnd('/');
                using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
                    Assert.That(await http.GetByteArrayAsync(cap + "/?animatn_id=" + animation.FullID), Is.EqualTo(AnimationBytes));
            }
        }

        /// <summary>What a UDP asset transfer got: the TransferInfo status (null when none came in time) and the data that followed, in packet order.</summary>
        private static async Task<(int? Status, byte[] Data)> RequestAssetByIdOverUdp(ViewerSession viewer, AssetBase asset)
        {
            UUID transfer = UUID.Random();
            TaskCompletionSource<int> status = new TaskCompletionSource<int>();
            System.Collections.Concurrent.ConcurrentDictionary<int, byte[]> packets = new System.Collections.Concurrent.ConcurrentDictionary<int, byte[]>();
            TaskCompletionSource<bool> last = new TaskCompletionSource<bool>();
            EventHandler<PacketReceivedEventArgs> onInfo = (s, e) =>
            {
                TransferInfoPacket info = (TransferInfoPacket)e.Packet;
                if (info.TransferInfo.TransferID == transfer)
                    status.TrySetResult(info.TransferInfo.Status);
            };
            EventHandler<PacketReceivedEventArgs> onData = (s, e) =>
            {
                TransferPacketPacket data = (TransferPacketPacket)e.Packet;
                if (data.TransferData.TransferID != transfer)
                    return;
                packets[data.TransferData.Packet] = data.TransferData.Data;
                if (data.TransferData.Status == 1)
                    last.TrySetResult(true);
            };
            viewer.Client.Network.RegisterCallback(PacketType.TransferInfo, onInfo);
            viewer.Client.Network.RegisterCallback(PacketType.TransferPacket, onData);
            try
            {
                byte[] parameters = new byte[20];
                asset.FullID.ToBytes(parameters, 0);
                Utils.IntToBytes((int)asset.Type).CopyTo(parameters, 16);
                viewer.Client.Network.SendPacket(new TransferRequestPacket
                {
                    TransferInfo = new TransferRequestPacket.TransferInfoBlock
                    {
                        TransferID = transfer, ChannelType = 2, SourceType = (int)SourceType.Asset, Priority = 101f, Params = parameters,
                    },
                });

                Task done = await Task.WhenAny(status.Task, Task.Delay(10000));
                if (done != status.Task)
                    return (null, null);
                if (status.Task.Result == 0)
                    await Task.WhenAny(last.Task, Task.Delay(10000));
                else
                    await Task.Delay(500);
                System.Collections.Generic.List<byte> bytes = new System.Collections.Generic.List<byte>();
                foreach (int number in packets.Keys.OrderBy(k => k))
                    bytes.AddRange(packets[number]);
                return (status.Task.Result, bytes.ToArray());
            }
            finally
            {
                viewer.Client.Network.UnregisterCallback(PacketType.TransferInfo, onInfo);
                viewer.Client.Network.UnregisterCallback(PacketType.TransferPacket, onData);
            }
        }

        /// <summary>
        /// A viewer that asks for an asset by ID over UDP before it has read its capabilities (Cool VL Viewer does, on a grid that looks like OpenSim) is told the asset is missing, as is one
        /// that has read them: Halcyon does not work around it (owner decision, docs/legacy-viewer-paths.md). The client here is given a seed address that goes nowhere, so the region sees
        /// an agent that has not read its capabilities, until the test reads them.
        /// </summary>
        [Test]
        public async Task AnAssetByIdOverUdpIsRefusedToAnAgentThatHasNotFetchedItsSeedAndToOneThatHas()
        {
            AssetBase animation = World.AddAsset(AssetType.Animation, AnimationBytes, "udp before the seed test animation");

            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account, seedCapabilityForClient: "http://127.0.0.1:1/seed"))
            {
                (int? status, byte[] data) = await RequestAssetByIdOverUdp(viewer, animation);
                Assert.That(status, Is.EqualTo(-2), "an agent that has not read its capabilities is told the asset is missing. " + World.Logs());
                Assert.That(data, Is.Empty);

                // The viewer now reads its capabilities: it has ViewerAsset, so it is told no, as before.
                Assert.That(await viewer.Capability("ViewerAsset"), Is.Not.Null);
                (int? after, byte[] afterData) = await RequestAssetByIdOverUdp(viewer, animation);
                Assert.That(after, Is.EqualTo(-2), "an agent that has its capabilities and ViewerAsset is not served over UDP");
                Assert.That(afterData, Is.Empty);
            }
        }

        /// <summary>
        /// Aperture is mandatory (owner decision, 2026-11-22): a region whose Aperture does not answer refuses an arriving agent with a fixed reason instead of letting it in to a world it cannot load
        /// anything of. The extra region here is pointed at a port nothing listens on; the shared world's own region, whose Aperture runs, is untouched. The user server then does what it always does
        /// with a start region that refuses: it places the viewer in a default region, here the shared one (the reason itself reaches a viewer only when every region it tries refuses, which this world
        /// cannot arrange without stopping the shared Aperture; <c>CapabilitiesRefusalTests</c> covers the reason up to the region's answer).
        /// </summary>
        [Test]
        public async Task ARegionWhoseApertureDoesNotAnswerRefusesTheLoginWithAFixedReasonAndTheViewerIsNotPlacedInIt()
        {
            int deadAperturePort = ChildProcess.FreeTcpPort();
            int x = TestGrid.UniqueRegionXBlock(3) + 1;
            string name = "No Aperture " + x;
            ChildProcess region = await World.StartRegion(name, x, config => config.Configs["Startup"].Set("aperture_server_port", deadAperturePort));

            // A returning account: a first login ignores the start location (ViewerWorld.CreateReturningAccount).
            ViewerAccount account = await World.CreateReturningAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account, "uri:" + name + "&128&128&30"))
            {
                Assert.That(viewer.Client.Network.CurrentSim.Name, Is.Not.EqualTo(name), "the viewer is not placed in a region that cannot give it assets");
                Assert.That(await viewer.Capability("ViewerAsset"), Is.Not.Null, "the region it is in offers ViewerAsset");
            }

            Assert.That(region.Output(), Does.Contain("refusing incoming root agent").And.Contain("This grid's asset service is unavailable. Please try again later."), "the region refused with the fixed reason");
        }

        [Test]
        public async Task GetTextureAndGetMeshStillServeThroughTheSameUrl()
        {
            AssetBase texture = World.AddTexture();
            AssetBase mesh = World.AddAsset(AssetType.Mesh, MeshBytes, "viewer test mesh");

            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                string getTexture = (await viewer.Capability("GetTexture")).ToString().TrimEnd('/');
                string getMesh = (await viewer.Capability("GetMesh")).ToString().TrimEnd('/');

                using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
                {
                    Assert.That(await http.GetByteArrayAsync(getTexture + "/?texture_id=" + texture.FullID), Is.EqualTo(texture.Data));
                    Assert.That(await http.GetByteArrayAsync(getMesh + "/?mesh_id=" + mesh.FullID), Is.EqualTo(MeshBytes));
                }
            }
        }
    }
}
