using System;
using System.Collections.Generic;
using System.Linq;
using ProtoBuf;

namespace Halcyon.Framework.Materials
{
    /// <summary>
    /// One face's texture transform override (the viewer's <c>ti</c> entry, <c>LLGLTFMaterial::applyOverrideLLSD</c>): an optional offset pair, an optional scale pair and an
    /// optional rotation. Absent means "not overridden"; an explicit zero is present (handoff brief 17 stage a, ADR 0042 point 1). The field numbers are a stored format and are
    /// never reused (ADR thoosa/0001).
    /// </summary>
    [ProtoContract]
    public sealed class GltfTextureTransform : IEquatable<GltfTextureTransform>
    {
        /// <summary>The offset, x then y, or null when not overridden.</summary>
        [ProtoMember(1)]
        public float[] Offset { get; set; }

        /// <summary>The scale, x then y, or null when not overridden.</summary>
        [ProtoMember(2)]
        public float[] Scale { get; set; }

        /// <summary>The rotation in radians, or null when not overridden.</summary>
        [ProtoMember(3)]
        public float? Rotation { get; set; }

        /// <summary>True when none of the three is present.</summary>
        public bool IsEmpty
        {
            get { return Offset == null && Scale == null && Rotation == null; }
        }

        public GltfTextureTransform Copy()
        {
            return new GltfTextureTransform
            {
                Offset = Offset == null ? null : (float[])Offset.Clone(),
                Scale = Scale == null ? null : (float[])Scale.Clone(),
                Rotation = Rotation,
            };
        }

        public bool Equals(GltfTextureTransform other)
        {
            if (ReferenceEquals(other, null))
                return false;
            return GltfOverride.SameNumbers(Offset, other.Offset) && GltfOverride.SameNumbers(Scale, other.Scale) && Nullable.Equals(Rotation, other.Rotation);
        }

        public override bool Equals(object obj)
        {
            return Equals(obj as GltfTextureTransform);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(GltfOverride.HashNumbers(Offset), GltfOverride.HashNumbers(Scale), Rotation);
        }
    }

    /// <summary>
    /// A face's PBR material override (handoff brief 17 stage a, ADR 0042 point 1): the values a face overrides on its glTF material, each optional, with the viewer's
    /// own meaning (<c>LLGLTFMaterial::getOverrideLLSD</c> and <c>applyOverrideLLSD</c>). A Halcyon record, never the client's text: a record read from anywhere passes
    /// <see cref="Normalise"/> before it is kept or sent.
    ///
    /// The protobuf field numbers are a stored format (the record is carried by <see cref="RenderMaterials"/> as member 2) and are never reused: 1 face; 2 to 5 the base colour,
    /// normal, metallic-roughness and emissive texture ids; 6 base colour; 7 emissive; 8 metallic; 9 roughness; 10 alpha mode; 11 alpha cutoff; 12 double sided; 13 to 16 the
    /// texture transforms of the same four textures.
    /// </summary>
    [ProtoContract]
    public sealed partial class GltfOverride : IEquatable<GltfOverride>
    {
        /// <summary>The viewers index every face into an array of this size (<c>applyOverrideMessage</c>); a face at or above it is never kept.</summary>
        public const int MaxFaces = 45;

        /// <summary>The magnitude a texture transform component is clamped to.</summary>
        public const float MaxTransformMagnitude = 1e6f;

        /// <summary>The texture id that means "override to no texture" (the viewer's <c>GLTF_OVERRIDE_NULL_UUID</c>); it is kept as itself.</summary>
        public static readonly Guid OverrideToNoTexture = new Guid("ffffffff-ffff-ffff-ffff-ffffffffffff");

        [ProtoMember(1)]
        public uint Face { get; set; }

        [ProtoMember(2)]
        public Guid? BaseColorTexture { get; set; }

        [ProtoMember(3)]
        public Guid? NormalTexture { get; set; }

        [ProtoMember(4)]
        public Guid? MetallicRoughnessTexture { get; set; }

        [ProtoMember(5)]
        public Guid? EmissiveTexture { get; set; }

        /// <summary>Red, green, blue, alpha; or null.</summary>
        [ProtoMember(6)]
        public float[] BaseColor { get; set; }

        /// <summary>Red, green, blue; or null.</summary>
        [ProtoMember(7)]
        public float[] Emissive { get; set; }

        [ProtoMember(8)]
        public float? Metallic { get; set; }

        [ProtoMember(9)]
        public float? Roughness { get; set; }

        /// <summary>0 opaque, 1 blend, 2 mask.</summary>
        [ProtoMember(10)]
        public int? AlphaMode { get; set; }

        [ProtoMember(11)]
        public float? AlphaCutoff { get; set; }

        [ProtoMember(12)]
        public bool? DoubleSided { get; set; }

        [ProtoMember(13)]
        public GltfTextureTransform BaseColorTransform { get; set; }

        [ProtoMember(14)]
        public GltfTextureTransform NormalTransform { get; set; }

        [ProtoMember(15)]
        public GltfTextureTransform MetallicRoughnessTransform { get; set; }

        [ProtoMember(16)]
        public GltfTextureTransform EmissiveTransform { get; set; }

        /// <summary>True when no field is present (the face alone is not an override).</summary>
        public bool IsEmpty
        {
            get
            {
                return BaseColorTexture == null && NormalTexture == null && MetallicRoughnessTexture == null && EmissiveTexture == null
                    && BaseColor == null && Emissive == null
                    && Metallic == null && Roughness == null && AlphaMode == null && AlphaCutoff == null && DoubleSided == null
                    && IsNothing(BaseColorTransform) && IsNothing(NormalTransform) && IsNothing(MetallicRoughnessTransform) && IsNothing(EmissiveTransform);
            }
        }

        private static bool IsNothing(GltfTextureTransform transform)
        {
            return transform == null || transform.IsEmpty;
        }

        /// <summary>
        /// Checks and corrects this record in place. Returns false, and the record is to be dropped, for a face of 45 or more or any number that is not finite. Otherwise: metallic,
        /// roughness, alpha cutoff and every colour component are clamped to 0..1, the alpha mode to 0..2 and every transform component to a magnitude of 1e6; a null texture id
        /// is "absent" (the override-to-none id is kept as itself); a list of numbers of the wrong length, and a transform with nothing left in it, is absent.
        /// </summary>
        public bool Normalise()
        {
            if (Face >= MaxFaces)
                return false;

            BaseColorTexture = TextureId(BaseColorTexture);
            NormalTexture = TextureId(NormalTexture);
            MetallicRoughnessTexture = TextureId(MetallicRoughnessTexture);
            EmissiveTexture = TextureId(EmissiveTexture);

            float[] baseColor = BaseColor;
            float[] emissive = Emissive;
            float? metallic = Metallic;
            float? roughness = Roughness;
            float? alphaCutoff = AlphaCutoff;
            if (!Numbers(ref baseColor, 4, 0f, 1f) || !Numbers(ref emissive, 3, 0f, 1f)
                || !Number(ref metallic, 0f, 1f) || !Number(ref roughness, 0f, 1f) || !Number(ref alphaCutoff, 0f, 1f))
                return false;
            BaseColor = baseColor;
            Emissive = emissive;
            Metallic = metallic;
            Roughness = roughness;
            AlphaCutoff = alphaCutoff;

            if (AlphaMode.HasValue)
                AlphaMode = Math.Min(2, Math.Max(0, AlphaMode.Value));

            GltfTextureTransform baseColorTransform = BaseColorTransform;
            GltfTextureTransform normalTransform = NormalTransform;
            GltfTextureTransform metallicRoughnessTransform = MetallicRoughnessTransform;
            GltfTextureTransform emissiveTransform = EmissiveTransform;
            if (!Transform(ref baseColorTransform) || !Transform(ref normalTransform) || !Transform(ref metallicRoughnessTransform) || !Transform(ref emissiveTransform))
                return false;
            BaseColorTransform = baseColorTransform;
            NormalTransform = normalTransform;
            MetallicRoughnessTransform = metallicRoughnessTransform;
            EmissiveTransform = emissiveTransform;

            return true;
        }

        private static Guid? TextureId(Guid? id)
        {
            return id.HasValue && id.Value == Guid.Empty ? null : id;
        }

        private static bool Number(ref float? value, float min, float max)
        {
            if (!value.HasValue)
                return true;
            if (!float.IsFinite(value.Value))
                return false;
            value = Math.Min(max, Math.Max(min, value.Value));
            return true;
        }

        private static bool Numbers(ref float[] values, int length, float min, float max)
        {
            if (values == null)
                return true;
            if (values.Length != length)
            {
                values = null;
                return true;
            }
            for (int i = 0; i < values.Length; i++)
            {
                if (!float.IsFinite(values[i]))
                    return false;
                values[i] = Math.Min(max, Math.Max(min, values[i]));
            }
            return true;
        }

        private static bool Transform(ref GltfTextureTransform transform)
        {
            if (transform == null)
                return true;
            float[] offset = transform.Offset;
            float[] scale = transform.Scale;
            float? rotation = transform.Rotation;
            if (!Numbers(ref offset, 2, -MaxTransformMagnitude, MaxTransformMagnitude)
                || !Numbers(ref scale, 2, -MaxTransformMagnitude, MaxTransformMagnitude)
                || !Number(ref rotation, -MaxTransformMagnitude, MaxTransformMagnitude))
                return false;
            transform.Offset = offset;
            transform.Scale = scale;
            transform.Rotation = rotation;
            if (transform.IsEmpty)
                transform = null;
            return true;
        }

        /// <summary>A deep copy: no array or transform is shared with this record.</summary>
        public GltfOverride Copy()
        {
            return new GltfOverride
            {
                Face = Face,
                BaseColorTexture = BaseColorTexture,
                NormalTexture = NormalTexture,
                MetallicRoughnessTexture = MetallicRoughnessTexture,
                EmissiveTexture = EmissiveTexture,
                BaseColor = BaseColor == null ? null : (float[])BaseColor.Clone(),
                Emissive = Emissive == null ? null : (float[])Emissive.Clone(),
                Metallic = Metallic,
                Roughness = Roughness,
                AlphaMode = AlphaMode,
                AlphaCutoff = AlphaCutoff,
                DoubleSided = DoubleSided,
                BaseColorTransform = BaseColorTransform == null ? null : BaseColorTransform.Copy(),
                NormalTransform = NormalTransform == null ? null : NormalTransform.Copy(),
                MetallicRoughnessTransform = MetallicRoughnessTransform == null ? null : MetallicRoughnessTransform.Copy(),
                EmissiveTransform = EmissiveTransform == null ? null : EmissiveTransform.Copy(),
            };
        }

        public bool Equals(GltfOverride other)
        {
            if (ReferenceEquals(other, null))
                return false;
            if (ReferenceEquals(other, this))
                return true;
            return Face == other.Face
                && BaseColorTexture == other.BaseColorTexture && NormalTexture == other.NormalTexture
                && MetallicRoughnessTexture == other.MetallicRoughnessTexture && EmissiveTexture == other.EmissiveTexture
                && SameNumbers(BaseColor, other.BaseColor) && SameNumbers(Emissive, other.Emissive)
                && Nullable.Equals(Metallic, other.Metallic) && Nullable.Equals(Roughness, other.Roughness)
                && AlphaMode == other.AlphaMode && Nullable.Equals(AlphaCutoff, other.AlphaCutoff) && DoubleSided == other.DoubleSided
                && Object.Equals(BaseColorTransform, other.BaseColorTransform) && Object.Equals(NormalTransform, other.NormalTransform)
                && Object.Equals(MetallicRoughnessTransform, other.MetallicRoughnessTransform) && Object.Equals(EmissiveTransform, other.EmissiveTransform);
        }

        public override bool Equals(object obj)
        {
            return Equals(obj as GltfOverride);
        }

        public override int GetHashCode()
        {
            HashCode hash = new HashCode();
            hash.Add(Face);
            hash.Add(BaseColorTexture);
            hash.Add(NormalTexture);
            hash.Add(MetallicRoughnessTexture);
            hash.Add(EmissiveTexture);
            hash.Add(HashNumbers(BaseColor));
            hash.Add(HashNumbers(Emissive));
            hash.Add(Metallic);
            hash.Add(Roughness);
            hash.Add(AlphaMode);
            hash.Add(AlphaCutoff);
            hash.Add(DoubleSided);
            hash.Add(BaseColorTransform);
            hash.Add(NormalTransform);
            hash.Add(MetallicRoughnessTransform);
            hash.Add(EmissiveTransform);
            return hash.ToHashCode();
        }

        internal static bool SameNumbers(float[] a, float[] b)
        {
            if (a == null || b == null)
                return a == null && b == null;
            return a.SequenceEqual(b);
        }

        internal static int HashNumbers(float[] values)
        {
            if (values == null)
                return 0;
            HashCode hash = new HashCode();
            foreach (float value in values)
                hash.Add(value);
            return hash.ToHashCode();
        }
    }
}
