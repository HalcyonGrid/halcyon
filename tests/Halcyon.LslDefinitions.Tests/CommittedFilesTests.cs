using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;

namespace Halcyon.LslDefinitions.Tests
{
    /// <summary>
    /// The committed files against a regeneration: running the generator on the committed copy of <c>lsl_definitions.yaml</c> reproduces every committed generated file byte for byte, offline.
    /// The same comparison is <c>mise run lsl-definitions:check</c>. A new generated file is added to <see cref="Generator.Outputs"/> and is covered here without a change to the test.
    /// </summary>
    [TestFixture]
    public class CommittedFilesTests
    {
        private static string RepositoryRoot()
        {
            DirectoryInfo dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Halcyon.slnx")))
                dir = dir.Parent;
            Assert.That(dir, Is.Not.Null, "Halcyon.slnx not found above the test directory");
            return dir.FullName;
        }

        private static string Read(string relative)
        {
            return File.ReadAllText(Path.Combine(RepositoryRoot(), relative), new UTF8Encoding(false, true));
        }

        private static UpstreamSource Source()
        {
            return UpstreamSource.Parse(Read(Program.DefaultSource));
        }

        private static LslDefinitionSet Definitions()
        {
            return DefinitionReader.Parse(Read(Program.DefaultDefinitions));
        }

        [Test]
        public void EveryGeneratedFileIsWhatARegenerationFromTheCommittedDefinitionsWritesByteForByte()
        {
            foreach (GeneratedFile file in Generator.Outputs(Definitions(), Source()))
            {
                byte[] committed = File.ReadAllBytes(Path.Combine(RepositoryRoot(), file.Path));

                Assert.That(committed, Is.EqualTo(new UTF8Encoding(false).GetBytes(file.Text)), file.Path + " differs from a regeneration: run mise run lsl-definitions:build");
            }
        }

        [Test]
        public void TheSourceRecordNamesTheUpstreamRepositoryAFullCommitIdAndADate()
        {
            UpstreamSource source = Source();

            Assert.That(source.Repository, Is.EqualTo("https://github.com/secondlife/lsl-definitions"));
            Assert.That(source.Commit, Does.Match("^[0-9a-f]{40}$"));
            Assert.That(source.Date, Does.Match(@"^\d{4}-\d{2}-\d{2}$"));
            Assert.That(source.Licence, Does.StartWith("MIT"));
        }

        [Test]
        public void TheCommittedFixtureCarriesTheSourceRecordInItsHeader()
        {
            UpstreamSource source = Source();
            string header = string.Join("\n", Read(Generator.NameFixturePath).Split('\n').TakeWhile(l => l.StartsWith("#")));

            Assert.That(header, Does.Contain(source.Repository).And.Contain(source.Commit).And.Contain(source.Date).And.Contain(source.Licence));
        }

        [Test]
        public void TheCommittedDefinitionsHoldTheCountsTheGuardCounts()
        {
            LslDefinitionSet set = Definitions();

            Assert.That(set.Functions.Count(f => !f.Private), Is.EqualTo(522));
            Assert.That(set.Constants.Count(c => !c.Private), Is.EqualTo(1080));
            Assert.That(set.Events.Count, Is.EqualTo(43));
        }

        [Test]
        public void NoGeneratedFileNamesALocalPath()
        {
            foreach (GeneratedFile file in Generator.Outputs(Definitions(), Source()))
                Assert.That(file.Text, Does.Not.Contain("/home/").And.Not.Contain("lsl-definitions/lsl"), file.Path);
        }
    }
}
