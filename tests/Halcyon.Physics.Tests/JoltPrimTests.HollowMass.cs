using System;
using Halcyon.Framework;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79a stage 2: the mass of a hollow prim is its hollowed volume times its density (ADR physics/0007, reading j), also where the collision shape is one solid hull
    /// (a box or cylinder hollowed to 0.94 or more, ADR physics/0006: its mass was a solid's).
    /// </summary>
    public partial class JoltPrimTests
    {
        private static PrimitiveBaseShape HollowedBox(float hollow)
        {
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
            pbs.Hollow(hollow);
            return pbs;
        }

        /// <summary>A 0.5 m wooden box (600 kg/m^3, 75 kg solid): hollowed to h it weighs 75 (1 - h^2) kg, 7.3 kg at 0.95 where its hull weighed 75.</summary>
        [TestCase(0.5f, 56.25f)]
        [TestCase(0.9f, 14.25f)]
        [TestCase(0.95f, 7.3125f)]
        public void AHollowPrimsMassIsItsHollowedVolumeTimesItsDensity(float hollow, float expectedKilograms)
        {
            JoltPrim box = AddShapedPrim(HollowedBox(hollow), UnitsStart, new Vector3(0.5f, 0.5f, 0.5f), true);
            WaitFor(box);
            Seconds(0.2f);

            Assert.That(box.Mass, Is.EqualTo(expectedKilograms).Within(expectedKilograms * 0.04f), "hollow " + hollow);
            Assert.That(box.OwnMass, Is.EqualTo(box.Mass).Within(box.Mass * 0.001f));
        }

        [Test]
        public void ACylinderHollowedTo0Point95WeighsItsWallsAlone()
        {
            PrimitiveBaseShape pbs = ShapeNamed("cylinder");
            pbs.Hollow(0.95f);
            JoltPrim cylinder = AddShapedPrim(pbs, UnitsStart, new Vector3(0.5f, 0.5f, 0.5f), true);
            WaitFor(cylinder);
            Seconds(0.2f);

            float solid = (float)Math.PI / 4f * 0.125f * 600f;   // a 24-gon is 1.1% under
            float expected = solid * (1f - 0.95f * 0.95f);
            Assert.That(cylinder.Mass, Is.EqualTo(expected).Within(expected * 0.04f));
        }

        /// <summary>A hollow part of a linkset adds its hollowed volume, not its hull's.</summary>
        [Test]
        public void AHollowPartOfALinksetAddsItsHollowedVolume()
        {
            JoltPrim root = AddBox(UnitsStart, new Vector3(0.5f, 0.5f, 0.5f), JoltScene.AddPrimShapeFlags.Physical);
            JoltPrim child = AddShapedPrim(HollowedBox(0.95f), UnitsStart + new Vector3(1f, 0f, 0f), new Vector3(0.5f, 0.5f, 0.5f), true);

            child.LinkToNewParent(root, new Vector3(1f, 0f, 0f), Quaternion.Identity);
            WaitForLink(root, child);
            Seconds(0.2f);

            Assert.That(root.Mass, Is.EqualTo(75f + 7.3125f).Within(82.3f * 0.04f));
            Assert.That(child.OwnMass, Is.EqualTo(7.3125f).Within(7.3125f * 0.04f));
        }

        /// <summary>
        /// The inertia of a hollow prim is that of its walls, not of its hull: a hollow ball spins up as a shell does. A ball of radius R hollowed to h (a spherical cavity of radius h R) has
        /// I = 2/5 m R^2 (1 - h^5) / (1 - h^3), which is 2/3 m R^2 as h goes to 1 (a thin shell): the (1 + I / (m R^2)) of its rolling is 5/3 and not the 7/5 of a solid ball.
        /// </summary>
        [TestCase(0.5f)]
        [TestCase(0.9f)]
        public void AHollowBallHasTheInertiaOfAShell(float hollow)
        {
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateSphere();
            pbs.Hollow(hollow);
            JoltPrim ball = AddShapedPrim(pbs, UnitsStart, new Vector3(0.5f, 0.5f, 0.5f), true);
            WaitFor(ball);
            Seconds(0.2f);

            float radius = 0.25f;
            float h3 = hollow * hollow * hollow, h5 = h3 * hollow * hollow;
            float expectedMass = 600f * (4f / 3f) * (float)Math.PI * radius * radius * radius * (1f - h3);
            float expectedInertia = 0.4f * expectedMass * radius * radius * (1f - h5) / (1f - h3);

            Assert.That(ball.Mass, Is.EqualTo(expectedMass).Within(expectedMass * 0.06f), "its walls' mass");
            Vector3 tensor = ball.MassSpaceInertiaTensor;
            float mean = (tensor.X + tensor.Y + tensor.Z) / 3f;
            Assert.That(mean, Is.EqualTo(expectedInertia).Within(expectedInertia * 0.08f), "the inertia of a shell of that thickness");
            Assert.That(mean / (ball.Mass * radius * radius), Is.GreaterThan(0.41f), "more than a solid ball's 2/5");
        }

        /// <summary>A solid prim and a hollow one that is decomposed into several hulls are not changed in kind: the solid weighs its volume, a hollow one its hollowed volume.</summary>
        [Test]
        public void ASolidPrimStillWeighsItsVolume()
        {
            JoltPrim box = AddShapedPrim(PrimitiveBaseShape.CreateBox(), UnitsStart, new Vector3(0.5f, 0.5f, 0.5f), true);
            Seconds(0.2f);

            Assert.That(box.Mass, Is.EqualTo(75f).Within(0.1f));
        }
    }
}
