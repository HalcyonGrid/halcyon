using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// The prim mesher's meshes are what a static prim collides with, so a mesh that is open or
    /// short of the prim's size is a hole in the prim's collision. These tests use the mesh as a
    /// closed surface: a closed mesh has every edge shared by two triangles that run it in
    /// opposite directions, and its volume is positive when it winds counter-clockwise from outside.
    /// </summary>
    [TestFixture]
    public class PrimMeshSolidityTests
    {
        [OneTimeSetUp]
        public void RegisterAssets()
        {
            ProviderRegistry.Instance.RegisterInterface<AssetStore>(Halcyon.Testing.SceneHelper.CreateLocalAssetStore());
        }

        /// <summary>
        /// Twists from a sixth of a turn either way up to a full 180 degrees, in steps that put the
        /// path's step count (and the rounding of the sum of its steps) everywhere.
        /// </summary>
        public static IEnumerable<float> Twists()
        {
            for (int i = -20; i <= 20; i++)
                if (i != 0) yield return i * 0.05f;
        }

        [TestCaseSource(nameof(Twists))]
        public void ATwistedBoxMeshReachesTheEndOfThePath(float twist)
        {
            PrimOracle mesh = PrimOracle.Of(PrimShapes.Box().Twist(twist).Sized(2f, 2f, 2f));

            Assert.That(mesh.Max.Z, Is.EqualTo(1f).Within(0.01f), "the top of the twisted box is at the top of the prim");
            Assert.That(mesh.Min.Z, Is.EqualTo(-1f).Within(0.01f));
            Assert.That(mesh.OpenEdges(), Is.EqualTo(0), "closed: the end caps are there");
            Assert.That(mesh.SignedVolume(), Is.GreaterThan(5.0), "outward-facing, and nearly as full as the plain box's 8 m^3");
        }

        [TestCaseSource(nameof(Twists))]
        public void ATwistedCylinderMeshReachesTheEndOfThePath(float twist)
        {
            PrimOracle mesh = PrimOracle.Of(PrimShapes.Cylinder().Twist(twist).Sized(2f, 2f, 2f));

            Assert.That(mesh.Max.Z, Is.EqualTo(1f).Within(0.01f));
            Assert.That(mesh.OpenEdges(), Is.EqualTo(0));
            Assert.That(mesh.SignedVolume(), Is.EqualTo(Math.PI * 2.0).Within(0.15), "a cylinder's volume is the same twisted or not");
        }

        [TestCase(0.5f, 0.5f)]
        [TestCase(-0.5f, 0.3f)]
        [TestCase(0.35f, -0.4f)]
        public void ATwistedAndTaperedOrHollowBoxIsClosedToo(float twist, float taper)
        {
            PrimOracle tapered = PrimOracle.Of(PrimShapes.Box().Twist(twist).Taper(taper).Sized(2f, 2f, 2f));
            PrimOracle hollow = PrimOracle.Of(PrimShapes.Box().Twist(twist).Hollow(0.5f).Sized(2f, 2f, 2f));
            PrimOracle cut = PrimOracle.Of(PrimShapes.Box().Twist(twist).Cut(0.1f, 0.9f).Sized(2f, 2f, 2f));

            foreach (PrimOracle mesh in new[] { tapered, hollow, cut })
            {
                Assert.That(mesh.OpenEdges(), Is.EqualTo(0));
                Assert.That(mesh.SignedVolume(), Is.GreaterThan(0.0));
            }

            Assert.That(tapered.Max.Z, Is.EqualTo(1f).Within(0.01f));
            Assert.That(hollow.Max.Z, Is.EqualTo(1f).Within(0.01f));
            Assert.That(cut.Max.Z, Is.EqualTo(0.8f).Within(0.01f), "a path cut to 90% ends there");
        }

        [TestCase(0.5f)]
        [TestCase(-0.5f)]
        [TestCase(1f)]
        public void ATwistedTorusIsClosed(float twist)
        {
            PrimOracle mesh = PrimOracle.Of(PrimShapes.Torus().Twist(twist).Sized(2f, 2f, 2f));

            Assert.That(mesh.OpenEdges(), Is.EqualTo(0));
            Assert.That(mesh.SignedVolume(), Is.GreaterThan(1.0));
        }
    }
}
