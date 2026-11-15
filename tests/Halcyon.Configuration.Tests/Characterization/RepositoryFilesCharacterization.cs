using System;
using System.IO;
using System.Text;
using NUnit.Framework;

namespace Halcyon.Configuration.Tests.Characterization
{
    /// <summary>
    /// A snapshot of every section, key and value that nini-core read from the last INI samples shipped (kept in Fixtures/ now that the shipped samples are TOML).
    /// (tests/ChattelTests/ChattelTests.ini is Chattel's own format, not Nini's, and is not covered.)
    /// The snapshots were written from nini-core and
    /// are compared against the legacy reader; set HALCYON_UPDATE_SNAPSHOTS=1 to rewrite them, only on purpose.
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

        [TestCase("tests/Halcyon.Configuration.Tests/Fixtures/Halcyon.sample.ini", "Halcyon.sample.ini.txt")]
        [TestCase("tests/Halcyon.Configuration.Tests/Fixtures/aperture.sample.ini", "aperture.sample.ini.txt")]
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

    }
}
