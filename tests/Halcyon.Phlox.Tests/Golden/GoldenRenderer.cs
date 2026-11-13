using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

using Halcyon.Phlox.ByteCompiler;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using LibreMetaverse;
using NUnit.Framework;

namespace PhloxGolden
{
    /// <summary>
    /// Turns one compilation into the text of a golden file: the listener calls in order, the
    /// intermediate assembly and the compiled script. Kept free of NUnit so the same code can be
    /// pointed at another build of the compiler (brief 22 compared the 2018-generated parsers).
    /// </summary>
    public static class GoldenRenderer
    {
        public static string CompileScript(string source)
        {
            var listener = new RecordingListener();
            var compiler = new CompilerFrontend(listener, null, true);
            CompiledScript script = compiler.Compile(source);
            return Render(listener, compiler.GeneratedByteCode, script);
        }

        public static string AssembleScript(string source)
        {
            // Mirrors the last stage of CompilerFrontend.Compile.
            var listener = new RecordingListener();
            var trace = new LSLListenerTraceRedirector(listener);
            CompiledScript script = null;
            try
            {
                var lexer = new AssemblerLexer(new Antlr.Runtime.ANTLRStringStream(source));
                var parser = new AssemblerParser(new Antlr.Runtime.CommonTokenStream(lexer));
                var generator = new BytecodeGenerator(Defaults.SystemMethods.Values);
                parser.SetGenerator(generator);
                parser.TraceDestination = trace;
                parser.program();
                if (listener.HasErrors() || lexer.NumberOfSyntaxErrors > 0 || parser.NumberOfSyntaxErrors > 0)
                {
                    listener.Error(Convert.ToString(parser.NumberOfSyntaxErrors, CultureInfo.InvariantCulture) + " bytecode generation error(s)");
                }
                else
                {
                    script = generator.Result;
                }
            }
            catch (GenerationException e)
            {
                listener.Error(e.Message);
            }

            return Render(listener, null, script);
        }

        private static string Render(RecordingListener listener, string assembly, CompiledScript script)
        {
            var output = new StringBuilder();
            output.Append("== diagnostics\n");
            foreach (string line in listener.Messages) output.Append(line).Append('\n');

            if (assembly != null)
            {
                // Every line the assembler reads. Empty lines are left out: the assembler skips
                // them, and where they fell was an artefact of StringTemplate's newline rules.
                output.Append("== assembly\n");
                foreach (string line in assembly.Replace("\r\n", "\n").Split('\n'))
                {
                    if (line.Length > 0) output.Append(line).Append('\n');
                }
            }

            output.Append("== script\n");
            if (script == null)
            {
                output.Append("none\n");
                return output.ToString();
            }

            output.Append("version ").Append(Invariant(script.Version)).Append('\n');
            output.Append("globals ").Append(Invariant(script.NumGlobals)).Append('\n');
            for (int i = 0; i < script.ConstPool.Length; i++)
            {
                output.Append("const ").Append(Invariant(i)).Append(' ').Append(Describe(script.ConstPool[i])).Append('\n');
            }
            for (int state = 0; state < script.StateEvents.Length; state++)
            {
                foreach (EventInfo e in script.StateEvents[state])
                {
                    output.Append(String.Format(CultureInfo.InvariantCulture,
                        "event state={0} name={1} type={2} args={3} locals={4} address={5}\n",
                        e.StateId, e.EventName, e.EventType, e.NumberOfArguments, e.NumberOfLocals, e.Address));
                }
            }
            output.Append("bytecode ").Append(Invariant(script.ByteCode.Length)).Append('\n');
            AppendHex(output, script.ByteCode);

            using (var stream = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(stream, SerializedScript.FromCompiledScript(script));
                // The saved form. Everything in it is rendered field by field above, so its
                // length and hash are enough to show that serialization did not change.
                output.Append("protobuf ").Append(Invariant((int)stream.Length)).Append(" sha256 ")
                    .Append(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream.ToArray())).ToLowerInvariant()).Append('\n');
            }

            return output.ToString();
        }

        private static string Describe(object value)
        {
            switch (value)
            {
                case int i: return "integer " + Invariant(i);
                case float f: return "float " + Float(f);
                case string s: return "string " + Escape(s);
                case Vector3 v: return "vector " + Float(v.X) + " " + Float(v.Y) + " " + Float(v.Z);
                case Quaternion q: return "rotation " + Float(q.X) + " " + Float(q.Y) + " " + Float(q.Z) + " " + Float(q.W);
                case LSLList l: return "list [" + String.Join(", ", l.Members.Select(Describe)) + "]";
                case FunctionInfo fi: return String.Format(CultureInfo.InvariantCulture,
                    "function name={0} args={1} locals={2} address={3}", fi.Name, fi.NumberOfArguments, fi.NumberOfLocals, fi.Address);
                case null: return "null";
                default: return value.GetType().FullName + " " + Escape(Convert.ToString(value, CultureInfo.InvariantCulture));
            }
        }

        private static string Float(float f) =>
            f.ToString("R", CultureInfo.InvariantCulture) + "(" + BitConverter.SingleToInt32Bits(f).ToString("x8", CultureInfo.InvariantCulture) + ")";

        private static string Invariant(int i) => i.ToString(CultureInfo.InvariantCulture);

        private static void AppendHex(StringBuilder output, byte[] bytes)
        {
            for (int i = 0; i < bytes.Length; i += 32)
            {
                output.Append("  ");
                output.Append(Convert.ToHexString(bytes, i, Math.Min(32, bytes.Length - i)).ToLowerInvariant());
                output.Append('\n');
            }
        }

        internal static string Escape(string s)
        {
            if (s == null) return "null";
            var escaped = new StringBuilder("\"");
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': escaped.Append("\\\\"); break;
                    case '"': escaped.Append("\\\""); break;
                    case '\n': escaped.Append("\\n"); break;
                    case '\r': escaped.Append("\\r"); break;
                    case '\t': escaped.Append("\\t"); break;
                    default:
                        if (c < ' ' || c > '~') escaped.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else escaped.Append(c);
                        break;
                }
            }
            return escaped.Append('"').ToString();
        }

        /// <summary>Records every listener call, in order, with platform newlines normalized.</summary>
        public sealed class RecordingListener : ILSLListener
        {
            private bool _hasErrors;

            public List<string> Messages { get; } = new List<string>();

            public void Info(string message) => Messages.Add("info  " + Escape(Normalize(message)));

            public void Error(string message)
            {
                _hasErrors = true;
                Messages.Add("error " + Escape(Normalize(message)));
            }

            public bool HasErrors() => _hasErrors;

            public void CompilationFinished() => Messages.Add("finished");

            private static string Normalize(string message) => message?.Replace(Environment.NewLine, "\n");
        }
    }
}
