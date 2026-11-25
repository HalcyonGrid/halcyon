using System;
using System.Globalization;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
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

        /// <summary>
        /// Decision 10 (ADR physics/0007): the block's density, friction and gravity multiplier are applied as the restitution is, to the selected prim alone. The kit starts at Second Life's home values
        /// (gravity 1, restitution 0.5, friction 0.6, density 1000).
        /// </summary>
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void APhysicsBlockForOnePrimSetsDensityFrictionAndGravityToo(int selected)
        {
            SceneObjectPart[] kit = Kit(true);
            kit[selected].UpdatePrimFlags(true, false, false, false, Block(PhysicsShapeType.Prim));
            WaitFor(() => Math.Abs(MaterialOf(kit[selected]).Density - 5000f) < 1e-3f, "the selected prim takes the density");
            Thread.Sleep(300);   // so that a wrong write to the others has landed

            for (int n = 0; n < 3; n++)
            {
                bool isSelected = n == selected;
                Assert.That(MaterialOf(kit[n]).Density, Is.EqualTo(isSelected ? 5000f : 1000f).Within(1e-3f), kit[n].Name + ": density");
                Assert.That(MaterialOf(kit[n]).StaticFriction, Is.EqualTo(isSelected ? 2.0f : 0.6f).Within(1e-4f), kit[n].Name + ": friction");
                Assert.That(MaterialOf(kit[n]).GravityMultiplier, Is.EqualTo(isSelected ? 3.0f : 1.0f).Within(1e-4f), kit[n].Name + ": gravity multiplier");
                Assert.That(MaterialOf(kit[n]).Restitution, Is.EqualTo(isSelected ? 0.9f : 0.5f).Within(1e-4f), kit[n].Name + ": restitution");
            }
        }

        private static ObjectFlagUpdatePacket.ExtraPhysicsBlock[] BlockOf(float density, float friction, float restitution, float gravity)
        {
            return new[]
            {
                new ObjectFlagUpdatePacket.ExtraPhysicsBlock
                {
                    PhysicsShapeType = (byte)PhysicsShapeType.ConvexHull, Density = density, Friction = friction, Restitution = restitution, GravityMultiplier = gravity,
                },
            };
        }

        /// <summary>The ranges of llSetPhysicsMaterial: a density outside 0.1 to 22587 refuses the whole material change (nothing of it applies), the shape type still does.</summary>
        [TestCase(30000f)]
        [TestCase(22587.5f)]
        [TestCase(0.05f)]
        [TestCase(-5f)]
        [TestCase(float.NaN)]
        public void ADensityOutsideTheRangeRefusesTheWholeMaterialChange(float density)
        {
            SceneObjectPart[] kit = Kit(true);
            kit[0].UpdatePrimFlags(true, false, false, false, BlockOf(density, 2.0f, 0.9f, 3.0f));

            WaitFor(() => kit[0].Shape.PreferredPhysicsShape == PhysicsShapeType.ConvexHull, "the shape type is still applied");
            Thread.Sleep(300);

            Assert.That(MaterialOf(kit[0]).Density, Is.EqualTo(1000f), "density");
            Assert.That(MaterialOf(kit[0]).StaticFriction, Is.EqualTo(0.6f).Within(1e-4f), "friction");
            Assert.That(MaterialOf(kit[0]).Restitution, Is.EqualTo(0.5f).Within(1e-4f), "restitution");
            Assert.That(MaterialOf(kit[0]).GravityMultiplier, Is.EqualTo(1f).Within(1e-4f), "gravity multiplier");
        }

        /// <summary>Friction and gravity are brought into llSetPhysicsMaterial's ranges (0 to 255, -1 to 28).</summary>
        [TestCase(300f, 255f, 50f, 28f)]
        [TestCase(-3f, 0f, -4f, -1f)]
        public void FrictionAndGravityAreBroughtIntoTheRangesOfLlSetPhysicsMaterial(float friction, float keptFriction, float gravity, float keptGravity)
        {
            SceneObjectPart[] kit = Kit(true);
            kit[0].UpdatePrimFlags(true, false, false, false, BlockOf(2000f, friction, 0.9f, gravity));

            WaitFor(() => Math.Abs(MaterialOf(kit[0]).Density - 2000f) < 1e-3f, "the density applies");

            Assert.That(MaterialOf(kit[0]).StaticFriction, Is.EqualTo(keptFriction).Within(1e-4f));
            Assert.That(MaterialOf(kit[0]).GravityMultiplier, Is.EqualTo(keptGravity).Within(1e-4f));
        }

        /// <summary>
        /// A viewer's edit tool sends the values it was shown (what the physics-data query answered) with every change of the shape type. A value equal to the prim's own is no change: a
        /// preset keeps its preset and its dynamic friction (the viewer shows the static one, and writing it back would set the dynamic one from it).
        /// </summary>
        [Test]
        public void ABlockOfTheCurrentValuesLeavesAPresetAlone()
        {
            SceneObjectPart[] kit = Kit(true);
            kit[0].PhysActor.SetMaterial(LibreMetaverse.Material.Wood, false);
            WaitFor(() => MaterialOf(kit[0]).MaterialPreset == (int)LibreMetaverse.Material.Wood, "the setup: a wood prim");
            Halcyon.Physics.Manager.IMaterial before = MaterialOf(kit[0]);
            float dynamicFriction = before.DynamicFriction;

            kit[0].UpdatePrimFlags(true, false, false, false, BlockOf(before.Density, before.StaticFriction, before.Restitution, before.GravityMultiplier));
            Thread.Sleep(300);

            Assert.That(MaterialOf(kit[0]).MaterialPreset, Is.EqualTo((int)LibreMetaverse.Material.Wood), "still the preset");
            Assert.That(MaterialOf(kit[0]).DynamicFriction, Is.EqualTo(dynamicFriction));
        }

        /// <summary>The viewer's physics-data query answers the prim's real gravity multiplier (it answered 1.0 whatever it was), with its density, friction and restitution.</summary>
        [Test]
        public void ThePhysicsDataQueryAnswersTheRealGravityMultiplier()
        {
            SceneObjectPart[] kit = Kit(true);
            kit[1].UpdatePrimFlags(true, false, false, false, Block(PhysicsShapeType.Prim));
            WaitFor(() => Math.Abs(MaterialOf(kit[1]).GravityMultiplier - 3f) < 1e-4f, "the setup");

            OSDMap data = Halcyon.Region.CoreModules.Capabilities.AssetCapsModule.PhysicsDataOf(kit[1]);

            Assert.That(data["GravityMultiplier"].AsReal(), Is.EqualTo(3.0).Within(1e-4));
            Assert.That(data["Density"].AsReal(), Is.EqualTo(5000.0).Within(1e-3));
            Assert.That(data["Friction"].AsReal(), Is.EqualTo(2.0).Within(1e-4));
            Assert.That(data["Restitution"].AsReal(), Is.EqualTo(0.9).Within(1e-4));
        }
    }
}
