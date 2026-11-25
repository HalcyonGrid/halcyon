using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>The three-box linkset of Second Life's linkset check (briefs 75 and 77), shared by the tests that read or set a physics value of one prim of a linkset from a script.</summary>
    public abstract class LslLinksetFixture : LslGapFixture
    {
        /// <summary>The kit's prims: a root and two children at the offsets the probe read (Second Life's three-cube kit of 0.5 m boxes).</summary>
        private static readonly Vector3[] ChildOffsets = { new Vector3(0f, 0f, 1.296f), new Vector3(-0.676f, 0f, 1.296f) };

        private static readonly Vector3 Start = new Vector3(100f, 100f, 40f);

        private static readonly Vector3 CubeSize = new Vector3(0.5f, 0.5f, 0.5f);

        /// <summary>The three prims of the kit, root first. A physical object is made physical before it is put in the world, as one stored physical is loaded, and its children are added after.</summary>
        protected SceneObjectPart[] Kit(bool physical)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = CubeSize;
            World.m_physicalPrim = true;   // the test scene is made with physical prims off
            SceneObjectPart root = new SceneObjectPart(Owner, shape, Start, Quaternion.Identity, Vector3.Zero, false);
            root.Name = "Root";
            root.OwnerID = Owner;
            SceneObjectGroup group = new SceneObjectGroup(root);
            if (physical) root.AddFlag(PrimFlags.Physics);
            World.AddNewSceneObject(group, false);

            List<SceneObjectPart> parts = new List<SceneObjectPart> { root };
            foreach (Vector3 offset in ChildOffsets)
            {
                PrimitiveBaseShape childShape = PrimitiveBaseShape.CreateBox();
                childShape.Scale = CubeSize;
                SceneObjectPart child = new SceneObjectPart(Owner, childShape, Start + offset, Quaternion.Identity, Vector3.Zero, false);
                child.Name = "Child" + parts.Count;
                child.OwnerID = Owner;
                SceneObjectGroup childGroup = new SceneObjectGroup(child);
                World.AddNewSceneObject(childGroup, false);
                group.LinkOtherGroupPrimsToThisGroup(childGroup);   // as a viewer's Link does: the child's body joins the root's
                parts.Add(child);
            }

            if (physical)
            {
                Assert.That(root.PhysActor, Is.Not.Null, "the setup: the object has a physics body");
                Assert.That(root.PhysActor.IsPhysical, Is.True, "the setup: and it is physical");
            }

            foreach (SceneObjectPart part in parts) GiveSecondLifeHomeMaterial(part);

            return parts.ToArray();
        }
    }
}
