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
    /// Animation overrides follow the avatar across a region crossing or a teleport (handoff brief 123 item B9): Second Life keeps them over a region change, so the child agent update carries them, as an optional
    /// protobuf field at the end of the message (ADR 0047 point 3: a region of the previous minor neither writes nor reads it, and the avatar then has none in the region it enters).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class AnimationOverrideCrossingTests
    {
        private const ulong Left = 1000UL << 40 | 1001UL << 8;
        private static readonly UUID Object = UUID.Random();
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

        private static UUID Builtin(string name)
        {
            return AnimationSet.Animations.AnimsUUID[name];
        }

        private ScenePresence Leaving(bool withOverrides)
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = _leaving };
            ScenePresence presence = ControlsTestKit.Present(_leaving, client, child: false);
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            if (withOverrides)
            {
                Assert.That(presence.SetAnimationOverride("Walking", Builtin("DANCE1"), "my walk", Object), Is.Empty);
                Assert.That(presence.SetAnimationOverride("Sitting on Ground", Builtin("DANCE2"), "dance2", UUID.Zero), Is.Empty);
                Assert.That(presence.SetAnimationOverride("Taking Off", Builtin("DANCE3"), "dance3", Object), Is.Empty);
            }

            return presence;
        }

        /// <summary>What the region left writes for the crossing, as the region entered reads it (the message is written and read again).</summary>
        private static AgentData Crossing(ScenePresence leaving, bool previousMinor = false)
        {
            AgentData update = ControlsTestKit.CrossingUpdate(leaving.UUID, Left, 3);
            leaving.CopyToForRootAgent(update);
            if (previousMinor)
                update.AnimationOverrides = null;   // a region of 10.0.x writes none
            using MemoryStream stream = new MemoryStream();
            ProtoBuf.Serializer.Serialize(stream, AgentPutMessage.FromAgentData(update));
            stream.Position = 0;
            return ProtoBuf.Serializer.Deserialize<AgentPutMessage>(stream).ToAgentData();
        }

        private ScenePresence Enter(AgentData update)
        {
            MockClientAPI client = new MockClientAPI { AgentId = update.AgentID, Scene = _entered };
            ScenePresence presence = ControlsTestKit.Present(_entered, client, child: true);
            update.AgentDataCreatedOn = 1_000_000UL;
            presence.CrossingClock = () => 1_000_000UL;
            Assert.That(_entered.IncomingChildAgentDataUpdate2(update), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            presence.MakeRootAgent(presence.AbsolutePosition);
            return presence;
        }

        [Test]
        public void TheOverridesCrossWithTheAvatar()
        {
            ScenePresence arrived = Enter(Crossing(Leaving(withOverrides: true)));

            arrived.TrySetMovementAnimation("WALK");
            Assert.That(arrived.Animations.DefaultAnimation.AnimID, Is.EqualTo(Builtin("DANCE1")), "the avatar walks with the override in the region it entered");
            Assert.That(arrived.Animations.DefaultAnimation.ObjectID, Is.EqualTo(Object), "with the object that set it");
            arrived.TrySetMovementAnimation("SIT_GROUND_CONSTRAINED");
            Assert.That(arrived.GetAnimationArray(), Does.Contain(Builtin("DANCE2")), "every state crosses, not only the one being played");
            arrived.TrySetMovementAnimation("RUN");
            Assert.That(arrived.Animations.DefaultAnimation.AnimID, Is.EqualTo(Builtin("RUN")), "and the states with none stay the default");
        }

        [Test]
        public void ACrossingFromARegionOfThePreviousMinorBringsNone()
        {
            ScenePresence arrived = Enter(Crossing(Leaving(withOverrides: true), previousMinor: true));

            arrived.TrySetMovementAnimation("WALK");

            Assert.That(arrived.Animations.DefaultAnimation.AnimID, Is.EqualTo(Builtin("WALK")), "nothing to restore: the default");
        }

        [Test]
        public void AnAvatarWithNoOverridesCrossesWithNoFieldWritten()
        {
            AgentData update = Crossing(Leaving(withOverrides: false));

            Assert.That(update.AnimationOverrides, Is.Null.Or.Empty);
        }
    }
}
