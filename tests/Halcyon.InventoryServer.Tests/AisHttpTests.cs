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
using System.Text;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using Halcyon.Data;
using Halcyon.Framework;

namespace Halcyon.InventoryServer.Tests
{
    /// <summary>
    /// AISv3 over real sockets: the routes, every method the viewers use (COPY included), LLSD in and out, the capability
    /// as the only key, and 503 when the store cannot be read.
    /// </summary>
    [TestFixture]
    public class AisHttpTests
    {
        private const string Token = "ais-test-token";

        private MemoryInventoryStorage m_store;
        private InventoryServer m_server;
        private HttpClient m_viewer;
        private HttpClient m_internal;
        private readonly UUID m_agent = UUID.Random();
        private readonly UUID m_session = UUID.Random();
        private InventoryFolderBase m_root, m_objects;
        private InventoryFolderImpl m_library;
        private InventoryFolderImpl m_libFolder;

        [SetUp]
        public void Start()
        {
            m_store = new MemoryInventoryStorage();
            m_root = new InventoryFolderBase(UUID.Random(), "My Inventory", m_agent, (short)FolderType.Root, UUID.Zero, 1);
            m_objects = new InventoryFolderBase(UUID.Random(), "Objects", m_agent, (short)FolderType.Object, m_root.ID, 1);
            m_store.Seed(m_root);
            m_store.Seed(m_objects);

            m_library = new InventoryFolderImpl { ID = UUID.Random(), Name = "Library", Owner = UUID.Random(), Type = (short)FolderType.Root, Version = 1 };
            m_libFolder = m_library.CreateChildFolder(UUID.Random(), "Things", unchecked((ushort)FolderType.None));

            InventoryServerSettings settings = new InventoryServerSettings
            {
                ListenAddress = "127.0.0.1", ViewerPort = 0, InternalPort = 0, Token = Token, InventoryConnectionString = "unused",
            };
            m_server = new InventoryServer(settings, new CheckedInventoryStorage(m_store), m_library);
            m_server.Start();
            m_viewer = new HttpClient { BaseAddress = new Uri(m_server.ViewerAddresses.First()), Timeout = TimeSpan.FromSeconds(30) };
            m_internal = new HttpClient { BaseAddress = new Uri(m_server.InternalAddresses.First()), Timeout = TimeSpan.FromSeconds(30) };
        }

        [TearDown]
        public void Stop()
        {
            m_viewer.Dispose();
            m_internal.Dispose();
            m_server.Dispose();
        }

        private async Task<UUID> Cap()
        {
            UUID cap = UUID.Random();
            using (HttpResponseMessage response = await m_internal.GetAsync("/CAPS/INV/ADDCAP/" + Token + "/" + cap + "/" + m_agent + "/" + m_session))
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            return cap;
        }

        private async Task<(HttpStatusCode status, OSDMap body, string type)> Send(string method, string path, OSD body = null, string destination = null)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(method), path))
            {
                if (body != null)
                    request.Content = new StringContent(OSDParser.SerializeLLSDXmlString(body), Encoding.UTF8, "application/llsd+xml");
                if (destination != null)
                    request.Headers.TryAddWithoutValidation("Destination", destination);
                using (HttpResponseMessage response = await m_viewer.SendAsync(request))
                {
                    byte[] bytes = await response.Content.ReadAsByteArrayAsync();
                    OSDMap map = bytes.Length > 0 ? OSDParser.DeserializeLLSDXml(bytes) as OSDMap : null;
                    return (response.StatusCode, map, response.Content.Headers.ContentType?.MediaType);
                }
            }
        }

        [Test]
        public async Task CreateRenameFetchAndRemoveAFolderOverHttp()
        {
            UUID cap = await Cap();
            string ais = "/CAPS/INV/" + cap + "/InventoryAPIv3";

            OSDMap create = new OSDMap { ["categories"] = new OSDArray { new OSDMap { ["name"] = OSD.FromString("New Folder"), ["type_default"] = OSD.FromInteger(-1) } } };
            var created = await Send("POST", ais + "/category/" + m_objects.ID + "?tid=" + UUID.Random(), create);
            Assert.That(created.status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(created.type, Is.EqualTo("application/llsd+xml"));
            UUID folder = ((OSDArray)created.body["_created_categories"])[0].AsUUID();

            var renamed = await Send("PATCH", ais + "/category/" + folder, new OSDMap { ["name"] = OSD.FromString("Renamed") });
            Assert.That(renamed.status, Is.EqualTo(HttpStatusCode.OK));

            var fetched = await Send("GET", ais + "/category/" + m_objects.ID + "/children?depth=1");
            Assert.That(fetched.status, Is.EqualTo(HttpStatusCode.OK));
            OSDMap embedded = (OSDMap)((OSDMap)fetched.body["_embedded"])["categories"];
            Assert.That(((OSDMap)embedded[folder.ToString()])["name"].AsString(), Is.EqualTo("Renamed"));

            Assert.That((await Send("DELETE", ais + "/category/" + folder)).status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Send("DELETE", ais + "/category/" + folder)).status, Is.EqualTo(HttpStatusCode.Gone));
        }

        [Test]
        public async Task TheLibraryCopyUsesTheCopyMethodAndTheDestinationHeader()
        {
            UUID cap = await Cap();
            var copied = await Send("COPY", "/CAPS/INV/" + cap + "/LibraryAPIv3/category/" + m_libFolder.ID + "?tid=" + UUID.Random(), destination: m_objects.ID.ToString());
            Assert.That(copied.status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(copied.body["parent_id"].AsUUID(), Is.EqualTo(m_objects.ID));
            Assert.That(m_store.FoldersIn(m_objects.ID).Single().Name, Is.EqualTo("Things"));
        }

        [Test]
        public async Task TheInventoryCapabilityAnswersALibraryFolderForTheRequestShapesFirestormSends()
        {
            // The viewer asks InventoryAPIv3 for library folders (its owner test names Second Life's library owner): the URLs are
            // category/<id>/children?depth=<n> and ...?depth=<n>&children=<id>,<id> (FetchCategorySubset), and item/<id>.
            InventoryFolderImpl sub = m_libFolder.CreateChildFolder(UUID.Random(), "Sub", unchecked((ushort)FolderType.None));
            InventoryItemBase thing = new InventoryItemBase(UUID.Random(), m_library.Owner)
            {
                Name = "thing", Description = "", AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, Folder = m_libFolder.ID,
                CreatorId = m_library.Owner.ToString(), AssetID = UUID.Random(), BasePermissions = 0x7FFFFFFF, CurrentPermissions = 0x7FFFFFFF,
                NextPermissions = 0x7FFFFFFF, EveryOnePermissions = 0,
            };
            m_libFolder.Items.Add(thing);

            UUID cap = await Cap();
            string ais = "/CAPS/INV/" + cap + "/InventoryAPIv3";

            var plain = await Send("GET", ais + "/category/" + m_libFolder.ID + "/children?depth=0");
            Assert.That(plain.status, Is.EqualTo(HttpStatusCode.OK));
            OSDMap embedded = (OSDMap)plain.body["_embedded"];
            Assert.That(((OSDMap)embedded["items"]).ContainsKey(thing.ID.ToString()), Is.True);
            Assert.That(((OSDMap)embedded["categories"]).ContainsKey(sub.ID.ToString()), Is.True);

            var recursive = await Send("GET", ais + "/category/" + m_library.ID + "/children?depth=50");
            Assert.That(recursive.status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(recursive.body["category_id"].AsUUID(), Is.EqualTo(m_library.ID));

            var subset = await Send("GET", ais + "/category/" + m_libFolder.ID + "/children?depth=0&children=" + sub.ID + "," + UUID.Random());
            Assert.That(subset.status, Is.EqualTo(HttpStatusCode.OK));
            OSDMap picked = (OSDMap)subset.body["_embedded"];
            Assert.That(((OSDMap)picked["categories"]).Count, Is.EqualTo(1));
            Assert.That(((OSDMap)picked["items"]).Count, Is.EqualTo(0), "only the children named");

            var item = await Send("GET", ais + "/item/" + thing.ID);
            Assert.That(item.status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(item.body["name"].AsString(), Is.EqualTo("thing"));

            Assert.That((await Send("DELETE", ais + "/category/" + m_libFolder.ID)).status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await Send("PATCH", ais + "/item/" + thing.ID, new OSDMap { ["name"] = OSD.FromString("x") })).status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await Send("GET", ais + "/category/" + UUID.Random() + "/children?depth=0")).status, Is.EqualTo(HttpStatusCode.NotFound));
        }

        [Test]
        public async Task AnUnknownCapabilityIs404AndNothingChanges()
        {
            var answer = await Send("DELETE", "/CAPS/INV/" + UUID.Random() + "/InventoryAPIv3/category/" + m_objects.ID);
            Assert.That(answer.status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(m_store.HasFolder(m_objects.ID), Is.True);
        }

        [Test]
        public async Task AStoreThatCannotBeReadIs503()
        {
            UUID cap = await Cap();
            m_store.FailReads = true;
            var answer = await Send("GET", "/CAPS/INV/" + cap + "/InventoryAPIv3/category/root/children?depth=50");
            Assert.That(answer.status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        }

        [Test]
        public async Task ABodyThatIsNotLlsdIs400()
        {
            UUID cap = await Cap();
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/CAPS/INV/" + cap + "/InventoryAPIv3/category/" + m_objects.ID))
            {
                request.Content = new StringContent("<llsd><map><key>categories", Encoding.UTF8, "application/llsd+xml");
                using (HttpResponseMessage response = await m_viewer.SendAsync(request))
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            }
        }
    }
}
