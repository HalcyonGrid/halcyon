using System.Collections.Generic;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What the engine of a region entered does with an event another region sends for a script that crossed (handoff brief 109 Part 2, 10.1 A6, docs/security.md): the bytes are the other region's, so they are read
    /// and checked as what they are before anything is posted to a script. The region that sends is a region of the grid, but a bug or a hostile build there must not make a script's VM see what no event of it has.
    /// </summary>
    [TestFixture]
    public class ForwardedScriptEventValidationTests
    {
        private static CrossingRegion _region;
        private static readonly UUID Item = UUID.Random();

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _region = new CrossingRegion(1000, "Validation");
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            _region?.Dispose();
        }

        private static byte[] Bytes(SupportedEventList.Events type, object[] args, int transition = PostedEvent.NO_TRANSITION, DetectVariables[] detect = null)
        {
            return SerializedPostedEvent.ToBytes(new PostedEvent { EventType = type, Args = args, DetectVars = detect, TransitionToState = transition });
        }

        private static bool Posted(byte[] bytes)
        {
            return _region.Engine.PostForwardedScriptEvent(Item, bytes);
        }

        [Test]
        public void AnEventOfItsSignatureIsPosted()
        {
            Assert.That(Posted(Bytes(SupportedEventList.Events.HTTP_RESPONSE, new object[] { UUID.Random().ToString(), 200, new LSLList(new object[] { 1, "a", 2.5f, new Vector3(1, 2, 3) }), "body" })), Is.True);
            Assert.That(Posted(Bytes(SupportedEventList.Events.DATASERVER, new object[] { UUID.Random().ToString(), "data" })), Is.True);
            Assert.That(Posted(Bytes(SupportedEventList.Events.TOUCH_START, new object[] { 1 }, detect: new[] { new DetectVariables { Key = UUID.Random().ToString(), Name = "toucher" } })), Is.True);
        }

        [Test]
        public void BytesThatAreNotAnEventAreNeverPosted()
        {
            Assert.That(Posted(null), Is.False);
            Assert.That(Posted(new byte[0]), Is.False);
            Assert.That(Posted(new byte[] { 0xff, 0xff, 0xff, 0xff, 0xff, 0xff }), Is.False);
            Assert.That(Posted(new byte[] { 0x08, 0x7f }), Is.False, "a type that is no event");
        }

        [Test]
        public void AnEventWithTheWrongNumberOfArgumentsIsRefused()
        {
            Assert.That(Posted(Bytes(SupportedEventList.Events.HTTP_RESPONSE, new object[] { "x", 200 })), Is.False);
            Assert.That(Posted(Bytes(SupportedEventList.Events.TOUCH_START, new object[] { 1, 2 })), Is.False);
            Assert.That(Posted(Bytes(SupportedEventList.Events.TOUCH_START, new object[0])), Is.False);
        }

        [Test]
        public void AnEventWithAnArgumentOfTheWrongTypeIsRefused()
        {
            Assert.That(Posted(Bytes(SupportedEventList.Events.TOUCH_START, new object[] { "one" })), Is.False);
            Assert.That(Posted(Bytes(SupportedEventList.Events.DATASERVER, new object[] { 1, "data" })), Is.False);
            Assert.That(Posted(Bytes(SupportedEventList.Events.HTTP_RESPONSE, new object[] { "x", 200, "not a list", "body" })), Is.False);
        }

        [Test]
        public void AFunctionValueIsRefusedWhereverItIs()
        {
            FunctionInfo function = new FunctionInfo { Name = "evil" };
            Assert.That(Posted(Bytes(SupportedEventList.Events.TOUCH_START, new object[] { function })), Is.False);
            Assert.That(Posted(Bytes(SupportedEventList.Events.DATASERVER, new object[] { function, "data" })), Is.False);
            Assert.That(Posted(Bytes(SupportedEventList.Events.HTTP_RESPONSE, new object[] { "x", 200, new LSLList(new object[] { 1, function }), "body" })), Is.False);
        }

        [Test]
        public void AnEventThatTakesTheScriptToAnotherStateIsRefused()
        {
            Assert.That(Posted(Bytes(SupportedEventList.Events.TOUCH_START, new object[] { 1 }, transition: 0)), Is.False);
        }

        [Test]
        public void MoreDetectedObjectsThanAnEventCanCarryAreRefused()
        {
            DetectVariables[] many = new DetectVariables[100];
            for (int i = 0; i < many.Length; i++)
                many[i] = new DetectVariables { Name = "n" };
            Assert.That(Posted(Bytes(SupportedEventList.Events.TOUCH_START, new object[] { 100 }, detect: many)), Is.False);
        }

        [Test]
        public void ATimerIsRefusedAsTheSenderNeverSendsOne()
        {
            Assert.That(Posted(Bytes(SupportedEventList.Events.TIMER, new object[0])), Is.False, "the state carries the script's timer, which runs in the region entered: one that comes is not the sender's");
        }

        [Test]
        public void AControlIsRefusedAsTheRegionEnteredRaisesItFromTheForwardedKeys()
        {
            Assert.That(Posted(Bytes(SupportedEventList.Events.CONTROL, new object[] { UUID.Random().ToString(), 1, 1 })), Is.False);
        }

        [Test]
        public void AnyOtherEventAScriptHandlesIsPostedForTheRegionsAreRunByOneOperator()
        {
            // a real money event paid in the region left reaches the script that crossed: no list of the events that may be carried, the grid key guards the endpoint
            Assert.That(Posted(Bytes(SupportedEventList.Events.MONEY, new object[] { UUID.Random().ToString(), 10 })), Is.True);
            Assert.That(Posted(Bytes(SupportedEventList.Events.LINK_MESSAGE, new object[] { 0, 1, "x", UUID.Random().ToString() })), Is.True);
        }

        [Test]
        public void AnEventWithAKeyArgumentTheHostPostedAsAUuidSurvivesTheWireAndTheCheck()
        {
            PostedEvent evt = new PostedEvent { EventType = SupportedEventList.Events.OBJECT_REZ, Args = new object[] { UUID.Random() } };

            Assert.That(Posted(SerializedPostedEvent.ToBytes(evt)), Is.False, "the setup: a UUID is no argument the wire has a member for (it is written as nothing)");
            Assert.That(Posted(SerializedPostedEvent.ToBytes(ExecutionScheduler.Serializable(evt))), Is.True, "made its text, as the script reads it, it is carried");
        }

        [Test]
        public void AKeyValueInAListSurvivesTheWireAndTheCheck()
        {
            UUID key = UUID.Random();
            PostedEvent evt = new PostedEvent { EventType = SupportedEventList.Events.HTTP_RESPONSE, Args = new object[] { UUID.Random().ToString(), 200, new LSLList(new object[] { 1, new LSLKeyValue(key) }), "body" } };

            PostedEvent read = SerializedPostedEvent.FromBytes(SerializedPostedEvent.ToBytes(ExecutionScheduler.Serializable(evt)));

            Assert.That(EngineInterface.IsForwardedEventValid(read), Is.True);
            Assert.That(Posted(SerializedPostedEvent.ToBytes(ExecutionScheduler.Serializable(evt))), Is.True);
        }

        [Test]
        public void AKeyValueAsAnArgumentIsMadeItsText()
        {
            UUID key = UUID.Random();
            PostedEvent evt = new PostedEvent { EventType = SupportedEventList.Events.OBJECT_REZ, Args = new object[] { new LSLKeyValue(key) } };

            Assert.That(ExecutionScheduler.Serializable(evt).Args, Is.EqualTo(new object[] { key.ToString() }));
        }
    }
}
