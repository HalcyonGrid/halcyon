using System;

namespace Halcyon.Phlox.Compiler.Passes
{
    /// <summary>The traversal an ANTLR 3 filter grammar's Downup did.</summary>
    internal static class TreeWalk
    {
        /// <summary>
        /// Calls <paramref name="topdown"/> on each node before its children and
        /// <paramref name="bottomup"/> after them, children in order, skipping nil (list) nodes
        /// but not their children, as ANTLR 3's TreeVisitor did.
        /// </summary>
        public static void DownUp(LSLAst t, Action<LSLAst> topdown, Action<LSLAst> bottomup)
        {
            if (t == null) return;
            bool isNil = t.IsNil;
            if (!isNil) topdown(t);
            for (int i = 0; i < t.ChildCount; i++)
            {
                DownUp(t.Child(i), topdown, bottomup);
            }
            if (!isNil) bottomup(t);
        }
    }
}
