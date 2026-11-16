using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using Halcyon.Phlox.Util;
using ProtoBuf;

namespace Halcyon.Phlox.VM
{
    /// <summary>
    /// Tracks per script memory usage
    /// </summary>
    [ProtoContract]
    public class MemoryInfo
    {
        /// <summary>
        /// Maximum memory in bytes allowed for all allocations
        /// </summary>
        public const int MAX_MEMORY = 0x20000;

        [ProtoMember(1)]
        public int MemoryUsed;

        /// <summary>
        /// True between llScriptProfiler(PROFILE_SCRIPT_MEMORY) and llScriptProfiler(PROFILE_NONE). Run-time only: not
        /// serialized, so a saved and restored script is not profiling (as in Second Life, where profiling stops on rez).
        /// </summary>
        public bool Profiling;

        /// <summary>
        /// The most memory in use at any one time while profiling was on (llGetSPMaxMemory). Kept after profiling stops;
        /// 0 until profiling has been on. Run-time only, not serialized.
        /// </summary>
        public int PeakMemory;

        public void StartProfiling()
        {
            Profiling = true;
            PeakMemory = MemoryUsed;
        }

        public void StopProfiling()
        {
            Profiling = false;
        }

        private void TrackPeak()
        {
            if (Profiling && MemoryUsed > PeakMemory)
            {
                PeakMemory = MemoryUsed;
            }
        }

        public int MemoryFree
        {
            get
            {
                return MAX_MEMORY - MemoryUsed;
            }
        }

        public void UseMemory(int sz)
        {
            MemoryUsed += sz;

            if (MemoryUsed > MAX_MEMORY)
            {
                throw new VMException("Out of memory");
            }

            TrackPeak();
        }

        public void OperandStackPush(object obj)
        {
            MemoryUsed += MemoryCalc.CalcSizeOf(obj);

            if (MemoryUsed > MAX_MEMORY)
            {
                throw new VMException("Out of memory");
            }

            TrackPeak();
        }

        public void ReplaceStored(object lOld, object lNew)
        {
            MemoryUsed += MemoryCalc.CalcSizeOf(lNew) - MemoryCalc.CalcSizeOf(lOld);

            if (MemoryUsed > MAX_MEMORY)
            {
                throw new VMException("Out of memory");
            }

            TrackPeak();
        }

        public void AddCall(StackFrame f)
        {
            MemoryUsed += MemoryCalc.CalcSizeOf(f.Locals);
            MemoryUsed += StackFrame.MemSize;

            if (MemoryUsed > MAX_MEMORY)
            {
                throw new VMException("Out of memory");
            }

            TrackPeak();
        }

        public void CompleteCall(StackFrame f)
        {
            MemoryUsed -= MemoryCalc.CalcSizeOf(f.Locals);
            MemoryUsed -= StackFrame.MemSize;
        }
    }
}
