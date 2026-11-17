using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace OpenSim.Framework
{
    /// <summary>
    /// The proxies a server trusts to say, in <c>X-Forwarded-For</c>, who really called (brief 35 stage 2): the addresses and CIDR ranges of
    /// <c>[UserServer] trusted_proxies</c>. Immutable. An empty list (the default) trusts no proxy, so the header is never read.
    /// A range is matched on its bits (unlike <c>trustednetworks.txt</c>, which is text prefixes), and an IPv4-mapped IPv6 address is the
    /// IPv4 address it maps.
    /// </summary>
    public sealed class TrustedProxies
    {
        private readonly struct Range
        {
            public Range(byte[] network, int prefix, string text)
            {
                Network = network;
                Prefix = prefix;
                Text = text;
            }

            public string Text { get; }

            public byte[] Network { get; }
            public int Prefix { get; }
        }

        /// <summary>No proxy is trusted: every peer is its own client and no header is read.</summary>
        public static readonly TrustedProxies None = new TrustedProxies(new List<Range>());

        private const string SettingName = "[UserServer] trusted_proxies";

        private readonly List<Range> _ranges;

        private TrustedProxies(List<Range> ranges)
        {
            _ranges = ranges;
        }

        /// <summary>
        /// The listed ranges that are probably too wide (review F4): a prefix shorter than /8 for IPv4 or /32 for IPv6, as the operator wrote them. A network
        /// that also holds callers (regions, the messaging server) would have their direct calls taken for calls through a proxy. Start-up warns; it does not refuse.
        /// </summary>
        public IReadOnlyList<string> WideRanges
        {
            get
            {
                return _ranges.Where(r => r.Prefix < (r.Network.Length == 4 ? 8 : 32)).Select(r => r.Text).ToArray();
            }
        }

        /// <summary>How many addresses and ranges are trusted.</summary>
        public int Count { get { return _ranges.Count; } }

        /// <summary>
        /// Reads the setting: addresses (<c>192.0.2.10</c>, <c>::1</c>) and CIDR ranges (<c>10.1.0.0/16</c>, <c>2001:db8::/32</c>) separated
        /// by commas or white space. Null or blank is no proxies. An entry that is neither is a <see cref="FormatException"/> naming it: a start-up
        /// problem, never a silent skip, because a skipped proxy would make every call behind it refused. A range of prefix length 0 is refused
        /// as well (it would call every peer a proxy and so believe every client's own header).
        /// </summary>
        public static TrustedProxies Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return None;

            List<Range> ranges = new List<Range>();
            foreach (string token in text.Split(new[] { ',', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                ranges.Add(ParseRange(token));

            return ranges.Count == 0 ? None : new TrustedProxies(ranges);
        }

        private static FormatException Invalid(string token, string why)
        {
            string shown = token.Length > 64 ? token.Substring(0, 64) + "..." : token;
            return new FormatException(SettingName + ": '" + shown + "' " + why
                + " (a list of IP addresses and CIDR ranges such as 192.0.2.10 or 10.1.0.0/16, separated by commas).");
        }

        private static Range ParseRange(string token)
        {
            string addressText = token;
            string prefixText = null;
            int slash = token.IndexOf('/');
            if (slash >= 0)
            {
                addressText = token.Substring(0, slash);
                prefixText = token.Substring(slash + 1);
                if (prefixText.IndexOf('/') >= 0)
                    throw Invalid(token, "has more than one '/'");
            }

            if (!ForwardedAddress.TryParseAddress(addressText, out IPAddress address))
                throw Invalid(token, "is not an IP address");

            // A mapped IPv6 address is the IPv4 one; a prefix written against it counts the 96 bits of the mapping.
            bool mapped = addressText.IndexOf(':') >= 0 && address.AddressFamily == AddressFamily.InterNetwork;
            int maxPrefix = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
            int prefix = maxPrefix;

            if (prefixText != null)
            {
                if (prefixText.Length == 0 || prefixText.Length > 3 || !AllDigits(prefixText))
                    throw Invalid(token, "has a prefix length that is not a number");
                prefix = int.Parse(prefixText, System.Globalization.CultureInfo.InvariantCulture);

                if (mapped)
                {
                    if (prefix < 96 || prefix > 128)
                        throw Invalid(token, "is an IPv4-mapped address with a prefix length outside 96 to 128");
                    prefix -= 96;
                }
                else if (prefix > maxPrefix)
                {
                    throw Invalid(token, "has a prefix length above " + maxPrefix);
                }

                if (prefix == 0)
                    throw Invalid(token, "would make every address a trusted proxy (a prefix length of 0), and so believe every client's own header");
            }

            byte[] network = address.GetAddressBytes();
            Mask(network, prefix);
            return new Range(network, prefix, token);
        }

        private static bool AllDigits(string text)
        {
            foreach (char c in text)
            {
                if (c < '0' || c > '9')
                    return false;
            }

            return true;
        }

        private static void Mask(byte[] bytes, int prefix)
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                int bits = Math.Clamp(prefix - i * 8, 0, 8);
                bytes[i] &= (byte)(0xFF << (8 - bits));
            }
        }

        /// <summary>True when the address is one of the trusted proxies or inside one of the ranges.</summary>
        public bool Contains(IPAddress address)
        {
            if (address == null || _ranges.Count == 0)
                return false;

            if (address.IsIPv4MappedToIPv6)
                address = address.MapToIPv4();

            byte[] bytes = address.GetAddressBytes();
            foreach (Range range in _ranges)
            {
                if (range.Network.Length != bytes.Length)
                    continue;

                bool inside = true;
                for (int i = 0; i < bytes.Length && inside; i++)
                {
                    int bits = Math.Clamp(range.Prefix - i * 8, 0, 8);
                    if (bits == 0)
                        break;
                    byte mask = (byte)(0xFF << (8 - bits));
                    inside = (bytes[i] & mask) == range.Network[i];
                }

                if (inside)
                    return true;
            }

            return false;
        }
    }

    /// <summary>How <see cref="ForwardedAddress.Resolve"/> reached its answer.</summary>
    public enum ForwardedOutcome
    {
        /// <summary>The peer is not a trusted proxy (or none is configured): the effective address is the peer, and any header was ignored.</summary>
        NotBehindProxy,

        /// <summary>The peer is a trusted proxy and the header named a client.</summary>
        FromHeader,

        /// <summary>The peer is a trusted proxy and the header gave no usable client: the effective address is <see cref="ForwardedAddress.Unknown"/>.</summary>
        NoUsableHeader,
    }

    /// <summary>The effective client address of a request, and how it was found.</summary>
    public readonly struct ForwardedResult
    {
        public ForwardedResult(IPEndPoint endpoint, ForwardedOutcome outcome)
        {
            Endpoint = endpoint;
            Outcome = outcome;
        }

        public IPEndPoint Endpoint { get; }
        public ForwardedOutcome Outcome { get; }
    }

    /// <summary>
    /// The one place the address of a caller behind a balancer is worked out (brief 35 stage 2, ADR 0032). Every handler that decides by the
    /// caller's address (the 31 trust-guarded ones of the user server, the ban check, the address stored with a session) reads it from
    /// <c>OSHttpRequest.RemoteIPEndPoint</c>, which calls <see cref="Resolve"/> once per request. Nothing else parses the header.
    ///
    /// The rule, the rightmost-untrusted algorithm:
    /// <list type="number">
    /// <item>A peer that is not a trusted proxy is the client; the header is ignored, so a viewer cannot lend itself a trusted address by writing one.</item>
    /// <item>For a trusted proxy, every occurrence of <c>X-Forwarded-For</c> is joined in order and split at commas, and only the rightmost 1,024
    /// characters and 16 entries (the tail a proxy wrote) are considered; what a client wrote to the left of them is ignored, never an error. The entries are walked from the right and a trusted proxy is skipped (a chain of balancers); the first
    /// entry that is not one is the client. A proxy appends what it saw to the right, so what the client wrote itself is to the left of it and is
    /// reached only when every entry to its right is a trusted proxy; the entry before the first non-proxy is never read.</item>
    /// <item>An entry that is not an IP address (a name, <c>unknown</c>, an obfuscated token, a wrong form), met on the walk, makes the header
    /// unusable, and so does a header whose entries are all trusted proxies. A trusted proxy with no usable header yields <see cref="Unknown"/>:
    /// an address no trust list matches, which the trust-guarded handlers refuse.</item>
    /// </list>
    /// A balancer that appends to the header or replaces it is safe with this; one that passes a client's own header through unchanged is not.
    /// </summary>
    public static class ForwardedAddress
    {
        public const string HeaderName = "X-Forwarded-For";
        public const int MaxHeaderLength = 1024;
        public const int MaxEntries = 16;

        /// <summary>
        /// The effective address of a call from a trusted proxy that sent no usable header: 255.255.255.255, which no TCP peer has, which no entry
        /// of the header can name (it is refused as an entry) and which <see cref="TrustManager"/> never trusts, whatever its list says.
        /// </summary>
        public static readonly IPAddress Unknown = IPAddress.None;

        /// <summary>True for the endpoint <see cref="Resolve"/> gives a trusted proxy's call that named no client.</summary>
        public static bool IsUnknown(IPEndPoint endpoint)
        {
            return endpoint != null && Unknown.Equals(endpoint.Address);
        }

        /// <summary>
        /// The client of a request: <paramref name="peer"/> itself unless it is one of <paramref name="proxies"/>, when it is read from the values of
        /// the <c>X-Forwarded-For</c> header (<paramref name="headerValues"/>, one string per occurrence, or null). With no proxies configured the
        /// answer is the very <paramref name="peer"/> object, so the behaviour is exactly what it was before this setting existed.
        /// </summary>
        public static ForwardedResult Resolve(IPEndPoint peer, IEnumerable<string> headerValues, TrustedProxies proxies)
        {
            if (peer == null || proxies == null || proxies.Count == 0 || !proxies.Contains(peer.Address))
                return new ForwardedResult(peer, ForwardedOutcome.NotBehindProxy);

            string joined = Join(headerValues);
            if (joined == null)
                return NoClient();

            // Only the tail the proxy wrote is looked at (review F1): the rightmost 1,024 characters and 16 entries. What a client wrote to the
            // left of it, however much, is never an error: it is outside the window, and the walk from the right decides.
            if (joined.Length > MaxHeaderLength)
            {
                // A first entry cut by the window is dropped whole.
                string tail = joined.Substring(joined.Length - MaxHeaderLength);
                int comma = tail.IndexOf(',');
                joined = comma < 0 ? string.Empty : tail.Substring(comma + 1);
            }

            string[] entries = joined.Split(',');
            if (entries.Length > MaxEntries)
                entries = entries.Skip(entries.Length - MaxEntries).ToArray();

            for (int i = entries.Length - 1; i >= 0; i--)
            {
                if (!TryParseEntry(entries[i], out IPAddress address))
                    return NoClient();

                if (proxies.Contains(address))
                    continue;

                return new ForwardedResult(new IPEndPoint(address, 0), ForwardedOutcome.FromHeader);
            }

            return NoClient();
        }

        private static ForwardedResult NoClient()
        {
            return new ForwardedResult(new IPEndPoint(Unknown, 0), ForwardedOutcome.NoUsableHeader);
        }

        private static string Join(IEnumerable<string> values)
        {
            if (values == null)
                return null;

            StringBuilder builder = null;
            foreach (string value in values)
            {
                if (value == null)
                    continue;
                if (builder == null)
                    builder = new StringBuilder();
                else
                    builder.Append(',');
                builder.Append(value);
            }

            return builder == null || builder.ToString().Trim().Length == 0 ? null : builder.ToString();
        }

        /// <summary>One entry of the header: an address with an optional port (<c>192.0.2.1:1234</c>, <c>[2001:db8::1]:443</c>).</summary>
        private static bool TryParseEntry(string entry, out IPAddress address)
        {
            address = null;
            entry = entry.Trim();
            if (entry.Length == 0)
                return false;

            if (entry[0] == '[')
            {
                int close = entry.IndexOf(']');
                if (close < 0)
                    return false;
                string rest = entry.Substring(close + 1);
                if (rest.Length > 0 && !(rest[0] == ':' && IsPort(rest.Substring(1))))
                    return false;
                return TryParseAddress(entry.Substring(1, close - 1), out address);
            }

            int colons = 0;
            foreach (char c in entry)
            {
                if (c == ':')
                    colons++;
            }

            if (colons == 1)
            {
                int colon = entry.IndexOf(':');
                return IsPort(entry.Substring(colon + 1)) && TryParseAddress(entry.Substring(0, colon), out address);
            }

            return TryParseAddress(entry, out address);
        }

        private static bool IsPort(string text)
        {
            if (text.Length == 0 || text.Length > 5)
                return false;
            foreach (char c in text)
            {
                if (c < '0' || c > '9')
                    return false;
            }

            return int.Parse(text, System.Globalization.CultureInfo.InvariantCulture) <= 65535;
        }

        /// <summary>
        /// A plain address with no port, in the strict forms only: IPv4 as four decimal numbers (no <c>127.1</c>, no hex, no leading zeros, which
        /// the platform parser would read as another address) and IPv6 with no zone. An IPv4-mapped IPv6 address becomes the IPv4 one. The
        /// unspecified addresses and the broadcast address are refused: they are no client, and the last is <see cref="Unknown"/>.
        /// </summary>
        internal static bool TryParseAddress(string text, out IPAddress address)
        {
            address = null;
            if (string.IsNullOrEmpty(text) || text.IndexOfAny(new[] { '%', '[', ']', '/', ' ' }) >= 0)
                return false;

            IPAddress parsed;
            if (text.IndexOf(':') >= 0)
            {
                if (!IPAddress.TryParse(text, out parsed) || parsed.AddressFamily != AddressFamily.InterNetworkV6)
                    return false;
            }
            else if (!TryParseDottedQuad(text, out parsed))
            {
                return false;
            }

            if (parsed.IsIPv4MappedToIPv6)
                parsed = parsed.MapToIPv4();

            if (parsed.Equals(IPAddress.Any) || parsed.Equals(IPAddress.None) || parsed.Equals(IPAddress.IPv6Any))
                return false;

            address = parsed;
            return true;
        }

        private static bool TryParseDottedQuad(string text, out IPAddress address)
        {
            address = null;
            string[] parts = text.Split('.');
            if (parts.Length != 4)
                return false;

            byte[] bytes = new byte[4];
            for (int i = 0; i < 4; i++)
            {
                string part = parts[i];
                if (part.Length == 0 || part.Length > 3 || (part.Length > 1 && part[0] == '0'))
                    return false;
                int value = 0;
                foreach (char c in part)
                {
                    if (c < '0' || c > '9')
                        return false;
                    value = value * 10 + (c - '0');
                }

                if (value > 255)
                    return false;
                bytes[i] = (byte)value;
            }

            address = new IPAddress(bytes);
            return true;
        }
    }
}
