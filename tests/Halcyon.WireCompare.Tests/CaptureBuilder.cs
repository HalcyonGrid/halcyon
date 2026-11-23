using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using Halcyon.WireCompare.Capture;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>One frame of a hand-built capture: its time (seconds and the fraction in the file's own unit) and the link-layer bytes.</summary>
    internal sealed record RawFrame(long Seconds, long Fraction, byte[] Bytes);

    /// <summary>Link-layer, IP and UDP bytes, built by hand so the reader is tested against bytes and not against another reader.</summary>
    internal static class Frames
    {
        public static byte[] Udp(ushort srcPort, ushort dstPort, byte[] payload)
        {
            byte[] udp = new byte[8 + payload.Length];
            Put16(udp, 0, srcPort);
            Put16(udp, 2, dstPort);
            Put16(udp, 4, (ushort)(8 + payload.Length));
            Array.Copy(payload, 0, udp, 8, payload.Length);
            return udp;
        }

        public static byte[] IPv4(string src, string dst, byte protocol, byte[] transport, ushort fragmentField = 0, int optionWords = 0)
        {
            int ihl = 20 + optionWords * 4;
            byte[] ip = new byte[ihl + transport.Length];
            ip[0] = (byte)(0x40 | (ihl / 4));
            Put16(ip, 2, (ushort)ip.Length);
            Put16(ip, 6, fragmentField);
            ip[8] = 64;
            ip[9] = protocol;
            Array.Copy(IPAddress.Parse(src).GetAddressBytes(), 0, ip, 12, 4);
            Array.Copy(IPAddress.Parse(dst).GetAddressBytes(), 0, ip, 16, 4);
            Array.Copy(transport, 0, ip, ihl, transport.Length);
            return ip;
        }

        public static byte[] IPv4Udp(string src, ushort srcPort, string dst, ushort dstPort, byte[] payload)
        {
            return IPv4(src, dst, 17, Udp(srcPort, dstPort, payload));
        }

        /// <summary>An IPv6 packet; <paramref name="extensions"/> are (next header, bytes) pairs placed between the fixed header and the transport, each given its own next-header byte.</summary>
        public static byte[] IPv6(string src, string dst, byte protocol, byte[] transport, params (byte kind, byte[] body)[] extensions)
        {
            List<byte> rest = new List<byte>();
            byte first = protocol;
            if (extensions.Length > 0)
            {
                first = extensions[0].kind;
                for (int i = 0; i < extensions.Length; i++)
                {
                    byte next = i + 1 < extensions.Length ? extensions[i + 1].kind : protocol;
                    byte[] body = extensions[i].body;
                    rest.Add(next);
                    rest.Add((byte)((body.Length + 2) / 8 - 1));
                    rest.AddRange(body);
                }
            }
            rest.AddRange(transport);
            byte[] ip = new byte[40 + rest.Count];
            ip[0] = 0x60;
            Put16(ip, 4, (ushort)rest.Count);
            ip[6] = first;
            ip[7] = 64;
            Array.Copy(IPAddress.Parse(src).GetAddressBytes(), 0, ip, 8, 16);
            Array.Copy(IPAddress.Parse(dst).GetAddressBytes(), 0, ip, 24, 16);
            rest.CopyTo(ip, 40);
            return ip;
        }

        public static byte[] IPv6Udp(string src, ushort srcPort, string dst, ushort dstPort, byte[] payload, params (byte kind, byte[] body)[] extensions)
        {
            return IPv6(src, dst, 17, Udp(srcPort, dstPort, payload), extensions);
        }

        public static byte[] Ethernet(byte[] ip, ushort etherType = 0x0800, int vlanTags = 0)
        {
            List<byte> frame = new List<byte>(new byte[12]);
            for (int i = 0; i < vlanTags; i++)
            {
                frame.Add(0x81);
                frame.Add(0x00);
                frame.Add(0x00);
                frame.Add(0x05);
            }
            frame.Add((byte)(etherType >> 8));
            frame.Add((byte)etherType);
            frame.AddRange(ip);
            return frame.ToArray();
        }

        /// <summary>Linux cooked capture v1 (link type 113): 16 bytes, the protocol in the last two.</summary>
        public static byte[] LinuxCooked(byte[] ip, ushort protocol)
        {
            byte[] header = new byte[16];
            Put16(header, 14, protocol);
            return Concat(header, ip);
        }

        /// <summary>Linux cooked capture v2 (link type 276): 20 bytes, the protocol in the first two.</summary>
        public static byte[] LinuxCooked2(byte[] ip, ushort protocol)
        {
            byte[] header = new byte[20];
            Put16(header, 0, protocol);
            return Concat(header, ip);
        }

        /// <summary>BSD loopback (link type 0): a 4-byte address family in the capturing host's byte order.</summary>
        public static byte[] Loopback(byte[] ip, uint family, bool hostIsBigEndian)
        {
            byte[] header = new byte[4];
            if (hostIsBigEndian)
            {
                header[0] = (byte)(family >> 24);
                header[1] = (byte)(family >> 16);
                header[2] = (byte)(family >> 8);
                header[3] = (byte)family;
            }
            else
            {
                header[3] = (byte)(family >> 24);
                header[2] = (byte)(family >> 16);
                header[1] = (byte)(family >> 8);
                header[0] = (byte)family;
            }
            return Concat(header, ip);
        }

        public static byte[] Concat(byte[] a, byte[] b)
        {
            byte[] r = new byte[a.Length + b.Length];
            Array.Copy(a, 0, r, 0, a.Length);
            Array.Copy(b, 0, r, a.Length, b.Length);
            return r;
        }

        public static void Put16(byte[] b, int at, ushort v)
        {
            b[at] = (byte)(v >> 8);
            b[at + 1] = (byte)v;
        }

        public static UInt128 Address(string ip)
        {
            byte[] bytes = IPAddress.Parse(ip).MapToIPv6().GetAddressBytes();
            UInt128 v = 0;
            foreach (byte b in bytes)
                v = (v << 8) | b;
            return v;
        }
    }

    /// <summary>Capture file bytes, built by hand.</summary>
    internal static class CaptureFiles
    {
        /// <summary>A classic pcap file. <paramref name="fraction"/> in each frame is microseconds, or nanoseconds when <paramref name="nano"/>.</summary>
        public static byte[] Classic(bool bigEndian, bool nano, int linkType, params RawFrame[] frames)
        {
            using MemoryStream ms = new MemoryStream();
            W w = new W(ms, bigEndian);
            w.U32(nano ? 0xa1b23c4dU : 0xa1b2c3d4U);
            w.U16(2);
            w.U16(4);
            w.U32(0);
            w.U32(0);
            w.U32(65535);
            w.U32((uint)linkType);
            foreach (RawFrame f in frames)
            {
                w.U32((uint)f.Seconds);
                w.U32((uint)f.Fraction);
                w.U32((uint)f.Bytes.Length);
                w.U32((uint)f.Bytes.Length);
                ms.Write(f.Bytes);
            }
            return ms.ToArray();
        }

        /// <summary>A pcapng section: a header block, then the given blocks (build them with <see cref="Block"/> and the helpers).</summary>
        public static byte[] Ng(bool bigEndian, params byte[][] blocks)
        {
            using MemoryStream ms = new MemoryStream();
            ms.Write(SectionHeader(bigEndian));
            foreach (byte[] b in blocks)
                ms.Write(b);
            return ms.ToArray();
        }

        public static byte[] SectionHeader(bool bigEndian)
        {
            using MemoryStream body = new MemoryStream();
            W w = new W(body, bigEndian);
            w.U32(0x1A2B3C4D);
            w.U16(1);
            w.U16(0);
            w.U32(0xFFFFFFFF);
            w.U32(0xFFFFFFFF);
            return Block(bigEndian, 0x0A0D0D0A, body.ToArray());
        }

        /// <summary>An interface description block. <paramref name="tsResol"/> is the if_tsresol option byte (6 = microseconds, 9 = nanoseconds), or null for none (the default, microseconds).</summary>
        public static byte[] Interface(bool bigEndian, int linkType, byte? tsResol = null, int snapLen = 65535)
        {
            using MemoryStream body = new MemoryStream();
            W w = new W(body, bigEndian);
            w.U16((ushort)linkType);
            w.U16(0);
            w.U32((uint)snapLen);
            if (tsResol.HasValue)
            {
                w.U16(9);
                w.U16(1);
                body.WriteByte(tsResol.Value);
                body.Write(new byte[3]);
            }
            w.U16(0);
            w.U16(0);
            return Block(bigEndian, 1, body.ToArray());
        }

        public static byte[] EnhancedPacket(bool bigEndian, int interfaceId, ulong timestampUnits, byte[] frame, int originalLength = -1)
        {
            using MemoryStream body = new MemoryStream();
            W w = new W(body, bigEndian);
            w.U32((uint)interfaceId);
            w.U32((uint)(timestampUnits >> 32));
            w.U32((uint)timestampUnits);
            w.U32((uint)frame.Length);
            w.U32((uint)(originalLength < 0 ? frame.Length : originalLength));
            body.Write(frame);
            body.Write(new byte[(4 - frame.Length % 4) % 4]);
            return Block(bigEndian, 6, body.ToArray());
        }

        public static byte[] SimplePacket(bool bigEndian, byte[] frame)
        {
            using MemoryStream body = new MemoryStream();
            W w = new W(body, bigEndian);
            w.U32((uint)frame.Length);
            body.Write(frame);
            body.Write(new byte[(4 - frame.Length % 4) % 4]);
            return Block(bigEndian, 3, body.ToArray());
        }

        public static byte[] Block(bool bigEndian, uint type, byte[] body)
        {
            int total = 12 + body.Length;
            while (total % 4 != 0)
                total++;
            using MemoryStream ms = new MemoryStream();
            W w = new W(ms, bigEndian);
            w.U32(type);
            w.U32((uint)total);
            ms.Write(body);
            ms.Write(new byte[total - 12 - body.Length]);
            w.U32((uint)total);
            return ms.ToArray();
        }

        private sealed class W
        {
            private readonly Stream _s;
            private readonly bool _big;

            public W(Stream s, bool big)
            {
                _s = s;
                _big = big;
            }

            public void U16(ushort v)
            {
                _s.WriteByte((byte)(_big ? v >> 8 : v));
                _s.WriteByte((byte)(_big ? v : v >> 8));
            }

            public void U32(uint v)
            {
                if (_big)
                {
                    _s.WriteByte((byte)(v >> 24));
                    _s.WriteByte((byte)(v >> 16));
                    _s.WriteByte((byte)(v >> 8));
                    _s.WriteByte((byte)v);
                }
                else
                {
                    _s.WriteByte((byte)v);
                    _s.WriteByte((byte)(v >> 8));
                    _s.WriteByte((byte)(v >> 16));
                    _s.WriteByte((byte)(v >> 24));
                }
            }
        }
    }

    internal static class ReaderHarness
    {
        public static (List<Datagram> datagrams, CaptureStats stats) Read(byte[] file, CaptureLimits limits = null)
        {
            List<Datagram> list = new List<Datagram>();
            CaptureStats stats = CaptureReader.Read(new MemoryStream(file), list.Add, limits);
            return (list, stats);
        }
    }
}
