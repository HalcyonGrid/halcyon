using System.Reflection;
using Halcyon.Configuration;
using NUnit.Framework;
using OpenSim.Region.CoreModules.Capabilities;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// Whether the simulator hands textures and meshes to Aperture is one setting, and every way an operator writes
    /// it must mean the same thing: the sample file has <c>use_aperture_server = true</c>, which the module once read
    /// as text equal to "yes", so a configuration copied from the sample silently turned Aperture off.
    /// </summary>
    [TestFixture]
    public class AssetCapsModuleTests
    {
        private static bool UsesAperture(IConfigSource source)
        {
            AssetCapsModule module = new AssetCapsModule();
            module.Initialize(source);
            return (bool)typeof(AssetCapsModule).GetField("m_useAperture", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(module);
        }

        private static IConfigSource With(string toml)
        {
            TomlConfigSource source = TomlConfigSource.Parse(toml, "test");

            // The simulator's configuration is the merge of its layers with the aliases Application.CreateArgumentSource
            // registers, which is what lets "yes" and "on" be read as booleans.
            source.Alias.AddAlias("On", true);
            source.Alias.AddAlias("Off", false);
            source.Alias.AddAlias("True", true);
            source.Alias.AddAlias("False", false);
            source.Alias.AddAlias("Yes", true);
            source.Alias.AddAlias("No", false);
            return source;
        }

        [Test]
        public void ATomlBooleanTrueTurnsItOn()
        {
            Assert.That(UsesAperture(With("[Startup]\nuse_aperture_server = true\n")), Is.True);
        }

        [Test]
        public void ATomlBooleanFalseTurnsItOff()
        {
            Assert.That(UsesAperture(With("[Startup]\nuse_aperture_server = false\n")), Is.False);
        }

        [TestCase("yes")]
        [TestCase("true")]
        [TestCase("on")]
        public void TheOldSpellingsStillTurnItOn(string value)
        {
            Assert.That(UsesAperture(With("[Startup]\nuse_aperture_server = \"" + value + "\"\n")), Is.True);
        }

        [TestCase("no")]
        [TestCase("false")]
        public void TheOldSpellingsStillTurnItOff(string value)
        {
            Assert.That(UsesAperture(With("[Startup]\nuse_aperture_server = \"" + value + "\"\n")), Is.False);
        }

        [Test]
        public void ItIsOffWhenNothingSaysOtherwise()
        {
            Assert.That(UsesAperture(With("[Startup]\n")), Is.False);
            Assert.That(UsesAperture(With("[Other]\nx = 1\n")), Is.False);
        }
    }
}
