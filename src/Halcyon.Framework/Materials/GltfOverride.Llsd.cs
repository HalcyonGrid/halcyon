using System;
using System.Globalization;
using LibreMetaverse;
using LibreMetaverse.StructuredData;

namespace Halcyon.Framework.Materials
{
    /// <summary>
    /// The short keys of the viewer's override map (<c>LLGLTFMaterial::getOverrideLLSD</c> and <c>applyOverrideLLSD</c>), one place for every writer and reader of it: the streaming
    /// message of ADR 0042 writes them as notation (<see cref="GltfOverrideMessage"/>), the terrain's <c>ModifyRegion</c> reads and writes them as LLSD
    /// (<see cref="GltfOverride.FromLlsd"/>, <see cref="GltfOverride.ToLlsd"/>, ADR 0043 point 6).
    /// </summary>
    internal static class GltfOverrideKeys
    {
        public const string Textures = "tex";
        public const string BaseColor = "bc";
        public const string Emissive = "ec";
        public const string Metallic = "mf";
        public const string Roughness = "rf";
        public const string AlphaMode = "am";
        public const string AlphaCutoff = "ac";
        public const string DoubleSided = "ds";
        public const string Transforms = "ti";
        public const string Offset = "o";
        public const string Scale = "s";
        public const string Rotation = "r";

        /// <summary>The viewer's arrays of textures and transforms hold at most this many entries (one per texture the material has).</summary>
        public const int MaxTextures = 4;
    }

    public sealed partial class GltfOverride
    {
        /// <summary>
        /// Reads one override map in the viewer's short keys (the ModifyRegion body's entries, ADR 0043 point 6) into a record, strictly. Returns false, and <paramref name="result"/> is
        /// null, for a value of the wrong <b>shape</b> (a <c>tex</c> or <c>ti</c> of more than four entries, a colour of the wrong count, a string or a map where a number is
        /// wanted, an <c>am</c> that is not an integer, a <c>ds</c> that is not a boolean, a transform that is not a map) and for a number that is not finite (NaN, infinity, or too large for a
        /// single-precision value). An integer where a real is wanted is accepted and unknown keys are ignored. Otherwise the record has passed <see cref="Normalise"/>: out of range numbers
        /// are clamped as for faces and a null texture id is absent. The face is 0: the slot is the caller's.
        /// </summary>
        public static bool FromLlsd(OSDMap map, out GltfOverride result)
        {
            result = null;
            if (map == null)
                return false;

            GltfOverride record = new GltfOverride();
            if (map.TryGetValue(GltfOverrideKeys.Textures, out OSD tex))
            {
                if (!(tex is OSDArray textures) || textures.Count > GltfOverrideKeys.MaxTextures)
                    return false;
                Guid?[] ids = new Guid?[GltfOverrideKeys.MaxTextures];
                for (int i = 0; i < textures.Count; i++)
                {
                    OSD entry = textures[i];
                    if (entry.Type == OSDType.Unknown)
                        continue;
                    if (entry.Type != OSDType.UUID)
                        return false;
                    ids[i] = entry.AsUUID().Guid;
                }
                record.BaseColorTexture = ids[0];
                record.NormalTexture = ids[1];
                record.MetallicRoughnessTexture = ids[2];
                record.EmissiveTexture = ids[3];
            }

            if (!ReadNumbers(map, GltfOverrideKeys.BaseColor, 4, out float[] baseColor)
                || !ReadNumbers(map, GltfOverrideKeys.Emissive, 3, out float[] emissive)
                || !ReadNumber(map, GltfOverrideKeys.Metallic, out float? metallic)
                || !ReadNumber(map, GltfOverrideKeys.Roughness, out float? roughness)
                || !ReadNumber(map, GltfOverrideKeys.AlphaCutoff, out float? alphaCutoff))
                return false;
            record.BaseColor = baseColor;
            record.Emissive = emissive;
            record.Metallic = metallic;
            record.Roughness = roughness;
            record.AlphaCutoff = alphaCutoff;

            if (map.TryGetValue(GltfOverrideKeys.AlphaMode, out OSD mode))
            {
                if (mode.Type != OSDType.Integer)
                    return false;
                record.AlphaMode = mode.AsInteger();
            }

            if (map.TryGetValue(GltfOverrideKeys.DoubleSided, out OSD sided))
            {
                if (sided.Type != OSDType.Boolean)
                    return false;
                record.DoubleSided = sided.AsBoolean();
            }

            if (map.TryGetValue(GltfOverrideKeys.Transforms, out OSD ti))
            {
                if (!(ti is OSDArray infos) || infos.Count > GltfOverrideKeys.MaxTextures)
                    return false;
                GltfTextureTransform[] transforms = new GltfTextureTransform[GltfOverrideKeys.MaxTextures];
                for (int i = 0; i < infos.Count; i++)
                {
                    if (infos[i].Type == OSDType.Unknown)
                        continue;
                    if (!(infos[i] is OSDMap info) || !ReadTransform(info, out transforms[i]))
                        return false;
                }
                record.BaseColorTransform = transforms[0];
                record.NormalTransform = transforms[1];
                record.MetallicRoughnessTransform = transforms[2];
                record.EmissiveTransform = transforms[3];
            }

            if (!record.Normalise())
                return false;
            result = record;
            return true;
        }

        private static bool ReadTransform(OSDMap info, out GltfTextureTransform transform)
        {
            transform = null;
            if (!ReadNumbers(info, GltfOverrideKeys.Offset, 2, out float[] offset)
                || !ReadNumbers(info, GltfOverrideKeys.Scale, 2, out float[] scale)
                || !ReadNumber(info, GltfOverrideKeys.Rotation, out float? rotation))
                return false;
            transform = new GltfTextureTransform { Offset = offset, Scale = scale, Rotation = rotation };
            return true;
        }

        // A number is an LLSD real or integer; the single-precision cast turns a double that a single cannot hold into an infinity, which Normalise refuses.
        private static bool TryNumber(OSD value, out float number)
        {
            number = 0f;
            if (value.Type != OSDType.Real && value.Type != OSDType.Integer)
                return false;
            number = (float)value.AsReal();
            return true;
        }

        private static bool ReadNumber(OSDMap map, string key, out float? number)
        {
            number = null;
            if (!map.TryGetValue(key, out OSD value))
                return true;
            if (!TryNumber(value, out float read))
                return false;
            number = read;
            return true;
        }

        private static bool ReadNumbers(OSDMap map, string key, int count, out float[] numbers)
        {
            numbers = null;
            if (!map.TryGetValue(key, out OSD value))
                return true;
            if (!(value is OSDArray array) || array.Count != count)
                return false;
            float[] read = new float[count];
            for (int i = 0; i < count; i++)
            {
                if (!TryNumber(array[i], out read[i]))
                    return false;
            }
            numbers = read;
            return true;
        }

        /// <summary>
        /// The record as the viewer's override map (<c>LLGLTFMaterial::getOverrideLLSD</c> shape): the writer of the <c>ModifyRegion</c> answer. The observer's invariants hold by construction,
        /// whatever this record holds: it is checked on a copy first (<see cref="Normalise"/>; a record that cannot be made valid, one with a number that is not finite, is written as the empty map,
        /// "no override"), so at most four <c>tex</c> and four <c>ti</c> entries, an <c>am</c> of 0 to 2, every number finite. Each number is written as the shortest text that reads back as
        /// the same single-precision value. The face is not written; the caller's position in its array is the slot.
        /// </summary>
        public OSDMap ToLlsd()
        {
            OSDMap map = new OSDMap();
            GltfOverride o = Copy();
            if (!o.Normalise() || o.IsEmpty)
                return map;

            Guid?[] textures = { o.BaseColorTexture, o.NormalTexture, o.MetallicRoughnessTexture, o.EmissiveTexture };
            int lastTexture = Array.FindLastIndex(textures, t => t.HasValue);
            if (lastTexture >= 0)
            {
                OSDArray array = new OSDArray();
                for (int i = 0; i <= lastTexture && i < GltfOverrideKeys.MaxTextures; i++)
                    array.Add(textures[i].HasValue ? OSD.FromUUID(new UUID(textures[i].Value)) : new OSD());
                map[GltfOverrideKeys.Textures] = array;
            }

            if (o.BaseColor != null)
                map[GltfOverrideKeys.BaseColor] = Reals(o.BaseColor);
            if (o.Emissive != null)
                map[GltfOverrideKeys.Emissive] = Reals(o.Emissive);
            if (o.Metallic.HasValue)
                map[GltfOverrideKeys.Metallic] = Real(o.Metallic.Value);
            if (o.Roughness.HasValue)
                map[GltfOverrideKeys.Roughness] = Real(o.Roughness.Value);
            if (o.AlphaMode.HasValue)
                map[GltfOverrideKeys.AlphaMode] = OSD.FromInteger(Math.Min(2, Math.Max(0, o.AlphaMode.Value)));
            if (o.AlphaCutoff.HasValue)
                map[GltfOverrideKeys.AlphaCutoff] = Real(o.AlphaCutoff.Value);
            if (o.DoubleSided.HasValue)
                map[GltfOverrideKeys.DoubleSided] = OSD.FromBoolean(o.DoubleSided.Value);

            GltfTextureTransform[] transforms = { o.BaseColorTransform, o.NormalTransform, o.MetallicRoughnessTransform, o.EmissiveTransform };
            int lastTransform = Array.FindLastIndex(transforms, t => t != null && !t.IsEmpty);
            if (lastTransform >= 0)
            {
                OSDArray array = new OSDArray();
                for (int i = 0; i <= lastTransform && i < GltfOverrideKeys.MaxTextures; i++)
                {
                    if (transforms[i] == null || transforms[i].IsEmpty)
                    {
                        array.Add(new OSD());
                        continue;
                    }
                    OSDMap info = new OSDMap();
                    if (transforms[i].Offset != null)
                        info[GltfOverrideKeys.Offset] = Reals(transforms[i].Offset);
                    if (transforms[i].Scale != null)
                        info[GltfOverrideKeys.Scale] = Reals(transforms[i].Scale);
                    if (transforms[i].Rotation.HasValue)
                        info[GltfOverrideKeys.Rotation] = Real(transforms[i].Rotation.Value);
                    array.Add(info);
                }
                map[GltfOverrideKeys.Transforms] = array;
            }
            return map;
        }

        private static OSDArray Reals(float[] values)
        {
            OSDArray array = new OSDArray();
            foreach (float value in values)
                array.Add(Real(value));
            return array;
        }

        // The shortest text that reads back as the same single-precision value, as a double (a float widened to a double writes 17 digits).
        private static OSD Real(float value)
        {
            return OSD.FromReal(double.Parse(value.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
        }
    }
}
