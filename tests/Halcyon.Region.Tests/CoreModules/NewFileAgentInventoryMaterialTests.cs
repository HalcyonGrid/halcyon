using Halcyon.Region.CoreModules.Capabilities;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// <c>NewFileAgentInventory</c> takes no PBR material (handoff brief 17 stage b, ADR 0042 point 6): which type names it refuses, in either of the two fields a viewer names a type in. The request itself, end to
    /// end, is <c>PbrMaterialDocumentTests</c> in the viewer tests.
    /// </summary>
    [TestFixture]
    public class NewFileAgentInventoryMaterialTests
    {
        [TestCase("material")]
        [TestCase("gltf")]
        [TestCase("glbin")]
        [TestCase("Material")]
        [TestCase("GLTF")]
        [TestCase(" glbin ")]
        public void TheMaterialFamilyIsRefused(string type)
        {
            Assert.That(InventoryCapsModule.IsMaterialUploadType(type), Is.True);
        }

        [TestCase("texture")]
        [TestCase("sound")]
        [TestCase("animation")]
        [TestCase("mesh")]
        [TestCase("snapshot")]
        [TestCase("wearable")]
        [TestCase("object")]
        [TestCase("settings")]
        [TestCase("")]
        [TestCase(null)]
        [TestCase("materials")]
        public void EveryOtherTypeIsLeftAlone(string type)
        {
            Assert.That(InventoryCapsModule.IsMaterialUploadType(type), Is.False);
        }
    }
}
