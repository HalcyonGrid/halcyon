// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Buffers;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.ClientStack.LindenUDP
{
    /// <summary>One decoded <c>GameControlData</c> datagram: who it says it is from, the state, and the header's own fields the stack's acknowledgement handling needs.</summary>
    public sealed class GameControlPacket
    {
        public UUID AgentId { get; }
        public UUID SessionId { get; }
        public GameControlState State { get; }
        public bool Reliable { get; }
        public bool Resent { get; }
        public uint Sequence { get; }

        /// <summary>The acknowledgements the datagram carried at its end (empty for none), which the stack handles as for every other packet.</summary>
        public uint[] AppendedAcks { get; }

        public GameControlPacket(UUID agentId, UUID sessionId, GameControlState state, bool reliable, bool resent, uint sequence, uint[] appendedAcks)
        {
            AgentId = agentId;
            SessionId = sessionId;
            State = state;
            Reliable = reliable;
            Resent = resent;
            Sequence = sequence;
            AppendedAcks = appendedAcks ?? new uint[0];
        }
    }

    /// <summary>
    /// The viewer's <c>GameControlData</c> (message 33, High frequency, NotTrusted, Zerocoded) read by Halcyon itself, because LibreMetaverse 3.5.0 does not know the message and would log the datagram's bytes as
    /// malformed (handoff brief 123 item B8, ADR scripting/0009 point 2 and question 5). The template's layout is: AgentData (AgentID, SessionID, Packet U8, ActionMode U8), then four variable blocks each with a
    /// one-byte count: Axes (S16), Buttons (U32), ModeAxes (S16) and ModeButtons (U32), all little-endian. The decoder reads nothing it was not given: a short datagram, a count the bytes cannot hold, a zero-coded
    /// run that does not end or a body that expands past <see cref="MaxBody"/> gives null, and nothing of the bytes is logged. When LibreMetaverse gains the message, its class replaces this one.
    /// </summary>
    public static class GameControlWire
    {
        public const byte MessageNumber = 33;

        private const byte Zerocoded = 0x80, Reliable = 0x40, Resent = 0x20, AppendedAcks = 0x10;
        private const int HeaderLength = 6;

        /// <summary>The largest body the decoder expands. The message has at most 1 + 34 + 1 + 510 + 1 + 1020 + 1 + 510 + 1 + 1020 bytes with every count at its maximum, so a larger one is not the message.</summary>
        private const int MaxBody = 3200;

        /// <summary>Whether the datagram's message number is High frequency 33. The extra header, whose length is the sixth byte, is skipped, and a medium or low frequency number (a first byte of 0xFF) is another message.</summary>
        public static bool IsGameControlData(byte[] data, int length)
        {
            if (data == null || length < HeaderLength + 1 || length > data.Length)
                return false;
            int at = HeaderLength + data[5];
            return at < length && data[at] == MessageNumber;
        }

        /// <summary>The datagram as a <see cref="GameControlPacket"/>, or null when it is not one the template's layout can hold.</summary>
        public static GameControlPacket TryDecode(byte[] data, int length)
        {
            if (data == null || length < HeaderLength + 1 || length > data.Length)
                return null;

            byte flags = data[0];
            uint sequence = ((uint)data[1] << 24) | ((uint)data[2] << 16) | ((uint)data[3] << 8) | data[4];
            int start = HeaderLength + data[5];
            if (start >= length || data[start] != MessageNumber)
                return null;

            int end = length;
            uint[] acks = new uint[0];
            if ((flags & AppendedAcks) != 0)
            {
                int count = data[length - 1];
                end = length - 1 - 4 * count;
                if (end <= start)
                    return null;
                acks = new uint[count];
                for (int i = 0; i < count; i++)
                {
                    int at = end + 4 * i;
                    acks[i] = ((uint)data[at] << 24) | ((uint)data[at + 1] << 16) | ((uint)data[at + 2] << 8) | data[at + 3];
                }
            }

            byte[] body = (flags & Zerocoded) != 0 ? Expand(data, start, end) : Copy(data, start, end);
            if (body == null)
                return null;

            return Read(body, flags, sequence, acks);
        }

        private static byte[] Copy(byte[] data, int start, int end)
        {
            if (end - start > MaxBody)
                return null;
            byte[] body = new byte[end - start];
            Buffer.BlockCopy(data, start, body, 0, body.Length);
            return body;
        }

        /// <summary>Zero-decoding: a zero byte is followed by the length of its run. A zero as the last byte has no length and the datagram is cut.</summary>
        private static byte[] Expand(byte[] data, int start, int end)
        {
            // The scratch buffer is pooled (a datagram at the viewer's rate would otherwise allocate 3200 bytes each); it is cleared first, because a run of zeros is written by leaving them.
            byte[] body = ArrayPool<byte>.Shared.Rent(MaxBody);
            try
            {
                Array.Clear(body, 0, MaxBody);
                int length = 0;
                for (int i = start; i < end; i++)
                {
                    if (data[i] != 0)
                    {
                        if (length >= MaxBody)
                            return null;
                        body[length++] = data[i];
                        continue;
                    }

                    if (i + 1 >= end)
                        return null;
                    int run = data[++i];
                    if (length + run > MaxBody)
                        return null;
                    length += run;
                }

                byte[] exact = new byte[length];
                Buffer.BlockCopy(body, 0, exact, 0, length);
                return exact;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(body);
            }
        }

        private static GameControlPacket Read(byte[] body, byte flags, uint sequence, uint[] acks)
        {
            const int Ids = 1 + 16 + 16 + 2;
            if (body.Length < Ids + 1)
                return null;

            UUID agent = new UUID(body, 1);
            UUID session = new UUID(body, 17);
            byte packet = body[33];
            byte mode = body[34];
            int at = 35;

            if (!Block(body, ref at, 2, out int axisCount, out int axesAt)
                || !Block(body, ref at, 4, out int buttonCount, out int buttonsAt)
                || !Block(body, ref at, 2, out int modeAxisCount, out int modeAxesAt)
                || !Block(body, ref at, 4, out int modeButtonCount, out int modeButtonsAt))
                return null;

            short[] axes = new short[GameControlState.AxisCount];
            for (int i = 0; i < axes.Length && i < axisCount; i++)
                axes[i] = (short)(body[axesAt + 2 * i] | (body[axesAt + 2 * i + 1] << 8));

            short[] modeAxes = new short[Math.Min(modeAxisCount, GameControlState.MaxModeAxes)];
            for (int i = 0; i < modeAxes.Length; i++)
                modeAxes[i] = (short)(body[modeAxesAt + 2 * i] | (body[modeAxesAt + 2 * i + 1] << 8));

            uint buttons = buttonCount > 0 ? Word(body, buttonsAt) : 0;
            uint modeButtons = modeButtonCount > 0 ? Word(body, modeButtonsAt) : 0;

            return new GameControlPacket(agent, session, new GameControlState(packet, mode, axes, buttons, modeAxes, modeButtons), (flags & Reliable) != 0, (flags & Resent) != 0, sequence, acks);
        }

        /// <summary>A block of a one-byte count and that many values of <paramref name="size"/> bytes; false when the body is too short to hold the count it states.</summary>
        private static bool Block(byte[] body, ref int at, int size, out int count, out int valuesAt)
        {
            count = 0;
            valuesAt = 0;
            if (at >= body.Length)
                return false;
            count = body[at++];
            valuesAt = at;
            if (count * size > body.Length - at)
                return false;
            at += count * size;
            return true;
        }

        private static uint Word(byte[] body, int at)
        {
            return (uint)(body[at] | (body[at + 1] << 8) | (body[at + 2] << 16) | (body[at + 3] << 24));
        }
    }
}
