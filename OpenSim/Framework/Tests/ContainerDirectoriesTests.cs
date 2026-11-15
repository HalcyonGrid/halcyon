using System;
using System.IO;
using NUnit.Framework;

namespace OpenSim.Framework.Tests
{
    /// <summary>
    /// Where a process reads its configuration and writes its files: the working directory, or the directories the
    /// container images name in HALCYON_CONFIG_DIR and HALCYON_DATA_DIR (ADR 0028).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ContainerDirectoriesTests
    {
        private string m_config;
        private string m_data;

        [SetUp]
        public void Remember()
        {
            m_config = Environment.GetEnvironmentVariable("HALCYON_CONFIG_DIR");
            m_data = Environment.GetEnvironmentVariable("HALCYON_DATA_DIR");
        }

        [TearDown]
        public void Restore()
        {
            Environment.SetEnvironmentVariable("HALCYON_CONFIG_DIR", m_config);
            Environment.SetEnvironmentVariable("HALCYON_DATA_DIR", m_data);
        }

        [Test]
        public void WithNothingSetBothAreTheWorkingDirectory()
        {
            Environment.SetEnvironmentVariable("HALCYON_CONFIG_DIR", null);
            Environment.SetEnvironmentVariable("HALCYON_DATA_DIR", "  ");

            Assert.That(Util.configDir(), Is.EqualTo("."));
            Assert.That(Util.dataDir(), Is.EqualTo("."));
        }

        [Test]
        public void TheVariablesMoveThem()
        {
            Environment.SetEnvironmentVariable("HALCYON_CONFIG_DIR", "/config");
            Environment.SetEnvironmentVariable("HALCYON_DATA_DIR", "/data");

            Assert.That(Util.configDir(), Is.EqualTo("/config"));
            Assert.That(Util.dataDir(), Is.EqualTo("/data"));
        }

        [Test]
        public void TheStatusFileOfAProcessWithoutAPidfileSwitchGoesToTheDataDirectory()
        {
            string directory = Path.Combine(Path.GetTempPath(), "halcyon-pid-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                Environment.SetEnvironmentVariable("HALCYON_DATA_DIR", directory);

                PIDFileManager manager = new PIDFileManager(null);

                Assert.That(Path.GetDirectoryName(manager.PidFile), Is.EqualTo(directory));
                Assert.That(File.Exists(manager.PidFile), Is.True);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        [Test]
        public void AnExplicitPidfileIsWhereItWasPut()
        {
            string file = Path.Combine(Path.GetTempPath(), "halcyon-" + Guid.NewGuid().ToString("N") + ".pid");
            Environment.SetEnvironmentVariable("HALCYON_DATA_DIR", "/nonexistent");
            try
            {
                PIDFileManager manager = new PIDFileManager(file);

                Assert.That(manager.PidFile, Is.EqualTo(file));
                Assert.That(File.Exists(file), Is.True);
            }
            finally
            {
                File.Delete(file);
            }
        }
    }
}
