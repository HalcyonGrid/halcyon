using System;
using System.IO;
using System.Text;

namespace Halcyon.UnicodeData
{
    /// <summary>
    /// <c>Halcyon.UnicodeData --confusables FILE --identifier-status FILE --derived-core-properties FILE [--output FILE] [--check]</c>: parses the three files the Unicode Consortium publishes
    /// (as text; nothing in them is run) and writes <c>src/Halcyon.Framework/Names/UnicodeNameData.g.cs</c> (or <c>--output</c>). With <c>--check</c> it writes nothing and exits 1 when the file differs.
    /// Exit code 0 on success, 2 for a bad command line, 1 for anything else (a line it cannot read, files of different Unicode versions, a file that differs). It reads local files only.
    /// </summary>
    public static class Program
    {
        public const string DefaultOutput = "src/Halcyon.Framework/Names/UnicodeNameData.g.cs";

        public static int Main(string[] args)
        {
            return Run(args, Console.Out, Console.Error);
        }

        public static int Run(string[] args, TextWriter output, TextWriter error)
        {
            string confusables = null;
            string identifier = null;
            string derived = null;
            string target = DefaultOutput;
            bool check = false;

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--check")
                {
                    check = true;
                }
                else if (i + 1 < args.Length && args[i] == "--confusables")
                {
                    confusables = args[++i];
                }
                else if (i + 1 < args.Length && args[i] == "--identifier-status")
                {
                    identifier = args[++i];
                }
                else if (i + 1 < args.Length && args[i] == "--derived-core-properties")
                {
                    derived = args[++i];
                }
                else if (i + 1 < args.Length && args[i] == "--output")
                {
                    target = args[++i];
                }
                else
                {
                    return Usage(error);
                }
            }

            if (confusables == null || identifier == null || derived == null)
                return Usage(error);

            try
            {
                UTF8Encoding utf8 = new UTF8Encoding(false, true);
                string text = UnicodeDataGenerator.Render(
                    UnicodeDataGenerator.ParseConfusables(File.ReadAllText(confusables, utf8)),
                    UnicodeDataGenerator.ParseIdentifierStatus(File.ReadAllText(identifier, utf8)),
                    UnicodeDataGenerator.ParseDefaultIgnorable(File.ReadAllText(derived, utf8)));

                if (check)
                {
                    bool same = File.Exists(target) && File.ReadAllText(target, utf8) == text;
                    output.WriteLine(same ? target + " is what a regeneration writes." : target + " differs from what a regeneration writes.");
                    return same ? 0 : 1;
                }

                File.WriteAllText(target, text, new UTF8Encoding(false));
                output.WriteLine("Wrote " + target);
                return 0;
            }
            catch (Exception e) when (e is FormatException || e is IOException || e is UnauthorizedAccessException || e is DecoderFallbackException)
            {
                error.WriteLine(e.Message);
                return 1;
            }
        }

        private static int Usage(TextWriter error)
        {
            error.WriteLine("Usage: Halcyon.UnicodeData --confusables FILE --identifier-status FILE --derived-core-properties FILE [--output FILE] [--check]");
            return 2;
        }
    }
}
