using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Halcyon.Configuration;
using Halcyon.ServiceHost;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Services;

namespace Halcyon.GridPages
{
    /// <summary>One service the status page polls: a short name and the address of its <c>/health/ready</c>.</summary>
    public sealed record StatusServiceEntry(string Name, string HealthUrl);

    /// <summary>
    /// What <c>gridpages.toml</c> says (brief 39 decision 6 and stage 1 item 1), read through Halcyon.Configuration (ADR 0016), so
    /// <c>HALCYON__GRIDPAGES__KEY</c> variables override the file. The keys every service has (<c>listen_address</c>, <c>port</c>, <c>token</c> or
    /// <c>token_file</c>, <c>token_previous</c>, <c>shutdown_drain_seconds</c>, <c>behind_tls_proxy</c>) come from <see cref="ServiceSettings"/>.
    /// The token and the connection string are secrets: only the environment or a file they name. There is no <c>enabled</c> key: a grid turns the
    /// pages off by not starting the process (and by not setting <c>public_url</c>). Every number is read strictly and has a range.
    /// </summary>
    public sealed class GridPagesSettings : ServiceSettings
    {
        public const string SectionName = "GridPages";

        /// <summary>The port viewers and browsers reach the pages on (behind the grid's proxy, ADR 0032). Public: the one port of the grid a browser sees.</summary>
        public const int DefaultPort = 8009;

        private static readonly Regex ServiceName = new Regex("^[A-Za-z0-9._-]{1,32}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly List<StatusServiceEntry> m_services = new List<StatusServiceEntry>();
        private readonly List<string> m_serviceProblems = new List<string>();
        private string m_publicUrlProblem;
        private string m_loginUrlProblem;
        private string m_accountServiceUrlProblem;
        private string m_trustedProxiesProblem;

        public GridPagesSettings() : base(SectionName, DefaultPort)
        {
            ContentDir = Path.Combine(Util.configDir(), "pages");
        }

        /// <summary>
        /// The address viewers reach the process at (the balancer's, no trailing slash); the user server and the simulators publish the five page addresses
        /// from it (<see cref="GridPagesUrls"/>). Empty is allowed here: the process serves the same pages either way, and its own links are relative.
        /// </summary>
        public string PublicUrl { get; set; } = String.Empty;

        /// <summary>What the grid calls itself on its pages: <c>grid_name</c>, else <c>[GridInfo] gridname</c>, else empty ("this grid").</summary>
        public string GridName { get; set; } = String.Empty;

        /// <summary>Where a resident asks the operator, shown on the about and help pages only when set (<c>contact</c>).</summary>
        public string Contact { get; set; } = String.Empty;

        /// <summary>The login address of the grid, shown on the about and help pages only when set (<c>login_url</c>).</summary>
        public string LoginUrl { get; set; } = String.Empty;

        /// <summary>The folder the page files are read from, read-only is fine (<c>content_dir</c>, the <c>pages</c> folder of the configuration directory).</summary>
        public string ContentDir { get; set; }

        /// <summary>How long one copy keeps a page it has read (<c>cache_seconds</c>, 10): an edit is seen by every copy within this time.</summary>
        public int CacheSeconds { get; set; } = 10;

        /// <summary>How long one copy keeps the status it has worked out (<c>status_cache_seconds</c>, 10): a page cannot be used to flood the services.</summary>
        public int StatusCacheSeconds { get; set; } = 10;

        /// <summary>Whether the status shows the registered regions and the online agents (<c>show_counts</c>, true). They need <see cref="CoreConnectionString"/>.</summary>
        public bool ShowCounts { get; set; } = true;

        /// <summary>
        /// The MySQL connection string of the grid's core database (<c>core_connection_string</c>), optional: the process reads <c>regions</c> and <c>agents</c> with it,
        /// read-only (two counts and the names of registered regions), and a grid that does not set it has neither. A <b>secret</b> (it carries the password): from the
        /// environment or the file <c>core_connection_string_file</c> names, never from <c>gridpages.toml</c>. Give it a database account that can only read.
        /// </summary>
        public string CoreConnectionString { get; set; } = String.Empty;

        /// <summary>
        /// Where the user server's account service is (<c>account_service_url</c>, ADR 0051 decision 1.3): its own address on the private network, an http or https address with no path of its own, no
        /// credentials, query or fragment; no trailing slash. Empty (the default) means no sign-up: the pages never call it.
        /// </summary>
        public string AccountServiceUrl { get; set; } = String.Empty;

        /// <summary>
        /// The secret that opens the account service (<c>account_service_token</c> or the file <c>account_service_token_file</c> names; never <c>gridpages.toml</c>). The same value as the user server's
        /// <c>[AccountService] token</c>, and the key the form tokens are derived from. Empty means no sign-up.
        /// </summary>
        public string AccountServiceToken { get; set; } = String.Empty;

        /// <summary>
        /// The proxies whose <c>forwarded-for header</c> is believed about who a visitor is (<c>trusted_proxies</c>, addresses and CIDR ranges): the address the pages give the account service, which counts its limits per
        /// address. Empty (the default) believes none, so every visitor is the TCP peer. Set it to what the user server's own <c>trusted_proxies</c> holds.
        /// </summary>
        public TrustedProxies TrustedProxies { get; set; } = TrustedProxies.None;

        /// <summary>Set to 1 when the advice about <c>trusted_proxies</c> has been given (once per settings object, so once per process).</summary>
        internal int ProxyAdviceGiven;

        /// <summary>Where the reason a form post was refused is logged (<see cref="PageSecurity.Refused"/>): one line a minute for each form and reason. A test replaces it to move the clock.</summary>
        internal RateLimitedLog RefusalLog { get; set; } = new RateLimitedLog(log4net.LogManager.GetLogger(typeof(PageSecurity)), TimeProvider.System);

        /// <summary>The services the status polls (<c>status_services</c>), in the order given.</summary>
        public IReadOnlyList<StatusServiceEntry> StatusServices
        {
            get { return m_services; }
            set
            {
                m_services.Clear();
                if (value != null)
                    m_services.AddRange(value);
            }
        }

        /// <summary>One sentence for each entry of <c>status_services</c> that was skipped. Never the entry (it may carry a password in its address). Logged at start-up.</summary>
        public IReadOnlyList<string> StatusServiceProblems
        {
            get { return m_serviceProblems; }
            set
            {
                m_serviceProblems.Clear();
                if (value != null)
                    m_serviceProblems.AddRange(value);
            }
        }

        public static GridPagesSettings FromConfig(IConfigSource source)
        {
            GridPagesSettings settings = new GridPagesSettings();
            settings.ReadFrom(source);
            return settings;
        }

        public override void ReadFrom(IConfigSource source)
        {
            base.ReadFrom(source);
            m_services.Clear();
            m_serviceProblems.Clear();
            m_publicUrlProblem = null;
            m_loginUrlProblem = null;
            m_accountServiceUrlProblem = null;
            m_trustedProxiesProblem = null;

            IConfig config = source.Configs[SectionName];
            if (config == null)
                return;

            string fromGridInfo = source.Configs["GridInfo"]?.GetString("gridname", String.Empty)?.Trim() ?? String.Empty;
            GridName = (config.GetString("grid_name", String.Empty) ?? String.Empty).Trim();
            if (GridName.Length == 0)
                GridName = fromGridInfo;
            Contact = (config.GetString("contact", Contact) ?? String.Empty).Trim();

            PublicUrl = ReadAddress(config, "public_url", PublicUrl, out m_publicUrlProblem);
            LoginUrl = ReadAddress(config, "login_url", LoginUrl, out m_loginUrlProblem);

            string dir = (config.GetString("content_dir", String.Empty) ?? String.Empty).Trim();
            if (dir.Length > 0)
                ContentDir = Path.IsPathRooted(dir) ? dir : Path.GetFullPath(Path.Combine(Util.configDir(), dir));

            CacheSeconds = ReadInt(config, "cache_seconds", CacheSeconds);
            StatusCacheSeconds = ReadInt(config, "status_cache_seconds", StatusCacheSeconds);
            ShowCounts = ReadBool(config, "show_counts", ShowCounts);
            CoreConnectionString = ReadSecret(config, "core_connection_string", CoreConnectionString);
            AccountServiceToken = ReadSecret(config, "account_service_token", AccountServiceToken);
            AccountServiceUrl = ReadAccountServiceUrl(config.GetString("account_service_url", String.Empty), out m_accountServiceUrlProblem);
            TrustedProxies = ReadTrustedProxies(config.GetString("trusted_proxies", String.Empty), out m_trustedProxiesProblem);

            ReadStatusServices(config.GetString("status_services", String.Empty));
        }

        public override IEnumerable<string> Problems()
        {
            foreach (string problem in base.Problems())
                yield return problem;

            if (m_publicUrlProblem != null)
                yield return "[GridPages] public_url " + m_publicUrlProblem;
            if (m_loginUrlProblem != null)
                yield return "[GridPages] login_url " + m_loginUrlProblem;

            if (m_accountServiceUrlProblem != null)
                yield return "[GridPages] account_service_url " + m_accountServiceUrlProblem;
            if (m_trustedProxiesProblem != null)
                yield return "[GridPages] trusted_proxies " + m_trustedProxiesProblem;

            if (CacheSeconds < 0 || CacheSeconds > 3600)
                yield return "[GridPages] cache_seconds must be from 0 (read every time) to 3600.";
            if (StatusCacheSeconds < 1 || StatusCacheSeconds > 3600)
                yield return "[GridPages] status_cache_seconds must be from 1 to 3600.";

            if (!String.IsNullOrWhiteSpace(CoreConnectionString) && !IsAConnectionString(CoreConnectionString))
                yield return "[GridPages] core_connection_string is not a valid MySQL connection string (key=value pairs separated by semicolons).";
        }

        /// <summary>The account service's address: http or https, a host, no credentials, query or fragment. A bad one is a start-up problem that never repeats the text (it may carry a password).</summary>
        private static string ReadAccountServiceUrl(string text, out string problem)
        {
            problem = null;
            if (String.IsNullOrWhiteSpace(text))
                return String.Empty;

            string trimmed = text.Trim();
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || String.IsNullOrEmpty(uri.Host)
                || !String.IsNullOrEmpty(uri.UserInfo)
                || !String.IsNullOrEmpty(uri.Query)
                || !String.IsNullOrEmpty(uri.Fragment)
                || trimmed.IndexOf('?') >= 0
                || trimmed.IndexOf('#') >= 0)
            {
                problem = "must be the http or https address of the user server's account service, such as http://userserver:8002, with no credentials, query or fragment; fix it or remove it.";
                return String.Empty;
            }

            return trimmed.TrimEnd('/');
        }

        private static TrustedProxies ReadTrustedProxies(string text, out string problem)
        {
            problem = null;
            try
            {
                return TrustedProxies.Parse(text);
            }
            catch (FormatException)
            {
                // The parser's own message quotes the entry; the sentence here does not.
                problem = "has an entry that is not an IP address or a CIDR range (a list such as 10.0.0.5 or 10.1.0.0/16; a range of /0 is refused); fix it or remove it.";
                return TrustedProxies.None;
            }
        }

        /// <summary>An address that must be an http or https URL of the grid's own, or empty. A bad one is a start-up problem: <paramref name="problem"/> never repeats the text.</summary>
        private string ReadAddress(IConfig config, string key, string current, out string problem)
        {
            problem = null;
            string text = config.GetString(key, String.Empty);
            if (String.IsNullOrWhiteSpace(text))
                return current;

            if (GridPagesUrls.TryNormalizePublicUrl(text, out string url, out problem))
                return url;

            return text.Trim();
        }

        /// <summary>
        /// <c>name=address</c> pairs, a TOML array of strings or one text with commas (Halcyon.Configuration reads an array as its elements joined by commas, so an
        /// address cannot hold a comma). A bad pair is skipped and said so: the process starts with the rest.
        /// </summary>
        private void ReadStatusServices(string text)
        {
            if (String.IsNullOrWhiteSpace(text))
                return;

            int number = 0;
            foreach (string raw in text.Split(','))
            {
                string entry = raw.Trim();
                if (entry.Length == 0)
                    continue;

                number++;
                int equals = entry.IndexOf('=');
                string name = equals > 0 ? entry.Substring(0, equals).Trim() : String.Empty;
                string address = equals > 0 ? entry.Substring(equals + 1).Trim() : String.Empty;

                if (!ServiceName.IsMatch(name)
                    || !Uri.TryCreate(address, UriKind.Absolute, out Uri uri)
                    || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                    || String.IsNullOrEmpty(uri.Host)
                    || !String.IsNullOrEmpty(uri.UserInfo)
                    || !String.IsNullOrEmpty(uri.Fragment))
                {
                    m_serviceProblems.Add("[GridPages] status_services entry " + number + " is not name=address (a name of letters, digits, dot, dash or underscore, then = and the http or https address of the service's /health/ready, with no credentials in it); it is skipped.");
                    continue;
                }

                if (m_services.Exists(s => String.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    m_serviceProblems.Add("[GridPages] status_services entry " + number + " repeats the name of an earlier entry; it is skipped.");
                    continue;
                }

                m_services.Add(new StatusServiceEntry(name, address));
            }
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
    }
}
