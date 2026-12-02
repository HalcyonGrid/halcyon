using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections;
using Halcyon.Configuration;
using Halcyon.ServiceHost;
using Halcyon.ServiceHost.Tests.Contract;
using log4net.Core;
using NUnit.Framework;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// <c>[ImBridge]</c> in <c>imbridge.toml</c> (brief 41 decision 13): every key has a default and a check, a mistake is a sentence naming the key and never repeating a secret, a number is
    /// read strictly, and there is no <c>enabled</c> key. The host's own settings tests cover the common keys; these are the bridge's.
    /// </summary>
    [TestFixture]
    public class ImBridgeSettingsTests
    {
        private static ImBridgeSettings Read(string toml)
        {
            ConfigSource source = TomlConfigSource.Parse(toml, "imbridge.toml");
            return ImBridgeSettings.FromConfig(source);
        }

        private static string[] Problems(ImBridgeSettings settings)
        {
            return settings.Problems().ToArray();
        }

        [Test]
        public void TheDefaultsAreTheDocumentedOnes()
        {
            ImBridgeSettings settings = new ImBridgeSettings();

            Assert.That(settings.Port, Is.EqualTo(8011));
            Assert.That(settings.InviteTtlSeconds, Is.EqualTo(600));
            Assert.That(settings.RatePerMinute, Is.EqualTo(20));
            Assert.That(settings.RatePerDay, Is.EqualTo(300));
            Assert.That(settings.NewRecipientsPerHour, Is.EqualTo(5));
            Assert.That(settings.PhoneCommandsPerHour, Is.EqualTo(3));
            Assert.That(settings.AccountStateCacheSeconds, Is.EqualTo(60));
            Assert.That(settings.ReconnectMinSeconds, Is.EqualTo(1));
            Assert.That(settings.ReconnectMaxSeconds, Is.EqualTo(30));
            Assert.That(settings.PingIntervalSeconds, Is.EqualTo(0), "off: with several copies the server routes the answer to one of them at random");
            Assert.That(settings.PingTimeoutSeconds, Is.EqualTo(5));
            Assert.That(settings.XmppComponentPort, Is.EqualTo(5275));
            Assert.That(settings.OfflineUpstream, Is.EqualTo("none"));
        }

        [Test]
        public void TheComponentDomainDefaultsToAvatarsDotTheXmppDomainAndAnExplicitOneWinsInLowerCase()
        {
            Assert.That(new ImBridgeSettings { XmppDomain = "Grid.Example" }.EffectiveComponentDomain, Is.EqualTo("avatars.grid.example"));
            Assert.That(new ImBridgeSettings { XmppDomain = "grid.example", XmppComponentDomain = "Bots.Grid.Example" }.EffectiveComponentDomain, Is.EqualTo("bots.grid.example"));
        }

        [Test]
        public void AValidSetOfSettingsHasNoProblem()
        {
            Assert.That(Problems(ImBridgeContractTests.Valid()), Is.Empty);
        }

        [Test]
        public void EverythingTheProcessNeedsIsNamedWhenItIsMissing()
        {
            string[] problems = Problems(new ImBridgeSettings { Token = "im-bridge-contract-test-token-01" });

            foreach (string key in new[] { "core_connection_string", "offline_secret", "grid_key", "service_avatar_id", "xmpp_domain", "xmpp_server_host", "xmpp_component_secret", "user_server_url", "grid_server_url" })
                Assert.That(problems, Has.Some.Contain(key), key);
        }

        [Test]
        public void TheOfflineSecretMustBeLongAndUrlSafeBecauseItIsAPathSegment()
        {
            ImBridgeSettings settings = ImBridgeContractTests.Valid();

            settings.OfflineSecret = "too-short";
            Assert.That(Problems(settings), Has.Some.Contain("offline_secret"));
            settings.OfflineSecret = "has a space in it and is long enough to pass the length check";
            Assert.That(Problems(settings), Has.Some.Contain("offline_secret"));
            settings.OfflineSecret = "has/a/slash/in/it/and/is/long/enough/to/pass/the/length/check";
            Assert.That(Problems(settings), Has.Some.Contain("offline_secret"));
            settings.OfflineSecret = "A-a_0.9~" + new string('x', 30);
            Assert.That(Problems(settings), Is.Empty);
        }

        [Test]
        public void AProblemNeverRepeatsASecret()
        {
            ImBridgeSettings settings = ImBridgeContractTests.Valid();
            settings.OfflineSecret = "short secret with spaces";
            settings.CoreConnectionString = "this is not a connection string; Password=hunter2-the-password";

            string text = String.Join("\n", Problems(settings));

            Assert.That(text, Does.Not.Contain("short secret"));
            Assert.That(text, Does.Not.Contain("hunter2"));
        }

        [Test]
        public void TheUpstreamModesAreNoneAndLegacy()
        {
            ImBridgeSettings settings = ImBridgeContractTests.Valid();

            settings.OfflineUpstream = "none";
            Assert.That(Problems(settings), Is.Empty);

            settings.OfflineUpstream = "legacy";
            Assert.That(Problems(settings), Has.Some.Contain("offline_upstream_url"), "legacy needs an address");
            settings.OfflineUpstreamUrl = "http://toolkit.example/offline";
            Assert.That(Problems(settings), Is.Empty);

            settings.OfflineUpstream = "sideways";
            Assert.That(Problems(settings), Has.Some.Contain("offline_upstream must be none or legacy"));
        }

        [Test]
        public void TheRemovedServiceModeIsOneClearProblemNamingTheKeyAndTheAllowedValues()
        {
            // The mode was dropped (the bridge and the built-in offline message service are exclusive): no alias, no silent fallback to none.
            ImBridgeSettings settings = Read("[ImBridge]\noffline_upstream = \"service\"\noffline_upstream_url = \"http://offline.example:8008\"\n");
            string[] problems = Problems(settings).Where(p => p.Contains("offline_upstream")).ToArray();

            Assert.That(problems, Has.Length.EqualTo(1), "one sentence, not one for each key that went with the mode: " + String.Join(" | ", problems));
            Assert.That(problems[0], Does.Contain("offline_upstream").And.Contain("\"service\"").And.Contain("none").And.Contain("legacy"));
            Assert.That(settings.OfflineUpstream, Is.EqualTo("service"), "read as written: the check refuses it, nothing rewrites it");
        }

        [Test]
        public void ASettingsFileThatStillSaysServiceStopsTheBridgeAtStartUpWithExitCodeOne()
        {
            Hashtable environment = new Hashtable { { "HALCYON__IMBRIDGE__TOKEN", "im-bridge-startup-test-token-0123" }, { "HALCYON__IMBRIDGE__OFFLINE_UPSTREAM", "service" },
                { "HALCYON__IMBRIDGE__OFFLINE_UPSTREAM_URL", "http://offline.example:8008" }, { "HALCYON__IMBRIDGE__LISTEN_ADDRESS", "127.0.0.1" }, { "HALCYON__IMBRIDGE__PORT", "0" } };
            foreach (KeyValuePair<string, string> pair in ImBridgeProcessContractTests.RequiredEnvironment())
                environment[pair.Key] = pair.Value;

            using (LogCapture log = new LogCapture())
            {
                int exit = ServiceProgram.Run(new[] { "-config=" + System.IO.Path.Combine(System.IO.Path.GetTempPath(), "imbridge-not-there-" + Guid.NewGuid().ToString("N") + ".toml") }, ImBridgeService.Definition,
                    new ServiceRunContext { Environment = environment, ConfigureLogging = false, HandleCrashes = false });

                Assert.That(exit, Is.EqualTo(ServiceExitCodes.BadConfiguration), log.Text());
                Assert.That(log.Lines(Level.Fatal), Has.Count.EqualTo(1), log.Text());
                Assert.That(log.Text(), Does.Contain("offline_upstream").And.Contain("none").And.Contain("legacy"));
            }
        }

        [Test]
        public void TheComponentDomainMustDifferFromThePhoneDomainAndBeAHostName()
        {
            ImBridgeSettings settings = ImBridgeContractTests.Valid();

            settings.XmppComponentDomain = "example.test";
            Assert.That(Problems(settings), Has.Some.Contain("must differ"));
            settings.XmppComponentDomain = "bad domain'><x";
            Assert.That(Problems(settings), Has.Some.Contain("xmpp_component_domain"));
        }

        [Test]
        public void ANumberIsReadStrictlyAndARangeIsEnforced()
        {
            ImBridgeSettings settings = Read("[ImBridge]\nrate_per_minute = \"abc\"\nping_interval_seconds = 1.5\n");

            Assert.That(Problems(settings), Has.Some.Contain("rate_per_minute"));
            Assert.That(Problems(settings), Has.Some.Contain("ping_interval_seconds"));

            ImBridgeSettings valid = ImBridgeContractTests.Valid();
            valid.RatePerMinute = 0;
            valid.ReconnectMinSeconds = 20;
            valid.ReconnectMaxSeconds = 10;
            string[] problems = Problems(valid);
            Assert.That(problems, Has.Some.Contain("rate_per_minute"));
            Assert.That(problems, Has.Some.Contain("reconnect_max_seconds"));
        }

        [Test]
        public void ThereIsNoEnabledKeyAndTheSecretsAreNamedForTheHostToRefuseInTheFile()
        {
            Assert.That(typeof(ImBridgeSettings).GetProperties().Select(p => p.Name), Has.None.EqualTo("Enabled"));
            Assert.That(ImBridgeService.Definition.SecretKeys, Is.SupersetOf(new[] { "core_connection_string", "offline_secret", "xmpp_component_secret", "xmpp_admin_password" }));
        }

        [Test]
        public void TheKeysAreReadFromToml()
        {
            ImBridgeSettings settings = Read("[ImBridge]\nport = 8111\nxmpp_domain = \"grid.example\"\nxmpp_server_host = \"xmpp\"\nxmpp_component_port = 5276\nservice_avatar_id = \"11111111-2222-3333-4444-555555555555\"\n"
                + "user_server_url = \"http://u:8002\"\ngrid_server_url = \"http://g:8003\"\nrate_per_day = 100\nping_interval_seconds = 0\n");

            Assert.That(settings.Port, Is.EqualTo(8111));
            Assert.That(settings.XmppDomain, Is.EqualTo("grid.example"));
            Assert.That(settings.XmppServerHost, Is.EqualTo("xmpp"));
            Assert.That(settings.XmppComponentPort, Is.EqualTo(5276));
            Assert.That(settings.UserServerUrl, Is.EqualTo("http://u:8002"));
            Assert.That(settings.RatePerDay, Is.EqualTo(100));
            Assert.That(settings.PingIntervalSeconds, Is.EqualTo(0));
        }
    }
}
