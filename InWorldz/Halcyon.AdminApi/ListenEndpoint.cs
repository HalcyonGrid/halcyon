/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Globalization;
using System.Net;

namespace Halcyon.AdminApi
{
    /// <summary>
    /// Where the admin API listens: <c>[AdminApi] listen</c>, written <c>host:port</c>. The host is an IPv4 address, an IPv6
    /// address in brackets (<c>[::1]:9701</c>), a host name, or <c>*</c> for every address (what a container needs). Port 0
    /// takes a free port, which only tests want.
    /// </summary>
    public sealed class ListenEndpoint
    {
        public const string AnyHost = "*";

        private ListenEndpoint(string host, int port)
        {
            Host = host;
            Port = port;
        }

        /// <summary>The host as written, without brackets: an address, a name or <see cref="AnyHost"/>.</summary>
        public string Host { get; }

        public int Port { get; }

        public bool IsAnyHost
        {
            get { return Host == AnyHost; }
        }

        /// <summary>True when the host is a loopback address or <c>localhost</c>: nothing off this machine can connect.</summary>
        public bool IsLoopback
        {
            get
            {
                if (String.Equals(Host, "localhost", StringComparison.OrdinalIgnoreCase))
                    return true;

                IPAddress address;
                return IPAddress.TryParse(Host, out address) && IPAddress.IsLoopback(address);
            }
        }

        /// <summary>Reads <paramref name="text"/>; on failure <paramref name="error"/> says why, in a sentence that fits after the setting's name.</summary>
        public static bool TryParse(string text, out ListenEndpoint endpoint, out string error)
        {
            endpoint = null;
            error = null;

            if (String.IsNullOrWhiteSpace(text))
            {
                error = "is empty; write host:port, for example 127.0.0.1:9701";
                return false;
            }

            text = text.Trim();
            string host;
            string portText;

            if (text.StartsWith("[", StringComparison.Ordinal))
            {
                int close = text.IndexOf(']');
                if (close < 0 || close + 1 >= text.Length || text[close + 1] != ':')
                {
                    error = "is not [address]:port";
                    return false;
                }

                host = text.Substring(1, close - 1);
                portText = text.Substring(close + 2);

                IPAddress v6;
                if (!IPAddress.TryParse(host, out v6) || v6.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6)
                {
                    error = "has something in brackets that is not an IPv6 address";
                    return false;
                }
            }
            else
            {
                int colon = text.LastIndexOf(':');
                if (colon <= 0 || colon == text.Length - 1)
                {
                    error = "is not host:port (write an IPv6 address in brackets: [::1]:9701)";
                    return false;
                }

                host = text.Substring(0, colon);
                portText = text.Substring(colon + 1);

                if (host.IndexOf(':') >= 0)
                {
                    error = "has an IPv6 address without brackets; write [address]:port";
                    return false;
                }

                if (host != AnyHost && Uri.CheckHostName(host) == UriHostNameType.Unknown)
                {
                    error = "does not name a host";
                    return false;
                }
            }

            int port;
            if (!Int32.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port > 65535)
            {
                error = "does not end in a port number from 0 to 65535";
                return false;
            }

            endpoint = new ListenEndpoint(host, port);
            return true;
        }

        public override string ToString()
        {
            return (Host.IndexOf(':') >= 0 ? "[" + Host + "]" : Host) + ":" + Port.ToString(CultureInfo.InvariantCulture);
        }
    }
}
