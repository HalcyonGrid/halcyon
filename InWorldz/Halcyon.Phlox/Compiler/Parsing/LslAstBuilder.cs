using System;
using System.Collections.Generic;

using Antlr4.Runtime;
using Antlr4.Runtime.Tree;

namespace Halcyon.Phlox.Compiler.Parsing
{
    /// <summary>
    /// Builds, from an ANTLR 4 parse (grammar/Lsl.g4), the token stream and AST that the ANTLR 3
    /// parser of the former LSL.g produced, which the semantic passes and the emitter read. Each
    /// method is one rule of LSL.g and does what its generated code did with ANTLR 3's tree
    /// adaptor, in the same order, so shapes, node tokens and token boundaries are unchanged.
    /// </summary>
    internal sealed class LslAstBuilder
    {
        private static readonly int[] TypeMap = BuildTypeMap();

        private readonly List<LslToken> _tokens;

        public LslTokenStream TokenStream { get; }

        public LslAstBuilder(IList<IToken> tokens)
        {
            _tokens = new List<LslToken>(tokens.Count);
            foreach (IToken token in tokens)
            {
                _tokens.Add(new LslToken(ToLslType(token.Type), token.Text)
                {
                    Line = token.Line,
                    CharPositionInLine = token.Column,
                    TokenIndex = token.TokenIndex,
                    Channel = token.Channel,
                    StartIndex = token.StartIndex,
                    StopIndex = token.StopIndex,
                });
            }
            TokenStream = new LslTokenStream(_tokens);
        }

        public static int ToLslType(int type) => type == TokenConstants.EOF ? LslTokens.EOF : TypeMap[type];

        /// <summary>ANTLR 4 token type to the LSL.g token type with the same name or literal.</summary>
        private static int[] BuildTypeMap()
        {
            Vocabulary vocabulary = (Vocabulary)LslLexer.DefaultVocabulary;
            var names = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < LslTokens.Names.Length; i++)
            {
                names[LslTokens.Names[i]] = i;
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
                    map[type] = 0; // reported and dropped by the lexer, never in the stream
                }
                else
                {
                    throw new InvalidOperationException("Token " + (symbolic ?? literal) + " of Lsl.g4 has no counterpart in LSL.g");
                }
            }
            return map;
        }

        // ---- what ANTLR 3's tree adaptor did, named after it

        private LslToken T(IToken token) => token == null ? null : _tokens[token.TokenIndex];

        private static LSLAst Nil() => new LSLAst();

        /// <summary>A node on the script's own token (the same token object, as Create(IToken) did).</summary>
        private LSLAst Node(IToken token) => new LSLAst(T(token));

        private LSLAst Node(ITerminalNode terminal) => Node(terminal.Symbol);

        /// <summary>An imaginary node made from nothing: no line, no position, no token index.</summary>
        private static LSLAst Imaginary(int type, string text) => new LSLAst(new LslToken(type, text));

        /// <summary>An imaginary node on a copy of a source token, with the imaginary type.</summary>
        private LSLAst Imaginary(int type, IToken from) => new LSLAst(new LslToken(T(from)) { Type = type });

        /// <summary>BecomeRoot: the new root takes the old root (a nil list's children) as children.</summary>
        private static LSLAst BecomeRoot(LSLAst newRoot, LSLAst oldRoot)
        {
            if (oldRoot == null) return newRoot;
            if (newRoot.IsNil)
            {
                if (newRoot.ChildCount > 1) throw new InvalidOperationException("more than one node as root");
                if (newRoot.ChildCount == 1) newRoot = newRoot.Child(0);
            }
            newRoot.AddChild(oldRoot);
            return newRoot;
        }

        /// <summary>^(root children...) of a rewrite.</summary>
        private static LSLAst Tree(LSLAst root, params LSLAst[] children)
        {
            LSLAst tree = BecomeRoot(root, Nil());
            foreach (LSLAst child in children)
            {
                tree.AddChild(child);
            }
            return tree;
        }

        /// <summary>The end of every rule: post-process root_0 and stamp the rule's token span on it.</summary>
        private LSLAst Finish(ParserRuleContext rule, LSLAst root)
        {
            LSLAst tree = root;
            if (tree != null && tree.IsNil)
            {
                if (tree.ChildCount == 0) tree = null;
                else if (tree.ChildCount == 1)
                {
                    tree = tree.Child(0);
                    tree.Detach();
                }
            }
            if (tree != null)
            {
                tree.TokenStartIndex = rule.Start != null ? T(rule.Start).TokenIndex : 0;
                tree.TokenStopIndex = rule.Stop != null ? T(rule.Stop).TokenIndex : 0;
            }
            return tree;
        }

        /// <summary>A rule whose result is the given trees (an alternative that is one element, or a rewrite).</summary>
        private LSLAst Rule(ParserRuleContext rule, params LSLAst[] trees)
        {
            LSLAst root = Nil();
            foreach (LSLAst tree in trees)
            {
                root.AddChild(tree);
            }
            return Finish(rule, root);
        }

        private static ITerminalNode Terminal(ParserRuleContext rule, int type, int index = 0) => rule.GetToken(type, index);

        // ---- the rules of LSL.g

        public LSLAst Prog(LslParser.ProgContext c)
        {
            LSLAst root = Nil();
            foreach (LslParser.GlobalStmtContext statement in c.globalStmt())
            {
                root.AddChild(GlobalStmt(statement));
            }
            root.AddChild(Node(c.Eof()));
            return Finish(c, root);
        }

        private LSLAst GlobalStmt(LslParser.GlobalStmtContext c)
        {
            if (c.varDecl() != null) return Rule(c, VarDecl(c.varDecl()));
            if (c.funcDef() != null) return Rule(c, FuncDef(c.funcDef()));
            return Rule(c, StateDef(c.stateDef()));
        }

        private LSLAst StateDef(LslParser.StateDefContext c)
        {
            ITerminalNode id = c.ID();
            if (id != null)
            {
                LSLAst block = StateBlock(c.stateBlock());
                return Rule(c, Tree(Imaginary(LslTokens.STATE_DEF, id.Symbol), Node(id), block));
            }

            // d='default' stateBlock {$d.Type = ID;} -> ^(STATE_DEF[$d] $d stateBlock)
            IToken d = c.Start;
            LSLAst defaultBlock = StateBlock(c.stateBlock());
            T(d).Type = LslTokens.ID;
            return Rule(c, Tree(Imaginary(LslTokens.STATE_DEF, d), Node(d), defaultBlock));
        }

        private LSLAst StateBlock(LslParser.StateBlockContext c)
        {
            var contents = new List<LSLAst>();
            foreach (LslParser.StateBlockContentContext content in c.stateBlockContent())
            {
                contents.Add(Rule(content, EventDef(content.eventDef())));
            }
            return Rule(c, Tree(Imaginary(LslTokens.STATE_BLOCK, "STATE_BLOCK"), contents.ToArray()));
        }

        private LSLAst FuncDef(LslParser.FuncDefContext c)
        {
            ITerminalNode type = c.TYPE();
            LSLAst parameters = c.paramList() == null ? null : ParamList(c.paramList());
            LSLAst block = FuncBlock(c.funcBlock());
            return Rule(c, Tree(Imaginary(LslTokens.METHOD_DEF, "METHOD_DEF"),
                type == null ? null : Node(type), Node(c.ID()), parameters, block));
        }

        private LSLAst FuncBlock(LslParser.FuncBlockContext c)
        {
            var contents = new List<LSLAst>();
            foreach (LslParser.FuncBlockContentContext content in c.funcBlockContent())
            {
                contents.Add(FuncBlockContent(content));
            }
            return Rule(c, Tree(Imaginary(LslTokens.FUNC_BLOCK, "FUNC_BLOCK"), contents.ToArray()));
        }

        private LSLAst Statement(LslParser.StatementContext c)
        {
            if (c.funcBlock() != null) return Rule(c, FuncBlock(c.funcBlock()));
            return Rule(c, FuncBlockContent(c.funcBlockContent()));
        }

        private LSLAst ExprStatement(LslParser.ExprStatementContext c)
        {
            if (c.expression() == null) return Rule(c, Node(c.SEMI()));
            return Rule(c, Expression(c.expression()));
        }

        private LSLAst Label(LslParser.LabelContext c) =>
            Rule(c, Tree(Imaginary(LslTokens.LABEL, "LABEL"), Node(c.ID())));

        private LSLAst FuncBlockContent(LslParser.FuncBlockContentContext content)
        {
            switch (content)
            {
                case LslParser.EmptyStatementContext c:
                    return Rule(c, Node(c.SEMI()));

                case LslParser.AssignStatementContext c:
                {
                    LSLAst lhs = Lhs(c.lhs());
                    LSLAst value = Expression(c.expression());
                    if (c.subscript != null)
                    {
                        return Rule(c, Tree(Node(c.t), Tree(Imaginary(LslTokens.SUBSCRIPT, "SUBSCRIPT"), lhs, Node(c.subscript)), value));
                    }
                    return Rule(c, Tree(Node(c.t), lhs, value));
                }

                case LslParser.IfStatementContext c:
                {
                    LSLAst condition = Expression(c.expression());
                    LSLAst then = Statement(c.s);
                    LSLAst otherwise = c.e == null ? null : Statement(c.e);
                    return Rule(c, Tree(Imaginary(LslTokens.IF_STMT, c.Start), condition, then,
                        Tree(Imaginary(LslTokens.ELSE_PART, "ELSE_PART"), otherwise)));
                }

                case LslParser.WhileStatementContext c:
                {
                    LSLAst condition = Expression(c.expression());
                    LSLAst body = Statement(c.statement());
                    return Rule(c, Tree(Imaginary(LslTokens.WHILE_STMT, c.Start), condition, body));
                }

                case LslParser.ForStatementContext c:
                {
                    LSLAst init = ExprStatement(c.init);
                    LSLAst cond = ExprStatement(c.cond);
                    LSLAst loop = c.loop == null ? null : Expression(c.loop);
                    LSLAst body = Statement(c.statement());
                    return Rule(c, Tree(Imaginary(LslTokens.FOR_STMT, c.Start), body, init, cond, loop));
                }

                case LslParser.DoWhileStatementContext c:
                {
                    LSLAst body = Statement(c.statement());
                    LSLAst condition = Expression(c.expression());
                    return Rule(c, Tree(Imaginary(LslTokens.DO_WHILE_STMT, c.Start), condition, body));
                }

                case LslParser.DeclarationStatementContext c:
                    return Rule(c, VarDecl(c.varDecl()));

                case LslParser.CallStatementContext c:
                    return Rule(c, Tree(Imaginary(LslTokens.EXPR, "EXPR"), FuncCall(c.funcCall())));

                case LslParser.PreIncrementStatementContext c:
                    return Rule(c, IncDecStatement(c, LslTokens.PRE_INCREMENT, "PRE_INCREMENT", c.subscript));

                case LslParser.PreDecrementStatementContext c:
                    return Rule(c, IncDecStatement(c, LslTokens.PRE_DECREMENT, "PRE_DECREMENT", c.subscript));

                case LslParser.PostIncrementStatementContext c:
                    return Rule(c, IncDecStatement(c, LslTokens.POST_INCREMENT, "POST_INCREMENT", c.subscript));

                case LslParser.PostDecrementStatementContext c:
                    return Rule(c, IncDecStatement(c, LslTokens.POST_DECREMENT, "POST_DECREMENT", c.subscript));

                case LslParser.ReturnStatementContext c:
                    return Rule(c, Tree(Imaginary(LslTokens.RETURN_STMT, c.Start),
                        c.expression() == null ? null : Expression(c.expression())));

                case LslParser.StateChangeStatementContext c:
                    return Rule(c, Tree(Imaginary(LslTokens.STATE_CHG, c.Start), c.ID() == null ? null : Node(c.ID())));

                case LslParser.LabelStatementContext c:
                    return Rule(c, Label(c.label()));

                case LslParser.JumpStatementContext c:
                    return Rule(c, Tree(Imaginary(LslTokens.JUMP_STMT, "JUMP_STMT"), Node(c.ID())));

                case LslParser.BlockStatementContext c:
                    return Rule(c, FuncBlock(c.funcBlock()));

                default:
                    throw new InvalidOperationException("Unknown statement " + content.GetType().Name);
            }
        }

        /// <summary>^(EXPR ^(op ID)) or ^(EXPR ^(op ^(SUBSCRIPT ID $subscript))).</summary>
        private LSLAst IncDecStatement(ParserRuleContext c, int type, string text, IToken subscript)
        {
            LSLAst id = Node(Terminal(c, LslParser.ID, 0));
            LSLAst operand = subscript == null ? id : Tree(Imaginary(LslTokens.SUBSCRIPT, "SUBSCRIPT"), id, Node(subscript));
            return Tree(Imaginary(LslTokens.EXPR, "EXPR"), Tree(Imaginary(type, text), operand));
        }

        private LSLAst Lhs(LslParser.LhsContext c) =>
            Rule(c, Tree(Imaginary(LslTokens.EXPR, c.ID().Symbol), Node(c.ID())));

        private LSLAst FuncCall(LslParser.FuncCallContext c)
        {
            LSLAst arguments = CallParamList(c.callParamList());
            return Rule(c, Tree(Imaginary(LslTokens.METHOD_CALL, c.ID().Symbol), Node(c.ID()), arguments));
        }

        private LSLAst EventDef(LslParser.EventDefContext c)
        {
            LSLAst parameters = c.paramList() == null ? null : ParamList(c.paramList());
            LSLAst block = FuncBlock(c.funcBlock());
            return Rule(c, Tree(Imaginary(LslTokens.EVENT_DEF, "EVENT_DEF"), Node(c.ID()), parameters, block));
        }

        private LSLAst ParamList(LslParser.ParamListContext c)
        {
            var parameters = new List<LSLAst>();
            foreach (LslParser.ParamDeclContext parameter in c.paramDecl())
            {
                parameters.Add(ParamDecl(parameter));
            }
            return Rule(c, parameters.ToArray());
        }

        private LSLAst ParamDecl(LslParser.ParamDeclContext c) =>
            Rule(c, Tree(Imaginary(LslTokens.PARAM_DECL, "PARAM_DECL"), Node(c.TYPE()), Node(c.ID())));

        private LSLAst VarDecl(LslParser.VarDeclContext c)
        {
            LSLAst value = c.expression() == null ? null : Expression(c.expression());
            return Rule(c, Tree(Imaginary(LslTokens.VAR_DECL, c.TYPE().Symbol), Node(c.TYPE()), Node(c.ID()), value));
        }

        private LSLAst CallParamList(LslParser.CallParamListContext c) => ExpressionList(c, c.expr());

        private LSLAst ListContents(LslParser.ListContentsContext c) => ExpressionList(c, c.expr());

        /// <summary>expr (',' expr)* -> ^(ELIST expr+) | -> ELIST</summary>
        private LSLAst ExpressionList(ParserRuleContext c, LslParser.ExprContext[] expressions)
        {
            if (expressions.Length == 0) return Rule(c, Imaginary(LslTokens.ELIST, "ELIST"));

            var trees = new LSLAst[expressions.Length];
            for (int i = 0; i < expressions.Length; i++)
            {
                trees[i] = Expr(expressions[i]);
            }
            return Rule(c, Tree(Imaginary(LslTokens.ELIST, "ELIST"), trees));
        }

        private LSLAst Expression(LslParser.ExpressionContext c)
        {
            LslParser.ExprContext expr = c.expr();
            return Rule(c, Tree(Imaginary(LslTokens.EXPR, expr.Start), Expr(expr)));
        }

        private LSLAst Expr(LslParser.ExprContext c) => Rule(c, Operand(c.assignmentExpression()));

        /// <summary>
        /// One level of the binary expression chain: <c>a (op^ b)*</c>, every operator becoming the root
        /// over what came before it. Operator tokens are terminals, or a relationalOp wrapping one.
        /// </summary>
        private LSLAst Binary(ParserRuleContext c)
        {
            LSLAst root = Nil();
            foreach (IParseTree child in c.children)
            {
                switch (child)
                {
                    case ITerminalNode op:
                        root = BecomeRoot(Node(op), root);
                        break;
                    case LslParser.RelationalOpContext op:
                        root = BecomeRoot(Node(op.Start), root);
                        break;
                    case ParserRuleContext operand:
                        root.AddChild(Operand(operand));
                        break;
                }
            }
            return Finish(c, root);
        }

        private LSLAst Operand(ParserRuleContext c)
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

        private LSLAst UnaryExpression(LslParser.UnaryExpressionContext c)
        {
            if (c.op == null) return Rule(c, TypeCastExpression(c.typeCastExpression()));

            int type = c.op.Type == LslParser.MINUS ? LslTokens.UNARY_MINUS
                : c.op.Text == "!" ? LslTokens.UNARY_BOOL_NOT
                : LslTokens.UNARY_BIT_NOT;
            return Rule(c, Tree(Imaginary(type, c.op), UnaryExpression(c.unaryExpression())));
        }

        private LSLAst TypeCastExpression(LslParser.TypeCastExpressionContext c)
        {
            if (c.preIncDecExpression() != null) return Rule(c, PreIncDecExpression(c.preIncDecExpression()));

            LSLAst operand = UnaryExpression(c.unaryExpression());
            return Rule(c, Tree(Imaginary(LslTokens.TYPE_CAST, "TYPE_CAST"), Node(c.TYPE()), operand));
        }

        private LSLAst PreIncDecExpression(LslParser.PreIncDecExpressionContext c)
        {
            LSLAst operand = PostfixExpression(c.postfixExpression());
            if (c.op == null) return Rule(c, operand);

            int type = c.op.Text == "++" ? LslTokens.PRE_INCREMENT : LslTokens.PRE_DECREMENT;
            return Rule(c, Tree(Imaginary(type, c.op), operand));
        }

        private LSLAst PostfixExpression(LslParser.PostfixExpressionContext c)
        {
            LSLAst root = Nil();
            root.AddChild(Primary(c.primary()));
            foreach (LslParser.PostfixOperationContext operation in c.postfixOperation())
            {
                LslToken r = T(operation.Start);
                root = BecomeRoot(new LSLAst(r), root);
                switch (r.Text)
                {
                    case "(":
                        root.AddChild(CallParamList(operation.callParamList()));
                        r.Type = LslTokens.METHOD_CALL;
                        break;
                    case "++":
                        r.Type = LslTokens.POST_INCREMENT;
                        break;
                    case "--":
                        r.Type = LslTokens.POST_DECREMENT;
                        break;
                    default:
                        root.AddChild(Node(operation.ID()));
                        r.Type = LslTokens.SUBSCRIPT;
                        break;
                }
            }
            return Finish(c, root);
        }

        private LSLAst Primary(LslParser.PrimaryContext c)
        {
            if (c.vecLiteral() != null) return Rule(c, VecLiteral(c.vecLiteral()));
            if (c.listLiteral() != null) return Rule(c, ListLiteral(c.listLiteral()));
            if (c.rotLiteral() != null) return Rule(c, RotLiteral(c.rotLiteral()));
            if (c.expression() != null) return Rule(c, Expression(c.expression()));
            return Rule(c, Node(c.Start));
        }

        private LSLAst VecLiteral(LslParser.VecLiteralContext c)
        {
            LslParser.ExprContext[] e = c.expr();
            return Rule(c, Tree(Imaginary(LslTokens.VECTOR_LITERAL, c.Start), Expr(e[0]), Expr(e[1]), Expr(e[2])));
        }

        private LSLAst RotLiteral(LslParser.RotLiteralContext c)
        {
            LslParser.ExprContext[] e = c.expr();
            return Rule(c, Tree(Imaginary(LslTokens.ROTATION_LITERAL, c.Start), Expr(e[0]), Expr(e[1]), Expr(e[2]), Expr(e[3])));
        }

        private LSLAst ListLiteral(LslParser.ListLiteralContext c)
        {
            LSLAst contents = ListContents(c.listContents());
            return Rule(c, Tree(Imaginary(LslTokens.LIST_LITERAL, c.Start), contents));
        }
    }
}
