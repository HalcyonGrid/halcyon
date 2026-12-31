using System.Collections.Generic;
using System.Net;
using Halcyon.Framework;

namespace Halcyon.GridPages
{
    /// <summary>
    /// The address a visitor is counted under (ADR 0051 decision 7): the TCP peer, or, when the peer is one of the <c>[GridPages] trusted_proxies</c>, the client that proxy wrote into <c>forwarded-for header</c>
    /// (the same rule as the user server's: the rightmost entry that is not a trusted proxy, and a header from anyone else is not believed). The user server counts what it is told here, so a wrong answer would
    /// lump every visitor under the proxy's own address.
    /// </summary>
    internal static class ClientAddress
    {
        public static string Of(IPAddress peer, IEnumerable<string> forwardedFor, TrustedProxies proxies)
        {
            if (peer == null)
                return ForwardedAddress.Unknown.ToString();

            ForwardedResult result = ForwardedAddress.Resolve(new IPEndPoint(peer, 0), forwardedFor, proxies ?? TrustedProxies.None);
            return result.Endpoint.Address.ToString();
        }
    }
}
