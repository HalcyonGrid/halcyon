using System;
using System.Collections.Generic;

using Antlr4.Runtime;
using Antlr4.Runtime.Tree;
using A3 = Antlr.Runtime;

namespace Halcyon.Phlox.Compiler.Parsing
{
    /// <summary>
    /// Builds, from an ANTLR 4 parse (grammar/Lsl.g4), the token stream and AST that the ANTLR 3
    /// parser generated from LSL.g produced, so the passes written against that AST run unchanged.
    /// Each method is one rule of LSL.g and makes the calls its generated code made to the tree
    /// adaptor, in the same order: the shapes, node tokens and token boundaries come out the same.
    /// </summary>
    internal sealed class LslAstBuilder
    {
        private static readonly int[] TypeMap = BuildTypeMap();

        private readonly LSLTreeAdaptor _adaptor;
        private readonly List<A3.IToken> _tokens;

        public A3.CommonTokenStream TokenStream { get; }

        public LslAstBuilder(LSLTreeAdaptor adaptor, IList<IToken> tokens)
        {
            _adaptor = adaptor;
            _tokens = new List<A3.IToken>(tokens.Count);
            foreach (IToken token in tokens)
            {
                var converted = new A3.CommonToken(token.Type == TokenConstants.EOF ? A3.CharStreamConstants.EndOfFile : TypeMap[token.Type], token.Text)
                {
                    Line = token.Line,
                    CharPositionInLine = token.Column,
                    Channel = token.Channel == Lexer.Hidden ? A3.TokenChannels.Hidden : A3.TokenChannels.Default,
                    StartIndex = token.StartIndex,
                    StopIndex = token.StopIndex,
                };
                _tokens.Add(converted);
            }

            TokenStream = new A3.CommonTokenStream(new TokenList(_tokens));
            TokenStream.Fill();
        }

        public static int ToAntlr3Type(int type) => type == TokenConstants.EOF ? A3.CharStreamConstants.EndOfFile : TypeMap[type];

        /// <summary>ANTLR 4 token type to the LSL.g token type with the same name or literal.</summary>
        private static int[] BuildTypeMap()
        {
            Vocabulary vocabulary = (Vocabulary)LslLexer.DefaultVocabulary;
            var names = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < LSLParser.tokenNames.Length; i++)
            {
                names[LSLParser.tokenNames[i]] = i;
            }

            var map = new int[vocabulary.getMaxTokenType() + 1];
            for (int type = 1; type <= vocabulary.getMaxTokenType(); type++)
            {
                string symbolic = vocabulary.GetSymbolicName(type);
                string literal = vocabulary.GetLiteralName(type);
                if (symbolic != null && names.TryGetValue(symbolic, out int byName))
                {
                    map[type] = byName;
                }
                else if (literal != null && names.TryGetValue(literal, out int byLiteral))
                {
                    map[type] = byLiteral;
                }
                else if (symbolic != null && symbolic.StartsWith("ERR_", StringComparison.Ordinal))
                {
                    map[type] = A3.TokenTypes.Invalid; // reported and dropped by the lexer, never in the stream
                }
                else
                {
                    throw new InvalidOperationException("Token " + (symbolic ?? literal) + " of Lsl.g4 has no counterpart in LSL.g");
                }
            }
            return map;
        }

        // ---- adaptor helpers, named after what the ANTLR 3 generated code did

        private A3.IToken T(IToken token) => token == null ? null : _tokens[token.TokenIndex];

        private object Node(IToken token) => _adaptor.Create(T(token));

        private object Node(ITerminalNode terminal) => Node(terminal.Symbol);

        private object Imaginary(int type, string text) => _adaptor.Create(type, text);

        private object Imaginary(int type, IToken from) => _adaptor.Create(type, T(from));

        /// <summary>^(root children...) of a rewrite.</summary>
        private object Tree(object root, params object[] children)
        {
            object tree = _adaptor.BecomeRoot(root, _adaptor.Nil());
            foreach (object child in children)
            {
                if (child != null) _adaptor.AddChild(tree, child);
            }
            return tree;
        }

        /// <summary>The end of every rule: post-process root_0 and stamp the rule's token span on it.</summary>
        private object Finish(ParserRuleContext rule, object root)
        {
            object tree = _adaptor.RulePostProcessing(root);
            _adaptor.SetTokenBoundaries(tree, T(rule.Start), T(rule.Stop));
            return tree;
        }

        /// <summary>A rule whose result is the given trees (an alternative that is one element, or a rewrite).</summary>
        private object Rule(ParserRuleContext rule, params object[] trees)
        {
            object root = _adaptor.Nil();
            foreach (object tree in trees)
            {
                _adaptor.AddChild(root, tree);
            }
            return Finish(rule, root);
        }

        private static ITerminalNode Terminal(ParserRuleContext rule, int type, int index = 0) => rule.GetToken(type, index);

        // ---- the rules of LSL.g

        public LSLAst Prog(LslParser.ProgContext c)
        {
            object root = _adaptor.Nil();
            foreach (LslParser.GlobalStmtContext statement in c.globalStmt())
            {
                _adaptor.AddChild(root, GlobalStmt(statement));
            }
            _adaptor.AddChild(root, Node(c.Eof()));
            return (LSLAst)Finish(c, root);
        }

        private object GlobalStmt(LslParser.GlobalStmtContext c)
        {
            if (c.varDecl() != null) return Rule(c, VarDecl(c.varDecl()));
            if (c.funcDef() != null) return Rule(c, FuncDef(c.funcDef()));
            return Rule(c, StateDef(c.stateDef()));
        }

        private object StateDef(LslParser.StateDefContext c)
        {
            ITerminalNode id = c.ID();
            if (id != null)
            {
                object block = StateBlock(c.stateBlock());
                return Rule(c, Tree(Imaginary(LSLParser.STATE_DEF, id.Symbol), Node(id), block));
            }

            // d='default' stateBlock {$d.Type = ID;} -> ^(STATE_DEF[$d] $d stateBlock)
            IToken d = c.Start;
            object defaultBlock = StateBlock(c.stateBlock());
            T(d).Type = LSLParser.ID;
            return Rule(c, Tree(Imaginary(LSLParser.STATE_DEF, d), Node(d), defaultBlock));
        }

        private object StateBlock(LslParser.StateBlockContext c)
        {
            var contents = new List<object>();
            foreach (LslParser.StateBlockContentContext content in c.stateBlockContent())
            {
                contents.Add(Rule(content, EventDef(content.eventDef())));
            }
            return Rule(c, Tree(Imaginary(LSLParser.STATE_BLOCK, "STATE_BLOCK"), contents.ToArray()));
        }

        private object FuncDef(LslParser.FuncDefContext c)
        {
            ITerminalNode type = c.TYPE();
            object parameters = c.paramList() == null ? null : ParamList(c.paramList());
            object block = FuncBlock(c.funcBlock());
            return Rule(c, Tree(Imaginary(LSLParser.METHOD_DEF, "METHOD_DEF"),
                type == null ? null : Node(type), Node(c.ID()), parameters, block));
        }

        private object FuncBlock(LslParser.FuncBlockContext c)
        {
            var contents = new List<object>();
            foreach (LslParser.FuncBlockContentContext content in c.funcBlockContent())
            {
                contents.Add(FuncBlockContent(content));
            }
            return Rule(c, Tree(Imaginary(LSLParser.FUNC_BLOCK, "FUNC_BLOCK"), contents.ToArray()));
        }

        private object Statement(LslParser.StatementContext c)
        {
            if (c.funcBlock() != null) return Rule(c, FuncBlock(c.funcBlock()));
            return Rule(c, FuncBlockContent(c.funcBlockContent()));
        }

        private object ExprStatement(LslParser.ExprStatementContext c)
        {
            if (c.expression() == null) return Rule(c, Node(c.SEMI()));
            return Rule(c, Expression(c.expression()));
        }

        private object Label(LslParser.LabelContext c) =>
            Rule(c, Tree(Imaginary(LSLParser.LABEL, "LABEL"), Node(c.ID())));

        private object FuncBlockContent(LslParser.FuncBlockContentContext content)
        {
            switch (content)
            {
                case LslParser.EmptyStatementContext c:
                    return Rule(c, Node(c.SEMI()));

                case LslParser.AssignStatementContext c:
                {
                    object lhs = Lhs(c.lhs());
                    object value = Expression(c.expression());
                    if (c.subscript != null)
                    {
                        return Rule(c, Tree(Node(c.t), Tree(Imaginary(LSLParser.SUBSCRIPT, "SUBSCRIPT"), lhs, Node(c.subscript)), value));
                    }
                    return Rule(c, Tree(Node(c.t), lhs, value));
                }

                case LslParser.IfStatementContext c:
                {
                    object condition = Expression(c.expression());
                    object then = Statement(c.s);
                    object otherwise = c.e == null ? null : Statement(c.e);
                    return Rule(c, Tree(Imaginary(LSLParser.IF_STMT, c.Start), condition, then,
                        Tree(Imaginary(LSLParser.ELSE_PART, "ELSE_PART"), otherwise)));
                }

                case LslParser.WhileStatementContext c:
                {
                    object condition = Expression(c.expression());
                    object body = Statement(c.statement());
                    return Rule(c, Tree(Imaginary(LSLParser.WHILE_STMT, c.Start), condition, body));
                }

                case LslParser.ForStatementContext c:
                {
                    object init = ExprStatement(c.init);
                    object cond = ExprStatement(c.cond);
                    object loop = c.loop == null ? null : Expression(c.loop);
                    object body = Statement(c.statement());
                    return Rule(c, Tree(Imaginary(LSLParser.FOR_STMT, c.Start), body, init, cond, loop));
                }

                case LslParser.DoWhileStatementContext c:
                {
                    object body = Statement(c.statement());
                    object condition = Expression(c.expression());
                    return Rule(c, Tree(Imaginary(LSLParser.DO_WHILE_STMT, c.Start), condition, body));
                }

                case LslParser.DeclarationStatementContext c:
                    return Rule(c, VarDecl(c.varDecl()));

                case LslParser.CallStatementContext c:
                    return Rule(c, Tree(Imaginary(LSLParser.EXPR, "EXPR"), FuncCall(c.funcCall())));

                case LslParser.PreIncrementStatementContext c:
                    return Rule(c, IncDecStatement(c, LSLParser.PRE_INCREMENT, "PRE_INCREMENT", c.subscript));

                case LslParser.PreDecrementStatementContext c:
                    return Rule(c, IncDecStatement(c, LSLParser.PRE_DECREMENT, "PRE_DECREMENT", c.subscript));

                case LslParser.PostIncrementStatementContext c:
                    return Rule(c, IncDecStatement(c, LSLParser.POST_INCREMENT, "POST_INCREMENT", c.subscript));

                case LslParser.PostDecrementStatementContext c:
                    return Rule(c, IncDecStatement(c, LSLParser.POST_DECREMENT, "POST_DECREMENT", c.subscript));

                case LslParser.ReturnStatementContext c:
                    return Rule(c, Tree(Imaginary(LSLParser.RETURN_STMT, c.Start),
                        c.expression() == null ? null : Expression(c.expression())));

                case LslParser.StateChangeStatementContext c:
                    return Rule(c, Tree(Imaginary(LSLParser.STATE_CHG, c.Start), c.ID() == null ? null : Node(c.ID())));

                case LslParser.LabelStatementContext c:
                    return Rule(c, Label(c.label()));

                case LslParser.JumpStatementContext c:
                    return Rule(c, Tree(Imaginary(LSLParser.JUMP_STMT, "JUMP_STMT"), Node(c.ID())));

                case LslParser.BlockStatementContext c:
                    return Rule(c, FuncBlock(c.funcBlock()));

                default:
                    throw new InvalidOperationException("Unknown statement " + content.GetType().Name);
            }
        }

        /// <summary>^(EXPR ^(op ID)) or ^(EXPR ^(op ^(SUBSCRIPT ID $subscript))).</summary>
        private object IncDecStatement(ParserRuleContext c, int type, string text, IToken subscript)
        {
            object id = Node(Terminal(c, LslParser.ID, 0));
            object operand = subscript == null ? id : Tree(Imaginary(LSLParser.SUBSCRIPT, "SUBSCRIPT"), id, Node(subscript));
            return Tree(Imaginary(LSLParser.EXPR, "EXPR"), Tree(Imaginary(type, text), operand));
        }

        private object Lhs(LslParser.LhsContext c) =>
            Rule(c, Tree(Imaginary(LSLParser.EXPR, c.ID().Symbol), Node(c.ID())));

        private object FuncCall(LslParser.FuncCallContext c)
        {
            object arguments = CallParamList(c.callParamList());
            return Rule(c, Tree(Imaginary(LSLParser.METHOD_CALL, c.ID().Symbol), Node(c.ID()), arguments));
        }

        private object EventDef(LslParser.EventDefContext c)
        {
            object parameters = c.paramList() == null ? null : ParamList(c.paramList());
            object block = FuncBlock(c.funcBlock());
            return Rule(c, Tree(Imaginary(LSLParser.EVENT_DEF, "EVENT_DEF"), Node(c.ID()), parameters, block));
        }

        private object ParamList(LslParser.ParamListContext c)
        {
            var parameters = new List<object>();
            foreach (LslParser.ParamDeclContext parameter in c.paramDecl())
            {
                parameters.Add(ParamDecl(parameter));
            }
            return Rule(c, parameters.ToArray());
        }

        private object ParamDecl(LslParser.ParamDeclContext c) =>
            Rule(c, Tree(Imaginary(LSLParser.PARAM_DECL, "PARAM_DECL"), Node(c.TYPE()), Node(c.ID())));

        private object VarDecl(LslParser.VarDeclContext c)
        {
            object value = c.expression() == null ? null : Expression(c.expression());
            return Rule(c, Tree(Imaginary(LSLParser.VAR_DECL, c.TYPE().Symbol), Node(c.TYPE()), Node(c.ID()), value));
        }

        private object CallParamList(LslParser.CallParamListContext c) => ExpressionList(c, c.expr());

        private object ListContents(LslParser.ListContentsContext c) => ExpressionList(c, c.expr());

        /// <summary>expr (',' expr)* -> ^(ELIST expr+) | -> ELIST</summary>
        private object ExpressionList(ParserRuleContext c, LslParser.ExprContext[] expressions)
        {
            if (expressions.Length == 0) return Rule(c, Imaginary(LSLParser.ELIST, "ELIST"));

            var trees = new object[expressions.Length];
            for (int i = 0; i < expressions.Length; i++)
            {
                trees[i] = Expr(expressions[i]);
            }
            return Rule(c, Tree(Imaginary(LSLParser.ELIST, "ELIST"), trees));
        }

        private object Expression(LslParser.ExpressionContext c)
        {
            LslParser.ExprContext expr = c.expr();
            return Rule(c, Tree(Imaginary(LSLParser.EXPR, expr.Start), Expr(expr)));
        }

        private object Expr(LslParser.ExprContext c) => Rule(c, Operand(c.assignmentExpression()));

        /// <summary>
        /// One level of the binary expression chain: <c>a (op^ b)*</c>, every operator becoming the root
        /// over what came before it. Operator tokens are terminals, or a relationalOp wrapping one.
        /// </summary>
        private object Binary(ParserRuleContext c)
        {
            object root = _adaptor.Nil();
            foreach (IParseTree child in c.children)
            {
                switch (child)
                {
                    case ITerminalNode op:
                        root = _adaptor.BecomeRoot(Node(op), root);
                        break;
                    case LslParser.RelationalOpContext op:
                        root = _adaptor.BecomeRoot(Node(op.Start), root);
                        break;
                    case ParserRuleContext operand:
                        _adaptor.AddChild(root, Operand(operand));
                        break;
                }
            }
            return Finish(c, root);
        }

        private object Operand(ParserRuleContext c)
        {
            switch (c)
            {
                case LslParser.AssignmentExpressionContext _:
                case LslParser.BooleanExpressionContext _:
                case LslParser.BitwiseExpressionContext _:
                case LslParser.EqualityExpressionContext _:
                case LslParser.RelationalExpressionContext _:
                case LslParser.BinaryBitwiseExpressionContext _:
                case LslParser.AdditiveExpressionContext _:
                case LslParser.MultiplicativeExpressionContext _:
                    return Binary(c);
                case LslParser.UnaryExpressionContext u:
                    return UnaryExpression(u);
                default:
                    throw new InvalidOperationException("Unexpected operand " + c.GetType().Name);
            }
        }

        private object UnaryExpression(LslParser.UnaryExpressionContext c)
        {
            if (c.op == null) return Rule(c, TypeCastExpression(c.typeCastExpression()));

            int type = c.op.Type == LslParser.MINUS ? LSLParser.UNARY_MINUS
                : c.op.Text == "!" ? LSLParser.UNARY_BOOL_NOT
                : LSLParser.UNARY_BIT_NOT;
            return Rule(c, Tree(Imaginary(type, c.op), UnaryExpression(c.unaryExpression())));
        }

        private object TypeCastExpression(LslParser.TypeCastExpressionContext c)
        {
            if (c.preIncDecExpression() != null) return Rule(c, PreIncDecExpression(c.preIncDecExpression()));

            object operand = UnaryExpression(c.unaryExpression());
            return Rule(c, Tree(Imaginary(LSLParser.TYPE_CAST, "TYPE_CAST"), Node(c.TYPE()), operand));
        }

        private object PreIncDecExpression(LslParser.PreIncDecExpressionContext c)
        {
            object operand = PostfixExpression(c.postfixExpression());
            if (c.op == null) return Rule(c, operand);

            int type = c.op.Text == "++" ? LSLParser.PRE_INCREMENT : LSLParser.PRE_DECREMENT;
            return Rule(c, Tree(Imaginary(type, c.op), operand));
        }

        private object PostfixExpression(LslParser.PostfixExpressionContext c)
        {
            object root = _adaptor.Nil();
            _adaptor.AddChild(root, Primary(c.primary()));
            foreach (LslParser.PostfixOperationContext operation in c.postfixOperation())
            {
                A3.IToken r = T(operation.Start);
                root = _adaptor.BecomeRoot(_adaptor.Create(r), root);
                switch (r.Text)
                {
                    case "(":
                        _adaptor.AddChild(root, CallParamList(operation.callParamList()));
                        r.Type = LSLParser.METHOD_CALL;
                        break;
                    case "++":
                        r.Type = LSLParser.POST_INCREMENT;
                        break;
                    case "--":
                        r.Type = LSLParser.POST_DECREMENT;
                        break;
                    default:
                        _adaptor.AddChild(root, Node(operation.ID()));
                        r.Type = LSLParser.SUBSCRIPT;
                        break;
                }
            }
            return Finish(c, root);
        }

        private object Primary(LslParser.PrimaryContext c)
        {
            if (c.vecLiteral() != null) return Rule(c, VecLiteral(c.vecLiteral()));
            if (c.listLiteral() != null) return Rule(c, ListLiteral(c.listLiteral()));
            if (c.rotLiteral() != null) return Rule(c, RotLiteral(c.rotLiteral()));
            if (c.expression() != null) return Rule(c, Expression(c.expression()));
            return Rule(c, Node(c.Start));
        }

        private object VecLiteral(LslParser.VecLiteralContext c)
        {
            LslParser.ExprContext[] e = c.expr();
            return Rule(c, Tree(Imaginary(LSLParser.VECTOR_LITERAL, c.Start), Expr(e[0]), Expr(e[1]), Expr(e[2])));
        }

        private object RotLiteral(LslParser.RotLiteralContext c)
        {
            LslParser.ExprContext[] e = c.expr();
            return Rule(c, Tree(Imaginary(LSLParser.ROTATION_LITERAL, c.Start), Expr(e[0]), Expr(e[1]), Expr(e[2]), Expr(e[3])));
        }

        private object ListLiteral(LslParser.ListLiteralContext c)
        {
            object contents = ListContents(c.listContents());
            return Rule(c, Tree(Imaginary(LSLParser.LIST_LITERAL, c.Start), contents));
        }

        /// <summary>Hands converted tokens to an ANTLR 3 CommonTokenStream, which numbers them as ANTLR 4 did.</summary>
        private sealed class TokenList : A3.ITokenSource
        {
            private readonly List<A3.IToken> _tokens;
            private int _next;

            public TokenList(List<A3.IToken> tokens) => _tokens = tokens;

            public A3.IToken NextToken() => _tokens[Math.Min(_next++, _tokens.Count - 1)];

            public string SourceName => "script";

            public string[] TokenNames => LSLParser.tokenNames;
        }
    }
}
