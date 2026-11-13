/*
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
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
using InWorldz.Testing;
using LibreMetaverse;
using Nini.Config;
using Nini.Ini;
using NUnit.Framework;
using OpenSim.Region.Framework.Scenes;

namespace InWorldz.Phlox.Engine.Tests
{
    /// <summary>
    /// Tests for the LSL API implementation
    /// </summary>
    [TestFixture]
    public class LSL_ApiTest
    {
        private const double ANGLE_ACCURACY_IN_RADIANS = 1E-6;
        private LSLSystemAPI m_lslApi;
        private Scene m_world;

        [SetUp]
        public void SetUp()
        {
            var configSource = new IniConfigSource(new IniDocument());
            configSource.AddConfig("InWorldz.Phlox");
            m_world = SceneHelper.CreateScene(9000, 1000, 1000);
            var engine = new MockScriptEngine(m_world, configSource);
            m_lslApi = new LSLSystemAPI(engine, null, 0, UUID.Zero);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_world);
        }

        [Test]
        public void TestllAngleBetween()
        {
            TestllAngleBetween(new Vector3(1, 0, 0), 0);
            TestllAngleBetween(new Vector3(1, 0, 0), 90);
            TestllAngleBetween(new Vector3(1, 0, 0), 180);

            TestllAngleBetween(new Vector3(0, 1, 0), 0);
            TestllAngleBetween(new Vector3(0, 1, 0), 90);
            TestllAngleBetween(new Vector3(0, 1, 0), 180);

            TestllAngleBetween(new Vector3(0, 0, 1), 0);
            TestllAngleBetween(new Vector3(0, 0, 1), 90);
            TestllAngleBetween(new Vector3(0, 0, 1), 180);

            TestllAngleBetween(new Vector3(1, 1, 1), 0);
            TestllAngleBetween(new Vector3(1, 1, 1), 90);
            TestllAngleBetween(new Vector3(1, 1, 1), 180);
        }

        private void TestllAngleBetween(Vector3 axis,float originalAngle)
        {
            Quaternion rotation1 = Quaternion.CreateFromAxisAngle(axis, 0);
            Quaternion rotation2 = Quaternion.CreateFromAxisAngle(axis, ToRadians(originalAngle));

            double deducedAngle = m_lslApi.llAngleBetween(rotation2, rotation1);

            Assert.Greater(deducedAngle, ToRadians(originalAngle) - ANGLE_ACCURACY_IN_RADIANS);
            Assert.Less(deducedAngle, ToRadians(originalAngle) + ANGLE_ACCURACY_IN_RADIANS);
        }

        private float ToRadians(double degrees)
        {
            return (float)(Math.PI * degrees / 180);
        }
    }
}
