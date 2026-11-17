using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Configuration;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;
using OpenSim.Data;
using OpenSim.Framework;

namespace Halcyon.InventoryServer.Tests
{
    /// <summary>
    /// Two copies of the service over one registration store (ADR 0034): any copy takes any call, and what each does while the store
    /// cannot be reached (decision 6.5): cached capabilities keep working until their lease would have ended, a capability a copy
    /// never had and every ADDCAP and REMCAP get 503 with Retry-After 5, and readiness is not touched.
    /// </summary>
    [TestFixture]
    public sealed class StoreOutageHttpTests
    {
        private const string Token = "inventory-test-token";

        private ManualTimeProvider m_time;
        private SharedFakeStore m_store;
        private InventoryServer[] m_copies;
        private HttpClient[] m_viewer;
        private HttpClient[] m_internal;

        private readonly UUID m_agent = UUID.Random();
        private readonly UUID m_session = UUID.Random();
        private InventoryFolderBase m_root;

        [SetUp]
        public void StartTwoCopies()
        {
            m_time = new ManualTimeProvider();
            m_store = new SharedFakeStore(m_time);

            m_root = new InventoryFolderBase(UUID.Random(), "My Inventory", m_agent, 8, UUID.Zero, 7);
            ICheckedInventoryStorage storage = Substitute.For<ICheckedInventoryStorage>();
            storage.FindFolderForType(m_agent, (AssetType)FolderType.Root).Returns(m_root);
            storage.GetFolder(m_agent, m_root.ID).Returns(m_root);

            m_copies = new InventoryServer[2];
            m_viewer = new HttpClient[2];
            m_internal = new HttpClient[2];
            for (int i = 0; i < 2; i++)
            {
                InventoryServerSettings settings = new InventoryServerSettings
                {
                    ListenAddress = "127.0.0.1", ViewerPort = 0, InternalPort = 0, Token = Token, InventoryConnectionString = "unused",
                    RegistrationCache = TimeSpan.FromSeconds(5),
                };
                m_copies[i] = new InventoryServer(settings, storage, null, m_time, null, m_store);
                m_copies[i].Start();
                m_viewer[i] = new HttpClient { BaseAddress = new Uri(m_copies[i].ViewerAddresses.First()), Timeout = TimeSpan.FromSeconds(30) };
                m_internal[i] = new HttpClient { BaseAddress = new Uri(m_copies[i].InternalAddresses.First()), Timeout = TimeSpan.FromSeconds(30) };
            }
        }

        [TearDown]
        public void Stop()
        {
            foreach (HttpClient client in m_viewer.Concat(m_internal))
                client.Dispose();
            foreach (InventoryServer copy in m_copies)
                copy.Dispose();
        }

        private Task<HttpResponseMessage> AddCap(int copy, UUID cap)
        {
            return m_internal[copy].GetAsync("/CAPS/INV/ADDCAP/" + Token + "/" + cap + "/" + m_agent + "/" + m_session);
        }

        private Task<HttpResponseMessage> RemCap(int copy, UUID cap)
        {
            return m_internal[copy].GetAsync("/CAPS/INV/REMCAP/" + Token + "/" + cap);
        }

        private Task<HttpResponseMessage> Fetch(int copy, UUID cap)
        {
            string body = "<llsd><map><key>folders</key><array><map>"
                + "<key>folder_id</key><uuid>00000000-0000-0000-0000-000000000000</uuid>"
                + "<key>owner_id</key><uuid>00000000-0000-0000-0000-000000000000</uuid>"
                + "<key>fetch_folders</key><boolean>1</boolean><key>fetch_items</key><boolean>1</boolean>"
                + "<key>sort_order</key><integer>1</integer></map></array></map></llsd>";
            return m_viewer[copy].PostAsync("/CAPS/INV/" + cap + "/FetchInventoryDescendents2", new StringContent(body, Encoding.UTF8, "application/llsd+xml"));
        }

        private static async Task<HttpStatusCode> Status(Task<HttpResponseMessage> call)
        {
            using (HttpResponseMessage response = await call)
                return response.StatusCode;
        }

        [Test]
        public async Task AnyCopyTakesAnyCallAndACapabilityRegisteredThroughOneIsServedByTheOther()
        {
            UUID cap = UUID.Random();

            Assert.That(await Status(AddCap(0, cap)), Is.EqualTo(HttpStatusCode.OK));

            Assert.That(await Status(Fetch(1, cap)), Is.EqualTo(HttpStatusCode.OK), "the other copy, which was never told");
            Assert.That(await Status(RemCap(1, cap)), Is.EqualTo(HttpStatusCode.OK), "and it takes the removal");
            Assert.That(await Status(Fetch(1, cap)), Is.EqualTo(HttpStatusCode.NotFound), "its own entry went at once");
        }

        [Test]
        public async Task TheInternalPortNoLongerNamesTheProcess()
        {
            // ADR inventory/0003 as amended: there is no fan-out and no re-sync to tell a restarted copy by.
            foreach (string path in new[] { "/CAPS/INV/TEST", "/health/ready", "/CAPS/INV/ADDCAP/" + Token + "/" + UUID.Random() + "/" + m_agent + "/" + m_session, "/CAPS/INV/ADDCAP/wrong/x/y/z" })
            {
                using (HttpResponseMessage response = await m_internal[0].GetAsync(path))
                    Assert.That(response.Headers.Contains("X-Halcyon-Instance"), Is.False, path);
            }
        }

        [Test]
        public async Task WhileTheStoreIsDownACachedCapabilityKeepsWorkingAndAnotherGets503WithRetryAfter5()
        {
            UUID cached = UUID.Random(), other = UUID.Random();
            await AddCap(0, cached);
            await AddCap(0, other);
            Assert.That(await Status(Fetch(1, cached)), Is.EqualTo(HttpStatusCode.OK), "copy 1 has read it");

            m_store.Down = true;
            m_time.Advance(TimeSpan.FromSeconds(6));

            Assert.That(await Status(Fetch(1, cached)), Is.EqualTo(HttpStatusCode.OK), "served from the cache until its lease would have ended");
            using (HttpResponseMessage unknown = await Fetch(1, other))
            {
                Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable), "a capability this copy never had: 503, not 404");
                Assert.That(unknown.Headers.RetryAfter.Delta, Is.EqualTo(TimeSpan.FromSeconds(5)));
            }
            using (HttpResponseMessage ais = await m_viewer[1].GetAsync("/CAPS/INV/" + other + "/InventoryAPIv3/category/root"))
            {
                Assert.That(ais.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
                Assert.That(ais.Headers.RetryAfter.Delta, Is.EqualTo(TimeSpan.FromSeconds(5)));
            }

            m_time.Advance(TimeSpan.FromSeconds(180));
            Assert.That(await Status(Fetch(1, cached)), Is.EqualTo(HttpStatusCode.ServiceUnavailable), "after the lease: 503 too, not 404");
        }

        [Test]
        public async Task WhileTheStoreIsDownAddcapAndRemcapAre503AndReadinessIsStill200()
        {
            UUID cap = UUID.Random();
            m_store.Down = true;

            foreach (Task<HttpResponseMessage> call in new[] { AddCap(0, cap), RemCap(0, cap) })
            {
                using (HttpResponseMessage response = await call)
                {
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
                    Assert.That(response.Headers.RetryAfter.Delta, Is.EqualTo(TimeSpan.FromSeconds(5)));
                }
            }

            foreach (string path in new[] { "/health/live", "/health/startup", "/health/ready" })
            {
                using (HttpResponseMessage response = await m_internal[0].GetAsync(path))
                {
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), path + ": the store's outage restarts nothing and takes nothing out of rotation");
                    Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("{\"status\":\"Healthy\"}"));
                }
            }
        }

        [Test]
        public async Task AFloodOfRandomCapabilityIdsFromViewersGets503RetryAfter1BeyondTheMissRateWithoutTouchingTheStoreAndHealthAndCachedHitsAreUnaffected()
        {
            UUID cached = UUID.Random();
            await AddCap(0, cached);
            Assert.That(await Status(Fetch(1, cached)), Is.EqualTo(HttpStatusCode.OK));
            int reads = m_store.Reads;
            int notFound = 0, busy = 0;

            for (int i = 0; i < 700; i++)
            {
                using (HttpResponseMessage response = await Fetch(1, UUID.Random()))
                {
                    if (response.StatusCode == HttpStatusCode.NotFound)
                        notFound++;
                    else
                    {
                        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
                        Assert.That(response.Headers.RetryAfter.Delta, Is.EqualTo(TimeSpan.FromSeconds(1)));
                        busy++;
                    }
                }
            }

            // The read of the cached capability above was the second's first miss: the flood had the other 499.
            Assert.That(m_store.Reads - reads, Is.EqualTo(CapabilityRegistry.MaxMissesPerSecond - 1), "the store saw the rate and no more");
            Assert.That(notFound, Is.EqualTo(CapabilityRegistry.MaxMissesPerSecond - 1));
            Assert.That(busy, Is.EqualTo(201));
            Assert.That(await Status(Fetch(1, cached)), Is.EqualTo(HttpStatusCode.OK), "a cached hit during the flood");
            using (HttpResponseMessage ready = await m_internal[1].GetAsync("/health/ready"))
                Assert.That(ready.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task AWrongTokenOrAMalformedIdIsStill400WhileTheStoreIsDown()
        {
            m_store.Down = true;

            Assert.That(await Status(m_internal[0].GetAsync("/CAPS/INV/ADDCAP/wrong/" + UUID.Random() + "/" + m_agent + "/" + m_session)), Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await Status(m_internal[0].GetAsync("/CAPS/INV/REMCAP/" + Token + "/not-a-uuid")), Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task WhenTheStoreComesBackEmptyTheNextRenewalRestoresTheCapability()
        {
            UUID cap = UUID.Random();
            await AddCap(0, cap);
            Assert.That(await Status(Fetch(1, cap)), Is.EqualTo(HttpStatusCode.OK));

            m_store.Forget();
            m_time.Advance(TimeSpan.FromSeconds(6));
            Assert.That(await Status(Fetch(1, cap)), Is.EqualTo(HttpStatusCode.NotFound), "until the region renews: 404 and the viewer's fetch retries");

            Assert.That(await Status(AddCap(0, cap)), Is.EqualTo(HttpStatusCode.OK), "the renewal");
            m_time.Advance(TimeSpan.FromSeconds(1));
            Assert.That(await Status(Fetch(1, cap)), Is.EqualTo(HttpStatusCode.OK));
        }
    }
}
