using System;
using System.Globalization;
using Halcyon.Configuration;

namespace Halcyon.Framework
{
    /// <summary>
    /// <c>[Network] public_url</c> (ADR 0030): the address a viewer is handed for everything the region serves itself (the seed capability, every
    /// capability behind it, uploads, a neighbour's seed in a teleport or a crossing), written <c>scheme://host[:port][/prefix]</c>. A proxy in front of the region's
    /// HTTP port terminates TLS and forwards to it, so the address can name another scheme and port than the ones the process listens on. Unset means
    /// <c>http://&lt;host&gt;:&lt;listen port&gt;</c>, exactly as before.
    /// <para>
    /// The check is strict and textual, not a call to <see cref="Uri"/>: the value goes into every capability a viewer is given, so it has to be exactly an
    /// <c>http</c> or <c>https</c> scheme, a plain ASCII host name, an IPv4 or bracketed IPv6 address, and a port from 1 to 65535. No user name or password,
    /// no query, no fragment; an optional path prefix (<c>/east</c>: segments of letters, digits, <c>-</c> <c>.</c> <c>_</c> <c>~</c>, none empty, none <c>.</c> or <c>..</c>, no
    /// percent-encoding) that the proxy strips and that Halcyon only puts in front of every path it hands a viewer; a single trailing slash is dropped. The message names the setting and
    /// never echoes the value, because a password put in the wrong place must not reach a log.
    /// </para>
    /// </summary>
    public static class PublicUrlSetting
    {
        public const string Section = "Network";

        public const string Key = "public_url";

        /// <summary>The longest address accepted: it is repeated in every capability a viewer is given.</summary>
        public const int MaximumLength = 255;

        /// <summary>
        /// Checks <paramref name="text"/> and, when it is usable, gives it in the form handed out: the scheme in lower case, the one trailing slash and
        /// the surrounding white space taken off. <paramref name="reason"/> says what is wrong otherwise (and never quotes the text).
        /// </summary>
        public static bool TryNormalize(string text, out string url, out string reason)
        {
            url = null;
            reason = null;

            string trimmed = text == null ? String.Empty : text.Trim();
            if (trimmed.Length == 0)
            {
                reason = "is empty.";
                return false;
            }

            if (trimmed.Length > MaximumLength)
            {
                reason = "is longer than " + MaximumLength + " characters.";
                return false;
            }

            foreach (char c in trimmed)
            {
                if (c <= ' ' || c == 0x7f)
                {
                    reason = "has a space or control character in it.";
                    return false;
                }
            }

            string scheme;
            string rest;
            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                scheme = "http";
                rest = trimmed.Substring(7);
            }
            else if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                scheme = "https";
                rest = trimmed.Substring(8);
            }
            else
            {
                reason = "must be an absolute http or https address, such as https://sim.example:9443.";
                return false;
            }

            if (rest.IndexOf('@') >= 0)
            {
                reason = "must not carry a user name or password.";
                return false;
            }

            if (rest.IndexOf('?') >= 0)
            {
                reason = "must not have a query: the capability's path is added to the address.";
                return false;
            }

            if (rest.IndexOf('#') >= 0)
            {
                reason = "must not have a fragment: the capability's path is added to the address.";
                return false;
            }

            if (rest.EndsWith("/", StringComparison.Ordinal))
                rest = rest.Substring(0, rest.Length - 1);

            // What follows the host (and port) is an optional path prefix: the proxy strips it, and Halcyon only puts it in front of every path it hands a viewer.
            string prefix = String.Empty;
            int slash = rest.IndexOf('/');
            if (slash >= 0)
            {
                prefix = rest.Substring(slash);
                rest = rest.Substring(0, slash);
                string prefixProblem = PrefixProblem(prefix);
                if (prefixProblem != null)
                {
                    reason = prefixProblem;
                    return false;
                }
            }

            string host;
            string port = null;
            if (rest.StartsWith("[", StringComparison.Ordinal))
            {
                int close = rest.IndexOf(']');
                if (close < 0)
                {
                    reason = "has an IPv6 host with no closing bracket.";
                    return false;
                }

                host = rest.Substring(0, close + 1);
                string after = rest.Substring(close + 1);
                if (after.Length > 0)
                {
                    if (after[0] != ':')
                    {
                        reason = "has something after the IPv6 host that is not a port.";
                        return false;
                    }

                    port = after.Substring(1);
                }

                if (!IsIPv6Literal(host))
                {
                    reason = "has a host that is not a valid IPv6 address.";
                    return false;
                }
            }
            else
            {
                int colon = rest.IndexOf(':');
                host = colon < 0 ? rest : rest.Substring(0, colon);
                if (colon >= 0)
                    port = rest.Substring(colon + 1);

                if (!IsHostName(host))
                {
                    reason = host.Length == 0
                        ? "has no host."
                        : "has a host that is not a plain ASCII host name or an IP address (a name with other characters needs its punycode form).";
                    return false;
                }
            }

            if (port != null)
            {
                int number;
                bool digits = port.Length > 0 && port.Length <= 5;
                foreach (char c in port)
                    digits &= c >= '0' && c <= '9';

                if (!digits || !Int32.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number < 1 || number > 65535)
                {
                    reason = "has a port that is not a number from 1 to 65535.";
                    return false;
                }
            }

            url = scheme + "://" + host + (port == null ? String.Empty : ":" + port) + prefix;
            return true;
        }

        /// <summary>
        /// The reason <c>[Network] public_url</c> in <paramref name="source"/> cannot be used (the message names the setting), or null when it is unset,
        /// empty or good. The simulator stops at start-up with it.
        /// </summary>
        public static string Problem(IConfigSource source)
        {
            string text = RawText(source);
            if (text == null)
                return null;

            string url;
            string reason;
            if (TryNormalize(text, out url, out reason))
                return null;

            return "[" + Section + "] " + Key + " " + reason + " It is the address viewers are given for everything this region serves, "
                + "for example https://sim.example:9443 where a proxy terminates TLS for it; leave it unset for http://<hostname>:<port>. See docs/configuration.md.";
        }

        /// <summary>
        /// The start-up warning when <c>[Network] public_url</c> and <c>[GridPages] public_url</c> have the same host (ADR 0030 decision 9), or null. A script can serve any content type, HTML
        /// included, from <c>llRequestSecureURL</c>'s address, and cookies are scoped by host and ignore the port: so regions are on a host of their own, away from the grid's pages and from any
        /// page that keeps a cookie or a login. A warning and not an error, because a private or test grid may not care. Both keys are named and neither value is quoted; a value that is not a
        /// valid address is its own problem (stops the simulator, or is the pages' own) and gives no warning here.
        /// </summary>
        public static string SameHostWarning(IConfigSource source)
        {
            string region = Read(source);
            IConfig pagesConfig = source == null ? null : source.Configs["GridPages"];
            string pagesText = pagesConfig == null ? null : pagesConfig.GetString("public_url", String.Empty);
            string pages;
            string problem;
            if (region == null || String.IsNullOrWhiteSpace(pagesText)
                || !Halcyon.Framework.Communications.Services.GridPagesUrls.TryNormalizePublicUrl(pagesText, out pages, out problem))
                return null;

            string regionHost = HostOf(region);
            string pagesHost = HostOf(pages);
            if (String.Equals(regionHost, pagesHost, StringComparison.OrdinalIgnoreCase))
            {
                return "[" + Section + "] " + Key + " and [GridPages] public_url have the same host. A script can serve any content type, HTML included, from a region's public address, and cookies are scoped by "
                    + "host and ignore the port, so a region on the host of the grid's pages (or of any page that keeps a cookie or a login) puts residents' content beside them. Give the regions a host name of their own "
                    + "(ADR 0030, docs/security.md). This is a warning, not an error: a private or test grid may not care.";
            }

            // A name under the pages' name is no better (ADR 0051 decision 10.8): the viewer hands its browser the session cookie for the pages' host, and the design assumes the browser also sends it to sub-domains. An address that is an IP has no sub-domains.
            if (regionHost.EndsWith("." + pagesHost, StringComparison.OrdinalIgnoreCase))
            {
                return "[" + Section + "] " + Key + " is a sub-domain of the host of [GridPages] public_url. A script can serve any content type, HTML included, from a region's public address, and the cookie a viewer hands its "
                    + "browser for the pages' host may be sent to every sub-domain of it, so a region under the grid's pages' name could read the signed-in browser's session cookie. Give the regions a host name that is neither the pages' name "
                    + "nor under it (ADR 0051 decision 10.8, docs/security.md). This is a warning, not an error: a private or test grid may not care.";
            }

            return null;
        }

        /// <summary>The host of a normalized public address (no scheme, port or prefix; an IPv6 address in its brackets).</summary>
        private static string HostOf(string url)
        {
            string rest = url.Substring(url.IndexOf("://", StringComparison.Ordinal) + 3);
            int slash = rest.IndexOf('/');
            if (slash >= 0)
                rest = rest.Substring(0, slash);
            if (rest.StartsWith("[", StringComparison.Ordinal))
                return rest.Substring(0, rest.IndexOf(']') + 1);

            int colon = rest.IndexOf(':');
            return colon < 0 ? rest : rest.Substring(0, colon);
        }

        /// <summary>The normalized address, or null when unset, empty or not usable (<see cref="Problem"/> says which).</summary>
        public static string Read(IConfigSource source)
        {
            string text = RawText(source);
            if (text == null)
                return null;

            string url;
            string reason;
            return TryNormalize(text, out url, out reason) ? url : null;
        }

        /// <summary>
        /// The start-up warning for a region whose <c>[Network] public_url</c> (<paramref name="regionPublicUrl"/>, already normalized; null when unset)
        /// and another public address it hands viewers (<paramref name="otherKey"/> such as <c>[Startup] aperture_server_url</c>, with its normalized
        /// <paramref name="otherUrl"/>, null when unset and so <c>http</c>) disagree in scheme, or null when they agree or the region has no public address.
        /// A viewer is then given an <c>https</c> seed and <c>http</c> capabilities behind it (or the reverse): the secret in those URLs crosses the network
        /// in the clear, and a viewer or a proxy may refuse the mixed content. Only the schemes are named: the addresses are not quoted.
        /// </summary>
        public static string SchemeWarning(string regionPublicUrl, string otherKey, string otherUrl, string whatItServes)
        {
            if (String.IsNullOrEmpty(regionPublicUrl))
                return null;

            bool regionSecure = regionPublicUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            bool otherSecure = !String.IsNullOrEmpty(otherUrl) && otherUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            if (regionSecure == otherSecure)
                return null;

            string other = String.IsNullOrEmpty(otherUrl) ? "is not set (viewers are given http)" : otherSecure ? "is https" : "is http";
            if (regionSecure)
                return "[" + Section + "] " + Key + " is https, but " + otherKey + " " + other + ": viewers get an https seed capability and plain http " + whatItServes
                    + ", so what they fetch there crosses the network in the clear, and a viewer or a proxy may refuse the mix. Set " + otherKey
                    + " to the https address a proxy serves " + whatItServes + " at (ADR 0030, docs/configuration.md).";

            return "[" + Section + "] " + Key + " is http, but " + otherKey + " " + other + ": viewers get a mix of http and https addresses from this region. "
                + "Set [" + Section + "] " + Key + " to the https address of this region's proxy too, or " + otherKey + " to an http one (ADR 0030, docs/configuration.md).";
        }

        private static string RawText(IConfigSource source)
        {
            IConfig config = source == null ? null : source.Configs[Section];
            if (config == null || !config.Contains(Key))
                return null;

            string text = config.GetString(Key, String.Empty);
            return String.IsNullOrWhiteSpace(text) ? null : text;
        }

        /// <summary>
        /// The reason a path prefix (<c>/east</c>, <c>/a/b</c>) cannot be used, or null: one or more segments of letters, digits, <c>-</c>, <c>.</c>, <c>_</c> and <c>~</c>,
        /// none empty, none <c>.</c> or <c>..</c>, no percent-encoding (so nothing for a proxy and a Halcyon process to read differently).
        /// </summary>
        private static string PrefixProblem(string prefix)
        {
            foreach (string segment in prefix.Substring(1).Split('/'))
            {
                if (segment.Length == 0)
                    return "has a path prefix with an empty segment (write scheme://host[:port][/prefix] with segments such as /east/west, no // and no trailing slash but one).";
                if (segment == "." || segment == "..")
                    return "has a path prefix with a . or .. segment, which a proxy and this process could read differently.";
                foreach (char c in segment)
                {
                    bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '.' || c == '_' || c == '~';
                    if (!ok)
                        return "has a path prefix with a character other than letters, digits, - . _ ~ (no percent-encoding, no other punctuation).";
                }
            }

            return null;
        }

        /// <summary>Letters, digits, hyphen, underscore (Compose service names have them) and dots, not starting or ending with a dot, no empty label.</summary>
        private static bool IsHostName(string host)
        {
            if (host.Length == 0 || host[0] == '.' || host[host.Length - 1] == '.')
                return false;

            char previous = '\0';
            foreach (char c in host)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.';
                if (!ok || (c == '.' && previous == '.'))
                    return false;
                previous = c;
            }

            return true;
        }

        private static bool IsIPv6Literal(string bracketed)
        {
            string inner = bracketed.Substring(1, bracketed.Length - 2);
            System.Net.IPAddress address;
            return inner.IndexOf('%') < 0
                && System.Net.IPAddress.TryParse(inner, out address)
                && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;
        }
    }
}
