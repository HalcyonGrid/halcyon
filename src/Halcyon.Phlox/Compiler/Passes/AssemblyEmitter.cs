using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

using Halcyon.Phlox.ByteCompiler;

namespace Halcyon.Phlox.Compiler.Passes
{
    /// <summary>
    /// Writes the bytecode assembly for a checked script: the port of the Gen.g tree grammar and
    /// its ByteCode.stg templates (brief 22). Each method is a Gen.g rule; the instructions are
    /// the templates', line for line. What Gen.g's output depended on is kept:
    /// <list type="bullet">
    /// <item>Globals, then <c>halt</c>, then functions, then states, whatever their order in the source.</item>
    /// <item>Labels are numbered when a construct is finished, after everything nested in it.</item>
    /// <item>A promotion to float (set by the type pass) is applied once, by the innermost
    /// expression rule that reaches the node, and then cleared.</item>
    /// <item>A void call used as a value is reported in Gen.g's words, as Info messages.</item>
    /// </list>
    /// Empty lines are not written; the assembler never needed them.
    /// </summary>
    internal sealed class AssemblyEmitter
    {
        private static readonly int Plus = Literal("'+'"), Times = Literal("'*'"), Divide = Literal("'/'"), Modulo = Literal("'%'");
        private static readonly int ShiftLeft = Literal("'<<'"), ShiftRight = Literal("'>>'");
        private static readonly int And = Literal("'&&'"), Or = Literal("'||'");
        private static readonly int LessOrEqual = Literal("'<='"), GreaterOrEqual = Literal("'>='");
        private static readonly int BitOr = Literal("'|'"), BitAnd = Literal("'&'"), BitXor = Literal("'^'");
        private static readonly int Equal = Literal("'=='"), NotEqual = Literal("'!='");
        private static readonly int AddAssign = Literal("'+='"), SubAssign = Literal("'-='"), MulAssign = Literal("'*='"),
            DivAssign = Literal("'/='"), ModAssign = Literal("'%='"), ShlAssign = Literal("'<<='"), ShrAssign = Literal("'>>='");

        /// <summary>ByteCode.stg's two-operand templates: L and R are the operands, anything else an instruction.</summary>
        private static readonly Dictionary<string, string[]> BinaryTemplates = new Dictionary<string, string[]>
        {
            ["iimul"] = new[] { "L", "R", "imul" }, ["ffmul"] = new[] { "L", "R", "fmul" },
            ["ifmul"] = new[] { "L", "fcast", "R", "fmul" }, ["fimul"] = new[] { "L", "R", "fcast", "fmul" },
            ["ivmul"] = new[] { "R", "L", "vimul" }, ["vimul"] = new[] { "L", "R", "vimul" },
            ["fvmul"] = new[] { "R", "L", "vfmul" }, ["vfmul"] = new[] { "L", "R", "vfmul" },
            ["vvmul"] = new[] { "L", "R", "vmul" }, ["vrmul"] = new[] { "L", "R", "vrmul" }, ["rrmul"] = new[] { "L", "R", "rmul" },
            ["iidiv"] = new[] { "L", "R", "idiv" }, ["ifdiv"] = new[] { "L", "fcast", "R", "fdiv" },
            ["ffdiv"] = new[] { "L", "R", "fdiv" }, ["fidiv"] = new[] { "L", "R", "fcast", "fdiv" },
            ["vidiv"] = new[] { "L", "R", "vidiv" }, ["vfdiv"] = new[] { "L", "R", "vfdiv" },
            ["vrdiv"] = new[] { "L", "R", "vrdiv" }, ["rrdiv"] = new[] { "L", "R", "rdiv" },
            ["imod"] = new[] { "L", "R", "imod" }, ["vcross"] = new[] { "L", "R", "vcross" },
            ["iiadd"] = new[] { "L", "R", "iadd" }, ["ifadd"] = new[] { "L", "fcast", "R", "fadd" },
            ["fiadd"] = new[] { "L", "R", "fcast", "fadd" }, ["ffadd"] = new[] { "L", "R", "fadd" },
            ["lprep"] = new[] { "L", "R", "list.prepend" }, ["lapp"] = new[] { "L", "R", "list.append" },
            ["vvadd"] = new[] { "L", "R", "vadd" }, ["rradd"] = new[] { "L", "R", "radd" }, ["ssadd"] = new[] { "L", "R", "sconcat" },
            ["iisub"] = new[] { "L", "R", "isub" }, ["ifsub"] = new[] { "L", "fcast", "R", "fsub" },
            ["fisub"] = new[] { "L", "R", "fcast", "fsub" }, ["ffsub"] = new[] { "L", "R", "fsub" },
            ["vvsub"] = new[] { "L", "R", "vsub" }, ["rrsub"] = new[] { "L", "R", "rsub" },
            ["ilt"] = new[] { "L", "R", "ilt" }, ["flt"] = new[] { "L", "R", "flt" },
            ["igt"] = new[] { "L", "R", "igt" }, ["fgt"] = new[] { "L", "R", "fgt" },
            ["ilte"] = new[] { "L", "R", "ilte" }, ["flte"] = new[] { "L", "R", "flte" },
            ["igte"] = new[] { "L", "R", "igte" }, ["fgte"] = new[] { "L", "R", "fgte" },
            ["ieq"] = new[] { "L", "R", "ieq" }, ["feq"] = new[] { "L", "R", "feq" }, ["veq"] = new[] { "L", "R", "veq" },
            ["req"] = new[] { "L", "R", "req" }, ["leq"] = new[] { "L", "R", "leq" }, ["seq"] = new[] { "L", "R", "seq" },
            ["ineq"] = new[] { "L", "R", "ineq" }, ["fneq"] = new[] { "L", "R", "fneq" }, ["vneq"] = new[] { "L", "R", "vneq" },
            ["rneq"] = new[] { "L", "R", "rneq" }, ["lneq"] = new[] { "L", "R", "lneq" }, ["sneq"] = new[] { "L", "R", "sneq" },
        };

        /// <summary>ByteCode.stg's compound assignments (xxxa): the operation, and the cast of the right operand if any.</summary>
        private static readonly Dictionary<string, (string Op, string Cast)> CompoundTemplates = new Dictionary<string, (string, string)>
        {
            ["iiaa"] = ("iadd", null), ["fiaa"] = ("fadd", "fcast"), ["ffaa"] = ("fadd", null), ["vvaa"] = ("vadd", null),
            ["rraa"] = ("radd", null), ["laa"] = ("list.append", null), ["ssaa"] = ("sconcat", null),
            ["iisa"] = ("isub", null), ["fisa"] = ("fsub", "fcast"), ["vvsa"] = ("vsub", null), ["rrsa"] = ("rsub", null), ["ffsa"] = ("fsub", null),
            ["iima"] = ("imul", null), ["fima"] = ("fmul", "fcast"), ["ffma"] = ("fmul", null), ["vima"] = ("vimul", null),
            ["vfma"] = ("vfmul", null), ["vvma"] = ("vmul", null), ["vrma"] = ("vrmul", null), ["rrma"] = ("rmul", null),
            ["iida"] = ("idiv", null), ["fida"] = ("fdiv", "fcast"), ["ffda"] = ("fdiv", null), ["vida"] = ("vidiv", null),
            ["vfda"] = ("vfdiv", null), ["vrda"] = ("vrdiv", null), ["rrda"] = ("rdiv", null),
            ["iimodassign"] = ("imod", null), ["vvmodassign"] = ("vcross", null),
            ["iilsa"] = ("ilsh", null), ["iirsa"] = ("irsh", null),
        };

        private readonly SymbolTable _symtab;
        private readonly TextWriter _trace;
        private int _labelId;

        /// <summary>
        /// Where Gen.g placed its "after line" while inside a block that is the body of an if,
        /// else or loop: the last positioned node before that block, until the first error in it.
        /// Gen.g parsed such a block speculatively first (to choose between its two statement
        /// rules), and ANTLR 3's tree-node position tracking stayed behind until error recovery
        /// moved it. Fitted to, and checked against, every void-call golden.
        /// </summary>
        private LSLAst _stalePosition;

        public AssemblyEmitter(SymbolTable symtab, TextWriter trace)
        {
            _symtab = symtab;
            _trace = trace;
        }

        /// <summary>How many errors were reported; the script must not be assembled if any.</summary>
        public int ErrorCount { get; private set; }

        private static int Literal(string name)
        {
            int type = Array.IndexOf(LslTokens.Names, name);
            if (type < 0) throw new InvalidOperationException("No token " + name + " in LSL.g");
            return type;
        }

        private static string I(int value) => value.ToString(CultureInfo.InvariantCulture);

        private static string FormatFloat(string floatLiteral) =>
            float.Parse(floatLiteral, CultureInfo.InvariantCulture).ToString("0.0##############", CultureInfo.InvariantCulture);

        private static VariableSymbol Variable(LSLAst id) => (VariableSymbol)id.symbol;

        // ---- script structure

        /// <summary>script: the whole program, as file() laid it out.</summary>
        public string Script(LSLAst root)
        {
            var globals = new List<string>();
            var functions = new List<string>();
            var states = new List<string>();
            for (int i = 0; i < root.ChildCount; i++)
            {
                LSLAst child = root.Child(i);
                switch (child.Type)
                {
                    case LslTokens.VAR_DECL: GlobalInit(child, globals); break;
                    case LslTokens.METHOD_DEF: Function(child, functions); break;
                    case LslTokens.STATE_DEF: State(child, states); break;
                }
            }

            var lines = new List<string> { ".globals " + I(_symtab.NumGlobals) };
            foreach (StateSymbol state in _symtab.States)
            {
                lines.Add(".statedef " + state.RawName);
            }
            lines.AddRange(globals);
            lines.Add("halt");
            lines.AddRange(functions);
            lines.AddRange(states);
            // StringTemplate's writer dropped every '\r', so a string literal written across a CRLF
            // line break holds a bare '\n' in the compiled script. Kept.
            return (string.Join("\n", lines) + "\n").Replace("\r", "");
        }

        private void GlobalInit(LSLAst t, List<string> output)
        {
            LSLAst id = t.Child(1);
            if (t.ChildCount == 3)
            {
                output.AddRange(Expression(t.Child(2)));
                output.Add("gstore " + I(Variable(id).ScopeIndex));
            }
            else
            {
                output.Add(Init(id) + ".g " + I(Variable(id).ScopeIndex));
            }
        }

        /// <summary>TemplateMapping.Init gives iinit, finit, ...; the templates add .g or .l.</summary>
        private static string Init(LSLAst id) => TemplateMapping.Init[id.symbol.Type.TypeIndex];

        private void Function(LSLAst t, List<string> output)
        {
            MethodSymbol ms = (MethodSymbol)t.Child(t.Child(0).Type == LslTokens.TYPE ? 1 : 0).symbol;
            List<string> content = BlockContent(t.Child(t.ChildCount - 1));
            output.Add(".def " + ms.RawName + ": args=" + I(ms.Members.Count) + ", locals=" + I(ms.CurrentVariableIndex - ms.Members.Count));
            output.AddRange(content);
            output.Add("ret");
        }

        private void State(LSLAst t, List<string> output)
        {
            LSLAst block = t.Child(1);
            for (int i = 0; i < block.ChildCount; i++)
            {
                LSLAst evt = block.Child(i);
                EventSymbol es = (EventSymbol)evt.Child(0).symbol;
                List<string> content = BlockContent(evt.Child(evt.ChildCount - 1));
                output.Add(".evt " + es.FullEventName + ": args=" + I(es.Members.Count) + ", locals=" + I(es.CurrentVariableIndex - es.Members.Count));
                output.AddRange(content);
                output.Add("ret");
            }
        }

        /// <summary>The statements of a FUNC_BLOCK.</summary>
        private List<string> BlockContent(LSLAst block)
        {
            var lines = new List<string>();
            for (int i = 0; i < block.ChildCount; i++)
            {
                lines.AddRange(Statement(block.Child(i)));
            }
            return lines;
        }

        // ---- statements (funcBlockContent)

        private List<string> Statement(LSLAst t)
        {
            var c = new List<string>();
            switch (t.Type)
            {
                case LslTokens.SEMI:
                    break;

                case LslTokens.VAR_DECL:
                {
                    LSLAst id = t.Child(1);
                    if (t.ChildCount == 3)
                    {
                        c.AddRange(Expression(t.Child(2)));
                        c.Add("store " + I(Variable(id).ScopeIndex));
                    }
                    else
                    {
                        c.Add(Init(id) + ".l " + I(Variable(id).ScopeIndex));
                    }
                    break;
                }

                case LslTokens.RETURN_STMT:
                    if (t.ChildCount == 1) c.AddRange(Expression(t.Child(0)));
                    c.Add("ret");
                    break;

                case LslTokens.LABEL:
                    c.Add(((LabelSymbol)t.Child(0).symbol).DecoratedName + ":");
                    break;

                case LslTokens.JUMP_STMT:
                    c.Add("jmp " + ((LabelSymbol)t.Child(0).symbol).DecoratedName);
                    break;

                case LslTokens.FUNC_BLOCK:
                    c.AddRange(BlockContent(t));
                    break;

                case LslTokens.IF_STMT:
                {
                    LSLAst condition = t.Child(0);
                    List<string> evalexpr = Expression(condition);
                    List<string> stmt = Body(t.Child(1), LastPositioned(condition));
                    LSLAst elsePart = t.Child(2);
                    List<string> altstmt = elsePart.ChildCount == 1
                        ? Body(elsePart.Child(0), LastPositioned(t.Child(1)) ?? LastPositioned(condition))
                        : new List<string>();
                    string endlabel = "if_end_" + I(_labelId++);
                    string altlabel = "if_else_" + I(_labelId++);
                    c.AddRange(evalexpr);
                    if (condition.evalType != SymbolTable.INT) c.Add("booleval");
                    c.Add("brf " + altlabel);
                    c.AddRange(stmt);
                    c.Add("jmp " + endlabel);
                    c.Add(altlabel + ":");
                    c.AddRange(altstmt);
                    c.Add(endlabel + ":");
                    break;
                }

                case LslTokens.WHILE_STMT:
                {
                    LSLAst condition = t.Child(0);
                    List<string> evalexpr = Expression(condition);
                    List<string> stmt = Body(t.Child(1), LastPositioned(condition));
                    string start = "while_start_" + I(_labelId++);
                    string end = "while_out_" + I(_labelId++);
                    c.Add(start + ":");
                    c.AddRange(evalexpr);
                    if (condition.evalType != SymbolTable.INT) c.Add("booleval");
                    c.Add("brf " + end);
                    c.AddRange(stmt);
                    c.Add("jmp " + start);
                    c.Add(end + ":");
                    break;
                }

                case LslTokens.DO_WHILE_STMT:
                {
                    LSLAst condition = t.Child(0);
                    List<string> evalexpr = Expression(condition);
                    List<string> stmt = Body(t.Child(1), LastPositioned(condition));
                    string start = "do_while_start_" + I(_labelId++);
                    string end = "do_while_out_" + I(_labelId++);
                    c.Add(start + ":");
                    c.AddRange(stmt);
                    c.AddRange(evalexpr);
                    if (condition.evalType != SymbolTable.INT) c.Add("booleval");
                    c.Add("brf " + end);
                    c.Add("jmp " + start);
                    c.Add(end + ":");
                    break;
                }

                case LslTokens.FOR_STMT:
                {
                    // ^(FOR_STMT body (SEMI | init) (SEMI | cond) loop?): the body comes first in the tree
                    List<string> body = Body(t.Child(0), t);
                    LSLAst initNode = t.Child(1);
                    LSLAst condNode = t.Child(2);
                    List<string> init = initNode.Type == LslTokens.SEMI ? null : Expression(initNode);
                    List<string> cond = condNode.Type == LslTokens.SEMI ? null : Expression(condNode);
                    List<string> loop = t.ChildCount == 4 ? Expression(t.Child(3)) : null;
                    string start = "forloop_start_" + I(_labelId++);
                    string end = "forloop_out_" + I(_labelId++);
                    if (init != null)
                    {
                        c.AddRange(init);
                        c.Add("pop");
                    }
                    c.Add(start + ":");
                    if (cond != null)
                    {
                        c.AddRange(cond);
                        if (condNode.evalType != SymbolTable.INT) c.Add("booleval");
                        c.Add("brf " + end);
                    }
                    c.AddRange(body);
                    if (loop != null)
                    {
                        c.AddRange(loop);
                        c.Add("pop");
                    }
                    c.Add("jmp " + start);
                    c.Add(end + ":");
                    break;
                }

                case LslTokens.STATE_CHG:
                    c.Add(t.ChildCount == 1 ? "statechg @" + t.Child(0).Text : "statechg @default");
                    break;

                case LslTokens.EXPR:
                {
                    LSLAst e = t.Child(0);
                    switch (e.Type)
                    {
                        case LslTokens.METHOD_CALL:
                            c.AddRange(MethodCall(e, true, true));
                            break;
                        case LslTokens.PRE_INCREMENT:
                        case LslTokens.PRE_DECREMENT:
                            c.AddRange(PreIncDec(e));
                            c.Add("pop");
                            break;
                        case LslTokens.POST_INCREMENT:
                        case LslTokens.POST_DECREMENT:
                            c.AddRange(PostIncDec(e));
                            c.Add("pop");
                            break;
                        default:
                            throw new GenerationException("Unexpected expression statement " + e.Text);
                    }
                    break;
                }

                default:
                    // assignmentExpression[false]: an assignment statement
                    c.AddRange(Promote(t, Assignment(t, false)));
                    break;
            }
            return c;
        }

        /// <summary>The body of an if, else or loop (Gen.g's statement rule).</summary>
        private List<string> Body(LSLAst t, LSLAst positionBefore)
        {
            if (t.Type != LslTokens.FUNC_BLOCK) return Statement(t);

            LSLAst saved = _stalePosition;
            _stalePosition = positionBefore;
            try
            {
                return Statement(t);
            }
            finally
            {
                _stalePosition = saved;
            }
        }

        // ---- expressions

        /// <summary>DoPromotion: a pending promotion to float is applied once, then cleared.</summary>
        private static List<string> Promote(LSLAst t, List<string> code)
        {
            if (t.promoteToType != null)
            {
                if (t.promoteToType == SymbolTable.FLOAT)
                {
                    code.Add("fcast");
                    t.promoteToType = null;
                    return code;
                }
                // the only other promotion is key to string, and keys are strings already
            }
            return code;
        }

        /// <summary>expression: ^(EXPR expr).</summary>
        private List<string> Expression(LSLAst t) => Promote(t, Value(t.Child(0)));

        /// <summary>Any expression reached through Gen.g's expression rules (expr down to primary).</summary>
        private List<string> Value(LSLAst t)
        {
            int tt = t.Type;
            List<string> c;

            if (IsAssignment(tt)) c = Assignment(t, true);
            else if (tt == Or) c = Binary(t, "ilor");
            else if (tt == And) c = Binary(t, "iland");
            else if (tt == BitOr) c = Binary(t, "ibor");
            else if (tt == BitAnd) c = Binary(t, "iband");
            else if (tt == BitXor) c = Binary(t, "ibxor");
            else if (tt == Equal) c = Mapped(t, TemplateMapping.Equality);
            else if (tt == NotEqual) c = Mapped(t, TemplateMapping.Inequality);
            else if (tt == LslTokens.LT) c = Mapped(t, TemplateMapping.LTCompare);
            else if (tt == LslTokens.GT) c = Mapped(t, TemplateMapping.GTCompare);
            else if (tt == LessOrEqual) c = Mapped(t, TemplateMapping.LTECompare);
            else if (tt == GreaterOrEqual) c = Mapped(t, TemplateMapping.GTECompare);
            else if (tt == ShiftLeft) c = Binary(t, "ilsh");
            else if (tt == ShiftRight) c = Binary(t, "irsh");
            else if (tt == Plus) c = Mapped(t, TemplateMapping.Addition);
            else if (tt == LslTokens.MINUS) c = Mapped(t, TemplateMapping.Subtraction);
            else if (tt == Times) c = Mapped(t, TemplateMapping.Multiplication);
            else if (tt == Divide) c = Mapped(t, TemplateMapping.Division);
            else if (tt == Modulo) c = Mapped(t, TemplateMapping.Mod);
            else
            {
                switch (tt)
                {
                    case LslTokens.UNARY_MINUS: c = UnaryMinus(t); break;
                    case LslTokens.UNARY_BOOL_NOT: c = Unary(t, "ilnot"); break;
                    case LslTokens.UNARY_BIT_NOT: c = Unary(t, "ibunot"); break;
                    case LslTokens.TYPE_CAST: c = TypeCast(t); break;
                    case LslTokens.PRE_INCREMENT:
                    case LslTokens.PRE_DECREMENT: c = PreIncDec(t); break;
                    case LslTokens.POST_INCREMENT:
                    case LslTokens.POST_DECREMENT: c = PostIncDec(t); break;
                    case LslTokens.SUBSCRIPT: c = LoadSubscript(t); break;
                    case LslTokens.METHOD_CALL: c = MethodCall(t, false, false); break;
                    default: c = Primary(t); break;
                }
            }
            return Promote(t, c);
        }

        private bool IsAssignment(int type) =>
            type == LslTokens.ASSIGN_EQ || type == AddAssign || type == SubAssign || type == MulAssign ||
            type == DivAssign || type == ModAssign || type == ShlAssign || type == ShrAssign;

        private List<string> Binary(LSLAst t, string instruction)
        {
            var c = Value(t.Child(0));
            c.AddRange(Value(t.Child(1)));
            c.Add(instruction);
            return c;
        }

        /// <summary>An operator whose template TemplateMapping chooses from the operand types.</summary>
        private List<string> Mapped(LSLAst t, string[,] table)
        {
            LSLAst l = t.Child(0);
            LSLAst r = t.Child(1);
            List<string> lexpr = Value(l);
            List<string> rexpr = Value(r);
            string name = table[l.evalType.TypeIndex, r.evalType.TypeIndex];
            var c = new List<string>();
            // The type pass lets some pairs through that have no template (key < key, vector <
            // vector, list < list, ...). StringTemplate rendered a missing template as nothing, so
            // the operation and its operands were left out; kept as it was (a known defect).
            if (name == null) return c;
            foreach (string part in BinaryTemplates[name])
            {
                if (part == "L") c.AddRange(lexpr);
                else if (part == "R") c.AddRange(rexpr);
                else c.Add(part);
            }
            // A key put in front of or behind a list stays a key in it.
            if (name == "lprep" && l.evalType == SymbolTable.KEY) c.Add("list.key 0");
            else if (name == "lapp" && r.evalType == SymbolTable.KEY) c.Add("list.key -1");
            return c;
        }

        private List<string> Unary(LSLAst t, string instruction)
        {
            var c = Value(t.Child(0));
            c.Add(instruction);
            return c;
        }

        private List<string> UnaryMinus(LSLAst t)
        {
            LSLAst operand = t.Child(0);
            if (operand.Type == LslTokens.INTEGER_LITERAL) return new List<string> { "iconst -" + operand.Text };
            if (operand.Type == LslTokens.FLOAT_LITERAL) return new List<string> { "fconst -" + FormatFloat(operand.Text) };

            var c = Value(operand);
            if (operand.evalType == SymbolTable.INT) c.Add("ineg");
            else if (operand.evalType == SymbolTable.FLOAT) c.Add("fneg");
            else if (operand.evalType == SymbolTable.VECTOR) c.Add("vneg");
            else if (operand.evalType == SymbolTable.ROTATION) c.Add("rneg");
            else throw new GenerationException("Can not negate " + operand.evalType);
            return c;
        }

        private List<string> TypeCast(LSLAst t)
        {
            var c = Value(t.Child(1));
            ISymbolType to = t.evalType;
            if (to == SymbolTable.INT) c.Add("icast");
            else if (to == SymbolTable.FLOAT) c.Add("fcast");
            else if (to == SymbolTable.STRING || to == SymbolTable.KEY) c.Add("scast");
            else if (to == SymbolTable.VECTOR) c.Add("vcast");
            else if (to == SymbolTable.ROTATION) c.Add("rcast");
            else if (to == SymbolTable.LIST)
            {
                c.Add("lcast");
                if (t.Child(1).evalType == SymbolTable.KEY) c.Add("list.key 0");
            }
            else throw new GenerationException("Can not cast to " + to);
            return c;
        }

        private static string Scope(VariableSymbol v) => v.IsGlobal ? "g" : "l";

        private static string Sub(LSLAst sub) => I(CalcSubIndex(sub.Text));

        private static int CalcSubIndex(string subscript)
        {
            switch (subscript)
            {
                case "x": return 0;
                case "y": return 1;
                case "z": return 2;
                case "s": return 3;
                default: throw new Exception("Invalid subscript index");
            }
        }

        /// <summary>++ and -- before a variable or a vector/rotation component.</summary>
        private List<string> PreIncDec(LSLAst t)
        {
            string op = t.Type == LslTokens.PRE_INCREMENT ? "preinc" : "predec";
            LSLAst target = t.Child(0);
            if (target.Type == LslTokens.SUBSCRIPT)
            {
                VariableSymbol v = Variable(target.Child(0));
                return new List<string> { "f" + op + "." + Scope(v) + ".sub " + I(v.ScopeIndex) + "," + Sub(target.Child(1)) };
            }
            VariableSymbol s = Variable(target);
            string kind = target.evalType == SymbolTable.INT ? "i" : target.evalType == SymbolTable.FLOAT ? "f" : null;
            if (kind == null) throw new GenerationException("Can not increment " + target.Text);
            return new List<string> { kind + op + "." + Scope(s) + " " + I(s.ScopeIndex) };
        }

        /// <summary>++ and -- after a variable or a vector/rotation component.</summary>
        private List<string> PostIncDec(LSLAst t)
        {
            string op = t.Type == LslTokens.POST_INCREMENT ? "postinc" : "postdec";
            LSLAst target = t.Child(0);
            if (target.Type == LslTokens.SUBSCRIPT)
            {
                VariableSymbol v = Variable(target.Child(0));
                return new List<string> { "f" + op + "." + Scope(v) + ".sub " + I(v.ScopeIndex) + "," + Sub(target.Child(1)) };
            }
            VariableSymbol s = Variable(target);
            string kind = s.Type == SymbolTable.INT ? "i" : s.Type == SymbolTable.FLOAT ? "f" : null;
            if (kind == null) throw new GenerationException("Can not increment " + target.Text);
            return new List<string> { kind + op + "." + Scope(s) + " " + I(s.ScopeIndex) };
        }

        private List<string> LoadSubscript(LSLAst t)
        {
            VariableSymbol v = Variable(t.Child(0));
            return new List<string> { (v.IsGlobal ? "gload.sub " : "load.sub ") + I(v.ScopeIndex) + "," + Sub(t.Child(1)) };
        }

        /// <summary>
        /// methodCall[allowVoid, popResult]. A void call where a value is needed is Gen.g's
        /// failed predicate: its two messages, at the last node of the call that has a position.
        /// </summary>
        private List<string> MethodCall(LSLAst t, bool allowVoid, bool popResult)
        {
            LSLAst name = t.Child(0);
            LSLAst elist = t.Child(1);
            var c = new List<string>();
            for (int i = 0; i < elist.ChildCount; i++)
            {
                c.AddRange(Value(elist.Child(i)));
            }

            if (name.symbol.Type == SymbolTable.VOID && !allowVoid)
            {
                LSLAst at = _stalePosition ?? LastPositioned(t);
                _stalePosition = null;
                string header = "Gen.g: node from after line " + I(at.Token.Line) + ":" + I(at.Token.CharPositionInLine);
                _trace.WriteLine(header + " A function call with no return type can not be used as part of an expression");
                _trace.WriteLine(header + " rule methodCall failed predicate: {$name.symbol.Type != SymbolTable.VOID || allowVoid}?");
                ErrorCount++;
                return new List<string>();
            }

            MethodSymbol method = (MethodSymbol)name.symbol;
            c.Add((method.IsSyscall ? "syscall " : "call ") + method.Name);
            if (method.Type != SymbolTable.VOID && popResult) c.Add("pop");
            return c;
        }

        /// <summary>The last node, in tree order, that carries a source position (ANTLR 3's "after line").</summary>
        private static LSLAst LastPositioned(LSLAst t)
        {
            LSLAst last = t.Token != null && t.Token.Line > 0 ? t : null;
            for (int i = 0; i < t.ChildCount; i++)
            {
                LSLAst candidate = LastPositioned(t.Child(i));
                if (candidate != null) last = candidate;
            }
            return last;
        }

        private List<string> Primary(LSLAst t)
        {
            switch (t.Type)
            {
                case LslTokens.STRING_LITERAL:
                    return new List<string> { "sconst " + t.Text };
                case LslTokens.INTEGER_LITERAL:
                    return new List<string> { "iconst " + t.Text };
                case LslTokens.FLOAT_LITERAL:
                    return new List<string> { "fconst " + FormatFloat(t.Text) };
                case LslTokens.ID:
                    if (t.symbol is ConstantSymbol constant)
                    {
                        return new List<string> { SystemConstant(constant) };
                    }
                    return new List<string> { (Variable(t).IsGlobal ? "gload " : "load ") + I(Variable(t).ScopeIndex) };
                case LslTokens.VECTOR_LITERAL:
                    return Composite(t, "vconst", "buildvec");
                case LslTokens.ROTATION_LITERAL:
                    return Composite(t, "rconst", "buildrot");
                case LslTokens.LIST_LITERAL:
                {
                    LSLAst elist = t.Child(0);
                    var c = new List<string>();
                    for (int i = 0; i < elist.ChildCount; i++)
                    {
                        c.AddRange(Value(elist.Child(i)));
                    }
                    c.Add("buildlist " + I(elist.ChildCount));
                    // An entry whose type is key is marked as one (an entry never becomes a key because of what its text looks like).
                    for (int i = 0; i < elist.ChildCount; i++)
                    {
                        if (elist.Child(i).evalType == SymbolTable.KEY) c.Add("list.key " + I(i));
                    }
                    return c;
                }
                case LslTokens.EXPR:
                    return Expression(t);
                default:
                    throw new GenerationException("Unexpected expression " + t.Text);
            }
        }

        /// <summary>sysconstload: the constant's template with its value.</summary>
        private static string SystemConstant(ConstantSymbol constant)
        {
            switch (constant.TemplateName)
            {
                case "iconst": return "iconst " + constant.ConstValue;
                case "fconst": return "fconst " + constant.ConstValue;
                case "syssconst": return "sconst \"" + constant.ConstValue + "\"";
                case "sysvconst": return "vconst " + constant.ConstValue;
                case "sysrconst": return "rconst " + constant.ConstValue;
                default: throw new GenerationException("No template " + constant.TemplateName + " for constant " + constant.Name);
            }
        }

        /// <summary>A vector or rotation literal: a constant if every component is a float literal, else built at run time.</summary>
        private List<string> Composite(LSLAst t, string constant, string build)
        {
            bool allFloats = true;
            for (int i = 0; i < t.ChildCount; i++)
            {
                if (t.Child(i).Type != LslTokens.FLOAT_LITERAL) allFloats = false;
            }

            if (allFloats)
            {
                var parts = new string[t.ChildCount];
                for (int i = 0; i < parts.Length; i++)
                {
                    parts[i] = FormatFloat(t.Child(i).Text);
                }
                return new List<string> { constant + " <" + string.Join(",", parts) + ">" };
            }

            var c = new List<string>();
            for (int i = 0; i < t.ChildCount; i++)
            {
                c.AddRange(Value(t.Child(i)));
            }
            c.Add(build);
            return c;
        }

        // ---- assignments

        /// <summary>assign, subassign and the compound assignments (subassignop over xxxa).</summary>
        private List<string> Assignment(LSLAst t, bool pushfinal)
        {
            LSLAst target = t.Child(0);
            LSLAst value = t.Child(1);
            List<string> expr = Value(value);

            if (target.Type == LslTokens.SUBSCRIPT)
            {
                // ^(op ^(SUBSCRIPT (var | ^(EXPR var)) sub) value)
                LSLAst varNode = target.Child(0).Type == LslTokens.EXPR ? target.Child(0).Child(0) : target.Child(0);
                VariableSymbol v = Variable(varNode);
                string sub = Sub(target.Child(1));
                if (t.Type == LslTokens.ASSIGN_EQ)
                {
                    var c = new List<string>(expr);
                    c.Add((v.IsGlobal ? "gstore.sub " : "store.sub ") + I(v.ScopeIndex) + "," + sub);
                    if (pushfinal) c.Add((v.IsGlobal ? "gload.sub " : "load.sub ") + I(v.ScopeIndex) + "," + sub);
                    return c;
                }
                return Compound(CompoundTable(t.Type)[SymbolTable.FLOAT.TypeIndex, value.evalType.TypeIndex], v, sub, expr, pushfinal, false);
            }

            // ^(op (ID | ^(EXPR ID)) value)
            LSLAst id = target.Type == LslTokens.EXPR ? target.Child(0) : target;
            VariableSymbol s = Variable(id);
            if (t.Type == LslTokens.ASSIGN_EQ)
            {
                var c = new List<string>(expr);
                c.Add((s.IsGlobal ? "gstore " : "store ") + I(s.ScopeIndex));
                if (pushfinal) c.Add((s.IsGlobal ? "gload " : "load ") + I(s.ScopeIndex));
                return c;
            }
            return Compound(CompoundTable(t.Type)[id.evalType.TypeIndex, value.evalType.TypeIndex], s, null, expr, pushfinal, value.evalType == SymbolTable.KEY);
        }

        private string[,] CompoundTable(int type)
        {
            if (type == AddAssign) return TemplateMapping.AddAssign;
            if (type == SubAssign) return TemplateMapping.SubtractAssign;
            if (type == MulAssign) return TemplateMapping.MultiplicationAssign;
            if (type == DivAssign) return TemplateMapping.DivisionAssign;
            if (type == ModAssign) return TemplateMapping.ModulusAssign;
            if (type == ShlAssign) return TemplateMapping.LSHAssign;
            return TemplateMapping.RSHAssign;
        }

        /// <summary>xxxa: load the target, the value (cast if needed), the operation, store, and load again if the value is used.</summary>
        private static List<string> Compound(string template, VariableSymbol v, string sub, List<string> expr, bool pushfinal, bool valueIsKey)
        {
            // A missing template rendered as nothing (see Mapped).
            if (template == null) return new List<string>();
            (string op, string cast) = CompoundTemplates[template];
            string target = (sub != null ? ".sub " : " ") + I(v.ScopeIndex) + (sub != null ? ", " + sub : "");
            string load = (v.IsGlobal ? "gload" : "load") + target;
            var c = new List<string> { load };
            c.AddRange(expr);
            if (cast != null) c.Add(cast);
            c.Add(op);
            // A key appended to a list stays a key in it.
            if (template == "laa" && valueIsKey) c.Add("list.key -1");
            c.Add((v.IsGlobal ? "gstore" : "store") + target);
            if (pushfinal) c.Add(load);
            return c;
        }
    }
}
