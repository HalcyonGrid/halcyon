using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Halcyon.Phlox.ByteCompiler
{
    /// <summary>A token of the bytecode assembly. Type numbers are those Assembler.g gave them; one error message prints them.</summary>
    public sealed class AsmToken
    {
        public const int EOF = -1;
        public const int FLOAT = 5;
        public const int FUNC = 6;
        public const int ID = 7;
        public const int INT = 8;
        public const int NEWLINE = 10;
        public const int REG = 11;
        public const int ROTATION = 12;
        public const int STATE_ID = 14;
        public const int STRING = 15;
        public const int VECTOR = 17;
        /// <summary>The literal tokens (',', '.def', ...), Assembler.g's T__20 to T__29.</summary>
        public const int Literal = 20;

        public AsmToken(int type, string text, int line, int charPositionInLine)
        {
            Type = type;
            Text = text;
            Line = line;
            CharPositionInLine = charPositionInLine;
        }

        public int Type { get; }
        public string Text { get; }
        public int Line { get; }
        public int CharPositionInLine { get; }

        public bool Is(string literal) => Type == Literal && Text == literal;
    }

    /// <summary>
    /// Reads Phlox bytecode assembly and drives a <see cref="BytecodeGenerator"/>: the replacement
    /// for the Assembler.g lexer and parser (brief 22). Statements are one per line:
    /// <c>.globals n</c> (first only), <c>.statedef s</c>, <c>.def f: args=a, locals=l</c>,
    /// <c>.evt s/e: args=a, locals=l</c>, <c>label:</c> and <c>instruction [operand[, operand[, operand]]]</c>.
    /// Syntax errors are written to the trace in ANTLR 3's words and counted.
    /// </summary>
    public sealed class Assembler
    {
        private static readonly string[] Literals = { ".statedef", ".globals", "locals", ".def", ".evt", "args", ",", "/", ":", "=" };

        private readonly BytecodeGenerator _generator;
        private readonly TextWriter _trace;

        public Assembler(BytecodeGenerator generator, TextWriter trace)
        {
            _generator = generator;
            _trace = trace;
        }

        /// <summary>Characters no token could start with, or tokens left unfinished.</summary>
        public int LexerErrors { get; private set; }

        /// <summary>Statements that matched no form.</summary>
        public int SyntaxErrors { get; private set; }

        public void Assemble(string text)
        {
            List<AsmToken> tokens = Tokenize(text);
            var statement = new List<AsmToken>();
            bool first = true;
            for (int i = 0; i < tokens.Count; i++)
            {
                AsmToken token = tokens[i];
                if (token.Type != AsmToken.NEWLINE && token.Type != AsmToken.EOF)
                {
                    statement.Add(token);
                    continue;
                }

                if (statement.Count > 0)
                {
                    if (token.Type == AsmToken.EOF)
                    {
                        Error(token, "missing NEWLINE at " + Display(token));
                    }
                    Statement(statement, first);
                    first = false;
                    statement.Clear();
                }
            }
            _generator.CheckForUnresolvedReferences();
        }

        private void Statement(List<AsmToken> s, bool first)
        {
            AsmToken head = s[0];
            int at;
            if (head.Is(".globals"))
            {
                at = Expect(s, 1, AsmToken.INT) ?? (s.Count == 2 ? -1 : 2);
                if (at < 0 && first)
                {
                    _generator.DefineDataSize(int.Parse(s[1].Text, CultureInfo.InvariantCulture));
                    return;
                }
                Fail(s, first ? at : 0);
                return;
            }

            if (head.Is(".statedef"))
            {
                at = Expect(s, 1, AsmToken.ID) ?? End(s, 2);
                if (at < 0) _generator.DefineState(s[1]);
                else Fail(s, at);
                return;
            }

            if (head.Is(".def"))
            {
                // .def name: args=a, locals=l
                at = Expect(s, 1, AsmToken.ID) ?? Header(s, 2);
                if (at < 0) _generator.DefineFunction(s[1], Int(s[5]), Int(s[9]));
                else Fail(s, at);
                return;
            }

            if (head.Is(".evt"))
            {
                // .evt state/name: args=a, locals=l
                at = Expect(s, 1, AsmToken.ID) ?? ExpectLiteral(s, 2, "/") ?? Expect(s, 3, AsmToken.ID) ?? Header(s, 4);
                if (at < 0) _generator.DefineEventHandler(s[1], s[3], Int(s[7]), Int(s[11]));
                else Fail(s, at);
                return;
            }

            if (head.Type != AsmToken.ID)
            {
                Fail(s, 0);
                return;
            }

            if (s.Count == 2 && s[1].Is(":"))
            {
                _generator.DefineLabel(head);
                return;
            }

            // instruction [operand (',' operand){0,2}]
            var operands = new List<AsmToken>();
            int i = 1;
            while (i < s.Count)
            {
                if (operands.Count > 0)
                {
                    if (!s[i].Is(",") || operands.Count == 3)
                    {
                        Fail(s, i);
                        return;
                    }
                    i++;
                    if (i == s.Count)
                    {
                        Fail(s, i);
                        return;
                    }
                }
                if (!IsOperand(s[i]))
                {
                    Fail(s, i);
                    return;
                }
                operands.Add(s[i++]);
            }

            switch (operands.Count)
            {
                case 0: _generator.Gen(head); break;
                case 1: _generator.Gen(head, operands[0]); break;
                case 2: _generator.Gen(head, operands[0], operands[1]); break;
                default: _generator.Gen(head, operands[0], operands[1], operands[2]); break;
            }
        }

        /// <summary>": args = INT , locals = INT" starting at <paramref name="i"/>, and nothing after.</summary>
        private static int Header(List<AsmToken> s, int i) =>
            ExpectLiteral(s, i, ":") ?? ExpectLiteral(s, i + 1, "args") ?? ExpectLiteral(s, i + 2, "=") ?? Expect(s, i + 3, AsmToken.INT) ??
            ExpectLiteral(s, i + 4, ",") ?? ExpectLiteral(s, i + 5, "locals") ?? ExpectLiteral(s, i + 6, "=") ?? Expect(s, i + 7, AsmToken.INT) ??
            End(s, i + 8);

        /// <returns>null if token <paramref name="i"/> is of the type, else the position that failed.</returns>
        private static int? Expect(List<AsmToken> s, int i, int type) => i < s.Count && s[i].Type == type ? (int?)null : i;

        private static int? ExpectLiteral(List<AsmToken> s, int i, string literal) => i < s.Count && s[i].Is(literal) ? (int?)null : i;

        /// <returns>-1 if the statement ends at <paramref name="i"/>, else <paramref name="i"/>.</returns>
        private static int End(List<AsmToken> s, int i) => s.Count == i ? -1 : i;

        private static int Int(AsmToken t) => int.Parse(t.Text, CultureInfo.InvariantCulture);

        private static bool IsOperand(AsmToken t)
        {
            switch (t.Type)
            {
                case AsmToken.ID:
                case AsmToken.REG:
                case AsmToken.FUNC:
                case AsmToken.INT:
                case AsmToken.STRING:
                case AsmToken.VECTOR:
                case AsmToken.ROTATION:
                case AsmToken.FLOAT:
                case AsmToken.STATE_ID:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>A statement that matches no form: ANTLR 3's no viable alternative, at the token where it went wrong (or the line's end).</summary>
        private void Fail(List<AsmToken> s, int at)
        {
            AsmToken t = at < s.Count ? s[at] : new AsmToken(AsmToken.NEWLINE, "\n", s[s.Count - 1].Line, s[s.Count - 1].CharPositionInLine + s[s.Count - 1].Text.Length);
            SyntaxErrors++;
            Write(t.Line, t.CharPositionInLine, "no viable alternative at input " + Display(t));
        }

        private void Error(AsmToken t, string message)
        {
            SyntaxErrors++;
            Write(t.Line, t.CharPositionInLine, message);
        }

        private void Write(int line, int charPositionInLine, string message) =>
            _trace.WriteLine("line " + line.ToString(CultureInfo.InvariantCulture) + ":" +
                (charPositionInLine + 1).ToString(CultureInfo.InvariantCulture) + " " + message);

        private static string Display(AsmToken t)
        {
            string text = t.Type == AsmToken.EOF ? "<EOF>" : t.Text;
            return "'" + text.Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t") + "'";
        }

        // ---- lexer

        private List<AsmToken> Tokenize(string text)
        {
            var tokens = new List<AsmToken>();
            int i = 0, line = 1, column = 0;
            while (i < text.Length)
            {
                char c = text[i];
                if (c == ' ' || c == '\t')
                {
                    i++;
                    column++;
                    continue;
                }

                if (c == '\n' || (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n'))
                {
                    int length = c == '\n' ? 1 : 2;
                    tokens.Add(new AsmToken(AsmToken.NEWLINE, text.Substring(i, length), line, column));
                    i += length;
                    line++;
                    column = 0;
                    continue;
                }

                (int type, int end, string value) = Longest(text, i);
                if (type == 0)
                {
                    LexerErrors++;
                    Write(line, column, "no viable alternative at character '" + c + "'");
                    i++;
                    column++;
                    continue;
                }

                tokens.Add(new AsmToken(type, value, line, column));
                for (int k = i; k < end; k++)
                {
                    if (text[k] == '\n') { line++; column = 0; }
                    else column++;
                }
                i = end;
            }
            tokens.Add(new AsmToken(AsmToken.EOF, "<EOF>", line, column));
            return tokens;
        }

        /// <summary>The longest token at <paramref name="i"/>; on a tie the rule Assembler.g defined first.</summary>
        private static (int Type, int End, string Text) Longest(string s, int i)
        {
            (int Type, int End, string Text) best = (0, i, null);
            void Offer(int type, int end, string value)
            {
                if (end > best.End) best = (type, end, value);
            }

            foreach (string literal in Literals)
            {
                if (string.CompareOrdinal(s, i, literal, 0, literal.Length) == 0) Offer(AsmToken.Literal, i + literal.Length, literal);
            }

            if (s[i] == '@')
            {
                int end = Id(s, i + 1);
                if (end > i + 1) Offer(AsmToken.STATE_ID, end, s.Substring(i + 1, end - i - 1));
            }

            if (s[i] == '<')
            {
                int end = Floats(s, i + 1, 3);
                if (end > 0 && end < s.Length && s[end] == '>') Offer(AsmToken.VECTOR, end + 1, s.Substring(i, end + 1 - i));
                end = Floats(s, i + 1, 4);
                if (end > 0 && end < s.Length && s[end] == '>') Offer(AsmToken.ROTATION, end + 1, s.Substring(i, end + 1 - i));
            }

            if (s[i] == 'r')
            {
                int end = Int(s, i + 1);
                if (end > i + 1) Offer(AsmToken.REG, end, s.Substring(i, end - i));
            }

            int idEnd = Id(s, i);
            if (idEnd > i)
            {
                Offer(AsmToken.ID, idEnd, s.Substring(i, idEnd - i));
                if (string.CompareOrdinal(s, idEnd, "()", 0, 2) == 0) Offer(AsmToken.FUNC, idEnd + 2, s.Substring(i, idEnd - i));
            }

            int intEnd = Int(s, i);
            if (intEnd > i) Offer(AsmToken.INT, intEnd, s.Substring(i, intEnd - i));

            if (s[i] == '"')
            {
                int end = StringEnd(s, i + 1);
                // Assembler.g took a string's text from its STR_INTERNALS fragment, and the ANTLR 3
                // runtime (3.5.1) gives an empty fragment the text "<EOF>": "" became "<EOF>".
                if (end > 0) Offer(AsmToken.STRING, end + 1, end == i + 1 ? "<EOF>" : s.Substring(i + 1, end - i - 1));
            }

            int floatEnd = Float(s, i);
            if (floatEnd > i) Offer(AsmToken.FLOAT, floatEnd, s.Substring(i, floatEnd - i));

            return best;
        }

        private static bool Letter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

        private static bool Digit(char c) => c >= '0' && c <= '9';

        private static bool Hex(char c) => Digit(c) || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

        /// <summary>ID : (LETTER | '_') (LETTER | '0'..'9' | '_' | '.')*</summary>
        private static int Id(string s, int i)
        {
            if (i >= s.Length || !(Letter(s[i]) || s[i] == '_')) return i;
            int j = i + 1;
            while (j < s.Length && (Letter(s[j]) || Digit(s[j]) || s[j] == '_' || s[j] == '.')) j++;
            return j;
        }

        /// <summary>INT : '-'? '0'..'9'+ | '-'? '0x' hex+</summary>
        private static int Int(string s, int i)
        {
            int j = i;
            if (j < s.Length && s[j] == '-') j++;
            if (j + 2 < s.Length + 1 && string.CompareOrdinal(s, j, "0x", 0, 2) == 0 && j + 2 < s.Length && Hex(s[j + 2]))
            {
                j += 2;
                while (j < s.Length && Hex(s[j])) j++;
                return j;
            }
            int digits = j;
            while (j < s.Length && Digit(s[j])) j++;
            return j > digits ? j : i;
        }

        /// <summary>FLOAT : INT '.' INT* | '.' INT+</summary>
        private static int Float(string s, int i)
        {
            int j = Int(s, i);
            if (j > i)
            {
                if (j >= s.Length || s[j] != '.') return i;
                j++;
                for (int next; (next = Int(s, j)) > j; j = next) { }
                return j;
            }
            if (i >= s.Length || s[i] != '.') return i;
            j = i + 1;
            int start = j;
            for (int next; (next = Int(s, j)) > j; j = next) { }
            return j > start ? j : i;
        }

        /// <summary>FLOAT (',' FLOAT){count-1}; the index after, or -1.</summary>
        private static int Floats(string s, int i, int count)
        {
            int j = i;
            for (int k = 0; k < count; k++)
            {
                if (k > 0)
                {
                    if (j >= s.Length || s[j] != ',') return -1;
                    j++;
                }
                int end = Float(s, j);
                if (end == j) return -1;
                j = end;
            }
            return j;
        }

        /// <summary>The index of the closing quote of a string whose contents start at <paramref name="i"/>, or -1.</summary>
        private static int StringEnd(string s, int i)
        {
            int j = i;
            while (j < s.Length)
            {
                char c = s[j];
                if (c == '"') return j;
                if (c == '\\')
                {
                    if (j + 1 >= s.Length || "tn\"\\".IndexOf(s[j + 1]) < 0) return -1;
                    j += 2;
                    continue;
                }
                j++;
            }
            return -1;
        }
    }
}
