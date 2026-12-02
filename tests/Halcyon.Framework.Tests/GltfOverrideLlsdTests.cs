using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The LLSD reader and writer of a terrain material override (handoff brief 61 stage T1, ADR 0043 point 6): the short-key map the viewer's Terrain tab POSTs in
    /// <c>ModifyRegion</c> (<c>LLGLTFMaterial::getOverrideLLSD</c>, <c>applyOverrideLLSD</c>). The reader is strict about shape (a wrong shape refuses the request) and refuses a
    /// number that is not finite; the writer holds the observer's invariants by construction. Maps are built by hand here, never produced by the code under test.
    /// </summary>
    [TestFixture]
    public class GltfOverrideLlsdTests
    {
        private static readonly Guid TextureA = new Guid("11111111-2222-3333-4444-555555555555");

        private static OSDArray Reals(params double[] values)
        {
            OSDArray array = new OSDArray();
            foreach (double value in values)
                array.Add(OSD.FromReal(value));
            return array;
        }

        private static OSDMap Map(string key, OSD value)
        {
            OSDMap map = new OSDMap();
            map[key] = value;
            return map;
        }

        private static GltfOverride Read(OSDMap map)
        {
            Assert.That(GltfOverride.FromLlsd(map, out GltfOverride result), Is.True);
            return result;
        }

        private static void AssertRefused(OSDMap map)
        {
            Assert.That(GltfOverride.FromLlsd(map, out GltfOverride result), Is.False);
            Assert.That(result, Is.Null);
        }

        [Test]
        public void AnEmptyMapIsAnEmptyOverride()
        {
            GltfOverride result = Read(new OSDMap());
            Assert.That(result.IsEmpty, Is.True);
        }

        [Test]
        public void ANullMapIsRefused()
        {
            Assert.That(GltfOverride.FromLlsd(null, out GltfOverride result), Is.False);
            Assert.That(result, Is.Null);
        }

        [Test]
        public void TheTerrainTabsOwnShapeReadsBack()
        {
            // What the Terrain tab sends for a slot: transforms only, the same on all four texture infos.
            OSDMap transform = new OSDMap();
            transform["o"] = Reals(0.5, -0.25);
            transform["s"] = Reals(2, 3);
            transform["r"] = OSD.FromReal(1.5);
            OSDArray infos = new OSDArray { transform, transform, transform, transform };
            GltfOverride result = Read(Map("ti", infos));

            foreach (GltfTextureTransform t in new[] { result.BaseColorTransform, result.NormalTransform, result.MetallicRoughnessTransform, result.EmissiveTransform })
            {
                Assert.That(t.Offset, Is.EqualTo(new[] { 0.5f, -0.25f }));
                Assert.That(t.Scale, Is.EqualTo(new[] { 2f, 3f }));
                Assert.That(t.Rotation, Is.EqualTo(1.5f));
            }
        }

        [Test]
        public void EveryKeyIsRead()
        {
            OSDMap map = new OSDMap();
            map["tex"] = new OSDArray { OSD.FromUUID(new UUID(TextureA)), new OSD(), new OSDUUID(UUID.Zero) };
            map["bc"] = Reals(1, 0.5, 0.25, 1);
            map["ec"] = Reals(0, 0, 0.5);
            map["mf"] = OSD.FromReal(0.5);
            map["rf"] = OSD.FromInteger(1);   // an integer where a real is expected is accepted
            map["am"] = OSD.FromInteger(2);
            map["ac"] = OSD.FromReal(0.25);
            map["ds"] = OSD.FromBoolean(true);
            map["unknown"] = OSD.FromString("ignored");

            GltfOverride result = Read(map);

            Assert.That(result.BaseColorTexture, Is.EqualTo(TextureA));
            Assert.That(result.NormalTexture, Is.Null);
            Assert.That(result.MetallicRoughnessTexture, Is.Null, "a null texture id is absent after Normalise");
            Assert.That(result.BaseColor, Is.EqualTo(new[] { 1f, 0.5f, 0.25f, 1f }));
            Assert.That(result.Emissive, Is.EqualTo(new[] { 0f, 0f, 0.5f }));
            Assert.That(result.Metallic, Is.EqualTo(0.5f));
            Assert.That(result.Roughness, Is.EqualTo(1f));
            Assert.That(result.AlphaMode, Is.EqualTo(2));
            Assert.That(result.AlphaCutoff, Is.EqualTo(0.25f));
            Assert.That(result.DoubleSided, Is.True);
        }

        [Test]
        public void ANormalisedRecordComesBack()
        {
            // Finite out-of-range numbers are clamped as for faces, not refused.
            OSDMap map = new OSDMap();
            map["mf"] = OSD.FromReal(7);
            map["am"] = OSD.FromInteger(9);
            GltfOverride result = Read(map);
            Assert.That(result.Metallic, Is.EqualTo(1f));
            Assert.That(result.AlphaMode, Is.EqualTo(2));

            map["am"] = OSD.FromInteger(-4);
            Assert.That(Read(map).AlphaMode, Is.EqualTo(0));
        }

        [Test]
        public void ATexArrayOfFiveIsRefused()
        {
            OSDArray five = new OSDArray();
            for (int i = 0; i < 5; i++)
                five.Add(OSD.FromUUID(new UUID(TextureA)));
            AssertRefused(Map("tex", five));
        }

        [Test]
        public void ATexEntryThatIsNotAUuidIsRefused()
        {
            AssertRefused(Map("tex", new OSDArray { OSD.FromString(TextureA.ToString()) }));
            AssertRefused(Map("tex", new OSDArray { new OSDMap() }));
            AssertRefused(Map("tex", new OSDArray { new OSDArray() }));
            AssertRefused(Map("tex", OSD.FromUUID(new UUID(TextureA))));
        }

        [Test]
        public void AColourWithTheWrongCountIsRefused()
        {
            AssertRefused(Map("bc", Reals(1, 1, 1)));
            AssertRefused(Map("bc", Reals(1, 1, 1, 1, 1)));
            AssertRefused(Map("ec", Reals(1, 1, 1, 1)));
            AssertRefused(Map("ec", Reals(1, 1)));
        }

        [Test]
        public void AStringWhereANumberIsWantedIsRefused()
        {
            AssertRefused(Map("mf", OSD.FromString("0.5")));
            AssertRefused(Map("rf", OSD.FromBoolean(true)));
            AssertRefused(Map("ac", new OSDMap()));
            AssertRefused(Map("bc", new OSDArray { OSD.FromString("1"), OSD.FromReal(1), OSD.FromReal(1), OSD.FromReal(1) }));
            AssertRefused(Map("bc", new OSDArray { new OSD(), OSD.FromReal(1), OSD.FromReal(1), OSD.FromReal(1) }));
        }

        [Test]
        public void AMapWhereAnArrayIsWantedIsRefused()
        {
            AssertRefused(Map("bc", new OSDMap()));
            AssertRefused(Map("ec", OSD.FromReal(1)));
            AssertRefused(Map("ti", new OSDMap()));
            AssertRefused(Map("tex", new OSDMap()));
        }

        [Test]
        public void ANumberThatIsNotFiniteRefusesTheMap()
        {
            AssertRefused(Map("mf", OSD.FromReal(double.NaN)));
            AssertRefused(Map("rf", OSD.FromReal(double.PositiveInfinity)));
            AssertRefused(Map("ac", OSD.FromReal(double.NegativeInfinity)));
            AssertRefused(Map("bc", Reals(1, 1, double.NaN, 1)));
            AssertRefused(Map("ec", Reals(double.PositiveInfinity, 0, 0)));
        }

        [Test]
        public void ANumberTooBigForSinglePrecisionRefusesTheMap()
        {
            // 1e39 is finite as a double and infinite as the single the record holds.
            AssertRefused(Map("mf", OSD.FromReal(1e39)));
            AssertRefused(Map("mf", OSD.FromReal(double.Parse("1e999", CultureInfo.InvariantCulture))));
        }

        [Test]
        public void AnAlphaModeThatIsNotAnIntegerIsRefused()
        {
            AssertRefused(Map("am", OSD.FromReal(1)));
            AssertRefused(Map("am", OSD.FromString("1")));
            AssertRefused(Map("am", new OSDArray()));
        }

        [Test]
        public void ADoubleSidedThatIsNotABooleanIsRefused()
        {
            AssertRefused(Map("ds", OSD.FromInteger(1)));
            AssertRefused(Map("ds", OSD.FromString("true")));
        }

        [Test]
        public void ATransformListOfFiveIsRefused()
        {
            OSDArray five = new OSDArray();
            for (int i = 0; i < 5; i++)
                five.Add(Map("r", OSD.FromReal(1)));
            AssertRefused(Map("ti", five));
        }

        [Test]
        public void ATransformEntryThatIsNotAMapIsRefused()
        {
            AssertRefused(Map("ti", new OSDArray { OSD.FromReal(1) }));
            AssertRefused(Map("ti", new OSDArray { new OSDArray() }));
        }

        [Test]
        public void ATransformWithBadPartsIsRefused()
        {
            AssertRefused(Map("ti", new OSDArray { Map("o", Reals(1, 2, 3)) }));
            AssertRefused(Map("ti", new OSDArray { Map("s", Reals(1)) }));
            AssertRefused(Map("ti", new OSDArray { Map("r", OSD.FromString("1")) }));
            AssertRefused(Map("ti", new OSDArray { Map("r", OSD.FromReal(double.NaN)) }));
            AssertRefused(Map("ti", new OSDArray { Map("o", Reals(0, double.PositiveInfinity)) }));
            AssertRefused(Map("ti", new OSDArray { Map("s", new OSDMap()) }));
        }

        [Test]
        public void AnUndefinedTransformEntryMeansNoTransformForThatTexture()
        {
            OSDArray infos = new OSDArray { new OSD(), Map("r", OSD.FromReal(0.5)) };
            GltfOverride result = Read(Map("ti", infos));
            Assert.That(result.BaseColorTransform, Is.Null);
            Assert.That(result.NormalTransform.Rotation, Is.EqualTo(0.5f));
        }

        [Test]
        public void AHugeTransformIsClampedNotRefused()
        {
            GltfOverride result = Read(Map("ti", new OSDArray { Map("s", Reals(1e30, -1e30)) }));
            Assert.That(result.BaseColorTransform.Scale, Is.EqualTo(new[] { 1e6f, -1e6f }));
        }

        [Test]
        public void ASlotOverTheViewersOwnPanelLimitsIsKept()
        {
            // The panel's limits (scale 100, offset 999, rotation 360 degrees) are the viewer's, not imposed (ADR 0043 point 6).
            GltfOverride result = Read(Map("ti", new OSDArray { Map("o", Reals(5000, -5000)) }));
            Assert.That(result.BaseColorTransform.Offset, Is.EqualTo(new[] { 5000f, -5000f }));
        }

        // ---- the writer -------------------------------------------------------------------------------------------------

        private static GltfOverride Everything()
        {
            return new GltfOverride
            {
                Face = 2,
                BaseColorTexture = TextureA,
                EmissiveTexture = GltfOverride.OverrideToNoTexture,
                BaseColor = new[] { 1f, 0.5f, 0.1f, 1f },
                Emissive = new[] { 0f, 0.3f, 0.5f },
                Metallic = 0.1f,
                Roughness = 0.7f,
                AlphaMode = 2,
                AlphaCutoff = 0.25f,
                DoubleSided = true,
                BaseColorTransform = new GltfTextureTransform { Offset = new[] { 0.1f, -0.2f }, Scale = new[] { 1.5f, 2.5f }, Rotation = 0.3f },
                NormalTransform = new GltfTextureTransform { Rotation = 1f },
                MetallicRoughnessTransform = new GltfTextureTransform { Scale = new[] { 3f, 3f } },
                EmissiveTransform = new GltfTextureTransform { Offset = new[] { 9f, 9f } },
            };
        }

        [Test]
        public void AnEmptyRecordWritesAnEmptyMap()
        {
            Assert.That(new GltfOverride().ToLlsd().Count, Is.EqualTo(0));
        }

        [Test]
        public void TheWriterUsesTheViewersShortKeys()
        {
            OSDMap map = Everything().ToLlsd();
            Assert.That(map.Keys.OrderBy(k => k, StringComparer.Ordinal), Is.EqualTo(new[] { "ac", "am", "bc", "ds", "ec", "mf", "rf", "tex", "ti" }));
            OSDArray tex = (OSDArray)map["tex"];
            Assert.That(tex.Count, Is.EqualTo(4));
            Assert.That(tex[0].AsUUID().ToString(), Is.EqualTo(TextureA.ToString()));
            Assert.That(tex[1].Type, Is.EqualTo(OSDType.Unknown));
            Assert.That(tex[3].AsUUID().ToString(), Is.EqualTo("ffffffff-ffff-ffff-ffff-ffffffffffff"));
            Assert.That(((OSDArray)map["ti"]).Count, Is.EqualTo(4));
        }

        [Test]
        public void ARecordRoundTripsThroughTheWriterAndTheReader()
        {
            GltfOverride original = Everything();
            GltfOverride back = Read((OSDMap)OSDParser.DeserializeLLSDXml(OSDParser.SerializeLLSDXmlString(original.ToLlsd())));
            original.Face = 0;
            Assert.That(back, Is.EqualTo(original));
        }

        [Test]
        public void TheFourSlotsOfAPostRoundTripThroughXml()
        {
            // The four maps of a ModifyRegion body, as text on the wire and back.
            GltfOverride[] slots = { Everything(), new GltfOverride(), new GltfOverride { Roughness = 0.9f }, Everything() };
            OSDArray array = new OSDArray();
            foreach (GltfOverride slot in slots)
                array.Add(slot.ToLlsd());
            OSDMap body = Map("overrides", array);

            OSDMap parsed = (OSDMap)OSDParser.DeserializeLLSDXml(OSDParser.SerializeLLSDXmlString(body));
            OSDArray read = (OSDArray)parsed["overrides"];
            Assert.That(read.Count, Is.EqualTo(4));
            for (int i = 0; i < 4; i++)
            {
                GltfOverride back = Read((OSDMap)read[i]);
                slots[i].Face = 0;
                Assert.That(back, Is.EqualTo(slots[i]), "slot " + i);
            }
        }

        [Test]
        public void TheWriterWritesTheShortestTextThatReadsBackTheSameSingle()
        {
            GltfOverride one = new GltfOverride { Metallic = 0.1f, Roughness = 1f / 3f };
            string xml = OSDParser.SerializeLLSDXmlString(one.ToLlsd());
            Assert.That(xml, Does.Contain("<real>0.1</real>"), xml);
            Assert.That(xml, Does.Not.Contain("0.10000000149"), xml);

            GltfOverride back = Read((OSDMap)OSDParser.DeserializeLLSDXml(xml));
            Assert.That(back.Metallic, Is.EqualTo(0.1f));
            Assert.That(back.Roughness, Is.EqualTo(1f / 3f));
        }

        [Test]
        public void TheWriterNeverWritesMoreThanFourTexturesOrFourTransforms()
        {
            GltfOverride full = Everything();
            OSDMap map = full.ToLlsd();
            Assert.That(((OSDArray)map["tex"]).Count, Is.LessThanOrEqualTo(4));
            Assert.That(((OSDArray)map["ti"]).Count, Is.LessThanOrEqualTo(4));
        }

        [Test]
        public void TheWriterClampsTheAlphaModeAndHoldsEveryNumberFinite()
        {
            GltfOverride hostile = new GltfOverride { AlphaMode = 9, Metallic = 5f, BaseColor = new[] { 2f, -2f, 0.5f, 1f } };
            OSDMap map = hostile.ToLlsd();
            Assert.That(map["am"].AsInteger(), Is.EqualTo(2));
            Assert.That(map["mf"].AsReal(), Is.EqualTo(1));
            Assert.That(((OSDArray)map["bc"]).Select(v => v.AsReal()), Is.EqualTo(new double[] { 1, 0, 0.5, 1 }));

            OSDMap negative = new GltfOverride { AlphaMode = -4 }.ToLlsd();
            Assert.That(negative["am"].AsInteger(), Is.EqualTo(0));
        }

        [Test]
        public void TheWriterWritesNothingForARecordWithANumberThatIsNotFinite()
        {
            // A record that cannot be made valid is written as no override: the observer is never sent NaN.
            Assert.That(new GltfOverride { Metallic = float.NaN, Roughness = 0.5f }.ToLlsd().Count, Is.EqualTo(0));
            Assert.That(new GltfOverride { BaseColorTransform = new GltfTextureTransform { Scale = new[] { float.PositiveInfinity, 1f } } }.ToLlsd().Count, Is.EqualTo(0));
        }

        [Test]
        public void TheWriterDoesNotChangeTheRecordItWrites()
        {
            GltfOverride hostile = new GltfOverride { Metallic = 5f, AlphaMode = 9 };
            hostile.ToLlsd();
            Assert.That(hostile.Metallic, Is.EqualTo(5f));
            Assert.That(hostile.AlphaMode, Is.EqualTo(9));
        }

        [Test]
        public void TheTerrainTabsOwnBodyIsAFewKilobytes()
        {
            // Transforms only, on all four texture infos, in four slots: Measured 4125 bytes of generated worst case in ADR 0043; this one is the honest size.
            OSDArray slots = new OSDArray();
            for (int i = 0; i < 4; i++)
            {
                GltfTextureTransform t = new GltfTextureTransform { Offset = new[] { 123.456f, -987.654f }, Scale = new[] { 1.2345679f, 99.123456f }, Rotation = 3.1415927f };
                slots.Add(new GltfOverride { BaseColorTransform = t, NormalTransform = t, MetallicRoughnessTransform = t, EmissiveTransform = t }.ToLlsd());
            }
            string xml = OSDParser.SerializeLLSDXmlString(Map("overrides", slots));
            Assert.That(xml.Length, Is.LessThan(8 * 1024), "length " + xml.Length);
        }

        [Test]
        public void TheGeneratedWorstCaseStaysWithinTheBodyBound()
        {
            // Every key present at its longest text (17 significant digits), four slots: ADR 0043 Measured 6989 bytes; the bound is 16 KiB.
            OSDArray slots = new OSDArray();
            for (int i = 0; i < 4; i++)
            {
                GltfTextureTransform t = new GltfTextureTransform { Offset = new[] { -0.12345679f, -0.98765432f }, Scale = new[] { -0.33333334f, -0.66666669f }, Rotation = -0.12345679f };
                GltfOverride worst = new GltfOverride
                {
                    BaseColorTexture = Guid.NewGuid(),
                    NormalTexture = Guid.NewGuid(),
                    MetallicRoughnessTexture = Guid.NewGuid(),
                    EmissiveTexture = Guid.NewGuid(),
                    BaseColor = new[] { 0.12345679f, 0.23456789f, 0.34567891f, 0.45678912f },
                    Emissive = new[] { 0.12345679f, 0.23456789f, 0.34567891f },
                    Metallic = 0.12345679f,
                    Roughness = 0.12345679f,
                    AlphaMode = 2,
                    AlphaCutoff = 0.12345679f,
                    DoubleSided = true,
                    BaseColorTransform = t,
                    NormalTransform = t,
                    MetallicRoughnessTransform = t,
                    EmissiveTransform = t,
                };
                slots.Add(worst.ToLlsd());
            }
            string xml = OSDParser.SerializeLLSDXmlString(Map("overrides", slots));
            Assert.That(xml.Length, Is.LessThan(16 * 1024), "length " + xml.Length);
        }

        [Test]
        public void AnyWrittenMapReadsBackAsAValidRecord()
        {
            // A small property check over a spread of values, including the ones a hostile store could hold.
            float[] values = { 0f, -0f, 1f, 0.1f, 1f / 3f, 123456.7f, -1e6f, 1e-30f, float.Epsilon, float.MaxValue };
            foreach (float v in values)
            {
                GltfOverride o = new GltfOverride { Metallic = v, BaseColorTransform = new GltfTextureTransform { Offset = new[] { v, -v }, Rotation = v } };
                OSDMap map = o.ToLlsd();
                GltfOverride back = Read((OSDMap)OSDParser.DeserializeLLSDXml(OSDParser.SerializeLLSDXmlString(map)));
                GltfOverride expected = o.Copy();
                Assert.That(expected.Normalise(), Is.True);
                expected.Face = 0;
                Assert.That(back, Is.EqualTo(expected), "value " + v.ToString("R", CultureInfo.InvariantCulture));
            }
        }
    }
}
