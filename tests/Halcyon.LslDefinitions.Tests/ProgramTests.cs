using System;
using System.IO;
using NUnit.Framework;

namespace Halcyon.LslDefinitions.Tests
{
    /// <summary>The command line: it writes the generated files under a root, <c>--check</c> compares without writing, a bad line or a bad file stops it.</summary>
    [TestFixture]
    public class ProgramTests
    {
        private string m_dir;

        [SetUp]
        public void SetUp()
        {
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-lsldefinitions-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(m_dir, "tools/Halcyon.LslDefinitions/upstream"));
            File.WriteAllText(Path.Combine(m_dir, Program.DefaultDefinitions), SampleDefinitions.Yaml);
            File.WriteAllText(Path.Combine(m_dir, Program.DefaultSource), SampleDefinitions.Source);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(m_dir, true);
        }

        private int Run(out string output, out string error, params string[] args)
        {
            StringWriter o = new StringWriter();
            StringWriter e = new StringWriter();
            int code = Program.Run(args, o, e);
            output = o.ToString();
            error = e.ToString();
            return code;
        }

        private string Target
        {
            get { return Path.Combine(m_dir, Generator.NameFixturePath); }
        }

        [Test]
        public void ItWritesEveryGeneratedFileUnderTheRootFromTheCommittedCopyByDefault()
        {
            int code = Run(out string output, out string error, "--root", m_dir);

            Assert.That(code, Is.EqualTo(0), error);
            Assert.That(File.ReadAllText(Target), Does.Contain("F\tllSecond\t-\tdefs\tkey llSecond(integer a, rotation b)"));
            Assert.That(output, Does.Contain("Wrote"));
        }

        [Test]
        public void CheckPassesAfterAWriteAndWritesNothing()
        {
            Run(out _, out _, "--root", m_dir);
            DateTime written = File.GetLastWriteTimeUtc(Target);

            int code = Run(out string output, out _, "--root", m_dir, "--check");

            Assert.That(code, Is.EqualTo(0));
            Assert.That(output, Does.Contain("is what a regeneration writes"));
            Assert.That(File.GetLastWriteTimeUtc(Target), Is.EqualTo(written));
        }

        [Test]
        public void CheckFailsWhenTheFileIsMissingOrDiffersAndWritesNothing()
        {
            Assert.That(Run(out _, out _, "--root", m_dir, "--check"), Is.EqualTo(1), "no file yet");
            Assert.That(File.Exists(Target), Is.False);

            Run(out _, out _, "--root", m_dir);
            File.AppendAllText(Target, "C\tEXTRA\t-\tdefs\tinteger = 1\n");
            int code = Run(out string output, out _, "--root", m_dir, "--check");

            Assert.That(code, Is.EqualTo(1));
            Assert.That(output, Does.Contain("differs"));
            Assert.That(File.ReadAllText(Target), Does.Contain("EXTRA"));
        }

        [Test]
        public void ExplicitFilesReplaceTheDefaults()
        {
            string other = Path.Combine(m_dir, "other.yaml");
            File.WriteAllText(other, SampleDefinitions.Yaml.Replace("llFirst", "llThird"));

            int code = Run(out _, out string error, "--root", m_dir, "--definitions", other);

            Assert.That(code, Is.EqualTo(0), error);
            Assert.That(File.ReadAllText(Target), Does.Contain("llThird").And.Not.Contain("llFirst"));
        }

        [TestCase("--nonsense")]
        [TestCase("--root")]
        public void ABadCommandLineIsRefusedWithUsage(string arg)
        {
            int code = Run(out _, out string error, arg);

            Assert.That(code, Is.EqualTo(2));
            Assert.That(error, Does.Contain("Usage"));
        }

        [Test]
        public void ABadDefinitionsFileStopsItWithExitOneAndWritesNothing()
        {
            File.WriteAllText(Path.Combine(m_dir, Program.DefaultDefinitions), "functions: [unclosed\n");

            int code = Run(out _, out string error, "--root", m_dir);

            Assert.That(code, Is.EqualTo(1));
            Assert.That(error, Is.Not.Empty);
            Assert.That(File.Exists(Target), Is.False);
        }

        [Test]
        public void AMissingDefinitionsFileStopsItWithExitOne()
        {
            File.Delete(Path.Combine(m_dir, Program.DefaultDefinitions));

            Assert.That(Run(out _, out string error, "--root", m_dir), Is.EqualTo(1));
            Assert.That(error, Is.Not.Empty);
        }
    }
}
