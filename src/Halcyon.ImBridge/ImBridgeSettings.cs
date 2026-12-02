using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Halcyon.Configuration;
using Halcyon.ServiceHost;

namespace Halcyon.ImBridge
{
    /// <summary>
    /// What <c>imbridge.toml</c> says (brief 41 decision 13), read through Halcyon.Configuration (ADR 0016), so <c>HALCYON__IMBRIDGE__TOKEN</c> and the other
    /// environment variables override the file. The keys every service has come from <see cref="ServiceSettings"/>. Every secret (the token, the connection
    /// string, the secret in the offline URL, the component secret, the invite API password) is accepted only from the environment or
    /// from the file its <c>_file</c> key names, never from <c>imbridge.toml</c> (<see cref="ImBridgeService.Definition"/> lists them in <c>SecretKeys</c>). There
    /// is no <c>enabled</c> key: a grid turns the feature off by not starting the process. Every number is read strictly and has a range. The names are provisional.
    /// </summary>
    public sealed class ImBridgeSettings : ServiceSettings
    {
        public const string SectionName = "ImBridge";

        /// <summary>The port the regions call (8011: 8009 is the grid pages and 8010 is the Aperture balancer overlay). Internal, never published.</summary>
        public const int DefaultPort = 8011;

        /// <summary>The fixed first segment of the region's two offline URLs. A region is given <c>http://bridge:8011/offline-hook/&lt;secret&gt;</c> and appends the rest.</summary>
        public const string HookPrefix = "/offline-hook/";

        /// <summary>The shortest secret in the offline URL (32 URL-safe characters, brief 41 decision 4).</summary>
        public const int MinimumOfflineSecretLength = 32;

        private static readonly Regex Host = new Regex("^[a-z0-9]([a-z0-9.-]{0,251}[a-z0-9])?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex UrlSafe = new Regex("^[A-Za-z0-9._~-]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public ImBridgeSettings() : base(SectionName, DefaultPort)
        {
        }

        /// <summary>The bridge's own address as the grid names it, for the log (<c>public_url</c>). Nothing hands it to a viewer in stage 1.</summary>
        public string PublicUrl { get; set; } = String.Empty;

        /// <summary>The MySQL connection string of the grid's core database: <c>im_links</c>, <c>mutelist</c> and <c>users</c>. A secret (environment or <c>core_connection_string_file</c>).</summary>
        public string CoreConnectionString { get; set; } = String.Empty;

        /// <summary>The secret path segment of the region's offline URL (<c>offline_secret</c> or <c>offline_secret_file</c>), 32 or more URL-safe characters. Never logged.</summary>
        public string OfflineSecret { get; set; } = String.Empty;

        /// <summary>The grid key (the regions' <c>[Network] grid_send_key</c>): the bridge sends it as the <c>Authorization</c> header of its <c>grid_instant_message</c> calls, which a region refuses without it (handoff brief 64 stage a). A secret (environment <c>HALCYON__IMBRIDGE__GRID_KEY</c> or <c>grid_key_file</c>); required: a bridge without it does not start, because every region would refuse its messages.</summary>
        public string GridKey { get; set; } = String.Empty;

        /// <summary>
        /// What happens to an offline message the bridge does not consume: <c>none</c> (it is not stored) or <c>legacy</c> (it is relayed to a store that speaks the legacy offline protocol, the
        /// website toolkit's page or an operator's own). There is no mode for Halcyon's built-in offline message service: the bridge and that service are exclusive on a grid
        /// (ADR messaging/0001 amendment 5), and <c>service</c>, which was that mode, is refused at start-up.
        /// </summary>
        public string OfflineUpstream { get; set; } = "none";

        /// <summary>The upstream's base address for <c>legacy</c>: the toolkit's page or the operator's own store.</summary>
        public string OfflineUpstreamUrl { get; set; } = String.Empty;

        /// <summary>The account of the service avatar, an ordinary account that never logs in (<c>service_avatar_id</c>).</summary>
        public string ServiceAvatarId { get; set; } = String.Empty;

        /// <summary>The phone accounts' domain (<c>xmpp_domain</c>).</summary>
        public string XmppDomain { get; set; } = String.Empty;

        /// <summary>The domain the bridge answers for (<c>xmpp_component_domain</c>); <c>avatars.</c> and <see cref="XmppDomain"/> when not set.</summary>
        public string XmppComponentDomain { get; set; } = String.Empty;

        /// <summary>The XMPP server's host (<c>xmpp_server_host</c>), reached on the private network.</summary>
        public string XmppServerHost { get; set; } = String.Empty;

        /// <summary>The component listener's port (<c>xmpp_component_port</c>, 5275).</summary>
        public int XmppComponentPort { get; set; } = 5275;

        /// <summary>The component listener's secret. A secret (environment or <c>xmpp_component_secret_file</c>).</summary>
        public string XmppComponentSecret { get; set; } = String.Empty;

        /// <summary>The server's HTTP API for invites (<c>xmpp_admin_api_url</c>); used from stage 1 session B.</summary>
        public string XmppAdminApiUrl { get; set; } = String.Empty;

        /// <summary>The dedicated invite account's name (<c>xmpp_admin_user</c>).</summary>
        public string XmppAdminUser { get; set; } = String.Empty;

        /// <summary>The dedicated invite account's password. A secret.</summary>
        public string XmppAdminPassword { get; set; } = String.Empty;

        /// <summary>The user server's address (<c>user_server_url</c>); this process's address must be one it trusts (docs/in-world-messaging.md).</summary>
        public string UserServerUrl { get; set; } = String.Empty;

        /// <summary>The grid server's address (<c>grid_server_url</c>).</summary>
        public string GridServerUrl { get; set; } = String.Empty;

        /// <summary>How long a pairing invite lives (<c>invite_ttl_seconds</c>, 600).</summary>
        public int InviteTtlSeconds { get; set; } = 600;

        /// <summary>IMs a linked account may send a minute (<c>rate_per_minute</c>, 20).</summary>
        public int RatePerMinute { get; set; } = 20;

        /// <summary>IMs a linked account may send a day (<c>rate_per_day</c>, 300).</summary>
        public int RatePerDay { get; set; } = 300;

        /// <summary>Recipients a linked account may message for the first time in an hour (<c>new_recipients_per_hour</c>, 5).</summary>
        public int NewRecipientsPerHour { get; set; } = 5;

        /// <summary><c>phone</c> commands an avatar may send an hour (<c>phone_commands_per_hour</c>, 3).</summary>
        public int PhoneCommandsPerHour { get; set; } = 3;

        /// <summary>
        /// <c>phone</c> commands that make an invite an hour from one source address (<c>pairing_flood_per_hour</c>, 60): what the bridge sees of the caller of <c>SaveMessage</c>, a region's
        /// address (a proxy's, behind one). A ceiling on how fast any set of avatars can make the XMPP server issue invites.
        /// </summary>
        public int PairingFloodPerHour { get; set; } = 60;

        /// <summary><c>status</c>, <c>unlink</c> and <c>help</c> (and any other word) to the service avatar an avatar may send a minute (<c>command_rate_per_minute</c>, 20); the rest are dropped without a reply.</summary>
        public int CommandRatePerMinute { get; set; } = 20;

        /// <summary>IMs one avatar may send one linked phone a minute (<c>inbound_rate_per_pair_per_minute</c>, 30); the rest are dropped silently.</summary>
        public int InboundRatePerPairPerMinute { get; set; } = 30;

        /// <summary>IMs one linked phone may be sent a minute by all avatars together (<c>inbound_rate_per_recipient_per_minute</c>, 120); the rest are dropped silently.</summary>
        public int InboundRatePerRecipientPerMinute { get; set; } = 120;

        /// <summary>How often each copy sweeps expired pending links and revokes links of blocked accounts (<c>sweep_interval_seconds</c>, 60).</summary>
        public int SweepIntervalSeconds { get; set; } = 60;

        /// <summary>
        /// The grid's shared store (<c>[SharedStore]</c>, brief 34): when it is configured the rate counters live there and one bound holds for every copy; with none they are in this
        /// copy's memory and the bound is the limit times the number of copies.
        /// </summary>
        public Halcyon.SharedStore.SharedStoreSettings SharedStore { get; set; } = new Halcyon.SharedStore.SharedStoreSettings();

        /// <summary>How often each copy asks which friends of linked residents are online (<c>presence_poll_seconds</c>, 30; 0 is off).</summary>
        public int PresencePollSeconds { get; set; } = 30;

        /// <summary>Presence requests (a subscribe or a probe) a phone account may make a minute (<c>presence_requests_per_minute</c>, 120); the rest are ignored.</summary>
        public int PresenceRequestsPerMinute { get; set; } = 120;

        /// <summary>TCP keep-alive time on the XMPP stream's socket (<c>tcp_keepalive_seconds</c>, 30; 0 is off).</summary>
        public int TcpKeepAliveSeconds { get; set; } = 30;

        /// <summary>How long an account-state answer is kept (<c>account_state_cache_seconds</c>, 60): the bound on how long a blocked account keeps sending.</summary>
        public int AccountStateCacheSeconds { get; set; } = 60;

        /// <summary>The first wait after a lost stream (<c>reconnect_min_seconds</c>, 1).</summary>
        public int ReconnectMinSeconds { get; set; } = 1;

        /// <summary>The longest wait between attempts (<c>reconnect_max_seconds</c>, 30).</summary>
        public int ReconnectMaxSeconds { get; set; } = 30;

        /// <summary>
        /// How often the stream pings the server (<c>ping_interval_seconds</c>; <b>0, off, by default</b>). A ping is answered, but ejabberd routes the answer (like every stanza for the component's
        /// domain) to <b>one of the connections at random</b>, so with N copies connected the answer comes back to the one that asked with probability 1/N and the others drop a healthy
        /// connection for a missing answer (measured with two copies: a drop every few pings). It is only right with exactly one copy; docs/in-world-messaging.md 12.4.
        /// </summary>
        public int PingIntervalSeconds { get; set; } = 0;

        /// <summary>How long a ping may go unanswered (<c>ping_timeout_seconds</c>, 5).</summary>
        public int PingTimeoutSeconds { get; set; } = 5;

        /// <summary>The component domain, with its default filled in.</summary>
        public string EffectiveComponentDomain
        {
            get { return String.IsNullOrWhiteSpace(XmppComponentDomain) ? "avatars." + XmppDomain.Trim().ToLowerInvariant() : XmppComponentDomain.Trim().ToLowerInvariant(); }
        }

        public static ImBridgeSettings FromConfig(IConfigSource source)
        {
            ImBridgeSettings settings = new ImBridgeSettings();
            settings.ReadFrom(source);
            return settings;
        }

        public override void ReadFrom(IConfigSource source)
        {
            base.ReadFrom(source);

            SharedStore = Halcyon.SharedStore.SharedStoreSettings.FromConfig(source);

            IConfig config = source.Configs[SectionName];
            if (config == null)
                return;

            PublicUrl = config.GetString("public_url", PublicUrl);
            CoreConnectionString = ReadSecret(config, "core_connection_string", CoreConnectionString);
            OfflineSecret = ReadSecret(config, "offline_secret", OfflineSecret);
            GridKey = ReadSecret(config, "grid_key", GridKey);
            OfflineUpstream = config.GetString("offline_upstream", OfflineUpstream).Trim().ToLowerInvariant();
            OfflineUpstreamUrl = config.GetString("offline_upstream_url", OfflineUpstreamUrl);
            ServiceAvatarId = config.GetString("service_avatar_id", ServiceAvatarId);
            XmppDomain = config.GetString("xmpp_domain", XmppDomain);
            XmppComponentDomain = config.GetString("xmpp_component_domain", XmppComponentDomain);
            XmppServerHost = config.GetString("xmpp_server_host", XmppServerHost);
            XmppComponentPort = ReadInt(config, "xmpp_component_port", XmppComponentPort);
            XmppComponentSecret = ReadSecret(config, "xmpp_component_secret", XmppComponentSecret);
            XmppAdminApiUrl = config.GetString("xmpp_admin_api_url", XmppAdminApiUrl);
            XmppAdminUser = config.GetString("xmpp_admin_user", XmppAdminUser);
            XmppAdminPassword = ReadSecret(config, "xmpp_admin_password", XmppAdminPassword);
            UserServerUrl = config.GetString("user_server_url", UserServerUrl);
            GridServerUrl = config.GetString("grid_server_url", GridServerUrl);
            InviteTtlSeconds = ReadInt(config, "invite_ttl_seconds", InviteTtlSeconds);
            RatePerMinute = ReadInt(config, "rate_per_minute", RatePerMinute);
            RatePerDay = ReadInt(config, "rate_per_day", RatePerDay);
            NewRecipientsPerHour = ReadInt(config, "new_recipients_per_hour", NewRecipientsPerHour);
            PhoneCommandsPerHour = ReadInt(config, "phone_commands_per_hour", PhoneCommandsPerHour);
            PairingFloodPerHour = ReadInt(config, "pairing_flood_per_hour", PairingFloodPerHour);
            SweepIntervalSeconds = ReadInt(config, "sweep_interval_seconds", SweepIntervalSeconds);
            CommandRatePerMinute = ReadInt(config, "command_rate_per_minute", CommandRatePerMinute);
            InboundRatePerPairPerMinute = ReadInt(config, "inbound_rate_per_pair_per_minute", InboundRatePerPairPerMinute);
            InboundRatePerRecipientPerMinute = ReadInt(config, "inbound_rate_per_recipient_per_minute", InboundRatePerRecipientPerMinute);
            PresencePollSeconds = ReadInt(config, "presence_poll_seconds", PresencePollSeconds);
            PresenceRequestsPerMinute = ReadInt(config, "presence_requests_per_minute", PresenceRequestsPerMinute);
            AccountStateCacheSeconds = ReadInt(config, "account_state_cache_seconds", AccountStateCacheSeconds);
            ReconnectMinSeconds = ReadInt(config, "reconnect_min_seconds", ReconnectMinSeconds);
            ReconnectMaxSeconds = ReadInt(config, "reconnect_max_seconds", ReconnectMaxSeconds);
            PingIntervalSeconds = ReadInt(config, "ping_interval_seconds", PingIntervalSeconds);
            PingTimeoutSeconds = ReadInt(config, "ping_timeout_seconds", PingTimeoutSeconds);
            TcpKeepAliveSeconds = ReadInt(config, "tcp_keepalive_seconds", TcpKeepAliveSeconds);
        }

        public override IEnumerable<string> Problems()
        {
            foreach (string problem in base.Problems())
                yield return problem;

            if (String.IsNullOrWhiteSpace(CoreConnectionString))
                yield return "[ImBridge] core_connection_string is not set (set " + EnvironmentName("core_connection_string") + ", or core_connection_string_file to a file that holds it).";
            else if (!IsAConnectionString(CoreConnectionString))
                yield return "[ImBridge] core_connection_string is not a valid MySQL connection string (key=value pairs separated by semicolons).";

            if (String.IsNullOrEmpty(OfflineSecret))
                yield return "[ImBridge] offline_secret is not set (set " + EnvironmentName("offline_secret") + ", or offline_secret_file to a file that holds it: "
                    + MinimumOfflineSecretLength + " or more URL-safe random characters, the path segment of the regions' OfflineMessageURL).";
            else if (OfflineSecret.Length < MinimumOfflineSecretLength || !UrlSafe.IsMatch(OfflineSecret))
                yield return "[ImBridge] offline_secret must be " + MinimumOfflineSecretLength + " or more characters of A-Z a-z 0-9 - . _ ~ (it is a path segment in a URL).";

            // The regions refuse an instant message without the grid key (handoff brief 64 stage a), so a bridge without it would start and then deliver nothing: it does not start.
            if (String.IsNullOrWhiteSpace(GridKey) || Halcyon.Framework.GridKeySettings.IsDefault(GridKey))
                yield return "[ImBridge] grid_key is not set, or is the literal null (set " + EnvironmentName("grid_key") + ", or grid_key_file to a file that holds it: the grid key, the regions' [Network] grid_send_key). "
                    + "Without it every region refuses the bridge's instant messages.";

            switch (OfflineUpstream)
            {
                case "none":
                    break;
                case "legacy":
                    if (!IsHttpUrl(OfflineUpstreamUrl))
                        yield return "[ImBridge] offline_upstream_url must be an http or https address when offline_upstream is legacy.";
                    break;
                case "service":
                    yield return "[ImBridge] offline_upstream = \"service\" is no longer a mode: the bridge and the built-in offline message service are exclusive on a grid, so the bridge does not call it. "
                        + "The allowed values are none and legacy (legacy takes offline_upstream_url: your own store, or the website toolkit's page).";
                    break;
                default:
                    yield return "[ImBridge] offline_upstream must be none or legacy.";
                    break;
            }

            if (!Guid.TryParse(ServiceAvatarId, out Guid avatar) || avatar == Guid.Empty)
                yield return "[ImBridge] service_avatar_id must be the id (a UUID) of the service avatar's account.";

            if (!IsHostName(XmppDomain))
                yield return "[ImBridge] xmpp_domain must be the phone accounts' domain (letters, digits, dots and hyphens).";
            if (!IsHostName(EffectiveComponentDomain))
                yield return "[ImBridge] xmpp_component_domain must be a domain name (letters, digits, dots and hyphens); the default is avatars. and xmpp_domain.";
            if (String.Equals(EffectiveComponentDomain, XmppDomain.Trim(), StringComparison.OrdinalIgnoreCase))
                yield return "[ImBridge] xmpp_component_domain must differ from xmpp_domain.";
            if (!IsHostName(XmppServerHost))
                yield return "[ImBridge] xmpp_server_host must be the XMPP server's host name or address.";
            if (String.IsNullOrEmpty(XmppComponentSecret))
                yield return "[ImBridge] xmpp_component_secret is not set (set " + EnvironmentName("xmpp_component_secret") + ", or xmpp_component_secret_file to a file that holds it).";

            if (!IsHttpUrl(UserServerUrl))
                yield return "[ImBridge] user_server_url must be the user server's http or https address.";
            if (!IsHttpUrl(GridServerUrl))
                yield return "[ImBridge] grid_server_url must be the grid server's http or https address.";
            if (!String.IsNullOrWhiteSpace(PublicUrl) && !IsHttpUrl(PublicUrl))
                yield return "[ImBridge] public_url must be an http or https address.";
            if (!String.IsNullOrWhiteSpace(XmppAdminApiUrl) && !IsHttpUrl(XmppAdminApiUrl))
                yield return "[ImBridge] xmpp_admin_api_url must be an http or https address.";

            foreach (string problem in Range("xmpp_component_port", XmppComponentPort, 1, 65535))
                yield return problem;
            foreach (string problem in Range("invite_ttl_seconds", InviteTtlSeconds, 60, 86400))
                yield return problem;
            foreach (string problem in Range("rate_per_minute", RatePerMinute, 1, 10000))
                yield return problem;
            foreach (string problem in Range("rate_per_day", RatePerDay, 1, 1000000))
                yield return problem;
            foreach (string problem in Range("new_recipients_per_hour", NewRecipientsPerHour, 1, 10000))
                yield return problem;
            foreach (string problem in Range("phone_commands_per_hour", PhoneCommandsPerHour, 1, 1000))
                yield return problem;
            foreach (string problem in Range("pairing_flood_per_hour", PairingFloodPerHour, 1, 100000))
                yield return problem;
            foreach (string problem in Range("sweep_interval_seconds", SweepIntervalSeconds, 5, 86400))
                yield return problem;
            foreach (string problem in Range("command_rate_per_minute", CommandRatePerMinute, 1, 10000))
                yield return problem;
            foreach (string problem in Range("inbound_rate_per_pair_per_minute", InboundRatePerPairPerMinute, 1, 10000))
                yield return problem;
            foreach (string problem in Range("inbound_rate_per_recipient_per_minute", InboundRatePerRecipientPerMinute, 1, 100000))
                yield return problem;
            if (PresencePollSeconds != 0)
            {
                foreach (string problem in Range("presence_poll_seconds", PresencePollSeconds, 5, 3600))
                    yield return problem + " (0 turns presence off.)";
            }
            foreach (string problem in Range("presence_requests_per_minute", PresenceRequestsPerMinute, 1, 10000))
                yield return problem;
            foreach (string problem in SharedStore.Problems())
                yield return problem;
            bool anyInviteSetting = !String.IsNullOrWhiteSpace(XmppAdminApiUrl) || !String.IsNullOrWhiteSpace(XmppAdminUser) || !String.IsNullOrEmpty(XmppAdminPassword);
            if (anyInviteSetting && (String.IsNullOrWhiteSpace(XmppAdminApiUrl) || String.IsNullOrWhiteSpace(XmppAdminUser) || String.IsNullOrEmpty(XmppAdminPassword)))
                yield return "[ImBridge] xmpp_admin_api_url, xmpp_admin_user and xmpp_admin_password go together (set all three, or none: the phone command then says pairing is not set up).";
            foreach (string problem in Range("account_state_cache_seconds", AccountStateCacheSeconds, 0, 3600))
                yield return problem;
            foreach (string problem in Range("reconnect_min_seconds", ReconnectMinSeconds, 1, 300))
                yield return problem;
            foreach (string problem in Range("reconnect_max_seconds", ReconnectMaxSeconds, 1, 3600))
                yield return problem;
            if (ReconnectMaxSeconds < ReconnectMinSeconds)
                yield return "[ImBridge] reconnect_max_seconds must not be less than reconnect_min_seconds.";
            foreach (string problem in Range("ping_interval_seconds", PingIntervalSeconds, 0, 3600))
                yield return problem;
            foreach (string problem in Range("ping_timeout_seconds", PingTimeoutSeconds, 1, 300))
                yield return problem;
            if (TcpKeepAliveSeconds != 0)
            {
                foreach (string problem in Range("tcp_keepalive_seconds", TcpKeepAliveSeconds, 5, 3600))
                    yield return problem + " (0 turns it off.)";
            }
        }

        private static bool IsHostName(string value)
        {
            return !String.IsNullOrWhiteSpace(value) && Host.IsMatch(value.Trim().ToLowerInvariant());
        }

        private static bool IsHttpUrl(string value)
        {
            return Uri.TryCreate(value, UriKind.Absolute, out Uri uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && !String.IsNullOrEmpty(uri.Host);
        }

        /// <summary>Whether MySqlConnector can read it. The builder's own message quotes the text it did not understand, so it is not repeated.</summary>
        private static bool IsAConnectionString(string text)
        {
            try
            {
                new MySqlConnector.MySqlConnectionStringBuilder(text);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private static IEnumerable<string> Range(string key, int value, int minimum, int maximum)
        {
            if (value < minimum || value > maximum)
                yield return "[" + SectionName + "] " + key + " must be from " + minimum + " to " + maximum + ".";
        }
    }
}
