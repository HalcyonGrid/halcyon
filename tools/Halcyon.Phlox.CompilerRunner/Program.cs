using System;
using System.IO;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;

namespace CompilerRunner
{
    internal static class Program
    {
        private const string Usage =
            "Usage: CompilerRunner [compile] [<input.lsl>|-] [-o|--output <output.plx>]\n" +
            "Compile LSL to a serialized Phlox script. Omit input or use - to read stdin.\n" +
            "Output defaults to the input path with a .plx extension, or script.plx for stdin.\n" +
            "Options: -h, --help    Show this help.\n" +
            "Exit codes: 0 success, 1 compilation or I/O failure, 2 invalid arguments.";

        private static int Main(string[] args)
        {
            if (Array.Exists(args, arg => arg == "--help" || arg == "-h"))
            {
                Console.Out.WriteLine(Usage);
                return 0;
            }

            string inputPath = null;
            string outputPath = null;
            int firstArgument = args.Length > 0 && args[0] == "compile" ? 1 : 0;
            for (int i = firstArgument; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg == "--output" || arg == "-o")
                {
                    if (outputPath != null || ++i == args.Length || args[i].Length == 0 || args[i].StartsWith("-", StringComparison.Ordinal))
                    {
                        return InvalidArguments("Specify exactly one output path after --output.");
                    }
                    outputPath = args[i];
                }
                else if ((arg.StartsWith("-", StringComparison.Ordinal) && arg != "-") || inputPath != null || arg.Length == 0)
                {
                    return InvalidArguments("Unexpected argument: " + arg);
                }
                else
                {
                    inputPath = arg;
                }
            }

            try
            {
                bool useStdin = inputPath == null || inputPath == "-";
                outputPath = Path.GetFullPath(outputPath ?? (useStdin ? "script.plx" : Path.ChangeExtension(inputPath, ".plx")));
                if (!useStdin && String.Equals(Path.GetFullPath(inputPath), outputPath,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    return InvalidArguments("Input and output paths must differ.");
                }

                string source = useStdin ? Console.In.ReadToEnd() : File.ReadAllText(inputPath);
                var listener = new ConsoleListener();
                var compiler = new CompilerFrontend(listener);
                var script = compiler.Compile(source);
                if (script == null || listener.HasErrors())
                {
                    Console.Error.WriteLine("Compilation failed.");
                    return 1;
                }

                WriteScript(outputPath, SerializedScript.FromCompiledScript(script));
                Console.Out.WriteLine("Compiled " + (useStdin ? "stdin" : inputPath) + " -> " + outputPath);
                return 0;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException ||
                exception is ArgumentException || exception is NotSupportedException)
            {
                Console.Error.WriteLine("error: " + exception.Message);
                return 1;
            }
        }

        private static int InvalidArguments(string message)
        {
            Console.Error.WriteLine("error: " + message);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        private static void WriteScript(string outputPath, SerializedScript script)
        {
            // Serialize beside the destination so failed writes leave an existing script intact.
            string temporaryPath = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = File.Create(temporaryPath))
                {
                    ProtoBuf.Serializer.Serialize(stream, script);
                }
                File.Move(temporaryPath, outputPath, true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }

        private sealed class ConsoleListener : ILSLListener
        {
            private bool hasErrors;

            public void Info(string message) => Console.Error.WriteLine("info: " + message);
            public void Error(string message)
            {
                hasErrors = true;
                Console.Error.WriteLine("error: " + message);
            }
            public bool HasErrors() => hasErrors;
            public void CompilationFinished() { }
        }
    }
}
