using System;
using System.IO;

namespace Halcyon.WireCompare.Signature
{
    internal sealed class ReduceOptions
    {
        public string Scenario { get; init; }

        public string Grid { get; init; }

        public int Run { get; init; }

        /// <summary>The viewer's UDP port (Firestorm's ConnectionPort, default 13000): the side of a datagram using it is the viewer.</summary>
        public int Port { get; init; } = 13000;

        public string HalcyonCommit { get; init; } = "none";

        public string Viewer { get; init; } = "unknown";

        public string Tool { get; init; } = "halcyon-wire";

        public int MaxPackets { get; init; } = Limits.MaxPackets;

        public int MaxAliasSlots { get; init; } = Limits.MaxAliasSlots;
    }

    /// <summary>The only path from a capture to a signature.</summary>
    internal static class Reducer
    {
        public static SignatureFile Reduce(Stream capture, ReduceOptions options)
        {
            throw new NotImplementedException();
        }
    }
}
