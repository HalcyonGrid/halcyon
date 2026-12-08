using System;
using System.IO;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The animation overrides in the crossing message (handoff brief 123 item B9; ADR 0047 point 3: within a major a message changes only by addition): an optional field at a new number at the end of
    /// <c>AgentPutMessage</c>, written only when the avatar has an override, so that a message without one is the bytes of 10.0.x and a region of 10.0.x ignores the field.
    /// </summary>
    [TestFixture]
    public class AnimationOverrideWireTests
    {
        private static AgentData Update(params AnimationOverrideEntry[] overrides)
        {
            AgentData data = ControlsTestKit.CrossingUpdate(UUID.Random(), 1000UL << 40 | 1001UL << 8, 3);
            data.AnimationOverrides = overrides.Length == 0 ? null : overrides;
            return data;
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
        public void AnOverrideIsAnOptionalFieldAtTheEndAndTheRestOfTheMessageIsTheSameBytes()
        {
            AgentData data = Update();
            byte[] a = Write(AgentPutMessage.FromAgentData(data));
            data.AnimationOverrides = new[] { new AnimationOverrideEntry { State = "Walking", AnimID = UUID.Random(), Name = "my walk", ObjectID = UUID.Random() } };
            byte[] b = Write(AgentPutMessage.FromAgentData(data));

            Assert.That(b.Length, Is.GreaterThan(a.Length));
            Assert.That(b.AsSpan(0, a.Length).ToArray(), Is.EqualTo(a), "the new field is appended: every earlier byte is a 10.0.x region's");
        }

        [Test]
        public void AnOverrideSurvivesTheMessage()
        {
            UUID anim = UUID.Random();
            UUID obj = UUID.Random();
            AgentData data = Update(
                new AnimationOverrideEntry { State = "Walking", AnimID = anim, Name = "my walk é中", ObjectID = obj },
                new AnimationOverrideEntry { State = "Sitting on Ground", AnimID = UUID.Random(), Name = "dance2", ObjectID = UUID.Zero });

            AgentData back = Read(Write(AgentPutMessage.FromAgentData(data))).ToAgentData();

            Assert.That(back.AnimationOverrides, Has.Length.EqualTo(2));
            Assert.That(back.AnimationOverrides[0].State, Is.EqualTo("Walking"));
            Assert.That(back.AnimationOverrides[0].AnimID, Is.EqualTo(anim));
            Assert.That(back.AnimationOverrides[0].Name, Is.EqualTo("my walk é中"));
            Assert.That(back.AnimationOverrides[0].ObjectID, Is.EqualTo(obj));
            Assert.That(back.AnimationOverrides[1].State, Is.EqualTo("Sitting on Ground"));
        }

        [Test]
        public void AMessageWithNoneReadsAsNone()
        {
            AgentData back = Read(Write(AgentPutMessage.FromAgentData(Update()))).ToAgentData();

            Assert.That(back.AnimationOverrides, Is.Null.Or.Empty);
        }
    }
}
