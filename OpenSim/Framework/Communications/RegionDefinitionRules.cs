using System;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace OpenSim.Framework.Communications
{
    /// <summary>
    /// What a region definition created or changed through the admin API (<c>/v1/regions</c>, handoff brief 11 stage 2) must look like: the one place the rules live, so
    /// the routes, the storage and their tests agree. The values are the attributes of the region XML (<c>sim_name</c>, <c>internal_ip_port</c>, ...), so a
    /// definition that passes here is one <c>RegionInfo</c> reads. None of these values is ever put in an error message.
    ///
    /// <para>A name is 2 to 32 characters (the width of the grid server's <c>regions.regionName</c>), none of them a control character or outside the Basic
    /// Multilingual Plane (that table is three-byte utf8), with no space at either end. Existing regions' names are not checked: only a definition the API writes.</para>
    /// </summary>
    public static class RegionDefinitionRules
    {
        public const int MinNameLength = 2;
        public const int MaxNameLength = 32;
        public const int MaxExternalHostLength = 255;
        public const int MaxAddressLength = 45;
        public const int MaxOutsideIpLength = 64;

        /// <summary>The most a prim, object or capacity limit may be: far beyond any region, so a typo (an extra digit group) is refused and an int never overflows.</summary>
        public const int MaxLimit = 1000000;

        public const int MaxProduct = 4;
        public const int MaxAccess = 1;

        /// <summary>The most a region's coordinate may be, as for an account's start region (the stored handle holds it times 256 in 32 bits).</summary>
        public const uint MaxCoordinate = AccountRules.MaxRegionCoordinate;

        /// <summary>The address a region binds its UDP socket to when none is given.</summary>
        public const string DefaultInternalAddress = "0.0.0.0";

        // A host name, an IPv4 address, an IPv6 address in text form, or the word SYSTEMIP the loader replaces with the local address.
        private static readonly Regex s_host = new Regex("^[A-Za-z0-9._:-]{1," + MaxExternalHostLength + "}\\z", RegexOptions.CultureInvariant);

        private static readonly Regex s_addressText = new Regex("^[0-9A-Fa-f:.]{2," + MaxAddressLength + "}\\z", RegexOptions.CultureInvariant);

        /// <summary>A region's name: 2 to 32 characters, no control character, nothing outside the Basic Multilingual Plane, no space at either end.</summary>
        public static bool IsValidName(string name)
        {
            if (name == null || name.Length < MinNameLength || name.Length > MaxNameLength || name[0] == ' ' || name[name.Length - 1] == ' ')
                return false;

            foreach (char c in name)
            {
                if (char.IsControl(c) || char.IsSurrogate(c) || c == '\u2028' || c == '\u2029')
                    return false;
            }

            return true;
        }

        public static bool IsValidCoordinate(uint value)
        {
            return value <= MaxCoordinate;
        }

        /// <summary>A UDP or TCP port: 1 to 65535.</summary>
        public static bool IsValidPort(int port)
        {
            return port >= 1 && port <= 65535;
        }

        /// <summary>An address a socket can bind: an IPv4 or IPv6 address in text form.</summary>
        public static bool IsValidAddress(string address)
        {
            return address != null && s_addressText.IsMatch(address) && IPAddress.TryParse(address, out IPAddress parsed)
                && (parsed.AddressFamily == AddressFamily.InterNetwork ? address.Split('.').Length == 4 : parsed.AddressFamily == AddressFamily.InterNetworkV6);
        }

        /// <summary>The host name or address viewers and neighbours reach the region at: letters, digits, dots, dashes, underscores and colons, 1 to 255.</summary>
        public static bool IsValidExternalHost(string host)
        {
            return host != null && s_host.IsMatch(host);
        }

        /// <summary>The address as seen from outside, or empty (none).</summary>
        public static bool IsValidOutsideIp(string address)
        {
            return address != null && (address.Length == 0 || (address.Length <= MaxOutsideIpLength && IsValidAddress(address)));
        }

        public static bool IsValidLimit(int value)
        {
            return value >= 0 && value <= MaxLimit;
        }

        public static bool IsValidProduct(int value)
        {
            return value >= 0 && value <= MaxProduct;
        }

        public static bool IsValidAccess(int value)
        {
            return value >= 0 && value <= MaxAccess;
        }
    }
}
