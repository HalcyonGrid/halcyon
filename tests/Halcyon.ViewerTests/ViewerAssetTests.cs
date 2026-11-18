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
