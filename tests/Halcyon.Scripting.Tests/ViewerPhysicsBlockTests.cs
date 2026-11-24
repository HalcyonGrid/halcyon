using System;
using System.Globalization;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The viewer's physics-shape edit sends a physics block per selected prim; the server applies it to that prim alone (brief 78): the shape type and the restitution, as the selection-based rule says.
    /// </summary>
    [TestFixture]
    public class ViewerPhysicsBlockTests : LslLinksetFixture
    {
        private static void WaitFor(Func<bool> condition, string what)
        {
            Assert.That(SpinWait.SpinUntil(condition, 5000), Is.True, what);
        }

        private static ObjectFlagUpdatePacket.ExtraPhysicsBlock[] Block(PhysicsShapeType type)
        {
            return new[]
            {
                new ObjectFlagUpdatePacket.ExtraPhysicsBlock
                {
                    PhysicsShapeType = (byte)type, Density = 5000f, Friction = 2.0f, Restitution = 0.9f, GravityMultiplier = 3.0f,
                },
            };
        }

        private static Halcyon.Physics.Manager.IMaterial MaterialOf(SceneObjectPart prim)
        {
            return prim.PhysActor.GetMaterial();
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void APhysicsBlockForOnePrimChangesThatPrimsRestitutionAlone(int selected)
        {
            SceneObjectPart[] kit = Kit(true);
            kit[selected].UpdatePrimFlags(true, false, false, false, Block(PhysicsShapeType.ConvexHull));

            WaitFor(() => Math.Abs(MaterialOf(kit[selected]).Restitution - 0.9f) < 1e-4f, "the selected prim takes the restitution");
            Thread.Sleep(300);   // so that a wrong write to the others has landed

            for (int n = 0; n < 3; n++)
            {
                Assert.That(MaterialOf(kit[n]).Restitution, Is.EqualTo(n == selected ? 0.9f : 0.5f).Within(1e-4f), kit[n].Name + ": restitution");
                Assert.That(kit[n].Shape.PreferredPhysicsShape, Is.EqualTo(n == selected ? PhysicsShapeType.ConvexHull : PhysicsShapeType.Prim), kit[n].Name + ": shape type");
            }
        }

        /// <summary>Pin: the block's friction, density and gravity multiplier have never been applied by the server (only the restitution is), and still are not.</summary>
        [Test]
        public void TheBlocksFrictionDensityAndGravityAreNotApplied()
        {
            SceneObjectPart[] kit = Kit(true);
            kit[1].UpdatePrimFlags(true, false, false, false, Block(PhysicsShapeType.Prim));
            WaitFor(() => Math.Abs(MaterialOf(kit[1]).Restitution - 0.9f) < 1e-4f, "the restitution lands");
            Thread.Sleep(300);

            foreach (SceneObjectPart prim in kit)
            {
                Assert.That(MaterialOf(prim).StaticFriction, Is.EqualTo(0.6f).Within(1e-4f), prim.Name + ": friction");
                Assert.That(MaterialOf(prim).Density, Is.EqualTo(1000f).Within(1e-3f), prim.Name + ": density");
                Assert.That(MaterialOf(prim).GravityMultiplier, Is.EqualTo(1.0f).Within(1e-4f), prim.Name + ": gravity multiplier");
            }
        }
    }
}
