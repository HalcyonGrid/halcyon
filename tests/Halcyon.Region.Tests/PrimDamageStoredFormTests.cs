using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Halcyon.Framework;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using ObjectXml = Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What a prim keeps of damage and health (handoff brief 123 item B6 stage 1, ADR scripting/0010 points 4 and 17): the amount it delivers (-100 to 100), its type, and its health (any finite float), all 0 on a
    /// new prim. Each is stored where a prim is stored and only when it is not 0 (Thoosa part members 65 to 67, three optional elements of the object XML, the region database's three nullable columns), is
    /// copied with the prim, and is read back as 0 when it is odd. A prim with none of them is stored as it was before, byte for byte, and a reader of 10.0.x skips what it does not know (ADR 0047 points 3 and 4).
    /// </summary>
    [TestFixture]
    public class PrimDamageStoredFormTests
    {
        private static SceneObjectPart Part(string name = "p")
        {
            return new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(100f, 128f, 25f), Quaternion.Identity, Vector3.Zero, false) { Name = name };
        }

        /// <summary>A prim that is the root of its own object: the part serializers and <c>Copy</c> read the object the prim is in.</summary>
        private static SceneObjectPart InAnObject(float damage, int type, float health)
        {
            SceneObjectPart part = Part("hit");
            part.Damage = damage;
            part.DamageType = type;
            part.Health = health;
            return new SceneObjectGroup(part).RootPart;
        }

        private static void AssertValues(SceneObjectPart part, float damage, int type, float health, string where)
        {
            Assert.That((part.Damage, part.DamageType, part.Health), Is.EqualTo((damage, type, health)), where);
        }

        // ---------------------------------------------------------------- the values

        [Test]
        public void ANewPrimHasNoDamageNoTypeAndNoHealth()
        {
            AssertValues(Part(), 0f, 0, 0f, "a new prim");
        }

        [Test]
        public void TheAmountIsKeptWithinMinus100AndPlus100AndAnythingNotFiniteIsZero()
        {
            SceneObjectPart part = Part();

            part.Damage = 250f; Assert.That(part.Damage, Is.EqualTo(100f));
            part.Damage = -250f; Assert.That(part.Damage, Is.EqualTo(-100f));
            part.Damage = 12.5f; Assert.That(part.Damage, Is.EqualTo(12.5f));
            part.Damage = float.NaN; Assert.That(part.Damage, Is.EqualTo(0f));
            part.Damage = 40f; part.Damage = float.PositiveInfinity; Assert.That(part.Damage, Is.EqualTo(0f), "infinity is 0, not 100");
            part.Damage = 40f; part.Damage = float.NegativeInfinity; Assert.That(part.Damage, Is.EqualTo(0f));
        }

        [Test]
        public void TheHealthIsAnyFiniteFloatAndAnythingElseIsZero()
        {
            SceneObjectPart part = Part();

            part.Health = 1.0e30f; Assert.That(part.Health, Is.EqualTo(1.0e30f));
            part.Health = -5.5f; Assert.That(part.Health, Is.EqualTo(-5.5f));
            part.Health = float.NaN; Assert.That(part.Health, Is.EqualTo(0f));
            part.Health = 3f; part.Health = float.PositiveInfinity; Assert.That(part.Health, Is.EqualTo(0f));
        }

        [Test]
        public void TheTypeIsAnyInteger()
        {
            SceneObjectPart part = Part();

            part.DamageType = int.MinValue; Assert.That(part.DamageType, Is.EqualTo(int.MinValue));
            part.DamageType = 99; Assert.That(part.DamageType, Is.EqualTo(99));
        }

        [Test]
        public void ChangingAValueMarksTheObjectForSaving()
        {
            SceneObjectPart part = new SceneObjectGroup(Part()).RootPart;

            part.ParentGroup.HasGroupChanged = false;
            part.Damage = 5f;
            Assert.That(part.ParentGroup.HasGroupChanged, Is.True, "damage");

            part.ParentGroup.HasGroupChanged = false;
            part.DamageType = 2;
            Assert.That(part.ParentGroup.HasGroupChanged, Is.True, "type");

            part.ParentGroup.HasGroupChanged = false;
            part.Health = 8f;
            Assert.That(part.ParentGroup.HasGroupChanged, Is.True, "health");
        }

        // ---------------------------------------------------------------- Copy

        [Test]
        public void ACopyKeepsTheThreeValuesAndTheTwoAreIndependentAfterwards()
        {
            Scene scene = SceneHelper.CreateFullScene(19172, 1000, 1000);
            try
            {
                SceneObjectPart original = InAnObject(25f, 5, 300f);
                SceneObjectGroup group = original.ParentGroup;
                scene.AddNewSceneObject(group, false);

                SceneObjectPart copy = original.Copy(1, UUID.Random(), UUID.Zero, 1, false);
                SceneObjectGroup groupCopy = group.Copy(UUID.Random(), UUID.Zero, true);

                AssertValues(copy, 25f, 5, 300f, "a part copy");
                AssertValues(groupCopy.RootPart, 25f, 5, 300f, "a group copy");
                copy.Damage = 1f;
                AssertValues(original, 25f, 5, 300f, "the original");
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        // ---------------------------------------------------------------- Thoosa

        [Test]
        public void TheThreeValuesGoThroughThoosaAsAPart()
        {
            SceneObjectPart part = InAnObject(25f, 5, 300f);
            SerializationEngine engine = new SerializationEngine();

            SceneObjectPart back = engine.SceneObjectSerializer.DeserializePartFromBytes(engine.SceneObjectSerializer.SerializePartToBytes(part, SerializationFlags.None));

            AssertValues(back, 25f, 5, 300f, "Thoosa part snapshot");
        }

        [Test]
        public void ANegativeAmountAndANegativeTypeAndANegativeHealthGoThroughThoosa()
        {
            SceneObjectPart part = InAnObject(-100f, -1, -2.5f);
            SerializationEngine engine = new SerializationEngine();

            SceneObjectPart back = engine.SceneObjectSerializer.DeserializePartFromBytes(engine.SceneObjectSerializer.SerializePartToBytes(part, SerializationFlags.None));

            AssertValues(back, -100f, -1, -2.5f, "Thoosa part snapshot");
        }

        [Test]
        public void TheThreeValuesGoThroughAGroupInThoosaAsACrossingSendsIt()
        {
            SceneObjectPart root = InAnObject(25f, 5, 300f);
            SceneObjectPart child = Part("child");
            child.Damage = -10f;
            child.DamageType = 7;
            root.ParentGroup.AddPart(child);
            SerializationEngine engine = new SerializationEngine();

            SceneObjectGroup back = engine.SceneObjectSerializer.DeserializeGroupFromBytes(engine.SceneObjectSerializer.SerializeGroupToBytes(root.ParentGroup, SerializationFlags.None));

            AssertValues(back.RootPart, 25f, 5, 300f, "the root");
            AssertValues(back.GetParts().First(p => p.UUID == child.UUID), -10f, 7, 0f, "a child keeps its own");
        }

        private static int[] TopLevelFields(byte[] bytes)
        {
            var fields = new System.Collections.Generic.List<int>();
            using (var stream = new MemoryStream(bytes))
            {
                var reader = ProtoBuf.ProtoReader.State.Create(stream, ProtoBuf.Meta.RuntimeTypeModel.Default);
                try
                {
                    int field;
                    while ((field = reader.ReadFieldHeader()) > 0)
                    {
                        fields.Add(field);
                        reader.SkipField();
                    }
                }
                finally
                {
                    reader.Dispose();
                }
            }
            return fields.ToArray();
        }

        [Test]
        public void ThePartIsWrittenWithMembers65To67AndAPartWithNoneIsWrittenWithoutThem()
        {
            SerializationEngine engine = new SerializationEngine();

            int[] withValues = TopLevelFields(engine.SceneObjectSerializer.SerializePartToBytes(InAnObject(25f, 5, 300f), SerializationFlags.None));
            int[] without = TopLevelFields(engine.SceneObjectSerializer.SerializePartToBytes(InAnObject(0f, 0, 0f), SerializationFlags.None));

            Assert.That(withValues, Does.Contain(65).And.Contain(66).And.Contain(67), "damage, type and health are members 65, 66 and 67");
            Assert.That(without.Where(f => f >= 65), Is.Empty, "a part with none writes none of them: it is the bytes of 10.0 (the stored forms test holds them whole)");
        }

        [Test]
        public void EachValueIsWrittenOnlyWhenItIsNotZero()
        {
            SerializationEngine engine = new SerializationEngine();

            Assert.That(TopLevelFields(engine.SceneObjectSerializer.SerializePartToBytes(InAnObject(5f, 0, 0f), SerializationFlags.None)).Where(f => f >= 65), Is.EqualTo(new[] { 65 }));
            Assert.That(TopLevelFields(engine.SceneObjectSerializer.SerializePartToBytes(InAnObject(0f, 3, 0f), SerializationFlags.None)).Where(f => f >= 65), Is.EqualTo(new[] { 66 }));
            Assert.That(TopLevelFields(engine.SceneObjectSerializer.SerializePartToBytes(InAnObject(0f, 0, 9f), SerializationFlags.None)).Where(f => f >= 65), Is.EqualTo(new[] { 67 }));
        }

        /// <summary>A reader as 10.0 had it: the part snapshot without members 65 to 67 (and without any other it does not need here). protobuf-net skips what it does not know.</summary>
        [ProtoBuf.ProtoContract]
        public class TenZeroShapedPart
        {
            [ProtoBuf.ProtoMember(1)] public Guid Id;
            [ProtoBuf.ProtoMember(2)] public string Name;
            [ProtoBuf.ProtoMember(64)] public ServerPrimFlags ServerFlags;
        }

        [Test]
        public void AReaderOfTenZeroReadsTheBytesWithTheNewMembersAndLosesOnlyThem()
        {
            SceneObjectPart part = InAnObject(25f, 5, 300f);
            part.Name = "hit-name";
            SerializationEngine engine = new SerializationEngine();
            byte[] bytes = engine.SceneObjectSerializer.SerializePartToBytes(part, SerializationFlags.None);
            Assert.That(TopLevelFields(bytes), Does.Contain(67), "the setup: the new members are in the bytes");

            TenZeroShapedPart old;
            using (var stream = new MemoryStream(bytes))
                old = ProtoBuf.Serializer.Deserialize<TenZeroShapedPart>(stream);

            Assert.That(old.Name, Is.EqualTo("hit-name"));
            Assert.That(old.Id, Is.EqualTo(part.UUID.Guid));
        }

        // ---------------------------------------------------------------- the object XML

        private static string Write(SceneObjectGroup g, string format)
        {
            return format == "original" ? ObjectXml.ToOriginalXmlFormat(g, false) : ObjectXml.ToXml2Format(g, false);
        }

        private static SceneObjectGroup Read(string xml, string format)
        {
            return format == "original" ? ObjectXml.FromOriginalXmlFormat(xml) : ObjectXml.FromXml2Format(xml);
        }

        [TestCase("original")]
        [TestCase("xml2")]
        public void TheThreeValuesGoThroughBothObjectXmlForms(string format)
        {
            SceneObjectPart root = InAnObject(25f, 5, 300.5f);
            SceneObjectPart child = Part("child");
            child.Damage = -10f;
            root.ParentGroup.AddPart(child);

            string xml = Write(root.ParentGroup, format);
            SceneObjectGroup back = Read(xml, format);

            Assert.That(Regex.Matches(xml, "<Damage>").Count, Is.EqualTo(2), "an element for each prim that has one");
            Assert.That(xml, Does.Contain("<Damage>25</Damage>").And.Contain("<DamageType>5</DamageType>").And.Contain("<Health>300.5</Health>"));
            AssertValues(back.RootPart, 25f, 5, 300.5f, format + " root");
            AssertValues(back.GetParts().First(p => p.UUID == child.UUID), -10f, 0, 0f, format + " child");
        }

        [TestCase("original")]
        [TestCase("xml2")]
        public void APrimWithNoneOfThemWritesNoElementForThem(string format)
        {
            string xml = Write(new SceneObjectGroup(Part()), format);

            Assert.That(xml, Does.Not.Contain("<Damage").And.Not.Contain("<Health"), "no element: the object is the XML it was in 10.0");
        }

        [Test]
        public void EachElementIsWrittenOnlyWhenItsValueIsNotZero()
        {
            string damageOnly = Write(InAnObject(5f, 0, 0f).ParentGroup, "original");
            Assert.That(damageOnly, Does.Contain("<Damage>").And.Not.Contain("<DamageType>").And.Not.Contain("<Health>"));

            string typeOnly = Write(InAnObject(0f, 4, 0f).ParentGroup, "original");
            Assert.That(typeOnly, Does.Contain("<DamageType>4</DamageType>").And.Not.Contain("<Damage>").And.Not.Contain("<Health>"));

            string healthOnly = Write(InAnObject(0f, 0, -3f).ParentGroup, "original");
            Assert.That(healthOnly, Does.Contain("<Health>-3</Health>").And.Not.Contain("<Damage>").And.Not.Contain("<DamageType>"));
        }

        private static string WithElements(string elements)
        {
            string xml = ObjectXml.ToOriginalXmlFormat(new SceneObjectGroup(Part()), false);
            int at = xml.IndexOf("</RootPart>", StringComparison.Ordinal);
            Assert.That(at, Is.GreaterThan(0));
            int endOfPart = xml.LastIndexOf("</SceneObjectPart>", at, StringComparison.Ordinal);
            Assert.That(endOfPart, Is.GreaterThan(0), "the part's closing tag");
            return xml.Substring(0, endOfPart) + elements + xml.Substring(endOfPart);
        }

        [TestCase("<Damage>abc</Damage>")]
        [TestCase("<Damage></Damage>")]
        [TestCase("<Damage>NaN</Damage>")]
        [TestCase("<Damage>Infinity</Damage>")]
        [TestCase("<Damage>1e999</Damage>")]
        public void ADamageThatIsNotAFiniteNumberIsReadAsZeroAndTheObjectLoads(string element)
        {
            SceneObjectGroup read = ObjectXml.FromOriginalXmlFormat(WithElements(element));

            Assert.That(read.RootPart.Damage, Is.EqualTo(0f));
        }

        [Test]
        public void AnAmountOutOfRangeIsCutAtTheLimitWhenTheXmlIsRead()
        {
            Assert.That(ObjectXml.FromOriginalXmlFormat(WithElements("<Damage>5000</Damage>")).RootPart.Damage, Is.EqualTo(100f));
            Assert.That(ObjectXml.FromOriginalXmlFormat(WithElements("<Damage>-5000</Damage>")).RootPart.Damage, Is.EqualTo(-100f));
        }

        [TestCase("<DamageType>abc</DamageType>")]
        [TestCase("<DamageType>2.5</DamageType>")]
        [TestCase("<DamageType>99999999999</DamageType>")]
        [TestCase("<DamageType></DamageType>")]
        public void ATypeThatIsNotAnIntegerIsReadAsZeroAndTheObjectLoads(string element)
        {
            Assert.That(ObjectXml.FromOriginalXmlFormat(WithElements(element)).RootPart.DamageType, Is.EqualTo(0));
        }

        [TestCase("<Health>abc</Health>")]
        [TestCase("<Health>NaN</Health>")]
        [TestCase("<Health>-Infinity</Health>")]
        [TestCase("<Health>1e999</Health>")]
        public void AHealthThatIsNotAFiniteNumberIsReadAsZeroAndTheObjectLoads(string element)
        {
            Assert.That(ObjectXml.FromOriginalXmlFormat(WithElements(element)).RootPart.Health, Is.EqualTo(0f));
        }

        [Test]
        public void ANumberIsWrittenAndReadWhateverTheCultureOfTheMachine()
        {
            System.Globalization.CultureInfo before = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
                SceneObjectPart part = InAnObject(12.5f, 3, 0.25f);

                string xml = ObjectXml.ToOriginalXmlFormat(part.ParentGroup, false);
                AssertValues(ObjectXml.FromOriginalXmlFormat(xml).RootPart, 12.5f, 3, 0.25f, "read in a culture with a decimal comma");
                Assert.That(xml, Does.Contain("<Damage>12.5</Damage>"));
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = before;
            }
        }

        /// <summary>
        /// What a region of 10.0.x does with the new elements (ADR 0047 point 4, the brief's check at <c>v10.0.2</c>): it reads a part with <c>XmlSerializer</c> and no handler for an unknown node, which skips an
        /// element it has no member for. Here the same reader meets an element no member has.
        /// </summary>
        [Test]
        public void AnElementOfAPartThatNoMemberHasIsSkippedAndTheRestOfThePartIsRead()
        {
            SceneObjectGroup read = ObjectXml.FromOriginalXmlFormat(WithElements("<HalcyonAnElementOfALaterMinor>5</HalcyonAnElementOfALaterMinor>"));

            Assert.That(read.RootPart.Name, Is.EqualTo("p"));
        }
    }
}
