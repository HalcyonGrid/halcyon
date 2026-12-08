using System.Linq;
using Halcyon.Framework;
using Halcyon.Testing;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Data.Thoosa.Serialization;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using ObjectXml = Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A face that carries one of the eleven baked layer ids (<c>IMG_USE_BAKED_*</c>, handoff brief 123 item B5) keeps it wherever the object goes: the region stores it as it stores any texture id,
    /// and a viewer resolves it (docs/bakes-on-mesh.md). Through the shape's texture bytes, the Thoosa stream a crossing and the region database use, object XML (an archive, an item taken to inventory)
    /// and a copy.
    /// </summary>
    [TestFixture]
    public class BakedLayerStorageTests
    {
        private static readonly UUID[] Layers =
        {
            new UUID("5a9f4a74-30f2-821c-b88d-70499d3e7183"), new UUID("ae2de45c-d252-50b8-5c6e-19f39ce79317"), new UUID("24daea5f-0539-cfcf-047f-fbc40b2786ba"),
            new UUID("52cc6bb6-2ee5-e632-d3ad-50197b1dcb8a"), new UUID("43529ce8-7faa-ad92-165a-bc4078371687"), new UUID("09aac1fb-6bce-0bee-7d44-caac6dbb6c63"),
            new UUID("ff62763f-d60a-9855-890b-0c96f8f8cd98"), new UUID("8e915e25-31d1-cc95-ae08-d58a47488251"), new UUID("9742065b-19b5-297c-858a-29711d539043"),
            new UUID("03642e83-2bd1-4eb9-34b4-4c47ed586d2d"), new UUID("edd51b77-fc10-ce7a-4b3d-011dfc349e4f"),
        };

        // A box of six faces: the first six layers one to a face, and the seventh as the default every other face would take.
        private static SceneObjectGroup GroupWithLayers()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            Primitive.TextureEntry te = shape.Textures;
            for (uint face = 0; face < 6; face++)
                te.CreateFace(face).TextureID = Layers[face];
            te.DefaultTexture.TextureID = Layers[6];
            shape.Textures = te;

            SceneObjectPart root = new SceneObjectPart(UUID.Zero, shape, new Vector3(1, 2, 3), Quaternion.Identity, Vector3.Zero, false) { Name = "Root" };
            return new SceneObjectGroup(root);
        }

        private static void AssertLayers(PrimitiveBaseShape shape, string how)
        {
            Primitive.TextureEntry te = shape.Textures;
            for (uint face = 0; face < 6; face++)
                Assert.That(te.GetFace(face).TextureID, Is.EqualTo(Layers[face]), how + ": face " + face);
            Assert.That(te.DefaultTexture.TextureID, Is.EqualTo(Layers[6]), how + ": the default");
        }

        [Test]
        public void TheTextureBytesOfAShapeReadBackTheSameIds()
        {
            PrimitiveBaseShape shape = GroupWithLayers().RootPart.Shape;

            PrimitiveBaseShape read = new PrimitiveBaseShape { TextureEntryBytes = shape.TextureEntryBytes };

            AssertLayers(read, "texture bytes");
        }

        [Test]
        public void TheShapeSnapshotTheRegionDatabaseAndAnObjectInTheThoosaStreamKeepThem()
        {
            PrimitiveBaseShape shape = GroupWithLayers().RootPart.Shape;
            using (System.IO.MemoryStream ms = new System.IO.MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(ms, PrimShapeSnapshot.FromShape(shape));
                ms.Position = 0;
                AssertLayers(ProtoBuf.Serializer.Deserialize<PrimShapeSnapshot>(ms).ToPrimitiveBaseShape(), "snapshot");
            }

            SerializationEngine engine = new SerializationEngine();
            SceneObjectGroup read = engine.SceneObjectSerializer.DeserializeGroupFromBytes(engine.SceneObjectSerializer.SerializeGroupToBytes(GroupWithLayers(), SerializationFlags.None));
            AssertLayers(read.RootPart.Shape, "Thoosa");
        }

        [Test]
        public void ObjectXmlKeepsThem()
        {
            SceneObjectGroup read = ObjectXml.FromXml2Format(ObjectXml.ToXml2Format(GroupWithLayers(), true));

            AssertLayers(read.RootPart.Shape, "object XML");
        }

        [Test]
        public void ACopyOfTheShapeKeepsThemAndDoesNotShareTheEntry()
        {
            PrimitiveBaseShape shape = GroupWithLayers().RootPart.Shape;

            PrimitiveBaseShape copy = shape.Copy();

            AssertLayers(copy, "copy");
            Primitive.TextureEntry te = copy.Textures;
            te.CreateFace(0).TextureID = UUID.Random();
            copy.Textures = te;
            AssertLayers(shape, "the original after the copy changed");
        }

        [Test]
        public void ACopyOfTheObjectKeepsThem()
        {
            Assert.That(Layers.Distinct().Count(), Is.EqualTo(11), "the setup: eleven distinct ids");
            Scene scene = SceneHelper.CreateFullScene(19171, 1000, 1000);
            try
            {
                SceneObjectGroup group = GroupWithLayers();
                scene.AddNewSceneObject(group, false);
                UUID owner = UUID.Random();

                AssertLayers(group.Copy(owner, UUID.Zero, true).RootPart.Shape, "a viewer's duplicate");
                AssertLayers(group.Copy(owner, UUID.Zero, false, true).RootPart.Shape, "a backup copy");
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }
    }
}
