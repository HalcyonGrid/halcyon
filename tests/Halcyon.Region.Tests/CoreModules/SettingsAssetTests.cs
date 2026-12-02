using System;
using System.Linq;
using System.Text;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.LightShare;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// What a settings asset is held to before it is stored (handoff brief 16): the size, the nesting and the format are measured on the bytes before any parser runs, the
    /// document must be a sky, a water or a day cycle with the keys a viewer reads, numbers are clamped as the viewers clamp them, and nothing that is not finite is let in.
    /// </summary>
    [TestFixture]
    public class SettingsAssetTests
    {
        private static byte[] Notation(OSD value, bool header = true)
        {
            return Encoding.UTF8.GetBytes((header ? "<? llsd/notation ?>\n" : string.Empty) + OSDParser.SerializeLLSDNotation(value));
        }

        private static OSDMap Sky() { return DefaultEnvironments.ClearDaySky(); }

        private static OSDMap Water() { return DefaultEnvironments.CalmWater(); }

        [Test]
        public void TheThreeDefaultsAreValidAndAreOfTheKindTheirIdSays()
        {
            foreach (SettingsKind kind in new[] { SettingsKind.Sky, SettingsKind.Water, SettingsKind.DayCycle })
            {
                SettingsCheck check = SettingsAsset.Check(DefaultEnvironments.AssetBytesOf(kind));
                Assert.That(check.Error, Is.Null, kind.ToString());
                Assert.That(check.Kind, Is.EqualTo(kind));
                Assert.That(check.Name, Is.EqualTo(DefaultEnvironments.AssetNameOf(kind)));
            }
        }

        [Test]
        public void ADocumentIsAcceptedInNotationWithOrWithoutTheViewersHeaderAndInXml()
        {
            Assert.That(SettingsAsset.Check(Notation(Water())).Ok, Is.True, "the viewer's own: a header line and notation");
            Assert.That(SettingsAsset.Check(Notation(Water(), header: false)).Ok, Is.True, "notation alone");
            Assert.That(SettingsAsset.Check(Encoding.UTF8.GetBytes(OSDParser.SerializeLLSDXmlString(Water()))).Ok, Is.True, "XML");
            Assert.That(SettingsAsset.Check(Encoding.UTF8.GetBytes("<? LLSD/XML ?>\n" + OSDParser.SerializeLLSDXmlString(Water()))).Ok, Is.True, "XML after the viewer's header");
        }

        [Test]
        public void ACheckedDocumentIsChangedByAnotherCheckNoMore()
        {
            foreach (SettingsKind kind in new[] { SettingsKind.Sky, SettingsKind.Water, SettingsKind.DayCycle })
            {
                OSDMap once = SettingsAsset.Check(DefaultEnvironments.AssetBytesOf(kind)).Settings;
                OSDMap twice = SettingsAsset.Check(Notation(once)).Settings;
                Assert.That(OSDParser.SerializeLLSDNotation(twice), Is.EqualTo(OSDParser.SerializeLLSDNotation(once)), kind.ToString());
            }
        }

        [Test]
        public void BinaryEmptyAndNotUtf8AreRefused()
        {
            Assert.That(SettingsAsset.Check(Encoding.UTF8.GetBytes("<? LLSD/Binary ?>\n{}")).Error, Does.Contain("format"));
            Assert.That(SettingsAsset.Check(new byte[0]).Ok, Is.False);
            Assert.That(SettingsAsset.Check((byte[])null).Ok, Is.False);
            Assert.That(SettingsAsset.Check(new byte[] { 0xff, 0xfe, 0xfd, 0x80 }).Error, Does.Contain("UTF-8"));
            Assert.That(SettingsAsset.Check("   ").Ok, Is.False);
        }

        [Test]
        public void ADocumentOverTheSizeLimitIsRefusedBeforeItIsParsed()
        {
            byte[] big = Encoding.UTF8.GetBytes("<? llsd/notation ?>\n{'name':'" + new string('x', 600 * 1024) + "'}");
            SettingsCheck check = SettingsAsset.Check(big);
            Assert.That(check.Ok, Is.False);
            Assert.That(check.Error, Does.Contain("larger than"));
        }

        [Test]
        public void TheLibrarysOwnParsersRefuseAnAbsurdNestingToo()
        {
            // The guard is defence in depth, not the only thing between a hostile document and the stack: this is what the library does with the same input.
            string notation = new string('[', 100000) + new string(']', 100000);
            Assert.That(() => OSDParser.DeserializeLLSDNotation(notation), Throws.Exception.Message.Contains("nesting"));
            string xml = "<llsd>" + string.Concat(System.Linq.Enumerable.Repeat("<array>", 100000)) + string.Concat(System.Linq.Enumerable.Repeat("</array>", 100000)) + "</llsd>";
            Assert.That(() => OSDParser.DeserializeLLSDXml(xml), Throws.Exception.Message.Contains("nesting"));
        }

        [TestCase(100000)]
        [TestCase(17)]
        public void DeeplyNestedNotationIsRefusedWithoutBeingParsed(int depth)
        {
            // The refusal comes from counting the brackets, before the library's parsers (which have a depth guard of their own: the next test) are asked.
            string hostile = new string('[', depth) + new string(']', depth);
            SettingsCheck check = SettingsAsset.Check(Encoding.UTF8.GetBytes(hostile));
            Assert.That(check.Ok, Is.False);
            Assert.That(check.Error, Does.Contain("nest"));
        }

        [Test]
        public void DeeplyNestedXmlIsRefusedWithoutBeingParsed()
        {
            string hostile = "<llsd>" + string.Concat(Enumerable.Repeat("<array>", 15000)) + string.Concat(Enumerable.Repeat("</array>", 15000)) + "</llsd>";
            SettingsCheck check = SettingsAsset.Check(Encoding.UTF8.GetBytes(hostile));
            Assert.That(check.Ok, Is.False);
            Assert.That(check.Error, Does.Contain("nest"));
        }

        [Test]
        public void BracketsInsideQuotedTextAndSizedStringsAreNotNesting()
        {
            OSDMap water = Water();
            water["name"] = OSD.FromString(new string('[', 40) + " not nesting " + new string('{', 40));
            SettingsCheck check = SettingsAsset.Check(Notation(water));
            Assert.That(check.Ok, Is.True, check.Error);

            // A sized string holds its length in bytes, brackets and quotes included.
            string sized = "{'type':'water','name':s(11)\"[[[[ ' ]]]]\",'blur_multiplier':r0.04}";
            Assert.That(LlsdGuard.TryRead(Encoding.UTF8.GetBytes(sized), 1024, out string body, out bool xml, out string error), Is.True, error);
        }

        [Test]
        public void AnXmlDocumentTypeOrEntityIsRefused()
        {
            string xml = "<?xml version=\"1.0\"?><!DOCTYPE llsd [<!ENTITY a \"aaaa\">]><llsd><map><key>type</key><string>&a;</string></map></llsd>";
            SettingsCheck check = SettingsAsset.Check(Encoding.UTF8.GetBytes(xml));
            Assert.That(check.Ok, Is.False);
            Assert.That(check.Error, Does.Contain("XML features"));
        }

        [Test]
        public void GarbageAndUnbalancedTextAreRefusedWithAReasonThatNamesNothingOfIt()
        {
            foreach (string garbage in new[] { "{'type':'sky'", "]]", "[1,2,3]", "'just a string'", "{'type':'weather'}", "{}", "<llsd><map></llsd>", "\"unterminated" })
            {
                SettingsCheck check = SettingsAsset.Check(Encoding.UTF8.GetBytes(garbage));
                Assert.That(check.Ok, Is.False, garbage);
                Assert.That(check.Error, Does.Not.Contain("weather").And.Not.Contain("unterminated"), "the reason says nothing of the input");
            }
        }

        [Test]
        public void ARequiredKeyOfTheWrongTypeOrMissingRefusesTheDocument()
        {
            OSDMap noSunlight = Sky();
            noSunlight.Remove("sunlight_color");
            Assert.That(SettingsAsset.Check(Notation(noSunlight)).Error, Does.Contain("sunlight_color is missing"));

            OSDMap wrongType = Sky();
            wrongType["gamma"] = OSD.FromString("bright");
            Assert.That(SettingsAsset.Check(Notation(wrongType)).Error, Does.Contain("gamma is not a number"));

            OSDMap shortVector = Water();
            shortVector["water_fog_color"] = new OSDArray { OSD.FromReal(0.1) };
            Assert.That(SettingsAsset.Check(Notation(shortVector)).Error, Does.Contain("water_fog_color"));

            OSDMap badId = Water();
            badId["normal_map"] = OSD.FromString("not an id");
            Assert.That(SettingsAsset.Check(Notation(badId)).Error, Does.Contain("normal_map"));

            OSDMap zeroRotation = Sky();
            zeroRotation["sun_rotation"] = new OSDArray { OSD.FromReal(0), OSD.FromReal(0), OSD.FromReal(0), OSD.FromReal(0) };
            Assert.That(SettingsAsset.Check(Notation(zeroRotation)).Error, Does.Contain("sun_rotation"));
        }

        [Test]
        public void ANumberThatIsNotFiniteRefusesTheDocument()
        {
            foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            {
                OSDMap water = Water();
                water["fresnel_scale"] = OSD.FromReal(bad);
                Assert.That(SettingsAsset.CheckParsed(water).Error, Does.Contain("finite"), bad.ToString());
            }
        }

        [Test]
        public void ANumberOutsideItsRangeIsClampedAsTheViewersClampIt()
        {
            OSDMap water = Water();
            water["blur_multiplier"] = OSD.FromReal(9);
            water["water_fog_color"] = new OSDArray { OSD.FromReal(-2), OSD.FromReal(0.5), OSD.FromReal(7) };
            OSDMap checkedWater = SettingsAsset.Check(Notation(water)).Settings;

            Assert.That(checkedWater["blur_multiplier"].AsReal(), Is.EqualTo(0.5));
            OSDArray fog = (OSDArray)checkedWater["water_fog_color"];
            Assert.That(new[] { fog[0].AsReal(), fog[1].AsReal(), fog[2].AsReal() }, Is.EqualTo(new[] { 0.0, 0.5, 1.0 }));
        }

        [Test]
        public void ARotationIsNormalisedAndAnIdGivenAsTextIsAnId()
        {
            OSDMap sky = Sky();
            sky["sun_rotation"] = new OSDArray { OSD.FromReal(0), OSD.FromReal(0), OSD.FromReal(0), OSD.FromReal(4) };
            sky["bloom_id"] = OSD.FromString(DefaultEnvironments.BloomTexture.ToString());
            OSDMap checkedSky = SettingsAsset.Check(Notation(sky)).Settings;

            Assert.That(((OSDArray)checkedSky["sun_rotation"])[3].AsReal(), Is.EqualTo(1.0).Within(1e-9));
            Assert.That(checkedSky["bloom_id"].Type, Is.EqualTo(OSDType.UUID));
        }

        [Test]
        public void TheAtmosphereKeysAnOlderViewersAssetLacksAreFilledIn()
        {
            OSDMap sky = Sky();
            foreach (string key in new[] { "planet_radius", "sky_bottom_radius", "sky_top_radius", "sun_arc_radians", "rayleigh_config", "mie_config", "absorption_config" })
                sky.Remove(key);

            OSDMap filled = SettingsAsset.Check(Notation(sky)).Settings;
            Assert.That(filled["planet_radius"].AsReal(), Is.EqualTo(6360));
            Assert.That(((OSDArray)filled["mie_config"]).Count, Is.EqualTo(1));
            Assert.That(((OSDArray)filled["absorption_config"]).Count, Is.EqualTo(2));
        }

        [Test]
        public void AKeyTheViewersDoNotKnowIsKeptOnlyWhenItIsSmall()
        {
            OSDMap sky = Sky();
            sky["future_number"] = OSD.FromReal(1.5);
            sky["future_map"] = new OSDMap { ["a"] = OSD.FromInteger(1) };
            sky["hash"] = OSD.FromInteger(12345);
            sky["future_text"] = OSD.FromString(new string('x', 1000));
            OSDMap checkedSky = SettingsAsset.Check(Notation(sky)).Settings;

            Assert.That(checkedSky.ContainsKey("future_number"), Is.True);
            Assert.That(checkedSky.ContainsKey("future_map"), Is.False, "a map is dropped");
            Assert.That(checkedSky.ContainsKey("hash"), Is.False, "the viewer computes its own");
            Assert.That(checkedSky.ContainsKey("future_text"), Is.False, "a long text is dropped");
        }

        [Test]
        public void ANameIsStrippedOfControlCharactersAndCutToItsLength()
        {
            OSDMap water = Water();
            water["name"] = OSD.FromString("Line\u0007\nbreak " + new string('z', 200));
            string name = SettingsAsset.Check(Notation(water)).Name;
            Assert.That(name, Does.StartWith("Linebreak "));
            Assert.That(name.Length, Is.LessThanOrEqualTo(SettingsAsset.MaxNameLength));
        }

        private static OSDMap TinyDay()
        {
            OSDMap sky = Sky();
            OSDMap water = Water();
            return new OSDMap
            {
                ["type"] = OSD.FromString("daycycle"),
                ["name"] = OSD.FromString("Tiny"),
                ["tracks"] = new OSDArray
                {
                    new OSDArray { new OSDMap { ["key_keyframe"] = OSD.FromReal(0), ["key_name"] = OSD.FromString("w") } },
                    new OSDArray { new OSDMap { ["key_keyframe"] = OSD.FromReal(0), ["key_name"] = OSD.FromString("s") } },
                },
                ["frames"] = new OSDMap { ["s"] = sky, ["w"] = water },
            };
        }

        [Test]
        public void ADayCycleNeedsAWaterAndASkyKeyframeThatNameFramesOfTheRightKind()
        {
            Assert.That(SettingsAsset.Check(Notation(TinyDay())).Ok, Is.True);

            OSDMap noWater = TinyDay();
            ((OSDArray)noWater["tracks"])[0] = new OSDArray();
            Assert.That(SettingsAsset.Check(Notation(noWater)).Error, Does.Contain("no water"));

            OSDMap noSky = TinyDay();
            ((OSDArray)noSky["tracks"])[1] = new OSDArray();
            Assert.That(SettingsAsset.Check(Notation(noSky)).Error, Does.Contain("no sky"));

            OSDMap dangling = TinyDay();
            ((OSDMap)((OSDArray)((OSDArray)dangling["tracks"])[1])[0])["key_name"] = OSD.FromString("nowhere");
            Assert.That(SettingsAsset.Check(Notation(dangling)).Error, Does.Contain("frame that is not there"));

            OSDMap crossed = TinyDay();
            ((OSDMap)((OSDArray)((OSDArray)crossed["tracks"])[1])[0])["key_name"] = OSD.FromString("w");
            Assert.That(SettingsAsset.Check(Notation(crossed)).Error, Does.Contain("wrong kind of track"));

            OSDMap noName = TinyDay();
            ((OSDMap)((OSDArray)((OSDArray)noName["tracks"])[1])[0]).Remove("key_name");
            Assert.That(SettingsAsset.Check(Notation(noName)).Error, Does.Contain("names no frame"));

            OSDMap strangeFrame = TinyDay();
            ((OSDMap)strangeFrame["frames"])["x"] = new OSDMap { ["type"] = OSD.FromString("weather") };
            Assert.That(SettingsAsset.Check(Notation(strangeFrame)).Error, Does.Contain("neither a sky nor a water"));
        }

        [Test]
        public void ADayCycleWithAnEmptyWaterTrackOrAnEmptyGroundLevelSkyTrackIsRefusedAsTheViewerRefusesIt()
        {
            // LLEnvironment::recordEnvironment takes a day whose water track (0) or ground-level sky track (1) is empty as invalid, even when a higher sky track has keys.
            OSDMap skyOnlyAbove = TinyDay();
            OSDArray tracks = (OSDArray)skyOnlyAbove["tracks"];
            tracks.Add(tracks[1]);
            tracks[1] = new OSDArray();
            SettingsCheck check = SettingsAsset.Check(Notation(skyOnlyAbove));
            Assert.That(check.Ok, Is.False, "a sky on track 2 only");
            Assert.That(check.Error, Does.Contain("ground-level"));

            OSDMap noWater = TinyDay();
            ((OSDArray)noWater["tracks"])[0] = new OSDArray();
            Assert.That(SettingsAsset.Check(Notation(noWater)).Error, Does.Contain("no water"));

            OSDMap okWithAnExtraTrack = TinyDay();
            ((OSDArray)okWithAnExtraTrack["tracks"]).Add(new OSDArray());
            Assert.That(SettingsAsset.Check(Notation(okWithAnExtraTrack)).Ok, Is.True, "the higher tracks may be empty");
        }

        private static void AssertValidText(string text)
        {
            // A lone surrogate does not survive UTF-8 (or a utf8mb4 column): a strict encoder refuses it.
            Assert.That(() => new UTF8Encoding(false, true).GetBytes(text), Throws.Nothing, "a lone surrogate in " + text.Length + " characters");
        }

        [Test]
        public void ANameIsCutOnATextElementBoundaryNeverInsideASurrogatePair()
        {
            // 62 letters, then an emoji (two UTF-16 characters) that would straddle the 63rd.
            OSDMap sky = Sky();
            sky["name"] = OSD.FromString(new string('x', 62) + "\U0001F600\U0001F600");

            string name = SettingsAsset.Check(Notation(sky)).Settings["name"].AsString();

            AssertValidText(name);
            Assert.That(name.Length, Is.LessThanOrEqualTo(SettingsAsset.MaxNameLength));
            Assert.That(name, Is.EqualTo(new string('x', 62)), "the emoji that does not fit whole is left out");
        }

        [Test]
        public void ANameKeepsAWholeEmojiThatFitsAndACombiningMarkStaysWithItsLetter()
        {
            OSDMap sky = Sky();
            sky["name"] = OSD.FromString(new string('x', 59) + "\U0001F600" + "e\u0301e\u0301");

            string name = SettingsAsset.Check(Notation(sky)).Settings["name"].AsString();

            AssertValidText(name);
            Assert.That(name, Is.EqualTo(new string('x', 59) + "\U0001F600" + "e\u0301"), "63 characters: the next element, e and its accent, is two more and does not fit whole");
        }

        [Test]
        public void ANameLosesControlAndDirectionOverrideCharacters()
        {
            OSDMap sky = Sky();
            sky["name"] = OSD.FromString("Sun\u202Eset\u2066 \u2069\u0007now\u202A\u202B\u202C\u202D");

            Assert.That(SettingsAsset.Check(Notation(sky)).Settings["name"].AsString(), Is.EqualTo("Sunset now"));
        }

        [TestCase('\u200E')]
        [TestCase('\u200F')]
        [TestCase('\u061C')]
        [TestCase('\u200B')]
        [TestCase('\u200C')]
        [TestCase('\u200D')]
        [TestCase('\u2060')]
        [TestCase('\uFEFF')]
        public void AnInvisibleMarkOrZeroWidthCharacterIsRemovedFromAName(char invisible)
        {
            Assert.That(SettingsAsset.IsHiddenControl(invisible), Is.True);
            Assert.That(SettingsAsset.CleanText("Sun" + invisible + "set" + invisible, SettingsAsset.MaxNameLength), Is.EqualTo("Sunset"));
            OSDMap sky = Sky();
            sky["name"] = OSD.FromString("Sun" + invisible + "set");
            Assert.That(SettingsAsset.Check(Notation(sky)).Settings["name"].AsString(), Is.EqualTo("Sunset"));
        }

        [Test]
        public void ADayNameFromARequestIsCleanedTheSameWay()
        {
            Assert.That(SettingsAsset.CleanText("  A\u202Eday\u0000 \u2067" + new string('y', 80), SettingsAsset.MaxNameLength), Is.EqualTo("Aday " + new string('y', 58)));
            string straddle = SettingsAsset.CleanText(new string('x', 62) + "\U0001F600", SettingsAsset.MaxNameLength);
            AssertValidText(straddle);
            Assert.That(straddle.Length, Is.EqualTo(62));
        }

        [TestCase("night\u202Eevil")]
        [TestCase("night\u200Eevil")]
        [TestCase("night\u200Fevil")]
        [TestCase("night\u061Cevil")]
        [TestCase("night\u200Bevil")]
        [TestCase("night\u200Cevil")]
        [TestCase("night\u200Devil")]
        [TestCase("night\u2060evil")]
        [TestCase("night\uFEFFevil")]
        [TestCase("night\u2066x")]
        [TestCase("night\u2069")]
        [TestCase("night\tx")]
        [TestCase("night\u0085x")]
        public void AFrameNameWithAControlOrDirectionOverrideCharacterIsRefused(string frameName)
        {
            OSDMap day = TinyDay();
            OSDMap frames = (OSDMap)day["frames"];
            frames[frameName] = Sky();
            ((OSDArray)((OSDArray)day["tracks"])[1]).Add(new OSDMap { ["key_keyframe"] = OSD.FromReal(0.5), ["key_name"] = OSD.FromString(frameName) });

            SettingsCheck check = SettingsAsset.Check(Notation(day));

            Assert.That(check.Ok, Is.False);
            Assert.That(check.Error, Does.Contain("frame"));
            Assert.That(check.Error, Does.Not.Contain("evil"), "the refusal does not echo the name");
        }

        [Test]
        public void FrameNamesWithOrdinaryTextAndNonLatinLettersAreFine()
        {
            OSDMap day = TinyDay();
            OSDMap frames = (OSDMap)day["frames"];
            frames["sunset \u65e5\u672c / Ra\u00ed"] = Sky();
            ((OSDArray)((OSDArray)day["tracks"])[1]).Add(new OSDMap { ["key_keyframe"] = OSD.FromReal(0.5), ["key_name"] = OSD.FromString("sunset \u65e5\u672c / Ra\u00ed") });

            Assert.That(SettingsAsset.Check(Notation(day)).Ok, Is.True);
        }

        [Test]
        public void ADayCycleIsHeldToTheViewersTrackAndKeyframeLimits()
        {
            OSDMap tooMany = TinyDay();
            OSDArray track = (OSDArray)((OSDArray)tooMany["tracks"])[1];
            for (int i = 0; i < SettingsAsset.MaxKeyframesPerTrack; i++)
                track.Add(new OSDMap { ["key_keyframe"] = OSD.FromReal(0.5), ["key_name"] = OSD.FromString("s") });
            Assert.That(SettingsAsset.Check(Notation(tooMany)).Error, Does.Contain("at most " + SettingsAsset.MaxKeyframesPerTrack));

            OSDMap extraTracks = TinyDay();
            for (int i = 0; i < 6; i++)
                ((OSDArray)extraTracks["tracks"]).Add(new OSDArray());
            Assert.That(((OSDArray)SettingsAsset.Check(Notation(extraTracks)).Settings["tracks"]).Count, Is.EqualTo(SettingsAsset.MaxTracks), "tracks beyond the fifth are cut, as the viewers cut them");

            OSDMap clamped = TinyDay();
            ((OSDMap)((OSDArray)((OSDArray)clamped["tracks"])[1])[0])["key_keyframe"] = OSD.FromReal(7);
            OSDMap result = SettingsAsset.Check(Notation(clamped)).Settings;
            Assert.That(((OSDMap)((OSDArray)((OSDArray)result["tracks"])[1])[0])["key_keyframe"].AsReal(), Is.EqualTo(1.0));
        }

        [Test]
        public void AKeyframeThatNamesOnlyAnAssetIsRefusedBecauseNeitherTheViewersNorTheRegionCanUseIt()
        {
            // The viewers' day cycle reader gives a keyframe a frame only through key_name (it accepts a key_id in its validator but never resolves it), so such a key plays nothing; llGetEnvironment would
            // have returned the default for it. A document with one is refused rather than stored with a key that means nothing.
            OSDMap day = TinyDay();
            ((OSDArray)((OSDArray)day["tracks"])[1]).Add(new OSDMap { ["key_keyframe"] = OSD.FromReal(0.5), ["key_id"] = OSD.FromUUID(UUID.Random()) });
            SettingsCheck check = SettingsAsset.Check(Notation(day));

            Assert.That(check.Ok, Is.False);
            Assert.That(check.Error, Does.Contain("names no frame"));
        }

        [Test]
        public void AKeyframeThatNamesAFrameAndAnAssetKeepsTheFrameAndDropsTheAsset()
        {
            OSDMap day = TinyDay();
            OSDMap key = (OSDMap)((OSDArray)((OSDArray)day["tracks"])[1])[0];
            key["key_id"] = OSD.FromUUID(UUID.Random());
            OSDMap kept = (OSDMap)((OSDArray)((OSDArray)SettingsAsset.Check(Notation(day)).Settings["tracks"])[1])[0];

            Assert.That(kept.ContainsKey("key_name"), Is.True);
            Assert.That(kept.ContainsKey("key_id"), Is.False);
        }

        [Test]
        public void TheDayLengthAndOffsetLimitsAreTheViewers()
        {
            Assert.That(SettingsAsset.DayLengthOk(14400), Is.True);
            Assert.That(SettingsAsset.DayLengthOk(14399), Is.False);
            Assert.That(SettingsAsset.DayLengthOk(604800), Is.True);
            Assert.That(SettingsAsset.DayLengthOk(604801), Is.False);
            Assert.That(SettingsAsset.DayOffsetOk(0), Is.True);
            Assert.That(SettingsAsset.DayOffsetOk(86400), Is.True);
            Assert.That(SettingsAsset.DayOffsetOk(86401), Is.False);
            Assert.That(SettingsAsset.DayOffsetOk(-1), Is.False);
        }

        [Test]
        public void TheStoredBytesAreTheViewersHeaderAndNotationAndParseBack()
        {
            byte[] bytes = SettingsAsset.ToAssetBytes(Water());
            Assert.That(Encoding.UTF8.GetString(bytes), Does.StartWith("<? llsd/notation ?>\n{"));
            Assert.That(SettingsAsset.Check(bytes).Ok, Is.True);
        }
    }
}
