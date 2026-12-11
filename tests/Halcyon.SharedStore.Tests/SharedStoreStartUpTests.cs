using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using DotNet.Testcontainers.Containers;
using Halcyon.Configuration;
using NUnit.Framework;

namespace Halcyon.SharedStore.Tests
{
    /// <summary>
    /// Start-up (ADR 0034 point 5): the eviction warning, the probe that names a refused family, and a connection string
    /// that never appears anywhere. Valkey only where the test needs a server option Garnet's image may not have; the
    /// connection-string tests that need no server run without Docker.
    /// </summary>
    [TestFixture]
    public sealed class SharedStoreStartUpTests
    {
        private const string Canary = "canary-pw-hunter2-not-logged";

        // ----- the connection string is a secret: no server needed ------------------------------------------------

        [Test]
        public void AConnectionThatDoesNotParseIsAStartUpErrorThatDoesNotQuoteIt()
        {
            using LogCapture log = new LogCapture();

            ConfigException e = Assert.Throws<ConfigException>(() => SharedStoreConnection.Open(
                "127.0.0.1:6379,password=" + Canary + ",frobnicate=yes", SharedStoreFeatures.None, TimeProvider.System));

            Assert.That(e.Message, Does.Contain("[SharedStore] connection"));
            Assert.That(e.ToString(), Does.Not.Contain(Canary));
            Assert.That(e.ToString(), Does.Not.Contain("frobnicate"));
            Assert.That(e.InnerException, Is.Null);
            Assert.That(log.All, Does.Not.Contain(Canary));
        }

        [TestCase("redis://user:" + Canary + "@127.0.0.1:6379")]
        [TestCase("rediss://:" + Canary + "@127.0.0.1:6379")]
        [TestCase("user:" + Canary + "@127.0.0.1:6379")]
        [TestCase("127.0.0.1:1," + Canary)]
        [TestCase(Canary + ",127.0.0.1:1")]
        [TestCase("127.0.0.1:1, " + Canary + " ,ssl=true")]
        [TestCase("127.0.0.1:1/" + Canary)]
        [TestCase("127.0.0.1:1\n" + Canary)]
        public void AConnectionThatIsNotPlainHostsAndPortsIsRefusedWithAFixedMessageThatQuotesNothingAndNothingIsLogged(string connection)
        {
            using LogCapture log = new LogCapture();

            ConfigException e = Assert.Throws<ConfigException>(() => SharedStoreConnection.Open(connection, SharedStoreFeatures.None, TimeProvider.System));

            Assert.That(e.ToString(), Does.Not.Contain(Canary));
            Assert.That(e.InnerException, Is.Null);
            Assert.That(e.Message, Does.StartWith("[SharedStore] connection"));
            Assert.That(log.All, Does.Not.Contain(Canary));
            Assert.That(log.All, Does.Not.Contain("user"));
        }

        [TestCase("redis://user:" + Canary + "@127.0.0.1:6379")]
        [TestCase("user:" + Canary + "@127.0.0.1:6379")]
        [TestCase("127.0.0.1:1," + Canary)]
        public void TheSameFormsFromTheEnvironmentOrAFileNeverReachALogLineOrAMessageEither(string connection)
        {
            using LogCapture log = new LogCapture();

            // From the environment the password rule lets a secret through (that is what the environment is for), so the connection
            // itself must refuse what it cannot show.
            SharedStoreSettings fromEnvironment = new SharedStoreSettings { Connection = connection, ConnectionFromEnvironment = true };
            Assert.That(fromEnvironment.Problems(), Is.Empty);
            ConfigException a = Assert.Throws<ConfigException>(() => SharedStoreConnection.Open(fromEnvironment));
            Assert.That(a.ToString(), Does.Not.Contain(Canary));

            // From a file of settings the rule itself refuses it, and says nothing of the content.
            string[] problems = new SharedStoreSettings { Connection = connection }.Problems().ToArray();
            Assert.That(problems, Has.Length.EqualTo(1));
            Assert.That(String.Join(" ", problems), Does.Not.Contain(Canary));

            string path = System.IO.Path.GetTempFileName();
            try
            {
                System.IO.File.WriteAllText(path, connection);
                ConfigException b = Assert.Throws<ConfigException>(() => SharedStoreConnection.Open(new SharedStoreSettings { ConnectionFile = path }));
                Assert.That(b.ToString(), Does.Not.Contain(Canary));
            }
            finally
            {
                System.IO.File.Delete(path);
            }

            Assert.That(log.All, Does.Not.Contain(Canary));
        }

        [Test]
        public void AnUnreachableServerIsAStartUpErrorThatNamesItButNotThePassword()
        {
            int port = Servers.ClosedPort();
            using LogCapture log = new LogCapture();
            Stopwatch watch = Stopwatch.StartNew();

            ConfigException e = Assert.Throws<ConfigException>(() => SharedStoreConnection.Open(
                "127.0.0.1:" + port + ",password=" + Canary + ",connectTimeout=500", SharedStoreFeatures.None, TimeProvider.System));

            Assert.That(e.Message, Does.Contain("127.0.0.1:" + port));
            Assert.That(e.Message, Does.Contain("cannot be reached"));
            Assert.That(e.ToString(), Does.Not.Contain(Canary));
            Assert.That(e.InnerException, Is.Null);
            Assert.That(log.All, Does.Not.Contain(Canary));
            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(30)));
        }

        [Test]
        public void ANoConnectionIsAStartUpError()
        {
            Assert.Throws<ConfigException>(() => SharedStoreConnection.Open("", SharedStoreFeatures.None, TimeProvider.System));
            Assert.Throws<ConfigException>(() => SharedStoreConnection.Open((string)null, SharedStoreFeatures.None, TimeProvider.System));
            Assert.Throws<ConfigException>(() => SharedStoreConnection.Open(new SharedStoreSettings()));
        }

        [Test]
        public void OpeningFromAConfigurationWithNoStoreGivesNullAndOneLineSayingSo()
        {
            using LogCapture log = new LogCapture();

            using SharedStoreConnection connection = SharedStoreConnection.OpenFromConfig(new ConfigSource());

            Assert.That(connection, Is.Null);
            Assert.That(log.Lines, Has.Exactly(1).Contains("no shared store"));
            Assert.That(log.All, Does.Contain("run one copy"));
        }

        [Test]
        public void OpeningFromAConfigurationWithAProblemIsFatalAndTheMessageNamesTheKey()
        {
            IConfigSource source = TomlConfigSource.Parse("[SharedStore]\nconnection = \"valkey:6379,password=" + Canary + "\"\n", "test.toml");

            ConfigException e = Assert.Throws<ConfigException>(() => SharedStoreConnection.OpenFromConfig(source));

            Assert.That(e.Message, Does.Contain("HALCYON__SHAREDSTORE__CONNECTION"));
            Assert.That(e.ToString(), Does.Not.Contain(Canary));
        }

        // ----- a password and the eviction check, against Valkey -------------------------------------------------

        [Test]
        [Category("Integration")]
        public async Task APasswordIsUsedAndNeverAppearsInAnExceptionALogLineOrAToString()
        {
            IContainer server = Servers.Build(Servers.Valkey, "--requirepass", Canary);
            await server.StartAsync();
            try
            {
                using LogCapture log = new LogCapture();
                string address = Servers.ConnectionOf(server);

                using (SharedStoreConnection connection = SharedStoreConnection.Open(address + ",password=" + Canary + Servers.Timeouts, SharedStoreFeatures.None, TimeProvider.System))
                {
                    Assert.That(await connection.GetAsync(SharedKeys.Registration.Key(Guid.NewGuid())), Is.Null);
                    Assert.That(connection.ToString(), Does.Not.Contain(Canary));
                    Assert.That(connection.Server, Does.Not.Contain(Canary));
                }

                Exception wrong = Assert.Catch(() => SharedStoreConnection.Open(address + ",password=not-" + Canary + Servers.Timeouts, SharedStoreFeatures.None, TimeProvider.System));
                Exception none = Assert.Catch(() => SharedStoreConnection.Open(address + Servers.Timeouts, SharedStoreFeatures.None, TimeProvider.System));

                foreach (Exception e in new[] { wrong, none })
                {
                    Assert.That(e, Is.InstanceOf<ConfigException>());
                    Assert.That(e.ToString(), Does.Not.Contain(Canary));
                    Assert.That(e.InnerException, Is.Null);
                }
                Assert.That(log.All, Does.Not.Contain(Canary));
            }
            finally
            {
                await server.DisposeAsync();
            }
        }

        [TestCase("allkeys-lru")]
        [TestCase("allkeys-lfu")]
        [TestCase("allkeys-random")]
        [TestCase("volatile-lru")]
        [TestCase("volatile-ttl")]
        [Category("Integration")]
        public async Task AServerThatEvictsGetsAWarningThatNamesThePolicyAndTheDocsAndTheConnectionWorks(string policy)
        {
            IContainer server = Servers.Build(Servers.Valkey, "--maxmemory", "100mb", "--maxmemory-policy", policy);
            await server.StartAsync();
            try
            {
                using LogCapture log = new LogCapture();
                using SharedStoreConnection connection = SharedStoreConnection.Open(Servers.ConnectionOf(server) + Servers.Timeouts, SharedStoreFeatures.None, TimeProvider.System);

                Assert.That(log.Warnings, Has.Exactly(1).Contains(policy));
                Assert.That(log.Warnings, Has.Some.Contains("docs/configuration.md"));
                Assert.That(log.Warnings, Has.Some.Contains("noeviction"));
                Assert.That(await connection.SetAsync(SharedKeys.Registration.Key(Guid.NewGuid()), "x", TimeSpan.FromSeconds(30)), Is.True);
            }
            finally
            {
                await server.DisposeAsync();
            }
        }

        [Test]
        [Category("Integration")]
        public async Task NoEvictionIsNotAWarning()
        {
            IContainer server = Servers.Build(Servers.Valkey, "--maxmemory", "100mb", "--maxmemory-policy", "noeviction");
            await server.StartAsync();
            try
            {
                using LogCapture log = new LogCapture();
                using SharedStoreConnection connection = SharedStoreConnection.Open(Servers.ConnectionOf(server) + Servers.Timeouts, SharedStoreFeatures.None, TimeProvider.System);

                Assert.That(log.Warnings, Is.Empty);
            }
            finally
            {
                await server.DisposeAsync();
            }
        }

        [Test]
        [Category("Integration")]
        public async Task AServerThatRefusesConfigIsNotAWarningAndTheConnectionWorks()
        {
            // Managed servers disable CONFIG: "could not check" is a debug line, not a warning (review M5).
            IContainer server = Servers.Build(Servers.Valkey, "--maxmemory-policy", "allkeys-lru", "--rename-command", "CONFIG", "");
            await server.StartAsync();
            try
            {
                using LogCapture log = new LogCapture();
                using SharedStoreConnection connection = SharedStoreConnection.Open(Servers.ConnectionOf(server) + Servers.Timeouts, SharedStoreFeatures.None, TimeProvider.System);

                Assert.That(log.Warnings, Is.Empty);
                Assert.That(await connection.SetAsync(SharedKeys.Registration.Key(Guid.NewGuid()), "x", TimeSpan.FromSeconds(30)), Is.True);
            }
            finally
            {
                await server.DisposeAsync();
            }
        }

        [Test]
        [Category("Integration")]
        public async Task TheProbeNamesTheFamilyAConsumerNeedsAndTheServerRefuses()
        {
            // An ACL user that may run everything but the sorted-set commands.
            IContainer server = Servers.Build(Servers.Valkey, "--user", "limited", "on", ">" + Canary, "~*", "&*", "+@all", "-@sortedset");
            await server.StartAsync();
            try
            {
                string connection = Servers.ConnectionOf(server) + ",user=limited,password=" + Canary + Servers.Timeouts;

                // Without sorted sets declared, the user is fine: the probe covers what is used, no more.
                using (SharedStoreConnection plain = SharedStoreConnection.Open(connection, SharedStoreFeatures.None, TimeProvider.System))
                    Assert.That(plain.IsAvailable, Is.True);

                using LogCapture log = new LogCapture();
                ConfigException e = Assert.Throws<ConfigException>(() => SharedStoreConnection.Open(connection, SharedStoreFeatures.SortedSets, TimeProvider.System));

                Assert.That(e.Message, Does.Contain("sorted sets"));
                Assert.That(e.Message, Does.Contain(Servers.ConnectionOf(server)));
                Assert.That(e.Message, Does.Not.Contain("halcyon:"), "a family, never a key");
                Assert.That(e.ToString(), Does.Not.Contain(Canary));
                Assert.That(log.All, Does.Not.Contain(Canary));
            }
            finally
            {
                await server.DisposeAsync();
            }
        }

        [Test]
        [Category("Integration")]
        public async Task TheProbeNamesTheHashFamilyAConsumerNeedsAndTheServerRefuses()
        {
            // The user server's list of held sessions is a hash (ADR 0048 point 5): an ACL user that may run everything but the hash commands.
            IContainer server = Servers.Build(Servers.Valkey, "--user", "limited", "on", ">" + Canary, "~*", "&*", "+@all", "-@hash");
            await server.StartAsync();
            try
            {
                string connection = Servers.ConnectionOf(server) + ",user=limited,password=" + Canary + Servers.Timeouts;

                using (SharedStoreConnection plain = SharedStoreConnection.Open(connection, SharedStoreFeatures.None, TimeProvider.System))
                    Assert.That(plain.IsAvailable, Is.True, "without hashes declared the user is fine");

                ConfigException e = Assert.Throws<ConfigException>(() => SharedStoreConnection.Open(connection, SharedStoreFeatures.Hashes, TimeProvider.System));

                Assert.That(e.Message, Does.Contain("hash"));
                Assert.That(e.Message, Does.Not.Contain("halcyon:"), "a family, never a key");
                Assert.That(e.ToString(), Does.Not.Contain(Canary));
            }
            finally
            {
                await server.DisposeAsync();
            }
        }

        [Test]
        [Category("Integration")]
        public async Task TheProbeNamesTheSingleUseFamilyAConsumerNeedsAndTheServerRefuses()
        {
            // The sign-in token of the login service is read and deleted in one step (ADR 0051 decision 10): an ACL user that may run everything but GETDEL.
            IContainer server = Servers.Build(Servers.Valkey, "--user", "limited", "on", ">" + Canary, "~*", "&*", "+@all", "-getdel");
            await server.StartAsync();
            try
            {
                string connection = Servers.ConnectionOf(server) + ",user=limited,password=" + Canary + Servers.Timeouts;

                using (SharedStoreConnection plain = SharedStoreConnection.Open(connection, SharedStoreFeatures.None, TimeProvider.System))
                    Assert.That(plain.IsAvailable, Is.True, "without the feature declared the user is fine");

                ConfigException e = Assert.Throws<ConfigException>(() => SharedStoreConnection.Open(connection, SharedStoreFeatures.SingleUse, TimeProvider.System));

                Assert.That(e.Message, Does.Contain("single-use"));
                Assert.That(e.Message, Does.Not.Contain("halcyon:"), "a family, never a key");
                Assert.That(e.ToString(), Does.Not.Contain(Canary));
            }
            finally
            {
                await server.DisposeAsync();
            }
        }

        [Test]
        [Category("Integration")]
        public async Task TheProbeNamesTheStringFamilyWhenTheServerRefusesAStringCommandEveryConnectionNeeds()
        {
            IContainer server = Servers.Build(Servers.Valkey, "--user", "limited", "on", ">" + Canary, "~*", "&*", "+@all", "-pexpireat", "-pttl");
            await server.StartAsync();
            try
            {
                string connection = Servers.ConnectionOf(server) + ",user=limited,password=" + Canary + Servers.Timeouts;

                ConfigException e = Assert.Throws<ConfigException>(() => SharedStoreConnection.Open(connection, SharedStoreFeatures.None, TimeProvider.System));

                Assert.That(e.Message, Does.Contain("strings"));
                Assert.That(e.Message, Does.Not.Contain("halcyon:"));
                Assert.That(e.ToString(), Does.Not.Contain(Canary));
            }
            finally
            {
                await server.DisposeAsync();
            }
        }
    }
}
