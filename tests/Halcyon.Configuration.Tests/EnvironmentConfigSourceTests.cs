using System.Collections;
using System.Linq;
using NUnit.Framework;

namespace Halcyon.Configuration.Tests
{
    [TestFixture]
    public class EnvironmentConfigSourceTests
    {
        [Test]
        public void SectionAndKeyAreSplitOnDoubleUnderscoreAndKeepTheEnvironmentSpelling()
        {
            IConfigSource source = new EnvironmentConfigSource(new Hashtable
            {
                { "HALCYON__STARTUP__GRIDMODE", "true" },
                { "HALCYON__Network__http_listener_port", "9000" },
                { "PATH", "/usr/bin" },
                { "HALCYON_NOT_THIS", "x" },
            });

            Assert.That(source.Configs.Select(c => c.Name), Is.EquivalentTo(new[] { "STARTUP", "Network" }));
            Assert.That(source.Configs["startup"].GetBoolean("gridmode"), Is.True);
            Assert.That(source.Configs["network"].GetInt("HTTP_LISTENER_PORT"), Is.EqualTo(9000));
        }

        [Test]
        public void ThePrefixIsMatchedWithoutRegardToCase()
        {
            IConfigSource source = new EnvironmentConfigSource(new Hashtable { { "halcyon__startup__x", "1" } });
            Assert.That(source.Configs["Startup"].GetInt("x"), Is.EqualTo(1));
        }

        [TestCase("HALCYON__")]
        [TestCase("HALCYON__STARTUP")]
        [TestCase("HALCYON__STARTUP__")]
        [TestCase("HALCYON____KEY")]
        [TestCase("HALCYON__A__B__C")]
        public void NamesThatDoNotSplitIntoExactlyASectionAndAKeyAreIgnored(string name)
        {
            IConfigSource source = new EnvironmentConfigSource(new Hashtable { { name, "1" } });
            Assert.That(source.Configs.Count, Is.EqualTo(0));
        }

        [Test]
        public void AnEmptyValueIsAnEmptyString()
        {
            IConfigSource source = new EnvironmentConfigSource(new Hashtable { { "HALCYON__S__K", "" } });
            Assert.That(source.Configs["S"].Get("K"), Is.EqualTo(""));
        }

        [Test]
        public void VariableNameBuildsTheNameToSet()
        {
            Assert.That(EnvironmentConfigSource.VariableName("Startup", "gridmode"), Is.EqualTo("HALCYON__STARTUP__GRIDMODE"));
        }

        [Test]
        public void NamesInListsTheVariablesButNeverTheirValues()
        {
            Hashtable variables = new Hashtable { { "HALCYON__A__B", "secret" }, { "OTHER", "x" } };
            Assert.That(EnvironmentConfigSource.NamesIn(variables), Is.EqualTo(new[] { "HALCYON__A__B" }));
        }

        [Test]
        public void TheProcessEnvironmentIsReadByDefault()
        {
            string name = "HALCYON__ENVTEST__K" + System.Guid.NewGuid().ToString("N").ToUpperInvariant().Substring(0, 6);
            System.Environment.SetEnvironmentVariable(name, "from-process");
            try
            {
                IConfigSource source = new EnvironmentConfigSource();
                Assert.That(source.Configs["ENVTEST"].GetValues(), Does.Contain("from-process"));
            }
            finally
            {
                System.Environment.SetEnvironmentVariable(name, null);
            }
        }
    }
}
