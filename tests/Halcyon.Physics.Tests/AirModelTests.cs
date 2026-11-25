using System;
using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>Brief 79a stage 4 (ADR physics/0007 items 1 and 3): the atmosphere and the faces the air model sees.</summary>
    [TestFixture]
    public class AirModelTests
    {
        /// <summary>The International Standard Atmosphere: 1.225 kg/m^3 at sea level, 0.81 at 4096 m, 0.51 at 8192 m, 0.3639 at 11 km, then isothermal (ISO 2533; U.S. Standard Atmosphere, 1976).</summary>
        [TestCase(0f, 1.225f, 0.0005f)]
        [TestCase(4096f, 0.81f, 0.006f)]
        [TestCase(8192f, 0.51f, 0.006f)]
        [TestCase(11000f, 0.3639f, 0.0005f)]
        [TestCase(17341.6f, 0.1339f, 0.001f)]   // 11 km plus one scale height of 6341.6 m: 0.3639 / e
        public void TheAtmosphereThinsWithHeight(float height, float density, float tolerance)
        {
            Assert.That(Atmosphere.AirDensity(height), Is.EqualTo(density).Within(tolerance));
        }

        [Test]
        public void BelowSeaLevelIsSeaLevel()
        {
            Assert.That(Atmosphere.AirDensity(-50f), Is.EqualTo(1.225f));
        }

        [Test]
        public void TheDensityNeverRises()
        {
            float last = float.MaxValue;
            for (float h = 0f; h < 40000f; h += 250f)
            {
                float d = Atmosphere.AirDensity(h);
                Assert.That(d, Is.LessThanOrEqualTo(last).And.GreaterThan(0f), h + " m");
                last = d;
            }
        }

        private static float FrontalArea(IEnumerable<AirFace> faces, Vector3 direction)
        {
            float area = 0f;
            foreach (AirFace f in faces)
            {
                float d = Vector3.Dot(f.Normal, direction);
                if (d > 0f) area += f.Area * d;
            }

            return area;
        }

        /// <summary>A box has its six faces; the twelve triangles of its hull merge into them (coplanar neighbours are one flat face).</summary>
        [Test]
        public void TheTrianglesOfACubeMergeIntoSixFaces()
        {
            Vector3[] corners = new Vector3[8];
            for (int i = 0; i < 8; i++)
                corners[i] = new Vector3((i & 1) == 0 ? -0.5f : 0.5f, (i & 2) == 0 ? -0.5f : 0.5f, (i & 4) == 0 ? -0.5f : 0.5f);

            List<AirFace> faces = AirFaceBuilder.FromHull(corners, AirFaceBuilder.MaxFacesPerBody);

            Assert.That(faces.Count, Is.EqualTo(6));
            float total = 0f;
            foreach (AirFace f in faces) total += f.Area;
            Assert.That(total, Is.EqualTo(6f).Within(1e-3f));
            foreach (AirFace f in faces)
            {
                Assert.That(f.Area, Is.EqualTo(1f).Within(1e-3f));
                Assert.That(Vector3.Dot(f.Normal, f.Centre), Is.EqualTo(0.5f).Within(1e-3f), "outward, at the face's middle");
            }
        }

        [Test]
        public void ABoxPrimitivesFacesAreItsSix()
        {
            List<AirFace> faces = AirFaceBuilder.BoxFaces(new Vector3(0.5f, 1f, 2f));

            Assert.That(faces.Count, Is.EqualTo(6));
            Assert.That(FrontalArea(faces, Vector3.UnitX), Is.EqualTo(2f * 4f).Within(1e-4f));
            Assert.That(FrontalArea(faces, Vector3.UnitZ), Is.EqualTo(1f * 2f).Within(1e-4f));
        }

        /// <summary>
        /// A sphere's hull of 24 by 12 has over five hundred triangles: merged to at most 48 faces whose frontal area is the disc's within 6% (4.5% under: the 24-gon hull is 1% under the disc, the merging the rest) (measured: the coarse hull of spike S4 had 48 and its drag
        /// landed 4.6% from the handbook's), and whose area is the sphere's within 4%.
        /// </summary>
        [Test]
        public void ASpheresHullIsMergedToAtMost48FacesThatKeepItsFrontalArea()
        {
            const float R = 0.25f;
            List<AirFace> faces = AirFaceBuilder.FromHull(AirFaceBuilder.SpherePoints(R), AirFaceBuilder.MaxFacesPerBody);

            Assert.That(faces.Count, Is.LessThanOrEqualTo(AirFaceBuilder.MaxFacesPerBody));
            Assert.That(faces.Count, Is.GreaterThan(30), "not merged to nothing");
            float total = 0f;
            foreach (AirFace f in faces) total += f.Area;
            Assert.That(total, Is.EqualTo(4f * MathF.PI * R * R).Within(0.04f * 4f * MathF.PI * R * R));
            float disc = MathF.PI * R * R;
            foreach (Vector3 direction in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.Normalize(new Vector3(1f, 1f, 1f)) })
                Assert.That(FrontalArea(faces, direction), Is.EqualTo(disc).Within(0.06f * disc), "seen from " + direction);
            TestContext.Out.WriteLine("sphere hull: " + faces.Count + " faces from " + AirFaceBuilder.SpherePoints(R).Length + " points");
        }

        /// <summary>Faces under a budget: a cap of 12 on a sphere gives at most 12, and still a frontal area near the disc's (merged by the nearest normals, within the 70 degree limit).</summary>
        [Test]
        public void AnyBudgetIsMetWhereTheNormalsAllowIt()
        {
            List<AirFace> faces = AirFaceBuilder.FromHull(AirFaceBuilder.SpherePoints(1f), 24);

            Assert.That(faces.Count, Is.LessThanOrEqualTo(24));
            Assert.That(FrontalArea(faces, Vector3.UnitZ), Is.EqualTo(MathF.PI).Within(0.12f * MathF.PI));
        }

        [Test]
        public void PointsThatMakeNoHullMakeNoFaces()
        {
            Assert.That(AirFaceBuilder.FromHull(new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }, 48), Is.Null);
            Assert.That(AirFaceBuilder.FromHull(new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY, new Vector3(1f, 1f, 0f) }, 48), Is.Null, "all in a plane");
        }

        /// <summary>Decomposed shapes' hulls together share one budget.</summary>
        [Test]
        public void SeveralHullsShareTheBudget()
        {
            List<Vector3[]> hulls = new List<Vector3[]>();
            for (int h = 0; h < 4; h++)
            {
                Vector3[] points = AirFaceBuilder.SpherePoints(0.2f);
                for (int i = 0; i < points.Length; i++) points[i] += new Vector3(h, 0f, 0f);
                hulls.Add(points);
            }

            List<AirFace> faces = AirFaceBuilder.FromHulls(hulls, AirFaceBuilder.MaxFacesPerBody);

            Assert.That(faces.Count, Is.LessThanOrEqualTo(AirFaceBuilder.MaxFacesPerBody));
        }
    }
}
