using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using Halcyon.Phlox.Types;
using Antlr.Runtime;
using Antlr.Runtime.Tree;
using Halcyon.Phlox.Compiler;
using Halcyon.Phlox.ByteCompiler;
using Antlr3.ST;
using System.IO;

namespace Halcyon.Phlox.Glue
{
    /// <summary>
    /// Provides a frontend to compile input
    /// </summary>
    public class CompilerFrontend
    {
        private ILSLListener _listener;
        private LSLListenerTraceRedirector _traceRedirect;
        private string _templatePath;
        private bool _byteCodeDebugging = false;
        private string _byteCode;
        private bool _outputAstGraph = false;

        /// <summary>
        /// Whether or not to write a DOT file containing the source code AST
        /// </summary>
        public bool OutputASTGraph
        {
            get
            {
                return _outputAstGraph;
            }

            set
            {
                _outputAstGraph = value;
            }
        }

        public ILSLListener Listener
        {
            get
            {
                return _listener;
            }
        }

        public string GeneratedByteCode
        {
            get
            {
                return _byteCode;
            }
        }

        /// <summary>Creates a compiler using the bytecode templates embedded in this assembly.</summary>
        public CompilerFrontend(ILSLListener listener) : this(listener, null)
        {
        }

        public CompilerFrontend(ILSLListener listener, string templatePath)
        {
            _listener = listener ?? throw new ArgumentNullException(nameof(listener));
            _traceRedirect = new LSLListenerTraceRedirector(listener);
            _templatePath = templatePath;
        }

        public CompilerFrontend(ILSLListener listener, string templatePath, bool byteCodeDebugging)
        {
            _listener = listener ?? throw new ArgumentNullException(nameof(listener));
            _traceRedirect = new LSLListenerTraceRedirector(listener);
            _templatePath = templatePath;
            _byteCodeDebugging = byteCodeDebugging;
        }

        public VM.CompiledScript Compile(string input)
        {
            return this.Compile(new ANTLRStringStream(input));
        }

        private TextReader OpenTemplates()
        {
            if (_templatePath != null)
                return new StreamReader(Path.Combine(_templatePath, "ByteCode.stg"));

            return new StreamReader(typeof(CompilerFrontend).Assembly.GetManifestResourceStream(
                "Halcyon.Phlox.ByteCode.stg") ?? throw new InvalidOperationException("Embedded bytecode templates are missing."));
        }

        // Brief 22 spike: PHLOX_PARSER=antlr4 selects the ANTLR 4 front end (grammar/Lsl.g4).
        internal static readonly bool UseAntlr4Parser = Environment.GetEnvironmentVariable("PHLOX_PARSER") == "antlr4";

        private CommonTree ParseWithAntlr3(ICharStream input, LSLTreeAdaptor lslAdaptor, out ITokenStream tokenStream)
        {
            LSLLexer lex = new LSLLexer(input);
            CommonTokenStream tokens = new CommonTokenStream(lex);
            tokenStream = tokens;
            LSLParser p = new LSLParser(tokens);
            p.TreeAdaptor = lslAdaptor;
            p.TraceDestination = _traceRedirect;
            lex.TraceDestination = _traceRedirect;
            var r = p.prog();

            if (lex.NumberOfSyntaxErrors > 0 || p.NumberOfSyntaxErrors > 0)
            {
                _listener.Error(Convert.ToString(lex.NumberOfSyntaxErrors + p.NumberOfSyntaxErrors, System.Globalization.CultureInfo.InvariantCulture) + " syntax error(s)");
                return null;
            }

            return (CommonTree)r.Tree;
        }

        private CommonTree ParseWithAntlr4(ICharStream input, LSLTreeAdaptor lslAdaptor, out ITokenStream tokenStream)
        {
            tokenStream = null;
            var errors = new Compiler.Parsing.SyntaxErrorReporter(_traceRedirect);
            var lexer = new Compiler.Parsing.LslLexer(new Antlr4.Runtime.AntlrInputStream(input.Substring(0, input.Count)));
            lexer.RemoveErrorListeners();
            lexer.Errors = errors;
            var tokens = new Antlr4.Runtime.CommonTokenStream(lexer);
            var parser = new Compiler.Parsing.LslParser(tokens);
            parser.RemoveErrorListeners();
            parser.ErrorHandler = new Compiler.Parsing.Antlr3CompatibleErrorStrategy(errors);
            var tree = parser.prog();

            if (errors.Count > 0)
            {
                _listener.Error(Convert.ToString(errors.Count, System.Globalization.CultureInfo.InvariantCulture) + " syntax error(s)");
                return null;
            }

            tokens.Fill();
            var builder = new Compiler.Parsing.LslAstBuilder(lslAdaptor, tokens.GetTokens());
            tokenStream = builder.TokenStream;
            return builder.Prog(tree);
        }

        public VM.CompiledScript Compile(ICharStream input)
        {
            _byteCode = null;
            try
            {
                LSLTreeAdaptor lslAdaptor = new LSLTreeAdaptor();


                //
                // Initial parse and AST creation
                //
                ITokenStream tokens;
                CommonTree t = UseAntlr4Parser ? ParseWithAntlr4(input, lslAdaptor, out tokens) : ParseWithAntlr3(input, lslAdaptor, out tokens);
                if (t == null)
                {
                    return null;
                }


                //
                // Definitions
                //
                CommonTreeNodeStream nodes = new CommonTreeNodeStream(lslAdaptor, t);
                nodes.TokenStream = tokens;

                SymbolTable symtab = new SymbolTable(tokens, Defaults.SystemMethods.Values, DefaultConstants.Constants.Values);
                symtab.StatusListener = _listener;

                Def def = new Def(nodes, symtab);
                def.TraceDestination = _traceRedirect;
                def.Downup(t);

                nodes.Reset();

                if (_listener.HasErrors() || def.NumberOfSyntaxErrors > 0)
                {
                    return null;
                }


                //
                // Type and more semantic checks
                //
                Compiler.Types types = new Compiler.Types(nodes, symtab);
                types.TraceDestination = _traceRedirect;
                types.Downup(t);

                nodes.Reset();

                if (_listener.HasErrors() || types.NumberOfSyntaxErrors > 0)
                {
                    return null;
                }


                StringTemplateGroup templates;
                using (TextReader fr = OpenTemplates())
                {
                    templates = new StringTemplateGroup(fr);
                    fr.Close();
                }

                if (_outputAstGraph)
                {
                    DotTreeGenerator dotgen = new DotTreeGenerator();
                    string dot = dotgen.ToDot(t);

                    TextWriter tw = new StreamWriter("ast.txt");
                    tw.WriteLine(dot);
                    tw.Close();
                }

                Analyze analyze = new Analyze(nodes, symtab);
                analyze.TraceDestination = _traceRedirect;
                analyze.Downup(t);

                nodes.Reset();

                foreach (Compiler.BranchAnalyze.FunctionBranch b in analyze.FunctionBranches.Where(pred => pred.Type != null))
                {
                    if (!b.AllCodePathsReturn())
                    {
                        if (_listener != null)
                        {
                            _listener.Error("line: " + b.Node.Line + ":" +
                                b.Node.CharPositionInLine + " " + b.Node.Text + "(): Not all control paths return a value");
                        }
                    }
                }

                if (_listener.HasErrors() || analyze.NumberOfSyntaxErrors > 0)
                {
                    return null;
                }


                //
                // Bytecode generation
                //
                Gen g = new Gen(nodes, symtab);
                g.TemplateGroup = templates;
                g.TraceDestination = _traceRedirect;

                var ret = g.script();

                if (_listener.HasErrors() || g.NumberOfSyntaxErrors > 0)
                {
                    return null;
                }

                if (ret.Template == null)
                {
                    return null;
                }

                StringTemplate template = ret.Template;

                if (_byteCodeDebugging)
                {
                    _byteCode = template.ToString();
                }

                //
                // Bytecode compilation
                //
                AssemblerLexer alex = new AssemblerLexer(new ANTLRStringStream(template.ToString()));
                CommonTokenStream atokens = new CommonTokenStream(alex);
                AssemblerParser ap = new AssemblerParser(atokens);
                BytecodeGenerator bcgen = new BytecodeGenerator(Defaults.SystemMethods.Values);

                ap.SetGenerator(bcgen);
                ap.TraceDestination = _traceRedirect;

                try
                {
                    ap.program();

                    if (_listener.HasErrors() || alex.NumberOfSyntaxErrors > 0 || ap.NumberOfSyntaxErrors > 0)
                    {
                        _listener.Error(Convert.ToString(ap.NumberOfSyntaxErrors) + " bytecode generation error(s)");
                        return null;
                    }

                    return bcgen.Result;
                }
                catch (GenerationException e)
                {
                    _listener.Error(e.Message);
                }

                return null;
            }
            catch (TooManyErrorsException e)
            {
                _listener.Error(String.Format("Too many errors {0}", e.InnerException.Message));
            }
            catch (RecognitionException e)
            {
                _listener.Error("line: " + e.Line.ToString() + ":" + e.CharPositionInLine.ToString() + " " + e.Message);
            }
            catch (Exception e)
            {
                string message = e.Message;

                while((e = e.InnerException) != null) 
                {
                    message += "\n" + e.Message;
                }

                _listener.Error(message);
            }

            return null;
        }
    }
}
