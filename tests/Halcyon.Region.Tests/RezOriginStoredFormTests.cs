using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Halcyon.Framework;
using Halcyon.Region.Data.Thoosa.Serialization;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What a group remembers of how it was rezzed (handoff brief 105 batch S1-4): the key of the object or avatar that rezzed it (<c>llDetectedRezzer</c>, <c>OBJECT_REZZER_KEY</c>) and the start
    /// string a script passed with <c>REZ_PARAM_STRING</c> (<c>llGetStartString</c>, at most 1024 bytes). Both are stored per group (on the root's row, in Thoosa group members 6 and 7, in two
    /// group-level object XML elements read from a direct child only), copied with the group, and absent for an object that never had one: such an object is stored as it was before, byte for byte.
    /// SECURITY: a stored value is read from a file or a body the region does not trust, so each is checked and a bad one is dropped alone.
    /// </summary>
    [TestFixture]
    public class RezOriginStoredFormTests
    {
        private Scene m_scene;
        private UUID m_owner;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19151, 1000, 1000);
            m_owner = UUID.Random();
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private SceneObjectGroup Group(string name, int parts = 1, bool inScene = false, Vector3? at = null)
        {
            Vector3 position = at ?? new Vector3(100f, 100f, 40f);
            SceneObjectPart root = new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), position, Quaternion.Identity, Vector3.Zero, false) { Name = name, OwnerID = m_owner, CreatorID = m_owner };
            root.NextOwnerMask = 0x2000;
            SceneObjectGroup group = new SceneObjectGroup(root);
            for (int i = 1; i < parts; i++)
                group.AddPart(new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), position + new Vector3(i, 0f, 0f), Quaternion.Identity, Vector3.Zero, false) { Name = name + "." + i, OwnerID = m_owner });
            if (inScene)
                m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private static string Write(SceneObjectGroup g, string format)
        {
            return format == "original" ? SceneObjectSerializer.ToOriginalXmlFormat(g, false) : SceneObjectSerializer.ToXml2Format(g, false);
        }

        private static SceneObjectGroup Read(string xml, string format)
        {
            return format == "original" ? SceneObjectSerializer.FromOriginalXmlFormat(xml) : SceneObjectSerializer.FromXml2Format(xml);
        }

        // ---------------------------------------------------------------- the group

        [Test]
        public void ANewGroupWasRezzedByNoOneAndHasNoStartString()
        {
            SceneObjectGroup g = Group("a");

            Assert.That(g.RezzerId, Is.EqualTo(UUID.Zero));
            Assert.That(g.StartString, Is.EqualTo(string.Empty), "never null");
        }

        [Test]
        public void TheOriginIsSetAndReadBack()
        {
            SceneObjectGroup g = Group("a");
            UUID rezzer = UUID.Random();

            g.SetRezOrigin(rezzer, "héllo \U0001F600");

            Assert.That(g.RezzerId, Is.EqualTo(rezzer));
            Assert.That(g.StartString, Is.EqualTo("héllo \U0001F600"));

            g.SetRezOrigin(UUID.Zero, null);
            Assert.That(g.RezzerId, Is.EqualTo(UUID.Zero));
            Assert.That(g.StartString, Is.EqualTo(string.Empty), "a null string is no string");
        }

        [Test]
        public void TheStartStringIsCutAt1024BytesBetweenCharactersNeverInsideOne()
        {
            Assert.That(SceneObjectGroup.MaxStartStringBytes, Is.EqualTo(1024));
            SceneObjectGroup g = Group("a");

            g.SetRezOrigin(UUID.Random(), new string('a', 5000));
            Assert.That(Encoding.UTF8.GetByteCount(g.StartString), Is.EqualTo(1024));

            // 1023 one-byte characters and then a four-byte emoji: the emoji does not fit and is dropped whole, not cut
            g.SetRezOrigin(UUID.Random(), new string('a', 1023) + "\U0001F600");
            Assert.That(g.StartString, Is.EqualTo(new string('a', 1023)));

            g.SetRezOrigin(UUID.Random(), new string('a', 1020) + "\U0001F600");
            Assert.That(Encoding.UTF8.GetByteCount(g.StartString), Is.EqualTo(1024), "exactly 1024 bytes is kept");
            Assert.That(g.StartString, Does.EndWith("\U0001F600"));
        }

        [Test]
        public void ALoneSurrogateInAStartStringBecomesTheReplacementCharacterSoItStoresAndReadsBackEqual()
        {
            SceneObjectGroup g = Group("a");

            g.SetRezOrigin(UUID.Random(), "x\uD800y");

            Assert.That(g.StartString, Is.EqualTo("x�y"));
            Assert.That(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(g.StartString)), Is.EqualTo(g.StartString));
        }

        [Test]
        public void ACopyKeepsTheOriginOfTheOriginalAndTheTwoAreIndependentAfterwards()
        {
            SceneObjectGroup original = Group("a", 2, inScene: true);
            UUID rezzer = UUID.Random();
            original.SetRezOrigin(rezzer, "start");

            SceneObjectGroup copy = original.Copy(m_owner, UUID.Zero, false, true);
            SceneObjectGroup duplicate = original.Copy(m_owner, UUID.Zero, true);

            foreach (SceneObjectGroup c in new[] { copy, duplicate })
            {
                Assert.That(c.RezzerId, Is.EqualTo(rezzer));
                Assert.That(c.StartString, Is.EqualTo("start"));
            }

            copy.SetRezOrigin(UUID.Random(), "other");
            Assert.That(original.RezzerId, Is.EqualTo(rezzer));
            Assert.That(original.StartString, Is.EqualTo("start"));
        }

        [Test]
        public void ACopyDoesNotKnowTheItemTheOriginalWasRezzedFromBecauseThatIsNotStoredEither()
        {
            SceneObjectGroup original = Group("a", 1, inScene: true);
            original.RezzedFromItemId = UUID.Random();

            Assert.That(original.Copy(m_owner, UUID.Zero, false, true).RezzedFromItemId, Is.EqualTo(UUID.Zero), "a copy made for a crossing or a backup");
            Assert.That(original.Copy(m_owner, UUID.Zero, true).RezzedFromItemId, Is.EqualTo(UUID.Zero), "a duplicate");
            Assert.That(original.RezzedFromItemId, Is.Not.EqualTo(UUID.Zero), "the original keeps it");
        }

        // ---------------------------------------------------------------- Thoosa

        [Test]
        public void ThoosaGroupMembersSixAndSevenCarryTheOrigin()
        {
            SceneObjectGroup g = Group("a", 3);
            UUID rezzer = UUID.Random();
            g.SetRezOrigin(rezzer, "start \U0001F600");

            SceneObjectGroupSnapshot snapshot = SceneObjectGroupSnapshot.FromSceneObjectGroup(g, SerializationFlags.None);
            Assert.That(snapshot.RezzerId, Is.EqualTo(rezzer.Guid));
            Assert.That(snapshot.StartString, Is.EqualTo(Encoding.UTF8.GetBytes("start \U0001F600")));

            MemoryStream ms = new MemoryStream();
            snapshot.SerializeToStream(ms);
            SceneObjectGroup read = SceneObjectGroupSnapshot.FromBytes(ms.ToArray(), 0).ToSceneObjectGroup();

            Assert.That(read.RezzerId, Is.EqualTo(rezzer));
            Assert.That(read.StartString, Is.EqualTo("start \U0001F600"));
            Assert.That(read.PartCount, Is.EqualTo(3));
        }

        [Test]
        public void ThoosaMemberNumbersAreTheOnesTheStoredFormDocumentsAndNoOtherMemberChanged()
        {
            System.Reflection.MemberInfo[] members = typeof(SceneObjectGroupSnapshot).GetFields().Cast<System.Reflection.MemberInfo>().ToArray();
            int NumberOf(string name)
            {
                var attribute = (ProtoBuf.ProtoMemberAttribute)Attribute.GetCustomAttribute(members.Single(m => m.Name == name), typeof(ProtoBuf.ProtoMemberAttribute));
                return attribute.Tag;
            }

            Assert.That(NumberOf("LinksetData"), Is.EqualTo(5), "taken by linkset data: never reused");
            Assert.That(NumberOf("RezzerId"), Is.EqualTo(6));
            Assert.That(NumberOf("StartString"), Is.EqualTo(7));
        }

        [Test]
        public void ThoosaWithoutAnOriginIsTheBytesItWasBeforeAndReadsAsNone()
        {
            SceneObjectGroup g = Group("a", 2);

            SceneObjectGroupSnapshot snapshot = SceneObjectGroupSnapshot.FromSceneObjectGroup(g, SerializationFlags.None);
            Assert.That(snapshot.RezzerId, Is.Null, "no rezzer is omitted, not written as an empty key");
            Assert.That(snapshot.StartString, Is.Null, "no string is omitted, not written as an empty field");

            MemoryStream with = new MemoryStream();
            snapshot.SerializeToStream(with);
            SceneObjectGroupSnapshot readBack = SceneObjectGroupSnapshot.FromBytes(with.ToArray(), 0);
            Assert.That(readBack.RezzerId, Is.Null);
            Assert.That(readBack.StartString, Is.Null);
            SceneObjectGroup read = readBack.ToSceneObjectGroup();
            Assert.That(read.RezzerId, Is.EqualTo(UUID.Zero));
            Assert.That(read.StartString, Is.EqualTo(string.Empty));

            // a snapshot made now and one made with the members cleared are the same bytes: an object with no origin is what it was
            MemoryStream cleared = new MemoryStream();
            snapshot.RezzerId = null;
            snapshot.StartString = null;
            snapshot.SerializeToStream(cleared);
            Assert.That(with.ToArray(), Is.EqualTo(cleared.ToArray()));
        }

        [Test]
        public void ARezzerWithNoStringAndAStringWithNoRezzerEachKeepOnlyWhatWasSet()
        {
            SceneObjectGroup g = Group("a");
            UUID rezzer = UUID.Random();
            g.SetRezOrigin(rezzer, null);
            SceneObjectGroupSnapshot snapshot = SceneObjectGroupSnapshot.FromSceneObjectGroup(g, SerializationFlags.None);
            Assert.That(snapshot.RezzerId, Is.EqualTo(rezzer.Guid));
            Assert.That(snapshot.StartString, Is.Null);

            g.SetRezOrigin(UUID.Zero, "only a string");
            snapshot = SceneObjectGroupSnapshot.FromSceneObjectGroup(g, SerializationFlags.None);
            Assert.That(snapshot.RezzerId, Is.Null);
            Assert.That(snapshot.StartString, Is.Not.Null);
        }

        [Test]
        public void AStartStringThatIsTooLongOrNotUtf8InAThoosaBodyIsDroppedAndTheRestOfTheObjectLoads()
        {
            SceneObjectGroup g = Group("a", 2);
            UUID rezzer = UUID.Random();
            SceneObjectGroupSnapshot snapshot = SceneObjectGroupSnapshot.FromSceneObjectGroup(g, SerializationFlags.None);
            snapshot.RezzerId = rezzer.Guid;

            foreach (byte[] bad in new[] { new byte[1025], new byte[] { 0xFF, 0xFE, 0xFD }, new byte[] { 0xC3 } })
            {
                snapshot.StartString = bad;
                SceneObjectGroup read = snapshot.ToSceneObjectGroup();

                Assert.That(read.StartString, Is.EqualTo(string.Empty), "dropped");
                Assert.That(read.RezzerId, Is.EqualTo(rezzer), "the other member is its own");
                Assert.That(read.PartCount, Is.EqualTo(2));
                Assert.That(read.RootPart.Name, Is.EqualTo("a"));
            }

            snapshot.StartString = new byte[1024];
            Assert.That(snapshot.ToSceneObjectGroup().StartString.Length, Is.EqualTo(1024), "the longest legal string is read");
        }

        [Test]
        public void ThoosaSerializedThroughTheEngineKeepsTheOriginOfEachGroup()
        {
            ISerializationEngine engine = new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine();
            SceneObjectGroup g = Group("a", 2);
            UUID rezzer = UUID.Random();
            g.SetRezOrigin(rezzer, "s");

            byte[] bytes = engine.SceneObjectSerializer.SerializeGroupToBytes(g, SerializationFlags.None);
            SceneObjectGroup read = engine.SceneObjectSerializer.DeserializeGroupFromBytes(bytes);

            Assert.That(read.RezzerId, Is.EqualTo(rezzer));
            Assert.That(read.StartString, Is.EqualTo("s"));
        }

        // ---------------------------------------------------------------- object XML

        [TestCase("xml2")]
        [TestCase("original")]
        public void TheXmlElementsAreWrittenOnlyWhenSetAfterOtherPartsAndReadBack(string format)
        {
            SceneObjectGroup g = Group("a", 2);
            string without = Write(g, format);
            Assert.That(without, Does.Not.Contain("HalcyonRezzerKey").And.Not.Contain("HalcyonStartString"), "an object with no origin is written as before");

            UUID rezzer = UUID.Random();
            g.SetRezOrigin(rezzer, "a <b> & \u0001 control and \U0001F600");
            string xml = Write(g, format);

            string keyElement = "<HalcyonRezzerKey>" + rezzer + "</HalcyonRezzerKey>";
            string stringElement = "<HalcyonStartString>" + Convert.ToBase64String(Encoding.UTF8.GetBytes(g.StartString)) + "</HalcyonStartString>";
            Assert.That(xml, Does.Contain(keyElement).And.Contain(stringElement), "the string is base64 of UTF-8, so no character can break the XML");
            int otherParts = xml.IndexOf("</OtherParts>", StringComparison.Ordinal);
            Assert.That(otherParts, Is.LessThan(xml.IndexOf("<HalcyonRezzerKey>", StringComparison.Ordinal)), "group-level, after OtherParts");
            Assert.That(otherParts, Is.LessThan(xml.IndexOf("<HalcyonStartString>", StringComparison.Ordinal)));
            Assert.That(xml.Replace(keyElement, "").Replace(stringElement, ""), Is.EqualTo(without), "and nothing else differs");

            SceneObjectGroup read = Read(xml, format);
            Assert.That(read.RezzerId, Is.EqualTo(rezzer));
            Assert.That(read.StartString, Is.EqualTo(g.StartString));
            Assert.That(read.PartCount, Is.EqualTo(2));
        }

        [TestCase("xml2")]
        [TestCase("original")]
        public void AnXmlWithoutTheElementsReadsAsNone(string format)
        {
            SceneObjectGroup read = Read(Write(Group("a", 2), format), format);

            Assert.That(read.RezzerId, Is.EqualTo(UUID.Zero));
            Assert.That(read.StartString, Is.EqualTo(string.Empty));
            Assert.That(read.PartCount, Is.EqualTo(2));
        }

        [TestCase("xml2", "not a key")]
        [TestCase("xml2", "")]
        [TestCase("original", "12345")]
        public void ABadRezzerElementDropsTheRezzerOnlyAndLogsNoText(string format, string text)
        {
            SceneObjectGroup g = Group("a", 2);
            g.SetRezOrigin(UUID.Random(), "kept");
            string xml = Write(g, format);
            string bad = Regex.Replace(xml, "<HalcyonRezzerKey>.*?</HalcyonRezzerKey>", "<HalcyonRezzerKey>" + text + "</HalcyonRezzerKey>");
            Assert.That(bad, Is.Not.EqualTo(xml), "the setup");

            SceneObjectGroup read = Read(bad, format);

            Assert.That(read, Is.Not.Null);
            Assert.That(read.RezzerId, Is.EqualTo(UUID.Zero));
            Assert.That(read.StartString, Is.EqualTo("kept"));
            Assert.That(read.PartCount, Is.EqualTo(2));
        }

        [TestCase("xml2", "!!!not base64!!!")]
        [TestCase("xml2", "/w==")]                       // 0xFF: base64 of a byte that is no UTF-8
        [TestCase("original", "/8P/")]
        public void ABadStartStringElementDropsTheStringOnly(string format, string text)
        {
            SceneObjectGroup g = Group("a", 2);
            UUID rezzer = UUID.Random();
            g.SetRezOrigin(rezzer, "secretstart");
            string xml = Write(g, format);
            string bad = Regex.Replace(xml, "<HalcyonStartString>.*?</HalcyonStartString>", "<HalcyonStartString>" + text + "</HalcyonStartString>");
            Assert.That(bad, Is.Not.EqualTo(xml), "the setup");

            SceneObjectGroup read = Read(bad, format);

            Assert.That(read.StartString, Is.EqualTo(string.Empty));
            Assert.That(read.RezzerId, Is.EqualTo(rezzer));
            Assert.That(read.PartCount, Is.EqualTo(2));
        }

        [Test]
        public void AStartStringElementLongerThanTheLimitIsRefusedBeforeItIsDecoded()
        {
            SceneObjectGroup g = Group("a");
            string xml = Write(g, "xml2");
            string longText = Convert.ToBase64String(new byte[1025]);
            string hostile = xml.Replace("</SceneObjectGroup>", "<HalcyonStartString>" + longText + "</HalcyonStartString></SceneObjectGroup>");

            Assert.That(Read(hostile, "xml2").StartString, Is.EqualTo(string.Empty), "1025 bytes is over the limit");

            string huge = xml.Replace("</SceneObjectGroup>", "<HalcyonStartString>" + new string('A', 1_000_000) + "</HalcyonStartString></SceneObjectGroup>");
            Assert.That(Read(huge, "xml2").StartString, Is.EqualTo(string.Empty), "a megabyte of text is refused");

            string exact = xml.Replace("</SceneObjectGroup>", "<HalcyonStartString>" + Convert.ToBase64String(Encoding.UTF8.GetBytes(new string('a', 1024))) + "</HalcyonStartString></SceneObjectGroup>");
            Assert.That(Read(exact, "xml2").StartString.Length, Is.EqualTo(1024), "1024 bytes is read");
        }

        [Test]
        public void AnElementThatIsNotAGroupLevelChildIsNotTaken()
        {
            UUID rezzer = UUID.Random();
            string xml = Write(Group("b"), "xml2");
            // the elements tucked inside the root part's own XML (a place only a hostile or broken file would put them, for instance inside a task inventory item's object)
            string nested = xml.Insert(xml.IndexOf("</SceneObjectPart>", StringComparison.Ordinal),
                "<HalcyonRezzerKey>" + rezzer + "</HalcyonRezzerKey><HalcyonStartString>" + Convert.ToBase64String(Encoding.UTF8.GetBytes("nested")) + "</HalcyonStartString>");

            SceneObjectGroup read = Read(nested, "xml2");

            Assert.That(read.RezzerId, Is.EqualTo(UUID.Zero));
            Assert.That(read.StartString, Is.EqualTo(string.Empty));
        }

        [Test]
        public void TheFirstElementOfEachKindWinsAndASecondIsIgnored()
        {
            UUID first = UUID.Random(), second = UUID.Random();
            string xml = Write(Group("a"), "xml2");
            string two = xml.Replace("</SceneObjectGroup>", "<HalcyonRezzerKey>" + first + "</HalcyonRezzerKey><HalcyonRezzerKey>" + second + "</HalcyonRezzerKey></SceneObjectGroup>");

            Assert.That(Read(two, "xml2").RezzerId, Is.EqualTo(first));
        }

        // ---------------------------------------------------------------- linking and unlinking

        [Test]
        public void LinkingKeepsTheOriginOfTheGroupLinkedToAndTheOthersIsGone()
        {
            SceneObjectGroup root = Group("root", 1, inScene: true, at: new Vector3(100f, 100f, 40f));
            SceneObjectGroup other = Group("other", 1, inScene: true, at: new Vector3(103f, 100f, 40f));
            UUID rezzer = UUID.Random();
            root.SetRezOrigin(rezzer, "root-start");
            other.SetRezOrigin(UUID.Random(), "other-start");

            root.LinkOtherGroupPrimsToThisGroup(other);

            Assert.That(root.RezzerId, Is.EqualTo(rezzer));
            Assert.That(root.StartString, Is.EqualTo("root-start"));
            Assert.That(root.PartCount, Is.EqualTo(2));
        }

        [Test]
        public void AChildUnlinkedLeavesWithNoOriginAndTheLinksetKeepsItsOwn()
        {
            SceneObjectGroup root = Group("root", 3, inScene: true);
            UUID rezzer = UUID.Random();
            root.SetRezOrigin(rezzer, "start");
            SceneObjectPart child = root.GetLinkNumPart(2);

            root.DelinkFromGroup(child, true, true);

            Assert.That(root.RezzerId, Is.EqualTo(rezzer));
            Assert.That(root.StartString, Is.EqualTo("start"));
            Assert.That(child.ParentGroup, Is.Not.SameAs(root));
            Assert.That(child.ParentGroup.RezzerId, Is.EqualTo(UUID.Zero), "Second Life documents a delinked child as having no rezzer");
            Assert.That(child.ParentGroup.StartString, Is.EqualTo(string.Empty), "only the root holds the start string");
        }

        [Test]
        public void ABackupCopySerializedToXmlCarriesTheOrigin()
        {
            SceneObjectGroup g = Group("a", 2, inScene: true);
            UUID rezzer = UUID.Random();
            g.SetRezOrigin(rezzer, "s");
            SceneObjectGroup backup = g.Copy(g.OwnerID, g.GroupID, false, true);

            SceneObjectGroup read = SceneObjectSerializer.FromXml2Format(SceneObjectSerializer.ToXml2Format(backup, false));

            Assert.That(read.RezzerId, Is.EqualTo(rezzer));
            Assert.That(read.StartString, Is.EqualTo("s"));
        }
    }
}
