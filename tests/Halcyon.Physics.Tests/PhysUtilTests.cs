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
        public void EulerRoundTripsInXAndY()
        {
            Vector3 euler = new Vector3(0.3f, -0.4f, 1.2f);

            Vector3 back = PhysUtil.Rot2Euler(PhysUtil.Euler2Rot(euler));

            Assert.That(back.X, Is.EqualTo(euler.X).Within(1e-4f));
            Assert.That(back.Y, Is.EqualTo(euler.Y).Within(1e-4f));

            // Not Z. Rot2Euler writes "X * ((r * qx) * qy)" where llRot2Euler writes
            // "X * r * qx * qy", and in LibreMetaverse those differ, so the plugin's Z angle is
            // not llRot2Euler's whenever X or Y is non-zero (here 0.985 instead of 1.2). It has
            // been so since the 2015 import and the vehicle code (its only user) was tuned with
            // it, so the port keeps it; see STATUS.md, brief 01.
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
    }
}
