using Halcyon.Region.CoreModules.Capabilities;
using LibreMetaverse;
using LibreMetaverse.Messages.Linden;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The block a viewer reads a parcel's environment version from (handoff brief 16): <c>ParcelEnvironmentBlock</c> with <c>ParcelEnvironmentVersion</c> and
    /// <c>RegionAllowEnvironmentOverride</c> in the <c>ParcelProperties</c> event, beside everything the message already carried.
    /// </summary>
    [TestFixture]
    public class ParcelEnvironmentBlockTests
    {
        [TestCase(-1, true)]
        [TestCase(7, false)]
        public void AParcelPropertiesEventCarriesTheEnvironmentVersionAndTheRegionsSwitch(int version, bool allow)
        {
            ParcelPropertiesMessage message = new ParcelPropertiesMessage { LocalID = 12, Name = "A parcel", SequenceID = -10000 };

            OSDMap eventBody = (OSDMap)((OSDMap)EventQueueHelper.ParcelProperties(message, version, allow))["body"];

            OSDMap block = (OSDMap)((OSDArray)eventBody["ParcelEnvironmentBlock"])[0];
            Assert.That(block["ParcelEnvironmentVersion"].AsInteger(), Is.EqualTo(version));
            Assert.That(block["RegionAllowEnvironmentOverride"].AsBoolean(), Is.EqualTo(allow));
            Assert.That(((OSDMap)((OSDArray)eventBody["ParcelData"])[0])["LocalID"].AsInteger(), Is.EqualTo(12), "what the message carried is still there");
        }
    }
}
