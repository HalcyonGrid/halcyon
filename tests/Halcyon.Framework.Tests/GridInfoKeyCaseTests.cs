using System.Collections;
using System.Xml;
using Halcyon.Configuration;
using Halcyon.Framework.Communications.Services;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// <c>[GridInfo]</c> keys set from the environment (ADR 0016 decision 4): a variable name is upper case (<c>HALCYON__GRIDINFO__LOGIN</c>) and the configuration keeps the spelling it was first
    /// given, so the key used to reach a viewer as <c>&lt;LOGIN&gt;</c>, which no viewer reads. The rule: a key written entirely in upper case (what an environment variable gives) is published in
    /// lower case, like every key the viewers and launchers read (<c>login</c>, <c>gridname</c>, <c>gridnick</c>, <c>welcome</c>, ...); a key with any lower-case letter is published as written.
    /// </summary>
    [TestFixture]
    public class GridInfoKeyCaseTests
    {
        private static ConfigSource Environment(params string[] nameAndValue)
        {
            Hashtable variables = new Hashtable();
            for (int i = 0; i < nameAndValue.Length; i += 2)
                variables[nameAndValue[i]] = nameAndValue[i + 1];
            return new EnvironmentConfigSource(variables);
        }

        private static XmlDocument Rest(IConfigSource source)
        {
            XmlDocument document = new XmlDocument();
            document.LoadXml(new GridInfoService(source).RestGetGridInfoMethod(null, null, null, null, null));
            return document;
        }

        [Test]
        public void ALoginSetFromTheEnvironmentReachesAViewerAsLogin()
        {
            XmlDocument document = Rest(Environment("HALCYON__GRIDINFO__LOGIN", "https://grid.example.org/login/"));

            Assert.That(document.SelectSingleNode("/gridinfo/login")?.InnerText, Is.EqualTo("https://grid.example.org/login/"));
            Assert.That(document.SelectSingleNode("/gridinfo/LOGIN"), Is.Null, "no upper-case twin");
        }

        [Test]
        public void TheXmlRpcReplyCarriesTheLowerCaseKeyToo()
        {
            Hashtable data = (Hashtable)new GridInfoService(Environment("HALCYON__GRIDINFO__LOGIN", "https://grid.example.org/login/", "HALCYON__GRIDINFO__GRIDNAME", "Example Grid")).XmlRpcGridInfoMethod(null, null).Value;

            Assert.That(data["login"], Is.EqualTo("https://grid.example.org/login/"));
            Assert.That(data["gridname"], Is.EqualTo("Example Grid"));
            Assert.That(data.ContainsKey("LOGIN"), Is.False);
            Assert.That(data.ContainsKey("GRIDNAME"), Is.False);
        }

        [Test]
        public void EveryKeyTheDocumentationListsIsLowerCaseWhenSetFromTheEnvironment()
        {
            string[] keys = { "gridname", "gridnick", "gridmanagement", "login", "economy", "welcome", "about", "help", "tos", "gridstatus", "register", "password", "slurl_base" };
            Hashtable variables = new Hashtable();
            foreach (string key in keys)
                variables["HALCYON__GRIDINFO__" + key.ToUpperInvariant()] = "value-of-" + key;

            Hashtable data = (Hashtable)new GridInfoService(new EnvironmentConfigSource(variables)).XmlRpcGridInfoMethod(null, null).Value;

            foreach (string key in keys)
                Assert.That(data[key], Is.EqualTo("value-of-" + key), key);
            foreach (object key in data.Keys)
                Assert.That(key, Is.EqualTo(((string)key).ToLowerInvariant()), "every key published is lower case");
        }

        [Test]
        public void AnEnvironmentValueReplacesTheFilesAndTheKeyIsStillOneLowerCaseKey()
        {
            ConfigSource source = TomlConfigSource.Parse("[GridInfo]\nlogin = \"http://file.example:8002/\"\ngridname = \"From The File\"\n", "test");
            source.Merge(Environment("HALCYON__GRIDINFO__LOGIN", "https://env.example/login/"));

            Hashtable data = (Hashtable)new GridInfoService(source).XmlRpcGridInfoMethod(null, null).Value;

            Assert.That(data["login"], Is.EqualTo("https://env.example/login/"));
            Assert.That(data["gridname"], Is.EqualTo("From The File"));
        }

        [Test]
        public void AnEnvironmentVariableThatNamesTheKeyInLowerCaseStillWorks()
        {
            // The spelling the Compose overlay used while the case was not normalised.
            XmlDocument document = Rest(Environment("HALCYON__GRIDINFO__login", "https://grid.example.org/login/"));

            Assert.That(document.SelectSingleNode("/gridinfo/login")?.InnerText, Is.EqualTo("https://grid.example.org/login/"));
        }

        [Test]
        public void AKeyWithAnyLowerCaseLetterKeepsItsCase()
        {
            ConfigSource source = TomlConfigSource.Parse("[GridInfo]\nlogin = \"http://file.example:8002/\"\nMyExtraKey = \"kept\"\nGRIDNICK = \"nick\"\n", "test");

            Hashtable data = (Hashtable)new GridInfoService(source).XmlRpcGridInfoMethod(null, null).Value;

            Assert.That(data["MyExtraKey"], Is.EqualTo("kept"), "a mixed-case key is published as written");
            Assert.That(data["gridnick"], Is.EqualTo("nick"), "an all-upper-case key is what an environment variable gives, in a file or not");
            Assert.That(data.ContainsKey("myextrakey"), Is.False);
        }

        [Test]
        public void TheGridPagesAreNotAddedAgainForAKeyTheEnvironmentSetInUpperCase()
        {
            ConfigSource source = TomlConfigSource.Parse("[GridPages]\npublic_url = \"http://pages.example:8009\"\n", "test");
            source.Merge(Environment("HALCYON__GRIDINFO__WELCOME", "https://splash.example/"));

            Hashtable data = (Hashtable)new GridInfoService(source).XmlRpcGridInfoMethod(null, null).Value;

            Assert.That(data["welcome"], Is.EqualTo("https://splash.example/"), "the operator's key wins");
            Assert.That(data["about"], Is.EqualTo("http://pages.example:8009/about"));
            Assert.That(data.ContainsKey("WELCOME"), Is.False);
        }

        [Test]
        public void SimulatorFeaturesAndTheGridInfoAgreeOnTheLoginSetFromTheEnvironment()
        {
            // The region reads [GridInfo] login case-insensitively (the configuration ignores case in lookups), so the value was never lost: only the published key was wrong.
            IConfigSource source = Environment("HALCYON__GRIDINFO__LOGIN", "https://grid.example.org/login/");

            Assert.That(source.Configs["GridInfo"].GetString("login"), Is.EqualTo("https://grid.example.org/login/"));
        }
    }
}
