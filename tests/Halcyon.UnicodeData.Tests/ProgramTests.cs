using System;
using System.IO;
using NUnit.Framework;

namespace Halcyon.UnicodeData.Tests
{
    /// <summary>The generator's command line: it writes the file, <c>--check</c> compares without writing, a bad line or a mixed release stops it, and nothing is run or downloaded.</summary>
    [TestFixture]
    public class ProgramTests
    {
        private string m_dir;

        [SetUp]
        public void SetUp()
        {
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-unicodedata-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_dir);
            File.WriteAllText(Path.Combine(m_dir, "confusables.txt"), "# confusables.txt\n# Date: 2026-08-06, 01:05:35 GMT\n# Version: 18.0.0\n\n0030 ;\t004F ;\tMA\t# zero\n");
            File.WriteAllText(Path.Combine(m_dir, "IdentifierStatus.txt"), "# IdentifierStatus.txt\n# Date: 2026-04-13, 16:55:34 GMT\n# Version: 18.0.0\n\n0027 ; Allowed # apostrophe\n");
            File.WriteAllText(Path.Combine(m_dir, "DerivedCoreProperties.txt"), "# DerivedCoreProperties-18.0.0.txt\n# Date: 2026-08-07, 16:19:42 GMT\n\n00AD ; Default_Ignorable_Code_Point # Cf SOFT HYPHEN\n");
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(m_dir, true);
        }

        private string[] Args(string output, params string[] more)
        {
            string[] basic =
            {
                "--confusables", Path.Combine(m_dir, "confusables.txt"), "--identifier-status", Path.Combine(m_dir, "IdentifierStatus.txt"),
                "--derived-core-properties", Path.Combine(m_dir, "DerivedCoreProperties.txt"), "--output", output,
            };
            string[] all = new string[basic.Length + more.Length];
            basic.CopyTo(all, 0);
            more.CopyTo(all, basic.Length);
            return all;
        }

        private static int Run(string[] args, out string error)
        {
            StringWriter output = new StringWriter();
            StringWriter errors = new StringWriter();
            int code = Program.Run(args, output, errors);
            error = errors.ToString();
            return code;
        }

        [Test]
        public void ItWritesTheFileAndACheckAgainstItPassesUntilItIsEdited()
        {
            string target = Path.Combine(m_dir, "out.g.cs");

            Assert.That(Run(Args(target), out _), Is.EqualTo(0));
            Assert.That(File.ReadAllText(target), Does.Contain("UnicodeVersion = \"18.0.0\""));
            Assert.That(Run(Args(target, "--check"), out _), Is.EqualTo(0), "what a regeneration writes");

            File.AppendAllText(target, "// edited by hand\n");
            Assert.That(Run(Args(target, "--check"), out _), Is.EqualTo(1), "a file that differs is a failure");
        }

        [Test]
        public void ACheckWritesNothing()
        {
            string target = Path.Combine(m_dir, "never.g.cs");

            Assert.That(Run(Args(target, "--check"), out _), Is.EqualTo(1));
            Assert.That(File.Exists(target), Is.False);
        }

        [Test]
        public void ABadLineOrAMixOfReleasesStopsItWithAMessageAndWritesNothing()
        {
            string target = Path.Combine(m_dir, "out.g.cs");
            File.AppendAllText(Path.Combine(m_dir, "confusables.txt"), "not a line\n");
            Assert.That(Run(Args(target), out string error), Is.EqualTo(1));
            Assert.That(error, Does.Contain("line"));
            Assert.That(File.Exists(target), Is.False);

            SetUp2();
            File.WriteAllText(Path.Combine(m_dir, "IdentifierStatus.txt"), "# IdentifierStatus.txt\n# Date: 2025-04-13, 16:55:34 GMT\n# Version: 17.0.0\n\n0027 ; Allowed\n");
            Assert.That(Run(Args(target), out error), Is.EqualTo(1));
            Assert.That(error, Does.Contain("version"));
        }

        private void SetUp2()
        {
            File.WriteAllText(Path.Combine(m_dir, "confusables.txt"), "# confusables.txt\n# Date: 2026-08-06, 01:05:35 GMT\n# Version: 18.0.0\n\n0030 ;\t004F ;\tMA\t# zero\n");
        }

        [TestCase("")]
        [TestCase("--confusables")]
        [TestCase("--unknown x")]
        public void AnIncompleteCommandLineIsRefused(string line)
        {
            Assert.That(Run(line.Length == 0 ? new string[0] : line.Split(' '), out string error), Is.EqualTo(2));
            Assert.That(error, Does.Contain("Usage"));
        }
    }
}
