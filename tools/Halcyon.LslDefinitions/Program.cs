using System;
using System.IO;
using System.Text;

namespace Halcyon.LslDefinitions
{
    /// <summary>
    /// <c>Halcyon.LslDefinitions [--root DIR] [--definitions FILE] [--source FILE] [--check]</c>: reads <c>lsl_definitions.yaml</c> (as data; nothing in it is run) and the file naming where that copy comes from
    /// (the upstream repository, the commit, its date, the licence), and writes every generated file under the repository root. The defaults are the committed copy in <c>tools/Halcyon.LslDefinitions/upstream/</c>
    /// and the current directory as the root. With <c>--check</c> it writes nothing and exits 1 when a file differs. Exit code 0 on success, 2 for a bad command line, 1 for anything else. It reads and writes local files only.
    /// </summary>
    public static class Program
    {
        public const string DefaultDefinitions = "tools/Halcyon.LslDefinitions/upstream/lsl_definitions.yaml";

        public const string DefaultSource = "tools/Halcyon.LslDefinitions/upstream/SOURCE.txt";

        public static int Main(string[] args)
        {
            return Run(args, Console.Out, Console.Error);
        }

        public static int Run(string[] args, TextWriter output, TextWriter error)
        {
            string root = ".";
            string definitions = null;
            string sourceFile = null;
            bool check = false;

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--check")
                {
                    check = true;
                }
                else if (i + 1 < args.Length && args[i] == "--root")
                {
                    root = args[++i];
                }
                else if (i + 1 < args.Length && args[i] == "--definitions")
                {
                    definitions = args[++i];
                }
                else if (i + 1 < args.Length && args[i] == "--source")
                {
                    sourceFile = args[++i];
                }
                else
                {
                    return Usage(error);
                }
            }

            try
            {
                UTF8Encoding utf8 = new UTF8Encoding(false, true);
                definitions = definitions ?? Path.Combine(root, DefaultDefinitions);
                sourceFile = sourceFile ?? Path.Combine(root, DefaultSource);
                UpstreamSource source = UpstreamSource.Parse(File.ReadAllText(sourceFile, utf8));
                LslDefinitionSet set = DefinitionReader.Parse(File.ReadAllText(definitions, utf8));

                bool allSame = true;
                foreach (GeneratedFile file in Generator.Outputs(set, source))
                {
                    string target = Path.Combine(root, file.Path);
                    if (check)
                    {
                        bool same = File.Exists(target) && File.ReadAllText(target, utf8) == file.Text;
                        output.WriteLine(same ? target + " is what a regeneration writes." : target + " differs from what a regeneration writes.");
                        allSame &= same;
                    }
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target)));
                        File.WriteAllText(target, file.Text, new UTF8Encoding(false));
                        output.WriteLine("Wrote " + target);
                    }
                }

                return allSame ? 0 : 1;
            }
            catch (Exception e) when (e is FormatException || e is IOException || e is UnauthorizedAccessException || e is DecoderFallbackException || e is YamlDotNet.Core.YamlException)
            {
                error.WriteLine(e.Message);
                return 1;
            }
        }

        private static int Usage(TextWriter error)
        {
            error.WriteLine("Usage: Halcyon.LslDefinitions [--root DIR] [--definitions FILE] [--source FILE] [--check]");
            return 2;
        }
    }
}
