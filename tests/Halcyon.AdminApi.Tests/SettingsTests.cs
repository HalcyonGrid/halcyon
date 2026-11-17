using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.Configuration;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>The <c>[AdminApi]</c> section: defaults, every key, and what stops the API starting.</summary>
    [TestFixture]
    public sealed class SettingsTests
    {
        private const string Password = "s3cret-Pa55";

        private string m_directory;

        [SetUp]
        public void MakeDirectory()
        {
            m_directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "AdminApiSettings-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
        }

        [TearDown]
        public void RemoveDirectory()
        {
            Directory.Delete(m_directory, true);
        }

        private static AdminApiSettings Read(string toml, IDictionary environment = null)
        {
            IConfigSource source = TomlConfigSource.Parse(toml, "test.toml");
            if (environment != null)
                source.Merge(new EnvironmentConfigSource(environment));
            return AdminApiSettings.FromConfig(source, environment ?? new Hashtable());
        }

        private static string[] ProblemsOf(string toml, IDictionary environment = null)
        {
            return Read(toml, environment).Problems().ToArray();
        }

        [Test]
        public void TheDefaultsAreOffOnLoopbackAndFollowTheSharedStore()
        {
            AdminApiSettings settings = AdminApiSettings.FromConfig(new ConfigSource(), new Hashtable());

            Assert.That(settings.Enabled, Is.False);
            Assert.That(settings.Listen, Is.EqualTo("127.0.0.1:9701"));
            Assert.That(settings.Endpoint.IsLoopback, Is.True);
            Assert.That(settings.TlsEnabled, Is.False);
            Assert.That(settings.AllowedOrigins, Is.Empty);
            Assert.That(settings.TokenStoreKind, Is.EqualTo(TokenStoreKind.Auto));
            Assert.That(settings.SharedStore.IsConfigured, Is.False);
            Assert.That(settings.RemovedAdminMinGodLevel, Is.Null, "the removed setting is not there unless the configuration sets it");
            Assert.That(settings.SessionIdle, Is.EqualTo(TimeSpan.FromMinutes(60)));
            Assert.That(settings.SessionAbsolute, Is.EqualTo(TimeSpan.FromHours(12)));
            Assert.That(settings.Problems(), Is.Empty);
        }

        [Test]
        public void AnEmptySectionIsTheDefaults()
        {
            AdminApiSettings settings = Read("[AdminApi]\n");

            Assert.That(settings.Enabled, Is.False);
            Assert.That(settings.Listen, Is.EqualTo(AdminApiSettings.DefaultListen));
            Assert.That(settings.Problems(), Is.Empty);
        }

        [Test]
        public void EveryKeyIsRead()
        {
            string certificate = Path.Combine(m_directory, "api.crt");
            string key = Path.Combine(m_directory, "api.key");
            File.WriteAllText(certificate, "not checked here");
            File.WriteAllText(key, "not checked here");

            AdminApiSettings settings = Read(
                "[AdminApi]\n" +
                "enabled = true\n" +
                "listen = \"0.0.0.0:9800\"\n" +
                "tls_certificate = '" + certificate + "'\n" +
                "tls_key = '" + key + "'\n" +
                "allowed_origins = [\"https://admin.example.org\", \"http://localhost:8080\"]\n" +
                "token_store = \"resp\"\n" +
                "session_idle_minutes = 15\n" +
                "session_absolute_hours = 4\n" +
                "[SharedStore]\n" +
                "connection = \"valkey:6379\"\n");

            Assert.That(settings.Enabled, Is.True);
            Assert.That(settings.Endpoint.Host, Is.EqualTo("0.0.0.0"));
            Assert.That(settings.Endpoint.Port, Is.EqualTo(9800));
            Assert.That(settings.TlsEnabled, Is.True);
            Assert.That(settings.TlsCertificate, Is.EqualTo(certificate));
            Assert.That(settings.TlsKey, Is.EqualTo(key));
            Assert.That(settings.NormalizedOrigins, Is.EqualTo(new[] { "https://admin.example.org", "http://localhost:8080" }));
            Assert.That(settings.TokenStoreKind, Is.EqualTo(TokenStoreKind.Resp));
            Assert.That(settings.SharedStore.EffectiveConnection(), Is.EqualTo("valkey:6379"));
            Assert.That(settings.SessionIdle, Is.EqualTo(TimeSpan.FromMinutes(15)));
            Assert.That(settings.SessionAbsolute, Is.EqualTo(TimeSpan.FromHours(4)));
            Assert.That(settings.Problems(), Is.Empty);
        }

        [Test]
        public void TheEnvironmentOverridesTheFile()
        {
            Hashtable environment = new Hashtable
            {
                { "HALCYON__ADMINAPI__ENABLED", "true" },
                { "HALCYON__ADMINAPI__LISTEN", "*:9701" },
            };

            AdminApiSettings settings = Read("[AdminApi]\nenabled = false\n", environment);

            Assert.That(settings.Enabled, Is.True);
            Assert.That(settings.Endpoint.IsAnyHost, Is.True);
            Assert.That(settings.Endpoint.IsLoopback, Is.False);
        }

        [TestCase("127.0.0.1:9701", "127.0.0.1", 9701, true)]
        [TestCase("localhost:9701", "localhost", 9701, true)]
        [TestCase("[::1]:9701", "::1", 9701, true)]
        [TestCase("[::]:9701", "::", 9701, false)]
        [TestCase("0.0.0.0:9701", "0.0.0.0", 9701, false)]
        [TestCase("*:9701", "*", 9701, false)]
        [TestCase("admin.example.org:443", "admin.example.org", 443, false)]
        [TestCase("127.0.0.1:0", "127.0.0.1", 0, true)]
        public void ListenAddressesParse(string text, string host, int port, bool loopback)
        {
            ListenEndpoint endpoint;
            string error;

            Assert.That(ListenEndpoint.TryParse(text, out endpoint, out error), Is.True, error);
            Assert.That(endpoint.Host, Is.EqualTo(host));
            Assert.That(endpoint.Port, Is.EqualTo(port));
            Assert.That(endpoint.IsLoopback, Is.EqualTo(loopback));
            Assert.That(endpoint.ToString(), Is.EqualTo(text));
        }

        [TestCase("")]
        [TestCase("9701")]
        [TestCase("127.0.0.1")]
        [TestCase("127.0.0.1:")]
        [TestCase(":9701")]
        [TestCase("127.0.0.1:65536")]
        [TestCase("127.0.0.1:-1")]
        [TestCase("127.0.0.1:port")]
        [TestCase("::1:9701")]
        [TestCase("[::1]9701")]
        [TestCase("[127.0.0.1]:9701")]
        [TestCase("http://127.0.0.1:9701")]
        [TestCase("bad host:9701")]
        public void BadListenAddressesAreProblems(string text)
        {
            string[] problems = ProblemsOf("[AdminApi]\nlisten = \"" + text + "\"\n");

            Assert.That(problems, Has.Exactly(1).StartsWith("[AdminApi] listen"));
        }

        [Test]
        public void AnUnknownTokenStoreIsAProblem()
        {
            Assert.That(ProblemsOf("[AdminApi]\ntoken_store = \"redis\"\n"), Has.Exactly(1).Contains("token_store \"redis\""));
        }

        [Test]
        public void ARespStoreWithNoSharedStoreIsAProblemThatNamesTheSection()
        {
            string[] problems = ProblemsOf("[AdminApi]\ntoken_store = \"resp\"\n");

            Assert.That(problems, Has.Exactly(1).Contains("no shared store is configured").And.Contains("[SharedStore] connection"));
        }

        [Test]
        public void AutoFollowsTheSharedStoreAndMemoryIgnoresIt()
        {
            Assert.That(Read("[AdminApi]\n").TokenStoreKind, Is.EqualTo(TokenStoreKind.Auto));
            Assert.That(Read("[AdminApi]\ntoken_store = \"auto\"\n").TokenStoreKind, Is.EqualTo(TokenStoreKind.Auto));
            Assert.That(Read("[AdminApi]\ntoken_store = \"Memory\"\n").TokenStoreKind, Is.EqualTo(TokenStoreKind.Memory));
            Assert.That(ProblemsOf("[AdminApi]\n[SharedStore]\nconnection = \"valkey:6379\"\n"), Is.Empty);

            // Forced to memory, a bad shared store is not this API's problem; the services that use it say so.
            string bad = "[AdminApi]\ntoken_store = \"memory\"\n[SharedStore]\nconnection = \"valkey:6379,password=" + Password + "\"\n";
            Assert.That(ProblemsOf(bad), Is.Empty);
            Assert.That(ProblemsOf(bad.Replace("\"memory\"", "\"auto\"")), Has.Exactly(1).Contains("HALCYON__SHAREDSTORE__CONNECTION"));
        }

        [Test]
        public void TheSharedStoreIsReadFromTheSameSource()
        {
            AdminApiSettings settings = Read("[AdminApi]\nenabled = true\n[SharedStore]\nconnection = \"valkey:6379\"\n");

            Assert.That(settings.SharedStore.IsConfigured, Is.True);
            Assert.That(settings.SharedStore.EffectiveConnection(), Is.EqualTo("valkey:6379"));
            Assert.That(settings.Problems(), Is.Empty);
        }

        [Test]
        public void APasswordInTheConnectionMustNotComeFromAFile()
        {
            string[] problems = ProblemsOf("[AdminApi]\ntoken_store = \"resp\"\n[SharedStore]\nconnection = \"valkey:6379,password=" + Password + "\"\n");

            Assert.That(problems, Has.Exactly(1).Contains("HALCYON__SHAREDSTORE__CONNECTION"));
            Assert.That(String.Join(" ", problems), Does.Not.Contain(Password));
        }

        [Test]
        public void APasswordInTheConnectionMayComeFromTheEnvironment()
        {
            Hashtable environment = new Hashtable
            {
                { "HALCYON__ADMINAPI__TOKEN_STORE", "resp" },
                { "halcyon__sharedstore__connection", "valkey:6379,password=" + Password },
            };

            AdminApiSettings settings = Read("[SharedStore]\nconnection = \"other:6379\"\n", environment);

            Assert.That(settings.Problems(), Is.Empty);
            Assert.That(settings.SharedStore.EffectiveConnection(), Is.EqualTo("valkey:6379,password=" + Password));
        }

        [Test]
        public void TheConnectionMayComeFromAFileOfItsOwn()
        {
            string path = Path.Combine(m_directory, "store-connection");
            File.WriteAllText(path, "valkey:6379,password=" + Password + "\n");

            AdminApiSettings settings = Read("[AdminApi]\ntoken_store = \"resp\"\n[SharedStore]\nconnection_file = '" + path + "'\n");

            Assert.That(settings.Problems(), Is.Empty);
            Assert.That(settings.SharedStore.EffectiveConnection(), Is.EqualTo("valkey:6379,password=" + Password));
        }

        [Test]
        public void AMissingConnectionFileIsAProblemThatNamesTheFile()
        {
            string path = Path.Combine(m_directory, "absent");

            string[] problems = ProblemsOf("[AdminApi]\ntoken_store = \"resp\"\n[SharedStore]\nconnection_file = '" + path + "'\n");

            Assert.That(problems, Has.Exactly(1).Contains(path));
        }

        [Test]
        public void BothConnectionSettingsAreAProblem()
        {
            string path = Path.Combine(m_directory, "store-connection");
            File.WriteAllText(path, "valkey:6379");

            string[] problems = ProblemsOf("[AdminApi]\ntoken_store = \"resp\"\n[SharedStore]\nconnection = \"valkey:6379\"\nconnection_file = '" + path + "'\n");

            Assert.That(problems, Has.Exactly(1).Contains("both set"));
        }

        [TestCase("resp_connection", "connection (HALCYON__SHAREDSTORE__CONNECTION)")]
        [TestCase("resp_connection_file", "connection_file")]
        public void TheRemovedRespSettingsStopTheApiAndNameTheirReplacement(string key, string replacement)
        {
            // Ignoring them would leave an operator thinking tokens are in Valkey while they are in memory (brief 34 decision 3).
            string[] problems = ProblemsOf("[AdminApi]\ntoken_store = \"resp\"\n" + key + " = \"valkey:6379\"\n[SharedStore]\nconnection = \"valkey:6379\"\n");

            Assert.That(problems, Has.Exactly(1).Contains(key + " is removed").And.Contains("[SharedStore] " + replacement));
        }

        [Test]
        public void TheRemovedRespSettingsFromTheEnvironmentAreAProblemToo()
        {
            Hashtable environment = new Hashtable { { "HALCYON__ADMINAPI__RESP_CONNECTION", "valkey:6379,password=" + Password } };

            string[] problems = ProblemsOf("[AdminApi]\n", environment);

            Assert.That(problems, Has.Exactly(1).Contains("resp_connection is removed"));
            Assert.That(String.Join(" ", problems), Does.Not.Contain(Password));
        }

        [TestCase("*")]
        [TestCase("admin.example.org")]
        [TestCase("ftp://admin.example.org")]
        [TestCase("https://admin.example.org/console")]
        [TestCase("https://admin.example.org/?a=b")]
        [TestCase("https://user@admin.example.org")]
        public void BadOriginsAreProblems(string origin)
        {
            string[] problems = ProblemsOf("[AdminApi]\nallowed_origins = [\"" + origin + "\"]\n");

            Assert.That(problems, Has.Exactly(1).StartsWith("[AdminApi] allowed_origins"));
        }

        [Test]
        public void OriginsAreNormalizedAsABrowserSendsThem()
        {
            AdminApiSettings settings = Read("[AdminApi]\nallowed_origins = \"HTTPS://Admin.Example.org:443/, https://admin.example.org, http://h:8080\"\n");

            Assert.That(settings.Problems(), Is.Empty);
            Assert.That(settings.NormalizedOrigins, Is.EqualTo(new[] { "https://admin.example.org", "http://h:8080" }));
        }

        [Test]
        public void AKeyWithoutACertificateIsAProblem()
        {
            Assert.That(ProblemsOf("[AdminApi]\ntls_key = \"api.key\"\n"), Has.Exactly(1).Contains("tls_certificate is not"));
        }

        [Test]
        public void AMissingCertificateIsAProblem()
        {
            string path = Path.Combine(m_directory, "absent.crt");

            Assert.That(ProblemsOf("[AdminApi]\ntls_certificate = '" + path + "'\n"), Has.Exactly(1).Contains(path));
        }

        [TestCase(0)]
        [TestCase(200)]
        [TestCase(256)]
        public void TheRemovedMinimumGodLevelIsReadAsRemovedAndIsNeverAProblem(int level)
        {
            // ADR 0036: access follows the scopes an account was granted. A configuration that still sets the key is told so once (AdminApiServer.FromConfig
            // logs it); the key does nothing and stops nothing from starting, whatever its value.
            AdminApiSettings settings = Read("[AdminApi]\nadmin_min_god_level = " + level + "\n");

            Assert.That(settings.RemovedAdminMinGodLevel, Is.EqualTo(level.ToString()));
            Assert.That(settings.Problems(), Is.Empty);
        }

        [Test]
        public void AConfigurationThatStillSetsTheRemovedMinimumGodLevelGetsOneWarningAndNoError()
        {
            using LogCapture log = new LogCapture();

            AdminApiServer server = AdminApiServer.FromConfig(TomlConfigSource.Parse("[AdminApi]\nenabled = false\nadmin_min_god_level = 200\n", "test.toml"), null);

            Assert.That(server, Is.Null, "the API is off here; the key is not what stops anything");
            Assert.That(log.Lines.Count(l => l.Contains("admin_min_god_level is removed")), Is.EqualTo(1));
            Assert.That(log.Lines.First(l => l.Contains("admin_min_god_level is removed")), Does.Contain("scopes an account was granted"));

            using LogCapture quiet = new LogCapture();
            AdminApiServer.FromConfig(TomlConfigSource.Parse("[AdminApi]\nenabled = false\n", "test.toml"), null);
            Assert.That(quiet.Lines, Has.None.Contains("admin_min_god_level"), "no warning without the key");
        }

        [Test]
        public void SessionLengthsBelowOneAreProblems()
        {
            string[] problems = ProblemsOf("[AdminApi]\nsession_idle_minutes = 0\nsession_absolute_hours = 0\n");

            Assert.That(problems, Has.Exactly(1).Contains("session_idle_minutes"));
            Assert.That(problems, Has.Exactly(1).Contains("session_absolute_hours"));
        }

        [Test]
        public void ADisabledApiIsNotStarted()
        {
            ConfigSource source = new ConfigSource();
            source.AddConfig("AdminApi").Set("listen", "not an address");

            Assert.That(AdminApiServer.FromConfig(source, null), Is.Null);
        }

        [Test]
        public void AnEnabledApiWithAProblemIsAStartUpError()
        {
            ConfigSource source = new ConfigSource();
            IConfig config = source.AddConfig("AdminApi");
            config.Set("enabled", true);
            config.Set("token_store", "resp");

            ConfigException error = Assert.Throws<ConfigException>(() => AdminApiServer.FromConfig(source, null));
            Assert.That(error.Message, Does.Contain("no shared store is configured"));
        }

        private sealed class Owned : IDisposable
        {
            public bool Disposed;

            public void Dispose()
            {
                Disposed = true;
            }
        }

        [Test]
        public void WhatTheGroupsHoldIsLetGoWhenNoServerStarts()
        {
            Owned off = new Owned();
            Assert.That(AdminApiServer.FromConfig(new ConfigSource(), new[] { new AdminApiRouteGroup("console", group => { }, off) }), Is.Null);
            Assert.That(off.Disposed, Is.True, "the API is off");

            ConfigSource broken = new ConfigSource();
            IConfig config = broken.AddConfig("AdminApi");
            config.Set("enabled", true);
            config.Set("token_store", "resp");
            Owned failed = new Owned();
            Assert.Throws<ConfigException>(() => AdminApiServer.FromConfig(broken, new[] { new AdminApiRouteGroup("console", group => { }, failed) }));
            Assert.That(failed.Disposed, Is.True, "the API cannot start");
        }

        [Test]
        public void WhatTheGroupsHoldIsDisposedWithTheServer()
        {
            Owned owned = new Owned();
            ApiServerFixture api = new ApiServerFixture(groups: new[] { new AdminApiRouteGroup("console", group => { }, owned) });
            Assert.That(owned.Disposed, Is.False);

            api.Dispose();

            Assert.That(owned.Disposed, Is.True);
        }
    }
}
