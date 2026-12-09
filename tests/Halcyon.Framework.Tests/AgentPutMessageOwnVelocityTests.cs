using System;
using System.Collections.Generic;
using System.IO;
using Halcyon.Framework.Communications.Messages;
using LibreMetaverse;
using NUnit.Framework;
using ProtoBuf;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// An avatar's own velocity crosses a border (ADR 0050 point 9, handoff brief 63d-c stage C1; ADR 0047 point 3: within a minor a message changes only by addition): two optional fields at the end of
    /// <c>AgentPutMessage</c>, 47 <c>OwnVelocity</c> and 48 <c>FloorVelocity</c> (45 and 46 are kept for the ride's id and the place on it), written only when they are not zero, so that a message with neither is the
    /// bytes of 10.0.x and a region of 10.0.x skips what it does not know.
    /// </summary>
    [TestFixture]
    public class AgentPutMessageOwnVelocityTests
    {
        private static readonly UUID AgentId = UUID.Random();
        private static readonly UUID SessionId = UUID.Random();
        private static readonly UUID AnimationId = UUID.Random();
        private static readonly AvatarAppearance Appearance = new AvatarAppearance(AgentId);

        private static AgentData Agent(Vector3 own, Vector3 floor)
        {
            return new AgentData
            {
                AgentID = AgentId, SessionID = SessionId, Appearance = Appearance, Groups = new AgentGroupData[0],
                Anims = new[] { new Animation { AnimID = AnimationId, ObjectID = UUID.Zero, SequenceNum = 1 } },
                AgentPrefs = new AgentPreferencesData(), Throttles = new byte[28], CallbackURI = "http://sim.example.org:9000/agent/x/1/release/",
                SerializedAttachments = new List<byte[]>(), RemoteAgents = new List<RemotePresenceInfo>(),
                Position = new Vector3(1f, 100f, 30f), Velocity = new Vector3(7f, 0f, -2f), Size = new Vector3(0f, 0f, 1.8f),
                OwnVelocity = own, FloorVelocity = floor,
            };
        }

        private static byte[] Write(AgentPutMessage message)
        {
            using MemoryStream stream = new MemoryStream();
            ProtoBuf.Serializer.Serialize(stream, message);
            return stream.ToArray();
        }

        private static T Read<T>(byte[] bytes)
        {
            using MemoryStream stream = new MemoryStream(bytes);
            return ProtoBuf.Serializer.Deserialize<T>(stream);
        }

        /// <summary>What a region of 10.0.x knows of the avatar's message: a few of its members, and no 47 or 48 (a reader skips a field it has no member for).</summary>
        [ProtoContract]
        private class AgentPutMessageOfTenZero
        {
            [ProtoMember(1)] public Guid AgentId;
            [ProtoMember(5)] public Vector3 Position;
            [ProtoMember(6)] public Vector3 Velocity;
            [ProtoMember(21)] public bool AlwaysRun;
        }

        [Test]
        public void BothFieldsSurviveTheMessage()
        {
            Vector3 own = new Vector3(8.25f, -3.5f, 12f);
            Vector3 floor = new Vector3(5f, 0f, 0f);

            AgentData back = Read<AgentPutMessage>(Write(AgentPutMessage.FromAgentData(Agent(own, floor)))).ToAgentData();

            Assert.That(back.OwnVelocity, Is.EqualTo(own));
            Assert.That(back.FloorVelocity, Is.EqualTo(floor));
            Assert.That(back.Velocity, Is.EqualTo(new Vector3(7f, 0f, -2f)), "field 6 is the whole velocity as ever");
        }

        [Test]
        public void AMessageWithoutThemReadsZeroAndIsTheBytesOfTenZero()
        {
            byte[] without = Write(AgentPutMessage.FromAgentData(Agent(Vector3.Zero, Vector3.Zero)));

            AgentData back = Read<AgentPutMessage>(without).ToAgentData();
            Assert.That(back.OwnVelocity, Is.EqualTo(Vector3.Zero));
            Assert.That(back.FloorVelocity, Is.EqualTo(Vector3.Zero));

            AgentPutMessage message = Read<AgentPutMessage>(without);
            Assert.That(message.OwnVelocity, Is.Null, "a zero is not written: a zero and an absent field mean the same (ADR 0050 point 9)");
            Assert.That(message.FloorVelocity, Is.Null);
        }

        [Test]
        public void TheFieldsAreAppendedAtNumbers47And48AndEveryEarlierByteIsTheSame()
        {
            byte[] without = Write(AgentPutMessage.FromAgentData(Agent(Vector3.Zero, Vector3.Zero)));
            byte[] ownOnly = Write(AgentPutMessage.FromAgentData(Agent(new Vector3(1f, 2f, 3f), Vector3.Zero)));
            byte[] both = Write(AgentPutMessage.FromAgentData(Agent(new Vector3(1f, 2f, 3f), new Vector3(4f, 5f, 6f))));

            Assert.That(ownOnly.AsSpan(0, without.Length).ToArray(), Is.EqualTo(without), "added at the end: a region of 10.0.x reads everything before as it did");
            Assert.That(ownOnly[without.Length], Is.EqualTo(0xFA), "field 47, length-delimited: (47 << 3) | 2 = 378, the bytes FA 02");
            Assert.That(ownOnly[without.Length + 1], Is.EqualTo(0x02));

            int at = ownOnly.Length;
            Assert.That(both.AsSpan(0, at).ToArray(), Is.EqualTo(ownOnly));
            Assert.That(both[at], Is.EqualTo(0x82), "field 48, length-delimited: (48 << 3) | 2 = 386, the bytes 82 03");
            Assert.That(both[at + 1], Is.EqualTo(0x03));
        }

        [Test]
        public void AnAvatarThatRidesNothingWritesNeitherOfTheRideFields()
        {
            byte[] bytes = Write(AgentPutMessage.FromAgentData(Agent(new Vector3(1f, 2f, 3f), new Vector3(4f, 5f, 6f))));

            // the ride's id and the place on it are written only for an avatar that rides (AgentPutMessageRideTests): the bytes of a message without them are those of 10.0.x
            Assert.That(ContainsTag(bytes, 45), Is.False);
            Assert.That(ContainsTag(bytes, 46), Is.False);
        }

        /// <summary>Walks the message's top-level fields and says whether one has the number.</summary>
        private static bool ContainsTag(byte[] bytes, int number)
        {
            int at = 0;
            while (at < bytes.Length)
            {
                ulong tag = Varint(bytes, ref at);
                int wire = (int)(tag & 7);
                if ((int)(tag >> 3) == number)
                    return true;
                switch (wire)
                {
                    case 0: Varint(bytes, ref at); break;
                    case 1: at += 8; break;
                    case 2: { int length = (int)Varint(bytes, ref at); at += length; break; }
                    case 5: at += 4; break;
                    default: throw new InvalidDataException("wire type " + wire);
                }
            }

            return false;
        }

        private static ulong Varint(byte[] bytes, ref int at)
        {
            ulong value = 0;
            for (int shift = 0; ; shift += 7)
            {
                byte b = bytes[at++];
                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                    return value;
            }
        }

        [Test]
        public void ARegionOfTenZeroReadsTheMessageAndSkipsTheNewFields()
        {
            byte[] bytes = Write(AgentPutMessage.FromAgentData(Agent(new Vector3(8f, 0f, 0f), new Vector3(5f, 0f, 0f))));

            AgentPutMessageOfTenZero old = Read<AgentPutMessageOfTenZero>(bytes);

            Assert.That(old.AgentId, Is.EqualTo(AgentId.Guid));
            Assert.That(old.Position, Is.EqualTo(new Vector3(1f, 100f, 30f)));
            Assert.That(old.Velocity, Is.EqualTo(new Vector3(7f, 0f, -2f)), "field 6 is untouched: the previous minor seeds the whole velocity, as it always did");
        }
    }
}
