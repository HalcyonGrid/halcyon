using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Halcyon.ImBridge;
using Halcyon.ImBridge.Messaging;
using Halcyon.SharedStore;
using NUnit.Framework;
using StackExchange.Redis;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The bridge's own Valkey user (review of session B, finding 1a): the Compose overlay gives the bridge a user limited to the keys <c>halcyon:imrate:*</c> and <c>halcyon:probe:*</c> and to
    /// the few commands the shared-store library's counters use, so a bridge that is compromised cannot read or mint the admin API's tokens (<c>halcyon:token*</c>) or anything else the grid keeps in
    /// the store. This runs the shared store library and the rate counters as that user against a real Valkey started with the overlay's own rules, and tries what it must not be able to do.
    /// A drift test holds the rules here to the overlay file.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class ImBridgeValkeyAclTests
    {
        private const string ValkeyImage = "valkey/valkey:9.1";
        private const string AdminPassword = "acl-test-admin";
        private const string BridgePassword = "acl-test-bridge";

        /// <summary>The user's rules, as the overlay writes them after <c>--user imbridge</c> (the password is the one token that differs: a Compose variable there).</summary>
        private static readonly string[] Rules =
        {
            "on", "resetkeys", "~halcyon:imrate:*", "~halcyon:probe:*", "-@all",
            "+get", "+set", "+setex", "+psetex", "+del", "+unlink", "+incr", "+expire", "+pexpire", "+pexpireat", "+pttl", "+mget", "+multi", "+exec", "+discard", "+ping", "+time", "+client|setname", "+client|setinfo", "+client|id", "+hello", "+echo", "+info",
        };

        private IContainer m_valkey;
        private string m_host;

        [OneTimeSetUp]
        public async Task StartValkey()
        {
            string[] command = new[] { "valkey-server", "--requirepass", AdminPassword, "--user", "imbridge", ">" + BridgePassword }.Concat(Rules).Concat(new[] { "--maxmemory-policy", "noeviction" }).ToArray();
            m_valkey = new ContainerBuilder(ValkeyImage)
                .WithCommand(command)
                .WithPortBinding(6379, true)
                .WithLabel("halcyon.integration-tests", "valkey")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .Build();
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await m_valkey.StartAsync(timeout.Token);
            m_host = m_valkey.Hostname + ":" + m_valkey.GetMappedPublicPort(6379);
        }

        [OneTimeTearDown]
        public async Task StopValkey()
        {
            if (m_valkey != null)
                await m_valkey.DisposeAsync();
            if (m_connectionFile != null)
                File.Delete(m_connectionFile);
        }

        /// <summary>When a test fails, what the server refused (ACL LOG), so a missing command in the rules is named and not guessed.</summary>
        [TearDown]
        public void ExplainRefusals()
        {
            if (TestContext.CurrentContext.Result.FailCount == 0)
                return;
            try
            {
                using ConnectionMultiplexer admin = OpenAsAdmin();
                foreach (RedisResult entry in (RedisResult[])admin.GetDatabase().Execute("ACL", "LOG"))
                    TestContext.Out.WriteLine("ACL LOG: " + string.Join(" ", ((RedisResult[])entry).Select(r => r.ToString())));
            }
            catch (Exception e)
            {
                TestContext.Out.WriteLine("ACL LOG could not be read: " + e.GetType().Name);
            }
        }

        private string m_connectionFile;

        private SharedStoreConnection OpenAsBridge()
        {
            // A connection that carries a password is accepted only from the environment or a file: the file is what a Compose secret is.
            if (m_connectionFile == null)
            {
                m_connectionFile = Path.Combine(Path.GetTempPath(), "imbridge-acl-" + Guid.NewGuid().ToString("N") + ".conn");
                File.WriteAllText(m_connectionFile, m_host + ",user=imbridge,password=" + BridgePassword + ",connectTimeout=3000,syncTimeout=3000");
            }

            return SharedStoreConnection.Open(new SharedStoreSettings { ConnectionFile = m_connectionFile }, SharedStoreFeatures.Counters);
        }

        private ConnectionMultiplexer OpenAsAdmin()
        {
            return ConnectionMultiplexer.Connect(m_host + ",password=" + AdminPassword + ",connectTimeout=3000,syncTimeout=3000");
        }

        [Test]
        public async Task TheLibraryStartsAndTheRateCountersAndRecipientsWorkAsThatUser()
        {
            using SharedStoreConnection store = OpenAsBridge();
            RateLimits limits = new RateLimits(new ImBridgeSettings { NewRecipientsPerHour = 1 }, new SharedRateCounters(store));
            string account = "a-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            Guid first = Guid.NewGuid(), second = Guid.NewGuid();

            Assert.That(await limits.TryMessageAsync(account, CancellationToken.None), Is.True);
            Assert.That(await limits.TryRecipientAsync(account, first, CancellationToken.None), Is.True);
            Assert.That(await limits.TryRecipientAsync(account, first, CancellationToken.None), Is.True);
            Assert.That(await limits.TryRecipientAsync(account, second, CancellationToken.None), Is.False);
            Assert.That(await limits.TryPhoneCommandAsync(Guid.NewGuid(), CancellationToken.None), Is.True);
            Assert.That(await limits.TryPairingFloodAsync("10.0.0.7", CancellationToken.None), Is.True);
            Assert.That(await limits.TryCommandAsync(Guid.NewGuid(), CancellationToken.None), Is.True);
            Assert.That(await limits.TryInboundAsync(Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None), Is.True);

            using ConnectionMultiplexer admin = OpenAsAdmin();
            Assert.That((long)await admin.GetDatabase().StringGetAsync("halcyon:imrate:m-" + account), Is.EqualTo(1), "the counters really are in the store, under the namespace");
        }

        [Test]
        public async Task ThatUserCannotReadOrWriteTheAdminApisTokensOrAnyOtherNamespaceOrRunAnythingElse()
        {
            using ConnectionMultiplexer admin = OpenAsAdmin();
            await admin.GetDatabase().StringSetAsync("halcyon:token:" + new string('a', 64), "{\"scopes\":[\"console:execute\"]}");
            await admin.GetDatabase().StringSetAsync("halcyon:tokenid:abc", "x");
            await admin.GetDatabase().StringSetAsync("halcyon:invreg:abc", "x");
            await admin.GetDatabase().StringSetAsync("halcyon:throttle:abc", "1");
            // The user server's registry of messaging servers (brief 35 stage 3) holds credentials (the messaging servers' keys): the bridge's user must not reach it, and is not widened for it.
            await admin.GetDatabase().StringSetAsync("halcyon:msgsrv:" + new string('a', 32), "{\"uri\":\"http://m.example\",\"sendkey\":\"k\",\"recvkey\":\"k\"}");
            await admin.GetDatabase().SortedSetAddAsync("halcyon:msgsrvidx:0", new string('a', 32), 1);
            using SharedStoreConnection bridge = OpenAsBridge();
            IDatabase db = bridge.Database;

            foreach (string key in new[] { "halcyon:token:" + new string('a', 64), "halcyon:tokenid:abc", "halcyon:invreg:abc", "halcyon:throttle:abc", "halcyon:notbefore:abc", "halcyon:imratex:abc", "halcyon:msgsrv:" + new string('a', 32), "halcyon:msgsrvidx:0", "other" })
            {
                await Assert.ThrowsAsync<RedisServerException>(async () => await db.StringGetAsync(key), "read " + key);
                await Assert.ThrowsAsync<RedisServerException>(async () => await db.StringSetAsync(key, "minted"), "write " + key);
                await Assert.ThrowsAsync<RedisServerException>(async () => await db.KeyDeleteAsync(key), "delete " + key);
            }

            // Commands the user was never given, on a key it may use and on one it may not (the client library itself refuses KEYS, FLUSHALL, CONFIG and ACL without admin mode).
            await db.StringSetAsync("halcyon:imrate:own", "1");
            foreach (object[] command in new[]
            {
                new object[] { "SCAN", "0" }, new object[] { "DBSIZE" }, new object[] { "RANDOMKEY" }, new object[] { "SADD", "halcyon:imrate:own", "x" }, new object[] { "HGETALL", "halcyon:imrate:own" },
                new object[] { "RENAME", "halcyon:imrate:own", "halcyon:token:minted" }, new object[] { "COPY", "halcyon:imrate:own", "halcyon:token:minted" }, new object[] { "SUBSCRIBE", "x" },
            })
            {
                RedisServerException refused = await Assert.ThrowsAsync<RedisServerException>(async () => await db.ExecuteAsync((string)command[0], command.Skip(1).ToArray()), string.Join(" ", command));
                Assert.That(refused.Message, Does.Contain("NOPERM").Or.Contain("permission"), string.Join(" ", command));
            }

            await Assert.ThrowsAsync<RedisServerException>(async () => await db.ExecuteAsync("EVAL", "return redis.call('GET','halcyon:token:x')", "0"));

            Assert.That(await admin.GetDatabase().StringGetAsync("halcyon:token:" + new string('a', 64)), Is.EqualTo((RedisValue)"{\"scopes\":[\"console:execute\"]}"), "untouched");
            Assert.That(await admin.GetDatabase().StringGetAsync("halcyon:tokenid:abc"), Is.EqualTo((RedisValue)"x"));
        }

        [Test]
        public void TheRulesHereAreTheRulesInTheComposeOverlayAndTheGridsOwnUsersAreNotTouched()
        {
            DirectoryInfo directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            string overlay = File.ReadAllText(Path.Combine(directory.FullName, "deploy", "compose", "compose.phone.yaml"));

            foreach (string rule in Rules)
                Assert.That(overlay, Does.Contain("\"" + rule + "\""), "the overlay's valkey command lacks the rule " + rule);
            Assert.That(overlay, Does.Contain("user=imbridge,password="), "the bridge connects as that user");
            Assert.That(overlay, Does.Not.Contain("HALCYON__SHAREDSTORE__CONNECTION: valkey:6379,password=${HALCYON_VALKEY_PASSWORD"), "and not as the default user");
            Assert.That(overlay, Does.Contain("--requirepass"), "the grid's own password for the default user stays as it is");
        }
    }
}
