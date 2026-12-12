using System;
using System.Collections.Generic;
using System.IO;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.CoreModules.Avatar.Combat;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using ProtoBuf;

namespace Halcyon.Region.Tests.Damage
{
    /// <summary>
    /// Health crosses a border and a teleport with the avatar (handoff brief 123 item B6 stage 2, ADR scripting/0010 points 3 and 17; ADR 0047 point 3: within a minor a message changes only by addition): two optional fields at
    /// the end of <c>AgentPutMessage</c>, 49 the health missing from 100 and 50 the milliseconds of invulnerability left, written only when not 0, so that a message with neither is the bytes of 10.0.x and an avatar that arrives
    /// without them has full health. The region entered tells the avatar's viewer when it arrives with less than 100.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class HealthCrossingTests
    {
        private const ulong Left = 1000UL << 40 | 1001UL << 8;

        private Scene m_leaving, m_entered;
        private long m_leavingNow = 1_000_000, m_enteredNow = 5_000_000;

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            m_leaving = SceneHelper.CreateFullScene(0, 1000, 1000);
            m_entered = SceneHelper.CreateFullScene(0, 1001, 1000);
            m_leaving.DamageClock = () => m_leavingNow;
            m_entered.DamageClock = () => m_enteredNow;
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_leaving);
            SceneHelper.TearDownScene(m_entered);
        }

        private ScenePresence Leaving(float health)
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = m_leaving };
            ScenePresence presence = ControlsTestKit.Present(m_leaving, client, child: false);
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            presence.Health = health;
            return presence;
        }

        /// <summary>What the region left writes for the crossing, as the region entered reads it (the message is written and read again).</summary>
        private static AgentData Update(ScenePresence leaving, AgentLocomotionFlags flags = AgentLocomotionFlags.Crossing)
        {
            AgentData update = ControlsTestKit.CrossingUpdate(leaving.UUID, Left, 3, flags);
            leaving.CopyToForRootAgent(update);
            using MemoryStream stream = new MemoryStream();
            Serializer.Serialize(stream, AgentPutMessage.FromAgentData(update));
            stream.Position = 0;
            return Serializer.Deserialize<AgentPutMessage>(stream).ToAgentData();
        }

        private (ScenePresence Presence, MockClientAPI Client) Enter(AgentData update)
        {
            MockClientAPI client = new MockClientAPI { AgentId = update.AgentID, Scene = m_entered };
            ScenePresence presence = ControlsTestKit.Present(m_entered, client, child: true);
            update.AgentDataCreatedOn = 1_000_000UL;
            presence.CrossingClock = () => 1_000_000UL;
            Assert.That(m_entered.IncomingChildAgentDataUpdate2(update), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            presence.MakeRootAgent(presence.AbsolutePosition);
            return (presence, client);
        }

        // ---- the message

        private static byte[] Write(AgentPutMessage message)
        {
            using MemoryStream stream = new MemoryStream();
            Serializer.Serialize(stream, message);
            return stream.ToArray();
        }

        private static AgentData Data(float missing, int invulnerable)
        {
            AgentData data = ControlsTestKit.CrossingUpdate(UUID.Random(), Left, 3);
            data.HealthMissing = missing;
            data.InvulnerableMilliseconds = invulnerable;
            return data;
        }

        [Test]
        public void TheHealthMissingAndTheInvulnerabilityLeftSurviveTheMessage()
        {
            AgentData back = Serializer.Deserialize<AgentPutMessage>(new MemoryStream(Write(AgentPutMessage.FromAgentData(Data(35.5f, 1500))))).ToAgentData();

            Assert.That(back.HealthMissing, Is.EqualTo(35.5f));
            Assert.That(back.InvulnerableMilliseconds, Is.EqualTo(1500));
        }

        [Test]
        public void AMessageWithNeitherReadsFullHealthAndNoInvulnerabilityAndIsTheBytesOfTenZero()
        {
            AgentData data = Data(0f, 0);
            byte[] without = Write(AgentPutMessage.FromAgentData(data));
            data.HealthMissing = 12f;
            data.InvulnerableMilliseconds = 800;
            byte[] with = Write(AgentPutMessage.FromAgentData(data));

            AgentData back = Serializer.Deserialize<AgentPutMessage>(new MemoryStream(without)).ToAgentData();
            Assert.That(back.HealthMissing, Is.EqualTo(0f));
            Assert.That(back.InvulnerableMilliseconds, Is.EqualTo(0));
            Assert.That(with.AsSpan(0, without.Length).ToArray(), Is.EqualTo(without), "added at the end: every earlier byte is a region of 10.0.x's");
            Assert.That(with.Length, Is.GreaterThan(without.Length));
            Assert.That(ContainsTag(without, 49), Is.False, "not written when 0");
            Assert.That(ContainsTag(without, 50), Is.False);
            Assert.That(ContainsTag(with, 49), Is.True);
            Assert.That(ContainsTag(with, 50), Is.True);
        }

        /// <summary>What a region of 10.0.x knows of the avatar's message: a few of its members, and neither 49 nor 50 (a reader skips a field it has no member for).</summary>
        [ProtoContract]
        private class AgentPutMessageOfTenZero
        {
            [ProtoMember(1)] public Guid AgentId;
            [ProtoMember(5)] public Vector3 Position;
            [ProtoMember(21)] public bool AlwaysRun;
        }

        [Test]
        public void ARegionOfTenZeroReadsAMessageWithTheNewFieldsAndSkipsThem()
        {
            AgentData data = Data(40f, 3000);
            data.Position = new Vector3(3f, 4f, 5f);

            AgentPutMessageOfTenZero old = Serializer.Deserialize<AgentPutMessageOfTenZero>(new MemoryStream(Write(AgentPutMessage.FromAgentData(data))));

            Assert.That(old.Position, Is.EqualTo(new Vector3(3f, 4f, 5f)));
            Assert.That(old.AgentId, Is.EqualTo(data.AgentID.Guid));
        }

        private static bool ContainsTag(byte[] bytes, int number)
        {
            int at = 0;
            while (at < bytes.Length)
            {
                ulong tag = Varint(bytes, ref at);
                if ((int)(tag >> 3) == number)
                    return true;
                switch ((int)(tag & 7))
                {
                    case 0: Varint(bytes, ref at); break;
                    case 1: at += 8; break;
                    case 2: { int length = (int)Varint(bytes, ref at); at += length; break; }
                    case 5: at += 4; break;
                    default: throw new InvalidDataException("wire type");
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

        // ---- the avatar

        [Test]
        public void AnAvatarWithFortyCrossesAndArrivesWithWhatItHadAndWhatRegeneratedOnTheWay()
        {
            ScenePresence leaving = Leaving(40f);
            m_leavingNow += 60_000;   // ten points regenerate in the region left before it sends
            AgentData update = Update(leaving);
            Assert.That(update.HealthMissing, Is.EqualTo(50f).Within(0.01f), "the health missing from 100, at the moment it was sent");

            (ScenePresence arrived, _) = Enter(update);

            Assert.That(arrived.Health, Is.EqualTo(50f).Within(0.01f));
            m_enteredNow += 12_000;
            Assert.That(arrived.Health, Is.EqualTo(52f).Within(0.01f), "and it goes on regenerating in the region entered, at that region's rate");
        }

        [Test]
        public void AnAvatarThatTeleportsKeepsItsHealthToo()
        {
            ScenePresence leaving = Leaving(25f);

            (ScenePresence arrived, _) = Enter(Update(leaving, AgentLocomotionFlags.Teleport));

            Assert.That(arrived.Health, Is.EqualTo(25f).Within(0.01f));
        }

        [Test]
        public void AnAvatarThatArrivesWithNoFieldHasFullHealth()
        {
            ScenePresence leaving = Leaving(40f);
            AgentData update = Update(leaving);
            update.HealthMissing = 0f;   // a region of 10.0.x writes none

            (ScenePresence arrived, _) = Enter(update);

            Assert.That(arrived.Health, Is.EqualTo(100f));
        }

        [Test]
        public void InvulnerabilityLeftCrossesWithTheAvatar()
        {
            ScenePresence leaving = Leaving(100f);
            leaving.StartInvulnerability(5_000);
            m_leavingNow += 2_000;

            (ScenePresence arrived, _) = Enter(Update(leaving));

            Assert.That(arrived.IsInvulnerable, Is.True);
            Assert.That(arrived.InvulnerableMillisecondsLeft, Is.EqualTo(3_000).Within(5));
            m_enteredNow += 3_001;
            Assert.That(arrived.IsInvulnerable, Is.False);
        }

        [Test]
        public void TheAvatarsViewerIsToldItArrivedWithLessThanOneHundred()
        {
            DamageModule module = new DamageModule();
            module.Initialize(m_entered, new Halcyon.Configuration.ConfigSource());
            try
            {
                (ScenePresence arrived, MockClientAPI client) = Enter(Update(Leaving(40f)));

                module.Tick();

                Assert.That(client.HealthsSent, Is.EqualTo(new[] { 40f }));
            }
            finally
            {
                module.Close();
            }
        }

        [Test]
        public void AnAvatarThatArrivesFullIsToldNothing()
        {
            DamageModule module = new DamageModule();
            module.Initialize(m_entered, new Halcyon.Configuration.ConfigSource());
            try
            {
                (ScenePresence arrived, MockClientAPI client) = Enter(Update(Leaving(100f)));

                module.Tick();

                Assert.That(client.HealthsSent, Is.Empty);
            }
            finally
            {
                module.Close();
            }
        }
    }
}
