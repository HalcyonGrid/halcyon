using System.Collections.Generic;
using System.Text;

namespace Halcyon.Phlox.Compiler
{
    /// <summary>The AST as a Graphviz DOT graph, for CompilerFrontend.OutputASTGraph (it replaces ANTLR 3's DotTreeGenerator).</summary>
    public static class AstGraph
    {
        public static string ToDot(LSLAst root)
        {
            var dot = new StringBuilder("digraph {\n\n\tordering=out;\n\tranksep=.4;\n\tbgcolor=\"lightgrey\"; node [shape=box, fixedsize=false, fontsize=12, fontname=\"Helvetica-bold\", fontcolor=\"blue\"\n\t\twidth=.25, height=.25, color=\"black\", fillcolor=\"white\", style=\"filled, solid, bold\"];\n\tedge [arrowsize=.5, color=\"black\", style=\"bold\"]\n\n");
            var ids = new Dictionary<LSLAst, int>();
            Nodes(root, dot, ids);
            dot.Append('\n');
            Edges(root, dot, ids);
            return dot.Append("\n}").ToString();
        }

        private static void Nodes(LSLAst t, StringBuilder dot, Dictionary<LSLAst, int> ids)
        {
            if (t == null) return;
            ids[t] = ids.Count;
            dot.Append("\tn").Append(ids[t]).Append(" [label=\"").Append(Escape(t.ToString())).Append("\"];\n");
            for (int i = 0; i < t.ChildCount; i++) Nodes(t.Child(i), dot, ids);
        }

        private static void Edges(LSLAst t, StringBuilder dot, Dictionary<LSLAst, int> ids)
        {
            for (int i = 0; i < t.ChildCount; i++)
            {
                dot.Append("\tn").Append(ids[t]).Append(" -> n").Append(ids[t.Child(i)]).Append(";\n");
                Edges(t.Child(i), dot, ids);
            }
        }

        private static string Escape(string text) => (text ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
    }
}
