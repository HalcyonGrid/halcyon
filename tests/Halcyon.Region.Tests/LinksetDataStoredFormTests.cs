using System;
using System.Collections.Generic;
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
    /// The linkset data a group carries (handoff brief 105 batch S2-1, ADR scripting/0003): a store of its own per group, copied with it, kept by Thoosa group member 5 and the group-level object XML
    /// element <c>&lt;HalcyonLinksetData&gt;</c>, and what linking, unlinking and copying do to it. An object without a store is stored as it was before, byte for byte.
    /// </summary>
    [TestFixture]
    public class LinksetDataStoredFormTests
    {
        private Scene m_scene;
        private UUID m_owner;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19141, 1000, 1000);
            m_owner = UUID.Random();
            m_scene.Permissions.OnEditObject += (objectId, editorId, scene, mask) =>
            {
                SceneObjectGroup group = scene.SceneContents.GetGroupByPrim(objectId);
                return group != null && group.OwnerID == editorId;
            };
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private SceneObjectGroup Group(string name, int parts = 1, bool inScene = true, Vector3? at = null)
        {
            Vector3 position = at ?? new Vector3(100f, 100f, 40f);
            SceneObjectPart root = new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), position, Quaternion.Identity, Vector3.Zero, false) { Name = name, OwnerID = m_owner, CreatorID = m_owner };
            root.NextOwnerMask = 0x2000;
            SceneObjectGroup group = new SceneObjectGroup(root);
            for (int i = 1; i < parts; i++)
            {
                SceneObjectPart child = new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), position + new Vector3(i, 0f, 0f), Quaternion.Identity, Vector3.Zero, false) { Name = name + "." + i, OwnerID = m_owner };
                group.AddPart(child);
            }
            if (inScene)
                m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private static void Put(SceneObjectGroup g, string name, string value)
        {
            Assert.That(g.LinksetData.Write(name, value, out _), Is.EqualTo(LinksetData.Ok));
        }

        private static string[] Keys(SceneObjectGroup g)
        {
            return g.LinksetData.ListKeys(0, 0);
        }

        // ---------------------------------------------------------------- the group

        [Test]
        public void AGroupHasAnEmptyStoreOfItsOwn()
        {
            SceneObjectGroup a = Group("a", inScene: false);
            SceneObjectGroup b = Group("b", inScene: false);

            Put(a, "k", "v");

            Assert.That(b.LinksetData.IsEmpty, Is.True);
            Assert.That(a.LinksetData, Is.Not.SameAs(b.LinksetData));
        }

        [Test]
        public void ACopyHasItsOwnStoreEqualToTheOriginalsAtThatMoment()
        {
            SceneObjectGroup original = Group("a");
            Put(original, "k", "v");
            original.LinksetData.WriteProtected("p", "secret", "pw", out _);

            SceneObjectGroup copy = original.Copy(m_owner, UUID.Zero, false, true);   // what a backup copy is
            SceneObjectGroup duplicate = original.Copy(m_owner, UUID.Zero, true);      // what a viewer's duplicate is

            foreach (SceneObjectGroup c in new[] { copy, duplicate })
            {
                Assert.That(c.LinksetData, Is.Not.SameAs(original.LinksetData));
                Assert.That(c.LinksetData.ToBytes(), Is.EqualTo(original.LinksetData.ToBytes()));
                Assert.That(c.LinksetData.ReadProtected("p", "pw"), Is.EqualTo("secret"));
            }

            Put(original, "later", "x");
            Put(copy, "copy-only", "y");

            Assert.That(Keys(original), Is.EqualTo(new[] { "k", "later", "p" }));
            Assert.That(Keys(copy), Is.EqualTo(new[] { "copy-only", "k", "p" }));
            Assert.That(Keys(duplicate), Is.EqualTo(new[] { "k", "p" }));
        }

        // ---------------------------------------------------------------- Thoosa

        [Test]
        public void ThoosaGroupMemberFiveCarriesTheStoreUnchanged()
        {
            SceneObjectGroup g = Group("a", 3, inScene: false);
            Put(g, "alpha", "one");
            g.LinksetData.WriteProtected("secret", "two", "pw", out _);
            byte[] store = g.LinksetData.ToBytes();

            SceneObjectGroupSnapshot snapshot = SceneObjectGroupSnapshot.FromSceneObjectGroup(g, SerializationFlags.None);
            Assert.That(snapshot.LinksetData, Is.EqualTo(store));

            MemoryStream ms = new MemoryStream();
            snapshot.SerializeToStream(ms);
            byte[] wire = ms.ToArray();
            byte[] member5 = new byte[] { 0x2A }.Concat(Varint(store.Length)).Concat(store).ToArray();   // field 5, length-delimited
            Assert.That(wire.Skip(wire.Length - member5.Length), Is.EqualTo(member5), "member 5 is the last field and the bytes are the store's, untouched");

            SceneObjectGroup read = SceneObjectGroupSnapshot.FromBytes(wire, 0).ToSceneObjectGroup();
            Assert.That(read.LinksetData.ToBytes(), Is.EqualTo(store));
            Assert.That(read.LinksetData.ReadProtected("secret", "pw"), Is.EqualTo("two"));
            Assert.That(read.PartCount, Is.EqualTo(3));
        }

        private static byte[] Varint(int v)
        {
            List<byte> b = new List<byte>();
            while (v >= 0x80) { b.Add((byte)(v | 0x80)); v >>= 7; }
            b.Add((byte)v);
            return b.ToArray();
        }

        [Test]
        public void ThoosaWithoutAStoreIsTheBytesItWasBeforeAndReadsAsEmpty()
        {
            SceneObjectGroup g = Group("a", 2, inScene: false);

            SceneObjectGroupSnapshot snapshot = SceneObjectGroupSnapshot.FromSceneObjectGroup(g, SerializationFlags.None);
            Assert.That(snapshot.LinksetData, Is.Null, "an empty store is omitted, not written as an empty field");

            MemoryStream with = new MemoryStream();
            snapshot.SerializeToStream(with);
            snapshot.LinksetData = null;
            MemoryStream without = new MemoryStream();
            snapshot.SerializeToStream(without);
            Assert.That(with.ToArray(), Is.EqualTo(without.ToArray()));
            Assert.That(SceneObjectGroupSnapshot.FromBytes(with.ToArray(), 0).ToSceneObjectGroup().LinksetData.IsEmpty, Is.True);
        }

        [Test]
        public void ACorruptStoreInAThoosaBodyIsDroppedAndTheRestOfTheObjectLoads()
        {
            SceneObjectGroup g = Group("a", 2, inScene: false);
            SceneObjectGroupSnapshot snapshot = SceneObjectGroupSnapshot.FromSceneObjectGroup(g, SerializationFlags.None);
            snapshot.LinksetData = new byte[] { 1, 2, 3, 4, 5 };   // not a store

            SceneObjectGroup read = snapshot.ToSceneObjectGroup();

            Assert.That(read.LinksetData.IsEmpty, Is.True);
            Assert.That(read.PartCount, Is.EqualTo(2));
            Assert.That(read.RootPart.Name, Is.EqualTo("a"));
        }

        [Test]
        public void ThoosaSerializedThroughTheEngineKeepsTheStoreOfEachGroup()
        {
            ISerializationEngine engine = new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine();
            SceneObjectGroup g = Group("a", 2, inScene: false);
            Put(g, "k", "v");

            byte[] bytes = engine.SceneObjectSerializer.SerializeGroupToBytes(g, SerializationFlags.None);
            SceneObjectGroup read = engine.SceneObjectSerializer.DeserializeGroupFromBytes(bytes);

            Assert.That(read.LinksetData.Read("k"), Is.EqualTo("v"));
        }

        // ---------------------------------------------------------------- object XML

        [TestCase("xml2")]
        [TestCase("original")]
        public void TheXmlElementIsWrittenOnlyForANonEmptyStoreAfterOtherPartsAndReadsBack(string format)
        {
            SceneObjectGroup g = Group("a", 2, inScene: false);
            string without = Write(g, format);
            Assert.That(without, Does.Not.Contain("HalcyonLinksetData"), "an object with no store is written as before");

            Put(g, "k", "v");
            g.LinksetData.WriteProtected("p", "secret", "pw", out _);
            string xml = Write(g, format);

            string element = "<HalcyonLinksetData>" + Convert.ToBase64String(g.LinksetData.ToBytes()) + "</HalcyonLinksetData>";
            Assert.That(xml, Does.Contain(element));
            Assert.That(xml.IndexOf("</OtherParts>", StringComparison.Ordinal), Is.LessThan(xml.IndexOf("<HalcyonLinksetData>", StringComparison.Ordinal)), "a group-level element, after OtherParts");
            Assert.That(xml.Replace(element, ""), Is.EqualTo(without), "and nothing else differs");

            SceneObjectGroup read = Read(xml, format);
            Assert.That(read.LinksetData.ToBytes(), Is.EqualTo(g.LinksetData.ToBytes()));
            Assert.That(read.LinksetData.ReadProtected("p", "pw"), Is.EqualTo("secret"));
            Assert.That(read.PartCount, Is.EqualTo(2));
        }

        [TestCase("xml2")]
        [TestCase("original")]
        public void AnXmlWithoutTheElementReadsAsAnEmptyStore(string format)
        {
            SceneObjectGroup read = Read(Write(Group("a", 2, inScene: false), format), format);

            Assert.That(read.LinksetData.IsEmpty, Is.True);
            Assert.That(read.PartCount, Is.EqualTo(2));
        }

        [TestCase("xml2", "!!!not base64!!!")]
        [TestCase("xml2", "AQID")]            // valid base64 of three bytes that are no store
        [TestCase("original", "AQID")]
        [TestCase("xml2", "")]
        public void ABadElementDropsTheStoreOnlyAndLogsNoText(string format, string text)
        {
            SceneObjectGroup g = Group("a", 2, inScene: false);
            Put(g, "k", "secretvalue");
            string xml = Write(g, format);
            string bad = Regex.Replace(xml, "<HalcyonLinksetData>.*?</HalcyonLinksetData>", "<HalcyonLinksetData>" + text + "</HalcyonLinksetData>");
            Assert.That(bad, Is.Not.EqualTo(xml), "the setup");

            SceneObjectGroup read = Read(bad, format);

            Assert.That(read, Is.Not.Null);
            Assert.That(read.LinksetData.IsEmpty, Is.True);
            Assert.That(read.PartCount, Is.EqualTo(2));
            Assert.That(read.RootPart.Name, Is.EqualTo("a"));
        }

        [Test]
        public void AnElementThatIsNotAGroupLevelChildIsNotTaken()
        {
            SceneObjectGroup g = Group("a", 1, inScene: false);
            Put(g, "k", "v");
            string element = "<HalcyonLinksetData>" + Convert.ToBase64String(g.LinksetData.ToBytes()) + "</HalcyonLinksetData>";
            SceneObjectGroup plain = Group("b", 1, inScene: false);
            string xml = Write(plain, "xml2");
            // the element tucked inside the root part's own XML (a place only a hostile or broken file would put it)
            string nested = xml.Insert(xml.IndexOf("</SceneObjectPart>", StringComparison.Ordinal), element);

            SceneObjectGroup read = Read(nested, "xml2");

            Assert.That(read.LinksetData.IsEmpty, Is.True);
        }

        [Test]
        public void TodaysReaderGivenTheNewXmlLoadsEveryOtherFieldIntact()
        {
            // the reader's tolerance of an element it does not know is what an older Halcyon relies on: the same object with an extra unknown group-level element reads the same
            SceneObjectGroup g = Group("a", 2, inScene: false);
            Put(g, "k", "v");
            string xml = Write(g, "xml2");
            string withUnknown = xml.Replace("</SceneObjectGroup>", "<SomeFutureElement>x</SomeFutureElement></SceneObjectGroup>");

            SceneObjectGroup read = Read(withUnknown, "xml2");

            Assert.That(read.PartCount, Is.EqualTo(2));
            Assert.That(read.LinksetData.Read("k"), Is.EqualTo("v"));
            Assert.That(read.RootPart.Name, Is.EqualTo("a"));
        }

        private static string Write(SceneObjectGroup g, string format)
        {
            return format == "original" ? SceneObjectSerializer.ToOriginalXmlFormat(g, false) : SceneObjectSerializer.ToXml2Format(g, false);
        }

        private static SceneObjectGroup Read(string xml, string format)
        {
            return format == "original" ? SceneObjectSerializer.FromOriginalXmlFormat(xml) : SceneObjectSerializer.FromXml2Format(xml);
        }

        // ---------------------------------------------------------------- linking and unlinking

        [Test]
        public void LinkingKeepsTheStoreOfTheGroupLinkedToAndMergesTheOthersIn()
        {
            SceneObjectGroup root = Group("root", 1, at: new Vector3(100f, 100f, 40f));
            SceneObjectGroup other = Group("other", 1, at: new Vector3(103f, 100f, 40f));
            Put(root, "a", "root-a");
            Put(other, "a", "other-a");
            Put(other, "b", "other-b");
            other.LinksetData.WriteProtected("p", "secret", "pw", out _);

            root.LinkOtherGroupPrimsToThisGroup(other);

            Assert.That(Keys(root), Is.EqualTo(new[] { "a", "b", "p" }));
            Assert.That(root.LinksetData.Read("a"), Is.EqualTo("root-a"), "a clash keeps the linkset linked to");
            Assert.That(root.LinksetData.ReadProtected("p", "pw"), Is.EqualTo("secret"), "a protected pair keeps its check");
            Assert.That(root.PartCount, Is.EqualTo(2));
        }

        [Test]
        public void LinkingDropsWhatDoesNotFitInKeyOrderAndTheOtherPairsAreNotAnEvent()
        {
            SceneObjectGroup root = Group("root", 1, at: new Vector3(100f, 100f, 40f));
            SceneObjectGroup other = Group("other", 1, at: new Vector3(103f, 100f, 40f));
            Put(root, "root", new string('x', 131072 - 4 - 10));
            Put(other, "a", new string('y', 20));
            Put(other, "b", new string('y', 5));
            Put(other, "c", new string('y', 5));
            Put(other, "d", "yy");

            root.LinkOtherGroupPrimsToThisGroup(other);

            Assert.That(Keys(root), Is.EqualTo(new[] { "b", "d", "root" }));
        }

        [Test]
        public void ABatchOfGroupsMergesInTheOrderTheLinkTakesThem()
        {
            SceneObjectGroup root = Group("root", 1, at: new Vector3(100f, 100f, 40f));
            SceneObjectGroup first = Group("first", 1, at: new Vector3(103f, 100f, 40f));
            SceneObjectGroup second = Group("second", 1, at: new Vector3(106f, 100f, 40f));
            Put(first, "x", "from-first");
            Put(second, "x", "from-second");
            Put(second, "y", "from-second");

            root.LinkOtherGroupsPrimsToThisGroup(new[] { first, second });

            Assert.That(root.LinksetData.Read("x"), Is.EqualTo("from-first"));
            Assert.That(root.LinksetData.Read("y"), Is.EqualTo("from-second"));
        }

        [Test]
        public void AChildUnlinkedLeavesWithAnEmptyStoreAndTheLinksetKeepsItsOwn()
        {
            SceneObjectGroup root = Group("root", 3);
            Put(root, "k", "v");
            SceneObjectPart child = root.GetLinkNumPart(2);

            root.DelinkFromGroup(child, true, true);

            Assert.That(root.LinksetData.Read("k"), Is.EqualTo("v"));
            Assert.That(child.ParentGroup.LinksetData.IsEmpty, Is.True);
            Assert.That(child.ParentGroup, Is.Not.SameAs(root));
        }

        [Test]
        public void TheRootUnlinkedKeepsTheStoreAndTheRemainderRelinkedUnderANewRootHasNone()
        {
            SceneObjectGroup group = Group("root", 4);
            Put(group, "k", "v");
            SceneObjectPart oldRoot = group.RootPart;
            List<uint> rest = group.GetParts().Where(p => p != oldRoot).Select(p => p.LocalId).ToList();
            MockClientAPI client = new MockClientAPI { AgentId = m_owner, Scene = m_scene };

            m_scene.SceneContents.DelinkObjects(client, new List<uint> { oldRoot.LocalId });

            Assert.That(oldRoot.ParentGroup.LinksetData.Read("k"), Is.EqualTo("v"), "the root keeps the store");
            SceneObjectGroup remainder = m_scene.SceneContents.GetGroupByPrim(rest[0]);
            Assert.That(remainder, Is.Not.SameAs(oldRoot.ParentGroup));
            Assert.That(remainder.PartCount, Is.EqualTo(3));
            Assert.That(remainder.LinksetData.IsEmpty, Is.True, "the prims left behind have empty stores");
        }

        // ---------------------------------------------------------------- archives

        [Test]
        public void ABackupCopySerializedToXmlCarriesTheStore()
        {
            SceneObjectGroup g = Group("a", 2);
            Put(g, "k", "v");
            SceneObjectGroup backup = g.Copy(g.OwnerID, g.GroupID, false, true);

            SceneObjectGroup read = SceneObjectSerializer.FromXml2Format(SceneObjectSerializer.ToXml2Format(backup, false));

            Assert.That(read.LinksetData.Read("k"), Is.EqualTo("v"));
        }
    }
}
