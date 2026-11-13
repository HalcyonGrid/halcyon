using System;
using System.IO;

using Antlr4.Runtime;

namespace Halcyon.Phlox.Compiler.Parsing
{
    /// <summary>Reports lexer and parser errors to the trace destination the ANTLR 3 recognizers wrote to, and counts them.</summary>
    internal sealed class SyntaxErrorReporter : IAntlrErrorListener<IToken>, IAntlrErrorListener<int>
    {
        private readonly TextWriter _destination;

        public SyntaxErrorReporter(TextWriter destination) => _destination = destination;

        public int Count { get; private set; }

        public void SyntaxError(TextWriter output, IRecognizer recognizer, IToken offendingSymbol, int line, int charPositionInLine, string msg, RecognitionException e) =>
            Report(line, charPositionInLine, msg);

        public void SyntaxError(TextWriter output, IRecognizer recognizer, int offendingSymbol, int line, int charPositionInLine, string msg, RecognitionException e) =>
            Report(line, charPositionInLine, msg);

        private void Report(int line, int charPositionInLine, string msg)
        {
            Count++;
            _destination.WriteLine("line " + line + ":" + charPositionInLine + " " + msg);
        }
    }
}
