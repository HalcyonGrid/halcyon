using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Halcyon.Configuration;
using Halcyon.Region.CoreModules.World.Wind;
using Halcyon.Region.CoreModules.World.Wind.Plugins;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// ADR physics/0007 item 6: every wind plugin hands its field to the physics, so that the plugin an operator chooses decides the wind the viewer shows and the wind the
    /// objects feel alike (a field that is the same aloft as at the ground, no currents, for the two plugins that make one field); Zephyr's default wind is low and its currents are a setting
    /// with a low default.
    /// </summary>
    [TestFixture]
    public sealed class WindFeedsThePhysicsTests
    {
        private static ushort FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        private static IConfig WindSection(params (string Key, string Value)[] values)
        {
            ConfigSource source = new ConfigSource();
            IConfig section = source.AddConfig("Wind");
            foreach ((string key, string value) in values) section.Set(key, value);
            return section;
        }

        private static Vector3 WaitForWind(Scene scene, Vector3 at, Func<Vector3, bool> ready)
        {
            scene.PhysicsScene.Simulating = true;
            Vector3 wind = Vector3.Zero;
            SpinWait.SpinUntil(() => ready(wind = scene.PhysicsScene.WindVelocityAt(at)), 5000);
            return wind;
        }

        [Test]
        public void ConfigurableWindFeedsItsFieldToThePhysicsAloftAsAtTheGround()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                ConfigurableWind plugin = new ConfigurableWind();
                plugin.Initialize();
                plugin.WindConfig(scene, WindSection(("avg_strength", "3"), ("var_strength", "0"), ("avg_direction", "0"), ("var_direction", "0")));
                plugin.WindUpdate(0);

                Vector3 ground = WaitForWind(scene, new Vector3(100f, 100f, 25f), w => w.X > 2.9f);
                Vector3 aloft = scene.PhysicsScene.WindVelocityAt(new Vector3(100f, 100f, 400f));

                Assert.That(ground.X, Is.EqualTo(3f).Within(0.01f), "the ground field is the plugin's");
                Assert.That(ground.Y, Is.EqualTo(0f).Within(0.01f));
                Assert.That(aloft, Is.EqualTo(ground), "aloft equals the ground");
            }
            finally
            {
                scene.Close();
            }
        }

        /// <summary>
        /// ConfigurableWind's defaults are Zephyr's: its field now reaches every light object, so a mean of 5 and a variation of 5 (up to 11.7 m/s) would slide a 6 kg box; a grid that set its own
        /// values keeps them. With no section at all and with an empty one the plugin has the same low wind.
        /// </summary>
        [Test]
        public void ConfigurableWindDefaultsToZephyrsLowWindAndAGridsOwnValuesStay()
        {
            ConfigurableWind none = new ConfigurableWind();
            Assert.That(none.WindParamGet("avgStrength"), Is.EqualTo(1.5f), "no section: the field's own default");
            Assert.That(none.WindParamGet("varStrength"), Is.EqualTo(0.4f));

            ConfigurableWind empty = new ConfigurableWind();
            empty.WindConfig(null, WindSection());
            Assert.That(empty.WindParamGet("avgStrength"), Is.EqualTo(1.5f), "an empty section");
            Assert.That(empty.WindParamGet("varStrength"), Is.EqualTo(0.4f));

            ConfigurableWind own = new ConfigurableWind();
            own.WindConfig(null, WindSection(("avg_strength", "5"), ("var_strength", "5")));
            Assert.That(own.WindParamGet("avgStrength"), Is.EqualTo(5f), "a grid that set its own values keeps them");
            Assert.That(own.WindParamGet("varStrength"), Is.EqualTo(5f));
        }

        /// <summary>Still air is a wind of zero at every height, on level ground and on rough: not a number would go into the velocity of whatever the wind touches.</summary>
        [Test]
        public void AZephyrWindOfZeroIsStillAir([Values] bool rough)
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                if (rough)
                {
                    for (int x = 0; x < 256; x++)
                        for (int y = 0; y < 256; y++)
                            scene.Heightmap[x, y] = 25.0 + (x * 7 + y * 13) % 11;
                    scene.PhysicsScene.SetTerrain(scene.Heightmap.GetFloatsSerialized(), scene.Heightmap.IncrementRevisionNumber());
                }

                ZephyrWind plugin = new ZephyrWind();
                plugin.Initialize();
                plugin.WindConfig(scene, WindSection(("avg_strength", "0"), ("var_strength", "0"), ("avg_water_strength", "0"), ("var_water_strength", "0")));
                plugin.WindUpdate(0);

                float water = (float)scene.RegionInfo.RegionSettings.WaterHeight;
                foreach (float height in new[] { water - 1f, water + 1f, 400f })   // the sea, the wind at the ground, the wind aloft
                {
                    Assert.That(plugin.WindSpeed(100f, 100f, height), Is.EqualTo(Vector3.Zero), "at " + height + " m");
                    Assert.That(plugin.WindLLClientArray(new Vector3(100f, 100f, height)), Is.All.EqualTo(Vector2.Zero), "what a viewer at " + height + " m is sent");
                }
            }
            finally
            {
                scene.Close();
            }
        }

        /// <summary><c>strength</c> is SimpleRandomWind's: the sample sets it, and the two other plugins go by <c>avg_strength</c> alone.</summary>
        [Test]
        public void TheStrengthOfSimpleRandomWindIsNotTheOtherPlugins()
        {
            ZephyrWind zephyr = new ZephyrWind();
            zephyr.WindConfig(null, WindSection(("strength", "10")));
            ConfigurableWind configurable = new ConfigurableWind();
            configurable.WindConfig(null, WindSection(("strength", "10")));

            Assert.That(zephyr.WindParamGet("avgStrength"), Is.EqualTo(ZephyrWind.DefaultAvgWindStrength));
            Assert.That(configurable.WindParamGet("avgStrength"), Is.EqualTo(ConfigurableWind.DefaultAvgStrength));
        }

        /// <summary>The defaults of ConfigurableWind and ZephyrWind are one number each, so that they cannot part again.</summary>
        [Test]
        public void ConfigurableWindAndZephyrShareTheirDefaults()
        {
            Assert.That(ConfigurableWind.DefaultAvgStrength, Is.EqualTo(ZephyrWind.DefaultAvgWindStrength));
            Assert.That(ConfigurableWind.DefaultVarStrength, Is.EqualTo(ZephyrWind.DefaultVarWindStrength));
        }

        /// <summary>SimpleRandomWind's default strength is 1: each component is -1 to 1, a field of at most 1.42 m/s, under Zephyr's high end of 2 m/s, so it stays.</summary>
        [Test]
        public void SimpleRandomWindDefaultsToAStrengthOfOneUnderZephyrsHighEnd()
        {
            SimpleRandomWind plugin = new SimpleRandomWind();
            Assert.That(plugin.WindParamGet("strength"), Is.EqualTo(1f));
            Assert.That(plugin.WindParamGet("strength") * Math.Sqrt(2.0), Is.LessThan(ZephyrWind.DefaultAvgWindStrength + ZephyrWind.DefaultVarWindStrength * 1.33), "the plugin's largest speed");
        }

        [Test]
        public void SimpleRandomWindFeedsItsFieldToThePhysicsAloftAsAtTheGround()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                SimpleRandomWind plugin = new SimpleRandomWind();
                plugin.Initialize();
                plugin.WindConfig(scene, WindSection(("strength", "4")));
                plugin.WindUpdate(0);

                Vector3 at = new Vector3(16f, 16f, 25f);   // a cell corner: the field there is that cell alone
                Vector3 ground = WaitForWind(scene, at, w => w != Vector3.Zero);
                Vector3 viewer = new Vector3(plugin.WindLLClientArray(at)[1 * 16 + 1], 0f);

                Assert.That(ground, Is.Not.EqualTo(Vector3.Zero), "the field reached the physics");
                Assert.That(ground.Length(), Is.LessThanOrEqualTo(4f * 1.42f), "within the plugin's strength");
                Assert.That(scene.PhysicsScene.WindVelocityAt(new Vector3(16f, 16f, 400f)), Is.EqualTo(ground), "aloft equals the ground");
                Assert.That(ground.X, Is.EqualTo(viewer.X).Within(0.01f), "and the viewer sees the field the physics has");
            }
            finally
            {
                scene.Close();
            }
        }

        /// <summary>
        /// A single field is given to the physics as vehicles and the air model read it: the same field for the ground and aloft, a still sea (an array, not none: a vehicle that reacts to wind or
        /// currents needs all three), and the terrain's ranges and tops, which a single field has no use for, as zeros.
        /// </summary>
        [Test]
        public void ASingleFieldIsGivenAsTheGroundAndAloftWithNoCurrents()
        {
            Vector2[] field = new Vector2[256];
            field[0] = new Vector2(1f, 2f);

            PhysicsWindFeed feed = PhysicsWindFeed.OfOneField(field);

            Assert.That(feed.Ground, Is.SameAs(field));
            Assert.That(feed.Aloft, Is.SameAs(field));
            Assert.That(feed.Currents, Has.Length.EqualTo(256));
            Assert.That(feed.Currents, Is.All.EqualTo(Vector2.Zero));
            Assert.That(feed.Ranges, Has.Length.EqualTo(256));
            Assert.That(feed.MaxHeights, Has.Length.EqualTo(256));
        }

        [Test]
        public void ZephyrsDefaultWindIsLow()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                IWindModelPlugin zephyr = ZephyrFor(scene, WindSection());

                Assert.That(zephyr.WindParamGet("avgStrength"), Is.EqualTo(1.5f));
                Assert.That(zephyr.WindParamGet("varStrength"), Is.EqualTo(0.4f));
                Assert.That(zephyr.WindParamGet("avgDirection"), Is.EqualTo(0f));
                Assert.That(zephyr.WindParamGet("varDirection"), Is.EqualTo(30f));
            }
            finally
            {
                scene.Close();
            }
        }

        /// <summary>The default wind is 1.0 to 2.0 m/s over the whole cycle, at the ground and aloft (the ADR's reading of "some chaos, no large changes").</summary>
        [Test]
        public void ZephyrsDefaultWindStaysBetweenOneAndTwoMetresASecond()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                IWindModelPlugin zephyr = ZephyrFor(scene, WindSection());
                float slowest = float.MaxValue, fastest = 0f;
                for (int step = 0; step < 400; step++)
                {
                    scene.RegionInfo.RegionSettings.SunPosition = step * 0.06;
                    zephyr.WindUpdate((uint)step);
                    float aloft = zephyr.WindSpeed(100f, 100f, 1000f).Length();
                    float ground = zephyr.WindSpeed(100f, 100f, (float)scene.RegionInfo.RegionSettings.WaterHeight + 1f).Length();
                    slowest = Math.Min(slowest, Math.Min(aloft, ground));
                    fastest = Math.Max(fastest, Math.Max(aloft, ground));
                }

                TestContext.Out.WriteLine("default wind " + slowest + " to " + fastest + " m/s");
                Assert.That(slowest, Is.GreaterThan(0.9f));
                Assert.That(fastest, Is.LessThan(2.1f));
            }
            finally
            {
                scene.Close();
            }
        }

        [Test]
        public void AGridThatSetItsOwnWindKeepsIt()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                IWindModelPlugin zephyr = ZephyrFor(scene, WindSection(("avg_strength", "5"), ("var_strength", "5"), ("avg_water_strength", "1"), ("var_water_strength", "2")));

                Assert.That(zephyr.WindParamGet("avgStrength"), Is.EqualTo(5f));
                Assert.That(zephyr.WindParamGet("varStrength"), Is.EqualTo(5f));
                Assert.That(zephyr.WindParamGet("avgWaterStrength"), Is.EqualTo(1f));
                Assert.That(zephyr.WindParamGet("varWaterStrength"), Is.EqualTo(2f));
            }
            finally
            {
                scene.Close();
            }
        }

        [Test]
        public void TheSeasCurrentsAreWeakByDefaultAndAtMostWhatTheSettingAllows()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                IWindModelPlugin zephyr = ZephyrFor(scene, WindSection());
                Assert.That(zephyr.WindParamGet("avgWaterStrength"), Is.EqualTo(0.2f));
                Assert.That(zephyr.WindParamGet("varWaterStrength"), Is.EqualTo(0.2f));

                // across a day's worth of the cycle the current at the sea never exceeds mean + variation x the cycle's largest offset (1.33... of the old table; 0.5 m/s is well over it)
                float fastest = 0f;
                for (int frame = 0; frame < 200; frame++)
                {
                    scene.RegionInfo.RegionSettings.SunPosition = frame * 0.12;
                    zephyr.WindUpdate((uint)frame);
                    Vector3 current = zephyr.WindSpeed(100f, 100f, (float)scene.RegionInfo.RegionSettings.WaterHeight - 1f);
                    fastest = Math.Max(fastest, current.Length());
                }

                Assert.That(fastest, Is.LessThan(0.6f), "a low current: the old defaults reached 3 m/s");
            }
            finally
            {
                scene.Close();
            }
        }

        private static IWindModelPlugin ZephyrFor(Scene scene, IConfig section)
        {
            IWindModelPlugin zephyr = new ZephyrWind();
            zephyr.Initialize();
            zephyr.WindConfig(scene, section);
            return zephyr;
        }
    }
}
