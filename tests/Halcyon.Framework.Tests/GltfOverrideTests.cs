using System;
using Halcyon.Framework.Materials;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// A face's PBR override (handoff brief 17 stage a, ADR 0042 point 1): every field optional, and a record read from storage is checked before anything uses it.
    /// The rules are the ADR's and the viewer's, written down here from them, not from the code.
    /// </summary>
    [TestFixture]
    public class GltfOverrideTests
    {
        private static readonly Guid TextureA = new Guid("11111111-2222-3333-4444-555555555555");
        private static readonly Guid TextureNone = new Guid("ffffffff-ffff-ffff-ffff-ffffffffffff");

        [Test]
        public void ANewOverrideIsEmpty()
        {
            Assert.That(new GltfOverride().IsEmpty, Is.True);
        }

        [Test]
        public void TheFaceAloneDoesNotMakeAnOverride()
        {
            Assert.That(new GltfOverride { Face = 3 }.IsEmpty, Is.True);
        }

        [Test]
        public void EachFieldAloneMakesTheOverrideNotEmpty()
        {
            Assert.That(new GltfOverride { BaseColorTexture = TextureA }.IsEmpty, Is.False);
            Assert.That(new GltfOverride { NormalTexture = TextureA }.IsEmpty, Is.False);
            Assert.That(new GltfOverride { MetallicRoughnessTexture = TextureA }.IsEmpty, Is.False);
            Assert.That(new GltfOverride { EmissiveTexture = TextureA }.IsEmpty, Is.False);
            Assert.That(new GltfOverride { BaseColor = new[] { 1f, 1f, 1f, 1f } }.IsEmpty, Is.False);
            Assert.That(new GltfOverride { Emissive = new[] { 0f, 0f, 0f } }.IsEmpty, Is.False);
            Assert.That(new GltfOverride { Metallic = 0f }.IsEmpty, Is.False, "an explicit zero is present");
            Assert.That(new GltfOverride { Roughness = 0f }.IsEmpty, Is.False);
            Assert.That(new GltfOverride { AlphaMode = 0 }.IsEmpty, Is.False);
            Assert.That(new GltfOverride { AlphaCutoff = 0f }.IsEmpty, Is.False);
            Assert.That(new GltfOverride { DoubleSided = false }.IsEmpty, Is.False, "an override to the default sidedness is still an override");
            Assert.That(new GltfOverride { BaseColorTransform = new GltfTextureTransform { Rotation = 0f } }.IsEmpty, Is.False);
            Assert.That(new GltfOverride { NormalTransform = new GltfTextureTransform { Offset = new[] { 0f, 0f } } }.IsEmpty, Is.False);
            Assert.That(new GltfOverride { MetallicRoughnessTransform = new GltfTextureTransform { Scale = new[] { 1f, 1f } } }.IsEmpty, Is.False);
            Assert.That(new GltfOverride { EmissiveTransform = new GltfTextureTransform { Rotation = 1f } }.IsEmpty, Is.False);
        }

        [Test]
        public void ATransformWithNothingInItDoesNotMakeAnOverride()
        {
            Assert.That(new GltfOverride { BaseColorTransform = new GltfTextureTransform() }.IsEmpty, Is.True);
        }

        // ---- Normalise ----

        [TestCase(44u, true)]
        [TestCase(45u, false)]
        [TestCase(46u, false)]
        [TestCase(uint.MaxValue, false)]
        public void AFaceOfFortyFiveOrMoreIsDropped(uint face, bool kept)
        {
            Assert.That(new GltfOverride { Face = face, Metallic = 0.5f }.Normalise(), Is.EqualTo(kept));
        }

        [TestCase(-0.5f, 0f)]
        [TestCase(0f, 0f)]
        [TestCase(0.25f, 0.25f)]
        [TestCase(1f, 1f)]
        [TestCase(7f, 1f)]
        public void MetallicRoughnessAndAlphaCutoffAreClampedToZeroToOne(float given, float expected)
        {
            GltfOverride o = new GltfOverride { Metallic = given, Roughness = given, AlphaCutoff = given };
            Assert.That(o.Normalise(), Is.True);
            Assert.That(o.Metallic, Is.EqualTo(expected));
            Assert.That(o.Roughness, Is.EqualTo(expected));
            Assert.That(o.AlphaCutoff, Is.EqualTo(expected));
        }

        [Test]
        public void ColourComponentsAreClampedToZeroToOne()
        {
            GltfOverride o = new GltfOverride { BaseColor = new[] { 2f, -1f, 0.5f, 9f }, Emissive = new[] { -3f, 0.25f, 100f } };
            Assert.That(o.Normalise(), Is.True);
            Assert.That(o.BaseColor, Is.EqualTo(new[] { 1f, 0f, 0.5f, 1f }));
            Assert.That(o.Emissive, Is.EqualTo(new[] { 0f, 0.25f, 1f }));
        }

        [TestCase(-3, 0)]
        [TestCase(0, 0)]
        [TestCase(1, 1)]
        [TestCase(2, 2)]
        [TestCase(3, 2)]
        [TestCase(int.MaxValue, 2)]
        [TestCase(int.MinValue, 0)]
        public void TheAlphaModeIsClampedToZeroToTwo(int given, int expected)
        {
            GltfOverride o = new GltfOverride { AlphaMode = given };
            Assert.That(o.Normalise(), Is.True);
            Assert.That(o.AlphaMode, Is.EqualTo(expected));
        }

        [Test]
        public void TransformComponentsAreClampedToAMagnitudeOfAMillion()
        {
            GltfOverride o = new GltfOverride
            {
                BaseColorTransform = new GltfTextureTransform { Offset = new[] { 2e6f, -3e6f }, Scale = new[] { 1e9f, -1e9f }, Rotation = -5e7f },
                EmissiveTransform = new GltfTextureTransform { Offset = new[] { 12.5f, -0.5f }, Rotation = 1.5f },
            };
            Assert.That(o.Normalise(), Is.True);
            Assert.That(o.BaseColorTransform.Offset, Is.EqualTo(new[] { 1e6f, -1e6f }));
            Assert.That(o.BaseColorTransform.Scale, Is.EqualTo(new[] { 1e6f, -1e6f }));
            Assert.That(o.BaseColorTransform.Rotation, Is.EqualTo(-1e6f));
            Assert.That(o.EmissiveTransform.Offset, Is.EqualTo(new[] { 12.5f, -0.5f }), "a value in range is kept as it is");
            Assert.That(o.EmissiveTransform.Rotation, Is.EqualTo(1.5f));
        }

        [Test]
        public void AnExplicitZeroStaysPresent()
        {
            GltfOverride o = new GltfOverride { Metallic = 0f, Roughness = 0f, AlphaMode = 0, DoubleSided = false, BaseColorTransform = new GltfTextureTransform { Rotation = 0f } };
            Assert.That(o.Normalise(), Is.True);
            Assert.That(o.Metallic, Is.EqualTo(0f));
            Assert.That(o.Roughness, Is.EqualTo(0f));
            Assert.That(o.AlphaMode, Is.EqualTo(0));
            Assert.That(o.DoubleSided, Is.EqualTo(false));
            Assert.That(o.BaseColorTransform.Rotation, Is.EqualTo(0f));
            Assert.That(o.IsEmpty, Is.False);
        }

        private static GltfOverride[] OneNonFiniteNumberEach(float bad)
        {
            return new[]
            {
                new GltfOverride { Metallic = bad },
                new GltfOverride { Roughness = bad },
                new GltfOverride { AlphaCutoff = bad },
                new GltfOverride { BaseColor = new[] { 1f, bad, 1f, 1f } },
                new GltfOverride { Emissive = new[] { 0f, 0f, bad } },
                new GltfOverride { NormalTransform = new GltfTextureTransform { Offset = new[] { bad, 0f } } },
                new GltfOverride { NormalTransform = new GltfTextureTransform { Scale = new[] { 1f, bad } } },
                new GltfOverride { EmissiveTransform = new GltfTextureTransform { Rotation = bad } },
                new GltfOverride { Metallic = 0.5f, MetallicRoughnessTransform = new GltfTextureTransform { Rotation = bad } },
            };
        }

        [Test]
        public void ANotANumberDropsTheRecord()
        {
            foreach (GltfOverride o in OneNonFiniteNumberEach(float.NaN))
                Assert.That(o.Normalise(), Is.False);
        }

        [Test]
        public void AnInfinityDropsTheRecord()
        {
            foreach (GltfOverride o in OneNonFiniteNumberEach(float.PositiveInfinity))
                Assert.That(o.Normalise(), Is.False);
            foreach (GltfOverride o in OneNonFiniteNumberEach(float.NegativeInfinity))
                Assert.That(o.Normalise(), Is.False);
        }

        [Test]
        public void ANullTextureIdIsAbsentAndTheOverrideToNoneIdIsKeptAsItself()
        {
            GltfOverride o = new GltfOverride { BaseColorTexture = Guid.Empty, NormalTexture = TextureNone, EmissiveTexture = TextureA };
            Assert.That(o.Normalise(), Is.True);
            Assert.That(o.BaseColorTexture, Is.Null, "a null id means not overridden");
            Assert.That(o.NormalTexture, Is.EqualTo(TextureNone), "all ones means override to no texture, and is itself");
            Assert.That(o.MetallicRoughnessTexture, Is.Null);
            Assert.That(o.EmissiveTexture, Is.EqualTo(TextureA));
        }

        [Test]
        public void ANullTextureIdAloneLeavesAnEmptyOverride()
        {
            GltfOverride o = new GltfOverride { BaseColorTexture = Guid.Empty };
            Assert.That(o.Normalise(), Is.True);
            Assert.That(o.IsEmpty, Is.True);
        }

        [Test]
        public void ANumberListOfTheWrongLengthIsAbsentNotAnError()
        {
            GltfOverride o = new GltfOverride
            {
                BaseColor = new[] { 1f, 1f, 1f },
                Emissive = new[] { 0f, 0f, 0f, 0f },
                BaseColorTransform = new GltfTextureTransform { Offset = new[] { 1f }, Scale = new[] { 1f, 1f, 1f }, Rotation = 2f },
                NormalTransform = new GltfTextureTransform { Offset = new float[0] },
            };
            Assert.That(o.Normalise(), Is.True);
            Assert.That(o.BaseColor, Is.Null);
            Assert.That(o.Emissive, Is.Null);
            Assert.That(o.BaseColorTransform.Offset, Is.Null);
            Assert.That(o.BaseColorTransform.Scale, Is.Null);
            Assert.That(o.BaseColorTransform.Rotation, Is.EqualTo(2f), "the good part of the same transform stays");
            Assert.That(o.NormalTransform, Is.Null, "a transform with nothing left is no transform");
        }

        [Test]
        public void ARecordThatIsAlreadyInRangeIsNotChangedByNormalising()
        {
            GltfOverride o = Full();
            GltfOverride before = o.Copy();
            Assert.That(o.Normalise(), Is.True);
            Assert.That(o, Is.EqualTo(before));
        }

        // ---- equality and copy ----

        internal static GltfOverride Full()
        {
            return new GltfOverride
            {
                Face = 2,
                BaseColorTexture = TextureA,
                NormalTexture = TextureNone,
                MetallicRoughnessTexture = new Guid("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
                EmissiveTexture = new Guid("01234567-89ab-cdef-0123-456789abcdef"),
                BaseColor = new[] { 0.25f, 0.5f, 0.75f, 1f },
                Emissive = new[] { 0f, 0.5f, 1f },
                Metallic = 0.125f,
                Roughness = 0.875f,
                AlphaMode = 1,
                AlphaCutoff = 0.4f,
                DoubleSided = true,
                BaseColorTransform = new GltfTextureTransform { Offset = new[] { 0.5f, -0.5f }, Scale = new[] { 2f, 3f }, Rotation = 0.5f },
                NormalTransform = new GltfTextureTransform { Scale = new[] { 4f, 4f } },
                MetallicRoughnessTransform = new GltfTextureTransform { Rotation = 1f },
                EmissiveTransform = new GltfTextureTransform { Offset = new[] { 1f, 1f } },
            };
        }

        [Test]
        public void TwoOverridesWithTheSameContentAreEqualAndHashTheSame()
        {
            Assert.That(Full(), Is.EqualTo(Full()));
            Assert.That(Full().GetHashCode(), Is.EqualTo(Full().GetHashCode()));
        }

        [Test]
        public void ADifferenceInAnyFieldMakesThemUnequal()
        {
            Action<GltfOverride>[] changes =
            {
                o => o.Face = 3,
                o => o.BaseColorTexture = null,
                o => o.NormalTexture = TextureA,
                o => o.MetallicRoughnessTexture = null,
                o => o.EmissiveTexture = Guid.NewGuid(),
                o => o.BaseColor = new[] { 0.25f, 0.5f, 0.75f, 0.9f },
                o => o.Emissive = null,
                o => o.Metallic = 0f,
                o => o.Roughness = null,
                o => o.AlphaMode = 2,
                o => o.AlphaCutoff = 0.5f,
                o => o.DoubleSided = false,
                o => o.BaseColorTransform = null,
                o => o.NormalTransform.Scale = new[] { 4f, 5f },
                o => o.MetallicRoughnessTransform.Rotation = 1.5f,
                o => o.EmissiveTransform.Offset = new[] { 1f, 2f },
            };
            foreach (Action<GltfOverride> change in changes)
            {
                GltfOverride changed = Full();
                change(changed);
                Assert.That(changed, Is.Not.EqualTo(Full()));
            }
        }

        [Test]
        public void ZeroAndAbsentAreNotEqual()
        {
            Assert.That(new GltfOverride { Metallic = 0f }, Is.Not.EqualTo(new GltfOverride()));
        }

        [Test]
        public void TheCopyIsDeep()
        {
            GltfOverride original = Full();
            GltfOverride copy = original.Copy();
            Assert.That(copy, Is.EqualTo(original));

            copy.BaseColor[0] = 0.9f;
            copy.Emissive[1] = 0.9f;
            copy.BaseColorTransform.Offset[0] = 9f;
            copy.NormalTransform.Scale[1] = 9f;
            copy.EmissiveTransform.Rotation = 9f;

            Assert.That(original, Is.EqualTo(Full()), "nothing in the original moved");
            Assert.That(copy, Is.Not.EqualTo(original));
        }
    }
}
