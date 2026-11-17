using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Configuration;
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

            foreach (string key in new[] { "core_connection_string", "offline_secret", "service_avatar_id", "xmpp_domain", "xmpp_server_host", "xmpp_component_secret", "user_server_url", "grid_server_url" })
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
        public void TheUpstreamModesAreNoneLegacyAndService()
        {
            ImBridgeSettings settings = ImBridgeContractTests.Valid();

            settings.OfflineUpstream = "legacy";
            Assert.That(Problems(settings), Has.Some.Contain("offline_upstream_url"), "legacy needs an address");
            settings.OfflineUpstreamUrl = "http://toolkit.example/offline";
            Assert.That(Problems(settings), Is.Empty);

            settings.OfflineUpstream = "service";
            settings.OfflineUpstreamUrl = String.Empty;
            Assert.That(Problems(settings), Has.Some.Contain("offline_upstream_url"), "service needs the service's address");
            settings.OfflineUpstreamUrl = "http://offline.example:8008";
            string[] noToken = Problems(settings);
            Assert.That(noToken, Has.Some.Contain("offline_upstream_token"), "and its token: the service refuses every call without one");
            Assert.That(noToken, Has.None.Contain("not built"));
            settings.OfflineUpstreamToken = "the-service-token-for-the-test-0123";
            Assert.That(Problems(settings), Is.Empty);

            settings.OfflineUpstream = "sideways";
            Assert.That(Problems(settings), Has.Some.Contain("offline_upstream must be"));
        }

        [Test]
        public void TheServiceUpstreamTokenIsASecretFromTheEnvironmentOrAFileAndNeverFromTheSettingsFile()
        {
            string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "imbridge-upstream-token-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            try
            {
                string file = System.IO.Path.Combine(directory, "upstream-token");
                System.IO.File.WriteAllText(file, "token-from-a-file-0123456789\n");

                ImBridgeSettings settings = Read("[ImBridge]\noffline_upstream = \"service\"\noffline_upstream_url = \"http://offline.example:8008\"\noffline_upstream_token_file = \"" + file + "\"\n");

                Assert.That(settings.OfflineUpstreamToken, Is.EqualTo("token-from-a-file-0123456789"), "read from the file, the trailing newline gone");
                Assert.That(ImBridgeService.Definition.SecretKeys, Does.Contain("offline_upstream_token"));
            }
            finally
            {
                System.IO.Directory.Delete(directory, true);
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
            Assert.That(ImBridgeService.Definition.SecretKeys, Is.SupersetOf(new[] { "core_connection_string", "offline_secret", "xmpp_component_secret", "xmpp_admin_password", "offline_upstream_token" }));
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
