using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Configuration;
using NUnit.Framework;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// The lists a service built on the host is in, and the Compose entry's settings that the spike measured and that a careless edit would undo (brief 41 stage 1 item 5, decision 14). No Docker
    /// is needed: the files are read. The bridge is an <b>overlay</b> (<c>compose.phone.yaml</c>), not a service of the default grid, because a region cannot use both the built-in offline service
    /// and <c>OfflineMessageURL</c>; so the base grid's lists (the Compose file, the developer overlay, the editor entries) do not name it. The real server is exercised by <c>ImBridgeComposeTests</c>.
    /// </summary>
    [TestFixture]
    public class ImBridgeListsTests
    {
        private const string Digest = "sha256:ec5cf7bc85627fd9bde47309a34600d6c16895e9808807ec9ff57426f2508115";

        private static string Root()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            return directory.FullName;
        }

        private static string Read(params string[] path)
        {
            string file = Path.Combine(new[] { Root() }.Concat(path).ToArray());
            Assert.That(File.Exists(file), Is.True, "Missing: " + file);
            return File.ReadAllText(file);
        }

        [Test]
        public void TheBridgeIsInEveryListOfTheImageAndTheSolution()
        {
            Assert.That(Read("Halcyon.slnx"), Does.Contain("src/Halcyon.ImBridge/Halcyon.ImBridge.csproj").And.Contain("tests/Halcyon.ImBridge.Tests/Halcyon.ImBridge.Tests.csproj"));

            string dockerfile = Read("deploy", "docker", "Dockerfile");
            Assert.That(dockerfile, Does.Contain("imbridge:src/Halcyon.ImBridge/Halcyon.ImBridge.csproj"), "the build loop");
            Assert.That(dockerfile, Does.Contain("FROM runtime AS halcyon-imbridge"));
            Assert.That(dockerfile, Does.Contain("COPY --chown=1654:1654 bin/imbridge.sample.toml /app/imbridge.sample.toml"));
            Assert.That(dockerfile, Does.Contain("deploy/docker/log4net.imbridge.config /app/Halcyon.ImBridge.dll.config"));
            Assert.That(dockerfile, Does.Contain("EXPOSE 8011/tcp"));
            Assert.That(dockerfile, Does.Contain("ENV HALCYON_HEALTHCHECK_URL=http://127.0.0.1:8011/health/ready"));
            Assert.That(dockerfile, Does.Contain("[\"dotnet\", \"/app/Halcyon.ImBridge.dll\", \"--health-check\"]"));
            Assert.That(dockerfile, Does.Contain("ENTRYPOINT [\"dotnet\", \"/app/Halcyon.ImBridge.dll\"]"));
            Assert.That(File.Exists(Path.Combine(Root(), "deploy", "docker", "log4net.imbridge.config")), Is.True);

            string bake = Read("deploy", "docker", "docker-bake.hcl");
            Assert.That(bake, Does.Contain("target \"halcyon-imbridge\""));
            // Experimental and not a release artifact (brief 65, R9): the release group (the default) leaves the bridge out, and the "all" group, which the container tests build, has it.
            Assert.That(Regex.Match(bake, "group \"default\" \\{[^}]*\\}").Value, Does.Not.Contain("\"halcyon-imbridge\""));
            Assert.That(Regex.Match(bake, "group \"all\" \\{[^}]*\\}").Value, Does.Contain("\"halcyon-imbridge\""));
            Assert.That(Read(".dockerignore"), Does.Contain("!bin/imbridge.sample.toml"));
        }

        [Test]
        public void TheSampleIsTomlWithTheSectionTheProcessReadsAndNoSecretInIt()
        {
            ConfigSource sample = new TomlConfigSource(Path.Combine(Root(), "bin", "imbridge.sample.toml"));
            Assert.That(sample.Configs["ImBridge"], Is.Not.Null);

            // Every key the settings class reads is described in the sample (commented out, so each shows its default), and every secret says where it comes from.
            string text = Read("bin", "imbridge.sample.toml");
            foreach (string key in new[] { "port", "core_connection_string", "offline_secret", "grid_key", "offline_upstream", "service_avatar_id", "xmpp_domain", "xmpp_server_host", "xmpp_component_secret",
                "user_server_url", "grid_server_url", "rate_per_minute", "ping_interval_seconds", "account_state_cache_seconds" })
                Assert.That(text, Does.Contain(key), key);
            Assert.That(Regex.IsMatch(text, "(?m)^\\s*(token|core_connection_string|offline_secret|grid_key|xmpp_component_secret|xmpp_admin_password)\\s*="), Is.False, "a secret is never given a value in the sample");

            Assert.That(Read("docs", "configuration.md"), Does.Contain("## The instant-message bridge").And.Contain("`offline_upstream`"));
        }

        [Test]
        public void TheOverlayPinsEjabberdByDigestLimitsTheKernelSettingAndKeepsTheComponentAndApiListenersUnpublished()
        {
            string overlay = Read("deploy", "compose", "compose.phone.yaml");

            Assert.That(overlay, Does.Contain("image: ghcr.io/processone/ejabberd@" + Digest), "pinned by digest");
            Assert.That(overlay, Does.Not.Match("(?m)^\\s*image:\\s*\\S*:latest\\b"), "never latest");
            Assert.That(overlay, Does.Contain("net.ipv4.tcp_retries2: 5"), "the measured mitigation of the silent cut");
            Assert.That(overlay, Does.Contain("halcyon-imbridge:${HALCYON_TAG:-dev}"));
            Assert.That(overlay, Does.Contain("HALCYON__IMBRIDGE__TOKEN: ${HALCYON_IMBRIDGE_TOKEN:-halcyon-test-imbridge-token}"));
            Assert.That(overlay, Does.Contain("HALCYON__IMBRIDGE__ALLOW_TEST_TOKEN: ${HALCYON_ALLOW_TEST_TOKENS:-false}"), "strict by default, like the other services");
            Assert.That(overlay, Does.Contain("HALCYON__MESSAGING__OFFLINEMESSAGESERVICE: \"\""), "a region cannot use both the service and the URL");
            Assert.That(overlay, Does.Match("(?m)^  offlinemessages:\\s*\\n\\s+profiles:"), "the built-in offline message service is not run beside the bridge (the two are exclusive)");
            Assert.That(overlay, Does.Not.Contain("OFFLINE_UPSTREAM_TOKEN").And.Not.Contain("OFFLINE_UPSTREAM_URL"), "the bridge has no upstream to that service");
            Assert.That(Read("deploy", "compose", "config", "imbridge", "imbridge.toml"), Does.Contain("offline_upstream = \"none\""));
            Assert.That(overlay, Does.Contain("/offline-hook/"));
            Assert.That(overlay, Does.Contain("delete_old_messages"), "the scheduled queue cleanup");

            // What is published: the phone's client port and the invite page, and (TEST GRID ONLY, marked as such) the stand-in push service's listener; nothing else of the server's.
            string[] published = Regex.Matches(overlay, "(?m)^\\s*-\\s*\"\\$\\{HALCYON_BIND:-127\\.0\\.0\\.1\\}:[^\"]+\"").Select(m => m.Value).ToArray();
            Assert.That(published, Has.Length.EqualTo(3));
            Assert.That(String.Concat(published), Does.Contain(":5222\"").And.Contain(":5280\"").And.Contain(":5276\""));
            Assert.That(overlay, Does.Contain("TEST GRID ONLY: the listener of the stand-in push service"), "the third one is a test's and says so");
            Assert.That(String.Concat(published), Does.Not.Contain("5275").And.Not.Contain("5281").And.Not.Contain("8011"));
        }

        [Test]
        public void TheEjabberdConfigurationHasTheSettingsTheSpikeMeasuredAndNoneItRuledOut()
        {
            string yml = Read("deploy", "compose", "config", "ejabberd", "ejabberd.yml");

            Assert.That(yml, Does.Contain("TEST GRID ONLY"));
            Assert.That(Regex.IsMatch(yml, "(?m)^  mod_block_strangers:\\s*\\n    allow_local_users: false\\s*\\n    access: avatar_senders\\s*\\n    drop: true"), Is.True,
                "phone-to-phone refused, with the access rule that lets the component's own messages through");
            Assert.That(yml, Does.Contain("avatar_senders:").And.Contain("allow: avatar_component"));
            Assert.That(yml, Does.Contain("registration_timeout: infinity"));
            Assert.That(yml, Does.Contain("s2s_access: none"));
            Assert.That(yml, Does.Contain("token_expire_seconds: 600"));
            Assert.That(yml, Does.Contain("allow_modules:").And.Contain("mod_invites"));
            Assert.That(yml, Does.Contain("module: ejabberd_service"));

            // Push (XEP-0357) leaves the sender and the text out of the notification, and its keep-alive module has the stream management it needs.
            Assert.That(Regex.IsMatch(yml, "(?m)^  mod_push:\\s*\\n    include_sender: false\\s*\\n    include_body: \"New message\"\\s*\\n    notify_on: messages"), Is.True, "a push says only that something arrived: no sender, a fixed text");
            Assert.That(Regex.IsMatch(yml, "(?m)^  mod_push_keepalive:"), Is.True);
            Assert.That(Regex.IsMatch(yml, "(?m)^  mod_stream_mgmt:"), Is.True, "mod_push_keepalive needs it");

            // Each api_permissions entry for the two dedicated accounts lists one command, and nothing allows an ip range.
            Assert.That(yml, Does.Contain("- generate_invite_with_username").And.Contain("- delete_old_messages"));
            string permissions = yml.Substring(yml.IndexOf("api_permissions:", StringComparison.Ordinal), yml.IndexOf("\nshaper:", StringComparison.Ordinal) - yml.IndexOf("api_permissions:", StringComparison.Ordinal));
            Assert.That(Regex.IsMatch(permissions, "(?m)^\\s*ip:"), Is.False, "an ip entry in a who list is ORed with the credential and lets a whole range in with none");
            Assert.That(Regex.Matches(yml, "(?m)^\\s*what:").Count, Is.EqualTo(3), "console commands, the invite account, the cleanup account");

            // Rules out: no archive, no upload, no federation listener, no other module that stores messages.
            foreach (string absent in new[] { "mod_mam:", "mod_http_upload:", "mod_proxy65:", "mod_s2s_dialback:", "mod_muc:", "mod_pubsub:", "mod_mqtt:" })
                Assert.That(Regex.IsMatch(yml, "(?m)^  " + Regex.Escape(absent)), Is.False, absent + " is deliberately absent");
            Assert.That(Regex.IsMatch(yml, "(?m)^\\s*port:\\s*5269"), Is.False, "no server-to-server listener");

            // /api is on a listener of its own, not the one that serves the invite page.
            Match publicListener = Regex.Match(yml, "port: 5280[\\s\\S]*?(?=\\n  - port:|\\nacl:)");
            Assert.That(publicListener.Value, Does.Contain("/invites: mod_invites").And.Not.Contain("/api"));
            Match apiListener = Regex.Match(yml, "port: 5281[\\s\\S]*?(?=\\n  - port:|\\nacl:)");
            Assert.That(apiListener.Value, Does.Contain("/api: mod_http_api"));
        }

        [Test]
        public void TheDocsAndTheOverlayNameTheSameServerVersion()
        {
            Assert.That(Read("docs", "containers.md"), Does.Contain("ejabberd 26.09, pinned by digest"));
            Assert.That(Read("deploy", "compose", "compose.phone.yaml"), Does.Contain("ghcr.io/processone/ejabberd:26.09"));
        }
    }
}
