using System.Net;
using Halcyon.Region.CoreModules.Capabilities;
using LibreMetaverse;
using LibreMetaverse.Messages.Linden;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The <c>TeleportFinish</c> event carries the teleport's own flags, in the form a viewer reads a <c>U32</c> from the event queue: four bytes, most significant
    /// first (the viewer's <c>ll_U32_from_sd</c> takes the first four bytes of the binary). Firestorm keeps the avatar flying after an arrival from another region
    /// only when <c>IsFlying</c> is among them, and sets its home when <c>SetHomeToTarget</c> is.
    /// </summary>
    [TestFixture]
    public class TeleportFinishEventTests
    {
        private static uint FlagsAsTheViewerReadsThem(OSD flags)
        {
            byte[] bytes = flags.AsBinary();
            Assert.That(bytes, Has.Length.EqualTo(4), "a U32 on the event queue is four bytes");
            return (uint)bytes[0] << 24 | (uint)bytes[1] << 16 | (uint)bytes[2] << 8 | bytes[3];
        }

        [TestCase(TeleportFlags.ViaLocation)]
        [TestCase(TeleportFlags.ViaLocation | TeleportFlags.IsFlying)]
        [TestCase(TeleportFlags.ViaLandmark | TeleportFlags.IsFlying)]
        [TestCase(TeleportFlags.ViaHome)]
        public void TheEventCarriesTheTeleportsFlags(TeleportFlags flags)
        {
            OSD message = EventQueueHelper.TeleportFinishEvent(Utils.UIntsToLong(256256, 256000), 21, new IPEndPoint(IPAddress.Parse("192.0.2.17"), 9101), 4, (uint)flags,
                "https://sim.example.test:9101/CAPS/0123456789/", UUID.Random());

            OSDMap info = (OSDMap)((OSDArray)((OSDMap)((OSDMap)message)["body"])["Info"])[0];
            Assert.That(FlagsAsTheViewerReadsThem(info["TeleportFlags"]), Is.EqualTo((uint)flags));

            TeleportFinishMessage read = new TeleportFinishMessage();
            read.Deserialize((OSDMap)((OSDMap)message)["body"]);
            Assert.That(read.Flags, Is.EqualTo(flags), "LibreMetaverse, the headless viewer of the viewer tests, reads the same flags");
        }
    }
}
