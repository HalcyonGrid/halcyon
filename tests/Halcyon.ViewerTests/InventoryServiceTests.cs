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
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The inventory service through a region (ADR inventory/0002): the region hands out the service's URLs for AISv3 and the
    /// four fetch capabilities, the service answers them as the agent the region registered, and a capability stops working when
    /// the agent's circuit closes.
    /// </summary>
    [TestFixture]
    public class InventoryServiceTests
    {
        private static readonly string[] Fetch = { "FetchInventoryDescendents2", "FetchLibDescendents2", "FetchInventory2", "FetchLib2" };

        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private static OSDMap RootRequest(ViewerSession viewer, ViewerAccount account)
        {
            Hashtable root = (Hashtable)((ArrayList)viewer.LoginResponse["inventory-root"])[0];
            OSDMap folder = new OSDMap
            {
                ["folder_id"] = OSD.FromUUID(new UUID((string)root["folder_id"])),
                ["owner_id"] = OSD.FromUUID(account.Id),
                ["fetch_folders"] = OSD.FromBoolean(true),
                ["fetch_items"] = OSD.FromBoolean(true),
                ["sort_order"] = OSD.FromInteger(0),
            };
            return new OSDMap { ["folders"] = new OSDArray { folder } };
        }

        [Test]
        public async Task TheRegionHandsOutTheServicesUrlsForAisAndTheFourFetchCapabilitiesWithOneCapabilityId()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                IDictionary<string, Uri> caps = await viewer.Capabilities(Fetch);

                HashSet<string> ids = new HashSet<string>();
                foreach (string name in Fetch)
                {
                    Assert.That(caps.ContainsKey(name), Is.True, name);
                    string url = caps[name].ToString();
                    Assert.That(url, Does.StartWith(World.InventoryPublicUrl + "/CAPS/INV/"), name);
                    Assert.That(url, Does.EndWith("/" + name));
                    ids.Add(caps[name].Segments[3]);
                }
                Assert.That(ids.Count, Is.EqualTo(1), "one capability ID covers all of them");
                IDictionary<string, Uri> ais = await viewer.Capabilities("InventoryAPIv3", "LibraryAPIv3");
                foreach (string name in new[] { "InventoryAPIv3", "LibraryAPIv3" })
                {
                    Assert.That(ais.ContainsKey(name), Is.True, name + " is offered now that the service serves it");
                    Assert.That(ais[name].Segments[3], Is.EqualTo(ids.Single()), name + " has the same capability ID");
                }
            }
        }

        [Test]
        public async Task TheServiceAnswersTheRootWithoutAByteOrderMark()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                LlsdResponse response = await viewer.PostCapability("FetchInventoryDescendents2", RootRequest(viewer, account));

                Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw + "\n" + World.Logs());
                Assert.That(response.Bytes.Take(3), Is.Not.EqualTo(new byte[] { 0xEF, 0xBB, 0xBF }));
                OSDMap folder = (OSDMap)((OSDArray)((OSDMap)response.Body)["folders"])[0];
                Assert.That(folder["owner_id"].AsUUID(), Is.EqualTo(account.Id));
                Assert.That(folder["version"].AsInteger(), Is.GreaterThan(0));
            }
        }

        [Test]
        public async Task EveryCapabilityWorksWhicheverCopyTheBalancerSendsTheRequestTo()
        {
            // The world runs two copies of the service behind a proxy that sends each request to the next one (ADR 0032,
            // docs/inventory/scaling.md). The region told both about the capability, so a viewer's consecutive requests,
            // answered by different copies, all succeed, and both copies answered.
            ViewerAccount account = await World.CreateAccount();
            int[] before = World.InventoryProxy.Served;
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Uri fetch = await viewer.Capability("FetchInventoryDescendents2");
                OSDMap request = RootRequest(viewer, account);
                for (int i = 0; i < 8; i++)
                {
                    LlsdResponse response = await ViewerSession.PostLlsd(fetch, request);
                    Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), "request " + i + "\n" + World.Logs());
                    Assert.That(((OSDMap)((OSDArray)((OSDMap)response.Body)["folders"])[0])["owner_id"].AsUUID(), Is.EqualTo(account.Id));
                }
            }

            int[] after = World.InventoryProxy.Served;
            Assert.That(after[0] - before[0], Is.GreaterThanOrEqualTo(4), "the first copy answered its share");
            Assert.That(after[1] - before[1], Is.GreaterThanOrEqualTo(4), "and so did the second");
        }

        [Test]
        public async Task ACapabilityIsRefusedOnceTheAgentHasLoggedOut()
        {
            ViewerAccount account = await World.CreateAccount();
            Uri fetch;
            OSDMap request;
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                fetch = await viewer.Capability("FetchInventoryDescendents2");
                request = RootRequest(viewer, account);
                Assert.That((await ViewerSession.PostLlsd(fetch, request)).Status, Is.EqualTo(HttpStatusCode.OK));
            }

            // The region closes the circuit and queues REMCAP; the service then answers 404 for the capability.
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            HttpStatusCode status;
            do
            {
                status = (await ViewerSession.PostLlsd(fetch, request)).Status;
                if (status == HttpStatusCode.NotFound)
                    break;
                await Task.Delay(250);
            }
            while (DateTime.UtcNow < deadline);

            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), "the capability still works after logout\n" + World.Logs());
        }

        [Test]
        public async Task TheControlRoutesAreNotOnThePortViewersReach()
        {
            using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            {
                Assert.That(await http.GetStringAsync(World.InventoryControlUrl + "/CAPS/INV/TEST"), Is.EqualTo("OK 1"));
                using (HttpResponseMessage response = await http.GetAsync(World.InventoryPublicUrl + "/CAPS/INV/TEST"))
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            }
        }
    }
}
