using System;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Halcyon.Framework.Communications
{
    /// <summary>
    /// What a region definition created or changed through the admin API (<c>/v1/regions</c>, handoff brief 11 stage 2) must look like: the one place the rules live, so
    /// the routes, the storage and their tests agree. The values are the attributes of the region XML (<c>sim_name</c>, <c>internal_ip_port</c>, ...), so a
    /// definition that passes here is one <c>RegionInfo</c> reads. None of these values is ever put in an error message.
    ///
    /// <para>A name is 2 to 32 characters, counted as code points (the width of the grid server's <c>regions.regionName</c>, which is <c>utf8mb4</c> since core upgrade 19, so an emoji or any character
    /// outside the Basic Multilingual Plane is one character and is stored; handoff brief 62), none of them a character a name cannot hold: control characters, line and paragraph separators, <b>format characters</b> (zero-width and bidirectional controls, which
    /// make two names look the same or reorder what a viewer shows), private-use and unassigned code points, and the Unicode non-characters (U+FFFE and U+FFFF end the XML
    /// writer: one such name would stop the whole port's region XML), with no white space at either end and <b>not starting with <c>$</c></b> (the configuration reader
    /// replaces a value that starts with it by the environment variable of that name, which would put a secret of the process in a region's name). Existing regions' names
    /// are not checked: only a definition the API writes (the region XML route refuses to serve a stored one that fails, and says so: <c>RegionXml.Problem</c>).</para>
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

        /// <summary>A region's name: see the class remarks. Letters, digits, spaces and punctuation of any plane, 2 to 32 characters (code points, as the column counts them).</summary>
        public static bool IsValidName(string name)
        {
            if (name == null || name.Length < MinNameLength || name.Length > 2 * MaxNameLength || char.IsWhiteSpace(name[0]) || char.IsWhiteSpace(name[name.Length - 1]) || name[0] == '$')
                return false;

            int codePoints = 0;
            for (int i = 0; i < name.Length; )
            {
                // A lone surrogate is not a character: refuse it before any other rule sees it.
                if (Rune.DecodeFromUtf16(name.AsSpan(i), out Rune rune, out int consumed) != System.Buffers.OperationStatus.Done)
                    return false;

                i += consumed;
                codePoints++;

                if (IsNonCharacter(rune.Value))
                    return false;

                switch (Rune.GetUnicodeCategory(rune))
                {
                    case UnicodeCategory.Control:
                    case UnicodeCategory.Format:
                    case UnicodeCategory.Surrogate:
                    case UnicodeCategory.PrivateUse:
                    case UnicodeCategory.OtherNotAssigned:
                    case UnicodeCategory.LineSeparator:
                    case UnicodeCategory.ParagraphSeparator:
                        return false;
                }
            }

            return codePoints >= MinNameLength && codePoints <= MaxNameLength;
        }

        /// <summary>
        /// The name composed to NFC, which is how a region's name is stored and compared (handoff brief 62, part B item 2: a trusted name is normalised): the same text in its composed and its decomposed spelling is one name.
        /// A name with an unpaired surrogate, or too long to be a name, is returned as it is (and <see cref="IsValidName"/> refuses it).
        /// </summary>
        public static string NormalizeName(string name)
        {
            if (name == null || name.Length > 2 * MaxNameLength * 4)
                return name;

            for (int i = 0; i < name.Length; i++)
            {
                if (char.IsSurrogate(name[i]))
                {
                    if (char.IsHighSurrogate(name[i]) && i + 1 < name.Length && char.IsLowSurrogate(name[i + 1]))
                        i++;
                    else
                        return name;
                }
            }

            try
            {
                return name.Normalize(NormalizationForm.FormC);
            }
            catch (ArgumentException)
            {
                // A non-character (U+FFFE, U+FFFF, U+FDD0 to U+FDEF) cannot be normalised: the name is left as it is and IsValidName refuses it.
                return name;
            }
        }

        /// <summary>The Unicode non-characters: U+FDD0 to U+FDEF, and the last two code points of every plane (U+FFFE and U+FFFF, U+1FFFE and U+1FFFF, up to U+10FFFF).</summary>
        private static bool IsNonCharacter(int value)
        {
            return (value >= 0xFDD0 && value <= 0xFDEF) || (value & 0xFFFE) == 0xFFFE;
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

        /// <summary>
        /// The address as seen from outside, or empty (none): an IPv4 address or a DNS name, 64 characters at most (the same rule a region applies when it reads the definition,
        /// <see cref="OutsideIpRules"/>; the region resolves a name each time it registers with the grid server). An IPv6 address is refused: viewers are sent four bytes.
        /// </summary>
        public static bool IsValidOutsideIp(string address)
        {
            return address != null && (address.Length == 0 || (address.Length <= MaxOutsideIpLength && OutsideIpRules.IsValid(address)));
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
