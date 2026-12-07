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
    /// The time the avatar was suspended in the region it left travels with the crossing, and the region entered moves the avatar on by all of it (ADR 0045 point 2, handoff brief 63c-3 item 1). A duration, never
    /// a timestamp, so that no clock has to agree; optional, so that a region of the previous minor neither writes nor reads it.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class CrossingSuspendedTimeTests
    {
        private const ulong Left = 1000UL << 40 | 1001UL << 8;

        private Scene _scene;

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        [Test]
        public void AUpdatesSuspendedTimeAndItsCreationTimeAreMeasuredFromOneInstantSoAThroughOneProcessCrossingCountsTheSerializationOnce()
        {
            AgentData update = new AgentData();                                  // made before the attachments are serialized
            long suspendedAt = System.Diagnostics.Stopwatch.GetTimestamp();      // the physics suspend
            System.Threading.Thread.Sleep(150);                                  // the serialization and the rest of the preparation

            Halcyon.Region.Framework.AvatarTransit.SendStates.SendAvatarState.StampSendTimes(update, suspendedAt);
            ulong sinceCreation = Util.GetLongTickCount() - update.AgentDataCreatedOn;

            Assert.That(update.SuspendedMilliseconds, Is.EqualTo(150f).Within(40f), "the whole time from the suspend to the send");
            Assert.That(sinceCreation, Is.LessThan(40UL), "the time the region entered adds from the receipt starts at the send, not before the serialization");
            Assert.That(update.SuspendedMilliseconds + sinceCreation, Is.EqualTo(150f).Within(40f), "so that the two together are the real time, not the serialization twice");
        }

        [Test]
        public void TheAvatarIsMovedOnByItsVelocityTimesTheSuspendedTimePlusTheTimeSinceReceipt()
        {
            Vector3 moved = CrossingMotion.MovedOn(new Vector3(1f, 100f, 30f), new Vector3(0f, 10f, 0f), suspendedMilliseconds: 100f, sinceReceiptMilliseconds: 20f);

            Assert.That(moved.Y, Is.EqualTo(101.2f).Within(1e-4f), "10 m/s for 120 ms");
            Assert.That(moved.X, Is.EqualTo(1f));
            Assert.That(moved.Z, Is.EqualTo(30f));
        }

        [Test]
        public void NoSuspendedTimeIsTheMotionOfTodayFromReceiptAlone()
        {
            Vector3 moved = CrossingMotion.MovedOn(new Vector3(1f, 100f, 30f), new Vector3(0f, 10f, 0f), suspendedMilliseconds: 0f, sinceReceiptMilliseconds: 250f);

            Assert.That(moved.Y, Is.EqualTo(102.5f).Within(1e-4f));
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        [TestCase(-5f)]
        public void ASuspendedTimeThatIsNotANonNegativeNumberCountsForNothing(float suspended)
        {
            Vector3 moved = CrossingMotion.MovedOn(new Vector3(1f, 100f, 30f), new Vector3(0f, 10f, 0f), suspended, sinceReceiptMilliseconds: 20f);

            Assert.That(moved.Y, Is.EqualTo(100.2f).Within(1e-4f), "only the 20 ms of the region's own");
        }

        [Test]
        public void TheWholeTimeIsCappedAtThreeSecondsAsTheDeadReckoningAlwaysWas()
        {
            Vector3 moved = CrossingMotion.MovedOn(new Vector3(1f, 100f, 30f), new Vector3(0f, 10f, 0f), suspendedMilliseconds: 2500f, sinceReceiptMilliseconds: 2500f);

            Assert.That(moved.Y, Is.EqualTo(130f).Within(1e-3f), "10 m/s for 3 s");
        }

        [Test]
        public void ARootMadeFromAChildGetsTheSuspendedTimeAddedToItsOwnWithAFixedClock()
        {
            ulong now = 1_000_000UL;
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
            ScenePresence presence = ControlsTestKit.Present(_scene, client, child: true);
            presence.CrossingClock = () => now;
            AgentData update = ControlsTestKit.CrossingUpdate(client.AgentId, Left, 0);
            update.Position = new Vector3(2f, 100f, 30f);
            update.Velocity = new Vector3(0f, 10f, 0f);
            update.SuspendedMilliseconds = 100f;
            update.AgentDataCreatedOn = now;   // received now
            Assert.That(_scene.IncomingChildAgentDataUpdate2(update), Is.EqualTo(ChildAgentUpdate2Response.Ok));

            now += 20;   // the viewer's CompleteAgentMovement arrives 20 ms later
            presence.MakeRootAgent(presence.AbsolutePosition);

            Assert.That(presence.AbsolutePosition.Y, Is.EqualTo(101.2f).Within(1e-3f), "100 ms suspended in the region left and 20 ms here, at 10 m/s");
        }

        [Test]
        public void ACrossingFromARegionOfThePreviousMinorIsMovedOnFromReceiptAlone()
        {
            ulong now = 1_000_000UL;
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
            ScenePresence presence = ControlsTestKit.Present(_scene, client, child: true);
            presence.CrossingClock = () => now;
            AgentData update = ControlsTestKit.CrossingUpdate(client.AgentId, Left, 0);
            update.Velocity = new Vector3(0f, 10f, 0f);
            update.AgentDataCreatedOn = now;
            Assert.That(_scene.IncomingChildAgentDataUpdate2(update), Is.EqualTo(ChildAgentUpdate2Response.Ok));

            now += 20;
            presence.MakeRootAgent(presence.AbsolutePosition);

            Assert.That(presence.AbsolutePosition.Y, Is.EqualTo(100.2f).Within(1e-3f), "exactly as before this stage");
        }

        [Test]
        public void TheDurationIsAnOptionalFieldAtANewNumberAndAnOlderMessageReadsAsNone()
        {
            AgentData data = ControlsTestKit.CrossingUpdate(UUID.Random(), Left, 3);
            AgentPutMessage without = AgentPutMessage.FromAgentData(data);
            data.SuspendedMilliseconds = 103.5f;
            AgentPutMessage with = AgentPutMessage.FromAgentData(data);

            byte[] a = Write(without);
            byte[] b = Write(with);

            Assert.That(b.AsSpan(0, a.Length).ToArray(), Is.EqualTo(a), "the rest of the message is the same bytes: the field is added at the end (43)");
            Assert.That(Read(a).ToAgentData().SuspendedMilliseconds, Is.EqualTo(0f), "no field, no duration: today's crossing");
            Assert.That(Read(b).ToAgentData().SuspendedMilliseconds, Is.EqualTo(103.5f));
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
    }
}
