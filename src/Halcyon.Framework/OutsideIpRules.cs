using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Halcyon.Framework
{
    /// <summary>A region's <c>outside_ip</c> that cannot be turned into the one IPv4 address viewers send UDP to. The message names the key and never the value.</summary>
    public sealed class OutsideIpException : Exception
    {
        public OutsideIpException(string message) : base(message) { }

        public OutsideIpException(string message, Exception inner) : base(message, inner) { }
    }

    /// <summary>
    /// A region's <c>outside_ip</c> (ADR 0030 decision 3): the address viewers send UDP to, as an IPv4 address or a DNS name. A viewer is given the region's address as a 4-byte IPv4
    /// address (a neighbour, a teleport, a crossing), so only a literal can reach it, and the region is the only resolver: it resolves a name each time it registers with the grid server
    /// (at start-up, and when it is brought online in its process) and sends the literal, which is what the grid server stores and every viewer message carries. Nothing re-resolves while the
    /// region runs. The name must resolve to exactly one IPv4 address. An IPv6 literal is refused (it cannot fill a 4-byte field). Whichever form it takes the value is checked at start-up.
    /// No message here holds the value: it names the key.
    /// </summary>
    public static class OutsideIpRules
    {
        public const string Key = "outside_ip";

        // Labels of letters, digits, dashes and underscores (Docker names have them), not starting or ending with a dash, each 1 to 63, the whole name at most 253.
        private static readonly Regex s_name = new Regex(
            "^(?=.{1,253}\\z)[A-Za-z0-9_]([A-Za-z0-9_-]{0,61}[A-Za-z0-9_])?(\\.[A-Za-z0-9_]([A-Za-z0-9_-]{0,61}[A-Za-z0-9_])?)*\\z", RegexOptions.CultureInvariant);

        private static readonly Regex s_digits = new Regex("^[0-9]+\\z", RegexOptions.CultureInvariant);

        /// <summary>
        /// Why <paramref name="text"/> is not usable as <c>outside_ip</c>, or null when it is empty (none), an IPv4 address or a DNS name. The message names the key and does not quote the value.
        /// Resolving is not done here: that is <see cref="Resolve"/>, at registration.
        /// </summary>
        public static string Problem(string text)
        {
            if (String.IsNullOrEmpty(text))
                return null;

            if (IsLiteral(text) || IsName(text))
                return null;

            return Key + " must be an IPv4 address or a DNS name (letters, digits, dashes and dots). An IPv6 address, a port, a URL or a name with spaces cannot be used: viewers are sent the "
                + "region's address as four bytes. A name is resolved by the region each time it registers with the grid server, and must have exactly one IPv4 address. See docs/configuration.md.";
        }

        /// <summary>True for an empty value (none), an IPv4 address or a DNS name.</summary>
        public static bool IsValid(string text)
        {
            return Problem(text) == null;
        }

        /// <summary>True for a dotted-quad IPv4 address (four decimal parts, each 0 to 255).</summary>
        public static bool IsLiteral(string text)
        {
            return text != null && Halcyon.Framework.Communications.RegionDefinitionRules.IsValidAddress(text)
                && IPAddress.TryParse(text, out IPAddress parsed) && parsed.AddressFamily == AddressFamily.InterNetwork;
        }

        /// <summary>A DNS name: not an address of any kind (a name whose last label is all digits is a mistyped address, never a name).</summary>
        private static bool IsName(string text)
        {
            if (!s_name.IsMatch(text))
                return false;

            string last = text.Substring(text.LastIndexOf('.') + 1);
            return !s_digits.IsMatch(last);
        }

        /// <summary>
        /// The IPv4 literal a registration sends for <paramref name="setting"/> (null or empty: none, returned as null). A literal is returned as it is and nothing is looked up. A name is
        /// looked up once with <paramref name="lookup"/> and must give exactly one distinct IPv4 address (IPv6 records beside it are ignored); none, several, IPv6 only or a failed lookup
        /// is an <see cref="OutsideIpException"/> that names the key and not the name.
        /// </summary>
        public static string Resolve(string setting, Func<string, IPAddress[]> lookup)
        {
            if (String.IsNullOrEmpty(setting))
                return null;

            string problem = Problem(setting);
            if (problem != null)
                throw new OutsideIpException(problem);

            if (IsLiteral(setting))
                return setting;

            IPAddress[] found;
            try
            {
                found = lookup(setting);
            }
            catch (Exception e) when (e is SocketException || e is ArgumentException || e is InvalidOperationException)
            {
                throw new OutsideIpException(Key + " is a DNS name that did not resolve (the lookup failed). The region resolves it each time it registers with the grid server, and will not start or "
                    + "come online until it resolves to exactly one IPv4 address.", e);
            }

            List<string> v4 = new List<string>();
            foreach (IPAddress address in found ?? Array.Empty<IPAddress>())
            {
                if (address.AddressFamily == AddressFamily.InterNetwork && !v4.Contains(address.ToString()))
                    v4.Add(address.ToString());
            }

            if (v4.Count == 0)
                throw new OutsideIpException(Key + " is a DNS name that has no IPv4 address. The circuit to a viewer is IPv4 only, so the name must resolve to exactly one IPv4 address.");
            if (v4.Count > 1)
                throw new OutsideIpException(Key + " is a DNS name that resolves to more than one IPv4 address. With several records a viewer could be given an address that is not this region's, "
                    + "so the name must resolve to exactly one IPv4 address.");

            return v4[0];
        }

        /// <summary>
        /// The warning for a name that resolved into a private, loopback, link-local or carrier-grade NAT range, or null: it is how split-horizon DNS shows itself inside a container. A grid
        /// that is only reached from its own network may mean it, so this is a warning and not an error. It names the key and quotes neither the name nor the address.
        /// </summary>
        public static string PrivateRangeWarning(string literal)
        {
            if (!IsLiteral(literal))
                return null;

            byte[] b = IPAddress.Parse(literal).GetAddressBytes();
            bool special = b[0] == 10 || b[0] == 127 || (b[0] == 169 && b[1] == 254) || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
            if (!special)
                return null;

            return Key + " is a DNS name that resolved to a private, loopback, link-local or carrier-grade NAT address. Viewers outside that network cannot reach it: this is what split-horizon DNS "
                + "(or a name that points at a container's own address) looks like from inside a container. A grid that is only used from its own network may mean it.";
        }

        /// <summary>The lookup a running region uses: the system resolver.</summary>
        public static IPAddress[] SystemLookup(string name)
        {
            return Dns.GetHostAddresses(name);
        }
    }
}
