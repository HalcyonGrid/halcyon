using System;
using System.Collections.Generic;

namespace Halcyon.Phlox.Compiler.Passes
{
    /// <summary>
    /// Types every expression and runs the semantic checks: the port of the Types.g filter
    /// grammar (brief 22). It keeps Types.g's behaviour exactly, including what users see:
    /// <list type="bullet">
    /// <item>Each node, on the way up, is tried against one pattern chosen by its type. A
    /// pattern that does not match the node's shape fails silently, and any checks it already
    /// ran stay run (ANTLR 3 returned as soon as a match failed; nothing undid the actions).</item>
    /// <item>A call on anything but a function name is reported here (it used to fail only in
    /// the generator).</item>
    /// <item>Patterns re-walk their operands: an EXPR node is typed when it is reached, and
    /// again by an enclosing EXPR, assignment statement or return. A type error inside a
    /// nested expression is therefore reported once per enclosing pattern, as it always was.</item>
    /// </list>
    /// </summary>
    internal sealed class TypePass
    {
        private static readonly int Plus = Literal("'+'"), Times = Literal("'*'"), Divide = Literal("'/'"), Modulo = Literal("'%'");
        private static readonly int ShiftLeft = Literal("'<<'"), ShiftRight = Literal("'>>'");
        private static readonly int And = Literal("'&&'"), Or = Literal("'||'");
        private static readonly int LessOrEqual = Literal("'<='"), GreaterOrEqual = Literal("'>='");
        private static readonly int BitOr = Literal("'|'"), BitAnd = Literal("'&'"), BitXor = Literal("'^'");
        private static readonly int Equal = Literal("'=='"), NotEqual = Literal("'!='");
        private static readonly HashSet<int> AssignOps = new HashSet<int>
        {
            LSLParser.ASSIGN_EQ, Literal("'+='"), Literal("'-='"), Literal("'*='"), Literal("'/='"),
            Literal("'%='"), Literal("'<<='"), Literal("'>>='"),
        };

        private readonly SymbolTable _symtab;

        public TypePass(SymbolTable symtab) => _symtab = symtab;

        private static int Literal(string name)
        {
            int type = Array.IndexOf(LSLParser.tokenNames, name);
            if (type < 0) throw new InvalidOperationException("No token " + name + " in LSL.g");
            return type;
        }

        public void Run(LSLAst root) => TreeWalk.DownUp(root, t => { }, Bottomup);

        /// <summary>A pattern that did not match: Types.g's state.failed.</summary>
        private sealed class NoMatch : Exception
        {
        }

        private static void Fail() => throw new NoMatch();

        /// <summary>The node has exactly this many children, as a tree pattern ^(X a b) required.</summary>
        private static void Children(LSLAst t, int count)
        {
            if (t.ChildCount != count) Fail();
        }

        private static LSLAst Expect(LSLAst t, int type)
        {
            if (t == null || t.Type != type) Fail();
            return t;
        }

        private void Bottomup(LSLAst t)
        {
            try
            {
                switch (t.Type)
                {
                    case LSLParser.EXPR:
                        ExprRoot(t);
                        break;

                    case LSLParser.VAR_DECL:
                    {
                        // ^(VAR_DECL . ID (init=.)?)
                        if (t.ChildCount < 2 || t.ChildCount > 3) Fail();
                        LSLAst id = Expect(t.Child(1), LSLParser.ID);
                        LSLAst init = t.ChildCount == 3 ? t.Child(2) : null;
                        if (init != null && init.evalType != null)
                        {
                            _symtab.DeclInit(id, init);
                        }
                        break;
                    }

                    case LSLParser.RETURN_STMT:
                    {
                        // ^(RETURN_STMT expr?)
                        if (t.ChildCount > 1) Fail();
                        LSLAst value = null;
                        if (t.ChildCount == 1)
                        {
                            value = t.Child(0);
                            Expr(value);
                        }
                        _symtab.CheckReturn(t, value);
                        break;
                    }

                    case LSLParser.STATE_CHG:
                        // ^(STATE_CHG ID?)
                        if (t.ChildCount > 1) Fail();
                        _symtab.CheckStateChange(t, t.ChildCount == 1 ? Expect(t.Child(0), LSLParser.ID) : null);
                        break;

                    case LSLParser.JUMP_STMT:
                        Children(t, 1);
                        _symtab.CheckJump(t, Expect(t.Child(0), LSLParser.ID));
                        break;

                    default:
                        if (AssignOps.Contains(t.Type) && t.ChildCount > 0)
                        {
                            // Types.g chose by the first child: an EXPR (rootAssign) or a SUBSCRIPT
                            // (rootSubAssign); either applies only to a statement, not inside an EXPR.
                            LSLAst first = t.Child(0);
                            if (first.Type == LSLParser.EXPR) RootAssign(t);
                            else if (first.Type == LSLParser.SUBSCRIPT) RootSubAssign(t);
                        }
                        // IF/WHILE/DO/FOR (logicalStmts) have no checks left; anything else matches nothing.
                        break;
                }
            }
            catch (NoMatch)
            {
            }
        }

        /// <summary>{!t.HasAncestor(EXPR)}? ^(assignOp lhs=exprRoot rhs=exprRoot)</summary>
        private void RootAssign(LSLAst t)
        {
            if (t.HasAncestor(LSLParser.EXPR)) Fail();
            Children(t, 2);
            LSLAst lhs = t.Child(0);
            ExprRoot(lhs);
            LSLAst rhs = Expect(t.Child(1), LSLParser.EXPR);
            ExprRoot(rhs);
            t.evalType = _symtab.Assign(t.Token.Text, lhs, rhs);
        }

        /// <summary>{!t.HasAncestor(EXPR)}? ^(assignOp ^(lhs=SUBSCRIPT .*) rhs=exprRoot)</summary>
        private void RootSubAssign(LSLAst t)
        {
            if (t.HasAncestor(LSLParser.EXPR)) Fail();
            Children(t, 2);
            LSLAst lhs = t.Child(0);
            LSLAst rhs = Expect(t.Child(1), LSLParser.EXPR);
            ExprRoot(rhs);
            lhs.evalType = SymbolTable.FLOAT;
            t.evalType = _symtab.Assign(t.Token.Text, lhs, rhs);
        }

        /// <summary>^(EXPR expr)</summary>
        private void ExprRoot(LSLAst t)
        {
            Expect(t, LSLParser.EXPR);
            Children(t, 1);
            t.evalType = Expr(t.Child(0));
        }

        /// <summary>Types.g's expr rule: the type of the expression, also stored on its node.</summary>
        private ISymbolType Expr(LSLAst t)
        {
            ISymbolType type = null;
            int tt = t.Type;

            if (tt == LSLParser.INTEGER_LITERAL)
            {
                type = SymbolTable.INT;
            }
            else if (tt == LSLParser.FLOAT_LITERAL)
            {
                type = SymbolTable.FLOAT;
            }
            else if (tt == LSLParser.VECTOR_LITERAL)
            {
                Children(t, 3);
                Expr(t.Child(0));
                Expr(t.Child(1));
                Expr(t.Child(2));
                _symtab.CheckVectorLiteral(t.Child(0), t.Child(1), t.Child(2));
                type = SymbolTable.VECTOR;
            }
            else if (tt == LSLParser.ROTATION_LITERAL)
            {
                Children(t, 4);
                Expr(t.Child(0));
                Expr(t.Child(1));
                Expr(t.Child(2));
                Expr(t.Child(3));
                _symtab.CheckRotationLiteral(t.Child(0), t.Child(1), t.Child(2), t.Child(3));
                type = SymbolTable.ROTATION;
            }
            else if (tt == LSLParser.LIST_LITERAL)
            {
                // ^(LIST_LITERAL ^(ELIST expr*))
                Children(t, 1);
                List<LSLAst> args = ExpressionList(Expect(t.Child(0), LSLParser.ELIST));
                type = _symtab.CheckListLiteral(t, args);
                t.evalType = type;
            }
            else if (tt == LSLParser.STRING_LITERAL)
            {
                type = SymbolTable.STRING;
            }
            else if (tt == LSLParser.ID)
            {
                VariableSymbol s = (VariableSymbol)_symtab.EnsureResolve(t, t.scope, t.Text);
                if (s != null)
                {
                    t.symbol = s;
                    type = s.Type;
                }
            }
            else if (tt == LSLParser.TYPE_CAST)
            {
                // ^(TYPE_CAST TYPE expr)
                Children(t, 2);
                LSLAst typeNode = Expect(t.Child(0), LSLParser.TYPE);
                Expr(t.Child(1));
                type = _symtab.TypeCast(t.Child(1), typeNode);
                t.evalType = type;
            }
            else if (IsBinary(tt))
            {
                Children(t, 2);
                LSLAst lhs = t.Child(0);
                LSLAst rhs = t.Child(1);
                Expr(lhs);
                Expr(rhs);
                if (tt == Plus || tt == LSLParser.MINUS || tt == Times || tt == Divide || tt == Modulo || tt == ShiftLeft || tt == ShiftRight)
                    type = _symtab.Bop(t, lhs, rhs);
                else if (tt == And || tt == Or)
                    type = _symtab.LogBop(lhs, rhs);
                else if (tt == LSLParser.LT || tt == LSLParser.GT || tt == LessOrEqual || tt == GreaterOrEqual)
                    type = _symtab.RelOp(lhs, rhs);
                else if (tt == BitOr || tt == BitAnd || tt == BitXor)
                    type = _symtab.BitOp(lhs, rhs);
                else if (tt == Equal || tt == NotEqual)
                    type = _symtab.EqOp(lhs, rhs);
                else
                    type = _symtab.Assign(t.Token.Text, lhs, rhs);
                t.evalType = type;
            }
            else if (tt == LSLParser.METHOD_CALL)
            {
                // ^(METHOD_CALL ID ^(ELIST expr*))
                Children(t, 2);
                LSLAst callee = t.Child(0);
                if (callee.Type != LSLParser.ID)
                {
                    // The grammar lets any primary be called ("x"(1), llGetTime()(1)). Types.g
                    // matched nothing and Gen.g failed with tree-parser noise; say what is wrong
                    // (a defect fixed in brief 22).
                    // The callee's source runs from its first token (its span's start when that is
                    // earlier, as for a parenthesised one; a call inside has no span of its own) to the
                    // token before this call's '('.
                    int start = FirstToken(callee).Token.TokenIndex;
                    if (callee.TokenStartIndex >= 0 && callee.TokenStartIndex < start) start = callee.TokenStartIndex;
                    Antlr.Runtime.IToken at = _symtab.TokenAt(start);
                    _symtab.StatusListener.Error("line " + at.Line + ":" + at.CharPositionInLine +
                        " Only a function can be called, not " + _symtab.TextOf(start, t.Token.TokenIndex - 1).Trim());
                    Fail();
                }
                LSLAst id = callee;
                List<LSLAst> args = ExpressionList(Expect(t.Child(1), LSLParser.ELIST));
                type = _symtab.MethodCall(id, args);
                t.evalType = type;
            }
            else if (IsUnary(tt))
            {
                Children(t, 1);
                LSLAst a = t.Child(0);
                Expr(a);
                switch (tt)
                {
                    case LSLParser.UNARY_MINUS: type = _symtab.Uminus(a); break;
                    case LSLParser.UNARY_BOOL_NOT: type = _symtab.UBoolNot(a); break;
                    case LSLParser.PRE_INCREMENT: type = _symtab.PreInc(a); break;
                    case LSLParser.PRE_DECREMENT: type = _symtab.PreDec(a); break;
                    case LSLParser.UNARY_BIT_NOT: type = _symtab.UBitNot(a); break;
                    case LSLParser.POST_INCREMENT: type = _symtab.PostInc(a); break;
                    default: type = _symtab.PostDec(a); break;
                }
                t.evalType = type;
            }
            else if (tt == LSLParser.SUBSCRIPT)
            {
                // ^(SUBSCRIPT id=expr subs=ID)
                Children(t, 2);
                LSLAst variable = t.Child(0);
                Expr(variable);
                type = _symtab.SubScript(variable, Expect(t.Child(1), LSLParser.ID));
                t.evalType = type;
            }
            else if (tt == LSLParser.EXPR)
            {
                // ^(EXPR e=expr): a parenthesised expression
                Children(t, 1);
                type = Expr(t.Child(0));
            }
            else
            {
                Fail();
            }

            t.evalType = type;
            return type;
        }

        /// <summary>The node, in a subtree, whose token comes first in the source.</summary>
        private static LSLAst FirstToken(LSLAst t)
        {
            LSLAst first = t;
            for (int i = 0; i < t.ChildCount; i++)
            {
                LSLAst candidate = FirstToken(t.Child(i));
                if (candidate.Token.TokenIndex >= 0 && (first.Token.TokenIndex < 0 || candidate.Token.TokenIndex < first.Token.TokenIndex))
                {
                    first = candidate;
                }
            }
            return first;
        }

        /// <summary>^(ELIST expr*), the expressions' nodes in order.</summary>
        private List<LSLAst> ExpressionList(LSLAst elist)
        {
            var args = new List<LSLAst>();
            for (int i = 0; i < elist.ChildCount; i++)
            {
                LSLAst arg = elist.Child(i);
                Expr(arg);
                args.Add(arg);
            }
            return args;
        }

        private static bool IsBinary(int type) =>
            type == Plus || type == LSLParser.MINUS || type == Times || type == Divide || type == Modulo ||
            type == ShiftLeft || type == ShiftRight || type == And || type == Or ||
            type == LSLParser.LT || type == LSLParser.GT || type == LessOrEqual || type == GreaterOrEqual ||
            type == BitOr || type == BitAnd || type == BitXor || type == Equal || type == NotEqual ||
            AssignOps.Contains(type);

        private static bool IsUnary(int type) =>
            type == LSLParser.UNARY_MINUS || type == LSLParser.UNARY_BOOL_NOT || type == LSLParser.PRE_INCREMENT ||
            type == LSLParser.PRE_DECREMENT || type == LSLParser.UNARY_BIT_NOT || type == LSLParser.POST_INCREMENT ||
            type == LSLParser.POST_DECREMENT;
    }
}
