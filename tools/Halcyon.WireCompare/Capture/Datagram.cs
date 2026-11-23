using System;

namespace Halcyon.WireCompare.Capture
{
    /// <summary>
    /// One side of a UDP conversation. IPv4 is held in its IPv4-mapped IPv6 form so both versions compare and hash the same way.
    /// An endpoint is only ever a key: it is never written to a signature, a report or a message (ADR 0041, "Security and privacy").
    /// </summary>
    internal readonly record struct Endpoint(UInt128 Address, ushort Port);

    /// <summary>One UDP datagram out of a capture: when it was seen, between which endpoints, and its payload (the LLUDP packet).</summary>
    internal sealed class Datagram
    {
        /// <summary>Microseconds since the Unix epoch, as the capture file stamped it.</summary>
        public long TimeMicros { get; init; }

        public Endpoint Source { get; init; }

        public Endpoint Destination { get; init; }

        public byte[] Payload { get; init; }
    }

    /// <summary>What the reader skipped. Counts only; a bad record is counted and the reading goes on.</summary>
    internal sealed class CaptureStats
    {
        /// <summary>Frames read from the file, whether or not they were UDP.</summary>
        public int Records { get; set; }

        /// <summary>UDP datagrams handed to the caller.</summary>
        public int Datagrams { get; set; }

        /// <summary>IP fragments (counted and skipped: a fragment holds no whole LLUDP packet).</summary>
        public int Fragments { get; set; }

        /// <summary>Truncated or corrupt records, and datagrams cut short by the capture's snapshot length or larger than the limit.</summary>
        public int Corrupt { get; set; }

        /// <summary>Frames that are not UDP over IP, or on a link type this reader does not know.</summary>
        public int NotUdp { get; set; }

        /// <summary>Everything that was not handed on, other than fragments, which are counted on their own.</summary>
        public int Skipped => Corrupt + NotUdp;
    }

    /// <summary>The bounds a crafted capture cannot get past: nothing here is sized from a length field the file supplies without being checked against these.</summary>
    internal sealed class CaptureLimits
    {
        /// <summary>The largest captured frame the reader accepts (a larger record length is corrupt).</summary>
        public int MaxFrameBytes { get; init; } = 65536 + 256;

        /// <summary>The largest pcapng block the reader accepts.</summary>
        public int MaxBlockBytes { get; init; } = 1 << 20;

        /// <summary>The most interfaces one pcapng section may declare.</summary>
        public int MaxInterfaces { get; init; } = 256;

        /// <summary>The largest UDP payload handed on (an LLUDP packet is about 1200 bytes; zero-coding is expanded later, within its own bound).</summary>
        public int MaxPayloadBytes { get; init; } = 16384;

        public static CaptureLimits Default { get; } = new CaptureLimits();
    }
}
