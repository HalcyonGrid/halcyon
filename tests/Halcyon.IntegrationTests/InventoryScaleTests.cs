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
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Data.Inventory.MySQL;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using OpenSim.Data;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Capabilities;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Two copies of the inventory service, as real processes, against one MySQL (ADR 0032, docs/inventory/scaling.md): what a
    /// balancer in front of them, round-robin and with no affinity, makes of them. Every request below goes to the copies in
    /// turn, and the account is also written the way a region writes it (the same storage, its own connections).
    ///
    /// The bounds the service promises, which these tests hold it to:
    /// <list type="bullet">
    /// <item>A version only goes up, by one for each folder each operation changes, whichever copy, or a region, made the change:
    /// nothing is lost, and the versions the answers report are all different.</item>
    /// <item>A fetch is read from the store, so a fetch that starts after a write was answered, on either copy, shows that
    /// write: its folder version is at least the version the write reported.</item>
    /// <item>One viewer that fetches again never sees a folder's version go down, whichever copy answers.</item>
    /// </list>
    /// </summary>
    [TestFixture]
    public class InventoryScaleTests
    {
        private const string Token = "inventory-scale-tests-token";

        /// <summary>One copy of the service: a process, its two ports and a client for each.</summary>
        private sealed class Copy : IDisposable
        {
            public ChildProcess Process;
            public int ViewerPort, InternalPort;
            public HttpClient Viewer, Internal;
            public string Directory;

            public string ControlUrl { get { return "http://127.0.0.1:" + InternalPort; } }

            public void Dispose()
            {
                Viewer?.Dispose();
                Internal?.Dispose();
                Process?.Dispose();
                if (Directory != null && System.IO.Directory.Exists(Directory))
                {
                    try { System.IO.Directory.Delete(Directory, true); } catch (IOException) { }
                }
            }
        }

        private readonly List<Copy> m_copies = new List<Copy>();
        private Copy m_a, m_b;
        private MySqlInventoryStorage m_region;
        private UUID m_agent, m_session;
        private InventoryFolderBase m_root, m_a1, m_b1;

        private async Task<Copy> StartCopy(int drainSeconds = 0, int? viewerPort = null, int? internalPort = null)
        {
            // Both chosen together: two calls in a row could once be handed the same port.
            int[] fresh = ChildProcess.FreeTcpPorts(2);
            Copy copy = new Copy
            {
                ViewerPort = viewerPort ?? fresh[0],
                InternalPort = internalPort ?? fresh[1],
                Directory = Path.Combine(Path.GetTempPath(), "halcyon-inventory-scale-" + Guid.NewGuid().ToString("N")),
            };
            System.IO.Directory.CreateDirectory(copy.Directory);
            TestGrid.CopyDirectory(Path.Combine(HalcyonDatabase.RepositoryRoot, "bin", "inventory"), Path.Combine(copy.Directory, "inventory"));

            string config = Path.Combine(copy.Directory, "inventoryserver.toml");
            File.WriteAllText(config,
                "[InventoryServer]\n" +
                "listen_address = \"127.0.0.1\"\n" +
                "viewer_port = " + copy.ViewerPort + "\n" +
                "internal_port = " + copy.InternalPort + "\n" +
                "token = \"" + Token + "\"\n" +
                "shutdown_drain_seconds = " + drainSeconds + "\n" +
                "inventory_connection_string = \"" + HalcyonDatabase.CoreConnectionString + "\"\n");

            copy.Process = new ChildProcess("Halcyon.InventoryServer", copy.Directory, "-config=" + config);
            copy.Viewer = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + copy.ViewerPort), Timeout = TimeSpan.FromSeconds(60) };
            copy.Internal = new HttpClient { BaseAddress = new Uri(copy.ControlUrl), Timeout = TimeSpan.FromSeconds(10) };
            m_copies.Add(copy);
            await copy.Process.WaitForReady(copy.InternalPort, TimeSpan.FromSeconds(60));
            return copy;
        }

        [OneTimeSetUp]
        public async Task TwoCopies()
        {
            m_a = await StartCopy();
            m_b = await StartCopy();
            m_region = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
        }

        [OneTimeTearDown]
        public void StopThem()
        {
            foreach (Copy copy in m_copies)
                copy.Dispose();
            m_copies.Clear();
        }

        [SetUp]
        public void NewAccount()
        {
            m_agent = UUID.Random();
            m_session = UUID.Random();
            foreach (InventoryFolderBase folder in InventorySkeleton.Create(m_agent))
                m_region.CreateFolder(folder);

            m_root = m_region.GetAllFolders(m_agent).Single(f => f.ParentID == UUID.Zero);
            m_a1 = InventorySkeleton.NewFolder(m_agent, m_root.ID, "Scale A", -1);
            m_b1 = InventorySkeleton.NewFolder(m_agent, m_root.ID, "Scale B", -1);
            m_region.CreateFolder(m_a1);
            m_region.CreateFolder(m_b1);
        }

        // ---- helpers ------------------------------------------------------------------------------------------------

        private async Task Register(UUID capability, params Copy[] copies)
        {
            foreach (Copy copy in copies)
            {
                using (HttpResponseMessage response = await copy.Internal.GetAsync("/CAPS/INV/ADDCAP/" + Token + "/" + capability + "/" + m_agent + "/" + m_session))
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            }
        }

        private async Task<(HttpStatusCode Status, OSDMap Body)> Send(Copy copy, UUID capability, string method, string path, OSD body = null)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(method), "/CAPS/INV/" + capability + "/InventoryAPIv3" + path))
            {
                if (body != null)
                    request.Content = new StringContent(OSDParser.SerializeLLSDXmlString(body), Encoding.UTF8, "application/llsd+xml");
                using (HttpResponseMessage response = await copy.Viewer.SendAsync(request))
                {
                    byte[] bytes = await response.Content.ReadAsByteArrayAsync();
                    return (response.StatusCode, bytes.Length > 0 ? OSDParser.DeserializeLLSDXml(bytes) as OSDMap : null);
                }
            }
        }

        /// <summary>The balancer: every request goes to the next copy.</summary>
        private sealed class RoundRobin
        {
            private readonly Copy[] m_copies;
            private int m_next = -1;

            public RoundRobin(params Copy[] copies) { m_copies = copies; }

            public Copy Next() { return m_copies[(uint)Interlocked.Increment(ref m_next) % m_copies.Length]; }
        }

        /// <summary>The newest version each folder has been reported at by an answered write, from any writer.</summary>
        private sealed class Acked
        {
            private readonly Dictionary<UUID, int> m_max = new Dictionary<UUID, int>();
            private readonly List<(UUID Folder, int Version)> m_all = new List<(UUID, int)>();

            public void Note(UUID folder, int version)
            {
                lock (m_max)
                {
                    if (!m_max.TryGetValue(folder, out int seen) || version > seen)
                        m_max[folder] = version;
                    m_all.Add((folder, version));
                }
            }

            public void Note(IEnumerable<KeyValuePair<UUID, int>> versions)
            {
                foreach (KeyValuePair<UUID, int> pair in versions)
                    Note(pair.Key, pair.Value);
            }

            public void NoteAis(OSDMap body)
            {
                if (body != null && body["_updated_category_versions"] is OSDMap versions)
                {
                    foreach (KeyValuePair<string, OSD> pair in versions)
                        Note(UUID.Parse(pair.Key), pair.Value.AsInteger());
                }
            }

            public int Max(UUID folder)
            {
                lock (m_max)
                    return m_max.TryGetValue(folder, out int seen) ? seen : 0;
            }

            public List<int> All(UUID folder)
            {
                lock (m_max)
                    return m_all.Where(x => x.Folder == folder).Select(x => x.Version).ToList();
            }
        }

        private static InventoryItemBase NewItem(UUID agent, UUID folder)
        {
            return new InventoryItemBase
            {
                ID = UUID.Random(),
                AssetID = UUID.Random(),
                AssetType = (int)AssetType.Notecard,
                InvType = (int)InventoryType.Notecard,
                Folder = folder,
                Owner = agent,
                CreatorId = agent.ToString(),
                Name = "note",
                Description = String.Empty,
                BasePermissions = 0x7fffffff,
                CurrentPermissions = 0x7fffffff,
                NextPermissions = 0x7fffffff,
            };
        }

        private static async Task RunAll(int count, int parallelism, Func<int, Task> work)
        {
            using (SemaphoreSlim slots = new SemaphoreSlim(parallelism))
            {
                await Task.WhenAll(Enumerable.Range(0, count).Select(async i =>
                {
                    await slots.WaitAsync();
                    try { await work(i); }
                    finally { slots.Release(); }
                }));
            }
        }

        // ---- the tests ----------------------------------------------------------------------------------------------

        [Test]
        public async Task FoldersCreatedThroughBothCopiesAtOnceLoseNoVersionAndAllShowInEitherCopysFetch()
        {
            UUID cap = UUID.Random();
            await Register(cap, m_a, m_b);
            RoundRobin balancer = new RoundRobin(m_a, m_b);
            const int creates = 60;
            int before = m_region.GetFolderAttributes(m_a1.ID).Version;
            Acked acked = new Acked();
            ConcurrentBag<UUID> created = new ConcurrentBag<UUID>();

            // A poller reads the parent's version straight from the database for the whole run: it must never go down.
            int pollerLast = before;
            bool pollerSawDecrease = false;
            using (CancellationTokenSource stopPolling = new CancellationTokenSource())
            {
                Task poller = Task.Run(async () =>
                {
                    MySqlInventoryStorage reader = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
                    while (!stopPolling.IsCancellationRequested)
                    {
                        int now = reader.GetFolderAttributes(m_a1.ID).Version;
                        if (now < pollerLast)
                            pollerSawDecrease = true;
                        pollerLast = now;
                        await Task.Delay(5);
                    }
                });

                await RunAll(creates, 8, async i =>
                {
                    OSDMap create = new OSDMap { ["categories"] = new OSDArray { new OSDMap { ["name"] = OSD.FromString("Folder " + i), ["type_default"] = OSD.FromInteger(-1) } } };
                    var answer = await Send(balancer.Next(), cap, "POST", "/category/" + m_a1.ID + "?tid=" + UUID.Random(), create);
                    Assert.That(answer.Status, Is.EqualTo(HttpStatusCode.OK), "create " + i);
                    acked.NoteAis(answer.Body);
                    created.Add(((OSDArray)answer.Body["_created_categories"])[0].AsUUID());
                });

                stopPolling.Cancel();
                await poller;
            }

            Assert.That(pollerSawDecrease, Is.False, "the version never went down while two copies wrote");
            Assert.That(m_region.GetFolderAttributes(m_a1.ID).Version, Is.EqualTo(before + creates), "every create raised the parent by one, none lost");
            List<int> reported = acked.All(m_a1.ID);
            Assert.That(reported, Is.Unique, "no two answers reported the same version, whichever copy made them");
            Assert.That(reported.OrderBy(v => v), Is.EqualTo(Enumerable.Range(before + 1, creates)), "and they are exactly the versions the parent went through");
            Assert.That(created.Distinct().Count(), Is.EqualTo(creates));

            foreach (Copy copy in new[] { m_a, m_b })
            {
                var fetched = await Send(copy, cap, "GET", "/category/" + m_a1.ID + "?depth=1");
                Assert.That(fetched.Status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(fetched.Body["version"].AsInteger(), Is.EqualTo(before + creates));
                OSDMap embedded = (OSDMap)((OSDMap)fetched.Body["_embedded"])["categories"];
                Assert.That(embedded.Keys.Select(UUID.Parse), Is.EquivalentTo(created), "both copies list every folder that was created, on either copy");
            }
        }

        [Test]
        public async Task MovesCreatesAndFetchesThroughBothCopiesAndARegionStayConsistent()
        {
            UUID cap = UUID.Random();
            await Register(cap, m_a, m_b);
            RoundRobin balancer = new RoundRobin(m_a, m_b);

            const int each = 30;
            const int creates = 20;
            List<InventoryItemBase> inA = Enumerable.Range(0, each).Select(_ => NewItem(m_agent, m_a1.ID)).ToList();
            List<InventoryItemBase> inB = Enumerable.Range(0, each).Select(_ => NewItem(m_agent, m_b1.ID)).ToList();
            foreach (InventoryItemBase item in inA.Concat(inB))
                m_region.CreateItem(item);
            int beforeA = m_region.GetFolderAttributes(m_a1.ID).Version;
            int beforeB = m_region.GetFolderAttributes(m_b1.ID).Version;

            Acked acked = new Acked();
            int failures = 0;
            string firstFailure = null;
            void Fail(string what)
            {
                Interlocked.Increment(ref failures);
                Interlocked.CompareExchange(ref firstFailure, what, null);
            }

            // Two viewers that fetch for as long as the writers run, each through the balancer.
            using (CancellationTokenSource writersDone = new CancellationTokenSource())
            {
                Func<Task> fetcher = async () =>
                {
                    int last = 0;
                    while (!writersDone.IsCancellationRequested)
                    {
                        int owedA = acked.Max(m_a1.ID);                              // written and answered before this fetch began
                        var fetched = await Send(balancer.Next(), cap, "GET", "/category/" + m_a1.ID + "?depth=1");
                        if (fetched.Status != HttpStatusCode.OK)
                        {
                            Fail("fetch answered " + fetched.Status);
                            continue;
                        }
                        int seen = fetched.Body["version"].AsInteger();
                        if (seen < owedA)
                            Fail("a fetch that began after a write reported version " + owedA + " showed " + seen);
                        if (seen < last)
                            Fail("one viewer's fetches went from " + last + " back to " + seen);
                        last = seen;
                    }
                };
                Task viewers = Task.WhenAll(Task.Run(fetcher), Task.Run(fetcher));

                // Writers: AIS moves A to B, AIS creates in both folders, and a region that moves the other way, B to A.
                Task aisMoves = RunAll(each, 6, async i =>
                {
                    var answer = await Send(balancer.Next(), cap, "PATCH", "/item/" + inA[i].ID, new OSDMap { ["parent_id"] = OSD.FromUUID(m_b1.ID) });
                    if (answer.Status != HttpStatusCode.OK) { Fail("AIS move " + i + " answered " + answer.Status); return; }
                    acked.NoteAis(answer.Body);
                });
                Task aisCreates = RunAll(creates, 4, async i =>
                {
                    UUID parent = i % 2 == 0 ? m_a1.ID : m_b1.ID;
                    OSDMap create = new OSDMap { ["categories"] = new OSDArray { new OSDMap { ["name"] = OSD.FromString("F" + i), ["type_default"] = OSD.FromInteger(-1) } } };
                    var answer = await Send(balancer.Next(), cap, "POST", "/category/" + parent + "?tid=" + UUID.Random(), create);
                    if (answer.Status != HttpStatusCode.OK) { Fail("AIS create " + i + " answered " + answer.Status); return; }
                    acked.NoteAis(answer.Body);
                });
                Task regionMoves = RunAll(each, 6, i => Task.Run(() =>
                {
                    IReadOnlyDictionary<UUID, int> raised = m_region.MoveItem(inB[i], m_a1);
                    if (raised.Count != 2) { Fail("region move " + i + " reported " + raised.Count + " folders"); return; }
                    acked.Note(raised);
                }));

                await Task.WhenAll(aisMoves, aisCreates, regionMoves);
                writersDone.Cancel();
                await viewers;
            }

            Assert.That(failures, Is.EqualTo(0), firstFailure);

            // Every operation raised each folder it changed once: the moves raise both, a create raises its parent.
            int expectedA = beforeA + each + each + creates / 2;
            int expectedB = beforeB + each + each + creates / 2;
            Assert.That(m_region.GetFolderAttributes(m_a1.ID).Version, Is.EqualTo(expectedA));
            Assert.That(m_region.GetFolderAttributes(m_b1.ID).Version, Is.EqualTo(expectedB));
            Assert.That(acked.All(m_a1.ID), Is.Unique);
            Assert.That(acked.All(m_b1.ID), Is.Unique);
            Assert.That(acked.All(m_a1.ID).OrderBy(v => v), Is.EqualTo(Enumerable.Range(beforeA + 1, expectedA - beforeA)), "AIS and the region together reported every version A went through");

            // Every item is where its writer put it, and either copy tells the same story.
            List<InventoryItemBase> storedA = m_region.GetItemsInFolders(new[] { m_a1.ID });
            List<InventoryItemBase> storedB = m_region.GetItemsInFolders(new[] { m_b1.ID });
            Assert.That(storedA.Select(i => i.ID), Is.EquivalentTo(inB.Select(i => i.ID)));
            Assert.That(storedB.Select(i => i.ID), Is.EquivalentTo(inA.Select(i => i.ID)));

            foreach (Copy copy in new[] { m_a, m_b })
            {
                var fetchedA = await Send(copy, cap, "GET", "/category/" + m_a1.ID + "?depth=1");
                Assert.That(fetchedA.Body["version"].AsInteger(), Is.EqualTo(expectedA));
                OSDMap items = (OSDMap)((OSDMap)fetchedA.Body["_embedded"])["items"];
                Assert.That(items.Keys.Select(UUID.Parse), Is.EquivalentTo(inB.Select(i => i.ID)));
            }
        }

        [Test]
        public async Task ACapabilityRegisteredOnOneCopyOnlyIsUnknownToTheOtherUntilTheRegionSendsItThere()
        {
            // This is why a region lists every copy in control_urls: the capability belongs to the copy that was told.
            UUID cap = UUID.Random();
            await Register(cap, m_a);

            Assert.That((await Send(m_a, cap, "GET", "/category/root")).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Send(m_b, cap, "GET", "/category/root")).Status, Is.EqualTo(HttpStatusCode.NotFound));

            await Register(cap, m_b);
            Assert.That((await Send(m_b, cap, "GET", "/category/root")).Status, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task ARestartedCopyIsSentTheLiveRegistrationsAtTheNextProbeAndAnswersThemWithinSeconds()
        {
            Copy first = await StartCopy();
            Copy second = await StartCopy();
            int secondViewer = second.ViewerPort, secondInternal = second.InternalPort;
            UUID cap = UUID.Random();

            using (InventoryServiceRegistrar registrar = new InventoryServiceRegistrar(new[] { first.ControlUrl, second.ControlUrl }, Token, renew: false))
            {
                registrar.Register(cap, m_agent, m_session);
                registrar.ProbeAll();
                Assert.That(registrar.WaitUntilIdle(TimeSpan.FromSeconds(20)), Is.True);
                Assert.That((await Send(first, cap, "GET", "/category/root")).Status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That((await Send(second, cap, "GET", "/category/root")).Status, Is.EqualTo(HttpStatusCode.OK));

                // The second copy is replaced by a new process on the same address, which knows nothing.
                second.Dispose();
                m_copies.Remove(second);
                Copy replacement = await StartCopy(viewerPort: secondViewer, internalPort: secondInternal);
                Assert.That((await Send(replacement, cap, "GET", "/category/root")).Status, Is.EqualTo(HttpStatusCode.NotFound), "a new process has no registrations");

                DateTime start = DateTime.UtcNow;
                registrar.ProbeAll();                                    // what the region does every ten seconds
                Assert.That(registrar.WaitUntilIdle(TimeSpan.FromSeconds(20)), Is.True);

                Assert.That((await Send(replacement, cap, "GET", "/category/root")).Status, Is.EqualTo(HttpStatusCode.OK), "sent again, without waiting for the minute's renewal");
                Assert.That(DateTime.UtcNow - start, Is.LessThan(TimeSpan.FromSeconds(10)));
                Assert.That((await Send(first, cap, "GET", "/category/root")).Status, Is.EqualTo(HttpStatusCode.OK), "the one that did not restart never lost it");
            }
        }

        [Test]
        public async Task ACopyThatIsStoppedKeepsAnsweringWhileItDrainsAndReadinessIsAlreadyUnhealthy()
        {
            Copy copy = await StartCopy(drainSeconds: 4);
            UUID cap = UUID.Random();
            await Register(cap, copy);

            DateTime signalled = DateTime.UtcNow;
            copy.Process.Signal(ChildProcess.SigTerm);

            // Within the drain: the balancer's poll says "not ready", and a request that still arrives is still answered.
            HttpStatusCode ready = HttpStatusCode.OK;
            SpinWait.SpinUntil(() =>
            {
                ready = copy.Internal.GetAsync("/health/ready").GetAwaiter().GetResult().StatusCode;
                return ready == HttpStatusCode.ServiceUnavailable;
            }, TimeSpan.FromSeconds(3));
            Assert.That(ready, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That((await Send(copy, cap, "GET", "/category/root")).Status, Is.EqualTo(HttpStatusCode.OK), "still serving while it drains");
            Assert.That(copy.Process.HasExited, Is.False);

            Assert.That(copy.Process.WaitForExit(TimeSpan.FromSeconds(30)), Is.True, copy.Process.OutputTail());
            Assert.That(copy.Process.ExitCode, Is.EqualTo(0));
            Assert.That(DateTime.UtcNow - signalled, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(3.5)), "it waited out the drain before it stopped");
        }
    }
}
