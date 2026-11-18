using System;

namespace Halcyon.Phlox.Compiler.Passes
{
    /// <summary>
    /// Defines every symbol and gives identifiers their scope: the port of the Def.g tree
    /// grammar (brief 22). Def.g was a filter grammar: on the way down each node was tried
    /// against its topdown patterns, on the way up against its bottomup ones, and the first
    /// pattern that matched ran its action. Every pattern here is decided by the node's type,
    /// and the actions are Def.g's, in the same order.
    /// </summary>
    internal sealed class DefinitionPass
    {
        private readonly SymbolTable _symtab;
        private IScope _currentScope;
        private MethodSymbol _currentMethod;
        private EventSymbol _currentEvent;
        private int _currentLabel;

        public DefinitionPass(SymbolTable symtab)
        {
            _symtab = symtab;
            _currentScope = symtab.Globals;
        }

        public void Run(LSLAst root) => TreeWalk.DownUp(root, Topdown, Bottomup);

        private void Topdown(LSLAst t)
        {
            switch (t.Type)
            {
                case LslTokens.FUNC_BLOCK:
                    _currentScope = new LocalScope(_currentScope);
                    break;

                case LslTokens.METHOD_DEF:
                {
                    // ^(METHOD_DEF type? ID .*)
                    LSLAst first = t.Child(0);
                    ISymbolType type = null;
                    LSLAst id = first;
                    if (first.Type == LslTokens.TYPE)
                    {
                        type = ResolveType(first);
                        id = t.Child(1);
                    }

                    MethodSymbol methSym = new MethodSymbol(id.Text, type ?? SymbolTable.VOID, _currentScope);
                    _symtab.Define(methSym, _currentScope);
                    methSym.Def = id;
                    id.symbol = methSym;
                    _currentMethod = methSym;
                    _currentEvent = null;
                    _currentScope = methSym;
                    break;
                }

                case LslTokens.ID:
                    // atoms: identifiers in expressions, assignments and calls get the current scope
                    if (t.HasAncestor(LslTokens.EXPR) || t.HasAncestor(LslTokens.ASSIGN_EQ) || t.HasAncestor(LslTokens.METHOD_CALL))
                    {
                        t.scope = _currentScope;
                    }
                    break;

                case LslTokens.VAR_DECL:
                {
                    // ^(VAR_DECL type ID .*): global, parameter or local
                    LSLAst id = t.Child(1);
                    VariableSymbol vs = new VariableSymbol(id.Text, ResolveType(t.Child(0)));
                    vs.Def = id;
                    id.symbol = vs;
                    _symtab.Define(vs, _currentScope);
                    break;
                }

                case LslTokens.PARAM_DECL:
                {
                    // ^(PARAM_DECL type ID)
                    LSLAst id = t.Child(1);
                    VariableSymbol varSym = new VariableSymbol(id.Text, ResolveType(t.Child(0)));
                    _symtab.Define(varSym, _currentScope);
                    varSym.Def = id;
                    id.symbol = varSym;
                    break;
                }

                case LslTokens.EVENT_DEF:
                {
                    LSLAst id = t.Child(0);
                    EventSymbol evtSym = new EventSymbol(id.Text, _currentScope);
                    evtSym.Def = id;
                    id.symbol = evtSym;
                    _symtab.Define(evtSym, _currentScope);
                    _currentEvent = evtSym;
                    _currentMethod = null;
                    _currentScope = evtSym;
                    break;
                }

                case LslTokens.STATE_DEF:
                {
                    LSLAst ident = t.Child(0);
                    StateSymbol stateSym = new StateSymbol(ident.Text, _currentScope);
                    stateSym.Def = ident;
                    ident.symbol = stateSym;
                    _symtab.Define(stateSym, _currentScope);
                    _currentScope = stateSym;
                    break;
                }

                case LslTokens.RETURN_STMT:
                    if (_currentMethod != null)
                    {
                        t.symbol = _currentMethod;
                    }
                    else if (_currentEvent != null)
                    {
                        t.symbol = _currentEvent;
                    }
                    break;

                case LslTokens.LABEL:
                {
                    LSLAst id = t.Child(0);
                    LabelSymbol label = new LabelSymbol(id.Text, _currentLabel++);
                    label.Def = id;
                    id.symbol = label;
                    _symtab.Define(label, _currentScope);
                    break;
                }

                case LslTokens.JUMP_STMT:
                    t.scope = _currentScope;
                    break;
            }
        }

        private void Bottomup(LSLAst t)
        {
            switch (t.Type)
            {
                case LslTokens.METHOD_DEF:
                case LslTokens.STATE_DEF:
                case LslTokens.FUNC_BLOCK:
                    _currentScope = _currentScope.EnclosingScope;
                    break;

                case LslTokens.EVENT_DEF:
                    _symtab.CheckEvt(_currentScope, t.Child(0));
                    _currentScope = _currentScope.EnclosingScope;
                    break;
            }
        }

        /// <summary>Def.g's <c>type</c> rule: the TYPE node learns its symbol and scope.</summary>
        private ISymbolType ResolveType(LSLAst t)
        {
            t.symbol = _currentScope.Resolve(t.Text);
            t.scope = _currentScope;
            return (ISymbolType)t.symbol;
        }
    }
}
