using System.IO;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using LibreMetaverse;
using NUnit.Framework;
using ProtoBuf;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The viewer's game-controller state that rides in a forwarded controls message (ADR scripting/0009 point 7.2) is an optional field 14, <see cref="ControlsForwardMessage.GameControl"/> (ADR 0047: a minor
    /// only adds, and a reader that does not know a field skips it). The message as it was before the field is held here as a replica of its class, which knows fields 1 to 13. The field carries the whole latest
    /// state as the viewer sent it, unconverted, with the last accepted <c>Packet</c> number, and never a position, a velocity or a force.
    /// </summary>
    [TestFixture]
    public class GameControlForwardWireTests
    {
        /// <summary>The message as it was before field 14: fields 1 to 13, nothing else.</summary>
        [ProtoContract]
        public class ControlsMessageBeforeGameControl
        {
            [ProtoMember(1)] public ulong SenderRegion;
            [ProtoMember(2)] public uint Epoch;
            [ProtoMember(3)] public uint Sequence;
            [ProtoMember(4)] public uint ControlFlags;
            [ProtoMember(5)] public Quaternion BodyRotation;
            [ProtoMember(6)] public Quaternion HeadRotation;
            [ProtoMember(7)] public Vector3 CameraCenter;
            [ProtoMember(8)] public Vector3 CameraAtAxis;
            [ProtoMember(9)] public Vector3 CameraLeftAxis;
            [ProtoMember(10)] public Vector3 CameraUpAxis;
            [ProtoMember(11)] public float Far;
            [ProtoMember(12)] public float AgeMilliseconds;
            [ProtoMember(13)] public uint Hops;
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

        private static GameControlState Full()
        {
            return new GameControlState(201, 4, new short[] { 32767, -32768, 1, -1, 0, 12000 }, 0x80000801u, new short[] { 5, -6, 640, 360, 0, 1, 2 }, 0x40000003u);
        }

        private static ControlsForwardMessage MessageWith(GameControlState state)
        {
            return new ControlsForwardMessage
            {
                SenderRegion = 20000000039, Epoch = 7, Sequence = 9, ControlFlags = 3, BodyRotation = Quaternion.Identity, HeadRotation = Quaternion.Identity,
                CameraAtAxis = Vector3.UnitX, CameraLeftAxis = Vector3.UnitY, CameraUpAxis = Vector3.UnitZ, Far = 64f, AgeMilliseconds = 12f, Hops = 2,
                GameControl = state == null ? null : ForwardedGameControl.From(state),
            };
        }

        [Test]
        public void TheWholeStateRoundTripsRawAndUnconvertedWithItsLastPacketNumber()
        {
            ControlsForwardMessage read = Read<ControlsForwardMessage>(Write(MessageWith(Full())));

            GameControlState state = read.GameControl.ToState();
            Assert.That(state.Packet, Is.EqualTo((byte)201), "the Packet the region entered goes on checking from");
            Assert.That(state.ActionMode, Is.EqualTo((byte)4));
            Assert.That(state.Axes, Is.EqualTo(new short[] { 32767, -32768, 1, -1, 0, 12000 }), "the viewer's S16 values, not floats");
            Assert.That(state.Buttons, Is.EqualTo(0x80000801u), "all 32 bits");
            Assert.That(state.ModeAxes, Is.EqualTo(new short[] { 5, -6, 640, 360, 0, 1, 2 }));
            Assert.That(state.ModeButtons, Is.EqualTo(0x40000003u));
            Assert.That(read.ControlFlags, Is.EqualTo(3u), "and the keys beside it are as they were");
            Assert.That(read.Hops, Is.EqualTo(2u));
        }

        [Test]
        public void AMessageWithNoControllerStateWritesNoFieldFourteenAndIsByteForByteWhatTheMessageWasBefore()
        {
            byte[] with = Write(MessageWith(Full()));
            byte[] without = Write(MessageWith(null));

            Assert.That(without, Is.EqualTo(Write(Read<ControlsMessageBeforeGameControl>(without))), "an absent field changes nothing on the wire");
            Assert.That(with, Does.Contain((byte)0x72), "tag of field 14, length-delimited");
            Assert.That(with.Length, Is.GreaterThan(without.Length));
            Assert.That(Read<ControlsForwardMessage>(without).GameControl, Is.Null, "and the receiver is told nothing: it changes nothing");
        }

        [Test]
        public void AReaderThatDoesNotKnowFieldFourteenSkipsItAndReadsEverythingElse()
        {
            ControlsMessageBeforeGameControl old = Read<ControlsMessageBeforeGameControl>(Write(MessageWith(Full())));

            Assert.That(old.SenderRegion, Is.EqualTo(20000000039UL));
            Assert.That(old.Epoch, Is.EqualTo(7u));
            Assert.That(old.Sequence, Is.EqualTo(9u));
            Assert.That(old.ControlFlags, Is.EqualTo(3u));
            Assert.That(old.Far, Is.EqualTo(64f));
            Assert.That(old.Hops, Is.EqualTo(2u));
            ControlsForwardMessage back = Read<ControlsForwardMessage>(Write(old));
            Assert.That(back.GameControl, Is.Null, "a region that rewrites the message drops what it does not know, as protobuf-net does");
            Assert.That(back.ControlFlags, Is.EqualTo(3u));
        }

        [Test]
        public void ABodyWithFieldFourteenStillDoesNotReadAsAnAgentUpdateSoARegionOfThePreviousMinorAnswers400()
        {
            byte[] body = Write(MessageWith(Full()));

            Assert.That(() => Serializer.Deserialize<AgentPutMessage>(new MemoryStream(body)), Throws.Exception, "field 1 is still a varint");
        }

        [Test]
        public void TheFullStateAddsUnderOneHundredBytesAndTheMessageStaysInsideItsBound()
        {
            int added = Write(MessageWith(Full())).Length - Write(MessageWith(null)).Length;

            Assert.That(added, Is.LessThan(100));
            Assert.That(Write(MessageWith(Full())).Length, Is.LessThan(InterregionBounds.ControlsBytes));
        }

        [Test]
        public void AStateWithTheMostValuesTheViewerSendsStaysInsideTheBound()
        {
            GameControlState most = new GameControlState(255, 255, Enumerable.Repeat((short)-32768, 6).ToArray(), uint.MaxValue, Enumerable.Repeat((short)-32768, GameControlState.MaxModeAxes).ToArray(), uint.MaxValue);

            Assert.That(Write(MessageWith(most)).Length, Is.LessThan(InterregionBounds.ControlsBytes));
        }

        [Test]
        public void AnActionModeBeyondOneByteAndMoreValuesThanTheRegionKeepsAreCutAndNeverThrow()
        {
            ForwardedGameControl odd = new ForwardedGameControl
            {
                Packet = 999, ActionMode = 70000, Axes = Enumerable.Repeat((short)1, 40).ToArray(), ModeAxes = Enumerable.Repeat((short)2, 99).ToArray(), Buttons = 1, ModeButtons = 2,
            };

            GameControlState state = odd.ToState();

            Assert.That(state.Axes, Has.Length.EqualTo(GameControlState.AxisCount));
            Assert.That(state.ModeAxes, Has.Length.EqualTo(GameControlState.MaxModeAxes));
            Assert.That(state.ActionMode, Is.EqualTo((byte)255), "a byte, as the viewer's message has");
            Assert.That(state.Packet, Is.EqualTo((byte)255));
        }

        [Test]
        public void AMessageWithAnEmptyFieldFourteenReadsAsAStateOfNothingPressed()
        {
            ControlsForwardMessage read = Read<ControlsForwardMessage>(Write(MessageWith(new GameControlState(0, 0, null, 0, null, 0))));

            Assert.That(read.GameControl, Is.Not.Null, "an all-zero state is a state: it says the sticks went back to rest");
            GameControlState state = read.GameControl.ToState();
            Assert.That(state.Axes, Is.All.EqualTo((short)0));
            Assert.That(state.ModeAxes, Is.Empty);
        }

        [Test]
        public void TheFieldHasNoPositionVelocityOrForceInIt()
        {
            foreach (System.Reflection.FieldInfo field in typeof(ForwardedGameControl).GetFields())
                Assert.That(field.Name, Does.Not.Contain("Position").And.Not.Contain("Velocity").And.Not.Contain("Force").And.Not.Contain("Impulse"), field.Name);
        }
    }
}
