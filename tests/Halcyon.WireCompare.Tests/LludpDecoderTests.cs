using System;
using System.Linq;
using Halcyon.WireCompare.Lludp;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The LLUDP layer on packets LibreMetaverse writes: the flags, the sequence, the appended acknowledgements, the three message-number widths, zero-coding, and the bodies that do not decode.</summary>
    [TestFixture]
    public class LludpDecoderTests
    {
        private static AgentUpdatePacket AgentUpdate()
        {
            AgentUpdatePacket p = (AgentUpdatePacket)Packet.BuildPacket(PacketType.AgentUpdate);
            p.AgentData.AgentID = UUID.Random();
            p.AgentData.SessionID = UUID.Random();
            p.AgentData.BodyRotation = Quaternion.Identity;
            p.AgentData.HeadRotation = Quaternion.Identity;
            p.AgentData.ControlFlags = 3;
            p.AgentData.Far = 128f;
            return p;
        }

        private static byte[] Bytes(Packet p, uint sequence, bool reliable = false, bool resent = false, bool zerocoded = false, uint[] acks = null)
        {
            return WireBytes.Of(p, sequence, reliable, resent, zerocoded, acks);
        }

        /// <summary>A packet of the type with every block present and empty, for the message classes the tests do not fill by hand.</summary>
        private static byte[] Blank(PacketType type, uint sequence)
        {
            Packet p = Packet.BuildPacket(type);
            foreach (System.Reflection.FieldInfo field in p.GetType().GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly))
            {
                if (field.FieldType.IsArray)
                {
                    field.SetValue(p, Array.CreateInstance(field.FieldType.GetElementType(), 0));
                }
                else
                {
                    object block = Activator.CreateInstance(field.FieldType);
                    foreach (System.Reflection.FieldInfo f in block.GetType().GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                    {
                        if (f.FieldType == typeof(byte[]))
                            f.SetValue(block, new byte[16]);
                    }
                    field.SetValue(p, block);
                }
            }
            return WireBytes.Of(p, sequence);
        }

        private static PacketType FirstThatBuilds(PacketFrequency frequency, Func<PacketType, bool> also)
        {
            foreach (PacketType t in Enum.GetValues<PacketType>())
            {
                if (t == PacketType.Default || Packet.BuildPacket(t).Header.Frequency != frequency)
                    continue;
                try
                {
                    Blank(t, 1);
                    if (also(t))
                        return t;
                }
                catch (Exception)
                {
                }
            }
            throw new InvalidOperationException("no message of that frequency builds");
        }

        [Test]
        public void A_high_frequency_packet_gives_its_header_and_name()
        {
            LludpPacket d = LludpDecoder.Decode(Bytes(AgentUpdate(), 77, reliable: true));
            Assert.That(d.HeaderValid, Is.True);
            Assert.That(d.Name, Is.EqualTo("AgentUpdate"));
            Assert.That(d.Sequence, Is.EqualTo(77u));
            Assert.That(d.Reliable, Is.True);
            Assert.That(d.Resent, Is.False);
            Assert.That(d.Zerocoded, Is.False);
            Assert.That(d.Number, Does.StartWith("H"));
            Assert.That(d.Message, Is.InstanceOf<AgentUpdatePacket>());
            Assert.That(d.AppendedAcks, Is.Empty);
        }

        [Test]
        public void A_resent_packet_says_so()
        {
            LludpPacket d = LludpDecoder.Decode(Bytes(AgentUpdate(), 9, reliable: true, resent: true));
            Assert.That(d.Resent, Is.True);
            Assert.That(d.Reliable, Is.True);
        }

        [Test]
        public void Medium_low_and_fixed_message_numbers()
        {
            PacketType medium = FirstThatBuilds(PacketFrequency.Medium, t => LludpDecoder.Decode(Blank(t, 1)).Name == t.ToString());
            PacketType low = FirstThatBuilds(PacketFrequency.Low, t => Blank(t, 1)[8] != 0xFF && LludpDecoder.Decode(Blank(t, 1)).Name == t.ToString());

            LludpPacket m = LludpDecoder.Decode(Blank(medium, 1));
            Assert.That(m.Name, Is.EqualTo(medium.ToString()));
            Assert.That(m.Number, Does.StartWith("M"));

            LludpPacket l = LludpDecoder.Decode(Blank(low, 2));
            Assert.That(l.Name, Is.EqualTo(low.ToString()));
            Assert.That(l.Number, Does.StartWith("L"));

            PacketAckPacket ack = (PacketAckPacket)Packet.BuildPacket(PacketType.PacketAck);
            ack.Packets = new[] { new PacketAckPacket.PacketsBlock { ID = 5 }, new PacketAckPacket.PacketsBlock { ID = 6 } };
            LludpPacket f = LludpDecoder.Decode(Bytes(ack, 3));
            Assert.That(f.Name, Is.EqualTo("PacketAck"));
            Assert.That(f.Number, Is.EqualTo("F251"));
        }

        [Test]
        public void Appended_acknowledgements_are_stripped_and_listed()
        {
            byte[] wire = Bytes(AgentUpdate(), 12, acks: new uint[] { 10, 11, 500 });
            LludpPacket d = LludpDecoder.Decode(wire);
            Assert.That(d.Name, Is.EqualTo("AgentUpdate"));
            Assert.That(d.AppendedAcks, Is.EqualTo(new uint[] { 10, 11, 500 }));
            Assert.That(d.Message, Is.Not.Null);
        }

        [Test]
        public void Zero_coded_packets_decode_with_and_without_appended_acknowledgements()
        {
            AgentUpdatePacket p = AgentUpdate();
            byte[] plain = Bytes(p, 4, zerocoded: false);
            byte[] zero = Bytes(AgentUpdate(), 4, zerocoded: true);
            Assert.That(zero.Length, Is.LessThan(plain.Length), "the packet has runs of zeros to code");

            LludpPacket d = LludpDecoder.Decode(zero);
            Assert.That(d.Zerocoded, Is.True);
            Assert.That(d.Name, Is.EqualTo("AgentUpdate"));
            Assert.That(((AgentUpdatePacket)d.Message).AgentData.ControlFlags, Is.EqualTo(3u));

            LludpPacket withAcks = LludpDecoder.Decode(Bytes(AgentUpdate(), 4, zerocoded: true, acks: new uint[] { 1, 2 }));
            Assert.That(withAcks.Zerocoded, Is.True);
            Assert.That(withAcks.AppendedAcks, Is.EqualTo(new uint[] { 1, 2 }));
            Assert.That(withAcks.Name, Is.EqualTo("AgentUpdate"));
        }

        [Test]
        public void A_body_that_does_not_decode_is_a_question_mark_with_its_number()
        {
            byte[] wire = Bytes(AgentUpdate(), 31, reliable: true);
            byte[] cut = new byte[20];
            Array.Copy(wire, cut, cut.Length);
            LludpPacket d = LludpDecoder.Decode(cut);
            Assert.That(d.HeaderValid, Is.True);
            Assert.That(d.Name, Is.EqualTo("?"));
            Assert.That(d.Message, Is.Null);
            Assert.That(d.Number, Does.StartWith("H"));
            Assert.That(d.Sequence, Is.EqualTo(31u));
            Assert.That(d.Reliable, Is.True);
        }

        [Test]
        public void An_unknown_message_number_is_a_question_mark_with_its_number()
        {
            byte[] wire = { 0x00, 0, 0, 0, 9, 0, 0xC8, 1, 2, 3 };
            LludpPacket d = LludpDecoder.Decode(wire);
            Assert.That(d.Name, Is.EqualTo("?"));
            Assert.That(d.Number, Is.EqualTo("H200"));
            Assert.That(d.Sequence, Is.EqualTo(9u));
        }

        [Test]
        public void An_extra_header_is_skipped_before_the_message_number()
        {
            byte[] wire = Bytes(AgentUpdate(), 6);
            byte[] withExtra = new byte[wire.Length + 3];
            Array.Copy(wire, 0, withExtra, 0, 5);
            withExtra[5] = 3;
            withExtra[6] = 0xAA;
            withExtra[7] = 0xBB;
            withExtra[8] = 0xCC;
            Array.Copy(wire, 6, withExtra, 9, wire.Length - 6);
            LludpPacket d = LludpDecoder.Decode(withExtra);
            Assert.That(d.Name, Is.EqualTo("AgentUpdate"));
        }

        [Test]
        public void Too_short_for_a_header_is_not_an_exception()
        {
            Assert.That(LludpDecoder.Decode(Array.Empty<byte>()).HeaderValid, Is.False);
            Assert.That(LludpDecoder.Decode(new byte[] { 0x40, 0, 0 }).HeaderValid, Is.False);
            LludpPacket d = LludpDecoder.Decode(new byte[] { 0x40, 0, 0, 0, 1, 0 });
            Assert.That(d.Name, Is.EqualTo("?"));
        }

        [Test]
        public void Random_bytes_never_throw()
        {
            Random random = new Random(51);
            for (int i = 0; i < 3000; i++)
            {
                byte[] b = new byte[random.Next(0, 200)];
                random.NextBytes(b);
                if (i % 3 == 0 && b.Length > 0)
                    b[0] |= 0xF0;
                if (i % 5 == 0 && b.Length > 7)
                {
                    b[5] = 0;
                    b[6] = 0xFF;
                    b[7] = 0xFF;
                }
                Assert.DoesNotThrow(() => LludpDecoder.Decode(b), "iteration " + i);
            }
        }
    }
}
