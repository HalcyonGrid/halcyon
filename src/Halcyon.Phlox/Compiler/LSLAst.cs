using System;
using System.Collections.Generic;
using System.Text;

namespace Halcyon.Phlox.Compiler
{
    /// <summary>
    /// A token of a script: what the AST nodes carry and the semantic passes quote. Replaces ANTLR
    /// 3's CommonToken (brief 22); the members are the ones Phlox used, with the same meaning.
    /// </summary>
    public sealed class LslToken
    {
        public LslToken(int type, string text)
        {
            Type = type;
            Text = text;
        }

        /// <summary>A copy, as ANTLR 3's CommonToken(IToken) made for imaginary nodes.</summary>
        public LslToken(LslToken other)
        {
            Type = other.Type;
            Text = other.Text;
            Line = other.Line;
            CharPositionInLine = other.CharPositionInLine;
            TokenIndex = other.TokenIndex;
            Channel = other.Channel;
            StartIndex = other.StartIndex;
            StopIndex = other.StopIndex;
        }

        public int Type { get; set; }
        public string Text { get; set; }
        /// <summary>1-based; 0 for an imaginary token made from nothing.</summary>
        public int Line { get; set; }
        /// <summary>0-based; -1 for an imaginary token made from nothing.</summary>
        public int CharPositionInLine { get; set; } = -1;
        /// <summary>The token's place in the script's token list; -1 for an imaginary token made from nothing.</summary>
        public int TokenIndex { get; set; } = -1;
        public int Channel { get; set; }
        public int StartIndex { get; set; }
        public int StopIndex { get; set; }

        public override string ToString() => Text;
    }

    /// <summary>Every token of a script, hidden ones included, by index.</summary>
    public sealed class LslTokenStream
    {
        private readonly List<LslToken> _tokens;

        public LslTokenStream(List<LslToken> tokens) => _tokens = tokens;

        public LslToken Get(int index) => _tokens[index];

        /// <summary>The source text of tokens start to stop, as ANTLR 3's BufferedTokenStream.ToString(start, stop) gave it.</summary>
        public string ToString(int start, int stop)
        {
            if (start < 0 || stop < 0) return null;
            if (stop >= _tokens.Count) stop = _tokens.Count - 1;
            var text = new StringBuilder();
            for (int i = start; i <= stop; i++)
            {
                LslToken t = _tokens[i];
                if (t.Type == LslTokens.EOF) break;
                text.Append(t.Text);
            }
            return text.ToString();
        }
    }

    /// <summary>
    /// A node of the LSL AST, and what the semantic passes record on it. It keeps the rules of
    /// ANTLR 3's CommonTree, which the passes and their messages depend on (brief 22): a node
    /// without a token is a nil (list) node; a node's token span defaults to its token's index;
    /// a node whose token has no line takes its first child's.
    /// </summary>
    public class LSLAst
    {
        private List<LSLAst> _children;
        private int _startIndex = -1;
        private int _stopIndex = -1;

        public IScope scope;
        public Symbol symbol;
        public ISymbolType evalType;
        public ISymbolType promoteToType;

        public LSLAst()
        {
        }

        public LSLAst(LslToken t)
        {
            Token = t;
        }

        public LslToken Token { get; }

        public LSLAst Parent { get; private set; }

        public int ChildIndex { get; private set; } = -1;

        public bool IsNil => Token == null;

        /// <summary>0 (ANTLR 3's invalid type) for a nil node.</summary>
        public int Type => Token == null ? 0 : Token.Type;

        public string Text => Token?.Text;

        public int Line
        {
            get
            {
                if (Token == null || Token.Line == 0)
                {
                    return ChildCount > 0 ? Child(0).Line : 0;
                }
                return Token.Line;
            }
        }

        public int CharPositionInLine
        {
            get
            {
                if (Token == null || Token.CharPositionInLine == -1)
                {
                    return ChildCount > 0 ? Child(0).CharPositionInLine : 0;
                }
                return Token.CharPositionInLine;
            }
        }

        public int TokenStartIndex
        {
            get => _startIndex == -1 && Token != null ? Token.TokenIndex : _startIndex;
            set => _startIndex = value;
        }

        public int TokenStopIndex
        {
            get => _stopIndex == -1 && Token != null ? Token.TokenIndex : _stopIndex;
            set => _stopIndex = value;
        }

        public int ChildCount => _children?.Count ?? 0;

        public IReadOnlyList<LSLAst> Children => _children;

        public LSLAst Child(int i) => _children[i];

        /// <summary>Adds a child; a nil node's children are added in its place.</summary>
        public void AddChild(LSLAst t)
        {
            if (t == null) return;
            if (_children == null) _children = new List<LSLAst>();
            if (t.IsNil)
            {
                if (t._children == null) return;
                foreach (LSLAst c in t._children)
                {
                    Attach(c);
                }
                return;
            }
            Attach(t);
        }

        private void Attach(LSLAst c)
        {
            _children.Add(c);
            c.Parent = this;
            c.ChildIndex = _children.Count - 1;
        }

        /// <summary>Makes this node a root of its own (RulePostProcessing of a single-child list).</summary>
        internal void Detach()
        {
            Parent = null;
            ChildIndex = -1;
        }

        public LSLAst GetAncestor(int type)
        {
            for (LSLAst t = Parent; t != null; t = t.Parent)
            {
                if (t.Type == type) return t;
            }
            return null;
        }

        public bool HasAncestor(int type) => GetAncestor(type) != null;

        public override string ToString() => IsNil ? "nil" : Text;
    }
}
