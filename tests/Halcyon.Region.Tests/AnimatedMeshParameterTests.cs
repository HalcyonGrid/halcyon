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
