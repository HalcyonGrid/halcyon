using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Halcyon.Phlox.VM
{
    public class StackFrame
    {
        public const int MemSize = FunctionInfo.MemSize + 8;

        public FunctionInfo FunctionInfo;
        public int ReturnAddress;
        public object[] Locals;

        /// <summary>A frame whose locals are given: a state read from elsewhere must not allocate the locals its function claims (a number it chose) before they are replaced by the ones it carries.</summary>
        internal StackFrame(FunctionInfo funcInfo, int returnAddress, object[] locals)
        {
            FunctionInfo = funcInfo;
            ReturnAddress = returnAddress;
            Locals = locals;
        }

        public StackFrame(FunctionInfo funcInfo, int returnAddress)
        {
            FunctionInfo = funcInfo;
            ReturnAddress = returnAddress;

            int totalLocals = funcInfo.NumberOfArguments + funcInfo.NumberOfLocals;
            Locals = new object[totalLocals];
            
            //fill with sentinel values for null reference checks
            /*for (int i = 0; i < totalLocals; i++)
            {
                Locals[i] = Types.Sentinel.Instance;
            }*/
        }
    }
}
