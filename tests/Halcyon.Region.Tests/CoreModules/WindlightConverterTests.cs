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
            Assert.That(water["normal_map"].AsUUID(), Is.EqualTo(DefaultEnvironments.WaterNormalMap));
            Assert.That(water["type"].AsString(), Is.EqualTo("water"));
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


        #region EEP back to the legacy shape (review L1)

        private static OSDArray Legacy(OSDMap day, UUID region)
        {
            string text = WindlightConverter.ToLegacy(day, region);
            Assert.That(WindlightConverter.Convert(text).Ok, Is.True, "what a legacy viewer is handed is something this converter itself reads again");
            return (OSDArray)OSDParser.DeserializeLLSDXml(text);
        }

        private static double[] Direction(OSD rotation)
        {
            // The direction a rotation turns the x axis to.
            double[] q = ((OSDArray)rotation).Select(x => x.AsReal()).ToArray();
            double x0 = q[0], y = q[1], z = q[2], w = q[3];
            return new[] { 1 - 2 * (y * y + z * z), 2 * (x0 * y + w * z), 2 * (x0 * z - w * y) };
        }

        [Test]
        public void ARegionsDayIsAnsweredToALegacyViewerAsTheSkiesAndKeyframesOfItsGroundTrackAndItsWater()
        {
            UUID region = UUID.Random();
            OSDMap day = Converted(out _);

            OSDArray legacy = Legacy(day, region);

            Assert.That(((OSDMap)legacy[0])["regionID"].AsUUID(), Is.EqualTo(region));
            Assert.That(((OSDArray)legacy[1]).Select(k => ((OSDArray)k)[0].AsReal()), Is.EqualTo(new[] { 0.0, 0.25, 0.5, 0.75 }));
            Assert.That(((OSDArray)legacy[1]).Select(k => ((OSDArray)k)[1].AsString()), Is.EqualTo(new[] { "Midnight", "Dusk", "Midday", "Dusk" }), "names without the frame prefix");
            OSDMap skies = (OSDMap)legacy[2];
            Assert.That(skies.Keys.OrderBy(k => k), Is.EqualTo(new[] { "Dusk", "Midday", "Midnight" }));
            Assert.That(legacy[3], Is.InstanceOf<OSDMap>());
        }

        [Test]
        public void ALegacySkySurvivesTheTripThroughEepWithTheSameValuesWhereTheyAreCarried()
        {
            OSDMap day = Converted(out _);
            OSDMap original = (OSDMap)((OSDArray)OSDParser.DeserializeLLSDXml(Row()))[2];

            OSDMap skies = (OSDMap)Legacy(day, UUID.Random())[2];
            OSDMap before = (OSDMap)original["Midday"], after = (OSDMap)skies["Midday"];
            OSDMap eep = (OSDMap)((OSDMap)day["frames"])["sky:Midday"];

            foreach (string vector in new[] { "ambient", "blue_density", "blue_horizon", "cloud_color", "cloud_pos_density1", "cloud_pos_density2", "glow", "sunlight_color" })
            {
                // The EEP form clamps the cloud position and density to the viewers' ranges when it is made (the Windlight value 1.68841 is 1 there): back is what EEP held.
                OSDArray b = vector.StartsWith("cloud_pos") ? (OSDArray)eep[vector] : (OSDArray)before[vector], a = (OSDArray)after[vector];
                Assert.That(a.Count, Is.EqualTo(4), vector + " is a four-component colour in the legacy form");
                for (int i = 0; i < 3; i++)
                    Assert.That(a[i].AsReal(), Is.EqualTo(b[i].AsReal()).Within(1e-9), vector + "[" + i + "]");
            }
            foreach (string scalar in new[] { "cloud_scale", "cloud_shadow", "density_multiplier", "distance_multiplier", "gamma", "haze_density", "haze_horizon", "max_y" })
            {
                Assert.That(((OSDArray)after[scalar])[0].AsReal(), Is.EqualTo(((OSDArray)before[scalar])[0].AsReal()).Within(1e-9), scalar);
                Assert.That(((OSDArray)after[scalar]).Count, Is.EqualTo(4), scalar + " is a vector whose first element is the value");
            }
            Assert.That(after["star_brightness"].AsReal(), Is.EqualTo(before["star_brightness"].AsReal()).Within(1e-9));
            Assert.That(((OSDArray)after["cloud_scroll_rate"])[0].AsReal(), Is.EqualTo(10.0).Within(1e-9), "scroll is stored 10 higher; this sky had it off, so the rate is not carried");
            Assert.That(((OSDArray)after["enable_cloud_scroll"]).Select(f => f.AsBoolean()), Is.EqualTo(new[] { false, false }));
        }

        [Test]
        public void ASkysSunIsTheSameDirectionAfterTheTripEvenWhenItsAnglesAreWrittenAnotherWay()
        {
            OSDMap day = Converted(out _);
            OSDMap frames = (OSDMap)day["frames"];
            string legacyText = WindlightConverter.ToLegacy(day, UUID.Random());
            OSDMap back = (OSDMap)WindlightConverter.Convert(legacyText).DayCycle["frames"];
            OSDMap skies = (OSDMap)((OSDArray)OSDParser.DeserializeLLSDXml(legacyText))[2];

            foreach (string name in new[] { "Midnight", "Dusk", "Midday" })
            {
                double[] want = Direction(((OSDMap)frames["sky:" + name])["sun_rotation"]);
                double[] got = Direction(((OSDMap)back["sky:" + name])["sun_rotation"]);
                for (int i = 0; i < 3; i++)
                    Assert.That(got[i], Is.EqualTo(want[i]).Within(1e-3), name + " sun, axis " + i);
                Assert.That(((OSDMap)skies[name])["east_angle"].AsReal(), Is.InRange(0, 2 * Math.PI), "east angle is in 0 to 2 pi as Windlight keeps it");
                Assert.That(((OSDMap)skies[name])["sun_angle"].AsReal(), Is.InRange(0, 2 * Math.PI));
            }
        }

        [Test]
        public void TheWaterIsTheWaterTracksAndIsTranslatedBack()
        {
            OSDMap legacyWater = (OSDMap)Legacy(Converted(out _), UUID.Random())[3];
            OSDMap original = (OSDMap)((OSDArray)OSDParser.DeserializeLLSDXml(Row()))[3];

            Assert.That(legacyWater["waterFogDensity"].AsReal(), Is.EqualTo(original["waterFogDensity"].AsReal()));
            Assert.That(legacyWater["blurMultiplier"].AsReal(), Is.EqualTo(original["blurMultiplier"].AsReal()).Within(1e-9));
            Assert.That(((OSDArray)legacyWater["waterFogColor"]).Select(x => x.AsReal()).Take(3), Is.EqualTo(((OSDArray)original["waterFogColor"]).Select(x => x.AsReal()).Take(3)));
            Assert.That(((OSDArray)legacyWater["wave1Dir"]).Select(x => x.AsReal()), Is.EqualTo(((OSDArray)original["wave1Dir"]).Select(x => x.AsReal())));
            Assert.That(legacyWater["normalMap"].AsUUID(), Is.EqualTo(original["normalMap"].AsUUID()));
        }

        [Test]
        public void ADefaultOrHandMadeDayWithSeveralSkyTracksAnswersWithTheGroundTrackAndANameForEveryFrame()
        {
            OSDMap day = DefaultEnvironments.DefaultDayCycle();

            OSDArray legacy = Legacy(day, UUID.Random());

            OSDArray ground = (OSDArray)((OSDArray)day["tracks"])[1];
            Assert.That(((OSDArray)legacy[1]).Count, Is.EqualTo(ground.Count));
            foreach (OSD keyframe in (OSDArray)legacy[1])
                Assert.That(((OSDMap)legacy[2]).ContainsKey(((OSDArray)keyframe)[1].AsString()), Is.True, "every keyframe names a sky the answer holds");
        }

        [Test]
        public void TwoFramesThatWouldGetTheSameLegacyNameStayTwoSkies()
        {
            OSDMap day = DefaultEnvironments.DefaultDayCycle();
            OSDMap frames = (OSDMap)day["frames"];
            OSDArray track = (OSDArray)((OSDArray)day["tracks"])[1];
            frames["sky:Same"] = DefaultEnvironments.ClearDaySky();
            frames["Same"] = DefaultEnvironments.ClearDaySky();
            track.Add(new OSDMap { ["key_keyframe"] = OSD.FromReal(0.9), ["key_name"] = OSD.FromString("sky:Same") });
            track.Add(new OSDMap { ["key_keyframe"] = OSD.FromReal(0.95), ["key_name"] = OSD.FromString("Same") });

            OSDArray legacy = Legacy(day, UUID.Random());

            string[] names = ((OSDArray)legacy[1]).Select(k => ((OSDArray)k)[1].AsString()).ToArray();
            Assert.That(names[^1], Is.Not.EqualTo(names[^2]));
            Assert.That(((OSDMap)legacy[2]).ContainsKey(names[^1]) && ((OSDMap)legacy[2]).ContainsKey(names[^2]), Is.True);
        }

        #endregion
    }
}
