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
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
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
    /// Two copies of the inventory service, as real processes, against one MySQL and one Valkey (ADR 0032, ADR 0034,
    /// docs/inventory/scaling.md): what a balancer in front of them, round-robin and with no affinity, makes of them. Every request
    /// below goes to the copies in turn, and the account is also written the way a region writes it (the same storage, its own
    /// connections). The registrations are in the Valkey, so a capability registered through one copy is answered by the other.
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

        private const string ValkeyImage = "valkey/valkey:9.1";

        private readonly List<Copy> m_copies = new List<Copy>();
        private IContainer m_valkey;
        private int m_valkeyPort;
        private Copy m_a, m_b;
        private MySqlInventoryStorage m_region;
        private UUID m_agent, m_session;
        private InventoryFolderBase m_root, m_a1, m_b1;

        /// <summary>
        /// A Valkey on a host port taken first, so that it can be stopped and started again at the same address (the service keeps
        /// its connection string): no password, no published port beyond this one, noeviction as the docs say.
        /// </summary>
        private static async Task<IContainer> StartValkey(int hostPort)
        {
            IContainer valkey = new ContainerBuilder(ValkeyImage)
                .WithCommand("valkey-server", "--maxmemory-policy", "noeviction")
                .WithPortBinding(hostPort, 6379)
                .WithLabel("halcyon.integration-tests", "valkey")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .Build();
            using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5)))
                await valkey.StartAsync(timeout.Token);
            return valkey;
        }

        private static string StoreConnection(int valkeyPort)
        {
            return "127.0.0.1:" + valkeyPort + ",connectTimeout=3000,syncTimeout=3000,asyncTimeout=3000";
        }

        private async Task<Copy> StartCopy(int drainSeconds = 0, int? viewerPort = null, int? internalPort = null, int? valkeyPort = null)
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
                "inventory_connection_string = \"" + HalcyonDatabase.CoreConnectionString + "\"\n" +
                "[SharedStore]\n" +
                "connection = \"" + StoreConnection(valkeyPort ?? m_valkeyPort) + "\"\n");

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
            m_valkeyPort = ChildProcess.FreeTcpPort();
            m_valkey = await StartValkey(m_valkeyPort);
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
            m_valkey?.DisposeAsync().AsTask().GetAwaiter().GetResult();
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
        public async Task AWriteTheStoreFailsToCommitThroughARealServiceIs503WithTheFixedBodyAndChangesNothing()
        {
            // Brief 36 stage 3: the real storage throws, the service answers 503 and not the 500 of a bug, and the body carries
            // nothing of the database.
            UUID cap = UUID.Random();
            await Register(cap, m_a);
            string trigger = "fail_ais_" + Guid.NewGuid().ToString("N").Substring(0, 12);
            InventoryAccountTests.Execute("CREATE TRIGGER " + trigger + " BEFORE INSERT ON inventoryfolders FOR EACH ROW " +
                "IF NEW.agentID = '" + m_agent + "' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'blocked by the test'; END IF");
            HttpStatusCode status;
            OSDMap body;
            try
            {
                (status, body) = await Send(m_a, cap, "POST", "/category/" + m_a1.ID,
                    new OSDMap { ["categories"] = new OSDArray { new OSDMap { ["name"] = OSD.FromString("Never made"), ["type_default"] = OSD.FromInteger(-1) } } });
            }
            finally
            {
                InventoryAccountTests.Execute("DROP TRIGGER IF EXISTS " + trigger);
            }

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(body["message"].AsString(), Is.EqualTo("The inventory store did not complete the change."));
            Assert.That(m_region.GetAllFolders(m_agent).Any(f => f.Name == "Never made"), Is.False);
        }

        [Test]
        public async Task ACapabilityRegisteredThroughOneCopyOnlyIsKnownToTheOtherAtOnce()
        {
            // The old design failed this: the capability belonged to the copy that was told, so a region listed every copy.
            // Now the registration is in the shared store and any copy takes any call.
            UUID cap = UUID.Random();
            await Register(cap, m_a);

            Assert.That((await Send(m_a, cap, "GET", "/category/root")).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Send(m_b, cap, "GET", "/category/root")).Status, Is.EqualTo(HttpStatusCode.OK), "the other copy, which was never told");
        }

        [Test]
        public async Task ARemovalThroughOneCopyIsSeenByTheOtherWithinTheCacheBoundAndAReRegistrationWithinASecond()
        {
            UUID cap = UUID.Random();
            await Register(cap, m_a);
            Assert.That((await Send(m_b, cap, "GET", "/category/root")).Status, Is.EqualTo(HttpStatusCode.OK), "B has read it and keeps it");

            using (HttpResponseMessage removed = await m_a.Internal.GetAsync("/CAPS/INV/REMCAP/" + Token + "/" + cap))
                Assert.That(removed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            DateTime start = DateTime.UtcNow;
            Assert.That((await Send(m_a, cap, "GET", "/category/root")).Status, Is.EqualTo(HttpStatusCode.NotFound), "the copy that took the removal drops it at once");

            // registration_cache_seconds is 5: B may honour it for that long and not much longer (the margin is a loaded machine's).
            while ((await Send(m_b, cap, "GET", "/category/root")).Status == HttpStatusCode.OK)
            {
                Assert.That(DateTime.UtcNow - start, Is.LessThan(TimeSpan.FromSeconds(8)), "B still honours a removed capability past its cache bound");
                await Task.Delay(250);
            }
            Assert.That(DateTime.UtcNow - start, Is.LessThan(TimeSpan.FromSeconds(8)));

            // B now remembers the capability as unknown for a second; a registration through A is seen within that second.
            await Register(cap, m_a);
            Assert.That(await EventuallyOk(m_b, cap, TimeSpan.FromSeconds(3)), Is.True, "a registration is honoured within a second of being made");
        }

        /// <summary>Polls a copy's ADDCAP (for a capability nobody uses) until the store answers it, within 30 seconds.</summary>
        private async Task WaitUntilTheStoreAnswers(Copy copy)
        {
            DateTime end = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (true)
            {
                using (HttpResponseMessage add = await copy.Internal.GetAsync("/CAPS/INV/ADDCAP/" + Token + "/" + UUID.Random() + "/" + m_agent + "/" + m_session))
                {
                    if (add.StatusCode == HttpStatusCode.OK)
                        return;
                }
                Assert.That(DateTime.UtcNow, Is.LessThan(end), "the copy never reconnected to the store");
                await Task.Delay(500);
            }
        }

        private async Task<bool> EventuallyOk(Copy copy, UUID cap, TimeSpan within)
        {
            DateTime end = DateTime.UtcNow + within;
            do
            {
                if ((await Send(copy, cap, "GET", "/category/root")).Status == HttpStatusCode.OK)
                    return true;
                await Task.Delay(100);
            }
            while (DateTime.UtcNow < end);
            return false;
        }

        [Test]
        public async Task ARestartedCopyServesTheLiveRegistrationsAtOnceWithNoResync()
        {
            Copy first = await StartCopy();
            Copy second = await StartCopy();
            UUID cap = UUID.Random();
            await Register(cap, first);

            // Each copy in turn is replaced by a new process on the same address, which knows nothing and is told nothing.
            foreach (Copy replaced in new[] { first, second })
            {
                int viewerPort = replaced.ViewerPort, internalPort = replaced.InternalPort;
                replaced.Dispose();
                m_copies.Remove(replaced);
                Copy replacement = await StartCopy(viewerPort: viewerPort, internalPort: internalPort);

                Assert.That((await Send(replacement, cap, "GET", "/category/root")).Status, Is.EqualTo(HttpStatusCode.OK), "a new process reads the store: no probe, no re-sync");
            }
        }

        [Test]
        public async Task WhileTheStoreIsDownACachedCapabilityKeepsWorkingANewOneAnswers503AndAnEmptyStoreIsHealedByTheNextRenewal()
        {
            // A Valkey of this test's own, so the others keep theirs.
            int port = ChildProcess.FreeTcpPort();
            IContainer valkey = await StartValkey(port);
            try
            {
                Copy x = await StartCopy(valkeyPort: port);
                Copy y = await StartCopy(valkeyPort: port);
                UUID cached = UUID.Random(), unseen = UUID.Random();

                using (InventoryServiceRegistrar registrar = new InventoryServiceRegistrar(x.ControlUrl, Token, renew: false))
                {
                    registrar.Register(cached, m_agent, m_session);
                    registrar.Register(unseen, m_agent, m_session);
                    Assert.That(registrar.WaitUntilIdle(TimeSpan.FromSeconds(20)), Is.True);
                    Assert.That((await Send(y, cached, "GET", "/category/root")).Status, Is.EqualTo(HttpStatusCode.OK), "Y has read this one");

                    await valkey.DisposeAsync();
                    await Task.Delay(TimeSpan.FromSeconds(6));         // past the cache: Y must ask the store, which is gone

                    Assert.That((await Send(y, cached, "GET", "/category/root")).Status, Is.EqualTo(HttpStatusCode.OK), "served stale until its lease would have ended");
                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "/CAPS/INV/" + unseen + "/InventoryAPIv3/category/root"))
                    using (HttpResponseMessage unavailable = await y.Viewer.SendAsync(request))
                    {
                        Assert.That(unavailable.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable), "never read here: 503, not 404");
                        Assert.That(unavailable.Headers.RetryAfter?.Delta, Is.EqualTo(TimeSpan.FromSeconds(5)));
                    }
                    using (HttpResponseMessage add = await x.Internal.GetAsync("/CAPS/INV/ADDCAP/" + Token + "/" + UUID.Random() + "/" + m_agent + "/" + m_session))
                        Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable), "ADDCAP while the store is down");
                    foreach (Copy copy in new[] { x, y })
                    {
                        using (HttpResponseMessage ready = await copy.Internal.GetAsync("/health/ready"))
                            Assert.That(ready.StatusCode, Is.EqualTo(HttpStatusCode.OK), "readiness does not look at the store (AGENTS.md rule 10)");
                    }

                    // The store comes back empty (H2: the same host port). Nothing is told to the copies; the region's renewal repairs it.
                    valkey = await StartValkey(port);
                    await WaitUntilTheStoreAnswers(x);                  // the client reconnects on its own schedule; a renewal sent before that is a 503
                    registrar.RenewAll();
                    Assert.That(registrar.WaitUntilIdle(TimeSpan.FromSeconds(30)), Is.True);
                    Assert.That(await EventuallyOk(y, cached, TimeSpan.FromSeconds(15)), Is.True, "the renewal put it back");
                    Assert.That(await EventuallyOk(y, unseen, TimeSpan.FromSeconds(15)), Is.True);

                    // Y served `cached` stale, so it proves little; a copy that has never read it proves the store has it again.
                    Copy fresh = await StartCopy(valkeyPort: port);
                    Assert.That((await Send(fresh, cached, "GET", "/category/root")).Status, Is.EqualTo(HttpStatusCode.OK), "the store holds it again");
                }
            }
            finally
            {
                await valkey.DisposeAsync();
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
