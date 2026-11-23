using System;
using System.IO;

namespace Halcyon.WireCompare.Capture
{
    /// <summary>
    /// Reads classic pcap (both byte orders, microsecond and nanosecond stamps) and pcapng (section header, interface description, enhanced and simple
    /// packet blocks, several interfaces, the per-interface time resolution) and hands on the UDP datagrams in them. Written here rather than taken
    /// from a library: see docs/wire-comparison.md for why.
    /// </summary>
    internal static class CaptureReader
    {
        /// <summary>Reads every UDP datagram of the capture, in file order. A bad record is counted and skipped. A stream that is not a capture at all throws <see cref="InvalidDataException"/>.</summary>
        public static CaptureStats Read(Stream input, Action<Datagram> onDatagram, CaptureLimits limits = null)
        {
            throw new NotImplementedException();
        }
    }
}
