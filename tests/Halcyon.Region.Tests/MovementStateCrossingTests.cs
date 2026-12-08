using System;
using System.IO;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// An override of a movement state new in 10.1 (Striding, Turning Left, Turning Right, Taking Off; handoff brief 123 item B9b) crosses regions as the overrides of row 177 do, and a region of 10.0.x ignores
    /// it (ADR 0047 point 3): the crossing message carries the state by name in the optional field 44, which a region of 10.0.x does not read, so it neither fails on it nor restores it; and a 10.1 region
    /// restores it as it does any other state. No message changes: the four states were already among the 22 names that the field carries.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class MovementStateCrossingTests
    {
        private const ulong Left = 1000UL << 40 | 1001UL << 8;
        private static readonly string[] NewStates = { "Striding", "Turning Left", "Turning Right", "Taking Off" };
        private static readonly string[] Movements = { "STRIDE", "TURNLEFT", "TURNRIGHT", "TAKEOFF" };
        private static readonly string[] Dances = { "DANCE1", "DANCE2", "DANCE3", "DANCE4" };
        private Scene _leaving;
        private Scene _entered;

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            AnimationTable.Load();
            _leaving = SceneHelper.CreateFullScene(0, 1000, 1000);
            _entered = SceneHelper.CreateFullScene(0, 1001, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_leaving);
            SceneHelper.TearDownScene(_entered);
        }

        private static UUID Builtin(string name) { return AnimationSet.Animations.AnimsUUID[name]; }

        private ScenePresence Leaving()
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = _leaving };
            ScenePresence presence = ControlsTestKit.Present(_leaving, client, child: false);
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            for (int i = 0; i < NewStates.Length; i++)
                Assert.That(presence.SetAnimationOverride(NewStates[i], Builtin(Dances[i]), Dances[i].ToLowerInvariant(), UUID.Random()), Is.Empty);
            return presence;
        }

        private static AgentData Crossing(ScenePresence leaving)
        {
            AgentData update = ControlsTestKit.CrossingUpdate(leaving.UUID, Left, 3);
            leaving.CopyToForRootAgent(update);
            using MemoryStream stream = new MemoryStream();
            ProtoBuf.Serializer.Serialize(stream, AgentPutMessage.FromAgentData(update));
            stream.Position = 0;
            return ProtoBuf.Serializer.Deserialize<AgentPutMessage>(stream).ToAgentData();
        }

        [Test]
        public void TheOverridesOfTheNewStatesCrossWithTheAvatarAndPlayInTheRegionEntered()
        {
            AgentData update = Crossing(Leaving());
            MockClientAPI client = new MockClientAPI { AgentId = update.AgentID, Scene = _entered };
            ScenePresence arrived = ControlsTestKit.Present(_entered, client, child: true);
            update.AgentDataCreatedOn = 1_000_000UL;
            arrived.CrossingClock = () => 1_000_000UL;
            Assert.That(_entered.IncomingChildAgentDataUpdate2(update), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            arrived.MakeRootAgent(arrived.AbsolutePosition);

            for (int i = 0; i < NewStates.Length; i++)
            {
                arrived.TrySetMovementAnimation(Movements[i]);
                Assert.That(arrived.Animations.DefaultAnimation.AnimID, Is.EqualTo(Builtin(Dances[i])), NewStates[i] + " is played with the override in the region entered");
                Assert.That(arrived.Animations.StateName, Is.EqualTo(NewStates[i]));
            }
        }

        private static ulong ReadVarint(byte[] bytes, ref int at)
        {
            ulong value = 0;
            int shift = 0;
            while (true)
            {
                byte b = bytes[at++];
                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                    return value;
                shift += 7;
            }
        }

        [Test]
        public void AnOlderReaderSkipsTheOverridesOfTheNewStatesAsAnUnknownField()
        {
            AgentData with = ControlsTestKit.CrossingUpdate(UUID.Random(), Left, 3);
            byte[] without;
            using (MemoryStream stream = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(stream, AgentPutMessage.FromAgentData(with));
                without = stream.ToArray();
            }

            with.AnimationOverrides = new AnimationOverrideEntry[NewStates.Length];
            for (int i = 0; i < NewStates.Length; i++)
                with.AnimationOverrides[i] = new AnimationOverrideEntry { State = NewStates[i], AnimID = UUID.Random(), Name = "mine", ObjectID = UUID.Random() };
            byte[] message;
            using (MemoryStream stream = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(stream, AgentPutMessage.FromAgentData(with));
                message = stream.ToArray();
            }

            Assert.That(message.AsSpan(0, without.Length).ToArray(), Is.EqualTo(without), "every byte a 10.0.x region reads is as it was");
            int at = without.Length;
            int entries = 0;
            while (at < message.Length)
            {
                ulong tag = ReadVarint(message, ref at);
                Assert.That(tag, Is.EqualTo(44UL << 3 | 2UL), "everything added is field 44, length-delimited: a reader that does not know the field skips it whole");
                ulong length = ReadVarint(message, ref at);
                at += (int)length;
                entries++;
            }

            Assert.That(at, Is.EqualTo(message.Length));
            Assert.That(entries, Is.EqualTo(NewStates.Length));
        }

        [Test]
        public void ACrossingFromARegionOfThePreviousMinorLeavesTheNewStatesWithTheirDefaults()
        {
            AgentData update = Crossing(Leaving());
            update.AnimationOverrides = null;   // a region of 10.0.x writes none
            MockClientAPI client = new MockClientAPI { AgentId = update.AgentID, Scene = _entered };
            ScenePresence arrived = ControlsTestKit.Present(_entered, client, child: true);
            update.AgentDataCreatedOn = 1_000_000UL;
            arrived.CrossingClock = () => 1_000_000UL;
            Assert.That(_entered.IncomingChildAgentDataUpdate2(update), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            arrived.MakeRootAgent(arrived.AbsolutePosition);

            for (int i = 0; i < NewStates.Length; i++)
            {
                arrived.TrySetMovementAnimation(Movements[i]);
                Assert.That(arrived.Animations.DefaultAnimation.AnimID, Is.EqualTo(Builtin(Movements[i] == "TAKEOFF" ? "HOVER_UP" : Movements[i])), NewStates[i] + " plays its default");
            }
        }
    }
}
