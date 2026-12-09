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
    /// The ride an avatar stands on crosses a border with it (ADR 0050 points 6 and 11, handoff brief 63d-c stage C4; ADR 0047 point 3: within a minor a message changes only by addition): two optional fields of
    /// <c>AgentPutMessage</c>, 45 <c>StandingOnGroup</c> (the link set the avatar rides) and 46 <c>StandingOffset</c> (its place in the frame of that link set's root). An absent 45 is "not riding", and a message
    /// that rides nothing is the bytes of 10.0.x, so a region of 10.0.x reads everything it knew and skips what it does not.
    /// </summary>
    [TestFixture]
    public class AgentPutMessageRideTests
    {
        private static readonly UUID AgentId = UUID.Random();
        private static readonly UUID SessionId = UUID.Random();
        private static readonly UUID AnimationId = UUID.Random();
        private static readonly UUID Ride = UUID.Random();
        private static readonly AvatarAppearance Appearance = new AvatarAppearance(AgentId);

        private static AgentData Agent(UUID ride, Vector3 offset, Vector3? own = null)
        {
            return new AgentData
            {
                AgentID = AgentId, SessionID = SessionId, Appearance = Appearance, Groups = new AgentGroupData[0],
                Anims = new[] { new Animation { AnimID = AnimationId, ObjectID = UUID.Zero, SequenceNum = 1 } },
                AgentPrefs = new AgentPreferencesData(), Throttles = new byte[28], CallbackURI = "http://sim.example.org:9000/agent/x/1/release/",
                SerializedAttachments = new List<byte[]>(), RemoteAgents = new List<RemotePresenceInfo>(),
                Position = new Vector3(1f, 100f, 30f), Velocity = new Vector3(7f, 0f, -2f), Size = new Vector3(0f, 0f, 1.8f),
                StandingOnGroup = ride, StandingOffset = offset, OwnVelocity = own ?? Vector3.Zero,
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

        /// <summary>What a region of 10.0.x knows of the avatar's message: a few of its members, and no 45 or 46 (a reader skips a field it has no member for).</summary>
        [ProtoContract]
        private class AgentPutMessageOfTenZero
        {
            [ProtoMember(1)] public Guid AgentId;
            [ProtoMember(5)] public Vector3 Position;
            [ProtoMember(6)] public Vector3 Velocity;
        }

        [Test]
        public void TheRideAndThePlaceOnItSurviveTheMessage()
        {
            Vector3 offset = new Vector3(1.25f, -2.5f, 0.75f);

            AgentData back = Read<AgentPutMessage>(Write(AgentPutMessage.FromAgentData(Agent(Ride, offset)))).ToAgentData();

            Assert.That(back.StandingOnGroup, Is.EqualTo(Ride));
            Assert.That(back.StandingOffset, Is.EqualTo(offset));
            Assert.That(back.SatOnGroup, Is.EqualTo(UUID.Zero), "it is not seated: SatOnGroup stays empty (ADR 0050 point 6 item 4)");
        }

        [Test]
        public void ARideWithItsPlaceAtTheRootsCentreIsStillARide()
        {
            AgentData back = Read<AgentPutMessage>(Write(AgentPutMessage.FromAgentData(Agent(Ride, Vector3.Zero)))).ToAgentData();

            Assert.That(back.StandingOnGroup, Is.EqualTo(Ride), "the ride is the 45; a place of zero is a place");
            Assert.That(back.StandingOffset, Is.EqualTo(Vector3.Zero));
        }

        [Test]
        public void AMessageWithNoRideReadsNotRidingAndWritesNeitherField()
        {
            byte[] without = Write(AgentPutMessage.FromAgentData(Agent(UUID.Zero, Vector3.Zero)));

            AgentPutMessage message = Read<AgentPutMessage>(without);
            Assert.That(message.StandingOnGroup, Is.Null, "absent is not riding");
            Assert.That(message.StandingOffset, Is.Null);
            Assert.That(message.ToAgentData().StandingOnGroup, Is.EqualTo(UUID.Zero));
            Assert.That(message.ToAgentData().StandingOffset, Is.EqualTo(Vector3.Zero));
        }

        [Test]
        public void AMessageThatCarriesNoOwnVelocityAndNoRideIsTheBytesOfTenZero()
        {
            byte[] bytes = Write(AgentPutMessage.FromAgentData(Agent(UUID.Zero, new Vector3(3f, 3f, 3f))));

            Assert.That(ContainsTag(bytes, 45), Is.False, "a place with no ride is not written either");
            Assert.That(ContainsTag(bytes, 46), Is.False);
        }

        [Test]
        public void TheFieldsAreAppendedAtNumbers45And46AfterEveryEarlierByte()
        {
            byte[] without = Write(AgentPutMessage.FromAgentData(Agent(UUID.Zero, Vector3.Zero)));
            byte[] with = Write(AgentPutMessage.FromAgentData(Agent(Ride, new Vector3(1f, 2f, 3f))));

            Assert.That(with.AsSpan(0, without.Length).ToArray(), Is.EqualTo(without), "added at the end of what 10.0.x wrote");
            Assert.That(ContainsTag(with, 45), Is.True);
            Assert.That(ContainsTag(with, 46), Is.True);
            Assert.That(with[without.Length], Is.EqualTo(0xEA), "field 45, length-delimited: (45 << 3) | 2 = 362, the bytes EA 02");
            Assert.That(with[without.Length + 1], Is.EqualTo(0x02));
        }

        [Test]
        public void TheRideFieldsAndTheOwnVelocityFieldsAreWrittenTogetherInNumberOrder()
        {
            byte[] bytes = Write(AgentPutMessage.FromAgentData(Agent(Ride, new Vector3(1f, 2f, 3f), own: new Vector3(5f, 0f, 0f))));

            Assert.That(ContainsTag(bytes, 45), Is.True);
            Assert.That(ContainsTag(bytes, 46), Is.True);
            Assert.That(ContainsTag(bytes, 47), Is.True);

            AgentData back = Read<AgentPutMessage>(bytes).ToAgentData();
            Assert.That(back.StandingOnGroup, Is.EqualTo(Ride));
            Assert.That(back.OwnVelocity, Is.EqualTo(new Vector3(5f, 0f, 0f)));
        }

        [Test]
        public void ARegionOfTenZeroReadsTheMessageAndSkipsTheRideFields()
        {
            byte[] bytes = Write(AgentPutMessage.FromAgentData(Agent(Ride, new Vector3(1f, 2f, 3f))));

            AgentPutMessageOfTenZero old = Read<AgentPutMessageOfTenZero>(bytes);

            Assert.That(old.AgentId, Is.EqualTo(AgentId.Guid));
            Assert.That(old.Position, Is.EqualTo(new Vector3(1f, 100f, 30f)));
            Assert.That(old.Velocity, Is.EqualTo(new Vector3(7f, 0f, -2f)), "the previous minor sees a walker at its own position: it knows nothing of the deck");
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
    }
}
