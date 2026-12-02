using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.Framework.Materials;
using LibreMetaverse;
using NUnit.Framework;
using ProtoBuf;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The per-face overrides carried by the render materials record as protobuf member 2 (handoff brief 17 stage a, ADR 0042 point 1): the bytes of a record with none are
    /// exactly what they were, an older reader keeps the legacy materials and drops the overrides, and a record read from storage is checked before anything uses it.
    /// </summary>
    [TestFixture]
    public class RenderMaterialsOverrideTests
    {
        // The bytes today's code (before this change) wrote for one legacy material with these two ids, captured then and kept as the contract.
        private const string OneLegacyMaterialHex =
            "0A650A1209CE1FC254FCA9702711C49F0FA0D7CA9F7F124F0A12091111111122223333114444555555555555250000803F2D0000803F3A1209AAAAAAAABBBBCCCC11DDDDEEEEEEEEEEEE550000803F5D0000803F68FF0170FF0178FF018001FF01880133980101";

        private static RenderMaterial LegacyMaterial()
        {
            return new RenderMaterial(new UUID("11111111-2222-3333-4444-555555555555"), new UUID("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"));
        }

        /// <summary>A copy of the contract as it was before this change: the one member, the legacy materials. What an older region reads with.</summary>
        [ProtoContract]
        public class TodaysRenderMaterials
        {
            [ProtoMember(1)]
            public Dictionary<Guid, RenderMaterial> Materials { get; set; } = new Dictionary<Guid, RenderMaterial>();
        }

        /// <summary>The same bytes read as a bag of whatever a stored record might hold in member 2, so a test can write what no honest region would.</summary>
        [ProtoContract]
        public class RawRenderMaterials
        {
            [ProtoMember(1)]
            public Dictionary<Guid, RenderMaterial> Materials { get; set; } = new Dictionary<Guid, RenderMaterial>();

            [ProtoMember(2)]
            public List<GltfOverride> Overrides { get; set; } = new List<GltfOverride>();
        }

        private static byte[] Raw(params GltfOverride[] overrides)
        {
            RawRenderMaterials raw = new RawRenderMaterials();
            raw.Overrides.AddRange(overrides);
            using (MemoryStream ms = new MemoryStream())
            {
                Serializer.Serialize(ms, raw);
                return ms.ToArray();
            }
        }

        // ---- the bytes of a record with no override are the bytes it always was ----

        [Test]
        public void ARecordWithNothingInItIsZeroBytes()
        {
            Assert.That(new RenderMaterials().ToBytes(), Is.Empty);
        }

        [Test]
        public void ARecordWithOneLegacyMaterialIsByteForByteWhatItWas()
        {
            RenderMaterials mats = new RenderMaterials();
            mats.AddMaterial(LegacyMaterial());
            Assert.That(Convert.ToHexString(mats.ToBytes()), Is.EqualTo(OneLegacyMaterialHex));
        }

        [Test]
        public void ARecordWhoseOverridesWereAllRemovedIsByteForByteWhatItWas()
        {
            RenderMaterials mats = new RenderMaterials();
            mats.AddMaterial(LegacyMaterial());
            mats.SetOverride(new GltfOverride { Face = 1, Metallic = 0.5f });
            mats.SetOverride(new GltfOverride { Face = 4, Roughness = 0.5f });
            mats.ClearOverrides();
            Assert.That(Convert.ToHexString(mats.ToBytes()), Is.EqualTo(OneLegacyMaterialHex));

            mats.SetOverride(new GltfOverride { Face = 1, Metallic = 0.5f });
            mats.SetOverride(new GltfOverride { Face = 1 });   // an empty override removes
            Assert.That(Convert.ToHexString(mats.ToBytes()), Is.EqualTo(OneLegacyMaterialHex));
        }

        // ---- the overrides ----

        [Test]
        public void TheOverridesRoundTripThroughTheBytes()
        {
            RenderMaterials mats = new RenderMaterials();
            mats.AddMaterial(LegacyMaterial());
            mats.SetOverride(GltfOverrideTests.Full());
            mats.SetOverride(new GltfOverride { Face = 7, Metallic = 0f, DoubleSided = false });

            RenderMaterials back = RenderMaterials.FromBytes(mats.ToBytes(), 0);

            Assert.That(back, Is.EqualTo(mats));
            Assert.That(back.GetOverrides(), Is.EqualTo(mats.GetOverrides()));
            Assert.That(back.GetOverrides().Count, Is.EqualTo(2));
            Assert.That(back.ContainsMaterial(RenderMaterial.GenerateMaterialID(LegacyMaterial())), Is.True, "the legacy material is still there");
        }

        [Test]
        public void AnExplicitZeroAndAnExplicitFalseAreKeptAsPresent()
        {
            RenderMaterials mats = new RenderMaterials();
            mats.SetOverride(new GltfOverride { Face = 2, Metallic = 0f, Roughness = 0f, AlphaMode = 0, AlphaCutoff = 0f, DoubleSided = false, BaseColorTransform = new GltfTextureTransform { Rotation = 0f } });

            GltfOverride back = RenderMaterials.FromBytes(mats.ToBytes(), 0).GetOverrides().Single();

            Assert.That(back.Metallic, Is.EqualTo(0f));
            Assert.That(back.Roughness, Is.EqualTo(0f));
            Assert.That(back.AlphaMode, Is.EqualTo(0));
            Assert.That(back.AlphaCutoff, Is.EqualTo(0f));
            Assert.That(back.DoubleSided, Is.EqualTo(false));
            Assert.That(back.BaseColorTransform.Rotation, Is.EqualTo(0f));
            Assert.That(back.IsEmpty, Is.False);
        }

        [Test]
        public void AnOverrideWithOnlyAFaceIsNotKept()
        {
            RenderMaterials mats = new RenderMaterials();
            mats.SetOverride(new GltfOverride { Face = 3 });
            Assert.That(mats.GetOverrides(), Is.Empty);
            Assert.That(mats.ToBytes(), Is.Empty);
        }

        [Test]
        public void SettingAnOverrideForAFaceReplacesTheOneThereAndTheListStaysSortedWithOnePerFace()
        {
            RenderMaterials mats = new RenderMaterials();
            mats.SetOverride(new GltfOverride { Face = 5, Metallic = 0.5f });
            mats.SetOverride(new GltfOverride { Face = 1, Metallic = 0.25f });
            mats.SetOverride(new GltfOverride { Face = 3, Metallic = 0.75f });
            mats.SetOverride(new GltfOverride { Face = 1, Roughness = 0.5f });

            Assert.That(mats.GetOverrides().Select(o => o.Face), Is.EqualTo(new uint[] { 1, 3, 5 }));
            Assert.That(mats.GetOverrides()[0].Metallic, Is.Null, "the second override for face 1 replaced the first, it did not merge");
            Assert.That(mats.GetOverrides()[0].Roughness, Is.EqualTo(0.5f));
        }

        [Test]
        public void AnEmptyOverrideRemovesTheFacesOverrideAndRemoveAndClearDo()
        {
            RenderMaterials mats = new RenderMaterials();
            mats.SetOverride(new GltfOverride { Face = 1, Metallic = 0.25f });
            mats.SetOverride(new GltfOverride { Face = 3, Metallic = 0.75f });
            mats.SetOverride(new GltfOverride { Face = 4, Metallic = 0.75f });

            mats.SetOverride(new GltfOverride { Face = 1 });
            Assert.That(mats.GetOverrides().Select(o => o.Face), Is.EqualTo(new uint[] { 3, 4 }));
            Assert.That(mats.RemoveOverride(3), Is.True);
            Assert.That(mats.RemoveOverride(3), Is.False, "nothing was there");
            Assert.That(mats.GetOverrides().Select(o => o.Face), Is.EqualTo(new uint[] { 4 }));
            mats.ClearOverrides();
            Assert.That(mats.GetOverrides(), Is.Empty);
        }

        [Test]
        public void AnOverrideThatCannotBeNormalisedIsRefusedAndChangesNothing()
        {
            RenderMaterials mats = new RenderMaterials();
            mats.SetOverride(new GltfOverride { Face = 1, Metallic = 0.25f });

            Assert.That(mats.SetOverride(new GltfOverride { Face = 45, Metallic = 0.5f }), Is.False);
            Assert.That(mats.SetOverride(new GltfOverride { Face = 1, Metallic = float.NaN }), Is.False);

            Assert.That(mats.GetOverrides().Single().Metallic, Is.EqualTo(0.25f), "the refused record did not replace the one there");
        }

        [Test]
        public void TheOverrideIsStoredNormalised()
        {
            RenderMaterials mats = new RenderMaterials();
            Assert.That(mats.SetOverride(new GltfOverride { Face = 1, Metallic = 7f, AlphaMode = 9 }), Is.True);
            Assert.That(mats.GetOverrides().Single().Metallic, Is.EqualTo(1f));
            Assert.That(mats.GetOverrides().Single().AlphaMode, Is.EqualTo(2));
        }

        [Test]
        public void WhatTheGettersReturnIsACopy()
        {
            RenderMaterials mats = new RenderMaterials();
            mats.SetOverride(new GltfOverride { Face = 1, Metallic = 0.25f, BaseColor = new[] { 0f, 0f, 0f, 1f } });

            GltfOverride got = mats.GetOverrides().Single();
            got.Metallic = 0.9f;
            got.BaseColor[0] = 0.9f;
            mats.GetOverrides().Clear();

            Assert.That(mats.GetOverrides().Single().Metallic, Is.EqualTo(0.25f));
            Assert.That(mats.GetOverrides().Single().BaseColor[0], Is.EqualTo(0f));
            Assert.That(mats.GetOverride(1).Metallic, Is.EqualTo(0.25f));
            Assert.That(mats.GetOverride(2), Is.Null);
        }

        [Test]
        public void WhatWasSetIsACopyOfTheArgument()
        {
            RenderMaterials mats = new RenderMaterials();
            GltfOverride given = new GltfOverride { Face = 1, Metallic = 0.25f, BaseColor = new[] { 0f, 0f, 0f, 1f } };
            mats.SetOverride(given);
            given.Metallic = 0.9f;
            given.BaseColor[0] = 0.9f;
            Assert.That(mats.GetOverride(1).Metallic, Is.EqualTo(0.25f));
            Assert.That(mats.GetOverride(1).BaseColor[0], Is.EqualTo(0f));
        }

        [Test]
        public void TheCopyIsDeepAndCarriesTheOverrides()
        {
            RenderMaterials mats = new RenderMaterials();
            mats.AddMaterial(LegacyMaterial());
            mats.SetOverride(GltfOverrideTests.Full());

            RenderMaterials copy = mats.Copy();
            Assert.That(copy, Is.EqualTo(mats));
            Assert.That(copy.GetOverrides().Count, Is.EqualTo(1));

            copy.SetOverride(new GltfOverride { Face = 2, Metallic = 0.5f });
            copy.SetOverride(new GltfOverride { Face = 6, Metallic = 0.5f });
            Assert.That(mats.GetOverrides().Count, Is.EqualTo(1), "the original has its own list");
            Assert.That(mats.GetOverride(2), Is.EqualTo(GltfOverrideTests.Full()));
            Assert.That(copy, Is.Not.EqualTo(mats));
        }

        [Test]
        public void EqualityAndTheHashCodeIncludeTheOverrides()
        {
            // Callers: none outside the tests today (the shape copies and stores the bytes). Included, so that a round trip compares what was stored.
            RenderMaterials a = new RenderMaterials();
            RenderMaterials b = new RenderMaterials();
            Assert.That(a, Is.EqualTo(b));

            a.SetOverride(new GltfOverride { Face = 1, Metallic = 0.5f });
            Assert.That(a, Is.Not.EqualTo(b));

            b.SetOverride(new GltfOverride { Face = 1, Metallic = 0.5f });
            Assert.That(a, Is.EqualTo(b));
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));

            b.SetOverride(new GltfOverride { Face = 1, Metallic = 0.75f });
            Assert.That(a, Is.Not.EqualTo(b));
        }

        // ---- an older reader ----

        [Test]
        public void TheContractAsItWasReadsTheNewBytesKeepsTheLegacyMaterialsAndDropsTheOverrides()
        {
            RenderMaterials mats = new RenderMaterials();
            UUID key = mats.AddMaterial(LegacyMaterial());
            mats.SetOverride(GltfOverrideTests.Full());
            byte[] bytes = mats.ToBytes();

            TodaysRenderMaterials old;
            using (MemoryStream ms = new MemoryStream(bytes))
                old = Serializer.Deserialize<TodaysRenderMaterials>(ms);

            Assert.That(old.Materials.Keys, Is.EqualTo(new[] { key.Guid }));
            Assert.That(old.Materials[key.Guid], Is.EqualTo(LegacyMaterial()));

            byte[] saved;
            using (MemoryStream ms = new MemoryStream())
            {
                Serializer.Serialize(ms, old);
                saved = ms.ToArray();
            }
            Assert.That(Convert.ToHexString(saved), Is.EqualTo(OneLegacyMaterialHex), "saved again by the older code, the overrides are gone and the rest is what it was");
        }

        [Test]
        public void TheContractAsItWasReadsTheBytesOfARecordWithOnlyOverrides()
        {
            RenderMaterials mats = new RenderMaterials();
            mats.SetOverride(GltfOverrideTests.Full());
            TodaysRenderMaterials old;
            using (MemoryStream ms = new MemoryStream(mats.ToBytes()))
                old = Serializer.Deserialize<TodaysRenderMaterials>(ms);
            Assert.That(old.Materials, Is.Empty);
        }

        // ---- a record read from storage is not trusted ----

        [Test]
        public void ARecordWithNothingReadsAsNothing()
        {
            Assert.That(RenderMaterials.FromBytes(new byte[0], 0).GetOverrides(), Is.Empty);
        }

        [Test]
        public void EveryReadNormalisesAndDropsWhatFailsAndKeepsOneRecordPerFaceInOrder()
        {
            byte[] stored = Raw(
                new GltfOverride { Face = 6, Metallic = 9f, AlphaMode = 7 },
                new GltfOverride { Face = 45, Metallic = 0.5f },
                new GltfOverride { Face = 2, Roughness = float.NaN },
                new GltfOverride { Face = 4 },
                new GltfOverride { Face = 3, BaseColor = new[] { 3f, -1f, 0.5f, 0.5f } },
                new GltfOverride { Face = 6, Metallic = 0.125f },
                new GltfOverride { Face = 1, EmissiveTexture = Guid.Empty },
                new GltfOverride { Face = 0, Emissive = new[] { 1f, float.PositiveInfinity, 1f } },
                new GltfOverride { Face = 5, Roughness = 0.5f });

            IList<GltfOverride> read = RenderMaterials.FromBytes(stored, 0).GetOverrides();

            Assert.That(read.Select(o => o.Face), Is.EqualTo(new uint[] { 3, 5, 6 }), "face 45, the NaN, the infinity and the empty ones are gone; one record per face, ascending");
            Assert.That(read[0].BaseColor, Is.EqualTo(new[] { 1f, 0f, 0.5f, 0.5f }), "clamped");
            Assert.That(read[2].Metallic, Is.EqualTo(1f), "the first record for face 6 is the one kept, clamped");
            Assert.That(read[2].AlphaMode, Is.EqualTo(2));
        }

        [Test]
        public void TheSameChecksRunWhenTheRecordIsReadNestedInAnotherMessage()
        {
            // The Thoosa snapshot carries the record as a nested message (member 56); the checks are the record's own, not the caller's.
            byte[] stored = Raw(new GltfOverride { Face = 45, Metallic = 0.5f }, new GltfOverride { Face = 1, Metallic = 4f });
            byte[] nested = new byte[] { 0x0A }.Concat(Varint(stored.Length)).Concat(stored).ToArray();

            Nest wrapper;
            using (MemoryStream ms = new MemoryStream(nested))
                wrapper = Serializer.Deserialize<Nest>(ms);

            Assert.That(wrapper.Materials.GetOverrides().Select(o => o.Face), Is.EqualTo(new uint[] { 1 }));
            Assert.That(wrapper.Materials.GetOverride(1).Metallic, Is.EqualTo(1f));
        }

        [ProtoContract]
        public class Nest
        {
            [ProtoMember(1)]
            public RenderMaterials Materials;
        }

        private static byte[] Varint(int value)
        {
            List<byte> bytes = new List<byte>();
            uint v = (uint)value;
            while (v >= 0x80)
            {
                bytes.Add((byte)(v | 0x80));
                v >>= 7;
            }
            bytes.Add((byte)v);
            return bytes.ToArray();
        }

        [Test]
        public void AStoredSetWhoseMessageWouldBreakTheViewersLimitLoadsWithNoOverrides()
        {
            GltfOverride[] hostile = Enumerable.Range(0, 45).Select(i => Heavy((uint)i)).ToArray();
            Assert.That(GltfOverrideMessage.Fits(hostile, GltfOverride.MaxFaces), Is.False, "the test's own premise");

            RenderMaterials read = RenderMaterials.FromBytes(Raw(hostile), 0);

            Assert.That(read.GetOverrides(), Is.Empty);
        }

        [Test]
        public void AStoredSetWithLegacyMaterialsAndTooManyOverridesKeepsTheLegacyMaterials()
        {
            RenderMaterials mats = new RenderMaterials();
            UUID key = mats.AddMaterial(LegacyMaterial());
            RawRenderMaterials raw = new RawRenderMaterials();
            raw.Materials[key.Guid] = LegacyMaterial();
            raw.Overrides.AddRange(Enumerable.Range(0, 45).Select(i => Heavy((uint)i)));
            byte[] bytes;
            using (MemoryStream ms = new MemoryStream())
            {
                Serializer.Serialize(ms, raw);
                bytes = ms.ToArray();
            }

            RenderMaterials read = RenderMaterials.FromBytes(bytes, 0);

            Assert.That(read.GetOverrides(), Is.Empty);
            Assert.That(read.ContainsMaterial(key), Is.True);
        }

        [Test]
        public void AStoredSetThatFitsIsKeptWhole()
        {
            GltfOverride[] fine = Enumerable.Range(0, 9).Select(i => new GltfOverride { Face = (uint)i, Metallic = 0.5f, BaseColorTexture = Guid.NewGuid() }).ToArray();
            Assert.That(RenderMaterials.FromBytes(Raw(fine), 0).GetOverrides().Count, Is.EqualTo(9));
        }

        private static GltfOverride Heavy(uint face)
        {
            GltfTextureTransform t = new GltfTextureTransform { Offset = new[] { -1.2345679E-38f, -1.2345679E-38f }, Scale = new[] { -1.2345679E-38f, -1.2345679E-38f }, Rotation = -1.2345679E-38f };
            return new GltfOverride
            {
                Face = face,
                BaseColorTexture = Guid.NewGuid(),
                NormalTexture = Guid.NewGuid(),
                MetallicRoughnessTexture = Guid.NewGuid(),
                EmissiveTexture = Guid.NewGuid(),
                BaseColor = new[] { 0.12345679f, 0.12345679f, 0.12345679f, 0.12345679f },
                BaseColorTransform = t.Copy(),
                NormalTransform = t.Copy(),
                MetallicRoughnessTransform = t.Copy(),
                EmissiveTransform = t.Copy(),
            };
        }
    }
}
