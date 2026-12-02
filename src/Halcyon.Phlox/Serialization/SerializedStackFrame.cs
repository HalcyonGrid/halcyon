using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using ProtoBuf;

namespace Halcyon.Phlox.Serialization
{
    /// <summary>
    /// Serialized version of a VM stackframe
    /// </summary>
    [ProtoContract]
    public class SerializedStackFrame
    {
        [ProtoMember(1)]
        public VM.FunctionInfo FunctionInfo;

        [ProtoMember(2)]
        public int ReturnAddress;

        [ProtoMember(3)]
        public SerializedLSLPrimitive[] Locals;

        public SerializedStackFrame()
        {
        }

        public static SerializedStackFrame FromStackFrame(VM.StackFrame frame)
        {
            if (frame == null) return null;

            SerializedStackFrame serFrame = new SerializedStackFrame();
            serFrame.FunctionInfo = frame.FunctionInfo;

            serFrame.ReturnAddress = frame.ReturnAddress;

            serFrame.Locals = new SerializedLSLPrimitive[frame.Locals.Length];
            for (int i = 0; i < serFrame.Locals.Length; i++)
            {
                serFrame.Locals[i] = SerializedLSLPrimitive.FromPrimitive(frame.Locals[i]);
            }

            return serFrame;
        }

        public VM.StackFrame ToStackFrame()
        {
            // The function in a frame is the sender's word: the locals are the ones the frame carries, never an array of the size its function names.
            if (this.FunctionInfo == null)
                throw new SerializationException("A call frame names no function");

            return new VM.StackFrame(this.FunctionInfo, this.ReturnAddress, SerializedLSLPrimitive.ToPrimitiveList(this.Locals));
        }
    }
}
