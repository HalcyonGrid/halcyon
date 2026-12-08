using System.IO;
using System.Text;
using System.Xml;
using Halcyon.Framework;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The three parcel privacy settings in <see cref="LandData"/> (handoff brief 123 item P1): "Avatars on other parcels can see and chat with avatars on this parcel" (<c>SeeAVs</c>) and the
    /// two avatar-sound options (<c>AnyAVSounds</c>, <c>GroupAVSounds</c>). All three are on for a new parcel, which is how every parcel has always behaved; a copy keeps them; the XML form of a parcel
    /// writes one only when it is off, so a parcel that is open as before writes the XML it always wrote.
    /// </summary>
    [TestFixture]
    public class ParcelPrivacyLandDataTests
    {
        private static string ToXml(LandData land)
        {
            StringBuilder written = new StringBuilder();
            using (XmlWriter writer = XmlWriter.Create(written, new XmlWriterSettings { OmitXmlDeclaration = true }))
                land.ToXml(writer);
            return written.ToString();
        }

        private static LandData FromXml(string xml)
        {
            using (XmlReader reader = XmlReader.Create(new StringReader(xml)))
                return LandData.FromXml(reader);
        }

        [Test]
        public void ANewParcelIsOpenInAllThreeWays()
        {
            LandData land = new LandData();

            Assert.That(land.SeeAVs, Is.True);
            Assert.That(land.AnyAVSounds, Is.True);
            Assert.That(land.GroupAVSounds, Is.True);
        }

        [Test]
        public void ACopyKeepsEachOfTheThree()
        {
            LandData land = new LandData { SeeAVs = false, AnyAVSounds = false, GroupAVSounds = true };

            LandData copy = land.Copy();

            Assert.That(copy.SeeAVs, Is.False);
            Assert.That(copy.AnyAVSounds, Is.False);
            Assert.That(copy.GroupAVSounds, Is.True);
        }

        [Test]
        public void AnOpenParcelWritesNoElementForThem()
        {
            string xml = ToXml(new LandData());

            Assert.That(xml, Does.Not.Contain("SeeAVs").And.Not.Contain("AnyAVSounds").And.Not.Contain("GroupAVSounds"));
        }

        [Test]
        public void AClosedSettingSurvivesTheXmlFormAndTheOthersStayOpen()
        {
            LandData land = new LandData { SeeAVs = false };

            LandData back = FromXml(ToXml(land));

            Assert.That(back.SeeAVs, Is.False);
            Assert.That(back.AnyAVSounds, Is.True);
            Assert.That(back.GroupAVSounds, Is.True);
        }

        [Test]
        public void AParcelsXmlWithNoElementForThemReadsOpen()
        {
            LandData back = FromXml(ToXml(new LandData()));

            Assert.That(back.SeeAVs, Is.True);
            Assert.That(back.AnyAVSounds, Is.True);
            Assert.That(back.GroupAVSounds, Is.True);
        }
    }
}
