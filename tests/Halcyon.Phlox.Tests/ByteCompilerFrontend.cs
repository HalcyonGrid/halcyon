using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using Halcyon.Phlox.ByteCompiler;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;


namespace CompilerTests
{
    class ByteCompilerFrontend
    {
        private System.IO.TextWriter _traceDestination;
        public System.IO.TextWriter TraceDestination
        {
            get
            {
                return _traceDestination;
            }

            set
            {
                _traceDestination = value;
            }
        }

        private ILSLListener _listener;
        public ILSLListener Listener
        {
            get
            {
                return _listener;
            }

            set
            {
                _listener = value;
            }
        }

        private CompiledScript _result;

        public CompiledScript Result
        {
            get
            {
                return _result;
            }
        }

        public void Compile(string input)
        {
            try
            {
                BytecodeGenerator gen = new BytecodeGenerator(Defaults.SystemMethods.Values);
                Assembler assembler = new Assembler(gen, _traceDestination ?? Console.Out);
                assembler.Assemble(input);

                if (assembler.SyntaxErrors > 0 && _listener != null)
                {
                    _listener.Error(Convert.ToString(assembler.SyntaxErrors) + " syntax error(s)");
                    return;
                }

                _result = gen.Result;
            }
            catch (GenerationException ex)
            {
                _listener.Error(ex.Message);
            }
        }
    }
}
