using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Halcyon.Framework.Materials
{
    /// <summary>
    /// The encoder of one prim's override message (handoff brief 17 stage a, ADR 0042 point 4): the data of a <c>GenericStreamingMessage</c> of method 0x4175, LLSD notation
    /// <c>{'id':i&lt;local id&gt;,'te':[faces],'od':[one override map per face]}</c> with the viewer's short keys (<c>LLGLTFMaterial::applyOverrideLLSD</c>; the notation is
    /// <c>LLSDNotationFormatter</c>'s). Written with a <see cref="StringBuilder"/> and not a general LLSD writer, so the size is known.
    ///
    /// The observer's limits are invariants here, each of them a memory-safety bug in the viewer if crossed: never more than <see cref="MaxBytes"/> (the viewer copies the data
    /// into a fixed buffer of that size), only faces below 45 (it indexes an array of 45), at most four <c>tex</c> entries, an alpha mode of 0 to 2.
    /// </summary>
    public static class GltfOverrideMessage
    {
        /// <summary>The viewer's buffer for the message data (<c>LLGenericStreamingMessage::unpack</c>).</summary>
        public const int MaxBytes = 7168;

        /// <summary>
        /// The message for one prim whose local id is <paramref name="localId"/>, listing the overrides of faces below <paramref name="faceCount"/> and below 45, in ascending
        /// face order. Every record is checked on a copy first (a record that fails <see cref="GltfOverride.Normalise"/>, an empty one and a second record for a face are left
        /// out), so the invariants hold whatever the caller passes. If the set is too large for <see cref="MaxBytes"/> the highest faces are dropped until it fits: callers that
        /// must not lose an override check <see cref="Fits"/> first and refuse the change.
        /// </summary>
        public static byte[] Encode(uint localId, IReadOnlyList<GltfOverride> overrides, int faceCount)
        {
            List<Part> parts = Parts(overrides, faceCount);
            int idLength = IdText(localId).Length;
            while (parts.Count > 0 && Length(idLength, parts) > MaxBytes)
                parts.RemoveAt(parts.Count - 1);
            return Encoding.ASCII.GetBytes(Build(localId, parts));
        }

        /// <summary>
        /// The size of the whole message for these overrides, measured with the longest local id (<c>-2147483648</c>) and never cut to the limit: the number a change is held to.
        /// </summary>
        public static int EncodedSize(IReadOnlyList<GltfOverride> overrides, int faceCount)
        {
            return Length(IdText(0x80000000u).Length, Parts(overrides, faceCount));
        }

        /// <summary>True when the whole message for these overrides is at most <see cref="MaxBytes"/>, whatever the local id.</summary>
        public static bool Fits(IReadOnlyList<GltfOverride> overrides, int faceCount)
        {
            return EncodedSize(overrides, faceCount) <= MaxBytes;
        }

        private sealed class Part
        {
            public string Face;
            public string Map;
        }

        private static List<Part> Parts(IReadOnlyList<GltfOverride> overrides, int faceCount)
        {
            List<Part> parts = new List<Part>();
            if (overrides == null)
                return parts;

            List<GltfOverride> checkedCopies = new List<GltfOverride>();
            foreach (GltfOverride given in overrides)
            {
                if (given == null)
                    continue;
                GltfOverride copy = given.Copy();
                if (!copy.Normalise() || copy.IsEmpty || copy.Face >= faceCount || copy.Face >= GltfOverride.MaxFaces)
                    continue;
                checkedCopies.Add(copy);
            }

            uint? previous = null;
            foreach (GltfOverride o in checkedCopies.OrderBy(c => c.Face))   // a stable sort: of two records for a face the first given stays first
            {
                if (previous == o.Face)
                    continue;
                previous = o.Face;
                parts.Add(new Part { Face = "i" + o.Face.ToString(CultureInfo.InvariantCulture), Map = Map(o) });
            }
            return parts;
        }

        private static string IdText(uint localId)
        {
            return "i" + unchecked((int)localId).ToString(CultureInfo.InvariantCulture);
        }

        private const string Open = "{'id':";
        private const string TeOpen = ",'te':[";
        private const string OdOpen = "],'od':[";
        private const string Close = "]}";

        private static int Length(int idLength, List<Part> parts)
        {
            int length = Open.Length + idLength + TeOpen.Length + OdOpen.Length + Close.Length;
            foreach (Part part in parts)
                length += part.Face.Length + part.Map.Length;
            if (parts.Count > 1)
                length += 2 * (parts.Count - 1);   // the commas of the two arrays
            return length;
        }

        private static string Build(uint localId, List<Part> parts)
        {
            StringBuilder text = new StringBuilder();
            text.Append(Open).Append(IdText(localId)).Append(TeOpen);
            for (int i = 0; i < parts.Count; i++)
            {
                if (i > 0)
                    text.Append(',');
                text.Append(parts[i].Face);
            }
            text.Append(OdOpen);
            for (int i = 0; i < parts.Count; i++)
            {
                if (i > 0)
                    text.Append(',');
                text.Append(parts[i].Map);
            }
            text.Append(Close);
            return text.ToString();
        }

        // One face's override map: the keys in the viewer's order, only what is present.
        private static string Map(GltfOverride o)
        {
            StringBuilder map = new StringBuilder();
            map.Append('{');
            bool first = true;

            Guid?[] textures = { o.BaseColorTexture, o.NormalTexture, o.MetallicRoughnessTexture, o.EmissiveTexture };
            int lastTexture = Array.FindLastIndex(textures, t => t.HasValue);
            if (lastTexture >= 0)
            {
                Key(map, ref first, GltfOverrideKeys.Textures);
                map.Append('[');
                for (int i = 0; i <= lastTexture && i < 4; i++)
                {
                    if (i > 0)
                        map.Append(',');
                    if (textures[i].HasValue)
                        map.Append('u').Append(textures[i].Value.ToString("D", CultureInfo.InvariantCulture));
                    else
                        map.Append('!');
                }
                map.Append(']');
            }

            if (o.BaseColor != null)
            {
                Key(map, ref first, GltfOverrideKeys.BaseColor);
                Reals(map, o.BaseColor);
            }
            if (o.Emissive != null)
            {
                Key(map, ref first, GltfOverrideKeys.Emissive);
                Reals(map, o.Emissive);
            }
            if (o.Metallic.HasValue)
            {
                Key(map, ref first, GltfOverrideKeys.Metallic);
                map.Append(Real(o.Metallic.Value));
            }
            if (o.Roughness.HasValue)
            {
                Key(map, ref first, GltfOverrideKeys.Roughness);
                map.Append(Real(o.Roughness.Value));
            }
            if (o.AlphaMode.HasValue)
            {
                Key(map, ref first, GltfOverrideKeys.AlphaMode);
                map.Append('i').Append(Math.Min(2, Math.Max(0, o.AlphaMode.Value)).ToString(CultureInfo.InvariantCulture));
            }
            if (o.AlphaCutoff.HasValue)
            {
                Key(map, ref first, GltfOverrideKeys.AlphaCutoff);
                map.Append(Real(o.AlphaCutoff.Value));
            }
            if (o.DoubleSided.HasValue)
            {
                Key(map, ref first, GltfOverrideKeys.DoubleSided);
                map.Append(o.DoubleSided.Value ? '1' : '0');
            }

            GltfTextureTransform[] transforms = { o.BaseColorTransform, o.NormalTransform, o.MetallicRoughnessTransform, o.EmissiveTransform };
            int lastTransform = Array.FindLastIndex(transforms, t => t != null && !t.IsEmpty);
            if (lastTransform >= 0)
            {
                Key(map, ref first, GltfOverrideKeys.Transforms);
                map.Append('[');
                for (int i = 0; i <= lastTransform && i < 4; i++)
                {
                    if (i > 0)
                        map.Append(',');
                    if (transforms[i] == null || transforms[i].IsEmpty)
                    {
                        map.Append('!');
                        continue;
                    }

                    map.Append('{');
                    bool firstPart = true;
                    if (transforms[i].Offset != null)
                    {
                        Key(map, ref firstPart, GltfOverrideKeys.Offset);
                        Reals(map, transforms[i].Offset);
                    }
                    if (transforms[i].Scale != null)
                    {
                        Key(map, ref firstPart, GltfOverrideKeys.Scale);
                        Reals(map, transforms[i].Scale);
                    }
                    if (transforms[i].Rotation.HasValue)
                    {
                        Key(map, ref firstPart, GltfOverrideKeys.Rotation);
                        map.Append(Real(transforms[i].Rotation.Value));
                    }
                    map.Append('}');
                }
                map.Append(']');
            }

            map.Append('}');
            return map.ToString();
        }

        private static void Key(StringBuilder text, ref bool first, string key)
        {
            if (!first)
                text.Append(',');
            first = false;
            text.Append('\'').Append(key).Append("':");
        }

        private static void Reals(StringBuilder text, float[] values)
        {
            text.Append('[');
            for (int i = 0; i < values.Length; i++)
            {
                if (i > 0)
                    text.Append(',');
                text.Append(Real(values[i]));
            }
            text.Append(']');
        }

        // The shortest text that reads back as the same single-precision value, never a long double expansion; notation reals are 'r' and the number.
        private static string Real(float value)
        {
            return "r" + value.ToString("R", CultureInfo.InvariantCulture);
        }
    }
}
