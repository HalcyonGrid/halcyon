using System;
using System.Globalization;
using System.IO;
using System.Text;

using Antlr4.Runtime;
using Antlr4.Runtime.Misc;

namespace Halcyon.Phlox.Compiler.Parsing
{
    /// <summary>
    /// Writes syntax errors as the ANTLR 3 recognizers did, to the destination they wrote to:
    /// <c>line L:C message</c> with a 1-based column, tokens named as LSL.g named them.
    /// </summary>
    internal sealed class SyntaxErrorReporter
    {
        private readonly TextWriter _destination;

        public SyntaxErrorReporter(TextWriter destination) => _destination = destination;

        public int Count { get; private set; }

        public void Report(int line, int charPositionInLine, string message)
        {
            Count++;
            _destination.WriteLine("line " + line.ToString(CultureInfo.InvariantCulture) + ":" +
                (charPositionInLine + 1).ToString(CultureInfo.InvariantCulture) + " " + message);
        }

        public void Report(IToken at, string message) => Report(at.Line, at.Column, message);

        /// <summary>ANTLR 3's getTokenErrorDisplay.</summary>
        public static string Display(IToken token)
        {
            string text = token.Type == TokenConstants.EOF ? "<EOF>" : token.Text;
            return "'" + text.Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t") + "'";
        }

        /// <summary>The name LSL.g's token table gave a token type; EOF is "EndOfFile".</summary>
        public static string Name(int type)
        {
            if (type == TokenConstants.EOF) return "EndOfFile";
            return LSLParser.tokenNames[LslAstBuilder.ToAntlr3Type(type)];
        }
    }

    /// <summary>
    /// ANTLR 4's default recovery with ANTLR 3's reporting: the same single-token deletion and
    /// insertion, no resynchronisation before loops (ANTLR 3 had none), and the LSL.g limit of
    /// ten recoveries.
    /// </summary>
    internal sealed class Antlr3CompatibleErrorStrategy : DefaultErrorStrategy
    {
        private readonly SyntaxErrorReporter _reporter;
        private int _recoveries;

        public Antlr3CompatibleErrorStrategy(SyntaxErrorReporter reporter) => _reporter = reporter;

        public override void Sync(Parser recognizer)
        {
        }

        public override void Recover(Parser recognizer, RecognitionException e)
        {
            if (++_recoveries == 10)
            {
                throw new Halcyon.Phlox.Types.TooManyErrorsException("Too many errors", new Exception("A recognition error occurred."));
            }
            base.Recover(recognizer, e);
        }

        public override void ReportError(Parser recognizer, RecognitionException e)
        {
            if (InErrorRecoveryMode(recognizer)) return;
            BeginErrorCondition(recognizer);

            switch (e)
            {
                case NoViableAltException _ when recognizer.Context is LslParser.GlobalStmtContext && recognizer.Context.Parent is LslParser.ProgContext prog && prog.ChildCount == 1 && e.OffendingToken == recognizer.Context.Start:
                    // prog : globalStmt+ EOF, and not even one: ANTLR 3's EarlyExitException.
                    _reporter.Report(e.OffendingToken, "required (...)+ loop did not match anything at input " + SyntaxErrorReporter.Display(e.OffendingToken));
                    break;
                case NoViableAltException _:
                    // ANTLR 3 built the exception while its lookahead was still at the failing token.
                    _reporter.Report(e.OffendingToken, "no viable alternative at input " + SyntaxErrorReporter.Display(e.OffendingToken));
                    break;
                case InputMismatchException _:
                    _reporter.Report(e.OffendingToken, "mismatched input " + SyntaxErrorReporter.Display(e.OffendingToken) + " expecting " + Expecting(e.GetExpectedTokens()));
                    break;
                case FailedPredicateException fpe:
                    _reporter.Report(e.OffendingToken, "rule " + recognizer.RuleNames[recognizer.Context.RuleIndex] + " " + fpe.Message);
                    break;
                default:
                    _reporter.Report(e.OffendingToken, e.Message);
                    break;
            }
        }

        /// <summary>ANTLR 3 never conjured a missing token in front of EOF: its follow sets were bit sets, which cannot hold EOF (-1).</summary>
        protected override bool SingleTokenInsertion(Parser recognizer)
        {
            if (((ITokenStream)recognizer.InputStream).LA(1) == TokenConstants.EOF) return false;
            return base.SingleTokenInsertion(recognizer);
        }

        protected override void ReportUnwantedToken(Parser recognizer)
        {
            if (InErrorRecoveryMode(recognizer)) return;
            BeginErrorCondition(recognizer);
            IToken t = recognizer.CurrentToken;
            _reporter.Report(t, "extraneous input " + SyntaxErrorReporter.Display(t) + " expecting " + Expecting(GetExpectedTokens(recognizer)));
        }

        protected override void ReportMissingToken(Parser recognizer)
        {
            if (InErrorRecoveryMode(recognizer)) return;
            BeginErrorCondition(recognizer);
            IToken t = recognizer.CurrentToken;
            _reporter.Report(t, "missing " + Expecting(GetExpectedTokens(recognizer)) + " at " + SyntaxErrorReporter.Display(t));
        }

        private static string Expecting(IntervalSet expected)
        {
            if (expected.Count == 1) return SyntaxErrorReporter.Name(expected.MinElement);

            var names = new StringBuilder("{");
            foreach (int type in expected.ToArray())
            {
                if (names.Length > 1) names.Append(", ");
                names.Append(SyntaxErrorReporter.Name(type));
            }
            return names.Append('}').ToString();
        }
    }
}
