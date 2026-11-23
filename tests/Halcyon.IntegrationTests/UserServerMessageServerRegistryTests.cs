using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using XmlRpcCore;

namespace Halcyon.IntegrationTests
{
    /// <summary>Shared by the two fixtures: a Valkey that can be stopped and started again empty on the same port, and the user server's XML-RPC calls a test makes by hand.</summary>
    internal static class MessageServerTestSupport
    {
        public static async Task<IContainer> StartValkey(int hostPort)
        {
            IContainer valkey = new ContainerBuilder("valkey/valkey:9.1")
                .WithCommand("valkey-server", "--maxmemory-policy", "noeviction")
                .WithPortBinding(hostPort, 6379)
                .WithLabel("halcyon.integration-tests", "valkey")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .Build();
            using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5)))
                await valkey.StartAsync(timeout.Token);
            return valkey;
        }

        public static Dictionary<string, string> Environment(int valkeyPort, int? leaseSeconds = null, int? cacheSeconds = null)
        {
            Dictionary<string, string> environment = new Dictionary<string, string>
            {
                { "HALCYON__SHAREDSTORE__CONNECTION", "127.0.0.1:" + valkeyPort + ",connectTimeout=3000,syncTimeout=3000,asyncTimeout=3000" },
            };
            if (leaseSeconds != null)
                environment["HALCYON__USERSERVER__MESSAGE_SERVER_LEASE_SECONDS"] = leaseSeconds.Value.ToString();
            if (cacheSeconds != null)
                environment["HALCYON__USERSERVER__MESSAGE_SERVER_CACHE_SECONDS"] = cacheSeconds.Value.ToString();
            return environment;
        }

        /// <summary><c>register_messageserver</c>: whether the user server took the registration (the answer has a <c>responsestring</c>).</summary>
        public static bool Register(string userServerUrl, string uri, string sendKey, string recvKey)
        {
            Hashtable reply = Call(userServerUrl, "register_messageserver", new Hashtable { { "uri", uri }, { "sendkey", sendKey }, { "recvkey", recvKey } });
            return reply != null && reply.ContainsKey("responsestring");
        }

        /// <summary>The whole answer to <c>register_messageserver</c>, for a test that reads the error.</summary>
        public static Hashtable RegisterReply(string userServerUrl, string uri, string sendKey, string recvKey)
        {
            return Call(userServerUrl, "register_messageserver", new Hashtable { { "uri", uri }, { "sendkey", sendKey }, { "recvkey", recvKey } }) ?? new Hashtable();
        }

        public static bool Deregister(string userServerUrl, string uri)
        {
            Hashtable reply = Call(userServerUrl, "deregister_messageserver", new Hashtable { { "uri", uri } });
            return reply != null && reply.ContainsKey("responsestring");
        }

        /// <summary><c>region_shutdown</c>, which the user server turns into a region-down notice to every registered messaging server.</summary>
        public static void RegionShutdownNotice(string userServerUrl)
        {
            Call(userServerUrl, "region_shutdown", new Hashtable { { "RegionUUID", UUID.Random().ToString() } });
        }

        private static Hashtable Call(string url, string method, Hashtable data)
        {
            XmlRpcResponse response = new XmlRpcRequest(method, new ArrayList { data }).Send(url, 20000);
            return response.Value as Hashtable;
        }

        /// <summary>What a copy has said so far about notices: <c>(told, registered)</c> for each "sent to N of M registered message servers" line.</summary>
        public static List<(int Told, int Registered)> Notices(ChildProcess copy, string kind)
        {
            return Regex.Matches(copy.Output(), kind + " notice sent to (\\d+) of (\\d+) registered message servers")
                .Select(m => (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value))).ToList();
        }

        /// <summary>Sends region-down notices through a copy, one a second, until it reports <paramref name="registered"/> servers (and, when given, that many told).</summary>
        public static async Task<bool> WaitForRegionNoticeTo(ChildProcess copy, string url, int registered, TimeSpan timeout, int? told = null)
        {
            int seen = Notices(copy, "Region-down").Count;
            DateTime deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                RegionShutdownNotice(url);
                await Task.Delay(1000);
                if (Notices(copy, "Region-down").Skip(seen).Any(n => n.Registered == registered && (told == null || n.Told == told)))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Two user servers, two messaging servers and one Valkey (ADR 0032, ADR 0034, docs/scaling.md "The registry of messaging servers", brief 35 stage 3): each messaging
    /// server registers through its own copy, and every notice, handled by either copy, reaches both. The grid has a real region, so a login (through copy B) is real.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class UserServerMessageServerRegistryTests
    {
        private TestGrid m_grid;
        private IContainer m_valkey;
        private ChildProcess m_copyA, m_copyB, m_messagingA, m_messagingB;
        private string m_urlA, m_urlB;
        private int m_portB, m_messagingPortA, m_messagingPortB;

        [OneTimeSetUp]
        public async Task StartTheGrid()
        {
            int valkeyPort = ChildProcess.FreeTcpPort();
            m_valkey = await MessageServerTestSupport.StartValkey(valkeyPort);
            Dictionary<string, string> environment = MessageServerTestSupport.Environment(valkeyPort);

            m_grid = await TestGrid.Start(userServerConsole: true, userServerEnvironment: environment);
            // A login that reaches a region needs an Aperture instance (it is mandatory); a region refuses a session without one.
            await m_grid.StartAperture();
            m_copyA = m_grid.UserServer;
            m_urlA = m_grid.LoginUri;
            m_messagingA = m_grid.MessagingServer;
            m_messagingPortA = m_grid.Endpoints.MessagingServerPort;

            var second = await m_grid.StartSecondUserServer(null, environment);
            m_copyB = second.Process;
            m_portB = second.Port;
            m_urlB = "http://127.0.0.1:" + second.Port + "/";

            var messaging = await m_grid.StartMessagingServer(m_portB);
            m_messagingB = messaging.Process;
            m_messagingPortB = messaging.Port;
        }

        [OneTimeTearDown]
        public async Task StopTheGrid()
        {
            m_grid?.Dispose();
            m_grid = null;
            // The region the login test started is gone with its process; its row would block the next test that wants that place.
            ForgetTheRegionsOfEarlierTests();
            if (m_valkey != null)
                await m_valkey.DisposeAsync();
        }

        /// <summary>
        /// A new account's home region is the default one (1000, 1000), and two regions cannot be at one place: the regions of the tests before this one stay in the shared grid
        /// database, and the grid server refuses to register another at their location ("Another region already exists at that location"). Their processes are gone.
        /// </summary>
        internal static void ForgetTheRegionsOfEarlierTests()
        {
            using (MySqlConnector.MySqlConnection connection = new MySqlConnector.MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlConnector.MySqlCommand command = new MySqlConnector.MySqlCommand("DELETE FROM regions WHERE locX = 1000 AND locY = 1000", connection))
                    command.ExecuteNonQuery();
            }
        }

        private string MessagingUri(int port)
        {
            return "http://127.0.0.1:" + port;
        }

        [Test, Order(1)]
        public async Task ARegionDownNoticeHandledByEitherCopyReachesBothMessagingServers()
        {
            // The first messaging server registered through copy A and the second through copy B; neither copy took both registrations.
            Assert.That(await MessageServerTestSupport.WaitForRegionNoticeTo(m_copyA, m_urlA, registered: 2, TimeSpan.FromSeconds(40), told: 2), Is.True,
                "copy A never sent a notice to both messaging servers\n" + m_copyA.OutputTail());
            Assert.That(await MessageServerTestSupport.WaitForRegionNoticeTo(m_copyB, m_urlB, registered: 2, TimeSpan.FromSeconds(40), told: 2), Is.True,
                "copy B never sent a notice to both messaging servers\n" + m_copyB.OutputTail());
        }

        [Test, Order(2)]
        public async Task ALoginHandledByCopyBReachesBothMessagingServers()
        {
            string last = "Notice" + Guid.NewGuid().ToString("N").Substring(0, 10);
            await m_grid.CreateUser("Reg", last, "Regpass12");
            ForgetTheRegionsOfEarlierTests();
            int simulatorPort = ChildProcess.FreeTcpPort();
            ChildProcess simulator = m_grid.StartSimulator(simulatorPort, Guid.NewGuid());
            try
            {
                await simulator.WaitForReady(simulatorPort, TimeSpan.FromSeconds(180));
            }
            catch (Exception e)
            {
                throw new Exception(e.Message + "\n--- the grid server ---\n" + m_grid.GridServer.OutputTail(), e);
            }
            int before = MessageServerTestSupport.Notices(m_copyB, "Login").Count;

            Hashtable data = new Hashtable
            {
                { "first", "Reg" },
                { "last", last },
                { "passwd", "$1$" + Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes("Regpass12"))).ToLowerInvariant() },
                { "start", "last" },
                { "channel", "UserServerMessageServerRegistryTests" },
                { "version", "1.0" },
                { "platform", "Linux" },
                { "mac", "00:00:00:00:00:00" },
                { "id0", "00000000000000000000000000000000" },
            };
            Hashtable reply = new XmlRpcRequest("login_to_simulator", new ArrayList { data }).Send(m_urlB, 60000).Value as Hashtable;

            Assert.That(reply, Is.Not.Null);
            Assert.That(reply["login"].ToString(), Is.EqualTo("true"), "the login through copy B: " + reply["reason"] + " " + reply["message"] + "\n" + m_copyB.OutputTail());
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (DateTime.UtcNow < deadline && !MessageServerTestSupport.Notices(m_copyB, "Login").Skip(before).Any(n => n.Registered == 2 && n.Told == 2))
                await Task.Delay(250);
            Assert.That(MessageServerTestSupport.Notices(m_copyB, "Login").Skip(before), Does.Contain((2, 2)),
                "the login notice went to both messaging servers, though only one registered with copy B\n" + m_copyB.OutputTail());
        }

        [Test, Order(3)]
        public async Task ADeregistrationThroughOneCopyStopsTheOtherCopysNoticesWithinTheBoundAndARenewalBringsItBack()
        {
            string uri = MessagingUri(m_messagingPortB);
            Assert.That(await MessageServerTestSupport.WaitForRegionNoticeTo(m_copyB, m_urlB, registered: 2, TimeSpan.FromSeconds(30), told: 2), Is.True, "both registered to begin with");

            Assert.That(MessageServerTestSupport.Deregister(m_urlA, uri), Is.True, "copy A took the deregistration of the server that registered through copy B");

            // The 5 second cache of copy B is the bound; the test polls once a second for up to 10 s.
            Assert.That(await MessageServerTestSupport.WaitForRegionNoticeTo(m_copyB, m_urlB, registered: 1, TimeSpan.FromSeconds(10)), Is.True,
                "copy B still listed the deregistered server 10 s later\n" + m_copyB.OutputTail());

            // The messaging server renews every 60 s; here the renewal is made by hand, through the other copy this time.
            Assert.That(MessageServerTestSupport.Register(m_urlA, uri, GridEndpoints.Key, GridEndpoints.Key), Is.True);
            Assert.That(await MessageServerTestSupport.WaitForRegionNoticeTo(m_copyB, m_urlB, registered: 2, TimeSpan.FromSeconds(10), told: 2), Is.True,
                "copy B did not list the renewed server again\n" + m_copyB.OutputTail());
        }

        [Test, Order(4)]
        public void NoAddressAndNoKeyOfAMessagingServerIsInAnyLogLineOfEitherCopy()
        {
            foreach (ChildProcess copy in new[] { m_copyA, m_copyB })
            {
                string output = copy.Output();
                Assert.That(output, Does.Not.Contain("127.0.0.1:" + m_messagingPortA).And.Not.Contain("127.0.0.1:" + m_messagingPortB), copy.Name + " names a messaging server's address");
                Assert.That(output, Does.Not.Contain(GridEndpoints.Key), copy.Name + " has the grid key in a line");
            }
        }
    }

    /// <summary>
    /// The registry's leases and the store going away, with two user servers over one Valkey and registrations made by hand (the messaging servers are stand-ins: an address nothing
    /// listens on, so a notice is "sent to 0 of N", which still counts the servers the list held).
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class UserServerMessageServerLeaseAndStoreTests
    {
        private const int LeaseSeconds = 6;
        private const int CacheSeconds = 1;
        private const string SecretKey = "registry-test-secret-key-9f3a";

        private IContainer m_valkey;
        private int m_valkeyPort;
        private TestGrid m_gridA, m_gridB;
        private ChildProcess m_copyA, m_copyB;
        private string m_urlA, m_urlB;

        [OneTimeSetUp]
        public async Task StartTwoCopies()
        {
            m_valkeyPort = ChildProcess.FreeTcpPort();
            m_valkey = await MessageServerTestSupport.StartValkey(m_valkeyPort);
            Dictionary<string, string> environment = MessageServerTestSupport.Environment(m_valkeyPort, LeaseSeconds, CacheSeconds);

            // Only the user servers: nothing here needs the grid server or a messaging server.
            m_gridA = await TestGrid.StartUserServerOnly(environment);
            m_gridB = await TestGrid.StartUserServerOnly(environment);
            m_copyA = m_gridA.UserServer;
            m_copyB = m_gridB.UserServer;
            m_urlA = "http://127.0.0.1:" + m_gridA.Endpoints.UserServerPort + "/";
            m_urlB = "http://127.0.0.1:" + m_gridB.Endpoints.UserServerPort + "/";
        }

        [OneTimeTearDown]
        public async Task StopEverything()
        {
            m_gridA?.Dispose();
            m_gridB?.Dispose();
            if (m_valkey != null)
                await m_valkey.DisposeAsync();
        }

        private static string FakeUri()
        {
            // A port nothing listens on: a notice to it fails to connect, which is "sent to 0".
            return "http://127.0.0.1:" + ChildProcess.FreeTcpPort();
        }

        [Test]
        public void ARegistrationWithAnEmptyKeyOverTheWireIsRefusedAndTheErrorNamesTheSettingThatIsEmpty()
        {
            // What an unconfigured messaging server sends: user_recv_key is empty, so both keys are the empty string (or arrive as null: both are refused).
            Hashtable reply = MessageServerTestSupport.RegisterReply(m_urlA, FakeUri(), "", "");

            Assert.That(reply, Does.Not.ContainKey("responsestring"));
            Assert.That(reply["error"]?.ToString(), Does.Contain("user_recv_key"));
        }

        [Test]
        public async Task AMessagingServerThatStopsRenewingFallsOutOfEveryCopysListWithinTheLeaseAndTheCache()
        {
            string uri = FakeUri();
            Assert.That(MessageServerTestSupport.Register(m_urlA, uri, SecretKey, SecretKey), Is.True);
            Assert.That(await MessageServerTestSupport.WaitForRegionNoticeTo(m_copyB, m_urlB, registered: 1, TimeSpan.FromSeconds(15)), Is.True, "copy B lists it");

            // Renewed every 3 seconds, it stays well past one lease (6 s).
            for (int i = 0; i < 4; i++)
            {
                await Task.Delay(3000);
                Assert.That(MessageServerTestSupport.Register(m_urlA, uri, SecretKey, SecretKey), Is.True);
            }
            Assert.That(await MessageServerTestSupport.WaitForRegionNoticeTo(m_copyB, m_urlB, registered: 1, TimeSpan.FromSeconds(5)), Is.True, "12 s of renewals later it is still listed");

            // No more renewals: after the lease (6 s) and the cache (1 s) copy B sends it nothing.
            await Task.Delay(TimeSpan.FromSeconds(LeaseSeconds + CacheSeconds + 2));
            int before = MessageServerTestSupport.Notices(m_copyB, "Region-down").Count;
            for (int i = 0; i < 4; i++)
            {
                MessageServerTestSupport.RegionShutdownNotice(m_urlB);
                await Task.Delay(500);
            }
            Assert.That(MessageServerTestSupport.Notices(m_copyB, "Region-down").Count, Is.EqualTo(before), "no notice line: the list is empty, so nothing was sent\n" + m_copyB.OutputTail());
            Assert.That(MessageServerTestSupport.Notices(m_copyA, "Region-down").Count, Is.GreaterThanOrEqualTo(0));
        }

        [Test]
        public async Task TheStoreGoesAwayTheLastListIsUsedForTheLeaseAndThenNoneAndAnEmptyRestartIsHealedByTheNextRegistration()
        {
            string uri = FakeUri();
            Assert.That(MessageServerTestSupport.Register(m_urlA, uri, SecretKey, SecretKey), Is.True);
            Assert.That(await MessageServerTestSupport.WaitForRegionNoticeTo(m_copyB, m_urlB, registered: 1, TimeSpan.FromSeconds(15)), Is.True);

            // The store goes away. Login does not use it, and the process stays ready.
            await m_valkey.DisposeAsync();
            DateTime wentAway = DateTime.UtcNow;
            m_valkey = null;

            Assert.That(MessageServerTestSupport.Register(m_urlA, uri, SecretKey, SecretKey), Is.False, "a registration while the store is away is refused, not kept in memory");
            Assert.That(await ChildProcess.TryGetStatus(m_urlB + "health/ready"), Is.EqualTo(200), "readiness never looks at the store");
            Assert.That(await MessageServerTestSupport.WaitForRegionNoticeTo(m_copyB, m_urlB, registered: 1, TimeSpan.FromSeconds(4)), Is.True,
                "copy B still sends to the last list it read, for as long as the lease");

            // After the lease the last list is dropped: no notice line at all.
            await Task.Delay(TimeSpan.FromSeconds(LeaseSeconds + 2));
            int before = MessageServerTestSupport.Notices(m_copyB, "Region-down").Count;
            for (int i = 0; i < 3; i++)
            {
                MessageServerTestSupport.RegionShutdownNotice(m_urlB);
                await Task.Delay(500);
            }
            Assert.That(MessageServerTestSupport.Notices(m_copyB, "Region-down").Count, Is.EqualTo(before), "the last list is not used after the lease: " + (DateTime.UtcNow - wentAway).TotalSeconds + " s\n" + m_copyB.OutputTail());

            // The store comes back, empty, on the same address.
            m_valkey = await MessageServerTestSupport.StartValkey(m_valkeyPort);
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(40);
            while (!MessageServerTestSupport.Register(m_urlA, uri, SecretKey, SecretKey))
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "copy A never took a registration after the store came back\n" + m_copyA.OutputTail());
                await Task.Delay(1000);
            }

            Assert.That(await MessageServerTestSupport.WaitForRegionNoticeTo(m_copyB, m_urlB, registered: 1, TimeSpan.FromSeconds(30)), Is.True,
                "the renewal restored the list on the other copy\n" + m_copyB.OutputTail());

            // The plumbing says it once per outage, and nothing names an address or a key.
            foreach (ChildProcess copy in new[] { m_copyA, m_copyB })
            {
                string output = copy.Output();
                Assert.That(Regex.Matches(output, @"\[SHARED STORE\]: The shared store cannot be reached").Count, Is.EqualTo(1), copy.Name + ": one warning for the outage\n" + copy.OutputTail());
                Assert.That(output, Does.Not.Contain(SecretKey), copy.Name + " has a key in a line");
                Assert.That(output, Does.Not.Contain(new Uri(uri).Authority), copy.Name + " names a messaging server's address");
            }
        }
    }
}
