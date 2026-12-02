using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Issue #117: the physics shape type of a prim shown correctly in the editor was lost when the region restarted. A viewer sets it with an
    /// ObjectFlagUpdate whose extra-physics block carries the type; when nothing else in the update changed (the common case: the flags
    /// are as they were) the part returned before it marked the object as changed, so the store never wrote the new type, and a child prim
    /// returned at once. These tests hold that a change of the type schedules the object for saving (a change of the physics material alone does not mark it: the type
    /// is what was reported lost), and that an OpenSim archive's part-level type is read without one odd element costing the object.
    /// </summary>
    [TestFixture]
    public class PhysicsShapeTypePersistenceTests
    {
        private static ObjectFlagUpdatePacket.ExtraPhysicsBlock[] Block(PhysicsShapeType type)
        {
            return new[]
            {
                new ObjectFlagUpdatePacket.ExtraPhysicsBlock
                {
                    PhysicsShapeType = (byte)type, Density = 1000f, Friction = 0.6f, Restitution = 0.5f, GravityMultiplier = 1f,
                },
            };
        }

        private static SceneObjectGroup Linkset(Scene scene, out SceneObjectPart child)
        {
            SceneObjectPart root = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = "root" };
            SceneObjectGroup group = new SceneObjectGroup(root);
            child = new SceneObjectPart(root.OwnerID, PrimitiveBaseShape.CreateBox(), new Vector3(101f, 100f, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = "child" };
            group.AddPart(child);
            scene.AddNewSceneObject(group, false);
            // as when the store has just written it
            group.HasGroupChanged = false;
            return group;
        }

        [Test]
        public void TheShapeTypeOfAChildPrimIsMarkedForSaving()
        {
            Scene scene = SceneHelper.CreateFullScene(9000, 1000, 1000);
            try
            {
                SceneObjectGroup group = Linkset(scene, out SceneObjectPart child);
                Assert.That(group.HasGroupChanged, Is.False, "the setup: the object is saved");

                child.UpdatePrimFlags(false, false, false, false, Block(PhysicsShapeType.None));

                Assert.That(child.Shape.PreferredPhysicsShape, Is.EqualTo(PhysicsShapeType.None));
                Assert.That(group.HasGroupChanged, Is.True, "the new type is written at the next save");
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        [Test]
        public void TheShapeTypeOfTheRootPrimIsMarkedForSavingWhenNothingElseChanged()
        {
            Scene scene = SceneHelper.CreateFullScene(9000, 1000, 1000);
            try
            {
                SceneObjectGroup group = Linkset(scene, out SceneObjectPart child);
                Assert.That(group.HasGroupChanged, Is.False);

                // the viewer sends the flags as they are, with the type the user chose
                group.UpdateFlags(false, false, false, false, Block(PhysicsShapeType.ConvexHull));

                Assert.That(group.RootPart.Shape.PreferredPhysicsShape, Is.EqualTo(PhysicsShapeType.ConvexHull));
                Assert.That(group.HasGroupChanged, Is.True);
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        [Test]
        public void AnUpdateThatChangesNothingDoesNotMarkTheObject()
        {
            Scene scene = SceneHelper.CreateFullScene(9000, 1000, 1000);
            try
            {
                SceneObjectGroup group = Linkset(scene, out SceneObjectPart child);
                child.UpdatePrimFlags(false, false, false, false, Block(PhysicsShapeType.Prim));
                group.HasGroupChanged = false;

                // the same type, the same material
                child.UpdatePrimFlags(false, false, false, false, Block(PhysicsShapeType.Prim));

                Assert.That(group.HasGroupChanged, Is.False, "no change, no write");
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        /// <summary>The object as an OpenSim archive holds it: the type is an element of each part, where Halcyon writes it inside the shape.</summary>
        private static string AsOpenSimWritesIt(SceneObjectGroup group, string rootType, string childType)
        {
            string xml = SceneObjectSerializer.ToOriginalXmlFormat(group, false);
            // the parts end in this order: the root, then the children
            int firstEnd = xml.IndexOf("</SceneObjectPart>", StringComparison.Ordinal);
            xml = xml.Insert(firstEnd, "<PhysicsShapeType>" + rootType + "</PhysicsShapeType>");
            int secondEnd = xml.IndexOf("</SceneObjectPart>", firstEnd + 60, StringComparison.Ordinal);
            return xml.Insert(secondEnd, "<PhysicsShapeType>" + childType + "</PhysicsShapeType>");
        }

        [Test]
        public void AnOpenSimArchivesPartLevelShapeTypeIsReadIntoTheShape()
        {
            Scene scene = SceneHelper.CreateFullScene(9000, 1000, 1000);
            try
            {
                SceneObjectGroup group = Linkset(scene, out SceneObjectPart child);

                SceneObjectGroup loaded = SceneObjectSerializer.FromOriginalXmlFormat(AsOpenSimWritesIt(group, "2", "1"));

                Assert.That(loaded, Is.Not.Null);
                Assert.That(loaded.RootPart.Shape.PreferredPhysicsShape, Is.EqualTo(PhysicsShapeType.ConvexHull), "the root prim's type");
                SceneObjectPart loadedChild = loaded.GetParts().First(p => p.Name == "child");
                Assert.That(loadedChild.Shape.PreferredPhysicsShape, Is.EqualTo(PhysicsShapeType.None), "a child prim's type");
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        [Test]
        public void AShapeTypeHalcyonWroteInsideTheShapeIsNotOverriddenAndANewArchiveWritesNoPartLevelElement()
        {
            Scene scene = SceneHelper.CreateFullScene(9000, 1000, 1000);
            try
            {
                SceneObjectGroup group = Linkset(scene, out SceneObjectPart child);
                child.Shape.PreferredPhysicsShape = PhysicsShapeType.None;

                string xml = SceneObjectSerializer.ToOriginalXmlFormat(group, false);
                Assert.That(xml, Does.Not.Contain("<PhysicsShapeType>"), "Halcyon's own archive keeps its form");
                SceneObjectGroup loaded = SceneObjectSerializer.FromOriginalXmlFormat(xml);

                Assert.That(loaded.GetParts().First(p => p.Name == "child").Shape.PreferredPhysicsShape, Is.EqualTo(PhysicsShapeType.None));
                Assert.That(loaded.RootPart.Shape.PreferredPhysicsShape, Is.EqualTo(PhysicsShapeType.Prim));
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        [Test]
        public void AnOutOfRangePartLevelShapeTypeIsIgnored()
        {
            Scene scene = SceneHelper.CreateFullScene(9000, 1000, 1000);
            try
            {
                SceneObjectGroup group = Linkset(scene, out SceneObjectPart child);

                SceneObjectGroup loaded = SceneObjectSerializer.FromOriginalXmlFormat(AsOpenSimWritesIt(group, "7", "-1"));

                Assert.That(loaded.RootPart.Shape.PreferredPhysicsShape, Is.EqualTo(PhysicsShapeType.Prim));
                Assert.That(loaded.GetParts().First(p => p.Name == "child").Shape.PreferredPhysicsShape, Is.EqualTo(PhysicsShapeType.Prim));
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        [TestCase("99999999999")]
        [TestCase("abc")]
        [TestCase("")]
        [TestCase("2.5")]
        [TestCase(" ")]
        [TestCase("1e2")]
        public void ANonIntegerPartLevelShapeTypeIsIgnoredAndTheObjectStillLoads(string odd)
        {
            // an archive with one odd element must not lose the object: the part is read by XmlSerializer, which throws out of a property that cannot take its text
            Scene scene = SceneHelper.CreateFullScene(9000, 1000, 1000);
            try
            {
                SceneObjectGroup group = Linkset(scene, out SceneObjectPart child);

                // the root's element is odd, the child's is fine
                SceneObjectGroup loaded = SceneObjectSerializer.FromOriginalXmlFormat(AsOpenSimWritesIt(group, odd, "1"));

                Assert.That(loaded, Is.Not.Null, "the object loads");
                Assert.That(loaded.GetParts().Count, Is.EqualTo(2));
                Assert.That(loaded.RootPart.Shape.PreferredPhysicsShape, Is.EqualTo(PhysicsShapeType.Prim), "the odd value is ignored");
                Assert.That(loaded.GetParts().First(p => p.Name == "child").Shape.PreferredPhysicsShape, Is.EqualTo(PhysicsShapeType.None), "the part with a good value still has it");
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }
    }
}
