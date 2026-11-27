// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.StructuredData;

namespace Halcyon.Region.CoreModules.World.LightShare
{
    /// <summary>What <c>llSetEnvironment</c> returns (the Second Life LSL wiki's <c>ENV_*</c> values: Documented there, not measured here).</summary>
    public static class EnvironmentStatus
    {
        public const int Ok = 1;
        public const int NoEnvironment = -3;
        public const int InvalidRule = -5;
        public const int ValidationFail = -6;
        public const int Throttle = -8;
        public const int NoPermissions = -9;
    }

    /// <summary>The outcome of <see cref="ScriptEnvironmentRules.Parse"/>: a status, and when it is <see cref="EnvironmentStatus.Ok"/> the sky and water keys the rules set (the settings keys, checked and clamped).</summary>
    public sealed class ScriptEnvironmentChange
    {
        public int Status = EnvironmentStatus.Ok;
        public OSDMap Sky = new OSDMap();
        public OSDMap Water = new OSDMap();

        public bool Empty { get { return Sky.Count == 0 && Water.Count == 0; } }
    }

    /// <summary>
    /// Who may change an environment, the rule the <c>ExtEnvironment</c> capability and <c>llSetEnvironment</c> share (docs/environment.md "Permissions"). Pure of any request: it asks the scene's permissions
    /// and takes the region's parcel switch as a value. <b>Security-critical</b>: this is the one gate between a script and the environment of a region or a parcel.
    /// </summary>
    public static class EnvironmentPermission
    {
        /// <summary>
        /// May <paramref name="user"/> change the environment of the region (<paramref name="parcel"/> null) or of that parcel? A region's: an estate manager (the estate owner, a god). A parcel's: a god always,
        /// as the viewers have it (<c>LLEnvironment::canAgentUpdateParcelEnvironment</c>); anyone else only while the region allows parcel environments, and then the parcel's owner or a member of the owning
        /// group with the land-environment power (group power 46): <b>no estate-manager clause</b>, so an estate manager changes a parcel only when one of those holds for them (measured in Second Life, brief 98:
        /// an estate manager who is a plain member of the owning group has every control disabled, and a script of theirs is refused). <c>Permissions.CanEditParcel</c>, which every other parcel rule uses, has that
        /// clause, so this asks <c>CanEditParcelAsOwner</c>. For a script <paramref name="user"/> is the script's owner (the group, for an object deeded to one).
        /// </summary>
        public static bool MayChange(Scene scene, bool allowParcelOverride, UUID user, ILandObject parcel)
        {
            if (user == UUID.Zero)
                return false;
            if (parcel == null)
                return scene.Permissions.CanIssueEstateCommand(user, false);
            if (scene.Permissions.HasGodLevel(user, true))
                return true;
            if (!allowParcelOverride)
                return false;
            return scene.Permissions.CanEditParcelAsOwner(user, parcel, (GroupPowers)ExtEnvironmentModule.LandEnvironmentPower);
        }
    }

    /// <summary>
    /// The rules of <c>llSetEnvironment</c> (docs/environment.md "llSetEnvironment"): a rule list checked and turned into sky and water settings keys, and the overrides layered on a day cycle.
    /// <para>
    /// A list is read as the wiki lays it out: a rule number, then its arguments, rule after rule. An unknown rule, one only <c>llGetEnvironment</c> takes, a missing argument or one of the wrong type is
    /// <see cref="EnvironmentStatus.InvalidRule"/>; a value outside the range the wiki gives, a number that is not finite or a texture that names nothing is <see cref="EnvironmentStatus.ValidationFail"/>. A value the
    /// wiki gives no range for is clamped as a settings asset clamps it. The checked values are then run through <see cref="SettingsAsset"/>, so a script can set nothing a viewer could not.
    /// </para>
    /// <para>
    /// The overrides are a document of the keys scripts set, <c>{ sky: { all: {...}, "1": {...}, ... "4": {...} }, water: {...} }</c>, stored beside the day cycle and layered on it when it is shown
    /// (<see cref="Apply"/>): every keyframe of the track plays the overridden value, the rest of the frame follows the day. A track's own override beats the all-tracks one.
    /// </para>
    /// </summary>
    public static class ScriptEnvironmentRules
    {
        /// <summary>The most items a rule list may have; every rule the function takes, each with its arguments, is far fewer than this.</summary>
        public const int MaxItems = 512;

        private const string AllTracks = "all";

        private enum Kind { Float, Vector3, Vector2, Rotation, Texture }

        private sealed class Arg
        {
            public Kind Kind;
            public string Key;
            public string Haze;           // the key is inside legacy_haze
            public bool Water;
            public double[] Min;          // null: the wiki gives no range
            public double[] Max;
            public bool MinExclusive;     // the cloud scale is (0, 3]
        }

        private static Arg F(string key, double? min, double? max, bool water = false, string haze = null, bool minExclusive = false)
        {
            return new Arg { Kind = Kind.Float, Key = key, Water = water, Haze = haze, Min = min == null ? null : new[] { min.Value }, Max = max == null ? null : new[] { max.Value }, MinExclusive = minExclusive };
        }

        private static Arg V3(string key, double? min, double? max, bool water = false, string haze = null)
        {
            return new Arg { Kind = Kind.Vector3, Key = key, Water = water, Haze = haze, Min = min == null ? null : new[] { min.Value, min.Value, min.Value }, Max = max == null ? null : new[] { max.Value, max.Value, max.Value } };
        }

        private static Arg V2(string key, double min, double max, bool water = false)
        {
            return new Arg { Kind = Kind.Vector2, Key = key, Water = water, Min = new[] { min, min }, Max = new[] { max, max } };
        }

        private static Arg R(string key) { return new Arg { Kind = Kind.Rotation, Key = key }; }

        private static Arg T(string key, bool water = false) { return new Arg { Kind = Kind.Texture, Key = key, Water = water }; }

        /// <summary>The rules a script may set, with the arguments of each in order. The ranges are the Second Life LSL wiki's (Documented); a rule with no range there has none here.</summary>
        private static readonly Dictionary<int, Arg[]> Table = new Dictionary<int, Arg[]>
        {
            [EnvironmentRule.SKY_AMBIENT] = new[] { V3("ambient", null, null, haze: "legacy_haze") },
            [EnvironmentRule.SKY_CLOUDS] = new[]
            {
                V3("cloud_color", 0, 1), F("cloud_shadow", 0, 1), F("cloud_scale", 0, 3, minExclusive: true), F("cloud_variance", 0, 1), V2("cloud_scroll_rate", -50, 50),
                new Arg { Kind = Kind.Vector3, Key = "cloud_pos_density1", Min = new[] { 0.0, 0, 0 }, Max = new[] { 1.0, 1, 3 } }, V3("cloud_pos_density2", 0, 1),
            },
            [EnvironmentRule.SKY_CLOUD_TEXTURE] = new[] { T("cloud_id") },
            [EnvironmentRule.SKY_DOME] = new[] { F("dome_offset", 0, 1), F("dome_radius", 1000, 2000), F("max_y", 0, 10000) },
            [EnvironmentRule.SKY_GAMMA] = new[] { F("gamma", 0, 20) },
            [EnvironmentRule.SKY_GLOW] = new[] { F("glow_size", 0.2, 40), F("glow_focus", -10, 10) },
            [EnvironmentRule.SKY_MOON] = new[] { R("moon_rotation"), F("moon_scale", 0.25, 20), F("moon_brightness", 0, 1) },
            [EnvironmentRule.SKY_MOON_TEXTURE] = new[] { T("moon_id") },
            [EnvironmentRule.SKY_STAR_BRIGHTNESS] = new[] { F("star_brightness", 0, 500) },
            [EnvironmentRule.SKY_SUN] = new[] { R("sun_rotation"), F("sun_scale", 0.25, 20), V3("sunlight_color", 0, 1) },
            [EnvironmentRule.SKY_SUN_TEXTURE] = new[] { T("sun_id") },
            [EnvironmentRule.SKY_PLANET] = new[] { F("planet_radius", 1000, 32768), F("sky_bottom_radius", 1000, 32768), F("sky_top_radius", 1000, 32768) },
            [EnvironmentRule.SKY_REFRACTION] = new[] { F("moisture_level", 0, 1), F("droplet_radius", 5, 1000), F("ice_level", 0, 1) },
            [EnvironmentRule.SKY_BLUE] = new[] { V3("blue_density", null, null, haze: "legacy_haze"), V3("blue_horizon", null, null, haze: "legacy_haze") },
            [EnvironmentRule.SKY_HAZE] = new[]
            {
                F("haze_density", null, null, haze: "legacy_haze"), F("haze_horizon", null, null, haze: "legacy_haze"),
                F("density_multiplier", null, null, haze: "legacy_haze"), F("distance_multiplier", null, null, haze: "legacy_haze"),
            },
            [EnvironmentRule.SKY_REFLECTION_PROBE_AMBIANCE] = new[] { F("reflection_probe_ambiance", 0, 10) },
            [EnvironmentRule.WATER_BLUR_MULTIPLIER] = new[] { F("blur_multiplier", -0.5, 0.5, water: true) },
            [EnvironmentRule.WATER_FOG] = new[] { V3("water_fog_color", 0, 1, water: true), F("water_fog_density", -10, 10, water: true), F("underwater_fog_mod", 0, 20, water: true) },
            [EnvironmentRule.WATER_FRESNEL] = new[] { F("fresnel_offset", 0, 1, water: true), F("fresnel_scale", 0, 1, water: true) },
            [EnvironmentRule.WATER_NORMAL_TEXTURE] = new[] { T("normal_map", water: true) },
            [EnvironmentRule.WATER_NORMAL_SCALE] = new[] { V3("normal_scale", 0, 10, water: true) },
            [EnvironmentRule.WATER_REFRACTION] = new[] { F("scale_above", 0, 3, water: true), F("scale_below", 0, 3, water: true) },
            [EnvironmentRule.WATER_WAVE_DIRECTION] = new[] { V2("wave1_direction", -20, 20, water: true), V2("wave2_direction", -20, 20, water: true) },
        };

        /// <summary>Every key a script may override in a sky frame (the keys of <see cref="Table"/>), by the settings key; the haze keys are inside <c>legacy_haze</c>.</summary>
        private static readonly HashSet<string> SkyKeys = new HashSet<string>(Table.Values.SelectMany(a => a).Where(a => !a.Water && a.Haze == null).Select(a => a.Key == "glow_size" || a.Key == "glow_focus" ? "glow" : a.Key));
        private static readonly HashSet<string> HazeKeys = new HashSet<string>(Table.Values.SelectMany(a => a).Where(a => a.Haze != null).Select(a => a.Key));
        private static readonly HashSet<string> WaterKeys = new HashSet<string>(Table.Values.SelectMany(a => a).Where(a => a.Water).Select(a => a.Key));

        private static readonly string[] SlotNames = { AllTracks, "1", "2", "3", "4" };

        // ---- the rule list

        private sealed class Refusal : Exception
        {
            public readonly int Status;
            public Refusal(int status) { Status = status; }
        }

        /// <summary>
        /// Checks a rule list and turns it into the sky and water keys it sets. Nothing is partly applied: a list with one bad rule is refused whole and the change carries nothing.
        /// <paramref name="resolveTexture"/> turns the string of a texture rule into an id (null when it names nothing).
        /// </summary>
        public static ScriptEnvironmentChange Parse(IReadOnlyList<object> rules, Func<string, UUID?> resolveTexture)
        {
            ScriptEnvironmentChange change = new ScriptEnvironmentChange();
            if (rules == null || rules.Count == 0)
                return change;
            if (rules.Count > MaxItems)
                return Failed(EnvironmentStatus.InvalidRule);

            OSDMap rawSky = new OSDMap();
            OSDMap rawWater = new OSDMap();
            try
            {
                int at = 0;
                while (at < rules.Count)
                {
                    if (!(rules[at] is int rule) || !Table.TryGetValue(rule, out Arg[] args))
                        throw new Refusal(EnvironmentStatus.InvalidRule);
                    at++;
                    if (at + args.Length > rules.Count)
                        throw new Refusal(EnvironmentStatus.InvalidRule);
                    foreach (Arg arg in args)
                        Read(arg, rules[at++], resolveTexture, arg.Water ? rawWater : rawSky);
                }

                CombineGlow(rawSky);
                change.Sky = Normalise(rawSky, sky: true);
                change.Water = Normalise(rawWater, sky: false);
                return change;
            }
            catch (Refusal r)
            {
                return Failed(r.Status);
            }
        }

        private static ScriptEnvironmentChange Failed(int status) { return new ScriptEnvironmentChange { Status = status }; }

        private static void Read(Arg arg, object value, Func<string, UUID?> resolveTexture, OSDMap target)
        {
            OSD parsed;
            switch (arg.Kind)
            {
                case Kind.Float:
                    parsed = OSD.FromReal(Checked(Number(value), arg, 0));
                    break;
                case Kind.Vector3:
                {
                    if (!(value is Vector3 v))
                        throw new Refusal(EnvironmentStatus.InvalidRule);
                    parsed = new OSDArray { OSD.FromReal(Checked(Number(v.X), arg, 0)), OSD.FromReal(Checked(Number(v.Y), arg, 1)), OSD.FromReal(Checked(Number(v.Z), arg, 2)) };
                    break;
                }
                case Kind.Vector2:
                {
                    // Only x and y mean anything (x is east and west, y north and south); z is unused but must still be a number.
                    if (!(value is Vector3 v))
                        throw new Refusal(EnvironmentStatus.InvalidRule);
                    Checked(Number(v.Z), null, 0);
                    parsed = new OSDArray { OSD.FromReal(Checked(Number(v.X), arg, 0)), OSD.FromReal(Checked(Number(v.Y), arg, 1)) };
                    break;
                }
                case Kind.Rotation:
                {
                    if (!(value is Quaternion q))
                        throw new Refusal(EnvironmentStatus.InvalidRule);
                    parsed = new OSDArray { OSD.FromReal(Checked(Number(q.X), null, 0)), OSD.FromReal(Checked(Number(q.Y), null, 0)), OSD.FromReal(Checked(Number(q.Z), null, 0)), OSD.FromReal(Checked(Number(q.W), null, 0)) };
                    break;
                }
                default:
                {
                    if (!(value is string text))
                        throw new Refusal(EnvironmentStatus.InvalidRule);
                    UUID? id = resolveTexture == null ? null : resolveTexture(text);
                    if (id == null)
                        throw new Refusal(EnvironmentStatus.ValidationFail);
                    parsed = OSD.FromUUID(id.Value);
                    break;
                }
            }

            if (arg.Haze != null)
            {
                if (!target.TryGetValue(arg.Haze, out OSD existing) || !(existing is OSDMap haze))
                    target[arg.Haze] = haze = new OSDMap();
                haze[arg.Key] = parsed;
            }
            else
            {
                target[arg.Key] = parsed;
            }
        }

        /// <summary>A number a script gave, as the decimal it wrote (0.4 is 0.4 and not the nearest float's 0.4000000059604645); an integer is accepted where a float is asked. Anything else is a wrong type.</summary>
        private static double Number(object value)
        {
            switch (value)
            {
                case int i: return i;
                case float f: return float.IsNaN(f) || float.IsInfinity(f) ? f : double.Parse(f.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
                case double d: return d;
                default: throw new Refusal(EnvironmentStatus.InvalidRule);
            }
        }

        private static double Checked(double value, Arg arg, int component)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new Refusal(EnvironmentStatus.ValidationFail);
            if (arg == null)
                return value;
            if (arg.Min != null && (arg.MinExclusive ? value <= arg.Min[component] : value < arg.Min[component]))
                throw new Refusal(EnvironmentStatus.ValidationFail);
            if (arg.Max != null && value > arg.Max[component])
                throw new Refusal(EnvironmentStatus.ValidationFail);
            return value;
        }

        /// <summary>The glow is one key of three numbers (the size, an unused middle, the focus); the rule has two arguments.</summary>
        private static void CombineGlow(OSDMap sky)
        {
            if (!sky.TryGetValue("glow_size", out OSD size) && !sky.TryGetValue("glow_focus", out _))
                return;
            sky.TryGetValue("glow_focus", out OSD focus);
            sky["glow"] = new OSDArray { size ?? OSD.FromReal(1), OSD.FromReal(0), focus ?? OSD.FromReal(0) };
            sky.Remove("glow_size");
            sky.Remove("glow_focus");
        }

        /// <summary>
        /// The keys, run through <see cref="SettingsAsset"/>: a frame made from the default with these keys is checked as any sky or water a viewer sent would be, and the keys come back as it keeps them
        /// (clamped to its ranges, a rotation normalised). A document it refuses refuses the change.
        /// </summary>
        private static OSDMap Normalise(OSDMap raw, bool sky)
        {
            if (raw.Count == 0)
                return new OSDMap();

            OSDMap frame = Clone(sky ? DefaultEnvironments.ClearDaySky() : DefaultEnvironments.CalmWater());
            MergeInto(frame, raw);
            SettingsCheck check = SettingsAsset.CheckParsed(frame);
            if (!check.Ok)
                throw new Refusal(EnvironmentStatus.ValidationFail);

            OSDMap kept = new OSDMap();
            foreach (KeyValuePair<string, OSD> pair in (IDictionary<string, OSD>)raw)
            {
                if (pair.Value is OSDMap sub && pair.Key == "legacy_haze")
                {
                    OSDMap haze = new OSDMap();
                    OSDMap checkedHaze = (OSDMap)check.Settings["legacy_haze"];
                    foreach (string key in ((IDictionary<string, OSD>)sub).Keys)
                        haze[key] = checkedHaze[key];
                    kept["legacy_haze"] = haze;
                }
                else
                {
                    kept[pair.Key] = check.Settings[pair.Key];
                }
            }
            return kept;
        }

        // ---- the overrides document

        private static string SlotName(int slot)
        {
            return slot < 0 ? AllTracks : slot.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The overrides document after a change has been merged in at a slot (-1 all tracks, 1 to 4 a sky track); the water's keys are the water's whatever the slot.</summary>
        public static OSDMap Merge(OSDMap current, int slot, ScriptEnvironmentChange change)
        {
            OSDMap result = Clone(current ?? new OSDMap());
            if (change.Sky.Count > 0)
            {
                OSDMap sky = result.TryGetValue("sky", out OSD s) && s is OSDMap existing ? existing : (OSDMap)(result["sky"] = new OSDMap());
                string name = SlotName(slot);
                OSDMap layer = sky.TryGetValue(name, out OSD l) && l is OSDMap found ? found : (OSDMap)(sky[name] = new OSDMap());
                MergeInto(layer, change.Sky);
            }
            if (change.Water.Count > 0)
            {
                OSDMap water = result.TryGetValue("water", out OSD w) && w is OSDMap existing ? existing : (OSDMap)(result["water"] = new OSDMap());
                MergeInto(water, change.Water);
            }
            return result;
        }

        /// <summary>The overrides document with one slot cleared (a sky track), or everything (-1), the water's too.</summary>
        public static OSDMap Clear(OSDMap current, int slot)
        {
            if (slot < 0)
                return new OSDMap();
            OSDMap result = Clone(current ?? new OSDMap());
            if (result.TryGetValue("sky", out OSD s) && s is OSDMap sky)
            {
                sky.Remove(SlotName(slot));
                if (sky.Count == 0)
                    result.Remove("sky");
            }
            return result;
        }

        public static bool IsEmpty(OSDMap overrides)
        {
            if (overrides == null)
                return true;
            if (overrides.TryGetValue("sky", out OSD s) && s is OSDMap sky && sky.Values.OfType<OSDMap>().Any(layer => layer.Count > 0))
                return false;
            return !(overrides.TryGetValue("water", out OSD w) && w is OSDMap water && water.Count > 0);
        }

        /// <summary>The overrides as stored text, or null when there are none.</summary>
        public static string ToStoredText(OSDMap overrides)
        {
            return IsEmpty(overrides) ? null : OSDParser.SerializeLLSDNotation(overrides);
        }

        /// <summary>
        /// Reads stored text back, checking it as it was checked when it was made: only the slots and keys a change writes, every value through <see cref="SettingsAsset"/> again (so a hand-edited number is
        /// clamped and a document that is not what a change writes is not kept). False, with an empty document, when it is not acceptable.
        /// </summary>
        public static bool TryLoad(string text, out OSDMap overrides)
        {
            overrides = new OSDMap();
            if (string.IsNullOrWhiteSpace(text) || !LlsdGuard.TryParse(text, SettingsAsset.MaxBytes, out OSD parsed, out _) || !(parsed is OSDMap map))
                return false;

            try
            {
                OSDMap result = new OSDMap();
                foreach (KeyValuePair<string, OSD> top in (IDictionary<string, OSD>)map)
                {
                    if (top.Key == "sky" && top.Value is OSDMap sky)
                    {
                        OSDMap kept = new OSDMap();
                        foreach (KeyValuePair<string, OSD> layer in (IDictionary<string, OSD>)sky)
                        {
                            if (!SlotNames.Contains(layer.Key) || !(layer.Value is OSDMap values))
                                return false;
                            OSDMap partial = Normalise(Allowed(values, SkyKeys, sky: true), sky: true);
                            if (partial.Count > 0)
                                kept[layer.Key] = partial;
                        }
                        if (kept.Count > 0)
                            result["sky"] = kept;
                    }
                    else if (top.Key == "water" && top.Value is OSDMap water)
                    {
                        OSDMap partial = Normalise(Allowed(water, WaterKeys, sky: false), sky: false);
                        if (partial.Count > 0)
                            result["water"] = partial;
                    }
                    else
                    {
                        return false;
                    }
                }
                overrides = result;
                return true;
            }
            catch (Refusal)
            {
                return false;
            }
        }

        /// <summary>The keys of a stored layer, each of them one a change can write (the haze keys inside <c>legacy_haze</c>); anything else refuses the layer.</summary>
        private static OSDMap Allowed(OSDMap values, HashSet<string> keys, bool sky)
        {
            OSDMap result = new OSDMap();
            foreach (KeyValuePair<string, OSD> pair in (IDictionary<string, OSD>)values)
            {
                if (sky && pair.Key == "legacy_haze" && pair.Value is OSDMap haze)
                {
                    if (haze.Keys.Any(k => !HazeKeys.Contains(k)))
                        throw new Refusal(EnvironmentStatus.ValidationFail);
                    result[pair.Key] = Clone(haze);
                }
                else if (keys.Contains(pair.Key))
                {
                    result[pair.Key] = pair.Value;
                }
                else
                {
                    throw new Refusal(EnvironmentStatus.ValidationFail);
                }
            }
            return result;
        }

        // ---- layering

        /// <summary>The day cycle as the overrides leave it: a copy, the original is not touched.</summary>
        public static OSDMap Apply(OSDMap day, OSDMap overrides)
        {
            OSDMap result = Clone(day);
            if (IsEmpty(overrides))
                return result;

            OSDArray tracks = (OSDArray)result["tracks"];
            OSDMap frames = (OSDMap)result["frames"];
            OSDMap sky = overrides.TryGetValue("sky", out OSD s) ? s as OSDMap : null;
            OSDMap water = overrides.TryGetValue("water", out OSD w) ? w as OSDMap : null;

            for (int track = 0; track < tracks.Count; track++)
            {
                OSDMap layer;
                if (track == 0)
                {
                    layer = water;
                }
                else
                {
                    layer = new OSDMap();
                    if (sky != null && sky.TryGetValue(AllTracks, out OSD all) && all is OSDMap allLayer)
                        MergeInto(layer, allLayer);
                    if (sky != null && sky.TryGetValue(track.ToString(CultureInfo.InvariantCulture), out OSD own) && own is OSDMap ownLayer)
                        MergeInto(layer, ownLayer);
                }
                if (layer == null || layer.Count == 0 || !(tracks[track] is OSDArray keys))
                    continue;

                foreach (OSD item in keys)
                {
                    OSDMap key = (OSDMap)item;
                    string name = key["key_name"].AsString();
                    if (!frames.TryGetValue(name, out OSD frame) || !(frame is OSDMap source))
                        continue;

                    // A frame may be shared by tracks: the track gets a copy of its own, named after the track, and the others keep the frame.
                    string copy = name + "~" + track.ToString(CultureInfo.InvariantCulture);
                    if (!frames.ContainsKey(copy))
                        frames[copy] = Override(Clone(source), layer);
                    key["key_name"] = OSD.FromString(copy);
                }
            }

            HashSet<string> used = new HashSet<string>();
            foreach (OSD track in tracks)
            {
                foreach (OSD key in (OSDArray)track)
                    used.Add(((OSDMap)key)["key_name"].AsString());
            }
            foreach (string name in ((IDictionary<string, OSD>)frames).Keys.Where(k => !used.Contains(k)).ToList())
                frames.Remove(name);
            return result;
        }

        private static OSDMap Override(OSDMap frame, OSDMap layer)
        {
            foreach (KeyValuePair<string, OSD> pair in (IDictionary<string, OSD>)layer)
            {
                if (pair.Key == "glow" && pair.Value is OSDArray glow && glow.Count == 3)
                {
                    // The size and the focus are the rule's; the frame's own middle number (and a fourth, if it has one) stay: no rule sets them.
                    OSDArray merged = frame.TryGetValue("glow", out OSD own) && own is OSDArray ownGlow && ownGlow.Count >= 3 ? (OSDArray)Clone(ownGlow) : new OSDArray { OSD.FromReal(0), OSD.FromReal(0), OSD.FromReal(0) };
                    merged[0] = glow[0];
                    merged[2] = glow[2];
                    frame["glow"] = merged;
                }
                else if (pair.Key == "legacy_haze" && pair.Value is OSDMap haze)
                {
                    if (!frame.TryGetValue("legacy_haze", out OSD existing) || !(existing is OSDMap target))
                        frame["legacy_haze"] = target = new OSDMap();
                    MergeInto(target, haze);
                }
                else
                {
                    frame[pair.Key] = Clone(pair.Value);
                }
            }
            return frame;
        }

        // ---- plumbing

        /// <summary>Puts the keys of <paramref name="from"/> in <paramref name="into"/>; a haze map is merged key by key, everything else replaced.</summary>
        private static void MergeInto(OSDMap into, OSDMap from)
        {
            foreach (KeyValuePair<string, OSD> pair in (IDictionary<string, OSD>)from)
            {
                if (pair.Value is OSDMap sub && into.TryGetValue(pair.Key, out OSD existing) && existing is OSDMap target)
                    MergeInto(target, sub);
                else
                    into[pair.Key] = Clone(pair.Value);
            }
        }

        private static OSDMap Clone(OSDMap map) { return (OSDMap)Clone((OSD)map); }

        private static OSD Clone(OSD value)
        {
            switch (value)
            {
                case OSDMap map:
                {
                    OSDMap copy = new OSDMap();
                    foreach (KeyValuePair<string, OSD> pair in (IDictionary<string, OSD>)map)
                        copy[pair.Key] = Clone(pair.Value);
                    return copy;
                }
                case OSDArray array:
                {
                    OSDArray copy = new OSDArray();
                    foreach (OSD item in array)
                        copy.Add(Clone(item));
                    return copy;
                }
                default:
                    return value;
            }
        }
    }
}
