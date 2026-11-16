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
using NSubstitute;
using NUnit.Framework;
using OpenSim.Data;
using OpenSim.Framework;

namespace Halcyon.InventoryServer.Tests
{
    /// <summary>
    /// The service in-process on two free ports, over a substitute for the checked storage: which port answers what, the
    /// control protocol, the life of a capability, and the moved fetch capabilities' wire format.
    /// </summary>
    [TestFixture]
    public class HttpTests
    {
        private const string Token = "inventory-test-token";

        private DateTime m_now;
        private ICheckedInventoryStorage m_storage;
        private InventoryServer m_server;
        private HttpClient m_viewer;
        private HttpClient m_internal;

        private readonly UUID m_agent = UUID.Random();
        private readonly UUID m_session = UUID.Random();
        private InventoryFolderBase m_root;

        [SetUp]
        public void Start()
        {
            m_now = DateTime.UtcNow;
            m_root = new InventoryFolderBase(UUID.Random(), "My Inventory", m_agent, 8, UUID.Zero, 7);
            m_root.Items.Add(new InventoryItemBase(UUID.Random(), m_agent)
            {
                Name = "note", Description = "", AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard,
                Folder = m_root.ID, CreatorId = m_agent.ToString(), AssetID = UUID.Random(),
            });
            m_root.SubFolders.Add(new InventorySubFolderBase { ID = UUID.Random(), Name = "Objects", Owner = m_agent, Type = 6 });

            m_storage = Substitute.For<ICheckedInventoryStorage>();
            m_storage.FindFolderForType(m_agent, (AssetType)FolderType.Root).Returns(m_root);
            m_storage.GetFolder(m_agent, m_root.ID).Returns(m_root);

            InventoryServerSettings settings = new InventoryServerSettings
            {
                ListenAddress = "127.0.0.1", ViewerPort = 0, InternalPort = 0, Token = Token, InventoryConnectionString = "unused",
            };
            m_server = new InventoryServer(settings, m_storage, null, () => m_now);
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

        private async Task<HttpStatusCode> Get(HttpClient client, string path)
        {
            using (HttpResponseMessage response = await client.GetAsync(path))
                return response.StatusCode;
        }

        private Task<HttpStatusCode> AddCap(UUID cap) { return Get(m_internal, "/CAPS/INV/ADDCAP/" + Token + "/" + cap + "/" + m_agent + "/" + m_session); }

        private static string RootRequest()
        {
            return "<llsd><map><key>folders</key><array><map>"
                + "<key>folder_id</key><uuid>00000000-0000-0000-0000-000000000000</uuid>"
                + "<key>owner_id</key><uuid>00000000-0000-0000-0000-000000000000</uuid>"
                + "<key>fetch_folders</key><boolean>1</boolean><key>fetch_items</key><boolean>1</boolean>"
                + "<key>sort_order</key><integer>1</integer></map></array></map></llsd>";
        }

        private async Task<HttpResponseMessage> Fetch(UUID cap)
        {
            return await m_viewer.PostAsync("/CAPS/INV/" + cap + "/FetchInventoryDescendents2",
                new StringContent(RootRequest(), Encoding.UTF8, "application/llsd+xml"));
        }

        [Test]
        public async Task TheHealthEndpointsAndTheControlRoutesAreOnTheInternalPortOnly()
        {
            foreach (string path in new[] { "/health/live", "/health/startup", "/health/ready" })
            {
                using (HttpResponseMessage response = await m_internal.GetAsync(path))
                {
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), path);
                    Assert.That(response.Content.Headers.ContentType.MediaType, Is.EqualTo("application/json"));
                    Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("{\"status\":\"Healthy\"}"));
                }
                Assert.That(await Get(m_viewer, path), Is.EqualTo(HttpStatusCode.NotFound), path + " on the viewer port");
            }

            Assert.That(await m_internal.GetStringAsync("/CAPS/INV/TEST"), Is.EqualTo("OK 1"));
            Assert.That(await Get(m_viewer, "/CAPS/INV/TEST"), Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(await Get(m_viewer, "/CAPS/INV/ADDCAP/" + Token + "/" + UUID.Random() + "/" + m_agent + "/" + m_session),
                Is.EqualTo(HttpStatusCode.NotFound), "the token never works on the viewer port");
        }

        [Test]
        public async Task EveryAnswerOnTheInternalPortNamesTheProcessAndTheViewerPortNeverDoes()
        {
            // A region that sends its registrations to several copies tells a restarted copy by this name (ADR inventory/0003).
            string name = null;
            foreach (string path in new[] { "/CAPS/INV/TEST", "/health/ready", "/CAPS/INV/ADDCAP/" + Token + "/" + UUID.Random() + "/" + m_agent + "/" + m_session, "/CAPS/INV/ADDCAP/wrong/x/y/z" })
            {
                using (HttpResponseMessage response = await m_internal.GetAsync(path))
                {
                    Assert.That(response.Headers.TryGetValues(InventoryServer.InstanceHeader, out var values), Is.True, path);
                    string seen = values.Single();
                    Assert.That(seen, Is.EqualTo(m_server.InstanceId.ToString("N")));
                    Assert.That(name == null || name == seen, Is.True, "the same on every answer of one process");
                    name = seen;
                }
            }

            using (HttpResponseMessage response = await m_viewer.GetAsync("/CAPS/INV/" + UUID.Random() + "/InventoryAPIv3/category/root"))
                Assert.That(response.Headers.Contains(InventoryServer.InstanceHeader), Is.False);
        }

        [Test]
        public async Task ReadinessTurnsUnhealthyWhenShutdownBegins()
        {
            m_server.Health.BeginShutdown();

            Assert.That(await Get(m_internal, "/health/ready"), Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(await Get(m_internal, "/health/live"), Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task AddcapAndRemcapAnswerAsTheProtocolSays()
        {
            UUID cap = UUID.Random();

            Assert.That(await Get(m_internal, "/CAPS/INV/ADDCAP/wrong/" + cap + "/" + m_agent + "/" + m_session), Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await Get(m_internal, "/CAPS/INV/ADDCAP/" + Token + "/not-a-uuid/" + m_agent + "/" + m_session), Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await Get(m_internal, "/CAPS/INV/ADDCAP/" + Token + "/" + cap + "/" + m_agent), Is.EqualTo(HttpStatusCode.NotFound), "no session");
            Assert.That(m_server.Registry.Count, Is.EqualTo(0));

            Assert.That(await AddCap(cap), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await AddCap(cap), Is.EqualTo(HttpStatusCode.OK), "a renewal");
            Assert.That(m_server.Registry.Count, Is.EqualTo(1));

            Assert.That(await Get(m_internal, "/CAPS/INV/REMCAP/wrong/" + cap), Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await Get(m_internal, "/CAPS/INV/REMCAP/" + Token + "/" + cap), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await Get(m_internal, "/CAPS/INV/REMCAP/" + Token + "/" + cap), Is.EqualTo(HttpStatusCode.OK), "also when not registered");
            Assert.That(m_server.Registry.Count, Is.EqualTo(0));
        }

        [Test]
        public async Task AFetchOnACapabilityAnswersAsItsAgentWithNoByteOrderMark()
        {
            UUID cap = UUID.Random();
            await AddCap(cap);

            using (HttpResponseMessage response = await Fetch(cap))
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(response.Content.Headers.ContentType.MediaType, Is.EqualTo("application/llsd+xml"));
                byte[] body = await response.Content.ReadAsByteArrayAsync();
                Assert.That(body.Take(3), Is.Not.EqualTo(new byte[] { 0xEF, 0xBB, 0xBF }), "no byte-order mark");

                OSDMap folder = (OSDMap)((OSDArray)((OSDMap)OSDParser.DeserializeLLSDXml(body))["folders"])[0];
                Assert.That(folder["folder_id"].AsUUID(), Is.EqualTo(m_root.ID));
                Assert.That(folder["owner_id"].AsUUID(), Is.EqualTo(m_agent));
                Assert.That(folder["version"].AsInteger(), Is.EqualTo(7));
                Assert.That(folder["descendents"].AsInteger(), Is.EqualTo(2));
                Assert.That(((OSDArray)folder["items"]).Count, Is.EqualTo(1));
                Assert.That(((OSDArray)folder["categories"]).Count, Is.EqualTo(1));
            }

            m_storage.Received().FindFolderForType(m_agent, (AssetType)FolderType.Root);
        }

        [Test]
        public async Task AnUnknownRemovedOrExpiredCapabilityIs404()
        {
            using (HttpResponseMessage response = await Fetch(UUID.Random()))
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "never registered");

            UUID removed = UUID.Random();
            await AddCap(removed);
            await Get(m_internal, "/CAPS/INV/REMCAP/" + Token + "/" + removed);
            using (HttpResponseMessage response = await Fetch(removed))
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "removed");

            UUID expired = UUID.Random();
            await AddCap(expired);
            m_now += TimeSpan.FromSeconds(181);
            using (HttpResponseMessage response = await Fetch(expired))
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "the lease ended");

            m_storage.DidNotReceiveWithAnyArgs().FindFolderForType(default(UUID), default(AssetType));
        }

        [Test]
        public async Task FetchInventory2AnswersTheItemsOfTheCapabilitysAgent()
        {
            UUID cap = UUID.Random();
            await AddCap(cap);
            InventoryItemBase item = m_root.Items[0];
            m_storage.GetItem(m_agent, item.ID, UUID.Zero).Returns(item);

            string request = "<llsd><map><key>agent_id</key><uuid>" + UUID.Random() + "</uuid><key>items</key><array><map><key>item_id</key><uuid>"
                + item.ID + "</uuid><key>owner_id</key><uuid>" + m_agent + "</uuid></map></array></map></llsd>";
            using (HttpResponseMessage response = await m_viewer.PostAsync("/CAPS/INV/" + cap + "/FetchInventory2", new StringContent(request)))
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                OSDMap reply = (OSDMap)OSDParser.DeserializeLLSDXml(await response.Content.ReadAsByteArrayAsync());
                Assert.That(reply["agent_id"].AsUUID(), Is.EqualTo(m_agent), "the capability's agent, not the one the request names");
                Assert.That(((OSDMap)((OSDArray)reply["items"])[0])["item_id"].AsUUID(), Is.EqualTo(item.ID));
            }
        }
    }
}
