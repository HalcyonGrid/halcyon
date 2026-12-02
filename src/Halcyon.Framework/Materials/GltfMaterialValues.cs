using System;
using System.Linq;

namespace Halcyon.Framework.Materials
{
    /// <summary>One texture's <c>KHR_texture_transform</c> as the viewer reads it: offset, scale, rotation in radians. The defaults are the glTF defaults.</summary>
    public sealed class GltfTransformValues : IEquatable<GltfTransformValues>
    {
        public float OffsetX { get; set; }
        public float OffsetY { get; set; }
        public float ScaleX { get; set; } = 1f;
        public float ScaleY { get; set; } = 1f;
        public float Rotation { get; set; }

        /// <summary>True when every component is its default (the viewer then writes no transform at all).</summary>
        public bool IsDefault
        {
            get { return OffsetX == 0f && OffsetY == 0f && ScaleX == 1f && ScaleY == 1f && Rotation == 0f; }
        }

        public GltfTransformValues Copy()
        {
            return new GltfTransformValues { OffsetX = OffsetX, OffsetY = OffsetY, ScaleX = ScaleX, ScaleY = ScaleY, Rotation = Rotation };
        }

        public bool Equals(GltfTransformValues other)
        {
            return other != null && OffsetX == other.OffsetX && OffsetY == other.OffsetY && ScaleX == other.ScaleX && ScaleY == other.ScaleY && Rotation == other.Rotation;
        }

        public override bool Equals(object obj)
        {
            return Equals(obj as GltfTransformValues);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(OffsetX, OffsetY, ScaleX, ScaleY, Rotation);
        }
    }

    /// <summary>
    /// A PBR material as the viewer holds it once it has read a material asset (<c>LLGLTFMaterial::setFromModel</c> in <c>llgltfmaterial.cpp</c> and <c>setFromTexture</c> in <c>llgltfmaterial_templates.h</c>,
    /// handoff brief 17 stage b, ADR 0042 point 3): four texture ids and their transforms, the factors, the alpha mode and cutoff, double sidedness and the two <c>extras</c> flags. Everything else a
    /// glTF document can say is not part of a Halcyon material. The defaults are the glTF defaults (<c>LLGLTFMaterial::sDefault</c>). The texture slots are in the viewer's order: base colour, normal,
    /// metallic-roughness, emissive; a null id (<see cref="Guid.Empty"/>) is "no texture".
    /// </summary>
    public sealed class GltfMaterialValues : IEquatable<GltfMaterialValues>
    {
        public const int BaseColorSlot = 0;
        public const int NormalSlot = 1;
        public const int MetallicRoughnessSlot = 2;
        public const int EmissiveSlot = 3;
        public const int SlotCount = 4;

        public const float DefaultAlphaCutoff = 0.5f;

        public Guid[] TextureIds { get; } = new Guid[SlotCount];

        public GltfTransformValues[] Transforms { get; } = new[] { new GltfTransformValues(), new GltfTransformValues(), new GltfTransformValues(), new GltfTransformValues() };

        /// <summary>Red, green, blue, alpha.</summary>
        public float[] BaseColor { get; } = new[] { 1f, 1f, 1f, 1f };

        /// <summary>Red, green, blue.</summary>
        public float[] Emissive { get; } = new[] { 0f, 0f, 0f };

        public float Metallic { get; set; } = 1f;

        public float Roughness { get; set; } = 1f;

        /// <summary>0 opaque, 1 blend, 2 mask.</summary>
        public int AlphaMode { get; set; }

        public float AlphaCutoff { get; set; } = DefaultAlphaCutoff;

        public bool DoubleSided { get; set; }

        /// <summary>The <c>extras</c> flag <c>override_alpha_mode</c>: the alpha mode is overridden to its default (only meaningful in an override).</summary>
        public bool OverrideAlphaMode { get; set; }

        /// <summary>The <c>extras</c> flag <c>override_double_sided</c>.</summary>
        public bool OverrideDoubleSided { get; set; }

        /// <summary>The glTF defaults: what a blank material is.</summary>
        public static GltfMaterialValues Default()
        {
            return new GltfMaterialValues();
        }

        public GltfMaterialValues Copy()
        {
            GltfMaterialValues copy = new GltfMaterialValues { Metallic = Metallic, Roughness = Roughness, AlphaMode = AlphaMode, AlphaCutoff = AlphaCutoff, DoubleSided = DoubleSided,
                OverrideAlphaMode = OverrideAlphaMode, OverrideDoubleSided = OverrideDoubleSided };
            Array.Copy(TextureIds, copy.TextureIds, SlotCount);
            Array.Copy(BaseColor, copy.BaseColor, BaseColor.Length);
            Array.Copy(Emissive, copy.Emissive, Emissive.Length);
            for (int i = 0; i < SlotCount; i++)
                copy.Transforms[i] = Transforms[i].Copy();
            return copy;
        }

        public bool Equals(GltfMaterialValues other)
        {
            return other != null
                && TextureIds.SequenceEqual(other.TextureIds) && Transforms.SequenceEqual(other.Transforms)
                && BaseColor.SequenceEqual(other.BaseColor) && Emissive.SequenceEqual(other.Emissive)
                && Metallic == other.Metallic && Roughness == other.Roughness && AlphaMode == other.AlphaMode && AlphaCutoff == other.AlphaCutoff
                && DoubleSided == other.DoubleSided && OverrideAlphaMode == other.OverrideAlphaMode && OverrideDoubleSided == other.OverrideDoubleSided;
        }

        public override bool Equals(object obj)
        {
            return Equals(obj as GltfMaterialValues);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(TextureIds[0], TextureIds[1], TextureIds[2], TextureIds[3], Metallic, Roughness, AlphaMode, AlphaCutoff);
        }
    }
}
