using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.ClientStack.LindenUDP;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The viewer's <c>GameControlData</c> (High 33, NotTrusted, Zerocoded: ADR scripting/0009 points 2 and 3), decoded by Halcyon itself because LibreMetaverse does not know the message. The tests feed
    /// the decoder raw datagrams: the message template's layout (the AgentData block with Packet and ActionMode, then four variable blocks each with a one-byte count), zero-coded and not, with the
    /// values the viewer leaves out, with more than the region keeps, and cut short everywhere. A packet the decoder cannot read is dropped (null) and nothing of its bytes is logged.
    /// </summary>
    [TestFixture]
    public class GameControlDecoderTests
    {
        private static readonly UUID Agent = new UUID("11111111-2222-3333-4444-555555555555");
        private static readonly UUID Session = new UUID("66666666-7777-8888-9999-aaaaaaaaaaaa");

        private const byte Zerocoded = 0x80, Reliable = 0x40, Resent = 0x20, AppendedAcks = 0x10;

        /// <summary>
        /// Golden bytes, written by hand from the template and not by the encoder under test: reliable, sequence 7, no extra header, message 33, the two ids, Packet 5, ActionMode 1 (mouselook), two axes
        /// (1000 and -1000 as little-endian S16), one button mask (0x80000001), five modal axes (1, 2, 3, 4, 5), one modal mask (0x00000801).
        /// </summary>
        private static readonly byte[] Golden =
        {
            0x40, 0x00, 0x00, 0x00, 0x07, 0x00,
            0x21,
            0x11, 0x11, 0x11, 0x11, 0x22, 0x22, 0x33, 0x33, 0x44, 0x44, 0x55, 0x55, 0x55, 0x55, 0x55, 0x55,
            0x66, 0x66, 0x66, 0x66, 0x77, 0x77, 0x88, 0x88, 0x99, 0x99, 0xaa, 0xaa, 0xaa, 0xaa, 0xaa, 0xaa,
            0x05, 0x01,
            0x02, 0xe8, 0x03, 0x18, 0xfc,
            0x01, 0x01, 0x00, 0x00, 0x80,
            0x05, 0x01, 0x00, 0x02, 0x00, 0x03, 0x00, 0x04, 0x00, 0x05, 0x00,
            0x01, 0x01, 0x08, 0x00, 0x00,
        };

        // ---------------------------------------------------------------- building a datagram

        private static void Short(List<byte> to, short v) { to.Add((byte)(v & 0xff)); to.Add((byte)((v >> 8) & 0xff)); }

        private static void Int(List<byte> to, uint v) { for (int i = 0; i < 4; i++) to.Add((byte)((v >> (8 * i)) & 0xff)); }

        private static byte[] Body(byte packet, byte mode, short[] axes, uint[] buttons, short[] modeAxes, uint[] modeButtons)
        {
            List<byte> body = new List<byte> { 33 };
            body.AddRange(Agent.GetBytes());
            body.AddRange(Session.GetBytes());
            body.Add(packet);
            body.Add(mode);
            body.Add((byte)axes.Length);
            foreach (short a in axes) Short(body, a);
            body.Add((byte)buttons.Length);
            foreach (uint b in buttons) Int(body, b);
            body.Add((byte)modeAxes.Length);
            foreach (short a in modeAxes) Short(body, a);
            body.Add((byte)modeButtons.Length);
            foreach (uint b in modeButtons) Int(body, b);
            return body.ToArray();
        }

        /// <summary>Zero-coding as the protocol has it: a run of zero bytes is a zero and the run's length (at most 255).</summary>
        private static byte[] ZeroCode(byte[] data)
        {
            List<byte> output = new List<byte>();
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] != 0)
                {
                    output.Add(data[i]);
                    continue;
                }
                int run = 0;
                while (i < data.Length && data[i] == 0 && run < 255) { run++; i++; }
                i--;
                output.Add(0);
                output.Add((byte)run);
            }
            return output.ToArray();
        }

        private static byte[] Datagram(byte[] body, byte flags = Reliable, uint sequence = 7, byte[] extra = null, uint[] acks = null, bool zero = false)
        {
            List<byte> bytes = new List<byte>();
            byte f = (byte)(flags | (zero ? Zerocoded : 0) | (acks != null ? AppendedAcks : 0));
            bytes.Add(f);
            bytes.Add((byte)(sequence >> 24)); bytes.Add((byte)(sequence >> 16)); bytes.Add((byte)(sequence >> 8)); bytes.Add((byte)sequence);
            bytes.Add((byte)(extra == null ? 0 : extra.Length));
            if (extra != null) bytes.AddRange(extra);
            bytes.AddRange(zero ? ZeroCode(body) : body);
            if (acks != null)
            {
                foreach (uint ack in acks) { bytes.Add((byte)(ack >> 24)); bytes.Add((byte)(ack >> 16)); bytes.Add((byte)(ack >> 8)); bytes.Add((byte)ack); }
                bytes.Add((byte)acks.Length);
            }
            return bytes.ToArray();
        }

        private static GameControlPacket Decode(byte[] bytes)
        {
            return GameControlWire.TryDecode(bytes, bytes.Length);
        }

        // ---------------------------------------------------------------- recognising the message

        [Test]
        public void OnlyHighFrequencyMessage33IsGameControlData()
        {
            Assert.That(GameControlWire.IsGameControlData(Golden, Golden.Length), Is.True);

            byte[] other = (byte[])Golden.Clone();
            other[6] = 32;   // GameControlInput: no target viewer sends it and the region ignores it
            Assert.That(GameControlWire.IsGameControlData(other, other.Length), Is.False);
            other[6] = 34;
            Assert.That(GameControlWire.IsGameControlData(other, other.Length), Is.False);

            byte[] medium = new byte[] { 0x40, 0, 0, 0, 1, 0, 0xff, 33, 0, 0, 0, 0 };
            Assert.That(GameControlWire.IsGameControlData(medium, medium.Length), Is.False, "a medium-frequency message 33 is another message");
            byte[] low = new byte[] { 0x40, 0, 0, 0, 1, 0, 0xff, 0xff, 0, 33, 0, 0 };
            Assert.That(GameControlWire.IsGameControlData(low, low.Length), Is.False, "and so is a low-frequency one");
            Assert.That(GameControlWire.IsGameControlData(new byte[] { 0x40, 0, 0, 0, 1 }, 5), Is.False, "and a datagram too short to have a message number");
        }

        [Test]
        public void TheExtraHeaderIsSkippedWhenFindingTheMessageNumber()
        {
            byte[] body = Body(1, 0, new short[] { 5 }, new uint[0], new short[0], new uint[0]);
            byte[] bytes = Datagram(body, extra: new byte[] { 0x21, 0x21 });

            Assert.That(GameControlWire.IsGameControlData(bytes, bytes.Length), Is.True);
            Assert.That(Decode(bytes).State.Axes[0], Is.EqualTo((short)5));

            // a 0x21 in the extra header is not the message number
            byte[] decoy = Datagram(Body(1, 0, new short[0], new uint[0], new short[0], new uint[0]).Select((b, i) => i == 0 ? (byte)32 : b).ToArray(), extra: new byte[] { 0x21 });
            Assert.That(GameControlWire.IsGameControlData(decoy, decoy.Length), Is.False);
        }

        // ---------------------------------------------------------------- the golden bytes

        [Test]
        public void TheGoldenDatagramDecodesToEveryField()
        {
            GameControlPacket packet = Decode(Golden);

            Assert.That(packet, Is.Not.Null);
            Assert.That(packet.AgentId, Is.EqualTo(Agent));
            Assert.That(packet.SessionId, Is.EqualTo(Session));
            Assert.That(packet.Reliable, Is.True);
            Assert.That(packet.Resent, Is.False);
            Assert.That(packet.Sequence, Is.EqualTo(7u));
            Assert.That(packet.AppendedAcks, Is.Empty);
            GameControlState state = packet.State;
            Assert.That(state.Packet, Is.EqualTo((byte)5));
            Assert.That(state.ActionMode, Is.EqualTo((byte)1));
            Assert.That(state.Axes, Is.EqualTo(new short[] { 1000, -1000, 0, 0, 0, 0 }), "six canonical axes, the missing ones zero");
            Assert.That(state.Buttons, Is.EqualTo(0x80000001u));
            Assert.That(state.ModeAxes, Is.EqualTo(new short[] { 1, 2, 3, 4, 5 }));
            Assert.That(state.ModeButtons, Is.EqualTo(0x801u));
        }

        [Test]
        public void TheFlagsAndTheSequenceAreTheHeadersOwn()
        {
            byte[] bytes = Datagram(Body(1, 0, new short[0], new uint[0], new short[0], new uint[0]), flags: Resent, sequence: 0x01020304);

            GameControlPacket packet = Decode(bytes);

            Assert.That(packet.Reliable, Is.False);
            Assert.That(packet.Resent, Is.True);
            Assert.That(packet.Sequence, Is.EqualTo(0x01020304u), "big-endian, as the protocol's header is");
        }

        [Test]
        public void ZeroCodedAndPlainDatagramsDecodeAlike()
        {
            byte[] body = Body(200, 4, new short[] { 0, 0, 0, 0, 0, 12000 }, new uint[] { 0 }, new short[] { 0, 0, 640, 360, 16384, 0 }, new uint[] { 0 });

            GameControlPacket plain = Decode(Datagram(body));
            GameControlPacket zero = Decode(Datagram(body, zero: true));

            Assert.That(ZeroCode(body).Length, Is.LessThan(body.Length), "the setup: the body has runs of zeros");
            Assert.That(zero, Is.Not.Null);
            Assert.That(zero.State.Axes, Is.EqualTo(plain.State.Axes));
            Assert.That(zero.State.Axes[5], Is.EqualTo((short)12000));
            Assert.That(zero.State.ModeAxes, Is.EqualTo(plain.State.ModeAxes));
            Assert.That(zero.State.Packet, Is.EqualTo((byte)200));
            Assert.That(zero.AgentId, Is.EqualTo(Agent));
        }

        [Test]
        public void AnyPrefixShorterThanTheWholeIsDroppedNotRead()
        {
            for (int length = 0; length < Golden.Length; length++)
            {
                byte[] cut = Golden.Take(length).ToArray();
                Assert.That(GameControlWire.TryDecode(cut, cut.Length), Is.Null, "a datagram cut at " + length + " bytes");
            }

            byte[] zeroed = Datagram(Body(5, 1, new short[] { 1000, -1000 }, new uint[] { 0x80000001 }, new short[] { 1, 2, 3, 4, 5 }, new uint[] { 0x801 }), zero: true);
            for (int length = 0; length < zeroed.Length; length++)
            {
                byte[] cut = zeroed.Take(length).ToArray();
                Assert.That(GameControlWire.TryDecode(cut, cut.Length), Is.Null, "a zero-coded datagram cut at " + length + " bytes");
            }
        }

        [Test]
        public void ALengthThatIsLongerThanTheBufferIsDroppedNotRead()
        {
            Assert.That(GameControlWire.TryDecode(Golden, Golden.Length + 10), Is.Null);
            Assert.That(GameControlWire.TryDecode(null, 0), Is.Null);
            Assert.That(GameControlWire.TryDecode(Golden, -1), Is.Null);
        }

        [Test]
        public void ABlockCountTheLengthCannotHoldIsDropped()
        {
            byte[] body = Body(1, 0, new short[] { 1, 2 }, new uint[0], new short[0], new uint[0]);
            body[16 + 16 + 1 + 2] = 255;   // the axes block says 255 values, there are two

            Assert.That(Decode(Datagram(body)), Is.Null);
        }

        [Test]
        public void ADatagramWhoseHeaderCountsMoreAcknowledgementsThanItHoldsIsDropped()
        {
            byte[] bytes = Datagram(Body(1, 0, new short[0], new uint[0], new short[0], new uint[0]), acks: new uint[] { 1 });
            bytes[bytes.Length - 1] = 200;

            Assert.That(Decode(bytes), Is.Null);
        }

        // ---------------------------------------------------------------- what is kept

        [Test]
        public void TheViewerLeavesTrailingZeroesOutAndTheRegionZeroesWhatIsNotThere()
        {
            GameControlState state = Decode(Datagram(Body(1, 0, new short[0], new uint[0], new short[0], new uint[0]))).State;

            Assert.That(state.Axes, Is.EqualTo(new short[6]));
            Assert.That(state.Buttons, Is.EqualTo(0u), "no Buttons value is no buttons");
            Assert.That(state.ModeAxes, Is.Empty);
            Assert.That(state.ModeButtons, Is.EqualTo(0u));
        }

        [Test]
        public void OnlyTheFirstSixAxesAreKeptAndTheRestIgnored()
        {
            GameControlState state = Decode(Datagram(Body(1, 0, new short[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }, new uint[0], new short[0], new uint[0]))).State;

            Assert.That(state.Axes, Is.EqualTo(new short[] { 1, 2, 3, 4, 5, 6 }));
        }

        [Test]
        public void OnlyTheFirstButtonsValueIsKeptAndAllThirtyTwoBitsOfIt()
        {
            GameControlState state = Decode(Datagram(Body(1, 0, new short[0], new uint[] { 0xffffffff, 1 }, new short[0], new uint[] { 0xc0000000, 2 }))).State;

            Assert.That(state.Buttons, Is.EqualTo(0xffffffffu), "the bits 21 to 31 have no LSL name and are kept all the same; there is no cap on the buttons held");
            Assert.That(state.ModeButtons, Is.EqualTo(0xc0000000u));
        }

        [Test]
        public void TheModeAxesAreKeptAsSentUpToSixteenAndTheModeIsKeptWhateverItIs()
        {
            short[] twenty = Enumerable.Range(1, 20).Select(i => (short)i).ToArray();

            GameControlState state = Decode(Datagram(Body(1, 77, new short[0], new uint[0], twenty, new uint[0]))).State;

            Assert.That(state.ActionMode, Is.EqualTo((byte)77), "an unknown mode is kept as sent");
            Assert.That(state.ModeAxes, Is.EqualTo(twenty.Take(16).ToArray()));
        }

        [Test]
        public void ExtraBytesAfterTheLastBlockAreIgnored()
        {
            byte[] body = Body(3, 0, new short[] { 9 }, new uint[0], new short[0], new uint[0]).Concat(new byte[] { 9, 9, 9, 9, 9, 9 }).ToArray();

            Assert.That(Decode(Datagram(body)).State.Axes[0], Is.EqualTo((short)9));
        }

        [Test]
        public void AppendedAcknowledgementsAreReadAndAreNotTheBody()
        {
            byte[] body = Body(3, 0, new short[] { 9 }, new uint[0], new short[0], new uint[0]);

            GameControlPacket packet = Decode(Datagram(body, acks: new uint[] { 0x01020304, 77 }));
            GameControlPacket zero = Decode(Datagram(body, acks: new uint[] { 0x01020304, 77 }, zero: true));

            Assert.That(packet.AppendedAcks, Is.EqualTo(new uint[] { 0x01020304, 77 }));
            Assert.That(packet.State.Axes[0], Is.EqualTo((short)9));
            Assert.That(zero.AppendedAcks, Is.EqualTo(new uint[] { 0x01020304, 77 }), "the acknowledgements follow a zero-coded body and are not zero-coded themselves");
            Assert.That(zero.State.Axes[0], Is.EqualTo((short)9));
        }

        [Test]
        public void AZeroRunThatWouldExpandWithoutBoundIsDropped()
        {
            List<byte> bomb = new List<byte> { Zerocoded, 0, 0, 0, 1, 0, 33 };
            for (int i = 0; i < 200; i++) { bomb.Add(0); bomb.Add(255); }

            Assert.That(GameControlWire.TryDecode(bomb.ToArray(), bomb.Count), Is.Null);
        }

        // ---------------------------------------------------------------- numbers

        [Test]
        public void AnAxisIsTheValueOver32767AndNothingIsFlippedOrCorrected()
        {
            Assert.That(GameControlState.AxisValue(0), Is.EqualTo(0f));
            Assert.That(GameControlState.AxisValue(32767), Is.EqualTo(1f));
            Assert.That(GameControlState.AxisValue(-32767), Is.EqualTo(-1f));
            Assert.That(GameControlState.AxisValue(-32768), Is.EqualTo(-1f), "clamped: -32768 is -1");
            Assert.That(GameControlState.AxisValue(16384), Is.EqualTo(16384f / 32767f).Within(1e-7f));
            Assert.That(GameControlState.AxisValue(-1000), Is.EqualTo(-1000f / 32767f).Within(1e-7f), "the sign is the viewer's");
        }

        // ---------------------------------------------------------------- change

        [Test]
        public void StatesAreTheSameInputWhenOnlyTheHarmlessDifferences()
        {
            GameControlState a = new GameControlState(1, 0, new short[] { 5 }, 2, new short[] { 7 }, 9);

            Assert.That(a.SameInputAs(new GameControlState(2, 0, new short[] { 5, 0, 0, 0, 0, 0 }, 2, new short[] { 7, 0, 0 }, 9)), Is.True, "another Packet number, and trailing zeros the viewer left out");
            Assert.That(a.SameInputAs(new GameControlState(1, 0, new short[] { 6 }, 2, new short[] { 7 }, 9)), Is.False, "an axis");
            Assert.That(a.SameInputAs(new GameControlState(1, 0, new short[] { 5 }, 3, new short[] { 7 }, 9)), Is.False, "a button");
            Assert.That(a.SameInputAs(new GameControlState(1, 1, new short[] { 5 }, 2, new short[] { 7 }, 9)), Is.False, "the mode");
            Assert.That(a.SameInputAs(new GameControlState(1, 0, new short[] { 5 }, 2, new short[] { 8 }, 9)), Is.False, "a modal axis");
            Assert.That(a.SameInputAs(new GameControlState(1, 0, new short[] { 5 }, 2, new short[] { 7 }, 10)), Is.False, "a modal button");
            Assert.That(a.SameInputAs(null), Is.False);
        }

        /// <summary>Seeded random datagrams, a quarter of them with a plausible header and a third with zero runs: the decoder reads or drops them and never throws (review of brief 123 item B8).</summary>
        [Test]
        public void TheDecoderNeverThrowsOnRandomAndHostileBytes()
        {
            Random random = new Random(1234);
            for (int n = 0; n < 20000; n++)
            {
                int length = random.Next(0, 3400);
                byte[] data = new byte[length + random.Next(0, 3)];
                random.NextBytes(data);
                if (length > 7)
                {
                    data[5] = (byte)(random.Next(4) == 0 ? random.Next(256) : 0);
                    int at = 6 + data[5];
                    if (at < length) data[at] = GameControlWire.MessageNumber;
                    if (random.Next(3) == 0) for (int i = at + 1; i < length; i++) if (random.Next(3) == 0) data[i] = 0;
                }
                Assert.DoesNotThrow(() =>
                {
                    if (GameControlWire.IsGameControlData(data, length))
                        GameControlWire.TryDecode(data, length);
                });
            }
        }
    }
}
