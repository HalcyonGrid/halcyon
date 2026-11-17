using System;
using System.IO;
using System.Linq;
using log4net.Core;
using NUnit.Framework;
using Halcyon.Framework.Tests.Health;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The grid servers' own files (<c>UserServer_Config.xml</c> and the others, read by <see cref="ConfigurationMember"/>)
    /// had <c>ssl_public_certificate</c> and <c>ssl_private_certificate</c> for the JWT code, which is removed (ADR 0019
    /// point 8), and <c>database_provider</c> and <c>region_comms_provider</c>, which named plug-in DLLs that nothing has loaded
    /// since ADR 0012 and which ADR 0039 removed. A file that still has one keeps working, with one warning per attribute that
    /// names it and says it is ignored.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ObsoleteGridServerAttributesTests
    {
        private string _path;

        [SetUp]
        public void SetUp() { _path = Path.Combine(Path.GetTempPath(), "halcyon-obsolete-attributes-" + Guid.NewGuid().ToString("N") + ".xml"); }

        [TearDown]
        public void TearDown() { File.Delete(_path); }

        /// <summary>Reads the file as a grid server reads its own, with one live setting; returns that setting and the warnings.</summary>
        private (string Port, string[] Warnings) Read(string attributes)
        {
            File.WriteAllText(_path, "<Root>\n  <Config\n    http_port=\"8002\"\n" + attributes + "  />\n</Root>\n");
            string port = null;
            ConfigurationMember member = null;
            member = new ConfigurationMember(_path, "TEST SERVER",
                () => member.addConfigurationOption("http_port", ConfigurationOption.ConfigurationTypes.TYPE_STRING, "Port", "8000", true),
                (key, value) => { if (key == "http_port") port = (string)value; return true; },
                false);

            using (LogCapture log = new LogCapture(Level.Warn))
            {
                member.performConfigurationRetrieve();
                return (port, log.Events.Select(e => e.RenderedMessage).Where(m => m.Contains(" is ignored: ")).ToArray());
            }
        }

        [TestCase("ssl_public_certificate")]
        [TestCase("ssl_private_certificate")]
        [TestCase("database_provider")]
        [TestCase("region_comms_provider")]
        public void ARemovedCertificateAttributeIsIgnoredWithOneWarningNamingIt(string attribute)
        {
            (string port, string[] warnings) = Read("    " + attribute + "=\"server.crt\"\n");

            Assert.That(port, Is.EqualTo("8002"), "the rest of the file is read as before");
            Assert.That(warnings, Has.Length.EqualTo(1));
            Assert.That(warnings[0], Does.Contain(attribute + " is ignored"));
            Assert.That(warnings[0], Does.Contain(Path.GetFileName(_path)));
            Assert.That(warnings[0], Does.Not.Contain("server.crt"), "the warning names the attribute, not its value");
        }

        [Test]
        public void AnEmptyValueIsWarnedAboutToo()
        {
            // The Compose grid's files and the integration tests' had them empty, as a file the grid server wrote back does.
            (_, string[] warnings) = Read("    ssl_private_certificate=\"\"\n    ssl_public_certificate=\"\"\n");

            Assert.That(warnings, Has.Length.EqualTo(2));
        }

        [Test]
        public void NothingIsSaidWhenNeitherIsThere()
        {
            (string port, string[] warnings) = Read(string.Empty);

            Assert.That(port, Is.EqualTo("8002"));
            Assert.That(warnings, Is.Empty);
        }
    }
}
