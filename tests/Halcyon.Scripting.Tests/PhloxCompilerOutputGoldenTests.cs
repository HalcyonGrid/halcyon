using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Makes <see cref="PhloxConstants.CompilerOutputVersion"/> impossible to forget (ADR 0047 point 3). The real compiler compiles every script of the Phlox golden corpus
    /// (<c>tests/Halcyon.Phlox.Tests/Corpus/**/*.lsl</c>: the grammar, the operator matrix, the programs, the repository's own scripts, and the invalid ones, for which the output is "no script"), the
    /// protobuf form of each result is hashed, and one hash over all of them is compared with the value committed here. A compiler change that alters what any of those scripts compile to changes the
    /// hash, and the test fails until the person who made it bumps the version and updates the hash in one commit: then a region on the new compiler never runs a saved state on code it was not captured on.
    /// <para>
    /// The Phlox project's own golden files say which script changed and how (<c>PHLOX_GOLDEN_UPDATE=1</c>, see its Corpus README); this test says what that change costs a grid.
    /// </para>
    /// </summary>
    [TestFixture]
    public class PhloxCompilerOutputGoldenTests
    {
        /// <summary>
        /// The hash of the corpus's compiled output under each compiler-output version, oldest first. A compiler change on purpose bumps <see cref="PhloxConstants.CompilerOutputVersion"/> and adds the
        /// line for the new version; the history stays so that a reviewer sees the bump in the diff. (A script added to the corpus changes the hash without a compiler change: then the current
        /// line is replaced and the version stays.)
        /// </summary>
        private static readonly Dictionary<int, string> GoldenHashes = new Dictionary<int, string>
        {
            [1] = "1f476d1598bbd336487eadbf94850587638e19abc3bc51a3694263d73d02b491",
            [2] = "638a8787641764c078ce9c4a9d452a60527ea7b22b752e801bec81c931666570",
            [3] = "638a8787641764c078ce9c4a9d452a60527ea7b22b752e801bec81c931666570",
        };

        /// <summary>Halcyon.Framework registers its protobuf surrogates when it loads and cannot once a serializer exists: load it before any script is serialised.</summary>
        [OneTimeSetUp]
        public void LoadTheFrameworkFirst()
        {
            RuntimeHelpers.RunClassConstructor(typeof(PhloxConstants).TypeHandle);
        }

        private sealed class Listener : ILSLListener
        {
            public void Info(string message) { }
            public void Error(string message) { }
            public bool HasErrors() { return false; }
            public void CompilationFinished() { }
        }

        private static string CorpusRoot([CallerFilePath] string path = "") =>
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path), "..", "Halcyon.Phlox.Tests", "Corpus"));

        /// <summary>One line per script of the corpus, in a fixed order: its path and the SHA-256 of its compiled script's protobuf form, or "none" when the compiler produces no script.</summary>
        internal static IEnumerable<string> CompiledLines()
        {
            string root = CorpusRoot();
            foreach (string path in Directory.EnumerateFiles(root, "*.lsl", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(root, p).Replace('\\', '/')).OrderBy(p => p, StringComparer.Ordinal))
            {
                string source = File.ReadAllText(Path.Combine(root, path));
                string result;
                try
                {
                    CompiledScript script = new Halcyon.Phlox.Glue.CompilerFrontend(new Listener(), true).Compile(source);
                    if (script == null)
                    {
                        result = "none";
                    }
                    else
                    {
                        using (MemoryStream stream = new MemoryStream())
                        {
                            ProtoBuf.Serializer.Serialize(stream, SerializedScript.FromCompiledScript(script));
                            result = Convert.ToHexString(SHA256.HashData(stream.ToArray())).ToLowerInvariant();
                        }
                    }
                }
                catch (Exception e)
                {
                    result = "throws " + e.GetType().Name;
                }

                yield return path + " " + result;
            }
        }

        internal static string CorpusHash(out int scripts)
        {
            string[] lines = CompiledLines().ToArray();
            scripts = lines.Length;
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines)))).ToLowerInvariant();
        }

        [Test]
        public void TheCorpusIsThereAndIsLargeEnoughToMeanSomething()
        {
            CorpusHash(out int scripts);

            Assert.That(scripts, Is.GreaterThan(400), "the Phlox golden corpus (tests/Halcyon.Phlox.Tests/Corpus) is what this hash is over");
        }

        [Test]
        public void TheCompilersOutputIsWhatTheStampWasSetFor()
        {
            string hash = CorpusHash(out int scripts);

            Assert.That(GoldenHashes.ContainsKey(PhloxConstants.CompilerOutputVersion), Is.True,
                "PhloxConstants.CompilerOutputVersion is " + PhloxConstants.CompilerOutputVersion.ToString(CultureInfo.InvariantCulture) + " and has no golden hash here: add the line for it");
            Assert.That(hash, Is.EqualTo(GoldenHashes[PhloxConstants.CompilerOutputVersion]),
                "the compiler's output changed: bump PhloxConstants.CompilerOutputVersion and update the golden hash " +
                "(the compiler now compiles " + scripts.ToString(CultureInfo.InvariantCulture) + " corpus scripts to hash " + hash + "; stamp now " +
                PhloxConstants.CompilerOutputVersion.ToString(CultureInfo.InvariantCulture) + "). If this is a corpus change only (a script added to the corpus), update the hash and leave the version.");
        }
    }
}
