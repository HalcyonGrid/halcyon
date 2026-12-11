using System;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using Halcyon.Data.SimpleDB;
using log4net;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>The host names of the grid's regions, as the grid's tables hold them (ADR 0051 decision 10.8).</summary>
    public interface IRegionHostSource
    {
        /// <summary>The host names of every registered region's public address and listen address. Throws when the table cannot be read.</summary>
        IReadOnlyList<string> Hosts();
    }

    /// <summary>The regions' hosts from the core database's <c>regions</c> table: the host of <c>serverURI</c> (the region's public address) and the values of <c>serverIP</c> and <c>outside_ip</c>, at most <see cref="MaximumRows"/> rows.</summary>
    public sealed class MySqlRegionHostSource : IRegionHostSource
    {
        /// <summary>The most regions read: a grid has hundreds, and a number beyond this is read as far as it goes (the later rows are not seen until the earlier regions are gone).</summary>
        public const int MaximumRows = 20000;

        private readonly ConnectionFactory m_connections;

        public MySqlRegionHostSource(string connect)
        {
            m_connections = new ConnectionFactory("MySQL", connect);
        }

        public IReadOnlyList<string> Hosts()
        {
            HashSet<string> hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                foreach (Dictionary<string, string> row in conn.QueryWithResults("SELECT serverURI, serverIP, outside_ip FROM regions LIMIT " + MaximumRows))
                {
                    if (row.TryGetValue("serverURI", out string uri) && !String.IsNullOrWhiteSpace(uri) && Uri.TryCreate(uri.Trim(), UriKind.Absolute, out Uri parsed) && !String.IsNullOrEmpty(parsed.Host))
                        hosts.Add(parsed.Host);
                    foreach (string column in new[] { "serverIP", "outside_ip" })
                    {
                        if (row.TryGetValue(column, out string host) && !String.IsNullOrWhiteSpace(host))
                            hosts.Add(host.Trim());
                    }
                }
            }
            return new List<string>(hosts);
        }
    }

    /// <summary>
    /// The conditions that must hold before a login carries <c>openid_url</c> and a check or an exchange is honoured (ADR 0051 decision 10.8): the account service token is set, <c>[GridPages] public_url</c> is set and is
    /// <c>https</c> (or <c>http</c> with <c>[WebSession] allow_plain_http</c>), no web profile address is configured, and no region is on the pages' host name or under it (a region's own content is then not in the pages' origin).
    /// A condition that is not met is said <b>once</b> in the log, naming the setting, and said again if it comes back after being met. The regions' hosts are read through a cache of at most
    /// <see cref="RegionCacheSeconds"/> seconds, and a table that cannot be read is a condition not met (fails closed).
    /// </summary>
    public sealed class WebSessionPreconditions
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>How long the regions' hosts are believed: a region that registers on the pages' name is seen within this.</summary>
        public const int RegionCacheSeconds = 60;

        private const int FailureCacheSeconds = 10;

        private readonly WebSessionSettings m_settings;
        private readonly bool m_accountService;
        private readonly string m_webProfileSetting;
        private readonly IRegionHostSource m_regions;
        private readonly TimeProvider m_time;
        private readonly Uri m_pages;
        private readonly object m_lock = new object();
        private IReadOnlyList<string> m_hosts;
        private bool m_readFailed;
        private bool m_everRead;
        private long m_readAtMs;
        private string m_said;

        public WebSessionPreconditions(WebSessionSettings settings, bool accountServiceEnabled, string publicUrl, string webProfileSetting, IRegionHostSource regions, TimeProvider time)
        {
            m_settings = settings ?? throw new ArgumentNullException(nameof(settings));
            m_accountService = accountServiceEnabled;
            m_webProfileSetting = webProfileSetting;
            m_regions = regions ?? throw new ArgumentNullException(nameof(regions));
            m_time = time ?? TimeProvider.System;
            if (!String.IsNullOrWhiteSpace(publicUrl) && Uri.TryCreate(publicUrl.Trim().TrimEnd('/'), UriKind.Absolute, out Uri pages))
                m_pages = pages;
        }

        /// <summary>The address the sign-in token is sent to (<c>&lt;public_url&gt;/session</c>), or null when the pages' address is not usable.</summary>
        public string SessionUrl
        {
            get { return m_pages == null ? null : m_pages.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/session"; }
        }

        /// <summary>
        /// A sentence that names the setting that is not right, or null when every condition holds. Logs the sentence once while it stays the same (and again if the problem goes away and comes back).
        /// </summary>
        public string Problem()
        {
            return Problem(out _);
        }

        /// <summary>
        /// As <see cref="Problem()"/>, and says whether the problem is that a region <b>was found</b> on the pages' host name or under it (and not that the regions could not be read, or another condition is not met):
        /// a session checked while that holds is ended, not only hidden (review L3 of item C4).
        /// </summary>
        public string Problem(out bool regionOnPagesHost)
        {
            string problem = Find(out regionOnPagesHost);
            lock (m_lock)
            {
                if (problem == null)
                {
                    m_said = null;
                    return null;
                }
                if (!String.Equals(m_said, problem, StringComparison.Ordinal))
                {
                    m_said = problem;
                    m_log.WarnFormat("[WEBSESSION]: The browser session is on but logins carry no sign-in token: {0}", problem);
                }
            }
            return problem;
        }

        private string Find(out bool regionOnPagesHost)
        {
            regionOnPagesHost = false;
            if (!m_accountService)
                return "[AccountService] token is not set, so the grid pages cannot call the account service.";
            if (m_pages == null)
                return "[GridPages] public_url is not set (or is not an address), so there is no pages address to send the browser to.";
            if (m_pages.Scheme != Uri.UriSchemeHttps && !(m_pages.Scheme == Uri.UriSchemeHttp && m_settings.AllowPlainHttp))
                return "[GridPages] public_url is not https. Use https, or set [WebSession] allow_plain_http = true on a grid that is not on the internet.";
            if (!String.IsNullOrEmpty(m_webProfileSetting))
                return "a web profile address is configured (" + m_webProfileSetting + "), and a viewer would send the sign-in cookie to it with certificate checking off. Remove it, or switch [WebSession] enabled off.";

            IReadOnlyList<string> hosts = RegionHosts(out bool failed);
            if (failed)
                return "the regions' host names could not be read from the regions table, so it is not known that no region shares the pages' name; the sign-in is held back until it can be read.";
            string pages = NormalHost(m_pages.Host, out bool pagesIsAddress);
            foreach (string host in hosts)
            {
                string h = NormalHost(host, out _);
                if (h.Length > 0 && (h == pages || (!pagesIsAddress && h.EndsWith("." + pages, StringComparison.Ordinal))))
                {
                    regionOnPagesHost = true;
                    return "a region is registered on the pages' host name or under it, so the region's content would be in the pages' origin. Give the regions an address on another host ([Network] public_url of the region), or the pages another [GridPages] public_url.";
                }
            }
            return null;
        }

        /// <summary>
        /// A host in one form: an IP address as the address itself (no brackets, an IPv6 address in its shortest form, an IPv4-mapped one as IPv4); a name in lower case with no trailing dot. The pages' host (<c>[::1]</c>
        /// in a <see cref="Uri"/>) and a region's <c>serverIP</c> (<c>::1</c>) are then the same host, and so are <c>example.org.</c> and <c>example.org</c> (review N3 of item C4).
        /// </summary>
        internal static string NormalHost(string host, out bool isAddress)
        {
            string text = (host ?? String.Empty).Trim();
            if (text.StartsWith("[", StringComparison.Ordinal) && text.EndsWith("]", StringComparison.Ordinal))
                text = text.Substring(1, text.Length - 2);
            if (IPAddress.TryParse(text, out IPAddress address))
            {
                isAddress = true;
                return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString().ToLowerInvariant();
            }
            isAddress = false;
            return text.TrimEnd('.').ToLowerInvariant();
        }

        private IReadOnlyList<string> RegionHosts(out bool failed)
        {
            long now = m_time.GetUtcNow().ToUnixTimeMilliseconds();
            lock (m_lock)
            {
                long life = (m_readFailed ? FailureCacheSeconds : RegionCacheSeconds) * 1000L;
                if (!m_everRead || now < m_readAtMs || now - m_readAtMs >= life)
                {
                    try
                    {
                        m_hosts = m_regions.Hosts() ?? Array.Empty<string>();
                        m_readFailed = false;
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        m_hosts = null;
                        m_readFailed = true;
                    }
                    m_readAtMs = now;
                    m_everRead = true;
                }
                failed = m_readFailed;
                return m_hosts ?? Array.Empty<string>();
            }
        }
    }
}
