using System.IO;
using System.Linq;
using System.Xml.Serialization;
using Halcyon.Framework;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The extended mesh parameter that marks a linkset as animated mesh (handoff brief 15 session 2, item 3): extra parameter 0x70, a 32-bit flag word of which the viewer defines one bit.
    /// What is stored, what is sent, and that a prim that is not animated is stored and sent exactly as it was.
    /// </summary>
    [TestFixture]
    public class AnimatedMeshParameterTests
    {
        private static PrimitiveBaseShape Animated()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.ExtendedMeshFlags = PrimitiveBaseShape.AnimatedMeshEnabledFlag;
            return shape;
        }

        [Test]
        public void APrimThatIsNotAnimatedSendsNoExtendedMeshParameter()
        {
            Assert.That(PrimitiveBaseShape.CreateBox().ExtraParams, Is.EqualTo(new byte[] { 0 }));
        }

        [Test]
        public void AnAnimatedPrimSendsTheParameterInTheViewersLayout()
        {
            // count 1; type 0x0070 and size 4, little-endian; the flag word 1.
            Assert.That(Animated().ExtraParams, Is.EqualTo(new byte[] { 1, 0x70, 0x00, 4, 0, 0, 0, 1, 0, 0, 0 }));
        }

        [Test]
        public void TheParameterSitsBesideTheOthersAndEachIsReadBack()
        {
            PrimitiveBaseShape shape = Animated();
            shape.FlexiEntry = true;
            shape.LightEntry = true;
            shape.SculptEntry = true;
            shape.SculptTexture = UUID.Random();
            shape.SculptType = 5;

            byte[] bytes = shape.ExtraParams;
            Assert.That(bytes[0], Is.EqualTo(4));

            PrimitiveBaseShape read = new PrimitiveBaseShape();
            read.ExtraParams = bytes;

            Assert.That(read.AnimatedMeshEnabled, Is.True);
            Assert.That(read.FlexiEntry && read.LightEntry && read.SculptEntry, Is.True);
            Assert.That(read.SculptTexture, Is.EqualTo(shape.SculptTexture));
        }

        [Test]
        public void ARegionDatabaseRowReadBackKeepsTheFlag()
        {
            // The region database keeps ExtraParams as the bytes the shape wrote; this is the read of such a row.
            PrimitiveBaseShape read = new PrimitiveBaseShape();
            read.ExtraParams = Animated().ExtraParams;
            Assert.That(read.ExtendedMeshFlags, Is.EqualTo(1u));
            Assert.That(read.ExtraParams, Is.EqualTo(Animated().ExtraParams));
        }

        [Test]
        public void ABlobWithAnUnknownParameterBeforeOursIsStillReadToTheEnd()
        {
            // count 2: an unknown type 0x55 with 3 bytes, then ours.
            byte[] blob = { 2, 0x55, 0, 3, 0, 0, 0, 9, 9, 9, 0x70, 0, 4, 0, 0, 0, 1, 0, 0, 0 };
            PrimitiveBaseShape read = new PrimitiveBaseShape();
            read.ExtraParams = blob;
            Assert.That(read.AnimatedMeshEnabled, Is.True);
        }

        [Test]
        public void ATruncatedBlobIsNotAnError()
        {
            PrimitiveBaseShape read = new PrimitiveBaseShape();
            Assert.DoesNotThrow(() => read.ExtraParams = new byte[] { 3, 0x70, 0, 4 });
            Assert.DoesNotThrow(() => read.ExtraParams = new byte[] { 1, 0x70, 0, 4, 0, 0, 0, 1 });
            Assert.That(read.AnimatedMeshEnabled, Is.False);
        }

        [Test]
        public void OnlyTheDefinedFlagIsKept()
        {
            PrimitiveBaseShape shape = new PrimitiveBaseShape();
            shape.ReadInUpdateExtraParam(PrimitiveBaseShape.ExtendedMeshParamType, true, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF });
            Assert.That(shape.ExtendedMeshFlags, Is.EqualTo(1u));
        }

        [TestCase(0)]
        [TestCase(3)]
        [TestCase(5)]
        public void AParameterThatIsNotFourBytesIsNotTaken(int length)
        {
            PrimitiveBaseShape shape = Animated();
            shape.ReadInUpdateExtraParam(PrimitiveBaseShape.ExtendedMeshParamType, true, new byte[length]);
            Assert.That(shape.AnimatedMeshEnabled, Is.False);
        }

        [Test]
        public void TheViewersNotAnimatedIsTheParameterInUseWithZeroFlagsAndTakesTheFlagOff()
        {
            PrimitiveBaseShape shape = Animated();
            shape.ReadInUpdateExtraParam(PrimitiveBaseShape.ExtendedMeshParamType, true, new byte[4]);
            Assert.That(shape.AnimatedMeshEnabled, Is.False);
            Assert.That(shape.ExtraParams, Is.EqualTo(new byte[] { 0 }));

            shape = Animated();
            shape.ReadInUpdateExtraParam(PrimitiveBaseShape.ExtendedMeshParamType, false, new byte[4]);
            Assert.That(shape.AnimatedMeshEnabled, Is.False);
        }

        [Test]
        public void ObjectXmlOfAPrimThatIsNotAnimatedHasNoElementForIt()
        {
            string xml = Xml(PrimitiveBaseShape.CreateBox());
            Assert.That(xml, Does.Not.Contain("ExtendedMeshFlags"));
        }

        [Test]
        public void ObjectXmlKeepsTheFlag()
        {
            string xml = Xml(Animated());
            Assert.That(xml, Does.Contain("<ExtendedMeshFlags>1</ExtendedMeshFlags>"));

            PrimitiveBaseShape read = (PrimitiveBaseShape)new XmlSerializer(typeof(PrimitiveBaseShape)).Deserialize(new StringReader(xml));
            Assert.That(read.AnimatedMeshEnabled, Is.True);
        }

        [Test]
        public void ObjectXmlWrittenBeforeTheParameterExistedReadsAsNotAnimated()
        {
            string xml = Xml(PrimitiveBaseShape.CreateBox());
            PrimitiveBaseShape read = (PrimitiveBaseShape)new XmlSerializer(typeof(PrimitiveBaseShape)).Deserialize(new StringReader(xml));
            Assert.That(read.ExtendedMeshFlags, Is.EqualTo(0u));
        }

        [Test]
        public void TheWholeObjectXmlOfAnAnimatedGroupRoundTrips()
        {
            SceneObjectGroup group = Group(Animated());
            SceneObjectGroup read = Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.FromXml2Format(Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.ToXml2Format(group, true));
            Assert.That(read.RootPart.Shape.AnimatedMeshEnabled, Is.True);
        }

        [Test]
        public void ThePartRoundTripsThroughTheThoosaFormat()
        {
            SerializationEngine engine = new SerializationEngine();
            SceneObjectGroup group = Group(Animated());

            byte[] bytes = engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.None);
            SceneObjectGroup read = engine.SceneObjectSerializer.DeserializeGroupFromBytes(bytes);

            Assert.That(read.RootPart.Shape.AnimatedMeshEnabled, Is.True);
            Assert.That(read.RootPart.Shape.ExtendedMeshFlags, Is.EqualTo(1u));
        }

        [Test]
        public void TheThoosaBytesOfAGroupThatIsNotAnimatedDoNotChange()
        {
            // The snapshot has no field of its own for the parameter: it rides in ExtraParams, which a prim that is not animated writes as it always did.
            SerializationEngine engine = new SerializationEngine();
            SceneObjectGroup plain = Group(PrimitiveBaseShape.CreateBox());
            SceneObjectGroup animated = Group(Animated());
            animated.RootPart.Shape.ExtendedMeshFlags = 0;

            Assert.That(engine.SceneObjectSerializer.SerializeGroupToBytes(animated, SerializationFlags.None).Length,
                Is.EqualTo(engine.SceneObjectSerializer.SerializeGroupToBytes(plain, SerializationFlags.None).Length));
        }

        // ---- a stored blob is never trusted (review finding 3): whatever it holds, reading it cannot throw and keeps what was read before the bad parameter ----

        private static byte[] Param(ushort type, int declaredLength, byte[] data)
        {
            byte[] bytes = new byte[6 + data.Length];
            bytes[0] = (byte)(type & 0xFF);
            bytes[1] = (byte)(type >> 8);
            bytes[2] = (byte)(declaredLength & 0xFF);
            bytes[3] = (byte)((declaredLength >> 8) & 0xFF);
            bytes[4] = (byte)((declaredLength >> 16) & 0xFF);
            bytes[5] = (byte)((declaredLength >> 24) & 0xFF);
            System.Array.Copy(data, 0, bytes, 6, data.Length);
            return bytes;
        }

        private static byte[] Blob(int count, params byte[][] parts)
        {
            return new byte[] { (byte)count }.Concat(parts.SelectMany(p => p)).ToArray();
        }

        private static byte[] LightData()
        {
            PrimitiveBaseShape light = new PrimitiveBaseShape { LightEntry = true, LightRadius = 5f, LightIntensity = 0.5f };
            return light.GetLightBytes();
        }

        private static PrimitiveBaseShape Read(byte[] blob)
        {
            PrimitiveBaseShape read = new PrimitiveBaseShape();
            Assert.DoesNotThrow(() => read.ExtraParams = blob);
            return read;
        }

        [Test]
        public void TheExtendedMeshParameterOfLengthEightIsIgnoredAndTheNextParameterIsStillRead()
        {
            byte[] blob = Blob(2, Param(0x70, 8, new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 }), Param(0x20, 16, LightData()));
            PrimitiveBaseShape read = Read(blob);
            Assert.That(read.AnimatedMeshEnabled, Is.False, "a size other than 4 is an invalid parameter");
            Assert.That(read.LightEntry, Is.True, "and it did not desynchronise the reader");
            Assert.That(read.LightRadius, Is.EqualTo(5f));
        }

        [Test]
        public void TheExtendedMeshParameterOfLengthZeroIsIgnoredAndTheNextParameterIsStillRead()
        {
            PrimitiveBaseShape read = Read(Blob(2, Param(0x70, 0, new byte[0]), Param(0x20, 16, LightData())));
            Assert.That(read.AnimatedMeshEnabled, Is.False);
            Assert.That(read.LightEntry, Is.True);
        }

        [Test]
        public void TheExtendedMeshParameterThatRunsPastTheEndIsIgnoredAndTheEarlierOnesSurvive()
        {
            PrimitiveBaseShape read = Read(Blob(2, Param(0x20, 16, LightData()), Param(0x70, 4, new byte[] { 1, 0 })));
            Assert.That(read.LightEntry, Is.True);
            Assert.That(read.AnimatedMeshEnabled, Is.False);
        }

        [TestCase((ushort)0x10, 16)]
        [TestCase((ushort)0x30, 17)]
        [TestCase((ushort)0x40, 28)]
        public void ATruncatedKnownParameterIsIgnoredWithoutAnErrorAndTheEarlierOnesSurvive(ushort type, int fullLength)
        {
            // Declared whole, cut short by the end of the blob; and declared short, so it is shorter than the type needs.
            PrimitiveBaseShape cutOff = Read(Blob(2, Param(0x20, 16, LightData()), Param(type, fullLength, new byte[fullLength - 5])));
            Assert.That(cutOff.LightEntry, Is.True, "the parameter before the bad one is kept");
            AssertNothingKept(cutOff, type);

            PrimitiveBaseShape declaredShort = Read(Blob(2, Param(0x20, 16, LightData()), Param(type, fullLength - 5, new byte[fullLength - 5])));
            Assert.That(declaredShort.LightEntry, Is.True);
            AssertNothingKept(declaredShort, type);
        }

        [Test]
        public void ATruncatedLightParameterIsIgnoredAndTheEarlierOnesSurvive()
        {
            PrimitiveBaseShape read = Read(Blob(2, Param(0x70, 4, new byte[] { 1, 0, 0, 0 }), Param(0x20, 16, new byte[11])));
            Assert.That(read.AnimatedMeshEnabled, Is.True);
            Assert.That(read.LightEntry, Is.False);
        }

        private static void AssertNothingKept(PrimitiveBaseShape shape, ushort type)
        {
            switch (type)
            {
                case 0x10: Assert.That(shape.FlexiEntry, Is.False); break;
                case 0x30: Assert.That(shape.SculptEntry, Is.False); break;
                case 0x40: Assert.That(shape.ProjectionEntry, Is.False); break;
            }
        }

        [Test]
        public void ATruncatedSculptParameterDoesNotThrowWhateverTheLengthItClaims()
        {
            foreach (int claimed in new[] { 0, 1, 16, 17, 18, 1000, int.MaxValue })
                foreach (int actual in new[] { 0, 1, 10, 16 })
                    Read(Blob(1, Param(0x30, claimed, new byte[actual])));
        }

        [TestCase(0x10)]
        [TestCase(0x20)]
        [TestCase(0x30)]
        [TestCase(0x40)]
        [TestCase(0x70)]
        [TestCase(0x55)]
        public void AParameterThatClaimsFourGigabytesStopsTheReadAndKeepsTheEarlierOnes(int type)
        {
            PrimitiveBaseShape read = Read(Blob(2, Param(0x20, 16, LightData()), Param((ushort)type, -1, new byte[3])));
            Assert.That(read.LightEntry, Is.True);
            Assert.That(read.AnimatedMeshEnabled, Is.False);
        }

        [Test]
        public void AKnownParameterLongerThanItNeedsIsReadAndSkippedByItsOwnLength()
        {
            byte[] longLight = LightData().Concat(new byte[] { 9, 9, 9, 9 }).ToArray();
            PrimitiveBaseShape read = Read(Blob(2, Param(0x20, 20, longLight), Param(0x70, 4, new byte[] { 1, 0, 0, 0 })));
            Assert.That(read.LightEntry, Is.True);
            Assert.That(read.LightRadius, Is.EqualTo(5f));
            Assert.That(read.AnimatedMeshEnabled, Is.True, "the parameter after it is where its length says it is");
        }

        [Test]
        public void EveryTruncationOfABlobWithAllTheParametersReadsWithoutAnError()
        {
            PrimitiveBaseShape full = Animated();
            full.FlexiEntry = true;
            full.LightEntry = true;
            full.SculptEntry = true;
            full.SculptTexture = UUID.Random();
            full.SculptType = 5;
            full.ProjectionEntry = true;
            byte[] blob = full.ExtraParams;

            for (int length = 0; length <= blob.Length; length++)
                Read(blob.Take(length).ToArray());
        }

        [Test]
        public void TheReadersOfTheViewersParametersAreNullSafe()
        {
            PrimitiveBaseShape shape = Animated();
            foreach (ushort type in new ushort[] { 0x10, 0x20, 0x30, 0x40, 0x70 })
                Assert.DoesNotThrow(() => shape.ReadInUpdateExtraParam(type, true, null));
            foreach (ushort type in new ushort[] { 0x10, 0x20, 0x30, 0x40 })
                Assert.DoesNotThrow(() => shape.ReadInUpdateExtraParam(type, true, new byte[3]));
        }

        // ---- the flag word read from storage (review finding 4) ----

        [TestCase(4294967294u, 0u)]
        [TestCase(4294967295u, 1u)]
        [TestCase(2u, 0u)]
        [TestCase(3u, 1u)]
        public void ObjectXmlWithJunkBitsInTheFlagWordKeepsOnlyTheDefinedBit(uint stored, uint expected)
        {
            string xml = Xml(PrimitiveBaseShape.CreateBox()).Replace("</PrimitiveBaseShape>", "<ExtendedMeshFlags>" + stored + "</ExtendedMeshFlags></PrimitiveBaseShape>");
            Assert.That(xml, Does.Contain("<ExtendedMeshFlags>" + stored + "<"), "the crafted element is there");
            PrimitiveBaseShape read = (PrimitiveBaseShape)new XmlSerializer(typeof(PrimitiveBaseShape)).Deserialize(new StringReader(xml));
            Assert.That(read.ExtendedMeshFlags, Is.EqualTo(expected));
            Assert.That(read.ExtraParams, expected == 0 ? Is.EqualTo(new byte[] { 0 }) : Is.EqualTo(Animated().ExtraParams), "and what is sent to viewers is the defined word only");
        }

        [Test]
        public void ThePropertyItselfKeepsOnlyTheDefinedBit()
        {
            PrimitiveBaseShape shape = new PrimitiveBaseShape { ExtendedMeshFlags = 0xFFFFFFFE };
            Assert.That(shape.ExtendedMeshFlags, Is.EqualTo(0u));
        }

        private static SceneObjectGroup TwoPrimGroup(bool childAnimated)
        {
            SceneObjectGroup group = Group(Animated());
            SceneObjectPart child = new SceneObjectPart(UUID.Zero, childAnimated ? Animated() : PrimitiveBaseShape.CreateBox(), new Vector3(1, 2, 3), Quaternion.Identity, Vector3.Zero, false);
            child.Name = "Child";
            group.AddPart(child);
            return group;
        }

        [Test]
        public void AChildPrimWhoseStoredShapeCarriesTheFlagLosesItWhenTheGroupIsAssembled()
        {
            SceneObjectGroup group = TwoPrimGroup(childAnimated: true);
            SceneObjectPart child = group.GetParts().First(p => p != group.RootPart);
            Assert.That(child.Shape.AnimatedMeshEnabled, Is.False);
            Assert.That(group.RootPart.Shape.AnimatedMeshEnabled, Is.True, "the root keeps its own");
        }

        [Test]
        public void ObjectXmlOfAGroupWhoseChildCarriesTheFlagReadsWithTheFlagOnTheRootOnly()
        {
            SceneObjectGroup group = TwoPrimGroup(childAnimated: false);
            SceneObjectPart child = group.GetParts().First(p => p != group.RootPart);
            child.Shape.ExtendedMeshFlags = 1;   // as a hostile or damaged archive has it
            string xml = Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.ToXml2Format(group, true);
            Assert.That(xml.Split(new[] { "<ExtendedMeshFlags>1</ExtendedMeshFlags>" }, System.StringSplitOptions.None).Length - 1, Is.EqualTo(2), "the root's and the child's");

            SceneObjectGroup read = Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.FromXml2Format(xml);
            Assert.That(read.RootPart.Shape.AnimatedMeshEnabled, Is.True);
            Assert.That(read.GetParts().Where(p => p != read.RootPart).Any(p => p.Shape.ExtendedMeshFlags != 0), Is.False);
        }

        [Test]
        public void TheThoosaBytesOfAGroupWhoseChildCarriesTheFlagReadWithTheFlagOnTheRootOnly()
        {
            SerializationEngine engine = new SerializationEngine();
            SceneObjectGroup group = TwoPrimGroup(childAnimated: false);
            group.GetParts().First(p => p != group.RootPart).Shape.ExtendedMeshFlags = 1;

            SceneObjectGroup read = engine.SceneObjectSerializer.DeserializeGroupFromBytes(engine.SceneObjectSerializer.SerializeGroupToBytes(group, SerializationFlags.None));
            Assert.That(read.RootPart.Shape.AnimatedMeshEnabled, Is.True);
            Assert.That(read.GetParts().Where(p => p != read.RootPart).Any(p => p.Shape.ExtendedMeshFlags != 0), Is.False);
        }

        private static SceneObjectGroup Group(PrimitiveBaseShape shape)
        {
            SceneObjectPart root = new SceneObjectPart(UUID.Zero, shape, new Vector3(1, 2, 3), Quaternion.Identity, Vector3.Zero, false);
            root.Name = "Root";
            return new SceneObjectGroup(root);
        }

        private static string Xml(PrimitiveBaseShape shape)
        {
            using (StringWriter writer = new StringWriter())
            {
                new XmlSerializer(typeof(PrimitiveBaseShape)).Serialize(writer, shape);
                return writer.ToString();
            }
        }
    }
}
