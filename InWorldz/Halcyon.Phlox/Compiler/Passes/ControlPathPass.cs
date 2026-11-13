using System;
using System.Collections.Generic;

using Halcyon.Phlox.Compiler.BranchAnalyze;

namespace Halcyon.Phlox.Compiler.Passes
{
    /// <summary>
    /// Builds, for every user function, the branch structure that decides whether all its control
    /// paths return a value: the port of the Analyze.g filter grammar (brief 22). Events are not
    /// analysed, as before: outside a function there is no current branch and nothing happens.
    /// </summary>
    internal sealed class ControlPathPass
    {
        private Branch _currentBranch;

        public List<FunctionBranch> FunctionBranches { get; } = new List<FunctionBranch>();

        public void Run(LSLAst root) => TreeWalk.DownUp(root, Topdown, Bottomup);

        private void Topdown(LSLAst t)
        {
            switch (t.Type)
            {
                case LslTokens.METHOD_DEF:
                {
                    // ^(METHOD_DEF TYPE? ID .*)
                    LSLAst first = t.Child(0);
                    bool typed = first.Type == LslTokens.TYPE;
                    _currentBranch = new FunctionBranch(typed ? t.Child(1) : first, typed ? first.Text : null);
                    break;
                }

                case LslTokens.IF_STMT:
                    if (_currentBranch != null)
                    {
                        IfElseStatement ifelse = new IfElseStatement(_currentBranch);
                        _currentBranch.SetNextStatement(ifelse);
                        _currentBranch = ifelse.IfBranch;
                    }
                    break;

                case LslTokens.ELSE_PART:
                    // ^(ELSE_PART .): only an else part that has its statement
                    if (t.ChildCount == 1 && _currentBranch != null)
                    {
                        _currentBranch = ((IfElseStatement)_currentBranch.ParentBranch).ElseBranch;
                    }
                    break;

                case LslTokens.RETURN_STMT:
                    if (_currentBranch != null)
                    {
                        _currentBranch.SetNextStatement(new ReturnStatement(_currentBranch));
                    }
                    break;

                case LslTokens.WHILE_STMT:
                case LslTokens.FOR_STMT:
                case LslTokens.DO_WHILE_STMT:
                    if (_currentBranch != null)
                    {
                        LoopStatement loop = new LoopStatement(_currentBranch);
                        _currentBranch.SetNextStatement(loop);
                        _currentBranch = loop;
                    }
                    break;

                case LslTokens.LABEL:
                    if (_currentBranch != null)
                    {
                        _currentBranch.SetNextStatement(new Label(_currentBranch));
                    }
                    break;
            }
        }

        private void Bottomup(LSLAst t)
        {
            switch (t.Type)
            {
                case LslTokens.METHOD_DEF:
                    FunctionBranches.Add((FunctionBranch)_currentBranch);
                    _currentBranch = null;
                    break;

                case LslTokens.IF_STMT:
                    if (_currentBranch != null)
                    {
                        _currentBranch = _currentBranch.ParentBranch.ParentBranch;
                    }
                    break;

                case LslTokens.WHILE_STMT:
                case LslTokens.FOR_STMT:
                case LslTokens.DO_WHILE_STMT:
                    if (_currentBranch != null)
                    {
                        _currentBranch = _currentBranch.ParentBranch;
                    }
                    break;
            }
        }
    }
}
