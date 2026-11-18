using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using Halcyon.Phlox.Types;
using Halcyon.Phlox.Compiler;
using Halcyon.Phlox.ByteCompiler;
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

        public CompilerFrontend(ILSLListener listener) : this(listener, false)
        {
        }

        /// <param name="byteCodeDebugging">Keep the generated assembly in <see cref="GeneratedByteCode"/>.</param>
        public CompilerFrontend(ILSLListener listener, bool byteCodeDebugging)
        {
            _listener = listener ?? throw new ArgumentNullException(nameof(listener));
            _traceRedirect = new LSLListenerTraceRedirector(listener);
            _byteCodeDebugging = byteCodeDebugging;
        }


        /// <summary>
        /// Lexes and parses with the ANTLR 4 grammar (grammar/Lsl.g4) and builds the AST the
        /// semantic passes read, or reports the syntax errors and returns null.
        /// </summary>
        private LSLAst Parse(string input, out LslTokenStream tokenStream)
        {
            tokenStream = null;
            var errors = new Compiler.Parsing.SyntaxErrorReporter(_traceRedirect);
            var lexer = new Compiler.Parsing.LslLexer(new Antlr4.Runtime.AntlrInputStream(input));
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
            var builder = new Compiler.Parsing.LslAstBuilder(tokens.GetTokens());
            tokenStream = builder.TokenStream;
            return builder.Prog(tree);
        }

        public VM.CompiledScript Compile(string input)
        {
            _byteCode = null;
            try
            {
                //
                // Initial parse and AST creation
                //
                LslTokenStream tokens;
                LSLAst t = Parse(input, out tokens);
                if (t == null)
                {
                    return null;
                }


                //
                // Definitions
                //
                SymbolTable symtab = new SymbolTable(tokens, Defaults.SystemMethods.Values, DefaultConstants.Constants.Values);
                symtab.StatusListener = _listener;

                new Compiler.Passes.DefinitionPass(symtab).Run(t);

                if (_listener.HasErrors())
                {
                    return null;
                }


                //
                // Type and more semantic checks
                //
                new Compiler.Passes.TypePass(symtab).Run(t);

                if (_listener.HasErrors())
                {
                    return null;
                }


                if (_outputAstGraph)
                {
                    File.WriteAllText("ast.txt", AstGraph.ToDot(t) + Environment.NewLine);
                }

                var analyze = new Compiler.Passes.ControlPathPass();
                analyze.Run(t);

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

                if (_listener.HasErrors())
                {
                    return null;
                }


                //
                // Bytecode generation
                //
                var emitter = new Compiler.Passes.AssemblyEmitter(symtab, _traceRedirect);
                string assembly = emitter.Script(t);

                if (_listener.HasErrors() || emitter.ErrorCount > 0)
                {
                    return null;
                }

                if (_byteCodeDebugging)
                {
                    _byteCode = assembly;
                }

                //
                // Bytecode compilation
                //
                BytecodeGenerator bcgen = new BytecodeGenerator(Defaults.SystemMethods.Values);
                Assembler assembler = new Assembler(bcgen, _traceRedirect);

                try
                {
                    assembler.Assemble(assembly);

                    if (_listener.HasErrors() || assembler.LexerErrors > 0 || assembler.SyntaxErrors > 0)
                    {
                        _listener.Error(Convert.ToString(assembler.SyntaxErrors) + " bytecode generation error(s)");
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
