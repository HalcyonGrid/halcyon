using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Region.CoreModules.World.LightShare;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// What <c>llGetEnvironment</c> lists (handoff brief 16 item 5): the sky and water of a day cycle at a moment and an altitude, in the order and with the types the LSL wiki gives each rule.
    /// </summary>
    [TestFixture]
    public class EnvironmentValuesTests
    {
        private static readonly double[] Altitudes = { 1000, 2000, 3000 };

        private static List<object> Read(OSDMap day, double z, double epoch, params int[] rules)
        {
            Assert.That(EnvironmentValues.TryRead(day, 14400, 57600, Altitudes, z, epoch, rules, out List<object> values, out int bad), Is.True, "rule " + bad);
            return values;
        }

        private static OSDMap TwoKeyDay(double starsA, double starsB)
        {
            OSDMap a = DefaultEnvironments.ClearDaySky(), b = DefaultEnvironments.ClearDaySky();
            a["star_brightness"] = OSD.FromReal(starsA);
            b["star_brightness"] = OSD.FromReal(starsB);
            OSDMap day = DefaultEnvironments.DefaultDayCycle();
            day["frames"] = new OSDMap { ["a"] = a, ["b"] = b, ["w"] = DefaultEnvironments.CalmWater() };
            day["tracks"] = new OSDArray
            {
                new OSDArray { new OSDMap { ["key_keyframe"] = OSD.FromReal(0), ["key_name"] = OSD.FromString("w") } },
                new OSDArray
                {
                    new OSDMap { ["key_keyframe"] = OSD.FromReal(0), ["key_name"] = OSD.FromString("a") },
                    new OSDMap { ["key_keyframe"] = OSD.FromReal(0.5), ["key_name"] = OSD.FromString("b") },
                },
                new OSDArray(), new OSDArray(), new OSDArray(),
            };
            return day;
        }

        [Test]
        public void TheDayPositionIsTheMomentInTheDayWithTheOffsetAndWrapsRound()
        {
            Assert.That(EnvironmentValues.DayPosition(0, 14400, 0), Is.EqualTo(0));
            Assert.That(EnvironmentValues.DayPosition(3600, 14400, 0), Is.EqualTo(0.25).Within(1e-12));
            Assert.That(EnvironmentValues.DayPosition(3600, 14400, 3600), Is.EqualTo(0.5).Within(1e-12));
            Assert.That(EnvironmentValues.DayPosition(14400 * 5 + 7200, 14400, 0), Is.EqualTo(0.5).Within(1e-12), "the same hour of every day");
            Assert.That(EnvironmentValues.DayPosition(0, 14400, -3600), Is.EqualTo(0.75).Within(1e-12), "never negative");
        }

        [Test]
        public void AtAKeyframeTheFrameIsThatKeyframeAndBetweenTwoItIsTheBlend()
        {
            OSDMap day = TwoKeyDay(0, 200);

            Assert.That((float)Read(day, 0, 0, EnvironmentRule.SKY_STAR_BRIGHTNESS)[0], Is.EqualTo(0f));
            Assert.That((float)Read(day, 0, 14400 * 0.25, EnvironmentRule.SKY_STAR_BRIGHTNESS)[0], Is.EqualTo(100f).Within(0.01), "half way from a to b");
            Assert.That((float)Read(day, 0, 14400 * 0.5, EnvironmentRule.SKY_STAR_BRIGHTNESS)[0], Is.EqualTo(200f).Within(0.01));
            Assert.That((float)Read(day, 0, 14400 * 0.75, EnvironmentRule.SKY_STAR_BRIGHTNESS)[0], Is.EqualTo(100f).Within(0.01), "and round again, from b back to a");
        }

        [Test]
        public void TheAltitudePicksTheSkyTrackAndAnEmptyTrackGivesWayToTheOneBelow()
        {
            OSDMap day = TwoKeyDay(0, 0);
            OSDMap high = DefaultEnvironments.ClearDaySky();
            high["star_brightness"] = OSD.FromReal(321);
            ((OSDMap)day["frames"])["high"] = high;
            ((OSDArray)day["tracks"])[3] = new OSDArray { new OSDMap { ["key_keyframe"] = OSD.FromReal(0), ["key_name"] = OSD.FromString("high") } };

            Assert.That(EnvironmentValues.SkyTrackAt(day, Altitudes, 10), Is.EqualTo(1));
            Assert.That(EnvironmentValues.SkyTrackAt(day, Altitudes, 1500), Is.EqualTo(1), "track 2 has no keys: the ground track");
            Assert.That(EnvironmentValues.SkyTrackAt(day, Altitudes, 2500), Is.EqualTo(3));
            Assert.That(EnvironmentValues.SkyTrackAt(day, Altitudes, 9000), Is.EqualTo(3), "track 4 has no keys either");
            Assert.That((float)Read(day, 2500, 0, EnvironmentRule.SKY_STAR_BRIGHTNESS)[0], Is.EqualTo(321f));
            Assert.That((float)Read(day, 10, 0, EnvironmentRule.SKY_STAR_BRIGHTNESS)[0], Is.EqualTo(0f));
        }

        [Test]
        public void EachRuleListsTheTypesAndCountTheWikiGivesIt()
        {
            OSDMap day = DefaultEnvironments.DefaultDayCycle();
            (int Rule, Type[] Types)[] shapes =
            {
                (EnvironmentRule.SKY_AMBIENT, new[] { typeof(Vector3) }),
                (EnvironmentRule.SKY_TEXTURE_DEFAULTS, new[] { typeof(int), typeof(int), typeof(int) }),
                (EnvironmentRule.SKY_CLOUDS, new[] { typeof(Vector3), typeof(float), typeof(float), typeof(float), typeof(Vector3), typeof(Vector3), typeof(Vector3), typeof(int) }),
                (EnvironmentRule.SKY_DOME, new[] { typeof(float), typeof(float), typeof(float) }),
                (EnvironmentRule.SKY_GAMMA, new[] { typeof(float) }),
                (EnvironmentRule.SKY_GLOW, new[] { typeof(float), typeof(float) }),
                (EnvironmentRule.SKY_LIGHT, new[] { typeof(Vector3), typeof(Vector3), typeof(Vector3) }),
                (EnvironmentRule.SKY_MOON, new[] { typeof(Quaternion), typeof(float), typeof(float), typeof(int), typeof(Vector3), typeof(Vector3), typeof(Vector3) }),
                (EnvironmentRule.SKY_PLANET, new[] { typeof(float), typeof(float), typeof(float) }),
                (EnvironmentRule.SKY_REFRACTION, new[] { typeof(float), typeof(float), typeof(float) }),
                (EnvironmentRule.SKY_STAR_BRIGHTNESS, new[] { typeof(float) }),
                (EnvironmentRule.SKY_SUN, new[] { typeof(Quaternion), typeof(float), typeof(Vector3), typeof(int), typeof(Vector3), typeof(Vector3), typeof(Vector3) }),
                (EnvironmentRule.SKY_TRACKS, new[] { typeof(float), typeof(float), typeof(float) }),
                (EnvironmentRule.SKY_REFLECTION_PROBE_AMBIANCE, new[] { typeof(float) }),
                (EnvironmentRule.WATER_BLUR_MULTIPLIER, new[] { typeof(float) }),
                (EnvironmentRule.WATER_FOG, new[] { typeof(Vector3), typeof(float), typeof(float) }),
                (EnvironmentRule.WATER_FRESNEL, new[] { typeof(float), typeof(float) }),
                (EnvironmentRule.WATER_TEXTURE_DEFAULTS, new[] { typeof(int), typeof(int) }),
                (EnvironmentRule.WATER_NORMAL_SCALE, new[] { typeof(Vector3) }),
                (EnvironmentRule.WATER_REFRACTION, new[] { typeof(float), typeof(float) }),
                (EnvironmentRule.WATER_WAVE_DIRECTION, new[] { typeof(Vector3), typeof(Vector3) }),
                (EnvironmentRule.ENVIRONMENT_DAYINFO, new[] { typeof(int), typeof(int), typeof(float) }),
            };

            foreach (var (rule, types) in shapes)
                Assert.That(Read(day, 20, 1234567, rule).Select(v => v.GetType()), Is.EqualTo(types), "rule " + rule);
        }

        [Test]
        public void RulesAreAnsweredInTheOrderAskedAndValuesAreTheDefaultsOnes()
        {
            OSDMap day = DefaultEnvironments.DefaultDayCycle();

            List<object> values = Read(day, 20, 0, EnvironmentRule.SKY_TRACKS, EnvironmentRule.ENVIRONMENT_DAYINFO, EnvironmentRule.SKY_TRACKS);

            Assert.That(values.Count, Is.EqualTo(9));
            Assert.That(values.Take(3).Cast<float>(), Is.EqualTo(new[] { 1000f, 2000f, 3000f }));
            Assert.That(values[3], Is.EqualTo(14400));
            Assert.That(values[4], Is.EqualTo(57600));
            Assert.That(values.Skip(6).Cast<float>(), Is.EqualTo(new[] { 1000f, 2000f, 3000f }));
            Assert.That(Read(day, 20, 0, EnvironmentRule.WATER_TEXTURE_DEFAULTS), Is.EqualTo(new object[] { 1, 1 }), "the default water uses the viewers' own textures");
            Assert.That(Read(day, 20, 0, EnvironmentRule.SKY_TEXTURE_DEFAULTS), Is.EqualTo(new object[] { 1, 1, 1 }));
        }

        [Test]
        public void TheDayInfoSaysHowFarIntoTheDayItIs()
        {
            List<object> info = Read(DefaultEnvironments.DefaultDayCycle(), 20, 3600, EnvironmentRule.ENVIRONMENT_DAYINFO);

            Assert.That((float)info[2], Is.EqualTo((3600 + 57600) % 14400).Within(0.01));
        }

        [Test]
        public void ARuleThatIsNotOneOfTheListedOnesIsRefusedWithTheRuleAndNoValues()
        {
            Assert.That(EnvironmentValues.TryRead(DefaultEnvironments.DefaultDayCycle(), 14400, 0, Altitudes, 20, 0, new[] { EnvironmentRule.SKY_GAMMA, 19 }, out List<object> values, out int bad), Is.False);
            Assert.That(bad, Is.EqualTo(19), "a texture rule that only llSetEnvironment takes");
            Assert.That(values, Is.Empty);
        }

        [Test]
        public void AnEmptyRuleListIsAnEmptyAnswer()
        {
            Assert.That(Read(DefaultEnvironments.DefaultDayCycle(), 20, 0), Is.Empty);
        }

        [Test]
        public void ASunRotationBlendsTheShortWayRoundAndStaysAUnitRotation()
        {
            OSDMap day = TwoKeyDay(0, 0);
            OSDMap frames = (OSDMap)day["frames"];
            ((OSDMap)frames["a"])["sun_rotation"] = new OSDArray { OSD.FromReal(0), OSD.FromReal(0), OSD.FromReal(0), OSD.FromReal(1) };
            ((OSDMap)frames["b"])["sun_rotation"] = new OSDArray { OSD.FromReal(0), OSD.FromReal(0), OSD.FromReal(0), OSD.FromReal(-1) };   // the same rotation, the other sign

            Quaternion q = (Quaternion)Read(day, 0, 14400 * 0.25, EnvironmentRule.SKY_SUN)[0];

            Assert.That(Math.Abs(q.W), Is.EqualTo(1f).Within(1e-5), "not the zero rotation a straight blend would make");
        }
    }
}
