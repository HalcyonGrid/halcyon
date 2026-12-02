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
    /// The compatibility net for the compiler (brief 22, ADR 0025): every script under
    /// <c>Corpus/</c> is compiled and the result compared with the committed golden file beside
    /// it. A golden holds what the compiler told its listener (in order), the intermediate
    /// assembly, and the compiled script (decoded, and as the protobuf bytes that are saved).
    /// Any difference means the compiler changed behaviour for that script.
    ///
    /// To (re)write the goldens, set PHLOX_GOLDEN_UPDATE=1 and run these tests. Only do that
    /// for new corpus files, or for a deliberate change recorded in its own commit.
    /// </summary>
    [TestFixture]
    public class GoldenCorpus
    {
        private static readonly string CorpusRoot = Path.Combine(SourceDirectory(), "..", "Corpus");

        private static bool Updating =>
            Environment.GetEnvironmentVariable("PHLOX_GOLDEN_UPDATE") == "1";

        private static string SourceDirectory([CallerFilePath] string path = "") => Path.GetDirectoryName(path);

        public static IEnumerable<TestCaseData> Scripts() => Cases("*.lsl");

        public static IEnumerable<TestCaseData> Assembly() => Cases("*.plxasm");

        private static IEnumerable<TestCaseData> Cases(string pattern)
        {
            string root = Path.GetFullPath(CorpusRoot);
            return Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
                .OrderBy(path => path, StringComparer.Ordinal)
                .Select(path => new TestCaseData(path).SetName(path));
        }

        [TestCaseSource(nameof(Scripts))]
        public void CompilesAsRecorded(string relativePath)
        {
            Check(relativePath, GoldenRenderer.CompileScript);
        }

        [TestCaseSource(nameof(Assembly))]
        public void AssemblesAsRecorded(string relativePath)
        {
            Check(relativePath, GoldenRenderer.AssembleScript);
        }

        /// <summary>
        /// Not a check: compiles the whole corpus repeatedly and prints the time, for the
        /// before-and-after comparison the port requires. Run with --filter Name=CompileTime.
        /// </summary>
        [Test, Explicit("timing only")]
        public void CompileTime()
        {
            string root = Path.GetFullPath(CorpusRoot);
            string[] sources = Directory.EnumerateFiles(root, "*.lsl", SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.Ordinal)
                .Select(File.ReadAllText).ToArray();

            foreach (string source in sources) new CompilerFrontend(new GoldenRenderer.RecordingListener()).Compile(source);

            const int rounds = 20;
            var timer = Stopwatch.StartNew();
            for (int round = 0; round < rounds; round++)
            {
                foreach (string source in sources) new CompilerFrontend(new GoldenRenderer.RecordingListener()).Compile(source);
            }
            timer.Stop();

            TestContext.Out.WriteLine(String.Format(CultureInfo.InvariantCulture,
                "{0} scripts x {1} rounds: {2:F0} ms total, {3:F1} ms per corpus pass",
                sources.Length, rounds, timer.Elapsed.TotalMilliseconds, timer.Elapsed.TotalMilliseconds / rounds));
        }

        private static void Check(string relativePath, Func<string, string> produce)
        {
            string sourcePath = Path.Combine(CorpusRoot, relativePath);
            string goldenPath = Path.ChangeExtension(sourcePath, ".golden");
            string actual = produce(File.ReadAllText(sourcePath));

            if (Updating)
            {
                File.WriteAllText(goldenPath, actual, new UTF8Encoding(false));
                return;
            }

            Assert.That(File.Exists(goldenPath), Is.True,
                "No golden for " + relativePath + "; generate it with PHLOX_GOLDEN_UPDATE=1.");
            string expected = File.ReadAllText(goldenPath);
            if (expected != actual)
            {
                Assert.Fail("Compiler output differs from " + Path.GetFileName(goldenPath) + ":\n" + FirstDifference(expected, actual));
            }
        }

        private static string FirstDifference(string expected, string actual)
        {
            string[] e = expected.Split('\n');
            string[] a = actual.Split('\n');
            for (int i = 0; i < Math.Max(e.Length, a.Length); i++)
            {
                string el = i < e.Length ? e[i] : "<end>";
                string al = i < a.Length ? a[i] : "<end>";
                if (el != al)
                {
                    return String.Format(CultureInfo.InvariantCulture, "line {0}\n  expected: {1}\n  actual:   {2}", i + 1, el, al);
                }
            }
            return "(no line differs)";
        }
    }
}
