using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using LibreMetaverse;
using LibreMetaverse.StructuredData;

namespace Halcyon.Framework.Materials
{
    /// <summary>
    /// The one checker of a PBR material document (handoff brief 17 stage b, ADR 0042 point 3). A material asset (asset type 57) and the <c>gltf_json</c> of a face override are glTF 2.0 documents that every
    /// observer's viewer parses with tinygltf built with its image loader, so nothing is stored that did not pass here, and what Halcyon's own paths store is Halcyon's rewrite (<see cref="ToAssetBytes"/>), never the
    /// bytes a client sent. The model is the EEP settings document check (<c>docs/environment.md</c>): the size first, on the bytes, before any parser; the depth; the viewer's own rules for what it reads; the rest dropped.
    ///
    /// What is read is what the viewer reads (<c>LLGLTFMaterial::setFromModel</c> in <c>llgltfmaterial.cpp</c> and <c>setFromTexture</c> in <c>llgltfmaterial_templates.h</c>): see <see cref="GltfMaterialValues"/>.
    /// Refused as a whole: scene data (<c>buffers</c>, <c>bufferViews</c>, <c>accessors</c>, <c>meshes</c>, <c>nodes</c>, <c>scenes</c>, <c>scene</c>, <c>skins</c>, <c>animations</c>, <c>cameras</c>), an image that is not
    /// exactly <c>{ "uri": "&lt;a UUID&gt;" }</c> (so no embedded data, path, URL, buffer view or MIME type: a viewer's image loader would decode or read it), an <c>extensionsRequired</c> other than
    /// <c>KHR_texture_transform</c>, more than one material, more than eight images or textures, a texture index or source out of range, a number that is not a finite single-precision float, a duplicate key,
    /// nesting deeper than 16, and the wrong type for a field that is kept. Clamped as the viewer clamps (metallic, roughness, alpha cutoff, alpha mode) and as the glTF specification does (colour factors 0..1), and
    /// transform components to a magnitude of 1e6. Dropped: anything else.
    ///
    /// A reason is a fixed phrase: it never carries any of the input, so it may be logged.
    /// </summary>
    public static class GltfMaterialDocument
    {
        /// <summary>The most an asset (the wrapper and its JSON) may be, in bytes, measured before any parser.</summary>
        public const int MaxAssetBytes = 16 * 1024;

        /// <summary>The most a glTF JSON text (an asset's <c>data</c>, or a <c>gltf_json</c>) may be, in UTF-8 bytes. The viewer's own maximum is 2048 for what it writes, but tinygltf writes every number with full double precision: see <see cref="MaxCanonicalJsonBytes"/>.</summary>
        public const int MaxJsonBytes = 8 * 1024;

        /// <summary>What Halcyon writes: at most this many bytes of JSON, the viewer's declared maximum (<c>LLGLTFMaterial::MAX_ASSET_LENGTH</c>), for every material the checker accepts.</summary>
        public const int MaxCanonicalJsonBytes = 2048;

        public const int MaxDepth = 16;

        public const int MaxImages = 8;

        /// <summary>The wrapper is a map of at most this many keys.</summary>
        public const int MaxWrapperKeys = 8;

        public const string AssetVersion = "1.1";
        public const string AssetType = "GLTF 2.0";

        /// <summary>The viewers' constant for the blank material (<c>BLANK_MATERIAL_ASSET_ID</c> in <c>indra_constants.cpp</c>).</summary>
        public static readonly UUID BlankAssetId = new UUID("968cbad0-4dad-d64e-71b5-72bf13ad051a");

        private const string Header = "<? LLSD/Binary ?>\n";
        private const string TransformExtension = "KHR_texture_transform";

        private static readonly string[] RefusedKeys = { "buffers", "bufferViews", "accessors", "meshes", "nodes", "scenes", "scene", "skins", "animations", "cameras" };

        // ---- the asset ----

        /// <summary>
        /// Checks the bytes of a material asset and reads the material. The size is measured first; the wrapper is an LLSD map with <c>version</c> <c>"1.0"</c> or <c>"1.1"</c>, <c>type</c> <c>"GLTF 2.0"</c> and
        /// <c>data</c>, all strings: binary by a strict reader of exactly that shape, notation and XML through <see cref="LlsdGuard"/> first.
        /// </summary>
        public static bool TryReadAsset(byte[] bytes, out GltfMaterialValues values, out string reason)
        {
            values = null;
            reason = null;

            if (bytes == null || bytes.Length == 0)
            {
                reason = "the asset is empty";
                return false;
            }
            if (bytes.Length > MaxAssetBytes)
            {
                reason = "the asset is larger than 16 KiB";
                return false;
            }

            Dictionary<string, string> map;
            if (LooksBinary(bytes))
            {
                if (!TryReadBinaryWrapper(bytes, out map))
                {
                    reason = "the wrapper is not the LLSD binary map of a material";
                    return false;
                }
            }
            else
            {
                if (!LlsdGuard.TryParse(bytes, MaxAssetBytes, MaxJsonBytes, out OSD parsed, out _))
                {
                    reason = "the wrapper is not valid LLSD";
                    return false;
                }
                if (!TryMapOfStrings(parsed, out map))
                {
                    reason = "the wrapper is not the LLSD map of a material";
                    return false;
                }
            }

            if (!map.TryGetValue("version", out string version) || (version != "1.0" && version != "1.1"))
            {
                reason = "the version is not accepted";
                return false;
            }
            if (!map.TryGetValue("type", out string type) || type != AssetType)
            {
                reason = "the type is not GLTF 2.0";
                return false;
            }
            if (!map.TryGetValue("data", out string json))
            {
                reason = "the wrapper has no data";
                return false;
            }

            return TryReadJson(json, out values, out reason);
        }

        private static bool LooksBinary(byte[] bytes)
        {
            int start = 0;
            while (start < bytes.Length && (bytes[start] == ' ' || bytes[start] == '\t' || bytes[start] == '\r' || bytes[start] == '\n'))
                start++;
            if (start + 1 < bytes.Length && bytes[start] == '<' && bytes[start + 1] == '?')
            {
                int close = IndexOf(bytes, start + 2, (byte)'?', (byte)'>', 64);
                if (close < 0)
                    return false;
                string header = Encoding.ASCII.GetString(bytes, start + 2, close - start - 2).Trim().ToLowerInvariant();
                return header == "llsd/binary";
            }
            // a header-less binary map is '{' and a count that is small: its first three count bytes are zero (notation's second character never is)
            return bytes.Length >= 5 && bytes[start] == '{' && start + 3 < bytes.Length && bytes[start + 1] == 0 && bytes[start + 2] == 0 && bytes[start + 3] == 0;
        }

        private static int IndexOf(byte[] bytes, int from, byte a, byte b, int within)
        {
            int limit = Math.Min(bytes.Length - 1, from + within);
            for (int i = from; i < limit; i++)
            {
                if (bytes[i] == a && bytes[i + 1] == b)
                    return i;
            }
            return -1;
        }

        /// <summary>The strict reader: an optional header line, <c>{</c>, a count of at most eight, then that many <c>k</c> keys each followed by an <c>s</c> string, <c>}</c> and the end, which may be one NUL byte (a 7.2.5 viewer's). Nothing else is accepted.</summary>
        private static bool TryReadBinaryWrapper(byte[] bytes, out Dictionary<string, string> map)
        {
            map = null;
            int pos = 0;
            while (pos < bytes.Length && (bytes[pos] == ' ' || bytes[pos] == '\t' || bytes[pos] == '\r' || bytes[pos] == '\n'))
                pos++;
            if (pos + 1 < bytes.Length && bytes[pos] == '<' && bytes[pos + 1] == '?')
            {
                int close = IndexOf(bytes, pos + 2, (byte)'?', (byte)'>', 64);
                if (close < 0)
                    return false;
                pos = close + 2;
                if (pos < bytes.Length && bytes[pos] == '\r')
                    pos++;
                if (pos < bytes.Length && bytes[pos] == '\n')
                    pos++;
            }

            if (pos >= bytes.Length || bytes[pos] != (byte)'{')
                return false;
            pos++;
            if (!TryInt32(bytes, ref pos, out int count) || count < 1 || count > MaxWrapperKeys)
                return false;

            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
            UTF8Encoding strict = new UTF8Encoding(false, true);
            for (int i = 0; i < count; i++)
            {
                if (!TryText(bytes, ref pos, (byte)'k', 64, strict, out string key) || !TryText(bytes, ref pos, (byte)'s', MaxJsonBytes, strict, out string value))
                    return false;
                if (!result.TryAdd(key, value))
                    return false;
            }

            if (pos >= bytes.Length || bytes[pos] != (byte)'}')
                return false;
            pos++;
            // A stock 7.2.5 viewer posts the std::string's terminating NUL after the map (LLBufferedAssetUploadInfo::prepareUpload wrote length() + 1; 7.3.0 and later do not), and Second Life accepts it:
            // exactly one 0x00 at the very end is the viewer's, nothing else may follow the brace. What is stored is the rewrite, so the byte is never kept.
            if (pos == bytes.Length - 1 && bytes[pos] == 0)
                pos++;
            if (pos != bytes.Length)
                return false;

            map = result;
            return true;
        }

        private static bool TryInt32(byte[] bytes, ref int pos, out int value)
        {
            value = 0;
            if (pos + 4 > bytes.Length)
                return false;
            value = (bytes[pos] << 24) | (bytes[pos + 1] << 16) | (bytes[pos + 2] << 8) | bytes[pos + 3];
            pos += 4;
            return true;
        }

        private static bool TryText(byte[] bytes, ref int pos, byte tag, int maxLength, UTF8Encoding strict, out string text)
        {
            text = null;
            if (pos >= bytes.Length || bytes[pos] != tag)
                return false;
            int at = pos + 1;
            if (!TryInt32(bytes, ref at, out int length) || length < 0 || length > maxLength || at + length > bytes.Length)
                return false;
            try
            {
                text = strict.GetString(bytes, at, length);
            }
            catch (ArgumentException)
            {
                return false;
            }
            pos = at + length;
            return true;
        }

        private static bool TryMapOfStrings(OSD parsed, out Dictionary<string, string> map)
        {
            map = null;
            if (!(parsed is OSDMap osdMap) || osdMap.Count < 1 || osdMap.Count > MaxWrapperKeys)
                return false;
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, OSD> pair in (IDictionary<string, OSD>)osdMap)
            {
                if (pair.Value == null || pair.Value.Type != OSDType.String)
                    return false;
                result[pair.Key] = pair.Value.AsString();
            }
            map = result;
            return true;
        }

        // ---- the glTF JSON ----

        /// <summary>Checks a glTF JSON text (the <c>data</c> of an asset, or a bare document: the form LibreMetaverse's <c>AssetMaterial</c> writes) and reads the material.</summary>
        public static bool TryReadJson(string json, out GltfMaterialValues values, out string reason)
        {
            values = null;
            reason = null;

            if (string.IsNullOrWhiteSpace(json))
            {
                reason = "the document is empty";
                return false;
            }
            if (json.Length > MaxJsonBytes || Encoding.UTF8.GetByteCount(json) > MaxJsonBytes)
            {
                reason = "the document is larger than 8 KiB";
                return false;
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxDepth, CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false });
            }
            catch (JsonException e)
            {
                // The exception's message can carry a position, never the text; the reason is a phrase of ours either way.
                reason = e.Message.Contains("depth", StringComparison.OrdinalIgnoreCase) ? "the document nests too deeply" : "the document is not valid JSON";
                return false;
            }
            catch (ArgumentException)
            {
                reason = "the document is not valid JSON";
                return false;
            }

            using (document)
            {
                GltfMaterialValues read = new GltfMaterialValues();
                if (!TryReadDocument(document.RootElement, read, out reason))
                    return false;
                values = read;
                return true;
            }
        }

        private static bool TryReadDocument(JsonElement root, GltfMaterialValues values, out string reason)
        {
            reason = null;
            if (!TryObject(root, out Dictionary<string, JsonElement> top, out reason))
                return false;

            foreach (string key in RefusedKeys)
            {
                if (top.ContainsKey(key))
                {
                    reason = "the document holds scene data";
                    return false;
                }
            }

            if (top.TryGetValue("extensionsRequired", out JsonElement required))
            {
                if (required.ValueKind != JsonValueKind.Array)
                {
                    reason = "a value has the wrong type";
                    return false;
                }
                foreach (JsonElement entry in required.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.String || entry.GetString() != TransformExtension)
                    {
                        reason = "the document requires an extension that is not accepted";
                        return false;
                    }
                }
            }

            // images: each exactly { "uri": <a texture id> }
            List<Guid> images = new List<Guid>();
            if (top.TryGetValue("images", out JsonElement imageArray))
            {
                if (imageArray.ValueKind != JsonValueKind.Array)
                {
                    reason = "a value has the wrong type";
                    return false;
                }
                if (imageArray.GetArrayLength() > MaxImages)
                {
                    reason = "the document has more than eight images";
                    return false;
                }
                foreach (JsonElement image in imageArray.EnumerateArray())
                {
                    if (!TryObject(image, out Dictionary<string, JsonElement> fields, out _) || fields.Count != 1
                        || !fields.TryGetValue("uri", out JsonElement uri) || uri.ValueKind != JsonValueKind.String
                        || !TryTextureId(uri.GetString(), out Guid id))
                    {
                        reason = "an image is not a texture id";
                        return false;
                    }
                    images.Add(id);
                }
            }

            // textures: each names an image by source; the rest of a texture (sampler, name, extensions) is dropped
            List<int> sources = new List<int>();
            if (top.TryGetValue("textures", out JsonElement textureArray))
            {
                if (textureArray.ValueKind != JsonValueKind.Array)
                {
                    reason = "a value has the wrong type";
                    return false;
                }
                if (textureArray.GetArrayLength() > MaxImages)
                {
                    reason = "the document has more than eight textures";
                    return false;
                }
                foreach (JsonElement texture in textureArray.EnumerateArray())
                {
                    if (!TryObject(texture, out Dictionary<string, JsonElement> fields, out _)
                        || !fields.TryGetValue("source", out JsonElement source) || source.ValueKind != JsonValueKind.Number || !source.TryGetInt32(out int index)
                        || index < 0 || index >= images.Count)
                    {
                        reason = "a texture source is out of range";
                        return false;
                    }
                    sources.Add(index);
                }
            }

            if (!top.TryGetValue("materials", out JsonElement materials))
                return true;   // no material: the viewer's defaults
            if (materials.ValueKind != JsonValueKind.Array)
            {
                reason = "a value has the wrong type";
                return false;
            }
            if (materials.GetArrayLength() > 1)
            {
                reason = "the document has more than one material";
                return false;
            }
            if (materials.GetArrayLength() == 0)
                return true;

            return TryReadMaterial(materials[0], images, sources, values, out reason);
        }

        private static bool TryReadMaterial(JsonElement element, List<Guid> images, List<int> sources, GltfMaterialValues values, out string reason)
        {
            if (!TryObject(element, out Dictionary<string, JsonElement> material, out reason))
                return false;

            if (material.TryGetValue("pbrMetallicRoughness", out JsonElement pbrElement))
            {
                if (!TryObject(pbrElement, out Dictionary<string, JsonElement> pbr, out reason))
                    return false;
                if (pbr.TryGetValue("baseColorFactor", out JsonElement color) && !TryFloats(color, 4, values.BaseColor, 0f, 1f, out reason))
                    return false;
                if (pbr.TryGetValue("metallicFactor", out JsonElement metallic))
                {
                    if (!TryFloat(metallic, out float m, out reason))
                        return false;
                    values.Metallic = Clamp(m, 0f, 1f);
                }
                if (pbr.TryGetValue("roughnessFactor", out JsonElement roughness))
                {
                    if (!TryFloat(roughness, out float r, out reason))
                        return false;
                    values.Roughness = Clamp(r, 0f, 1f);
                }
                if (pbr.TryGetValue("baseColorTexture", out JsonElement baseTexture) && !TryReadTexture(baseTexture, images, sources, values, GltfMaterialValues.BaseColorSlot, out reason))
                    return false;
                if (pbr.TryGetValue("metallicRoughnessTexture", out JsonElement mrTexture) && !TryReadTexture(mrTexture, images, sources, values, GltfMaterialValues.MetallicRoughnessSlot, out reason))
                    return false;
            }

            if (material.TryGetValue("normalTexture", out JsonElement normal) && !TryReadTexture(normal, images, sources, values, GltfMaterialValues.NormalSlot, out reason))
                return false;
            if (material.TryGetValue("emissiveTexture", out JsonElement emissiveTexture) && !TryReadTexture(emissiveTexture, images, sources, values, GltfMaterialValues.EmissiveSlot, out reason))
                return false;
            // occlusionTexture is not read: the viewer takes the metallic-roughness texture for it (and Halcyon writes it that way)

            if (material.TryGetValue("emissiveFactor", out JsonElement emissive) && !TryFloats(emissive, 3, values.Emissive, 0f, 1f, out reason))
                return false;

            if (material.TryGetValue("alphaMode", out JsonElement alphaMode))
            {
                if (alphaMode.ValueKind != JsonValueKind.String)
                {
                    reason = "a value has the wrong type";
                    return false;
                }
                string mode = alphaMode.GetString();
                values.AlphaMode = mode == "MASK" ? 2 : mode == "BLEND" ? 1 : 0;   // anything else is the viewer's default, opaque
            }
            if (material.TryGetValue("alphaCutoff", out JsonElement cutoff))
            {
                if (!TryFloat(cutoff, out float c, out reason))
                    return false;
                values.AlphaCutoff = Clamp(c, 0f, 1f);
            }
            if (material.TryGetValue("doubleSided", out JsonElement doubleSided))
            {
                if (doubleSided.ValueKind != JsonValueKind.True && doubleSided.ValueKind != JsonValueKind.False)
                {
                    reason = "a value has the wrong type";
                    return false;
                }
                values.DoubleSided = doubleSided.GetBoolean();
            }

            if (material.TryGetValue("extras", out JsonElement extrasElement) && extrasElement.ValueKind == JsonValueKind.Object)
            {
                if (!TryObject(extrasElement, out Dictionary<string, JsonElement> extras, out reason))
                    return false;
                if (extras.TryGetValue("override_alpha_mode", out JsonElement a) && (a.ValueKind == JsonValueKind.True || a.ValueKind == JsonValueKind.False))
                    values.OverrideAlphaMode = a.GetBoolean();
                if (extras.TryGetValue("override_double_sided", out JsonElement d) && (d.ValueKind == JsonValueKind.True || d.ValueKind == JsonValueKind.False))
                    values.OverrideDoubleSided = d.GetBoolean();
            }

            reason = null;
            return true;
        }

        private static bool TryReadTexture(JsonElement element, List<Guid> images, List<int> sources, GltfMaterialValues values, int slot, out string reason)
        {
            if (!TryObject(element, out Dictionary<string, JsonElement> info, out reason))
                return false;

            if (!info.TryGetValue("index", out JsonElement indexElement) || indexElement.ValueKind != JsonValueKind.Number || !indexElement.TryGetInt32(out int index)
                || index < 0 || index >= sources.Count)
            {
                reason = "a texture index is out of range";
                return false;
            }
            values.TextureIds[slot] = images[sources[index]];

            // KHR_texture_transform, read as llgltfmaterial_templates.h setFromTexture reads it: a value of the wrong shape is the default, not an error; a number that is not finite is refused.
            if (info.TryGetValue("extensions", out JsonElement extensions) && extensions.ValueKind == JsonValueKind.Object
                && TryObject(extensions, out Dictionary<string, JsonElement> extensionMap, out reason)
                && extensionMap.TryGetValue(TransformExtension, out JsonElement transformElement) && transformElement.ValueKind == JsonValueKind.Object)
            {
                if (!TryObject(transformElement, out Dictionary<string, JsonElement> transform, out reason))
                    return false;
                GltfTransformValues t = values.Transforms[slot];

                if (transform.TryGetValue("offset", out JsonElement offset) && TryPair(offset, out float ox, out float oy, out reason))
                {
                    t.OffsetX = ClampTransform(ox);
                    t.OffsetY = ClampTransform(oy);
                }
                else if (reason != null)
                    return false;

                if (transform.TryGetValue("scale", out JsonElement scale) && TryPair(scale, out float sx, out float sy, out reason))
                {
                    t.ScaleX = ClampTransform(sx);
                    t.ScaleY = ClampTransform(sy);
                }
                else if (reason != null)
                    return false;

                if (transform.TryGetValue("rotation", out JsonElement rotation) && rotation.ValueKind == JsonValueKind.Number)
                {
                    if (!TryFloat(rotation, out float r, out reason))
                        return false;
                    t.Rotation = ClampTransform(r);
                }
            }

            reason = null;
            return true;
        }

        private static bool TryObject(JsonElement element, out Dictionary<string, JsonElement> fields, out string reason)
        {
            fields = null;
            reason = null;
            if (element.ValueKind != JsonValueKind.Object)
            {
                reason = "a value has the wrong type";
                return false;
            }

            Dictionary<string, JsonElement> result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!result.TryAdd(property.Name, property.Value))
                {
                    reason = "the document repeats a key";
                    return false;
                }
            }
            fields = result;
            return true;
        }

        /// <summary>A canonical UUID string, any case (the viewer's <c>LLUUID::set</c> reads both), and nothing else around it.</summary>
        private static bool TryTextureId(string text, out Guid id)
        {
            id = Guid.Empty;
            return text != null && text.Length == 36 && Guid.TryParseExact(text, "D", out id);
        }

        /// <summary>A number the viewer reads as a single: finite and within the range of a single (a double outside it would be read by the viewer as infinity).</summary>
        private static bool TryFloat(JsonElement element, out float value, out string reason)
        {
            value = 0f;
            reason = null;
            if (element.ValueKind != JsonValueKind.Number)
            {
                reason = "a value has the wrong type";
                return false;
            }
            if (!element.TryGetDouble(out double d) || !double.IsFinite(d))
            {
                reason = "a number is not a finite single-precision value";
                return false;
            }
            float f = (float)d;
            if (!float.IsFinite(f))
            {
                reason = "a number is not a finite single-precision value";
                return false;
            }
            value = f;
            return true;
        }

        private static bool TryFloats(JsonElement element, int length, float[] into, float min, float max, out string reason)
        {
            reason = null;
            if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() != length)
            {
                reason = "a value has the wrong type";
                return false;
            }
            float[] read = new float[length];
            int i = 0;
            foreach (JsonElement item in element.EnumerateArray())
            {
                if (!TryFloat(item, out read[i], out reason))
                    return false;
                i++;
            }
            for (i = 0; i < length; i++)
                into[i] = Clamp(read[i], min, max);
            return true;
        }

        /// <summary>
        /// Two numbers of a transform. A value that is not an array of at least two numbers is "no value" (the viewer's default) and leaves <paramref name="reason"/> null; two numbers where one is not finite fail with a reason.
        /// </summary>
        private static bool TryPair(JsonElement element, out float x, out float y, out string reason)
        {
            x = 0f;
            y = 0f;
            reason = null;
            if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() < 2)
                return false;
            JsonElement first = element[0];
            JsonElement second = element[1];
            if (first.ValueKind != JsonValueKind.Number || second.ValueKind != JsonValueKind.Number)
                return false;
            if (!TryFloat(first, out x, out reason) || !TryFloat(second, out y, out reason))
                return false;
            return true;
        }

        private static float Clamp(float value, float min, float max)
        {
            return Math.Min(max, Math.Max(min, value));
        }

        private static float ClampTransform(float value)
        {
            return Clamp(value, -GltfOverride.MaxTransformMagnitude, GltfOverride.MaxTransformMagnitude);
        }

        // ---- the override ----

        /// <summary>
        /// Reads the <c>gltf_json</c> of a face override: the same checks, then the viewer's rule for what an override is (<c>LLGLTFMaterial::getOverrideLLSD</c>): a field that differs from the glTF default, a
        /// texture id that is not null (the override-to-none id is kept), and an alpha mode or sidedness whose <c>extras</c> flag says so. The face is left 0: the caller names it. An empty string is no document
        /// (it means "clear the override" and is the caller's to handle).
        /// </summary>
        public static bool TryReadOverride(string gltfJson, out GltfOverride value, out string reason)
        {
            value = null;
            if (!TryReadJson(gltfJson, out GltfMaterialValues values, out reason))
                return false;

            GltfOverride result = ToOverride(values);
            if (!result.Normalise())
            {
                reason = "a number is out of range";
                return false;
            }
            value = result;
            return true;
        }

        private static GltfOverride ToOverride(GltfMaterialValues v)
        {
            GltfMaterialValues d = GltfMaterialValues.Default();
            GltfOverride o = new GltfOverride();

            Guid? Id(int slot) { return v.TextureIds[slot] != Guid.Empty ? v.TextureIds[slot] : (Guid?)null; }
            o.BaseColorTexture = Id(GltfMaterialValues.BaseColorSlot);
            o.NormalTexture = Id(GltfMaterialValues.NormalSlot);
            o.MetallicRoughnessTexture = Id(GltfMaterialValues.MetallicRoughnessSlot);
            o.EmissiveTexture = Id(GltfMaterialValues.EmissiveSlot);

            if (!SameArray(v.BaseColor, d.BaseColor))
                o.BaseColor = (float[])v.BaseColor.Clone();
            if (!SameArray(v.Emissive, d.Emissive))
                o.Emissive = (float[])v.Emissive.Clone();
            if (v.Metallic != d.Metallic)
                o.Metallic = v.Metallic;
            if (v.Roughness != d.Roughness)
                o.Roughness = v.Roughness;
            if (v.AlphaMode != d.AlphaMode || v.OverrideAlphaMode)
                o.AlphaMode = v.AlphaMode;
            if (v.AlphaCutoff != d.AlphaCutoff)
                o.AlphaCutoff = v.AlphaCutoff;
            if (v.DoubleSided != d.DoubleSided || v.OverrideDoubleSided)
                o.DoubleSided = v.DoubleSided;

            o.BaseColorTransform = ToOverride(v.Transforms[GltfMaterialValues.BaseColorSlot]);
            o.NormalTransform = ToOverride(v.Transforms[GltfMaterialValues.NormalSlot]);
            o.MetallicRoughnessTransform = ToOverride(v.Transforms[GltfMaterialValues.MetallicRoughnessSlot]);
            o.EmissiveTransform = ToOverride(v.Transforms[GltfMaterialValues.EmissiveSlot]);
            return o;
        }

        private static GltfTextureTransform ToOverride(GltfTransformValues t)
        {
            GltfTextureTransform result = new GltfTextureTransform();
            if (t.OffsetX != 0f || t.OffsetY != 0f)
                result.Offset = new[] { t.OffsetX, t.OffsetY };
            if (t.ScaleX != 1f || t.ScaleY != 1f)
                result.Scale = new[] { t.ScaleX, t.ScaleY };
            if (t.Rotation != 0f)
                result.Rotation = t.Rotation;
            return result.IsEmpty ? null : result;
        }

        private static bool SameArray(float[] a, float[] b)
        {
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                    return false;
            }
            return true;
        }

        // ---- what Halcyon writes ----

        /// <summary>
        /// Halcyon's canonical asset for a material: LLSD binary, <c>version</c> <c>"1.1"</c>, <c>type</c> <c>"GLTF 2.0"</c> and <c>data</c> the minified glTF JSON of <see cref="ToJson"/>. The same values are
        /// the same bytes.
        /// </summary>
        public static byte[] ToAssetBytes(GltfMaterialValues values)
        {
            string json = ToJson(values);
            using (MemoryStream stream = new MemoryStream())
            {
                byte[] header = Encoding.ASCII.GetBytes(Header);
                stream.Write(header, 0, header.Length);
                stream.WriteByte((byte)'{');
                WriteInt32(stream, 3);
                WriteText(stream, 'k', "version");
                WriteText(stream, 's', AssetVersion);
                WriteText(stream, 'k', "type");
                WriteText(stream, 's', AssetType);
                WriteText(stream, 'k', "data");
                WriteText(stream, 's', json);
                stream.WriteByte((byte)'}');
                return stream.ToArray();
            }
        }

        private static void WriteInt32(Stream stream, int value)
        {
            stream.WriteByte((byte)(value >> 24));
            stream.WriteByte((byte)(value >> 16));
            stream.WriteByte((byte)(value >> 8));
            stream.WriteByte((byte)value);
        }

        private static void WriteText(Stream stream, char tag, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            stream.WriteByte((byte)tag);
            WriteInt32(stream, bytes.Length);
            stream.Write(bytes, 0, bytes.Length);
        }

        /// <summary>
        /// The minified glTF JSON of a material in the shape <c>LLGLTFMaterial::writeToModel</c> and <c>writeToTexture</c> give: a texture is written only when it has an id or a transform, each as an image and a
        /// texture of its own; the occlusion texture is written as the metallic-roughness one; the emissive factor only when it is not the default; the extras only when a flag is set and its field is the default;
        /// the transform as <c>KHR_texture_transform</c>. Numbers are the shortest text that reads back as the same single. The numbers of a transform are always written with a fraction, because the viewer's
        /// reader takes only a real there (<c>vec2FromJson</c>, <c>floatFromJson</c>) and tinygltf reads "2" as an integer. At most <see cref="MaxCanonicalJsonBytes"/> bytes for every value the checker can produce.
        /// </summary>
        public static string ToJson(GltfMaterialValues values)
        {
            if (values == null)
                throw new ArgumentNullException(nameof(values));

            StringBuilder images = new StringBuilder();
            StringBuilder textures = new StringBuilder();
            int[] index = { -1, -1, -1, -1 };
            int occlusion = -1;
            int count = 0;

            int Allocate(Guid id)
            {
                if (count > 0)
                {
                    images.Append(',');
                    textures.Append(',');
                }
                images.Append("{\"uri\":\"").Append(id.ToString("D")).Append("\"}");
                textures.Append("{\"source\":").Append(count.ToString(CultureInfo.InvariantCulture)).Append('}');
                return count++;
            }

            // the viewer's order: base colour, normal, metallic-roughness, emissive, then the occlusion texture
            foreach (int slot in new[] { GltfMaterialValues.BaseColorSlot, GltfMaterialValues.NormalSlot, GltfMaterialValues.MetallicRoughnessSlot, GltfMaterialValues.EmissiveSlot })
            {
                if (Written(values, slot))
                    index[slot] = Allocate(values.TextureIds[slot]);
            }
            if (Written(values, GltfMaterialValues.MetallicRoughnessSlot))
                occlusion = Allocate(values.TextureIds[GltfMaterialValues.MetallicRoughnessSlot]);

            StringBuilder sb = new StringBuilder(512);
            sb.Append("{\"asset\":{\"version\":\"2.0\"}");
            if (count > 0)
                sb.Append(",\"images\":[").Append(images).Append("],\"textures\":[").Append(textures).Append(']');

            sb.Append(",\"materials\":[{\"pbrMetallicRoughness\":{\"baseColorFactor\":");
            AppendNumbers(sb, values.BaseColor, false);
            if (index[GltfMaterialValues.BaseColorSlot] >= 0)
                AppendTexture(sb, "baseColorTexture", index[GltfMaterialValues.BaseColorSlot], values.Transforms[GltfMaterialValues.BaseColorSlot]);
            sb.Append(",\"metallicFactor\":").Append(Number(values.Metallic, false));
            if (index[GltfMaterialValues.MetallicRoughnessSlot] >= 0)
                AppendTexture(sb, "metallicRoughnessTexture", index[GltfMaterialValues.MetallicRoughnessSlot], values.Transforms[GltfMaterialValues.MetallicRoughnessSlot]);
            sb.Append(",\"roughnessFactor\":").Append(Number(values.Roughness, false)).Append('}');

            if (index[GltfMaterialValues.NormalSlot] >= 0)
                AppendTexture(sb, "normalTexture", index[GltfMaterialValues.NormalSlot], values.Transforms[GltfMaterialValues.NormalSlot]);
            if (occlusion >= 0)
                AppendTexture(sb, "occlusionTexture", occlusion, values.Transforms[GltfMaterialValues.MetallicRoughnessSlot]);
            if (index[GltfMaterialValues.EmissiveSlot] >= 0)
                AppendTexture(sb, "emissiveTexture", index[GltfMaterialValues.EmissiveSlot], values.Transforms[GltfMaterialValues.EmissiveSlot]);

            if (values.Emissive[0] != 0f || values.Emissive[1] != 0f || values.Emissive[2] != 0f)
            {
                sb.Append(",\"emissiveFactor\":");
                AppendNumbers(sb, values.Emissive, false);
            }

            sb.Append(",\"alphaMode\":\"").Append(values.AlphaMode == 2 ? "MASK" : values.AlphaMode == 1 ? "BLEND" : "OPAQUE").Append('"');
            sb.Append(",\"alphaCutoff\":").Append(Number(values.AlphaCutoff, false));
            sb.Append(",\"doubleSided\":").Append(values.DoubleSided ? "true" : "false");

            bool flagAlpha = values.OverrideAlphaMode && values.AlphaMode == 0;
            bool flagSided = values.OverrideDoubleSided && !values.DoubleSided;
            if (flagAlpha || flagSided)
            {
                sb.Append(",\"extras\":{");
                if (flagAlpha)
                    sb.Append("\"override_alpha_mode\":true");
                if (flagSided)
                    sb.Append(flagAlpha ? "," : string.Empty).Append("\"override_double_sided\":true");
                sb.Append('}');
            }

            return sb.Append("}]}").ToString();
        }

        private static bool Written(GltfMaterialValues values, int slot)
        {
            return values.TextureIds[slot] != Guid.Empty || !values.Transforms[slot].IsDefault;
        }

        private static void AppendTexture(StringBuilder sb, string name, int index, GltfTransformValues transform)
        {
            sb.Append(",\"").Append(name).Append("\":{\"index\":").Append(index.ToString(CultureInfo.InvariantCulture));
            if (!transform.IsDefault)
            {
                sb.Append(",\"extensions\":{\"").Append(TransformExtension).Append("\":{\"offset\":[").Append(Number(transform.OffsetX, true)).Append(',').Append(Number(transform.OffsetY, true))
                    .Append("],\"scale\":[").Append(Number(transform.ScaleX, true)).Append(',').Append(Number(transform.ScaleY, true))
                    .Append("],\"rotation\":").Append(Number(transform.Rotation, true)).Append("}}");
            }
            sb.Append('}');
        }

        private static void AppendNumbers(StringBuilder sb, float[] numbers, bool real)
        {
            sb.Append('[');
            for (int i = 0; i < numbers.Length; i++)
            {
                if (i > 0)
                    sb.Append(',');
                sb.Append(Number(numbers[i], real));
            }
            sb.Append(']');
        }

        /// <summary>The shortest text that reads back as the same single; with <paramref name="real"/>, a whole number gets ".0" (a JSON number with no fraction is an integer to tinygltf).</summary>
        private static string Number(float value, bool real)
        {
            string text = value.ToString("R", CultureInfo.InvariantCulture);
            if (real && text.IndexOfAny(new[] { '.', 'E', 'e' }) < 0)
                text += ".0";
            return text;
        }
    }
}
