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
    /// The rules of <c>llSetEnvironment</c> (docs/environment.md "llSetEnvironment"): which rule numbers a script may set and which are read-only, the types and ranges of each value (a value outside the
    /// range the LSL wiki gives is refused, one inside it is stored as <see cref="SettingsAsset"/> keeps it), what a bad list is told, the overrides document and how it is layered on a day cycle.
    /// </summary>
    [TestFixture]
    public class ScriptEnvironmentRulesTests
    {
        private static readonly UUID Cloud = UUID.Random();

        private static Func<string, UUID?> Resolver { get { return s => s == "cloud" ? Cloud : (UUID.TryParse(s, out UUID id) ? id : (UUID?)null); } }

        private static ScriptEnvironmentChange Parse(params object[] rules) { return ScriptEnvironmentRules.Parse(rules, Resolver); }

        private static Vector3 V(float x, float y, float z) { return new Vector3(x, y, z); }

        private static double D(OSD value) { return value.AsReal(); }

        private static double[] Nums(OSD value) { return ((OSDArray)value).Select(v => v.AsReal()).ToArray(); }

        // ---- the settable rules and what they set

        [Test]
        public void AnEmptyListIsOkAndChangesNothing()
        {
            ScriptEnvironmentChange change = Parse();

            Assert.That(change.Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(change.Empty, Is.True);
        }

        [Test]
        public void TheSkyRulesSetTheKeysTheViewersReadAndTheWaterRulesTheirs()
        {
            ScriptEnvironmentChange change = Parse(
                EnvironmentRule.SKY_GAMMA, 2.5f,
                EnvironmentRule.SKY_STAR_BRIGHTNESS, 300f,
                EnvironmentRule.SKY_SUN, Quaternion.Identity, 3f, V(1, 0.5f, 0.25f),
                EnvironmentRule.SKY_MOON, Quaternion.Identity, 4f, 0.5f,
                EnvironmentRule.WATER_BLUR_MULTIPLIER, 0.25f,
                EnvironmentRule.WATER_FRESNEL, 0.3f, 0.6f);

            Assert.That(change.Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(D(change.Sky["gamma"]), Is.EqualTo(2.5));
            Assert.That(D(change.Sky["star_brightness"]), Is.EqualTo(300));
            Assert.That(D(change.Sky["sun_scale"]), Is.EqualTo(3));
            Assert.That(Nums(change.Sky["sunlight_color"]), Is.EqualTo(new[] { 1.0, 0.5, 0.25 }));
            Assert.That(Nums(change.Sky["sun_rotation"]), Is.EqualTo(new[] { 0.0, 0, 0, 1 }));
            Assert.That(D(change.Sky["moon_scale"]), Is.EqualTo(4));
            Assert.That(D(change.Sky["moon_brightness"]), Is.EqualTo(0.5));
            Assert.That(D(change.Water["blur_multiplier"]), Is.EqualTo(0.25));
            Assert.That(D(change.Water["fresnel_offset"]), Is.EqualTo(0.3).Within(1e-6));
            Assert.That(D(change.Water["fresnel_scale"]), Is.EqualTo(0.6).Within(1e-6));
            Assert.That(change.Sky.Keys.Concat(change.Water.Keys), Does.Not.Contain("type"), "a change carries values, never a document's own keys");
        }

        [Test]
        public void EveryRuleASettingsFrameHasAKeyForIsSettable()
        {
            ScriptEnvironmentChange change = Parse(
                EnvironmentRule.SKY_AMBIENT, V(0.1f, 0.2f, 0.3f),
                EnvironmentRule.SKY_CLOUDS, V(0.9f, 0.8f, 0.7f), 0.5f, 1.5f, 0.25f, V(5, -5, 0), V(0.5f, 0.5f, 2f), V(0.1f, 0.2f, 0.3f),
                EnvironmentRule.SKY_CLOUD_TEXTURE, "cloud",
                EnvironmentRule.SKY_DOME, 0.5f, 1500f, 3000f,
                EnvironmentRule.SKY_GLOW, 10f, -2f,
                EnvironmentRule.SKY_PLANET, 6000f, 6100f, 6500f,
                EnvironmentRule.SKY_REFRACTION, 0.5f, 100f, 0.25f,
                EnvironmentRule.SKY_BLUE, V(0.2f, 0.3f, 0.4f), V(0.5f, 0.6f, 0.7f),
                EnvironmentRule.SKY_HAZE, 1f, 0.5f, 0.1f, 20f,
                EnvironmentRule.SKY_REFLECTION_PROBE_AMBIANCE, 5f,
                EnvironmentRule.SKY_MOON_TEXTURE, "cloud",
                EnvironmentRule.SKY_SUN_TEXTURE, "cloud",
                EnvironmentRule.WATER_FOG, V(0.1f, 0.2f, 0.3f), 2f, 5f,
                EnvironmentRule.WATER_NORMAL_TEXTURE, "cloud",
                EnvironmentRule.WATER_NORMAL_SCALE, V(1, 2, 3),
                EnvironmentRule.WATER_REFRACTION, 0.5f, 1.5f,
                EnvironmentRule.WATER_WAVE_DIRECTION, V(1, 2, 0), V(-3, 4, 0));

            Assert.That(change.Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Nums(((OSDMap)change.Sky["legacy_haze"])["ambient"]), Is.EqualTo(new[] { 0.1, 0.2, 0.3 }).Within(1e-6));
            Assert.That(Nums(change.Sky["cloud_color"]), Is.EqualTo(new[] { 0.9, 0.8, 0.7 }).Within(1e-6));
            Assert.That(D(change.Sky["cloud_shadow"]), Is.EqualTo(0.5), "the coverage");
            Assert.That(D(change.Sky["cloud_scale"]), Is.EqualTo(1.5));
            Assert.That(D(change.Sky["cloud_variance"]), Is.EqualTo(0.25));
            Assert.That(Nums(change.Sky["cloud_scroll_rate"]), Is.EqualTo(new[] { 5.0, -5.0 }));
            Assert.That(Nums(change.Sky["cloud_pos_density1"]), Is.EqualTo(new[] { 0.5, 0.5, 2.0 }));
            Assert.That(Nums(change.Sky["cloud_pos_density2"]), Is.EqualTo(new[] { 0.1, 0.2, 0.3 }).Within(1e-6));
            Assert.That(change.Sky["cloud_id"].AsUUID(), Is.EqualTo(Cloud));
            Assert.That(change.Sky["moon_id"].AsUUID(), Is.EqualTo(Cloud));
            Assert.That(change.Sky["sun_id"].AsUUID(), Is.EqualTo(Cloud));
            Assert.That(D(change.Sky["dome_offset"]), Is.EqualTo(0.5));
            Assert.That(D(change.Sky["dome_radius"]), Is.EqualTo(1500));
            Assert.That(D(change.Sky["max_y"]), Is.EqualTo(3000));
            Assert.That(Nums(change.Sky["glow"]), Is.EqualTo(new[] { 10.0, 0, -2 }), "the size, an unused middle, the focus");
            Assert.That(D(change.Sky["planet_radius"]), Is.EqualTo(6000));
            Assert.That(D(change.Sky["sky_bottom_radius"]), Is.EqualTo(6100));
            Assert.That(D(change.Sky["sky_top_radius"]), Is.EqualTo(6500));
            Assert.That(D(change.Sky["moisture_level"]), Is.EqualTo(0.5));
            Assert.That(D(change.Sky["droplet_radius"]), Is.EqualTo(100));
            Assert.That(D(change.Sky["ice_level"]), Is.EqualTo(0.25));
            OSDMap haze = (OSDMap)change.Sky["legacy_haze"];
            Assert.That(Nums(haze["blue_density"]), Is.EqualTo(new[] { 0.2, 0.3, 0.4 }).Within(1e-6));
            Assert.That(Nums(haze["blue_horizon"]), Is.EqualTo(new[] { 0.5, 0.6, 0.7 }).Within(1e-6));
            Assert.That(D(haze["haze_density"]), Is.EqualTo(1));
            Assert.That(D(haze["haze_horizon"]), Is.EqualTo(0.5));
            Assert.That(D(haze["density_multiplier"]), Is.EqualTo(0.1).Within(1e-6));
            Assert.That(D(haze["distance_multiplier"]), Is.EqualTo(20));
            Assert.That(D(change.Sky["reflection_probe_ambiance"]), Is.EqualTo(5));
            Assert.That(Nums(change.Water["water_fog_color"]), Is.EqualTo(new[] { 0.1, 0.2, 0.3 }).Within(1e-6));
            Assert.That(D(change.Water["water_fog_density"]), Is.EqualTo(2));
            Assert.That(D(change.Water["underwater_fog_mod"]), Is.EqualTo(5));
            Assert.That(change.Water["normal_map"].AsUUID(), Is.EqualTo(Cloud));
            Assert.That(Nums(change.Water["normal_scale"]), Is.EqualTo(new[] { 1.0, 2, 3 }));
            Assert.That(D(change.Water["scale_above"]), Is.EqualTo(0.5));
            Assert.That(D(change.Water["scale_below"]), Is.EqualTo(1.5));
            Assert.That(Nums(change.Water["wave1_direction"]), Is.EqualTo(new[] { 1.0, 2 }));
            Assert.That(Nums(change.Water["wave2_direction"]), Is.EqualTo(new[] { -3.0, 4 }));
        }

        [Test]
        public void AnIntegerIsAcceptedWhereAFloatIsAsked()
        {
            ScriptEnvironmentChange change = Parse(EnvironmentRule.SKY_GAMMA, 3);

            Assert.That(change.Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(D(change.Sky["gamma"]), Is.EqualTo(3));
        }

        [Test]
        public void ARotationIsNormalised()
        {
            ScriptEnvironmentChange change = Parse(EnvironmentRule.SKY_SUN, new Quaternion(0, 0, 2f, 2f), 1f, V(1, 1, 1));

            Assert.That(change.Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Nums(change.Sky["sun_rotation"]), Is.EqualTo(new[] { 0.0, 0, Math.Sqrt(0.5), Math.Sqrt(0.5) }).Within(1e-5));
        }

        [Test]
        public void ARotationThatIsNotARotationIsRefused()
        {
            Assert.That(Parse(EnvironmentRule.SKY_SUN, new Quaternion(0, 0, 0, 0), 1f, V(1, 1, 1)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail));
        }

        [Test]
        public void LaterRulesOfTheSameKeyWinWithinOneCall()
        {
            ScriptEnvironmentChange change = Parse(EnvironmentRule.SKY_GAMMA, 1f, EnvironmentRule.SKY_GAMMA, 4f);

            Assert.That(D(change.Sky["gamma"]), Is.EqualTo(4));
        }

        // ---- the rules that cannot be set

        [TestCase(EnvironmentRule.SKY_LIGHT)]
        [TestCase(EnvironmentRule.SKY_TRACKS)]
        [TestCase(EnvironmentRule.SKY_TEXTURE_DEFAULTS)]
        [TestCase(EnvironmentRule.WATER_TEXTURE_DEFAULTS)]
        [TestCase(EnvironmentRule.ENVIRONMENT_DAYINFO)]
        [TestCase(3)]
        [TestCase(12)]
        [TestCase(999)]
        [TestCase(-1)]
        public void ARuleOnlyLlGetEnvironmentTakesOrNoRuleAtAllIsInvalid(int rule)
        {
            Assert.That(Parse(rule, 1f, 1f, 1f).Status, Is.EqualTo(EnvironmentStatus.InvalidRule));
        }

        [Test]
        public void ABadRuleAnywhereInTheListRefusesTheWholeList()
        {
            ScriptEnvironmentChange change = Parse(EnvironmentRule.SKY_GAMMA, 2f, 999, 1f);

            Assert.That(change.Status, Is.EqualTo(EnvironmentStatus.InvalidRule));
            Assert.That(change.Empty, Is.True, "nothing of a refused list is carried");
        }

        [Test]
        public void ARuleThatIsNotAnIntegerTooFewArgumentsAndWrongTypesAreInvalidRules()
        {
            Assert.That(Parse(2.0f, 1f).Status, Is.EqualTo(EnvironmentStatus.InvalidRule), "a float in the rule's place");
            Assert.That(Parse("SKY_GAMMA", 1f).Status, Is.EqualTo(EnvironmentStatus.InvalidRule), "a string in the rule's place");
            Assert.That(Parse(EnvironmentRule.SKY_GAMMA).Status, Is.EqualTo(EnvironmentStatus.InvalidRule), "no value");
            Assert.That(Parse(EnvironmentRule.SKY_GLOW, 1f).Status, Is.EqualTo(EnvironmentStatus.InvalidRule), "one of two");
            Assert.That(Parse(EnvironmentRule.SKY_GAMMA, V(1, 1, 1)).Status, Is.EqualTo(EnvironmentStatus.InvalidRule), "a vector for a float");
            Assert.That(Parse(EnvironmentRule.SKY_GAMMA, "1.0").Status, Is.EqualTo(EnvironmentStatus.InvalidRule), "a string for a float");
            Assert.That(Parse(EnvironmentRule.WATER_NORMAL_SCALE, 1f).Status, Is.EqualTo(EnvironmentStatus.InvalidRule), "a float for a vector");
            Assert.That(Parse(EnvironmentRule.SKY_SUN, 1f, 1f, V(1, 1, 1)).Status, Is.EqualTo(EnvironmentStatus.InvalidRule), "a float for a rotation");
            Assert.That(Parse(EnvironmentRule.SKY_CLOUD_TEXTURE, 5).Status, Is.EqualTo(EnvironmentStatus.InvalidRule), "an integer for a texture");
        }

        [Test]
        public void AListLongerThanAnyRealOneIsRefusedBeforeItIsRead()
        {
            object[] huge = Enumerable.Range(0, 5000).SelectMany(_ => new object[] { EnvironmentRule.SKY_GAMMA, 1f }).ToArray();

            Assert.That(ScriptEnvironmentRules.Parse(huge, Resolver).Status, Is.EqualTo(EnvironmentStatus.InvalidRule));
        }

        // ---- the ranges (the wiki's), edges included

        [TestCase(EnvironmentRule.SKY_GAMMA, 0f, 20f)]
        [TestCase(EnvironmentRule.SKY_STAR_BRIGHTNESS, 0f, 500f)]
        [TestCase(EnvironmentRule.SKY_REFLECTION_PROBE_AMBIANCE, 0f, 10f)]
        [TestCase(EnvironmentRule.WATER_BLUR_MULTIPLIER, -0.5f, 0.5f)]
        public void ARuleOfOneFloatTakesTheWikisEdgesAndRefusesBeyondThem(int rule, float low, float high)
        {
            Assert.That(Parse(rule, low).Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Parse(rule, high).Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Parse(rule, low - 0.01f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail));
            Assert.That(Parse(rule, high + 0.01f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail));
        }

        [TestCase(EnvironmentRule.SKY_GLOW, 0.2f, -10f, 40f, 10f)]
        [TestCase(EnvironmentRule.WATER_FRESNEL, 0f, 0f, 1f, 1f)]
        [TestCase(EnvironmentRule.WATER_REFRACTION, 0f, 0f, 3f, 3f)]
        public void ARuleOfTwoFloatsChecksEachWithItsOwnRange(int rule, float lowA, float lowB, float highA, float highB)
        {
            Assert.That(Parse(rule, lowA, lowB).Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Parse(rule, highA, highB).Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Parse(rule, lowA - 0.1f, lowB).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "the first too low");
            Assert.That(Parse(rule, highA + 0.1f, highB).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "the first too high");
            Assert.That(Parse(rule, lowA, lowB - 0.1f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "the second too low");
            Assert.That(Parse(rule, lowA, highB + 0.1f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "the second too high");
        }

        [Test]
        public void TheCloudsDomeMoonSunPlanetRefractionAndFogRangesAreTheWikis()
        {
            Assert.That(Parse(EnvironmentRule.SKY_CLOUDS, V(0, 0, 0), 0f, 0.001f, 0f, V(-50, -50, 0), V(0, 0, 0), V(0, 0, 0)).Status, Is.EqualTo(EnvironmentStatus.Ok), "lowest values");
            Assert.That(Parse(EnvironmentRule.SKY_CLOUDS, V(1, 1, 1), 1f, 3f, 1f, V(50, 50, 0), V(1, 1, 3), V(1, 1, 1)).Status, Is.EqualTo(EnvironmentStatus.Ok), "highest values");
            Assert.That(Parse(EnvironmentRule.SKY_CLOUDS, V(1.1f, 1, 1), 1f, 3f, 1f, V(50, 50, 0), V(1, 1, 3), V(1, 1, 1)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "colour");
            Assert.That(Parse(EnvironmentRule.SKY_CLOUDS, V(1, 1, 1), 1.1f, 3f, 1f, V(50, 50, 0), V(1, 1, 3), V(1, 1, 1)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "coverage");
            Assert.That(Parse(EnvironmentRule.SKY_CLOUDS, V(1, 1, 1), 1f, 0f, 1f, V(50, 50, 0), V(1, 1, 3), V(1, 1, 1)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "the scale is above zero");
            Assert.That(Parse(EnvironmentRule.SKY_CLOUDS, V(1, 1, 1), 1f, 3.1f, 1f, V(50, 50, 0), V(1, 1, 3), V(1, 1, 1)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "scale");
            Assert.That(Parse(EnvironmentRule.SKY_CLOUDS, V(1, 1, 1), 1f, 3f, 1.1f, V(50, 50, 0), V(1, 1, 3), V(1, 1, 1)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "variance");
            Assert.That(Parse(EnvironmentRule.SKY_CLOUDS, V(1, 1, 1), 1f, 3f, 1f, V(50.1f, 50, 0), V(1, 1, 3), V(1, 1, 1)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "scroll");
            Assert.That(Parse(EnvironmentRule.SKY_CLOUDS, V(1, 1, 1), 1f, 3f, 1f, V(50, 50, 0), V(1, 1, 3.1f), V(1, 1, 1)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "density");
            Assert.That(Parse(EnvironmentRule.SKY_CLOUDS, V(1, 1, 1), 1f, 3f, 1f, V(50, 50, 0), V(1, 1, 3), V(1, 1.1f, 1)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "detail");

            Assert.That(Parse(EnvironmentRule.SKY_DOME, 0f, 1000f, 0f).Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Parse(EnvironmentRule.SKY_DOME, 1f, 2000f, 10000f).Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Parse(EnvironmentRule.SKY_DOME, 1.1f, 1500f, 5000f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "offset");
            Assert.That(Parse(EnvironmentRule.SKY_DOME, 0.5f, 999f, 5000f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "radius low");
            Assert.That(Parse(EnvironmentRule.SKY_DOME, 0.5f, 2001f, 5000f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "radius high");
            Assert.That(Parse(EnvironmentRule.SKY_DOME, 0.5f, 1500f, 10001f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "max altitude");

            Assert.That(Parse(EnvironmentRule.SKY_MOON, Quaternion.Identity, 0.25f, 0f).Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Parse(EnvironmentRule.SKY_MOON, Quaternion.Identity, 20f, 1f).Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Parse(EnvironmentRule.SKY_MOON, Quaternion.Identity, 0.2f, 0.5f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "moon scale low");
            Assert.That(Parse(EnvironmentRule.SKY_MOON, Quaternion.Identity, 21f, 0.5f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "moon scale high");
            Assert.That(Parse(EnvironmentRule.SKY_MOON, Quaternion.Identity, 1f, 1.1f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "brightness");
            Assert.That(Parse(EnvironmentRule.SKY_SUN, Quaternion.Identity, 0.2f, V(1, 1, 1)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "sun scale low");
            Assert.That(Parse(EnvironmentRule.SKY_SUN, Quaternion.Identity, 21f, V(1, 1, 1)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "sun scale high");
            Assert.That(Parse(EnvironmentRule.SKY_SUN, Quaternion.Identity, 1f, V(1.1f, 1, 1)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "sun colour");
            Assert.That(Parse(EnvironmentRule.SKY_SUN, Quaternion.Identity, 1f, V(0, -0.1f, 0)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "sun colour low");

            Assert.That(Parse(EnvironmentRule.SKY_PLANET, 1000f, 1000f, 1000f).Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Parse(EnvironmentRule.SKY_PLANET, 32768f, 32768f, 32768f).Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Parse(EnvironmentRule.SKY_PLANET, 999f, 6000f, 6000f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail));
            Assert.That(Parse(EnvironmentRule.SKY_PLANET, 6000f, 32769f, 6000f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail));
            Assert.That(Parse(EnvironmentRule.SKY_PLANET, 6000f, 6000f, 999f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail));

            Assert.That(Parse(EnvironmentRule.SKY_REFRACTION, 0f, 5f, 0f).Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Parse(EnvironmentRule.SKY_REFRACTION, 1f, 1000f, 1f).Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Parse(EnvironmentRule.SKY_REFRACTION, 1.1f, 100f, 0.5f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail));
            Assert.That(Parse(EnvironmentRule.SKY_REFRACTION, 0.5f, 4f, 0.5f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail));
            Assert.That(Parse(EnvironmentRule.SKY_REFRACTION, 0.5f, 1001f, 0.5f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail));
            Assert.That(Parse(EnvironmentRule.SKY_REFRACTION, 0.5f, 100f, 1.1f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail));

            Assert.That(Parse(EnvironmentRule.WATER_FOG, V(0, 0, 0), -10f, 0f).Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Parse(EnvironmentRule.WATER_FOG, V(1, 1, 1), 10f, 20f).Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Parse(EnvironmentRule.WATER_FOG, V(1.1f, 1, 1), 1f, 1f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "fog colour");
            Assert.That(Parse(EnvironmentRule.WATER_FOG, V(1, 1, 1), 10.1f, 1f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "fog density");
            Assert.That(Parse(EnvironmentRule.WATER_FOG, V(1, 1, 1), -10.1f, 1f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "fog density low");
            Assert.That(Parse(EnvironmentRule.WATER_FOG, V(1, 1, 1), 1f, 20.1f).Status, Is.EqualTo(EnvironmentStatus.ValidationFail), "modulation");

            Assert.That(Parse(EnvironmentRule.WATER_NORMAL_SCALE, V(10, 10, 10)).Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Parse(EnvironmentRule.WATER_NORMAL_SCALE, V(10.1f, 1, 1)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail));
            Assert.That(Parse(EnvironmentRule.WATER_NORMAL_SCALE, V(1, -0.1f, 1)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail));
            Assert.That(Parse(EnvironmentRule.WATER_WAVE_DIRECTION, V(20, 20, 0), V(-20, -20, 0)).Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(Parse(EnvironmentRule.WATER_WAVE_DIRECTION, V(20.1f, 0, 0), V(0, 0, 0)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail));
            Assert.That(Parse(EnvironmentRule.WATER_WAVE_DIRECTION, V(0, 0, 0), V(0, -20.1f, 0)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail));
        }

        [Test]
        public void ValuesTheWikiGivesNoRangeForAreClampedToWhatASettingsAssetKeeps()
        {
            ScriptEnvironmentChange change = Parse(EnvironmentRule.SKY_AMBIENT, V(9, 9, -9), EnvironmentRule.SKY_HAZE, 99f, 99f, 99f, 99999f);

            Assert.That(change.Status, Is.EqualTo(EnvironmentStatus.Ok));
            OSDMap haze = (OSDMap)change.Sky["legacy_haze"];
            Assert.That(Nums(haze["ambient"]), Is.EqualTo(new[] { 3.0, 3, 0 }));
            Assert.That(D(haze["haze_density"]), Is.EqualTo(4));
            Assert.That(D(haze["haze_horizon"]), Is.EqualTo(1));
            Assert.That(D(haze["density_multiplier"]), Is.EqualTo(2));
            Assert.That(D(haze["distance_multiplier"]), Is.EqualTo(1000));
        }

        [Test]
        public void AFogDensityBelowWhatASettingsWaterKeepsIsRaisedToIt()
        {
            ScriptEnvironmentChange change = Parse(EnvironmentRule.WATER_FOG, V(0.1f, 0.1f, 0.1f), -5f, 1f);

            Assert.That(change.Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(D(change.Water["water_fog_density"]), Is.EqualTo(0.001), "inside the wiki's range, outside the settings'");
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void ANumberThatIsNotFiniteIsRefused(float bad)
        {
            Assert.That(Parse(EnvironmentRule.SKY_GAMMA, bad).Status, Is.EqualTo(EnvironmentStatus.ValidationFail));
            Assert.That(Parse(EnvironmentRule.SKY_AMBIENT, V(bad, 0, 0)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail));
            Assert.That(Parse(EnvironmentRule.SKY_SUN, new Quaternion(bad, 0, 0, 1), 1f, V(1, 1, 1)).Status, Is.EqualTo(EnvironmentStatus.ValidationFail));
        }

        // ---- textures

        [Test]
        public void ATextureRuleIsGivenWhatTheResolverMakesOfTheString()
        {
            UUID id = UUID.Random();

            ScriptEnvironmentChange change = Parse(EnvironmentRule.SKY_CLOUD_TEXTURE, id.ToString());

            Assert.That(change.Status, Is.EqualTo(EnvironmentStatus.Ok));
            Assert.That(change.Sky["cloud_id"].AsUUID(), Is.EqualTo(id));
        }

        [Test]
        public void ATextureThatNamesNothingIsRefusedAndTheAnswerDoesNotKnowTheName()
        {
            ScriptEnvironmentChange change = Parse(EnvironmentRule.SKY_CLOUD_TEXTURE, "SECRET-name-of-nothing");

            Assert.That(change.Status, Is.EqualTo(EnvironmentStatus.ValidationFail));
            Assert.That(change.Empty, Is.True);
        }

        [Test]
        public void TheResolverIsAskedOnlyForTextureRules()
        {
            List<string> asked = new List<string>();

            ScriptEnvironmentRules.Parse(new object[] { EnvironmentRule.SKY_GAMMA, 1f, EnvironmentRule.WATER_NORMAL_TEXTURE, "cloud" }, s => { asked.Add(s); return Cloud; });

            Assert.That(asked, Is.EqualTo(new[] { "cloud" }));
        }

        // ---- the overrides document

        private static OSDMap Overrides(int slot, ScriptEnvironmentChange change)
        {
            return ScriptEnvironmentRules.Merge(new OSDMap(), slot, change);
        }

        [Test]
        public void TheOverridesAreEmptyBeforeAnythingIsMergedAndAfterEverythingIsCleared()
        {
            Assert.That(ScriptEnvironmentRules.IsEmpty(new OSDMap()), Is.True);
            Assert.That(ScriptEnvironmentRules.ToStoredText(new OSDMap()), Is.Null);

            OSDMap set = Overrides(-1, Parse(EnvironmentRule.SKY_GAMMA, 2f, EnvironmentRule.WATER_BLUR_MULTIPLIER, 0.1f));
            Assert.That(ScriptEnvironmentRules.IsEmpty(set), Is.False);
            Assert.That(ScriptEnvironmentRules.ToStoredText(set), Is.Not.Null);
            Assert.That(ScriptEnvironmentRules.IsEmpty(ScriptEnvironmentRules.Clear(set, -1)), Is.True);
        }

        [Test]
        public void ChangesAccumulateAndTheSameKeyIsReplaced()
        {
            OSDMap overrides = Overrides(-1, Parse(EnvironmentRule.SKY_GAMMA, 2f));
            overrides = ScriptEnvironmentRules.Merge(overrides, -1, Parse(EnvironmentRule.SKY_STAR_BRIGHTNESS, 7f));
            overrides = ScriptEnvironmentRules.Merge(overrides, -1, Parse(EnvironmentRule.SKY_GAMMA, 5f));

            OSDMap day = ScriptEnvironmentRules.Apply(DefaultEnvironments.DefaultDayCycle(), overrides);

            OSDMap sky = SkyFrameOfTrack(day, 1);
            Assert.That(D(sky["gamma"]), Is.EqualTo(5));
            Assert.That(D(sky["star_brightness"]), Is.EqualTo(7));
        }

        [Test]
        public void ClearingATrackRemovesOnlyThatTrackAndClearingAllRemovesTheWaterToo()
        {
            OSDMap overrides = Overrides(-1, Parse(EnvironmentRule.SKY_GAMMA, 2f, EnvironmentRule.WATER_BLUR_MULTIPLIER, 0.1f));
            overrides = ScriptEnvironmentRules.Merge(overrides, 2, Parse(EnvironmentRule.SKY_GAMMA, 9f));

            OSDMap withoutTwo = ScriptEnvironmentRules.Clear(overrides, 2);
            Assert.That(ScriptEnvironmentRules.IsEmpty(withoutTwo), Is.False);
            OSDMap day = ScriptEnvironmentRules.Apply(TwoSkyTracksDay(), withoutTwo);
            Assert.That(D(SkyFrameOfTrack(day, 2)["gamma"]), Is.EqualTo(2), "track 2 is back to the all-tracks override");
            Assert.That(D(WaterFrame(day)["blur_multiplier"]), Is.EqualTo(0.1), "the water is not a track's");

            Assert.That(ScriptEnvironmentRules.IsEmpty(ScriptEnvironmentRules.Clear(overrides, -1)), Is.True);
        }

        private static OSDMap TwoSkyTracksDay()
        {
            // Track 2 plays the same frames as track 1 (a day cycle may share a frame between tracks).
            OSDMap day = DefaultEnvironments.DefaultDayCycle();
            OSDArray tracks = (OSDArray)day["tracks"];
            tracks[2] = tracks[1];
            return day;
        }

        private static OSDMap SkyFrameOfTrack(OSDMap day, int track)
        {
            OSDMap first = (OSDMap)((OSDArray)((OSDArray)day["tracks"])[track])[0];
            return (OSDMap)((OSDMap)day["frames"])[first["key_name"].AsString()];
        }

        private static OSDMap WaterFrame(OSDMap day)
        {
            OSDMap first = (OSDMap)((OSDArray)((OSDArray)day["tracks"])[0])[0];
            return (OSDMap)((OSDMap)day["frames"])[first["key_name"].AsString()];
        }

        // ---- layering on a day

        [Test]
        public void AllTracksOverridesEveryFrameOfEverySkyTrackAndLeavesTheOriginalDayAlone()
        {
            OSDMap original = DefaultEnvironments.DefaultDayCycle();
            string before = OSDParser.SerializeLLSDNotation(original);

            OSDMap day = ScriptEnvironmentRules.Apply(original, Overrides(-1, Parse(EnvironmentRule.SKY_GAMMA, 7f)));

            Assert.That(OSDParser.SerializeLLSDNotation(original), Is.EqualTo(before), "the day cycle the row holds is never changed");
            foreach (OSD key in (OSDArray)((OSDArray)day["tracks"])[1])
            {
                OSDMap frame = (OSDMap)((OSDMap)day["frames"])[((OSDMap)key)["key_name"].AsString()];
                Assert.That(D(frame["gamma"]), Is.EqualTo(7), "every keyframe of the track plays the override");
            }
            Assert.That(D(WaterFrame(day)["blur_multiplier"]), Is.EqualTo(0.04), "the water is untouched by a sky rule");
        }

        [Test]
        public void ATracksOwnOverrideBeatsTheAllTracksOneAndAFrameSharedWithAnotherTrackIsNotChangedForIt()
        {
            OSDMap overrides = Overrides(-1, Parse(EnvironmentRule.SKY_GAMMA, 3f));
            overrides = ScriptEnvironmentRules.Merge(overrides, 2, Parse(EnvironmentRule.SKY_GAMMA, 8f));

            OSDMap day = ScriptEnvironmentRules.Apply(TwoSkyTracksDay(), overrides);

            Assert.That(D(SkyFrameOfTrack(day, 1)["gamma"]), Is.EqualTo(3), "track 1 takes the all-tracks value");
            Assert.That(D(SkyFrameOfTrack(day, 2)["gamma"]), Is.EqualTo(8), "track 2 takes its own, though it shares its frames with track 1");
        }

        [Test]
        public void ATrackOverrideAloneLeavesTheOtherTracksAsTheyWere()
        {
            OSDMap day = ScriptEnvironmentRules.Apply(TwoSkyTracksDay(), Overrides(2, Parse(EnvironmentRule.SKY_GAMMA, 8f)));

            Assert.That(D(SkyFrameOfTrack(day, 2)["gamma"]), Is.EqualTo(8));
            Assert.That(D(SkyFrameOfTrack(day, 1)["gamma"]), Is.Not.EqualTo(8));
        }

        [Test]
        public void TheWaterRulesOverrideTheWaterFrames()
        {
            OSDMap day = ScriptEnvironmentRules.Apply(DefaultEnvironments.DefaultDayCycle(), Overrides(-1, Parse(EnvironmentRule.WATER_BLUR_MULTIPLIER, 0.4f)));

            Assert.That(D(WaterFrame(day)["blur_multiplier"]), Is.EqualTo(0.4));
        }

        [Test]
        public void TheLayeredDayIsStillAValidDayCycle()
        {
            OSDMap overrides = Overrides(-1, Parse(EnvironmentRule.SKY_GAMMA, 7f, EnvironmentRule.WATER_BLUR_MULTIPLIER, 0.4f));
            overrides = ScriptEnvironmentRules.Merge(overrides, 2, Parse(EnvironmentRule.SKY_GAMMA, 8f));

            OSDMap day = ScriptEnvironmentRules.Apply(TwoSkyTracksDay(), overrides);

            SettingsCheck check = SettingsAsset.CheckParsed(day);
            Assert.That(check.Ok, Is.True, check.Error);
            Assert.That(check.Kind, Is.EqualTo(SettingsKind.DayCycle));
            Assert.That(((OSDMap)day["frames"]).Count, Is.LessThanOrEqualTo(SettingsAsset.MaxFrames));
        }

        [Test]
        public void TheGlowKeepsTheFramesOwnUnusedMiddleNumber()
        {
            OSDMap original = DefaultEnvironments.DefaultDayCycle();
            OSDMap firstSky = SkyFrameOfTrack(original, 1);
            ((OSDArray)firstSky["glow"])[1] = OSD.FromReal(0.75);

            OSDMap day = ScriptEnvironmentRules.Apply(original, Overrides(-1, Parse(EnvironmentRule.SKY_GLOW, 12f, 3f)));

            Assert.That(Nums(SkyFrameOfTrack(day, 1)["glow"]), Is.EqualTo(new[] { 12.0, 0.75, 3, 1 }), "the size and the focus are the script's, the other numbers (the default glow has four) the frame's");
        }

        [Test]
        public void TheHazeKeysMergeIntoTheFramesHazeAndKeepTheOnesTheScriptDidNotSet()
        {
            OSDMap original = DefaultEnvironments.DefaultDayCycle();
            double[] horizonBefore = Nums(((OSDMap)SkyFrameOfTrack(original, 1)["legacy_haze"])["blue_horizon"]);

            OSDMap day = ScriptEnvironmentRules.Apply(original, Overrides(-1, Parse(EnvironmentRule.SKY_AMBIENT, V(0.5f, 0.5f, 0.5f))));

            OSDMap haze = (OSDMap)SkyFrameOfTrack(day, 1)["legacy_haze"];
            Assert.That(Nums(haze["ambient"]), Is.EqualTo(new[] { 0.5, 0.5, 0.5 }));
            Assert.That(Nums(haze["blue_horizon"]), Is.EqualTo(horizonBefore));
        }

        [Test]
        public void NoOverridesGiveBackTheSameDay()
        {
            OSDMap original = DefaultEnvironments.DefaultDayCycle();

            OSDMap day = ScriptEnvironmentRules.Apply(original, new OSDMap());

            Assert.That(OSDParser.SerializeLLSDNotation(day), Is.EqualTo(OSDParser.SerializeLLSDNotation(original)));
        }

        // ---- reading stored text back

        [Test]
        public void StoredOverridesReadBackTheSame()
        {
            OSDMap overrides = Overrides(-1, Parse(EnvironmentRule.SKY_GAMMA, 2f, EnvironmentRule.WATER_FRESNEL, 0.3f, 0.6f, EnvironmentRule.SKY_GLOW, 5f, 1f));
            overrides = ScriptEnvironmentRules.Merge(overrides, 3, Parse(EnvironmentRule.SKY_AMBIENT, V(0.5f, 0.5f, 0.5f)));

            Assert.That(ScriptEnvironmentRules.TryLoad(ScriptEnvironmentRules.ToStoredText(overrides), out OSDMap read), Is.True);

            Assert.That(ScriptEnvironmentRules.ToStoredText(read), Is.EqualTo(ScriptEnvironmentRules.ToStoredText(overrides)));
        }

        [TestCase("not llsd at all")]
        [TestCase("[1,2,3]")]
        [TestCase("{'sky':{'7':{'gamma':r2}}}")]
        [TestCase("{'sky':{'all':{'type':'daycycle'}}}")]
        [TestCase("{'sky':{'all':{'gamma':'text'}}}")]
        [TestCase("{'sky':{'all':{'cloud_id':r5}}}")]
        [TestCase("{'water':{'blur_multiplier':{'a':1}}}")]
        [TestCase("{'other':{}}")]
        public void TextThatIsNotWhatAChangeWritesIsNotKept(string text)
        {
            Assert.That(ScriptEnvironmentRules.TryLoad(text, out OSDMap read), Is.False);
            Assert.That(read == null || ScriptEnvironmentRules.IsEmpty(read), Is.True);
        }

        [Test]
        public void AStoredNumberOutsideARangeIsClampedWhenReadBack()
        {
            Assert.That(ScriptEnvironmentRules.TryLoad("{'sky':{'all':{'gamma':r500}}}", out OSDMap read), Is.True);

            Assert.That(D(((OSDMap)((OSDMap)read["sky"])["all"])["gamma"]), Is.EqualTo(20), "the same limits as when it was made");
        }

        [Test]
        public void StoredTextThatIsHugeOrDeepIsNotKept()
        {
            Assert.That(ScriptEnvironmentRules.TryLoad(new string('[', 10000) + new string(']', 10000), out _), Is.False);
            Assert.That(ScriptEnvironmentRules.TryLoad("{'sky':{'all':{'gamma':r2}}}" + new string(' ', 600 * 1024), out _), Is.False);
        }
    }
}
