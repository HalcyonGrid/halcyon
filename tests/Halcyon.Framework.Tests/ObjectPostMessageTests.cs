using System;
using System.IO;
using Halcyon.Framework.Communications.Messages;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The object message between regions (<c>/object2/</c>) gained one optional field in handoff brief 63c-0, the milliseconds the object was suspended before the send (ADR 0045 point 5). A message from a
    /// region that does not send it reads as null, and a region that does not know it reads the rest of the message as before: protobuf ignores a field it has no member for.
    /// </summary>
    [TestFixture]
    public class ObjectPostMessageTests
    {
        private static byte[] Write(ObjectPostMessage message)
        {
            using MemoryStream stream = new MemoryStream();
            ProtoBuf.Serializer.Serialize(stream, message);
            return stream.ToArray();
        }

        private static ObjectPostMessage Read(byte[] bytes)
        {
            using MemoryStream stream = new MemoryStream(bytes);
            return ProtoBuf.Serializer.Deserialize<ObjectPostMessage>(stream);
        }

        [Test]
        public void TheSuspendedMillisecondsTravelAndAnAbsentFieldReadsAsNull()
        {
            ObjectPostMessage sent = new ObjectPostMessage { Sog = new byte[] { 1, 2, 3 }, NumAvatars = 2, Avatars = new Guid[] { Guid.NewGuid() }, SuspendedMilliseconds = 17.25 };
            ObjectPostMessage received = Read(Write(sent));
            Assert.That(received.SuspendedMilliseconds, Is.EqualTo(17.25));
            Assert.That(received.NumAvatars, Is.EqualTo(2));
            Assert.That(received.Sog, Is.EqualTo(sent.Sog));

            ObjectPostMessage older = Read(Write(new ObjectPostMessage { Sog = new byte[] { 9 }, NumAvatars = 0, Avatars = new Guid[0] }));
            Assert.That(older.SuspendedMilliseconds, Is.Null, "no field, no value");
        }

        [Test]
        public void TheFieldIsAddedAtANewNumberAndTheOldOnesAreUnchanged()
        {
            // Field 5, wire type 1 (a double): the tag is (5 << 3) | 1 = 0x29. Fields 1 to 4 keep their numbers, so an older region reads the first four exactly as before.
            byte[] without = Write(new ObjectPostMessage { Sog = new byte[] { 7 }, NumAvatars = 1, Avatars = new Guid[0] });
            byte[] with = Write(new ObjectPostMessage { Sog = new byte[] { 7 }, NumAvatars = 1, Avatars = new Guid[0], SuspendedMilliseconds = 1.0 });
            Assert.That(with.Length, Is.EqualTo(without.Length + 9), "one tag byte and eight of the double");
            Assert.That(with[^9], Is.EqualTo((byte)0x29));
            Assert.That(with.AsSpan(0, without.Length).ToArray(), Is.EqualTo(without), "the rest of the message is the same bytes");
        }
    }
}
