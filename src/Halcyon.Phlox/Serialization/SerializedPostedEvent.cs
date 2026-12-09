using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using ProtoBuf;

namespace Halcyon.Phlox.Serialization
{
    /// <summary>The wire form of <see cref="VM.GameControlSnapshot"/>.</summary>
    [ProtoContract]
    public class SerializedGameControlSnapshot
    {
        [ProtoMember(1)]
        public int Mode;

        [ProtoMember(2)]
        public uint ModeButtons;

        /// <summary>Zigzag, as the values are as often negative as not (a plain negative value takes ten bytes).</summary>
        [ProtoMember(3, DataFormat = DataFormat.ZigZag)]
        public short[] ModeAxes;

        public SerializedGameControlSnapshot()
        {
        }

        internal static SerializedGameControlSnapshot From(VM.GameControlSnapshot snapshot)
        {
            if (snapshot == null)
                return null;
            return new SerializedGameControlSnapshot { Mode = snapshot.Mode, ModeButtons = snapshot.ModeButtons, ModeAxes = snapshot.ModeAxes };
        }

        internal VM.GameControlSnapshot ToSnapshot()
        {
            // protobuf-net reads an empty list as none: the snapshot of a mode with no axes still has a list, so that "no snapshot" and "a snapshot with nothing in it" stay different.
            return new VM.GameControlSnapshot { Mode = Mode, ModeButtons = ModeButtons, ModeAxes = ModeAxes ?? new short[0] };
        }
    }

    [ProtoContract]
    public class SerializedPostedEvent
    {
        [ProtoMember(1, IsRequired=true)]
        public Types.SupportedEventList.Events EventType;

        [ProtoMember(2)]
        public SerializedLSLPrimitive[] Args;

        [ProtoMember(3)]
        public VM.DetectVariables[] DetectVars;

        [ProtoMember(4)]
        public int TransitionToState;

        /// <summary>
        /// The mode snapshot of a <c>game_control</c> event (ADR scripting/0009 point 11), an optional field that 10.1 adds: a reader of 10.0.x skips it, and an event with none writes nothing.
        /// </summary>
        [ProtoMember(5)]
        public SerializedGameControlSnapshot GameControl;


        public SerializedPostedEvent()
        {
        }

        /// <summary>
        /// Creates a new serialized event from a posted event
        /// </summary>
        /// <param name="evt"></param>
        /// <returns></returns>
        public static SerializedPostedEvent FromPostedEvent(VM.PostedEvent evt)
        {
            if (evt == null) return null;

            SerializedPostedEvent serEvent = new SerializedPostedEvent();
            serEvent.EventType = evt.EventType;

            serEvent.Args = SerializedLSLPrimitive.FromPrimitiveList(evt.Args);

            serEvent.DetectVars = evt.DetectVars;

            serEvent.TransitionToState = evt.TransitionToState;

            serEvent.GameControl = SerializedGameControlSnapshot.From(evt.GameControl);

            return serEvent;
        }

        /// <summary>
        /// One posted event as bytes, for a host that sends it to another process (Halcyon forwards the events that reach a crossed script, handoff brief 109 Part 2): the protobuf of its
        /// <see cref="SerializedPostedEvent"/>, the form an event has in a saved script state.
        /// </summary>
        public static byte[] ToBytes(VM.PostedEvent evt)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(stream, FromPostedEvent(evt));
                return stream.ToArray();
            }
        }

        /// <summary>
        /// The event <see cref="ToBytes"/> wrote, or null when the bytes are not one (nothing is thrown for a body that does not read). <b>Nothing is checked of the event</b>: its type, its arguments and the values in them are
        /// the reader's to check before the event is posted to a script.
        /// </summary>
        public static VM.PostedEvent FromBytes(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                return null;
            try
            {
                using (MemoryStream stream = new MemoryStream(bytes))
                    return ProtoBuf.Serializer.Deserialize<SerializedPostedEvent>(stream)?.ToPostedEvent();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                return null;
            }
        }

        internal VM.PostedEvent ToPostedEvent()
        {
            VM.PostedEvent evt = new VM.PostedEvent();
            evt.EventType = this.EventType;

            evt.Args = SerializedLSLPrimitive.ToPrimitiveList(this.Args);

            evt.DetectVars = this.DetectVars;

            evt.TransitionToState = this.TransitionToState;

            evt.GameControl = this.GameControl?.ToSnapshot();

            return evt;
        }
    }
}
