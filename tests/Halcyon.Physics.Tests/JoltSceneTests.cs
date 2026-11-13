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
using System.Collections.Generic;
using LibreMetaverse;
using Nini.Config;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.Physics.Manager;
using OpenSim.Region.Physics.Meshing;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// The Jolt scene through the abstract API the simulator uses.
    /// </summary>
    [TestFixture]
    public class JoltSceneTests
    {
        private const int RegionSize = 256;

        private PhysicsScene m_scene;

        private static float Height(float x, float y)
        {
            return 21f + 0.01f * x + 0.03f * y;
        }

        [OneTimeSetUp]
        public void RegisterAssets()
        {
            ProviderRegistry.Instance.RegisterInterface<AssetStore>(InWorldz.Testing.SceneHelper.CreateLocalAssetStore());
        }

        [SetUp]
        public void CreateScene()
        {
            PhysicsPlugin plugin = new PhysicsPlugin();
            Assert.That(plugin.Init(), Is.True);

            m_scene = plugin.GetScene("test region");
            m_scene.Initialize(new Meshmerizer(), new IniConfigSource(), UUID.Random());

            float[] heights = new float[RegionSize * RegionSize];
            for (int y = 0; y < RegionSize; y++)
                for (int x = 0; x < RegionSize; x++)
                    heights[y * RegionSize + x] = Height(x, y);

            m_scene.SetStartupTerrain(heights, 1);
        }

        [TearDown]
        public void DestroyScene()
        {
            m_scene.Dispose();
        }

        [Test]
        public void ThePluginIsCalledJolt()
        {
            Assert.That(new PhysicsPlugin().GetName(), Is.EqualTo("jolt"));
        }

        [TestCase(128f, 128f)]
        [TestCase(10.5f, 240.25f)]
        public void RayCastWorldHitsTheTerrain(float x, float y)
        {
            List<ContactResult> hits = m_scene.RayCastWorld(new Vector3(x, y, 100f), new Vector3(0f, 0f, -1f), 200f, 10);

            Assert.That(hits, Has.Count.EqualTo(1));
            Assert.That(hits[0].Position.Z, Is.EqualTo(Height(x, y)).Within(0.01f));
            Assert.That(hits[0].Distance, Is.EqualTo(100f - Height(x, y)).Within(0.01f));
            Assert.That(hits[0].CollisionActor, Is.Null, "the terrain is not an actor");

            // The terrain tilts up to the north and east, so its normal leans south and west.
            Vector3 n = hits[0].Normal;
            Assert.That(n.Length(), Is.EqualTo(1f).Within(1e-3f));
            Assert.That(n.Z, Is.GreaterThan(0.99f));
            Assert.That(n.X, Is.LessThan(0f));
            Assert.That(n.Y, Is.LessThan(0f));
        }

        [Test]
        public void RayCastWorldMissesWhenTooShort()
        {
            Assert.That(m_scene.RayCastWorld(new Vector3(128f, 128f, 100f), new Vector3(0f, 0f, -1f), 10f, 10), Is.Empty);
        }

        [Test]
        public void RayCastWorldTakesAnyDirectionLength()
        {
            // The direction is normalised; the distance says how far to look.
            List<ContactResult> hits = m_scene.RayCastWorld(new Vector3(128f, 128f, 100f), new Vector3(0f, 0f, -50f), 200f, 10);

            Assert.That(hits, Has.Count.EqualTo(1));
        }

        [Test]
        public void ReplacingTheTerrainWhileSimulating()
        {
            m_scene.Simulating = true;

            float[] flat = new float[RegionSize * RegionSize];
            Array.Fill(flat, 40f);
            m_scene.SetTerrain(flat, 2);

            List<ContactResult> hits = m_scene.RayCastWorld(new Vector3(30f, 30f, 100f), new Vector3(0f, 0f, -1f), 200f, 10);

            Assert.That(hits, Has.Count.EqualTo(1));
            Assert.That(hits[0].Position.Z, Is.EqualTo(40f).Within(0.01f));
        }

        [Test]
        public void TheSceneSimulates()
        {
            m_scene.Simulating = true;
            System.Threading.Thread.Sleep(500);

            Assert.That(m_scene.SimulationFPS, Is.GreaterThan(0f));
            Assert.That(m_scene.FindMaterialImpl(LibreMetaverse.Material.Wood).Density, Is.EqualTo(1000f));
        }
    }

    [TestFixture]
    public class JoltSettingsTests
    {
        [Test]
        public void TheJoltSectionIsRead()
        {
            IniConfigSource config = new IniConfigSource();
            IConfig jolt = config.AddConfig("Jolt");
            jolt.Set("gravity", "-3.5");
            jolt.Set("max_bodies", "1000");
            jolt.Set("penetration_slop", "0.001");
            jolt.Set("use_ccd", "false");

            JoltWorldLimits limits = JoltScene.ReadSettings(config);

            Assert.That(limits.Gravity, Is.EqualTo(-3.5f));
            Assert.That(limits.MaxBodies, Is.EqualTo(1000));
            Assert.That(limits.PenetrationSlop, Is.EqualTo(0.001f));
            Assert.That(Settings.Instance.UseCCD, Is.False);
        }

        [Test]
        public void TheOldPhysXSectionIsStillRead()
        {
            IniConfigSource config = new IniConfigSource();
            config.AddConfig("InWorldz.PhysxPhysics").Set("gravity", "-5");

            Assert.That(JoltScene.ReadSettings(config).Gravity, Is.EqualTo(-5f));
        }

        [Test]
        public void JoltWinsOverTheOldSection()
        {
            IniConfigSource config = new IniConfigSource();
            config.AddConfig("InWorldz.PhysxPhysics").Set("gravity", "-5");
            config.AddConfig("Jolt").Set("gravity", "-7");

            Assert.That(JoltScene.ReadSettings(config).Gravity, Is.EqualTo(-7f));
        }

        [Test]
        public void DefaultsWithoutASection()
        {
            JoltWorldLimits limits = JoltScene.ReadSettings(new IniConfigSource());

            Assert.That(limits.Gravity, Is.EqualTo(-9.8f));
            Assert.That(limits.MaxBodies, Is.EqualTo(new JoltWorldLimits().MaxBodies));
            Assert.That(Settings.Instance.UseCCD, Is.True);
        }
    }
}
