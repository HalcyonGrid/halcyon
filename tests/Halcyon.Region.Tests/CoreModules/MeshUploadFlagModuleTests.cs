using Halcyon.Configuration;
using Halcyon.Region.CoreModules.Capabilities;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// <c>[Mesh] AllowMeshUpload</c> is on unless the operator turns it off (the owner's decision, 2026-11-18; docs/configuration.md).
    /// The module registers the MeshUploadFlag capability only when it is on.
    /// </summary>
    [TestFixture]
    public class MeshUploadFlagModuleTests
    {
        private static bool Enabled(string toml)
        {
            MeshUploadFlagModule module = new MeshUploadFlagModule();
            module.Initialize(TomlConfigSource.Parse(toml, "test"));
            return module.Enabled;
        }

        [Test]
        public void UnsetMeansAllowed()
        {
            Assert.That(new MeshUploadFlagModule().Enabled, Is.True, "before any configuration is read");
            Assert.That(Enabled("[Startup]\n"), Is.True, "no [Mesh] section");
            Assert.That(Enabled("[Mesh]\n"), Is.True, "a [Mesh] section without the key");
        }

        [Test]
        public void ExplicitTrueIsAllowed()
        {
            Assert.That(Enabled("[Mesh]\nAllowMeshUpload = true\n"), Is.True);
        }

        [Test]
        public void ExplicitFalseIsRefused()
        {
            Assert.That(Enabled("[Mesh]\nAllowMeshUpload = false\n"), Is.False);
        }
    }
}
