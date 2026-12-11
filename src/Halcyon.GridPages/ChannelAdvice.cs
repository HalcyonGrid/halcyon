using System;
using System.Net;
using System.Net.Sockets;

namespace Halcyon.GridPages
{
    /// <summary>
    /// What the pages can tell an operator about how they are set up, without stopping anything (reviews L5 and N4 of item C4): whether an address is one a private network uses (loopback, link-local, RFC 1918, unique local,
    /// carrier-grade NAT), and whether a name looks like one that is only reachable inside a network (a single label such as a container's service name, <c>localhost</c>, or an ending such as <c>.internal</c>). A name is never
    /// resolved: the answer is for a start-up line, and a name that looks public but is not is told once, which costs the operator nothing.
    /// </summary>
    internal static class ChannelAdvice
    {
        private static readonly string[] PrivateEndings = { ".localhost", ".local", ".internal", ".lan", ".localdomain", ".home.arpa", ".intranet", ".private", ".svc" };

        /// <summary>Whether the address is loopback, link-local, in a private range (10/8, 172.16/12, 192.168/16, fc00::/7) or carrier-grade NAT (100.64/10).</summary>
        public static bool IsPrivateOrLoopback(IPAddress address)
        {
            if (address == null)
                return false;
            if (address.IsIPv4MappedToIPv6)
                address = address.MapToIPv4();
            if (IPAddress.IsLoopback(address))
                return true;

            byte[] b = address.GetAddressBytes();
            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                return b[0] == 10
                    || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                    || (b[0] == 192 && b[1] == 168)
                    || (b[0] == 169 && b[1] == 254)
                    || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
            }

            return address.AddressFamily == AddressFamily.InterNetworkV6 && (address.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC);
        }

        /// <summary>
        /// Whether a plain <c>http://</c> address names a host that is not loopback or private by its looks: an address outside the private ranges, or a name with dots that does not end in a private-network word. An
        /// <c>https://</c> address, and an <c>http://</c> one at a private-looking host, are not.
        /// </summary>
        public static bool IsPlainHttpToAPublicLookingHost(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) || uri.Scheme != Uri.UriSchemeHttp)
                return false;

            string host = uri.DnsSafeHost.Trim().TrimEnd('.').ToLowerInvariant();
            if (host.Length == 0)
                return false;
            if (IPAddress.TryParse(host, out IPAddress address))
                return !IsPrivateOrLoopback(address);
            if (host == "localhost" || host.IndexOf('.') < 0)
                return false;
            foreach (string ending in PrivateEndings)
            {
                if (host.EndsWith(ending, StringComparison.Ordinal))
                    return false;
            }
            return true;
        }
    }
}
