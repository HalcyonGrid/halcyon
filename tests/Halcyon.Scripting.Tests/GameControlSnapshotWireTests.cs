using System.IO;
using System.Linq;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using NUnit.Framework;
using ProtoBuf;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The mode snapshot that rides with a queued <c>game_control</c> event (ADR scripting/0009 point 11) is an optional field 5 of <see cref="SerializedPostedEvent"/> (ADR 0047: a minor release only
    /// adds, and a reader of the previous release skips what it does not know). The previous release's reader is held here as a replica of its class, which knows fields 1 to 4.
    /// </summary>
    [TestFixture]
    public class GameControlSnapshotWireTests
    {
        /// <summary>The class of 10.0.x as it was: fields 1 to 4, nothing else.</summary>
        [ProtoContract]
        public class PostedEventOfTenZero
        {
            [ProtoMember(1, IsRequired = true)] public SupportedEventList.Events EventType;
            [ProtoMember(2)] public SerializedLSLPrimitive[] Args;
            [ProtoMember(3)] public DetectVariables[] DetectVars;
            [ProtoMember(4)] public int TransitionToState;
        }

        private static byte[] Write<T>(T value)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                Serializer.Serialize(stream, value);
                return stream.ToArray();
            }
        }

        private static T Read<T>(byte[] bytes)
        {
            using (MemoryStream stream = new MemoryStream(bytes))
                return Serializer.Deserialize<T>(stream);
        }

        private static PostedEvent Event(GameControlSnapshot snapshot)
        {
            return new PostedEvent { EventType = SupportedEventList.Events.GAME_CONTROL, Args = new object[] { "11111111-2222-3333-4444-555555555555", 5, new LSLList(new object[] { 0f, 0.5f, 0f, 0f, 0f, 0f }) }, GameControl = snapshot };
        }

        [Test]
        public void ASnapshotRoundTripsWithItsEvent()
        {
            GameControlSnapshot snapshot = new GameControlSnapshot { Mode = 4, ModeButtons = 0x80000801, ModeAxes = new short[] { 1, -2, 640, 360, 32767, -32768 } };

            PostedEvent read = SerializedPostedEvent.FromBytes(SerializedPostedEvent.ToBytes(Event(snapshot)));

            Assert.That(read.GameControl, Is.Not.Null);
            Assert.That(read.GameControl.Mode, Is.EqualTo(4));
            Assert.That(read.GameControl.ModeButtons, Is.EqualTo(0x80000801u));
            Assert.That(read.GameControl.ModeAxes, Is.EqualTo(new short[] { 1, -2, 640, 360, 32767, -32768 }));
            Assert.That(read.EventType, Is.EqualTo(SupportedEventList.Events.GAME_CONTROL));
            Assert.That(read.Args[1], Is.EqualTo(5));
        }

        [Test]
        public void ASnapshotOfNothingButModeZeroStaysASnapshotAndNoSnapshotStaysNone()
        {
            PostedEvent zero = SerializedPostedEvent.FromBytes(SerializedPostedEvent.ToBytes(Event(new GameControlSnapshot { Mode = 0, ModeButtons = 0, ModeAxes = new short[0] })));
            PostedEvent none = SerializedPostedEvent.FromBytes(SerializedPostedEvent.ToBytes(Event(null)));

            Assert.That(zero.GameControl, Is.Not.Null, "the avatar mode with nothing pressed is not 'no snapshot': the functions answer 0, not -1");
            Assert.That(zero.GameControl.ModeAxes, Is.Empty);
            Assert.That(none.GameControl, Is.Null);
        }

        [Test]
        public void ItIsFieldFiveAndAnEventWithoutOneWritesNoFieldFive()
        {
            byte[] with = SerializedPostedEvent.ToBytes(Event(new GameControlSnapshot { Mode = 1, ModeButtons = 1, ModeAxes = new short[] { 1 } }));
            byte[] without = SerializedPostedEvent.ToBytes(Event(null));

            Assert.That(with, Does.Contain((byte)0x2A), "tag of field 5, length-delimited");
            Assert.That(with.Length, Is.GreaterThan(without.Length));
            Assert.That(without, Is.EqualTo(Write(Read<PostedEventOfTenZero>(without))), "an event with no snapshot is byte for byte what 10.0.x wrote");
        }

        [Test]
        public void ARegionOfTenZeroReadsTheEventAndDropsTheFieldWhenItWritesItAgain()
        {
            byte[] bytes = SerializedPostedEvent.ToBytes(Event(new GameControlSnapshot { Mode = 2, ModeButtons = 9, ModeAxes = new short[] { 5, 6 } }));

            PostedEventOfTenZero old = Read<PostedEventOfTenZero>(bytes);
            byte[] rewritten = Write(old);

            Assert.That(old.EventType, Is.EqualTo(SupportedEventList.Events.GAME_CONTROL));
            Assert.That(old.Args, Has.Length.EqualTo(3));
            PostedEvent back = SerializedPostedEvent.FromBytes(rewritten);
            Assert.That(back.GameControl, Is.Null, "the previous release's rewrite has no snapshot: the functions answer as outside the event");
            Assert.That(back.Args[1], Is.EqualTo(5));
        }

        [Test]
        public void ARegionOfTenZeroSendsEventsThisReleaseReadsWithoutASnapshot()
        {
            byte[] bytes = Write(new PostedEventOfTenZero { EventType = SupportedEventList.Events.TOUCH_START, Args = SerializedLSLPrimitive.FromPrimitiveList(new object[] { 1 }) });

            PostedEvent read = SerializedPostedEvent.FromBytes(bytes);

            Assert.That(read.GameControl, Is.Null);
            Assert.That(read.Args.Single(), Is.EqualTo(1));
        }

        [Test]
        public void TheSavedStateOfAScriptKeepsTheSnapshotOfItsQueuedEvent()
        {
            RuntimeState state = new Interpreter(new CompiledScript { ByteCode = new byte[16], ConstPool = new object[0], StateEvents = new[] { new EventInfo[0] }, NumGlobals = 0, AssetId = LibreMetaverse.UUID.Random() }, null).ScriptState;
            state.QueueEvent(Event(new GameControlSnapshot { Mode = 3, ModeButtons = 3, ModeAxes = new short[] { 7 } }));

            RuntimeState read = Read<SerializedRuntimeState>(Write(SerializedRuntimeState.FromRuntimeState(state))).ToRuntimeState();

            Assert.That(read.EventQueue.Single().GameControl.Mode, Is.EqualTo(3));
        }
    }
}
