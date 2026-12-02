using System;
using System.IO;
using System.Linq;
using Halcyon.AdminApi.Content;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// Review of brief 43 stage 3 (F8): the content folder is where an administrator puts archives and where saves are written, so it is refused at start-up when it is, or holds, something a process owns:
    /// the configuration directory, the data directory, a configuration file or the blacklist. The message names the setting and the reason and never a file's content.
    /// </summary>
    [TestFixture]
    public sealed class ContentDirectoryRulesTests
    {
        private string m_root;
        private string m_config;
        private string m_data;

        [SetUp]
        public void SetUp()
        {
            m_root = Path.Combine(Path.GetTempPath(), "halcyon-rules-" + Guid.NewGuid().ToString("N"));
            m_config = Path.Combine(m_root, "etc", "config");
            m_data = Path.Combine(m_root, "var", "data");
            Directory.CreateDirectory(m_config);
            Directory.CreateDirectory(m_data);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(m_root, true);
        }

        [Test]
        public void AFolderOfItsOwnIsAccepted()
        {
            Assert.That(ContentDirectoryRules.Problem(Path.Combine(m_root, "archives"), m_config, m_data), Is.Null);
            Assert.That(ContentDirectoryRules.Problem(Path.Combine(m_data, "admin-content"), m_config, m_data), Is.Null, "under the data directory is the default");
        }

        [Test]
        public void TheConfigurationOrDataDirectoryItselfOrAnyDirectoryThatHoldsEitherIsRefused()
        {
            foreach (string bad in new[] { m_config, m_data, m_root, Path.Combine(m_root, "etc"), Path.Combine(m_root, "var"), m_config + Path.DirectorySeparatorChar, Path.Combine(m_data, "..", "data") })
            {
                string problem = ContentDirectoryRules.Problem(bad, m_config, m_data);
                Assert.That(problem, Is.Not.Null, bad);
                Assert.That(problem, Does.Contain("content_directory"));
            }
        }

        [Test]
        public void AFolderHoldingAConfigurationFileOrTheBlacklistIsRefused()
        {
            string folder = Path.Combine(m_root, "archives");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "Halcyon.ini"), "password = hunter2");

            string problem = ContentDirectoryRules.Problem(folder, m_config, m_data);

            Assert.That(problem, Is.Not.Null);
            Assert.That(problem, Does.Contain("content_directory").And.Not.Contain("hunter2"));
            File.Delete(Path.Combine(folder, "Halcyon.ini"));
            File.WriteAllText(Path.Combine(folder, "BLACKLIST.TXT"), "owner x");
            Assert.That(ContentDirectoryRules.Problem(folder, m_config, m_data), Is.Not.Null, "the blacklist, in any case");
            File.Delete(Path.Combine(folder, "BLACKLIST.TXT"));
            Assert.That(ContentDirectoryRules.Problem(folder, m_config, m_data), Is.Null);
        }

        [Test]
        public void TheSettingsReportTheProblemAsAStartUpProblem()
        {
            AdminApiSettings settings = new AdminApiSettings { ContentDirectory = Path.GetFullPath(Halcyon.Framework.Util.configDir()) };

            Assert.That(settings.Problems().Any(p => p.Contains("content_directory")), Is.True, "a content_directory that is the configuration directory stops the API starting");
        }
    }
}
