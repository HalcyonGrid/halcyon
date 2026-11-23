using System;
using System.Buffers.Binary;
using System.Globalization;
using LibreMetaverse.Packets;

namespace Halcyon.WireCompare.Lludp
{
    /// <summary>One LLUDP packet, framed: the header as written, the appended acknowledgements, the message number, and the decoded message (null when the body did not decode).</summary>
    internal sealed class LludpPacket
    {
        public bool HeaderValid { get; init; }

        public bool Zerocoded { get; init; }

        public bool Reliable { get; init; }

        public bool Resent { get; init; }

        public uint Sequence { get; init; }

        /// <summary>The acknowledgements appended after the body (not those in a PacketAck).</summary>
        public uint[] AppendedAcks { get; init; } = Array.Empty<uint>();

        /// <summary>The message number as framed: H12 (high, one byte), M3 (medium), L45 (low) or F251 (fixed); "none" when the header is too short to hold one.</summary>
        public string Number { get; init; } = "none";

        /// <summary>The decoded message, or null.</summary>
        public Packet Message { get; init; }

        /// <summary>The message's name from LibreMetaverse's packet types, or "?".</summary>
        public string Name { get; init; } = "?";
    }

    /// <summary>
    /// Frames one LLUDP datagram the way the region's receive path does (<c>LLUDPServer.PacketReceived</c>): the header, the appended acknowledgements
    /// stripped before the body is read, and <c>Packet.BuildPacket</c> for the body, which expands zero-coding. Nothing here throws on a bad packet.
    /// </summary>
    internal static class LludpDecoder
    {
        private const byte FlagZerocoded = 0x80;
        private const byte FlagReliable = 0x40;
        private const byte FlagResent = 0x20;
        private const byte FlagAcks = 0x10;

        /// <summary>The room zero-decoding gets. The region allows 4096 and drops a packet that expands past it; a larger bound here only keeps such a packet readable, and is still a bound.</summary>
        private const int ZeroBufferSize = 16384;

        // One buffer per thread, reused: a zero-coded packet is decoded into it and the message copies what it keeps, as in the region (which leases its buffers from a pool).
        [ThreadStatic]
        private static byte[] _zeroBuffer;

        static LludpDecoder()
        {
            QuietLibrary.Ensure();
        }

        public static LludpPacket Decode(byte[] datagram)
        {
            if (datagram == null || datagram.Length < 6)
                return new LludpPacket { HeaderValid = false };

            byte flags = datagram[0];
            bool acksFlag = (flags & FlagAcks) != 0;
            uint sequence = BinaryPrimitives.ReadUInt32BigEndian(datagram.AsSpan(1));
            int numberAt = 6 + datagram[5];
            string number = NumberAt(datagram, numberAt);

            uint[] acks = Array.Empty<uint>();
            bool acksValid = true;
            if (acksFlag)
            {
                // The appended acknowledgements sit after the body, even on a zero-coded packet: four bytes each, then one byte of count.
                int count = datagram[^1];
                int start = datagram.Length - 1 - count * 4;
                if (start < numberAt)
                {
                    acksValid = false;
                }
                else
                {
                    acks = new uint[count];
                    for (int i = 0; i < count; i++)
                        acks[i] = BinaryPrimitives.ReadUInt32BigEndian(datagram.AsSpan(start + i * 4));
                }
            }

            // LibreMetaverse (like the region's own receive path) reads the message number at byte 6 and does not skip an extra header, and no viewer sends one. A capture is taken as it is, so
            // the extra header's bytes are cut out here and the packet is handed on as if it had none.
            byte[] body = datagram;
            if (datagram[5] != 0 && numberAt < datagram.Length)
            {
                body = new byte[datagram.Length - datagram[5]];
                Array.Copy(datagram, 0, body, 0, 5);
                Array.Copy(datagram, numberAt, body, 6, datagram.Length - numberAt);
            }

            Packet message = acksValid ? Build(body, (flags & FlagZerocoded) != 0) : null;
            string name = "?";
            if (message != null)
            {
                if (message.Type == PacketType.Default)
                    message = null;
                else
                    name = message.Type.ToString();
            }

            return new LludpPacket
            {
                HeaderValid = true,
                Zerocoded = (flags & FlagZerocoded) != 0,
                Reliable = (flags & FlagReliable) != 0,
                Resent = (flags & FlagResent) != 0,
                Sequence = sequence,
                AppendedAcks = acks,
                Number = number,
                Message = message,
                Name = name,
            };
        }

        /// <summary>The message number the way the wire frames it: one byte (high), 0xFF and a byte (medium), 0xFFFF and two bytes (low), 0xFFFFFF and a byte (fixed).</summary>
        private static string NumberAt(byte[] d, int at)
        {
            if (at >= d.Length)
                return "none";
            if (d[at] != 0xFF)
                return "H" + d[at].ToString(CultureInfo.InvariantCulture);
            if (at + 1 >= d.Length)
                return "none";
            if (d[at + 1] != 0xFF)
                return "M" + d[at + 1].ToString(CultureInfo.InvariantCulture);
            if (at + 3 >= d.Length)
                return "none";
            if (d[at + 2] == 0xFF)
                return "F" + d[at + 3].ToString(CultureInfo.InvariantCulture);
            return "L" + BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(at + 2)).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The region's own call: the whole datagram and the index of its last byte; <c>BuildPacket</c> reads the header, strips the appended acknowledgements and expands zero-coding.</summary>
        private static Packet Build(byte[] datagram, bool zerocoded)
        {
            try
            {
                int end = datagram.Length - 1;
                byte[] zeroBuffer = zerocoded ? (_zeroBuffer ??= new byte[ZeroBufferSize]) : null;
                return Packet.BuildPacket((byte[])datagram.Clone(), ref end, zeroBuffer);
            }
            catch (Exception)
            {
                // A malformed body: MalformedDataException, IndexOutOfRangeException, a bad block count. The caller records a "?".
                return null;
            }
        }
    }
}
