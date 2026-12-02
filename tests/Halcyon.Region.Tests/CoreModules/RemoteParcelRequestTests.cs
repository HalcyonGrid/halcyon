using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// <c>RemoteParcelRequest</c> (the "About Landmark" and place-info capability; Firestorm <c>llremoteparcelrequest.cpp</c> sends <c>location</c> as an array of three reals and a <c>region_id</c> or a <c>region_handle</c>
    /// as eight binary bytes): a request the viewer would not send is a zero parcel id, never an exception out of the handler and never a warning that anyone could fill the log with.
    /// </summary>
    [TestFixture]
    public class RemoteParcelRequestTests
    {
        private Scene m_scene;
        private LandManagementModule m_land;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9293, 1000, 1000, UUID.Random(), "Parcel region");
            m_land = new LandManagementModule();
            typeof(LandManagementModule).GetField("m_scene", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_land, m_scene);
        }

        [TearDown]
        public void TearDown() { SceneHelper.TearDownScene(m_scene); }

        private UUID Ask(OSD request)
        {
            return AskRaw(OSDParser.SerializeLLSDXmlString(request));
        }

        private UUID AskRaw(string body)
        {
            string answer = m_land.RemoteParcelRequest(body, string.Empty, string.Empty, UUID.Random(), null);
            return ((OSDMap)OSDParser.DeserializeLLSDXml(answer))["parcel_id"].AsUUID();
        }

        private OSDMap Here(OSD location)
        {
            return new OSDMap { ["location"] = location, ["region_id"] = OSD.FromUUID(m_scene.RegionInfo.RegionID) };
        }

        private UUID Fake(uint x, uint y) { return Util.BuildFakeParcelID(m_scene.RegionInfo.RegionHandle, x, y); }

        [Test]
        public void ARequestAsTheViewerSendsItIsAnsweredWithTheFakeIdOfThePoint()
        {
            Assert.That(Ask(Here(new OSDArray { OSD.FromReal(12.5), OSD.FromReal(40.25), OSD.FromReal(30.0) })), Is.EqualTo(Fake(12, 40)));
        }

        [Test]
        public void TheLocationMayBeIntegersAsWellAsReals()
        {
            Assert.That(Ask(Here(new OSDArray { OSD.FromInteger(12), OSD.FromInteger(40), OSD.FromInteger(30) })), Is.EqualTo(Fake(12, 40)), "an InvalidCastException before");
            Assert.That(Ask(Here(new OSDArray { OSD.FromInteger(12), OSD.FromReal(40.5) })), Is.EqualTo(Fake(12, 40)), "mixed, and two numbers are enough for the point");
        }

        [Test]
        public void ARegionHandleOfEightBinaryBytesNamesTheRegion()
        {
            ulong handle = Utils.UIntsToLong(256000, 256256);
            byte[] big = new byte[8];
            for (int i = 0; i < 8; i++)
                big[i] = (byte)(handle >> (56 - 8 * i));

            UUID answer = Ask(new OSDMap { ["location"] = new OSDArray { OSD.FromReal(1), OSD.FromReal(2), OSD.FromReal(3) }, ["region_handle"] = OSD.FromBinary(big) });

            Assert.That(answer, Is.EqualTo(Util.BuildFakeParcelID(handle, 1, 2)));
        }

        [Test]
        public void AShortOrMistypedLocationIsAZeroAnswerNotAnException()
        {
            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
            {
                Assert.That(Ask(Here(new OSDArray())), Is.EqualTo(UUID.Zero), "an ArgumentOutOfRangeException before");
                Assert.That(Ask(Here(new OSDArray { OSD.FromReal(5) })), Is.EqualTo(UUID.Zero));
                Assert.That(Ask(Here(new OSDArray { OSD.FromString("5"), OSD.FromString("6") })), Is.EqualTo(UUID.Zero));
                Assert.That(Ask(Here(new OSDArray { new OSDMap(), OSD.FromReal(6) })), Is.EqualTo(UUID.Zero));
                Assert.That(Ask(Here(OSD.FromString("12,40"))), Is.EqualTo(UUID.Zero));
                Assert.That(Ask(Here(new OSDArray { OSD.FromReal(double.NaN), OSD.FromReal(6) })), Is.EqualTo(UUID.Zero));
                Assert.That(Ask(Here(new OSDArray { OSD.FromReal(-5), OSD.FromReal(6) })), Is.EqualTo(UUID.Zero));
                Assert.That(Ask(Here(new OSDArray { OSD.FromReal(1e12), OSD.FromReal(6) })), Is.EqualTo(UUID.Zero));
                Assert.That(log.Messages, Is.Empty, "a viewer's mistake is not a warning, and the request is not logged");
            }
        }

        [Test]
        public void ABodyThatIsNotARequestIsAZeroAnswerNotAnException()
        {
            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
            {
                Assert.That(AskRaw(string.Empty), Is.EqualTo(UUID.Zero));
                Assert.That(AskRaw("not llsd at all"), Is.EqualTo(UUID.Zero));
                Assert.That(Ask(new OSDArray { OSD.FromReal(1) }), Is.EqualTo(UUID.Zero), "an array is not a map");
                Assert.That(Ask(new OSDMap()), Is.EqualTo(UUID.Zero), "no location");
                Assert.That(Ask(new OSDMap { ["location"] = new OSDArray { OSD.FromReal(1), OSD.FromReal(2) } }), Is.EqualTo(UUID.Zero), "no region");
                Assert.That(Ask(new OSDMap { ["location"] = new OSDArray { OSD.FromReal(1), OSD.FromReal(2) }, ["region_handle"] = OSD.FromString("not binary") }), Is.EqualTo(UUID.Zero));
                Assert.That(Ask(new OSDMap { ["location"] = new OSDArray { OSD.FromReal(1), OSD.FromReal(2) }, ["region_handle"] = OSD.FromBinary(new byte[3]) }), Is.EqualTo(UUID.Zero), "a handle of the wrong length");
                Assert.That(Ask(new OSDMap { ["location"] = new OSDArray { OSD.FromReal(1), OSD.FromReal(2) }, ["region_id"] = OSD.FromString("nonsense") }), Is.EqualTo(UUID.Zero));
                Assert.That(Ask(new OSDMap { ["location"] = new OSDArray { OSD.FromReal(1), OSD.FromReal(2) }, ["region_id"] = OSD.FromUUID(UUID.Zero) }), Is.EqualTo(UUID.Zero), "the null region");
                Assert.That(log.Messages, Is.Empty);
            }
        }
    }
}
