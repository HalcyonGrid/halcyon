using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Halcyon.WireCompare.Capture
{
    /// <summary>
    /// Reads classic pcap (both byte orders, microsecond and nanosecond stamps) and pcapng (section header, interface description, enhanced and simple
    /// packet blocks, several interfaces, the per-interface time resolution) and hands on the UDP datagrams in them. Written here rather than taken
    /// from a library: see docs/wire-comparison.md for why.
    /// </summary>
    /// <remarks>
    /// The capture file is untrusted input (it can be crafted). Every length it supplies is checked against <see cref="CaptureLimits"/> before anything of that size is
    /// allocated, a record that cannot be framed ends the read (the file has no way back into step), and nothing here throws for a bad record.
    /// </remarks>
    internal static class CaptureReader
    {
        private const uint LinkEthernet = 1;
        private const uint LinkNull = 0;
        private const uint LinkRaw = 101;
        private const uint LinkLinuxCooked = 113;
        private const uint LinkRawIPv4 = 228;
        private const uint LinkRawIPv6 = 229;
        private const uint LinkLinuxCooked2 = 276;

        private const uint BlockSectionHeader = 0x0A0D0D0A;
        private const uint BlockInterface = 1;
        private const uint BlockSimplePacket = 3;
        private const uint BlockEnhancedPacket = 6;

        /// <summary>Reads every UDP datagram of the capture, in file order. A bad record is counted and skipped. A stream that is not a capture at all throws <see cref="InvalidDataException"/>.</summary>
        public static CaptureStats Read(Stream input, Action<Datagram> onDatagram, CaptureLimits limits = null)
        {
            ArgumentNullException.ThrowIfNull(input);
            ArgumentNullException.ThrowIfNull(onDatagram);
            limits ??= CaptureLimits.Default;
            CaptureStats stats = new CaptureStats();

            byte[] magic = new byte[4];
            if (ReadFully(input, magic, 4) != 4)
                throw new InvalidDataException("This is not a pcap or pcapng capture file (it is shorter than a header).");

            if (magic[0] == 0x0A && magic[1] == 0x0D && magic[2] == 0x0D && magic[3] == 0x0A)
            {
                ReadPcapng(input, onDatagram, limits, stats);
            }
            else if (magic[0] == 0xD4 && magic[1] == 0xC3 && magic[2] == 0xB2 && magic[3] == 0xA1)
            {
                ReadClassic(input, onDatagram, limits, stats, bigEndian: false, nano: false);
            }
            else if (magic[0] == 0xA1 && magic[1] == 0xB2 && magic[2] == 0xC3 && magic[3] == 0xD4)
            {
                ReadClassic(input, onDatagram, limits, stats, bigEndian: true, nano: false);
            }
            else if (magic[0] == 0x4D && magic[1] == 0x3C && magic[2] == 0xB2 && magic[3] == 0xA1)
            {
                ReadClassic(input, onDatagram, limits, stats, bigEndian: false, nano: true);
            }
            else if (magic[0] == 0xA1 && magic[1] == 0xB2 && magic[2] == 0x3C && magic[3] == 0x4D)
            {
                ReadClassic(input, onDatagram, limits, stats, bigEndian: true, nano: true);
            }
            else
            {
                throw new InvalidDataException("This is not a pcap or pcapng capture file (its first bytes are neither format's magic number).");
            }

            return stats;
        }

        private static uint U32(ReadOnlySpan<byte> b, bool big)
        {
            return big ? BinaryPrimitives.ReadUInt32BigEndian(b) : BinaryPrimitives.ReadUInt32LittleEndian(b);
        }

        private static ushort U16(ReadOnlySpan<byte> b, bool big)
        {
            return big ? BinaryPrimitives.ReadUInt16BigEndian(b) : BinaryPrimitives.ReadUInt16LittleEndian(b);
        }

        /// <summary>Reads up to <paramref name="count"/> bytes; returns how many it got (fewer only at the end of the stream).</summary>
        private static int ReadFully(Stream s, byte[] buffer, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = s.Read(buffer, total, count - total);
                if (n <= 0)
                    break;
                total += n;
            }

            return total;
        }

        #region Classic pcap

        private static void ReadClassic(Stream input, Action<Datagram> onDatagram, CaptureLimits limits, CaptureStats stats, bool bigEndian, bool nano)
        {
            byte[] rest = new byte[20];
            if (ReadFully(input, rest, 20) != 20)
                throw new InvalidDataException("This pcap file is shorter than its header.");
            uint linkType = U32(rest.AsSpan(16), bigEndian) & 0x0FFFFFFF;

            byte[] header = new byte[16];
            while (true)
            {
                int got = ReadFully(input, header, 16);
                if (got == 0)
                    return;
                if (got != 16)
                {
                    stats.Corrupt++;
                    return;
                }

                uint seconds = U32(header.AsSpan(0), bigEndian);
                uint fraction = U32(header.AsSpan(4), bigEndian);
                uint captured = U32(header.AsSpan(8), bigEndian);
                uint original = U32(header.AsSpan(12), bigEndian);
                if (captured > (uint)limits.MaxFrameBytes)
                {
                    // The record header cannot be believed, so neither can what follows it.
                    stats.Corrupt++;
                    return;
                }

                byte[] frame = new byte[captured];
                if (ReadFully(input, frame, (int)captured) != (int)captured)
                {
                    stats.Corrupt++;
                    return;
                }

                long micros = seconds * 1_000_000L + (nano ? fraction / 1000 : fraction);
                stats.Records++;
                HandleFrame(linkType, frame, original, micros, onDatagram, limits, stats);
            }
        }

        #endregion

        #region pcapng

        private sealed class Interface
        {
            public uint LinkType;
            public uint SnapLength;

            /// <summary>The if_tsresol option byte; 6 (microseconds) unless the interface says otherwise.</summary>
            public byte Resolution = 6;
        }

        private static void ReadPcapng(Stream input, Action<Datagram> onDatagram, CaptureLimits limits, CaptureStats stats)
        {
            bool big = false;
            List<Interface> interfaces = new List<Interface>();
            long lastTime = 0;
            bool first = true;

            // The first block's type has been read. A section header's body starts with the byte-order magic, which fixes the order of everything after it in the section.
            byte[] lengthBytes = new byte[4];
            byte[] head = new byte[8];
            bool haveType = true;
            uint type = BlockSectionHeader;

            while (true)
            {
                if (!haveType)
                {
                    int got = ReadFully(input, head, 4);
                    if (got == 0)
                        return;
                    if (got != 4)
                    {
                        stats.Corrupt++;
                        return;
                    }

                    // A type read in the section's order; the section header's value is its own mirror image, so test the raw bytes for it.
                    type = U32(head, big);
                    if (head[0] == 0x0A && head[1] == 0x0D && head[2] == 0x0D && head[3] == 0x0A)
                        type = BlockSectionHeader;
                }

                haveType = false;
                if (ReadFully(input, lengthBytes, 4) != 4)
                {
                    stats.Corrupt++;
                    return;
                }

                byte[] bomBytes = null;
                if (type == BlockSectionHeader)
                {
                    bomBytes = new byte[4];
                    if (ReadFully(input, bomBytes, 4) != 4)
                    {
                        if (first)
                            throw new InvalidDataException("This pcapng file is shorter than its section header.");
                        stats.Corrupt++;
                        return;
                    }

                    if (bomBytes[0] == 0x4D && bomBytes[1] == 0x3C && bomBytes[2] == 0x2B && bomBytes[3] == 0x1A)
                    {
                        big = false;
                    }
                    else if (bomBytes[0] == 0x1A && bomBytes[1] == 0x2B && bomBytes[2] == 0x3C && bomBytes[3] == 0x4D)
                    {
                        big = true;
                    }
                    else
                    {
                        if (first)
                            throw new InvalidDataException("This pcapng file's section header has no byte-order magic.");
                        stats.Corrupt++;
                        return;
                    }

                    interfaces.Clear();
                }

                uint total = U32(lengthBytes, big);
                int consumed = bomBytes != null ? 12 : 8;
                if (total < 12 || total % 4 != 0 || total > (uint)limits.MaxBlockBytes || total < (uint)consumed + 4)
                {
                    if (first)
                        throw new InvalidDataException("This pcapng file's first block has an impossible length.");
                    stats.Corrupt++;
                    return;
                }

                first = false;
                int bodyLength = (int)total - consumed - 4;
                byte[] body = new byte[bodyLength];
                if (ReadFully(input, body, bodyLength) != bodyLength)
                {
                    stats.Corrupt++;
                    return;
                }

                byte[] trailer = new byte[4];
                if (ReadFully(input, trailer, 4) != 4 || U32(trailer, big) != total)
                {
                    stats.Corrupt++;
                    return;
                }

                // For a section header the body read above lacks the 4 magic bytes: nothing in it is used.
                switch (type)
                {
                    case BlockInterface:
                        if (interfaces.Count >= limits.MaxInterfaces || body.Length < 8)
                        {
                            stats.Corrupt++;
                            break;
                        }

                        interfaces.Add(ParseInterface(body, big));
                        break;

                    case BlockEnhancedPacket:
                        if (body.Length < 20)
                        {
                            stats.Corrupt++;
                            break;
                        }

                        uint interfaceId = U32(body.AsSpan(0), big);
                        ulong units = ((ulong)U32(body.AsSpan(4), big) << 32) | U32(body.AsSpan(8), big);
                        uint capturedLength = U32(body.AsSpan(12), big);
                        uint originalLength = U32(body.AsSpan(16), big);
                        if (interfaceId >= (uint)interfaces.Count || capturedLength > (uint)(body.Length - 20) || capturedLength > (uint)limits.MaxFrameBytes)
                        {
                            stats.Corrupt++;
                            break;
                        }

                        lastTime = ToMicros(units, interfaces[(int)interfaceId].Resolution);
                        stats.Records++;
                        HandleFrame(interfaces[(int)interfaceId].LinkType, body.AsSpan(20, (int)capturedLength).ToArray(), originalLength, lastTime, onDatagram, limits, stats);
                        break;

                    case BlockSimplePacket:
                        if (body.Length < 4 || interfaces.Count == 0)
                        {
                            stats.Corrupt++;
                            break;
                        }

                        uint simpleOriginal = U32(body.AsSpan(0), big);
                        long simpleCaptured = Math.Min(simpleOriginal, body.Length - 4);
                        if (interfaces[0].SnapLength != 0)
                            simpleCaptured = Math.Min(simpleCaptured, interfaces[0].SnapLength);
                        if (simpleCaptured > limits.MaxFrameBytes)
                        {
                            stats.Corrupt++;
                            break;
                        }

                        stats.Records++;
                        HandleFrame(interfaces[0].LinkType, body.AsSpan(4, (int)simpleCaptured).ToArray(), simpleOriginal, lastTime, onDatagram, limits, stats);
                        break;

                    default:
                        // Section header (its content is not needed), name resolution, statistics, custom and obsolete blocks: not packets.
                        break;
                }
            }
        }

        private static Interface ParseInterface(byte[] body, bool big)
        {
            Interface result = new Interface
            {
                LinkType = U16(body.AsSpan(0), big),
                SnapLength = U32(body.AsSpan(4), big),
            };

            int at = 8;
            while (at + 4 <= body.Length)
            {
                ushort code = U16(body.AsSpan(at), big);
                ushort length = U16(body.AsSpan(at + 2), big);
                at += 4;
                if (code == 0)
                    break;
                int padded = (length + 3) & ~3;
                if (at + length > body.Length)
                    break;
                if (code == 9 && length == 1)
                    result.Resolution = body[at];
                if (at + padded > body.Length)
                    break;
                at += padded;
            }

            return result;
        }

        /// <summary>A pcapng time stamp in the interface's own unit (10^-n s, or 2^-n s when the top bit is set), as microseconds.</summary>
        private static long ToMicros(ulong units, byte resolution)
        {
            int exponent = resolution & 0x7F;
            if ((resolution & 0x80) == 0)
            {
                if (exponent <= 6)
                    return (long)(UInt128.CreateChecked(units) * Pow10(6 - exponent) & ulong.MaxValue);
                if (exponent > 30)
                    return 0;
                return (long)(units / (ulong)Pow10(exponent - 6));
            }

            if (exponent > 63)
                return 0;
            return (long)((UInt128.CreateChecked(units) * 1_000_000UL) >> exponent & ulong.MaxValue);
        }

        private static ulong Pow10(int n)
        {
            ulong v = 1;
            for (int i = 0; i < n; i++)
                v *= 10;
            return v;
        }

        #endregion

        #region Link layer, IP and UDP

        private static void HandleFrame(uint linkType, byte[] frame, uint originalLength, long micros, Action<Datagram> onDatagram, CaptureLimits limits, CaptureStats stats)
        {
            ReadOnlySpan<byte> ip;
            bool? v6 = null;
            switch (linkType)
            {
                case LinkEthernet:
                {
                    if (frame.Length < 14)
                    {
                        stats.Corrupt++;
                        return;
                    }

                    int at = 12;
                    ushort etherType = BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(at));
                    for (int tags = 0; tags < 3 && (etherType == 0x8100 || etherType == 0x88A8 || etherType == 0x9100); tags++)
                    {
                        at += 4;
                        if (frame.Length < at + 2)
                        {
                            stats.Corrupt++;
                            return;
                        }

                        etherType = BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(at));
                    }

                    ip = frame.AsSpan(at + 2);
                    if (etherType == 0x0800)
                        v6 = false;
                    else if (etherType == 0x86DD)
                        v6 = true;
                    break;
                }

                case LinkLinuxCooked:
                {
                    if (frame.Length < 16)
                    {
                        stats.Corrupt++;
                        return;
                    }

                    ushort protocol = BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(14));
                    ip = frame.AsSpan(16);
                    v6 = protocol == 0x0800 ? false : protocol == 0x86DD ? true : null;
                    break;
                }

                case LinkLinuxCooked2:
                {
                    if (frame.Length < 20)
                    {
                        stats.Corrupt++;
                        return;
                    }

                    ushort protocol = BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(0));
                    ip = frame.AsSpan(20);
                    v6 = protocol == 0x0800 ? false : protocol == 0x86DD ? true : null;
                    break;
                }

                case LinkNull:
                    // The address family is in the capturing host's byte order and its numbers differ between systems, so go by the IP version in the packet.
                    if (frame.Length < 5)
                    {
                        stats.Corrupt++;
                        return;
                    }

                    ip = frame.AsSpan(4);
                    v6 = VersionOf(ip);
                    break;

                case LinkRaw:
                    if (frame.Length < 1)
                    {
                        stats.Corrupt++;
                        return;
                    }

                    ip = frame;
                    v6 = VersionOf(ip);
                    break;

                case LinkRawIPv4:
                    ip = frame;
                    v6 = false;
                    break;

                case LinkRawIPv6:
                    ip = frame;
                    v6 = true;
                    break;

                default:
                    stats.NotUdp++;
                    return;
            }

            if (v6 == null)
            {
                stats.NotUdp++;
                return;
            }

            if (v6.Value)
                HandleIPv6(ip, micros, onDatagram, limits, stats);
            else
                HandleIPv4(ip, micros, onDatagram, limits, stats);
        }

        private static bool? VersionOf(ReadOnlySpan<byte> ip)
        {
            int version = ip[0] >> 4;
            return version == 4 ? false : version == 6 ? true : null;
        }

        private static UInt128 FromV4(ReadOnlySpan<byte> four)
        {
            return (UInt128)0xFFFF_0000_0000UL | (UInt128)BinaryPrimitives.ReadUInt32BigEndian(four);
        }

        private static void HandleIPv4(ReadOnlySpan<byte> ip, long micros, Action<Datagram> onDatagram, CaptureLimits limits, CaptureStats stats)
        {
            if (ip.Length < 20 || (ip[0] >> 4) != 4)
            {
                stats.Corrupt++;
                return;
            }

            int headerLength = (ip[0] & 0x0F) * 4;
            int totalLength = BinaryPrimitives.ReadUInt16BigEndian(ip.Slice(2));
            if (headerLength < 20 || totalLength < headerLength)
            {
                stats.Corrupt++;
                return;
            }

            int fragmentField = BinaryPrimitives.ReadUInt16BigEndian(ip.Slice(6));
            if ((fragmentField & 0x2000) != 0 || (fragmentField & 0x1FFF) != 0)
            {
                stats.Fragments++;
                return;
            }

            if (ip[9] != 17)
            {
                stats.NotUdp++;
                return;
            }

            if (totalLength > ip.Length)
            {
                // Cut short by the capture's snapshot length: the datagram's tail is not in the file.
                stats.Corrupt++;
                return;
            }

            Udp(ip.Slice(headerLength, totalLength - headerLength), FromV4(ip.Slice(12, 4)), FromV4(ip.Slice(16, 4)), micros, onDatagram, limits, stats);
        }

        private static UInt128 FromV6(ReadOnlySpan<byte> sixteen)
        {
            return (UInt128)BinaryPrimitives.ReadUInt64BigEndian(sixteen) << 64 | BinaryPrimitives.ReadUInt64BigEndian(sixteen.Slice(8));
        }

        private static void HandleIPv6(ReadOnlySpan<byte> ip, long micros, Action<Datagram> onDatagram, CaptureLimits limits, CaptureStats stats)
        {
            if (ip.Length < 40 || (ip[0] >> 4) != 6)
            {
                stats.Corrupt++;
                return;
            }

            int payloadLength = BinaryPrimitives.ReadUInt16BigEndian(ip.Slice(4));
            int next = ip[6];
            int at = 40;
            for (int step = 0; step < 8 && next != 17; step++)
            {
                if (next == 44)
                {
                    stats.Fragments++;
                    return;
                }

                int extension;
                if (next == 0 || next == 43 || next == 60)
                {
                    if (at + 2 > ip.Length)
                    {
                        stats.Corrupt++;
                        return;
                    }

                    extension = (ip[at + 1] + 1) * 8;
                }
                else if (next == 51)
                {
                    if (at + 2 > ip.Length)
                    {
                        stats.Corrupt++;
                        return;
                    }

                    extension = (ip[at + 1] + 2) * 4;
                }
                else
                {
                    stats.NotUdp++;
                    return;
                }

                next = ip[at];
                at += extension;
                if (at > ip.Length)
                {
                    stats.Corrupt++;
                    return;
                }
            }

            if (next != 17)
            {
                stats.NotUdp++;
                return;
            }

            int end = 40 + payloadLength;
            if (payloadLength == 0 || end > ip.Length || at > end)
            {
                stats.Corrupt++;
                return;
            }

            Udp(ip.Slice(at, end - at), FromV6(ip.Slice(8, 16)), FromV6(ip.Slice(24, 16)), micros, onDatagram, limits, stats);
        }

        private static void Udp(ReadOnlySpan<byte> transport, UInt128 source, UInt128 destination, long micros, Action<Datagram> onDatagram, CaptureLimits limits, CaptureStats stats)
        {
            if (transport.Length < 8)
            {
                stats.Corrupt++;
                return;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(transport.Slice(4));
            if (length < 8 || length > transport.Length)
            {
                stats.Corrupt++;
                return;
            }

            int payloadLength = length - 8;
            if (payloadLength > limits.MaxPayloadBytes)
            {
                stats.Corrupt++;
                return;
            }

            stats.Datagrams++;
            onDatagram(new Datagram
            {
                TimeMicros = micros,
                Source = new Endpoint(source, BinaryPrimitives.ReadUInt16BigEndian(transport)),
                Destination = new Endpoint(destination, BinaryPrimitives.ReadUInt16BigEndian(transport.Slice(2))),
                Payload = transport.Slice(8, payloadLength).ToArray(),
            });
        }

        #endregion
    }
}
