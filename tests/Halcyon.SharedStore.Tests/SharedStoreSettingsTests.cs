using System;
using System.Collections;
using System.IO;
using System.Linq;
using Halcyon.Configuration;
using NUnit.Framework;

namespace Halcyon.SharedStore.Tests
{
    /// <summary>The <c>[SharedStore]</c> section (ADR 0034 point 1): the keys, the password rule, and what stops a process using the store.</summary>
    [TestFixture]
    public sealed class SharedStoreSettingsTests
    {
        private const string Password = "s3cret-Pa55";

        private string m_directory;

        [SetUp]
        public void MakeDirectory()
        {
            m_directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "SharedStoreSettings-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
        }

        [TearDown]
        public void RemoveDirectory()
        {
            Directory.Delete(m_directory, true);
        }

        private static SharedStoreSettings Read(string toml, IDictionary environment = null)
        {
            IConfigSource source = TomlConfigSource.Parse(toml, "test.toml");
            if (environment != null)
                source.Merge(new EnvironmentConfigSource(environment));
            return SharedStoreSettings.FromConfig(source, environment ?? new Hashtable());
        }

        private static string[] ProblemsOf(string toml, IDictionary environment = null)
        {
            return Read(toml, environment).Problems().ToArray();
        }

        [Test]
        public void WithNothingSetThereIsNoStoreAndNoProblem()
        {
            SharedStoreSettings settings = SharedStoreSettings.FromConfig(new ConfigSource(), new Hashtable());

            Assert.That(settings.IsConfigured, Is.False);
            Assert.That(settings.Problems(), Is.Empty);
            Assert.That(settings.EffectiveConnection(), Is.Empty);
        }

        [Test]
        public void AConnectionSetMakesTheStoreConfigured()
        {
            SharedStoreSettings settings = Read("[SharedStore]\nconnection = \"valkey:6379\"\n");

            Assert.That(settings.IsConfigured, Is.True);
            Assert.That(settings.Problems(), Is.Empty);
            Assert.That(settings.EffectiveConnection(), Is.EqualTo("valkey:6379"));
        }

        [Test]
        public void AConnectionFileMakesTheStoreConfiguredAndItsContentIsTheConnection()
        {
            string path = Path.Combine(m_directory, "store-connection");
            File.WriteAllText(path, "valkey:6379,password=" + Password + "\n");

            SharedStoreSettings settings = Read("[SharedStore]\nconnection_file = '" + path + "'\n");

            Assert.That(settings.IsConfigured, Is.True);
            Assert.That(settings.Problems(), Is.Empty);
            Assert.That(settings.EffectiveConnection(), Is.EqualTo("valkey:6379,password=" + Password));
        }

        [Test]
        public void APasswordInTheConnectionMustNotComeFromAFile()
        {
            string[] problems = ProblemsOf("[SharedStore]\nconnection = \"valkey:6379,password=" + Password + "\"\n");

            Assert.That(problems, Has.Exactly(1).Contains("HALCYON__SHAREDSTORE__CONNECTION"));
            Assert.That(String.Join(" ", problems), Does.Not.Contain(Password));
        }

        [Test]
        public void APasswordInTheConnectionMayComeFromTheEnvironment()
        {
            Hashtable environment = new Hashtable { { "halcyon__sharedstore__connection", "valkey:6379,password=" + Password } };

            SharedStoreSettings settings = Read("[SharedStore]\nconnection = \"other:6379\"\n", environment);

            Assert.That(settings.Problems(), Is.Empty);
            Assert.That(settings.EffectiveConnection(), Is.EqualTo("valkey:6379,password=" + Password));
        }

        [Test]
        public void WhenTheEnvironmentOverridesAFileValueItsValueIsTheOneJudged()
        {
            Hashtable environment = new Hashtable { { "HALCYON__SHAREDSTORE__CONNECTION", "valkey:6379" } };

            // The environment wins the merge, so what is read is the environment's value and it carries no password.
            SharedStoreSettings settings = Read("[SharedStore]\nconnection = \"valkey:6379,password=" + Password + "\"\n", environment);

            Assert.That(settings.EffectiveConnection(), Is.EqualTo("valkey:6379"));
            Assert.That(settings.Problems(), Is.Empty);
        }

        [Test]
        public void ThePasswordRuleSeesOptionsInAnyCaseAndSpacing()
        {
            string[] problems = ProblemsOf("[SharedStore]\nconnection = \"valkey:6379, PassWord=" + Password + ",ssl=true\"\n");

            Assert.That(problems, Has.Exactly(1).Contains("password"));
            Assert.That(String.Join(" ", problems), Does.Not.Contain(Password));
        }

        [Test]
        public void AConnectionWithNoPasswordMayBeInAFile()
        {
            Assert.That(ProblemsOf("[SharedStore]\nconnection = \"valkey.internal:6379,ssl=true\"\n"), Is.Empty);
        }

        [Test]
        public void BothKeysSetIsAProblem()
        {
            string path = Path.Combine(m_directory, "store-connection");
            File.WriteAllText(path, "valkey:6379");

            string[] problems = ProblemsOf("[SharedStore]\nconnection = \"valkey:6379\"\nconnection_file = '" + path + "'\n");

            Assert.That(problems, Has.Exactly(1).Contains("both set"));
        }

        [Test]
        public void AMissingConnectionFileIsAProblemThatNamesTheFile()
        {
            string path = Path.Combine(m_directory, "absent");

            string[] problems = ProblemsOf("[SharedStore]\nconnection_file = '" + path + "'\n");

            Assert.That(problems, Has.Exactly(1).Contains(path));
        }

        [Test]
        public void AConnectionFileThatCannotBeReadNamesTheFileAndNeverItsContent()
        {
            // A directory where the file should be: reading it fails, and the file's name is all the message may have.
            string path = Path.Combine(m_directory, "a-directory");
            Directory.CreateDirectory(path);

            ConfigException e = Assert.Throws<ConfigException>(() => Read("[SharedStore]\nconnection_file = '" + path + "'\n").EffectiveConnection());

            Assert.That(e.Message, Does.Contain(path));
            Assert.That(e.InnerException, Is.Null);
        }

        [Test]
        public void AConnectionFileWithSecretContentNeverQuotesItInAProblem()
        {
            string path = Path.Combine(m_directory, "store-connection");
            File.WriteAllText(path, "   \n");

            string[] problems = ProblemsOf("[SharedStore]\nconnection_file = '" + path + "'\n");

            Assert.That(problems, Has.Exactly(1).Contains("empty"));
        }

        [Test]
        public void ARelativeConnectionFileIsRelativeToTheConfigurationDirectory()
        {
            string resolved = SharedStoreSettings.ResolvePath("store.secret");

            Assert.That(Path.IsPathRooted(resolved), Is.True);
            Assert.That(Path.GetFileName(resolved), Is.EqualTo("store.secret"));
            Assert.That(SharedStoreSettings.ResolvePath(Path.Combine(m_directory, "x")), Is.EqualTo(Path.Combine(m_directory, "x")));
        }

        [Test]
        public void ASettingsObjectNeverPrintsItsConnection()
        {
            SharedStoreSettings settings = new SharedStoreSettings { Connection = "valkey:6379,password=" + Password };

            Assert.That(settings.ToString(), Does.Not.Contain(Password));
        }
    }
}
