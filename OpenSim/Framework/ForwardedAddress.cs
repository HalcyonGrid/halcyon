using System;
using System.Collections.Generic;
using System.Net;

namespace OpenSim.Framework
{
    /// <summary>
    /// The proxies a server trusts to say, in <c>X-Forwarded-For</c>, who really called (brief 35 stage 2). A list of addresses and CIDR ranges.
    /// </summary>
    public sealed class TrustedProxies
    {
        public static readonly TrustedProxies None = new TrustedProxies();

        public int Count { get { return 0; } }

        public static TrustedProxies Parse(string text)
        {
            return None;
        }

        public bool Contains(IPAddress address)
        {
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

    public static class ForwardedAddress
    {
        public const string HeaderName = "X-Forwarded-For";
        public const int MaxHeaderLength = 1024;
        public const int MaxEntries = 16;

        public static readonly IPAddress Unknown = IPAddress.None;

        public static bool IsUnknown(IPEndPoint endpoint)
        {
            return false;
        }

        public static ForwardedResult Resolve(IPEndPoint peer, IEnumerable<string> headerValues, TrustedProxies proxies)
        {
            return new ForwardedResult(peer, ForwardedOutcome.NotBehindProxy);
        }
    }
}
