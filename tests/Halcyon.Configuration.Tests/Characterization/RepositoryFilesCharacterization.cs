using System;
using System.IO;
using System.Text;
using NUnit.Framework;

namespace Halcyon.Configuration.Tests.Characterization
{
    /// <summary>
    /// A snapshot of every section, key and value that nini-core reads from the INI files shipped in the repository.
    /// (tests/ChattelTests/ChattelTests.ini is Chattel's own format, not Nini's, and is not covered.)
    /// Set HALCYON_UPDATE_SNAPSHOTS=1 to rewrite the snapshots from the engine under test; do that with the Nini
    /// engine only, and only on purpose.
    /// </summary>
    public class RepositoryFilesCharacterization : EngineTestBase
    {
        public RepositoryFilesCharacterization(IConfigEngine engine) : base(engine) { }

        private static string RepositoryRoot()
        {
            DirectoryInfo dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Halcyon.slnx")))
                dir = dir.Parent;
            Assert.That(dir, Is.Not.Null, "Halcyon.slnx not found above " + TestContext.CurrentContext.TestDirectory);
            return dir.FullName;
        }

        private static string Dump(IConfigDoc doc)
        {
            StringBuilder text = new StringBuilder();
            foreach (string name in doc.SectionNames)
            {
                IConfigSection section = doc.Section(name);
                text.Append('[').Append(name).Append("]\n");
                string[] keys = section.Keys;
                string[] values = section.Values;
                for (int i = 0; i < keys.Length; i++)
                    text.Append(keys[i]).Append('=').Append(values[i]).Append('\n');
                text.Append('\n');
            }
            return text.ToString();
        }

        [TestCase("bin/Halcyon.sample.ini", "Halcyon.sample.ini.txt")]
        [TestCase("bin/aperture.sample.ini", "aperture.sample.ini.txt")]
        public void TheSampleReadsAsRecorded(string repositoryPath, string snapshot)
        {
            string text = File.ReadAllText(Path.Combine(RepositoryRoot(), repositoryPath));
            string actual = Dump(Ini(text));
            string snapshotPath = Path.Combine(RepositoryRoot(), "tests/Halcyon.Configuration.Tests/Snapshots", snapshot);

            if (Environment.GetEnvironmentVariable("HALCYON_UPDATE_SNAPSHOTS") == "1")
            {
                File.WriteAllText(snapshotPath, actual, new UTF8Encoding(false));
                Assert.Inconclusive("snapshot rewritten");
            }

            Assert.That(actual, Is.EqualTo(File.ReadAllText(snapshotPath)));
        }

        [Test]
        public void AnIniDocumentSavesWithItsSectionsAndKeysInOrder()
        {
            if (!IsNini)
                Assert.Ignore("the layer saves TOML, tested in TomlSaveTests");

            IConfigDoc doc = Ini("; header\n[A]\nx = 1 ; trailing\n\n; about y\ny = \"two words\"\n[B]\nz = 3\n");
            doc.Section("A").Set("w", 0);
            doc.AddSection("C").Set("k", "v");
            // Comments on their own line survive; a trailing comment does not (the keys are rewritten from
            // the configuration, not from the document); values lose their quotes.
            Assert.That(doc.Save().Replace("\r\n", "\n"), Is.EqualTo(
                "; header\n[A]\nx = 1\n\n; about y\ny = two words\nw = 0\n[B]\nz = 3\n[C]\nk = v\n"));
        }
    }
}
