using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using ProtoBuf;

namespace Halcyon.Phlox.Serialization
{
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

            return evt;
        }
    }
}
