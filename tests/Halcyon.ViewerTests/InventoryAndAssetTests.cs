/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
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
using System.Net.Http;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using OpenSim.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>Inventory and assets as a viewer reaches them: capabilities.</summary>
    [TestFixture]
    public class InventoryAndAssetTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        [Test]
        public async Task TheInventoryRootIsFetchedThroughFetchInventoryDescendents2()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                // The root folder is in the login response: inventory-root is an array of structs with a folder_id.
                Hashtable root = (Hashtable)((ArrayList)viewer.LoginResponse["inventory-root"])[0];
                string rootId = (string)root["folder_id"];

                OSDMap folder = new OSDMap
                {
                    ["folder_id"] = OSD.FromUUID(new UUID(rootId)),
                    ["owner_id"] = OSD.FromUUID(account.Id),
                    ["fetch_folders"] = OSD.FromBoolean(true),
                    ["fetch_items"] = OSD.FromBoolean(true),
                    ["sort_order"] = OSD.FromInteger(0),
                };
                LlsdResponse response = await viewer.PostCapability("FetchInventoryDescendents2", new OSDMap { ["folders"] = new OSDArray { folder } });

                Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
                Assert.That(response.Body, Is.InstanceOf<OSDMap>(), "Not an LLSD map: " + response.Raw);
                OSDMap reply = (OSDMap)response.Body;
                Assert.That(reply.ContainsKey("folders"), Is.True, response.Raw);
                OSDMap root0 = (OSDMap)((OSDArray)reply["folders"])[0];
                Assert.That(root0["folder_id"].AsUUID(), Is.EqualTo(new UUID(rootId)));

                string[] names = ((OSDArray)root0["categories"]).Select(c => ((OSDMap)c)["name"].AsString()).ToArray();
                Assert.That(names, Is.SupersetOf(new[] { "Animations", "Body Parts", "Clothing", "Notecards", "Objects", "Textures", "Trash" }), response.Raw);
            }
        }

        [Test]
        public async Task ATextureIsDownloadedThroughGetTextureWholeAndByRange()
        {
            AssetBase texture = World.AddTexture();
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                // With Aperture on, GetTexture is Aperture's URL (AssetCapsModule): the viewer adds /?texture_id=.
                Uri getTexture = await viewer.Capability("GetTexture");
                Assert.That(getTexture, Is.Not.Null, "The region did not offer GetTexture.");

                using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
                {
                    string url = getTexture.ToString().TrimEnd('/') + "/?texture_id=" + texture.FullID;

                    using (HttpResponseMessage whole = await http.GetAsync(url))
                    {
                        Assert.That(whole.StatusCode, Is.EqualTo(HttpStatusCode.OK), World.Logs());
                        Assert.That(whole.Content.Headers.ContentType.MediaType, Is.EqualTo("image/x-j2c"));
                        Assert.That(await whole.Content.ReadAsByteArrayAsync(), Is.EqualTo(texture.Data));
                    }

                    // What a viewer does for a discard level: the first bytes only.
                    HttpRequestMessage ranged = new HttpRequestMessage(HttpMethod.Get, url);
                    ranged.Headers.TryAddWithoutValidation("Range", "bytes=0-99");
                    using (HttpResponseMessage part = await http.SendAsync(ranged))
                    {
                        Assert.That(part.StatusCode, Is.EqualTo(HttpStatusCode.PartialContent));
                        Assert.That(await part.Content.ReadAsByteArrayAsync(), Is.EqualTo(texture.Data.Take(100).ToArray()));
                    }

                    using (HttpResponseMessage missing = await http.GetAsync(getTexture.ToString().TrimEnd('/') + "/?texture_id=" + UUID.Random()))
                        Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
                }
            }
        }
    }
}
