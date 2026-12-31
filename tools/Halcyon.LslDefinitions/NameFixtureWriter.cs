using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Halcyon.LslDefinitions
{
    /// <summary>
    /// Writes <c>tests/Fixtures/lsl-second-life-names.tsv</c>, the inventory the parity guard reads: every name that is not private, functions then constants then events, each group by name in ordinal order, functions ignoring case (so `llsRGB2Linear` sorts among the `lls` names); constants are upper case and events lower case, so plain ordinal order is the same sort in both.
    /// Columns, tab separated: kind (F, C, E), name, D if the definitions mark it deprecated (- if not), source (<see cref="Source"/>), signature.
    /// </summary>
    public static class NameFixtureWriter
    {
        /// <summary>The one value of the source column: the definitions file.</summary>
        public const string Source = "defs";

        public static string Render(LslDefinitionSet set, UpstreamSource source)
        {
            StringBuilder text = new StringBuilder();
            text.Append("# Second Life LSL names and signatures: the parity inventory, generated from ").Append(source.File).Append(" of ").Append(source.Repository)
                .Append(" at commit ").Append(source.Commit).Append(" (").Append(source.Date).Append(") by tools/Halcyon.LslDefinitions (mise run lsl-definitions:build). Do not edit by hand.\n");
            text.Append("# The definitions are Linden Research's (").Append(source.Licence).Append("). Private names are left out.\n");
            text.Append("# Names, types and numeric values only. Columns, tab separated: kind (F function, C constant, E event), name, D if Second Life marks it deprecated (- if not), source (").Append(Source)
                .Append(": the definitions file), signature.\n");
            text.Append("# Function signature: \"return name(type argument, ...)\"; event: \"name(type argument, ...)\"; constant: \"type = value\" (a string constant has no value here, a text value would need escaping and the guard reads names).\n");
            text.Append("# Guard: tests/Halcyon.Scripting.Tests/LslNameParityGuardTests.cs. Regenerate when Second Life adds a name; every name must be implemented, delayed or excluded (deprecated) there.\n");

            foreach (LslFunction f in set.Functions.Where(f => !f.Private).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                Line(text, 'F', f.Name, f.Deprecated, f.Return + " " + f.Name + "(" + Arguments(f.Arguments) + ")");
            foreach (LslConstant c in set.Constants.Where(c => !c.Private).OrderBy(c => c.Name, StringComparer.Ordinal))
                Line(text, 'C', c.Name, c.Deprecated, ConstantSignature(c));
            foreach (LslEvent e in set.Events.Where(e => !e.Private).OrderBy(e => e.Name, StringComparer.Ordinal))
                Line(text, 'E', e.Name, e.Deprecated, e.Name + "(" + Arguments(e.Arguments) + ")");
            return text.ToString();
        }

        private static void Line(StringBuilder text, char kind, string name, bool deprecated, string signature)
        {
            text.Append(kind).Append('\t').Append(name).Append('\t').Append(deprecated ? "D" : "-").Append('\t').Append(Source).Append('\t').Append(signature).Append('\n');
        }

        private static string Arguments(List<LslArgument> arguments)
        {
            return string.Join(", ", arguments.Select(a => a.Type + " " + a.Name));
        }

        private static string ConstantSignature(LslConstant c)
        {
            // A string constant has no value here (the YAML writes escapes such as \u{FDD2}); every other type keeps the text the file gives.
            if (c.Type == "string" || c.Value == null)
                return c.Type;
            return c.Type + " = " + c.Value;
        }
    }
}
