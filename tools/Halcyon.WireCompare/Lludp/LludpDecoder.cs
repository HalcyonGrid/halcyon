using System;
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
        public static LludpPacket Decode(byte[] datagram)
        {
            throw new NotImplementedException();
        }
    }
}
