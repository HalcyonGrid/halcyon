using System;
using System.Collections.Generic;
using System.IO;
using Halcyon.Framework.Communications.Messages;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The child agent update between regions (the agent message) gained one optional field in handoff brief 109: for each attachment it carries, the milliseconds the sender had its scripts stopped
    /// when it wrote the message, so that the region entered gives the attachment's timers the time back. A message from a region that does not send it reads as null (the timers behave as before),
    /// and a region that does not know the field reads the rest as before.
    /// </summary>
    [TestFixture]
    public class AgentPutMessageAttachmentTimeTests
    {
        private static readonly UUID AgentId = UUID.Random();
        private static readonly UUID SessionId = UUID.Random();
        private static readonly AvatarAppearance Appearance = new AvatarAppearance(AgentId);

        private static AgentData Agent(List<long> startedTimestamps)
        {
            return new AgentData
            {
                AgentID = AgentId, SessionID = SessionId, Appearance = Appearance, Groups = new AgentGroupData[0], Anims = new Animation[0],
                AgentPrefs = new AgentPreferencesData(), Throttles = new byte[28], CallbackURI = "http://sim.example.org:9000/agent/x/1/release/",
                SerializedAttachments = new List<byte[]> { new byte[] { 1 }, new byte[] { 2 } }, RemoteAgents = new List<RemotePresenceInfo>(),
                AttachmentTransitStartedTimestamps = startedTimestamps,
            };
        }

        private static byte[] Write(AgentPutMessage message)
        {
            using MemoryStream stream = new MemoryStream();
            ProtoBuf.Serializer.Serialize(stream, message);
            return stream.ToArray();
        }

        private static AgentPutMessage Read(byte[] bytes)
        {
            using MemoryStream stream = new MemoryStream(bytes);
            return ProtoBuf.Serializer.Deserialize<AgentPutMessage>(stream);
        }

        [Test]
        public void TheMessageSaysHowLongEachAttachmentHasBeenStoppedAsItIsWritten()
        {
            long first = System.Diagnostics.Stopwatch.GetTimestamp();
            System.Threading.Thread.Sleep(60);
            long second = System.Diagnostics.Stopwatch.GetTimestamp();
            System.Threading.Thread.Sleep(60);

            AgentPutMessage message = AgentPutMessage.FromAgentData(Agent(new List<long> { first, second }));
            AgentPutMessage received = Read(Write(message));

            Assert.That(received.AttachmentStoppedMilliseconds, Has.Count.EqualTo(2));
            Assert.That(received.AttachmentStoppedMilliseconds[0], Is.GreaterThanOrEqualTo(110).And.LessThan(5000), "stopped first: the longer");
            Assert.That(received.AttachmentStoppedMilliseconds[1], Is.GreaterThanOrEqualTo(55).And.LessThan(received.AttachmentStoppedMilliseconds[0]));
        }

        [Test]
        public void AnUpdateOfASenderThatSaysNothingReadsAsNullAndTheRestOfItIsAsBefore()
        {
            AgentPutMessage received = Read(Write(AgentPutMessage.FromAgentData(Agent(null))));

            Assert.That(received.AttachmentStoppedMilliseconds, Is.Null, "no field, no value: the timers behave as before");
            Assert.That(received.SerializedAttachments, Has.Count.EqualTo(2));
        }

        [Test]
        public void TheFieldIsAddedAtANewNumberAndTheOldOnesAreUnchanged()
        {
            // Field 40, a repeated double (packed: length-delimited, wire type 2): the tag is (40 << 3) | 2 = 0x142, the bytes C2 02, which a region of the previous minor skips as a field it has no member for.
            byte[] without = Write(AgentPutMessage.FromAgentData(Agent(null)));
            byte[] with = Write(AgentPutMessage.FromAgentData(Agent(new List<long> { System.Diagnostics.Stopwatch.GetTimestamp() })));

            Assert.That(with.Length, Is.GreaterThan(without.Length));
            Assert.That(with.AsSpan(0, without.Length).ToArray(), Is.EqualTo(without), "the rest of the message is the same bytes: the field is added at the end");
        }
    }
}
