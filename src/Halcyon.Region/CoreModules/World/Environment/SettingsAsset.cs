// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Halcyon.Framework;
using LibreMetaverse;
using LibreMetaverse.StructuredData;

namespace Halcyon.Region.CoreModules.World.LightShare
{
    /// <summary>The three kinds of settings asset; the number is the sub type a settings item carries in the low byte of its flags.</summary>
    public enum SettingsKind : byte
    {
        Sky = 0,
        Water = 1,
        DayCycle = 2,
    }

    /// <summary>The outcome of <see cref="SettingsAsset.Check(byte[])"/>: a normalised document, or a reason that names nothing of what was sent.</summary>
    public sealed class SettingsCheck
    {
        public string Error;
        public SettingsKind Kind;

        /// <summary>The document as Halcyon would store it: the keys the viewer reads, numbers clamped to the viewer's ranges, nothing else of weight.</summary>
        public OSDMap Settings;

        public bool Ok { get { return Error == null; } }

        public string Name { get { return Settings == null ? string.Empty : Settings["name"].AsString(); } }

        public static SettingsCheck Fail(string error) { return new SettingsCheck { Error = error }; }
    }

    /// <summary>
    /// A settings asset (asset type 56): LLSD that a viewer later parses, so nothing is stored that was not checked (handoff brief 16, docs/environment.md). The rules are the viewers' own
    /// (<c>LLSettingsSky::validationList</c>, <c>LLSettingsWater::validationList</c> and the day cycle's track and frame validators in Firestorm and the Linden Lab viewer): a required key of
    /// the wrong type is refused, a number outside its range is clamped as the viewers clamp it, a number that is not finite refuses the document; a key the viewers do not know is kept
    /// only when it is a small scalar. The document is measured before it is parsed (<see cref="LlsdGuard"/>).
    /// </summary>
    public static class SettingsAsset
    {
        /// <summary>The largest settings document accepted, in bytes: a default sky frame is about 1 KB and a day cycle with a hundred frames about 150 KiB; a big hand-made one is plausible, so the bound is generous.</summary>
        public const int MaxBytes = 512 * 1024;

        /// <summary>The largest request body an environment capability reads: a request wraps a document of up to <see cref="MaxBytes"/> in LLSD XML, which is bulkier than the notation the limit is stated in.</summary>
        public const int MaxRequestBytes = 2 * MaxBytes + 4096;

        public const int MaxTracks = 5;
        public const int MaxKeyframesPerTrack = 56;
        public const int MaxFrames = LlsdGuard.MaxDayFrames;
        public const int MaxNameLength = 63;
        public const int MaxFrameNameLength = 128;
        public const int MaxLayers = 8;

        public const int MinDayLength = 14400;
        public const int MaxDayLength = 604800;
        public const int MaxDayOffset = 86400;

        private const string HeaderLine = "<? llsd/notation ?>\n";

        /// <summary>Parses and checks the bytes of a settings asset or of an inline day cycle.</summary>
        public static SettingsCheck Check(byte[] data)
        {
            if (!LlsdGuard.TryParse(data, MaxBytes, out OSD parsed, out string error))
                return SettingsCheck.Fail(error);
            return CheckParsed(parsed);
        }

        /// <summary>Parses and checks the text of a request body.</summary>
        public static SettingsCheck Check(string text)
        {
            if (!LlsdGuard.TryParse(text, MaxBytes, out OSD parsed, out string error))
                return SettingsCheck.Fail(error);
            return CheckParsed(parsed);
        }

        /// <summary>Checks a document that was parsed within the limits of <see cref="LlsdGuard"/>.</summary>
        public static SettingsCheck CheckParsed(OSD parsed)
        {
            OSDMap map = parsed as OSDMap;
            if (map == null)
                return SettingsCheck.Fail("The settings are not a map.");

            string type = map.TryGetValue("type", out OSD t) && t.Type == OSDType.String ? t.AsString() : null;
            try
            {
                switch (type)
                {
                    case "sky": return Done(SettingsKind.Sky, NormaliseSky(map));
                    case "water": return Done(SettingsKind.Water, NormaliseWater(map));
                    case "daycycle": return Done(SettingsKind.DayCycle, NormaliseDayCycle(map));
                    default: return SettingsCheck.Fail("The settings are not a sky, a water or a day cycle.");
                }
            }
            catch (SettingsException e)
            {
                return SettingsCheck.Fail(e.Message);
            }
        }

        private static SettingsCheck Done(SettingsKind kind, OSDMap settings)
        {
            // The checked document is what is stored, and what is stored is held to the limit too: a day cycle built from an asset and the frames already there can be bigger than either.
            if (Encoding.UTF8.GetByteCount(ToStoredText(settings)) > MaxBytes)
                return SettingsCheck.Fail("The settings are larger than " + (MaxBytes / 1024) + " KiB.");
            return new SettingsCheck { Kind = kind, Settings = settings };
        }

        /// <summary>The bytes a settings asset is stored as: the viewer's own header line and LLSD notation.</summary>
        public static byte[] ToAssetBytes(OSDMap settings)
        {
            return Encoding.UTF8.GetBytes(HeaderLine + OSDParser.SerializeLLSDNotation(settings));
        }

        /// <summary>The settings as the text the region database keeps (notation, no header).</summary>
        public static string ToStoredText(OSDMap settings)
        {
            return OSDParser.SerializeLLSDNotation(settings);
        }

        private sealed class SettingsException : Exception
        {
            public SettingsException(string message) : base(message) { }
        }

        private static SettingsException Bad(string what) { return new SettingsException("The settings are not valid: " + what + "."); }

        #region Values

        private static double Number(OSD value, string key)
        {
            if (value.Type != OSDType.Real && value.Type != OSDType.Integer)
                throw Bad(key + " is not a number");
            double d = value.AsReal();
            if (double.IsNaN(d) || double.IsInfinity(d))
                throw Bad(key + " is not a finite number");
            return d;
        }

        private static OSD Real(OSDMap source, string key, double min, double max, bool required, OSDMap target, double? fallback = null)
        {
            if (!source.TryGetValue(key, out OSD value) || value.Type == OSDType.Unknown)
            {
                if (required && fallback == null)
                    throw Bad(key + " is missing");
                if (fallback != null)
                    target[key] = OSD.FromReal(fallback.Value);
                return null;
            }

            double clamped = Math.Min(max, Math.Max(min, Number(value, key)));
            target[key] = OSD.FromReal(clamped);
            return target[key];
        }

        /// <summary>A vector of at least <paramref name="count"/> and at most four numbers; the first ones are clamped to the given ranges (a missing range leaves an element as it is).</summary>
        private static void Vector(OSDMap source, string key, int count, double[] mins, double[] maxs, bool required, OSDMap target, double[] fallback = null)
        {
            if (!source.TryGetValue(key, out OSD value) || value.Type == OSDType.Unknown)
            {
                if (required && fallback == null)
                    throw Bad(key + " is missing");
                if (fallback != null)
                    target[key] = Array(fallback);
                return;
            }

            OSDArray array = value as OSDArray;
            if (array == null || array.Count < count || array.Count > 4)
                throw Bad(key + " is not a list of " + count + " numbers");

            OSDArray result = new OSDArray();
            for (int i = 0; i < array.Count; i++)
            {
                double d = Number(array[i], key);
                if (i < mins.Length && !double.IsNaN(mins[i]))
                    d = Math.Max(mins[i], d);
                if (i < maxs.Length && !double.IsNaN(maxs[i]))
                    d = Math.Min(maxs[i], d);
                result.Add(OSD.FromReal(d));
            }
            target[key] = result;
        }

        private static OSDArray Array(params double[] values)
        {
            OSDArray array = new OSDArray();
            foreach (double d in values)
                array.Add(OSD.FromReal(d));
            return array;
        }

        private static void Uuid(OSDMap source, string key, bool required, OSDMap target, UUID? fallback = null)
        {
            if (!source.TryGetValue(key, out OSD value) || value.Type == OSDType.Unknown)
            {
                if (required && fallback == null)
                    throw Bad(key + " is missing");
                if (fallback != null)
                    target[key] = OSD.FromUUID(fallback.Value);
                return;
            }

            UUID id;
            if (value.Type == OSDType.UUID)
                id = value.AsUUID();
            else if (value.Type != OSDType.String || !UUID.TryParse(value.AsString(), out id))
                throw Bad(key + " is not an id");
            target[key] = OSD.FromUUID(id);
        }

        private static void Quaternion(OSDMap source, string key, OSDMap target)
        {
            if (!source.TryGetValue(key, out OSD value))
                throw Bad(key + " is missing");
            OSDArray array = value as OSDArray;
            if (array == null || array.Count != 4)
                throw Bad(key + " is not a rotation");

            double[] q = array.Select(item => Number(item, key)).ToArray();
            double length = Math.Sqrt(q.Sum(x => x * x));
            if (length < 1e-6)
                throw Bad(key + " is not a rotation");
            // The viewers normalise it too (and leave it alone when it is already a unit quaternion, so a second check changes no digit).
            target[key] = Math.Abs(length - 1) < 1e-6 ? Array(q) : Array(q.Select(x => x / length).ToArray());
        }

        /// <summary>
        /// A control character, one of the bidirectional embedding, override and isolate characters (U+202A to U+202E, U+2066 to U+2069), a direction mark (U+200E, U+200F, the Arabic letter mark U+061C) or a
        /// zero-width character (U+200B to U+200D, the word joiner U+2060, the byte order mark U+FEFF): none of them shows, and none belongs in a name a resident reads (a name that differs only by one would
        /// look the same as another). A zero-width joiner inside an emoji sequence goes too: the name shows its parts.
        /// </summary>
        public static bool IsHiddenControl(char c)
        {
            return char.IsControl(c)
                || (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069')
                || c == '\u200E' || c == '\u200F' || c == '\u061C'
                || (c >= '\u200B' && c <= '\u200D') || c == '\u2060' || c == '\uFEFF';
        }

        /// <summary>
        /// A name a resident wrote, made safe to store and show: control and direction-override characters removed, trimmed, and cut to at most <paramref name="max"/> UTF-16 characters on a text-element
        /// boundary (a surrogate pair or a letter with its accents is kept whole or left out whole), so no lone surrogate is ever stored.
        /// </summary>
        public static string CleanText(string value, int max)
        {
            StringBuilder stripped = new StringBuilder();
            foreach (char c in value ?? string.Empty)
            {
                if (!IsHiddenControl(c))
                    stripped.Append(c);
            }

            string text = stripped.ToString().Trim();
            if (text.Length <= max)
                return text;

            StringBuilder cut = new StringBuilder();
            TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(text);
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                if (cut.Length + element.Length > max)
                    break;
                cut.Append(element);
            }
            return cut.ToString().Trim();
        }

        private static string Text(string value, int max) { return CleanText(value, max); }

        private static void Name(OSDMap source, OSDMap target, string fallback)
        {
            string name = source.TryGetValue("name", out OSD value) && value.Type == OSDType.String ? Text(value.AsString(), MaxNameLength) : string.Empty;
            target["name"] = OSD.FromString(name.Length == 0 ? fallback : name);
        }

        /// <summary>A key the viewers do not know: kept only when it is a small scalar or a short list of numbers (forward compatibility), dropped otherwise.</summary>
        private static void KeepUnknown(OSDMap source, OSDMap target, ISet<string> known)
        {
            foreach (KeyValuePair<string, OSD> pair in (IDictionary<string, OSD>)source)
            {
                if (known.Contains(pair.Key) || pair.Key == "hash" || pair.Key == "id" || pair.Key == "asset_id" || pair.Key.Length > 64)
                    continue;

                OSD v = pair.Value;
                bool keep = v.Type == OSDType.Boolean || v.Type == OSDType.UUID
                    || ((v.Type == OSDType.Integer || v.Type == OSDType.Real) && !double.IsNaN(v.AsReal()) && !double.IsInfinity(v.AsReal()))
                    || (v.Type == OSDType.String && v.AsString().Length <= 256)
                    || (v is OSDArray list && list.Count <= 16 && list.All(i => (i.Type == OSDType.Real || i.Type == OSDType.Integer) && !double.IsNaN(i.AsReal()) && !double.IsInfinity(i.AsReal())));
                if (keep)
                    target[pair.Key] = v;
            }
        }

        #endregion

        #region Sky

        private static readonly HashSet<string> SkyKeys = new HashSet<string>
        {
            "type", "name", "bloom_id", "rainbow_id", "halo_id", "cloud_color", "cloud_pos_density1", "cloud_pos_density2", "cloud_scale", "cloud_scroll_rate", "cloud_shadow",
            "cloud_id", "cloud_variance", "dome_offset", "dome_radius", "gamma", "glow", "max_y", "moon_rotation", "moon_scale", "moon_id", "moon_brightness", "star_brightness",
            "sunlight_color", "sun_rotation", "sun_scale", "sun_id", "planet_radius", "sky_bottom_radius", "sky_top_radius", "sun_arc_radians", "moisture_level", "droplet_radius",
            "ice_level", "reflection_probe_ambiance", "rayleigh_config", "absorption_config", "mie_config", "legacy_haze",
        };

        private static readonly double[] None = new double[0];
        private static readonly double NaN = double.NaN;

        /// <summary>A sky as the viewers' validation list reads it; the atmosphere keys that older viewers' assets lack are filled in with a clear-air default.</summary>
        private static OSDMap NormaliseSky(OSDMap s)
        {
            OSDMap r = new OSDMap();
            r["type"] = OSD.FromString("sky");
            Name(s, r, "Sky");

            Uuid(s, "bloom_id", true, r, DefaultEnvironments.BloomTexture);
            Uuid(s, "rainbow_id", false, r);
            Uuid(s, "halo_id", false, r);
            Uuid(s, "cloud_id", false, r);
            Uuid(s, "moon_id", false, r);
            Uuid(s, "sun_id", false, r);

            Vector(s, "cloud_color", 3, new[] { 0.0, 0, 0 }, new[] { 1.0, 1, 1 }, true, r);
            Vector(s, "cloud_pos_density1", 3, new[] { 0.0, 0, 0 }, new[] { 1.0, 1, 3 }, true, r);
            Vector(s, "cloud_pos_density2", 3, new[] { 0.0, 0, 0 }, new[] { 1.0, 1, 1 }, true, r);
            Real(s, "cloud_scale", 0.001, 3, true, r);
            Vector(s, "cloud_scroll_rate", 2, new[] { -50.0, -50 }, new[] { 50.0, 50 }, true, r);
            Real(s, "cloud_shadow", 0, 1, true, r);
            Real(s, "cloud_variance", 0, 1, false, r);
            Real(s, "dome_offset", 0, 1, false, r);
            Real(s, "dome_radius", 1000, 2000, false, r);
            Real(s, "gamma", 0, 20, true, r);
            Vector(s, "glow", 3, new[] { 0.2, NaN, -10 }, new[] { 40.0, NaN, 10 }, true, r);
            Real(s, "max_y", 0, 10000, true, r);
            Quaternion(s, "moon_rotation", r);
            Real(s, "moon_scale", 0.25, 20, false, r);
            Real(s, "moon_brightness", 0, 1, false, r);
            Real(s, "star_brightness", 0, 500, true, r);
            Vector(s, "sunlight_color", 3, new[] { 0.0, 0, 0 }, new[] { 3.0, 3, 3 }, true, r);
            Quaternion(s, "sun_rotation", r);
            Real(s, "sun_scale", 0.25, 20, false, r);

            Real(s, "planet_radius", 1000, 32768, true, r, 6360);
            Real(s, "sky_bottom_radius", 1000, 32768, true, r, 6360);
            Real(s, "sky_top_radius", 1000, 32768, true, r, 6420);
            Real(s, "sun_arc_radians", 0, 0.1, true, r, 0.00045);
            Real(s, "moisture_level", 0, 1, false, r);
            Real(s, "droplet_radius", 5, 1000, false, r);
            Real(s, "ice_level", 0, 1, false, r);
            Real(s, "reflection_probe_ambiance", 0, 10, false, r);

            Layers(s, "rayleigh_config", false, r, DefaultEnvironments.RayleighLayers());
            Layers(s, "absorption_config", false, r, DefaultEnvironments.AbsorptionLayers());
            Layers(s, "mie_config", true, r, DefaultEnvironments.MieLayers());

            if (s.TryGetValue("legacy_haze", out OSD haze))
            {
                OSDMap hazeMap = haze as OSDMap;
                if (hazeMap == null)
                    throw Bad("legacy_haze is not a map");
                OSDMap keptHaze = new OSDMap();
                Vector(hazeMap, "ambient", 3, new[] { 0.0, 0, 0 }, new[] { 3.0, 3, 3 }, false, keptHaze);
                Vector(hazeMap, "blue_density", 3, new[] { 0.0, 0, 0 }, new[] { 3.0, 3, 3 }, false, keptHaze);
                Vector(hazeMap, "blue_horizon", 3, new[] { 0.0, 0, 0 }, new[] { 3.0, 3, 3 }, false, keptHaze);
                Real(hazeMap, "density_multiplier", 0.0001, 2, false, keptHaze);
                Real(hazeMap, "distance_multiplier", 0.0001, 1000, false, keptHaze);
                Real(hazeMap, "haze_density", 0, 4, false, keptHaze);
                Real(hazeMap, "haze_horizon", 0, 1, false, keptHaze);
                r["legacy_haze"] = keptHaze;
            }

            KeepUnknown(s, r, SkyKeys);
            return r;
        }

        private static readonly string[] LayerKeys = { "width", "exp_term", "exp_scale", "linear_term", "constant_term", "anisotropy" };

        /// <summary>A list of density layers (at most <see cref="MaxLayers"/>), each a map of numbers; the viewers read a single map as a list of one.</summary>
        private static void Layers(OSDMap source, string key, bool needsAnisotropy, OSDMap target, OSDArray fallback)
        {
            if (!source.TryGetValue(key, out OSD value) || value.Type == OSDType.Unknown)
            {
                target[key] = fallback;
                return;
            }

            OSDArray layers = value as OSDArray;
            if (layers == null && value is OSDMap single)
            {
                layers = new OSDArray { single };
            }
            if (layers == null || layers.Count == 0 || layers.Count > MaxLayers)
                throw Bad(key + " is not a list of layers");

            OSDArray result = new OSDArray();
            foreach (OSD item in layers)
            {
                OSDMap layer = item as OSDMap;
                if (layer == null)
                    throw Bad(key + " holds something that is not a layer");

                OSDMap kept = new OSDMap();
                foreach (string layerKey in LayerKeys)
                {
                    if (layer.TryGetValue(layerKey, out OSD n))
                        kept[layerKey] = OSD.FromReal(Math.Min(1e6, Math.Max(-1e6, Number(n, key))));
                }
                if (!kept.ContainsKey("width") || !kept.ContainsKey("exp_term") || !kept.ContainsKey("exp_scale") || !kept.ContainsKey("linear_term") || !kept.ContainsKey("constant_term"))
                    throw Bad(key + " holds a layer with a missing number");
                if (needsAnisotropy && !kept.ContainsKey("anisotropy"))
                    kept["anisotropy"] = OSD.FromReal(0.8);
                result.Add(kept);
            }
            target[key] = result;
        }

        #endregion

        #region Water

        private static readonly HashSet<string> WaterKeys = new HashSet<string>
        {
            "type", "name", "blur_multiplier", "water_fog_color", "water_fog_density", "underwater_fog_mod", "fresnel_scale", "fresnel_offset", "normal_map", "normal_scale",
            "scale_above", "scale_below", "wave1_direction", "wave2_direction", "transparent_texture",
        };

        private static OSDMap NormaliseWater(OSDMap s)
        {
            OSDMap r = new OSDMap();
            r["type"] = OSD.FromString("water");
            Name(s, r, "Water");

            Real(s, "blur_multiplier", -0.5, 0.5, true, r);
            Vector(s, "water_fog_color", 3, new[] { 0.0, 0, 0 }, new[] { 1.0, 1, 1 }, true, r);
            Real(s, "water_fog_density", 0.001, 100, true, r);
            Real(s, "underwater_fog_mod", 0, 20, true, r);
            Real(s, "fresnel_offset", 0, 1, true, r);
            Real(s, "fresnel_scale", 0, 1, true, r);
            Uuid(s, "normal_map", true, r);
            Vector(s, "normal_scale", 3, new[] { 0.0, 0, 0 }, new[] { 10.0, 10, 10 }, true, r);
            Real(s, "scale_above", 0, 3, true, r);
            Real(s, "scale_below", 0, 3, true, r);
            Vector(s, "wave1_direction", 2, new[] { -20.0, -20 }, new[] { 20.0, 20 }, true, r);
            Vector(s, "wave2_direction", 2, new[] { -20.0, -20 }, new[] { 20.0, 20 }, true, r);
            Uuid(s, "transparent_texture", false, r);

            KeepUnknown(s, r, WaterKeys);
            return r;
        }

        #endregion

        #region Day cycle

        private static OSDMap NormaliseDayCycle(OSDMap s)
        {
            OSDMap r = new OSDMap();
            r["type"] = OSD.FromString("daycycle");
            Name(s, r, "Day cycle");

            OSDMap frames = s.TryGetValue("frames", out OSD f) ? f as OSDMap : null;
            if (frames == null || frames.Count == 0 || frames.Count > MaxFrames)
                throw Bad("frames is missing or has too many entries");
            OSDArray tracks = s.TryGetValue("tracks", out OSD t) ? t as OSDArray : null;
            if (tracks == null || tracks.Count == 0)
                throw Bad("tracks is missing");

            OSDMap keptFrames = new OSDMap();
            Dictionary<string, SettingsKind> frameKinds = new Dictionary<string, SettingsKind>();
            foreach (KeyValuePair<string, OSD> pair in (IDictionary<string, OSD>)frames)
            {
                if (pair.Key.Length == 0 || pair.Key.Length > MaxFrameNameLength)
                    throw Bad("a frame has a name that is empty or too long");
                if (pair.Key.Any(IsHiddenControl))
                    throw Bad("a frame has a name with control or text-direction characters");
                OSDMap frame = pair.Value as OSDMap;
                if (frame == null)
                    throw Bad("a frame is not a map");

                string frameType = frame.TryGetValue("type", out OSD ft) && ft.Type == OSDType.String ? ft.AsString() : null;
                if (frameType == "sky")
                {
                    keptFrames[pair.Key] = NormaliseSky(frame);
                    frameKinds[pair.Key] = SettingsKind.Sky;
                }
                else if (frameType == "water")
                {
                    keptFrames[pair.Key] = NormaliseWater(frame);
                    frameKinds[pair.Key] = SettingsKind.Water;
                }
                else
                {
                    throw Bad("a frame is neither a sky nor a water");
                }
            }

            OSDArray keptTracks = new OSDArray();
            int waterKeys = 0;
            int groundKeys = 0;
            for (int index = 0; index < tracks.Count && index < MaxTracks; index++)
            {
                OSDArray track = tracks[index] as OSDArray;
                if (track == null || track.Count > MaxKeyframesPerTrack)
                    throw Bad("track " + index + " is not a list of at most " + MaxKeyframesPerTrack + " keyframes");

                OSDArray keptTrack = new OSDArray();
                foreach (OSD item in track)
                {
                    OSDMap key = item as OSDMap;
                    if (key == null || !key.TryGetValue("key_keyframe", out OSD at))
                        throw Bad("a keyframe has no position");
                    double position = Math.Min(1, Math.Max(0, Number(at, "key_keyframe")));

                    OSDMap kept = new OSDMap { ["key_keyframe"] = OSD.FromReal(position) };
                    if (key.TryGetValue("key_name", out OSD named) && named.Type == OSDType.String)
                    {
                        string frameName = named.AsString();
                        if (!frameKinds.TryGetValue(frameName, out SettingsKind kind))
                            throw Bad("a keyframe names a frame that is not there");
                        if ((index == 0) != (kind == SettingsKind.Water))
                            throw Bad("a keyframe is on the wrong kind of track");
                        kept["key_name"] = OSD.FromString(frameName);
                    }
                    else
                    {
                        // A key_id with no key_name: the viewers' validator lets it through but their day cycle reader only gives a keyframe a frame by its key_name, so it plays nothing there, and resolving
                        // it here would be an asset read in the middle of llGetEnvironment (and an asset id a resident can name without owning it). It is refused, not stored as a key that means nothing.
                        throw Bad("a keyframe names no frame");
                    }

                    keptTrack.Add(kept);
                    if (index == 0)
                        waterKeys++;
                    else if (index == 1)
                        groundKeys++;
                }
                keptTracks.Add(keptTrack);
            }

            if (waterKeys < 1)
                throw Bad("the day cycle has no water");
            // The viewers take a day with an empty water track or an empty ground-level sky track (1) as invalid (LLEnvironment::recordEnvironment), even when a higher sky track has keys.
            if (groundKeys < 1)
                throw Bad("the day cycle has no sky on its ground-level track");

            r["tracks"] = keptTracks;
            r["frames"] = keptFrames;
            KeepUnknown(s, r, new HashSet<string> { "type", "name", "tracks", "frames" });
            return r;
        }

        #endregion

        /// <summary>The day length (seconds) a viewer may ask for, or false.</summary>
        public static bool DayLengthOk(int seconds) { return seconds >= MinDayLength && seconds <= MaxDayLength; }

        public static bool DayOffsetOk(int seconds) { return seconds >= 0 && seconds <= MaxDayOffset; }
    }
}
