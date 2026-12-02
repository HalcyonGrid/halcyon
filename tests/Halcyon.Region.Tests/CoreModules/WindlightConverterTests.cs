using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Halcyon.Region.CoreModules.World.LightShare;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// A region's Windlight settings made into an EEP day cycle once (handoff brief 16 item 4). The stored row is the form a Windlight viewer posts to the legacy capability
    /// (<c>Fixtures/windlight-region-row.llsd.xml</c>: three skies, five keyframes, one of which names a sky the message lacks, and a water; written from the documented legacy format, with the
    /// values of the old default environment, not copied from a production grid).
    /// </summary>
    [TestFixture]
    public class WindlightConverterTests
    {
        private static string Row([CallerFilePath] string thisFile = "")
        {
            return File.ReadAllText(Path.Combine(Path.GetDirectoryName(thisFile), "..", "Fixtures", "windlight-region-row.llsd.xml"));
        }

        private static OSDMap Converted(out WindlightResult result)
        {
            result = WindlightConverter.Convert(Row());
            Assert.That(result.Error, Is.Null);
            return result.DayCycle;
        }

        [Test]
        public void ARealStoredRowBecomesAValidDayCycleOfTheSameSkiesAndKeyframes()
        {
            OSDMap day = Converted(out WindlightResult result);

            Assert.That(SettingsAsset.CheckParsed(OSDParser.DeserializeLLSDNotation(SettingsAsset.ToStoredText(day))).Ok, Is.True, "what is stored is what the validator accepts");
            OSDMap frames = (OSDMap)day["frames"];
            Assert.That(frames.Keys.OrderBy(k => k), Is.EqualTo(new[] { "sky:Dusk", "sky:Midday", "sky:Midnight", "water:Region Water" }));

            OSDArray tracks = (OSDArray)day["tracks"];
            OSDArray sky = (OSDArray)tracks[1];
            Assert.That(sky.Select(k => ((OSDMap)k)["key_keyframe"].AsReal()), Is.EqualTo(new[] { 0.0, 0.25, 0.5, 0.75 }), "the keyframe that named a missing sky is dropped, the others keep their times");
            Assert.That(sky.Select(k => ((OSDMap)k)["key_name"].AsString()), Is.EqualTo(new[] { "sky:Midnight", "sky:Dusk", "sky:Midday", "sky:Dusk" }));
            Assert.That(((OSDArray)tracks[0]).Count, Is.EqualTo(1));
            Assert.That(result.Notes.Any(n => n.Contains("does not hold")), Is.True, "and the operator is told");
        }

        [Test]
        public void ASkyIsTranslatedByTheViewersRules()
        {
            OSDMap midday = (OSDMap)((OSDMap)Converted(out _)["frames"])["sky:Midday"];

            Assert.That(midday["gamma"].AsReal(), Is.EqualTo(1.0), "a one-element vector becomes a number");
            Assert.That(midday["cloud_scale"].AsReal(), Is.EqualTo(0.42));
            Assert.That(midday["cloud_shadow"].AsReal(), Is.EqualTo(0.27));
            Assert.That(midday["max_y"].AsReal(), Is.EqualTo(1605));
            Assert.That(((OSDArray)midday["cloud_color"]).Count, Is.EqualTo(3), "a colour is three components");
            Assert.That(((OSDArray)midday["sunlight_color"]).Count, Is.EqualTo(4));

            OSDMap haze = (OSDMap)midday["legacy_haze"];
            Assert.That(haze["haze_horizon"].AsReal(), Is.EqualTo(0.19));
            Assert.That(haze["haze_density"].AsReal(), Is.EqualTo(0.7));
            Assert.That(haze["density_multiplier"].AsReal(), Is.EqualTo(0.00018).Within(1e-9));
            Assert.That(((OSDArray)haze["blue_horizon"]).Select(x => x.AsReal()), Is.EqualTo(new[] { 0.49548, 0.49548, 0.64 }));
            Assert.That(((OSDArray)haze["ambient"]).Count, Is.EqualTo(3));

            OSDMap midnight = (OSDMap)((OSDMap)Converted(out _)["frames"])["sky:Midnight"];
            Assert.That(midnight["star_brightness"].AsReal(), Is.EqualTo(375), "the star brightness (0 to 2) is multiplied by 250");
        }

        [Test]
        public void TheCloudScrollRateIsStoredTenHigherAndZeroedWhereTheEnableFlagIsOff()
        {
            OSDMap frames = (OSDMap)Converted(out _)["frames"];

            // Dusk: rates 10.5 and 9.8, the flags on and off.
            OSDArray dusk = (OSDArray)((OSDMap)frames["sky:Dusk"])["cloud_scroll_rate"];
            Assert.That(dusk[0].AsReal(), Is.EqualTo(0.5).Within(1e-9));
            Assert.That(dusk[1].AsReal(), Is.EqualTo(0.0), "off: zero, whatever the rate was");

            // Midnight: no flag turned on: both zero. The middle sky had them off as well.
            OSDArray midday = (OSDArray)((OSDMap)frames["sky:Midday"])["cloud_scroll_rate"];
            Assert.That(midday.Select(x => x.AsReal()), Is.EqualTo(new[] { 0.0, 0.0 }));
        }

        private static (double x, double y, double z) Direction(OSDArray q)
        {
            double x = q[0].AsReal(), y = q[1].AsReal(), z = q[2].AsReal(), w = q[3].AsReal();
            return (1 - 2 * (y * y + z * z), 2 * (x * y + w * z), 2 * (x * z - w * y));
        }

        [Test]
        public void TheSunComesFromTheEastAndSunAnglesAndTheMoonIsOppositeIt()
        {
            OSDMap frames = (OSDMap)Converted(out _)["frames"];

            // Midday: east angle 0, sun angle 1.57 (a quarter turn): the sun is straight up.
            OSDMap midday = (OSDMap)frames["sky:Midday"];
            var sun = Direction((OSDArray)midday["sun_rotation"]);
            var moon = Direction((OSDArray)midday["moon_rotation"]);
            Assert.That(sun.z, Is.EqualTo(Math.Sin(1.57)).Within(1e-5));
            Assert.That(moon.z, Is.EqualTo(-sun.z).Within(1e-5), "the moon opposite the sun");
            Assert.That(sun.x * moon.x + sun.y * moon.y + sun.z * moon.z, Is.EqualTo(-1.0).Within(1e-5));

            // Midnight: east angle 0.5 is counter-clockwise -0.5 (the viewers read the east angle clockwise); sun angle 4.71 puts it under the world.
            var below = Direction((OSDArray)((OSDMap)frames["sky:Midnight"])["sun_rotation"]);
            Assert.That(below.z, Is.EqualTo(Math.Sin(4.71)).Within(1e-5));
            Assert.That(below.y, Is.EqualTo(Math.Sin(-0.5) * Math.Cos(4.71)).Within(1e-5), "azimuth is minus the east angle");
        }

        [Test]
        public void TheWaterIsTranslatedKeyForKey()
        {
            OSDMap water = (OSDMap)((OSDMap)Converted(out _)["frames"])["water:Region Water"];

            Assert.That(water["blur_multiplier"].AsReal(), Is.EqualTo(0.04));
            Assert.That(water["fresnel_offset"].AsReal(), Is.EqualTo(0.5));
            Assert.That(water["fresnel_scale"].AsReal(), Is.EqualTo(0.4));
            Assert.That(water["scale_above"].AsReal(), Is.EqualTo(0.03));
            Assert.That(water["scale_below"].AsReal(), Is.EqualTo(0.2));
            Assert.That(water["underwater_fog_mod"].AsReal(), Is.EqualTo(0.25));
            Assert.That(water["water_fog_density"].AsReal(), Is.EqualTo(16.0), "copied as the viewers copy it");
            Assert.That(((OSDArray)water["water_fog_color"]).Select(x => x.AsReal()), Is.EqualTo(new[] { 0.0157, 0.14902, 0.25098 }), "the fourth component is dropped");
            Assert.That(((OSDArray)water["wave1_direction"]).Select(x => x.AsReal()), Is.EqualTo(new[] { 1.05, -0.42 }));
            Assert.That(water["normal_map"].AsUUID(), Is.EqualTo(DefaultEnvironments.WaterNormalMap), "the row names the id a viewer has built in for its default water, which Halcyon does not serve: it becomes Halcyon's own normal map");
            Assert.That(water["type"].AsString(), Is.EqualTo("water"));
        }

        [Test]
        public void AnotherNormalMapThePathNamesIsKeptAsItIs()
        {
            // Only the one id a viewer has built in is swapped (an exact id, not a guess); a normal map a region chose for itself is the region's.
            const string Viewers = "822ded49-9a6c-f61c-cb89-6df54f42cdf4", Chosen = "7c9d3a40-5b1e-4f6a-9c2d-8e1f0a3b5d77";
            Assert.That(Row(), Does.Contain(Viewers), "the fixture's row names the viewer's default water");
            WindlightResult result = WindlightConverter.Convert(Row().Replace(Viewers, Chosen));
            Assert.That(result.Error, Is.Null);
            OSDMap water = (OSDMap)((OSDMap)result.DayCycle["frames"])["water:Region Water"];
            Assert.That(water["normal_map"].AsUUID().ToString(), Is.EqualTo(Chosen));
        }

        [Test]
        public void WhatWindlightDoesNotHaveTakesTheDefaultSkysValue()
        {
            OSDMap sky = (OSDMap)((OSDMap)Converted(out _)["frames"])["sky:Midday"];
            Assert.That(sky["cloud_id"].AsUUID(), Is.EqualTo(DefaultEnvironments.CloudTexture));
            Assert.That(sky["planet_radius"].AsReal(), Is.EqualTo(6360));
            Assert.That(((OSDArray)sky["mie_config"]).Count, Is.EqualTo(1));
        }

        [Test]
        public void ADayWithNoUsableKeyframeUsesTheFirstSkyAllDay()
        {
            string text = Row().Replace("<string>Midnight</string>", "<string>Gone</string>").Replace("<string>Dusk</string>", "<string>Gone</string>")
                .Replace("<string>Midday</string>", "<string>Gone</string>").Replace("<string>Sunrise Glow</string>", "<string>Gone</string>");
            WindlightResult result = WindlightConverter.Convert(text);
            Assert.That(result.Ok, Is.True, result.Error);
            Assert.That(((OSDArray)((OSDArray)result.DayCycle["tracks"])[1]).Count, Is.EqualTo(1));
            Assert.That(result.Notes.Any(n => n.Contains("first sky")), Is.True);
        }

        [Test]
        public void ASkyWithNoAnglesTakesItsSunFromLightnormAndNothingAtAllTakesTheDefault()
        {
            string text = Row().Replace("<key>east_angle</key>", "<key>east_angle_gone</key>");
            WindlightResult result = WindlightConverter.Convert(text);
            Assert.That(result.Ok, Is.True, result.Error);
            Assert.That(result.Notes.Count(n => n.Contains("lightnorm")), Is.EqualTo(3));
            // lightnorm (0, 0.9127, -0.4086): the sun is below the horizon, to the north.
            var d = Direction((OSDArray)((OSDMap)((OSDMap)result.DayCycle["frames"])["sky:Midday"])["sun_rotation"]);
            Assert.That(d.z, Is.EqualTo(-0.4086).Within(1e-4));
            Assert.That(d.y, Is.EqualTo(0.9127).Within(1e-4));
        }

        [TestCase("")]
        [TestCase("not llsd at all")]
        [TestCase("<llsd><array/></llsd>")]
        [TestCase("<llsd><array><map/><array/><map/></array></llsd>")]
        [TestCase("<llsd><map><key>a</key><string>b</string></map></llsd>")]
        public void ARowThatIsNotALegacyEnvironmentIsRefusedWithAReasonAndNoDayCycle(string text)
        {
            WindlightResult result = WindlightConverter.Convert(text);
            Assert.That(result.Ok, Is.False);
            Assert.That(result.DayCycle, Is.Null);
            Assert.That(result.Error, Is.Not.Empty);
        }

        [Test]
        public void ARowThatNestsLikeABombIsRefusedBeforeItIsParsed()
        {
            WindlightResult result = WindlightConverter.Convert("<llsd>" + string.Concat(Enumerable.Repeat("<array>", 5000)) + string.Concat(Enumerable.Repeat("</array>", 5000)) + "</llsd>");
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Error, Does.Contain("nest"));
        }

        [Test]
        public void ANumberOutsideTheViewersRangeIsClampedNotRefused()
        {
            string text = Row().Replace("<real>1605</real>", "<real>999999</real>");
            WindlightResult result = WindlightConverter.Convert(text);
            Assert.That(result.Ok, Is.True, result.Error);
            Assert.That(((OSDMap)((OSDMap)result.DayCycle["frames"])["sky:Midday"])["max_y"].AsReal(), Is.EqualTo(10000), "the viewers' own range");
        }


    }
}
