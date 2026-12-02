/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    [TestFixture]
    public class PhysUtilTests
    {
        [Test]
        public void VectorsRoundTripThroughTheEngineType()
        {
            Vector3 v = new Vector3(1.5f, -2.25f, 300f);

            System.Numerics.Vector3 jolt = PhysUtil.OmvVectorToJolt(v);
            Assert.That(jolt, Is.EqualTo(new System.Numerics.Vector3(1.5f, -2.25f, 300f)));
            Assert.That(PhysUtil.JoltVectorToOmv(jolt), Is.EqualTo(v));
        }

        [Test]
        public void RotationsKeepComponentOrder()
        {
            // LibreMetaverse and System.Numerics both store X, Y, Z, W; a swap would turn every
            // prim the wrong way.
            Quaternion q = Quaternion.Normalize(new Quaternion(0.1f, 0.2f, 0.3f, 0.9f));

            System.Numerics.Quaternion jolt = PhysUtil.OmvRotationToJolt(q);
            Assert.That(jolt.X, Is.EqualTo(q.X));
            Assert.That(jolt.Y, Is.EqualTo(q.Y));
            Assert.That(jolt.Z, Is.EqualTo(q.Z));
            Assert.That(jolt.W, Is.EqualTo(q.W));
            Assert.That(PhysUtil.JoltRotationToOmv(jolt), Is.EqualTo(q));
        }

        [Test]
        public void RotationsMeanTheSameInBothLibraries()
        {
            Quaternion q = Quaternion.CreateFromAxisAngle(new Vector3(0f, 0f, 1f), (float)Math.PI / 2f);

            Vector3 omv = new Vector3(1f, 0f, 0f) * q;
            System.Numerics.Vector3 jolt = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, PhysUtil.OmvRotationToJolt(q));

            Assert.That(omv.Y, Is.EqualTo(1f).Within(1e-5f), "a quarter turn about Z takes east to north");
            Assert.That(jolt.X, Is.EqualTo(omv.X).Within(1e-5f));
            Assert.That(jolt.Y, Is.EqualTo(omv.Y).Within(1e-5f));
            Assert.That(jolt.Z, Is.EqualTo(omv.Z).Within(1e-5f));
        }

        [Test]
        public void NonFiniteComponentsNeverReachTheEngine()
        {
            System.Numerics.Vector3 v = PhysUtil.OmvVectorToJolt(new Vector3(float.NaN, 2f, float.PositiveInfinity));
            Assert.That(v, Is.EqualTo(new System.Numerics.Vector3(0f, 2f, 0f)));

            System.Numerics.Quaternion q = PhysUtil.OmvRotationToJolt(new Quaternion(0f, float.NaN, 0f, 1f));
            Assert.That(q, Is.EqualTo(System.Numerics.Quaternion.Identity));
        }

        [Test]
        public void FloatArrayBecomesVectors()
        {
            System.Numerics.Vector3[] v = PhysUtil.FloatArrayToVectorArray(new float[] { 1, 2, 3, 4, 5, 6 });

            Assert.That(v, Is.EqualTo(new[] { new System.Numerics.Vector3(1, 2, 3), new System.Numerics.Vector3(4, 5, 6) }));
            Assert.Throws<InvalidOperationException>(() => PhysUtil.FloatArrayToVectorArray(new float[] { 1, 2 }));
        }

        [Test]
        public void EulerRoundTripsInXAndYAndZ()
        {
            Vector3 euler = new Vector3(0.3f, -0.4f, 1.2f);

            Vector3 back = PhysUtil.Rot2Euler(PhysUtil.Euler2Rot(euler));

            Assert.That(back.X, Is.EqualTo(euler.X).Within(1e-4f));
            Assert.That(back.Y, Is.EqualTo(euler.Y).Within(1e-4f));
            Assert.That(back.Z, Is.EqualTo(euler.Z).Within(1e-4f), "Z is right with X and Y set, too (it was 0.985 here)");
        }

        private static double Wrap(double angle)
        {
            while (angle > Math.PI) angle -= 2 * Math.PI;
            while (angle <= -Math.PI) angle += 2 * Math.PI;
            return angle;
        }

        /// <summary>The angle, in radians, of the rotation that takes one rotation to the other.</summary>
        private static double AngleApart(Quaternion a, Quaternion b)
        {
            double dot = Math.Abs((double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z + (double)a.W * b.W);
            double na = Math.Sqrt((double)a.X * a.X + (double)a.Y * a.Y + (double)a.Z * a.Z + (double)a.W * a.W);
            double nb = Math.Sqrt((double)b.X * b.X + (double)b.Y * b.Y + (double)b.Z * b.Z + (double)b.W * b.W);
            double c = Math.Min(1.0, dot / (na * nb));

            // 2 acos(c) loses everything near 0: use the sine of the half angle instead.
            return 2.0 * Math.Atan2(Math.Sqrt(Math.Max(0.0, 1.0 - c * c)), c);
        }

        private static Quaternion RandomRotation(Random random)
        {
            // Uniform on the sphere of unit quaternions.
            double u1 = random.NextDouble(), u2 = random.NextDouble() * 2 * Math.PI, u3 = random.NextDouble() * 2 * Math.PI;
            double a = Math.Sqrt(1 - u1), b = Math.Sqrt(u1);
            return new Quaternion((float)(a * Math.Sin(u2)), (float)(a * Math.Cos(u2)), (float)(b * Math.Sin(u3)), (float)(b * Math.Cos(u3)));
        }

        [Test]
        public void Euler2RotOfRot2EulerIsTheSameRotation([Values(1, 2, 3)] int seed)
        {
            Random random = new Random(seed);

            double worst = 0;
            for (int i = 0; i < 4000; i++)
            {
                Quaternion q = RandomRotation(random);
                Quaternion back = PhysUtil.Euler2Rot(PhysUtil.Rot2Euler(q));

                worst = Math.Max(worst, AngleApart(q, back));
            }

            Assert.That(worst, Is.LessThan(2e-3), "worst angle between a rotation and its Euler angles' rotation (rad)");
        }

        [Test]
        public void Euler2RotOfRot2EulerIsTheSameRotationNearGimbalLock()
        {
            Random random = new Random(7);
            double[] gaps = { 0, 1e-7, 1e-6, 1e-5, 1e-4, 1e-3, 1e-2, 0.1 };

            foreach (double gap in gaps)
            {
                foreach (double sign in new[] { 1.0, -1.0 })
                {
                    for (int i = 0; i < 100; i++)
                    {
                        Vector3 euler = new Vector3(
                            (float)((random.NextDouble() * 2 - 1) * Math.PI),
                            (float)(sign * (Math.PI / 2 - gap)),
                            (float)((random.NextDouble() * 2 - 1) * Math.PI));
                        Quaternion q = PhysUtil.Euler2Rot(euler);
                        Quaternion back = PhysUtil.Euler2Rot(PhysUtil.Rot2Euler(q));

                        // llRot2Euler, which this follows, forces X to 0 within 1.4e-3 of the pole (|sin Y| over
                        // 0.999999), which costs up to about twice the distance from the pole in the rotation; and
                        // beyond that float quaternions cannot say how far a hair's breadth off the pole they are.
                        double allowed = gap < 1.5e-3
                            ? 2.0 * gap + 2e-6
                            : Math.Max(2e-4, 4e-7 / Math.Sin(gap));
                        Assert.That(AngleApart(q, back), Is.LessThan(allowed), "Y " + euler.Y + ": " + euler.X + " and " + euler.Z);
                    }
                }
            }
        }

        [Test]
        public void Rot2EulerIsTheAnglesOfEuler2RotAwayFromGimbalLock()
        {
            Random random = new Random(11);

            for (int i = 0; i < 4000; i++)
            {
                Vector3 euler = new Vector3(
                    (float)((random.NextDouble() * 2 - 1) * (Math.PI - 1e-3)),
                    (float)((random.NextDouble() * 2 - 1) * (Math.PI / 2 - 0.02)),
                    (float)((random.NextDouble() * 2 - 1) * (Math.PI - 1e-3)));

                Vector3 back = PhysUtil.Rot2Euler(PhysUtil.Euler2Rot(euler));

                Assert.That(Wrap(back.X - euler.X), Is.EqualTo(0).Within(3e-4), "X of " + euler);
                Assert.That(back.Y, Is.EqualTo(euler.Y).Within(3e-4), "Y of " + euler);
                Assert.That(Wrap(back.Z - euler.Z), Is.EqualTo(0).Within(3e-4), "Z of " + euler);
            }
        }

        [Test]
        public void Rot2EulerAgreesWithAnIndependentExtractionFromTheRotationMatrix()
        {
            // The matrix of a rotation, built by turning the three axes: column j is axis j turned. Euler2Rot
            // composes its three turns so that R = Rx(x) Ry(y) Rz(z) (turn about Z first), whose entries give
            // the angles directly: R02 = sin y, R12 = -sin x cos y, R22 = cos x cos y, R01 = -cos y sin z,
            // R00 = cos y cos z.
            Random random = new Random(13);

            for (int i = 0; i < 4000; i++)
            {
                Quaternion q = RandomRotation(random);
                Vector3 c0 = new Vector3(1f, 0f, 0f) * q, c1 = new Vector3(0f, 1f, 0f) * q, c2 = new Vector3(0f, 0f, 1f) * q;
                double r02 = c2.X, r12 = c2.Y, r22 = c2.Z, r01 = c1.X, r00 = c0.X;
                if (Math.Abs(r02) > 0.9999) continue;

                Vector3 euler = PhysUtil.Rot2Euler(q);

                Assert.That(euler.Y, Is.EqualTo(Math.Asin(r02)).Within(3e-4), "Y of " + q);
                Assert.That(Wrap(euler.X - Math.Atan2(-r12, r22)), Is.EqualTo(0).Within(3e-4), "X of " + q);
                Assert.That(Wrap(euler.Z - Math.Atan2(-r01, r00)), Is.EqualTo(0).Within(3e-4), "Z of " + q);
            }
        }

        [Test]
        public void Euler2RotTurnsAboutZFirstThenYThenX()
        {
            // The convention the angles are in, pinned by one turn of each: a quarter about Z, then a quarter about Y.
            Quaternion q = PhysUtil.Euler2Rot(new Vector3(0f, (float)(Math.PI / 2), (float)(Math.PI / 2)));
            Vector3 xAxis = new Vector3(1f, 0f, 0f) * q;

            // X turned a quarter about Z is Y; turned a quarter about Y (Y is unmoved by it) stays Y.
            Assert.That(xAxis.X, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(xAxis.Y, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(xAxis.Z, Is.EqualTo(0f).Within(1e-5f));
        }

        [Test]
        public void EulerRoundTripsAboutZAlone()
        {
            Vector3 euler = new Vector3(0f, 0f, 1.2f);

            Vector3 back = PhysUtil.Rot2Euler(PhysUtil.Euler2Rot(euler));

            Assert.That(back.Z, Is.EqualTo(euler.Z).Within(1e-4f));
        }

        [Test]
        public void AxisAngleRoundTrips()
        {
            Vector3 axis = Vector3.Normalize(new Vector3(1f, 2f, 3f));
            Quaternion q = PhysUtil.AxisAngle2Rot(axis, 1.1f);

            Assert.That(PhysUtil.Rot2Angle(q), Is.EqualTo(1.1f).Within(1e-4f));
            Vector3 back = PhysUtil.Rot2Axis(q);
            Assert.That(Vector3.Distance(back, axis), Is.LessThan(1e-4f));
        }

        [Test]
        public void AngleBetweenAndRotBetween()
        {
            Quaternion quarter = Quaternion.CreateFromAxisAngle(new Vector3(0f, 0f, 1f), (float)Math.PI / 2f);
            Assert.That(PhysUtil.AngleBetween(Quaternion.Identity, quarter), Is.EqualTo((float)Math.PI / 2f).Within(1e-3f));

            Quaternion between = PhysUtil.RotBetween(new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f));
            Vector3 turned = new Vector3(1f, 0f, 0f) * between;
            Assert.That(turned.Y, Is.EqualTo(1f).Within(1e-5f));

            Assert.That(PhysUtil.RotBetween(new Vector3(1f, 0f, 0f), new Vector3(1f, 0f, 0f)), Is.EqualTo(Quaternion.Identity));
        }

        [Test]
        public void ASanePositionIsFiniteAndInsideTheLimit()
        {
            float limit = PhysUtil.MaxPlacementCoordinate;
            Assert.That(PhysUtil.IsSanePosition(new Vector3(128f, 128f, 25f)), Is.True);
            Assert.That(PhysUtil.IsSanePosition(new Vector3(-limit, limit, 0f)), Is.True, "the limit itself");
            Assert.That(PhysUtil.IsSanePosition(new Vector3(limit + 1f, 0f, 0f)), Is.False);
            Assert.That(PhysUtil.IsSanePosition(new Vector3(0f, 0f, -limit - 1f)), Is.False);
            Assert.That(PhysUtil.IsSanePosition(new Vector3(float.NaN, 0f, 0f)), Is.False);
            Assert.That(PhysUtil.IsSanePosition(new Vector3(0f, float.NegativeInfinity, 0f)), Is.False);
            Assert.That(PhysUtil.IsSanePosition(new Vector3(0f, 0f, 1e30f)), Is.False);
        }

        [Test]
        public void ARotationIsNormalisedAndOneOfNoLengthIsTheIdentity()
        {
            Quaternion result;
            Assert.That(PhysUtil.TryNormalise(new Quaternion(0f, 0f, 3f, 4f), out result), Is.True);
            Assert.That(result.Z, Is.EqualTo(0.6f).Within(1e-6f));
            Assert.That(result.W, Is.EqualTo(0.8f).Within(1e-6f));

            Assert.That(PhysUtil.TryNormalise(new Quaternion(0f, 0f, 0f, 0f), out result), Is.True);
            Assert.That(result, Is.EqualTo(Quaternion.Identity));

            Assert.That(PhysUtil.TryNormalise(new Quaternion(1e-9f, 0f, 0f, 0f), out result), Is.True);
            Assert.That(result, Is.EqualTo(Quaternion.Identity), "no direction left to keep");

            Assert.That(PhysUtil.TryNormalise(new Quaternion(3e38f, 0f, 3e38f, 0f), out result), Is.True, "the squares overflow a float");
            Assert.That(result.X, Is.EqualTo((float)Math.Sqrt(0.5)).Within(1e-5f));

            Assert.That(PhysUtil.TryNormalise(new Quaternion(float.NaN, 0f, 0f, 1f), out result), Is.False);
            Assert.That(PhysUtil.TryNormalise(new Quaternion(0f, 0f, float.PositiveInfinity, 1f), out result), Is.False);
        }
    }
}
