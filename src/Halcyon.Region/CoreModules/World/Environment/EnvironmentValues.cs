// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using LibreMetaverse;
using LibreMetaverse.StructuredData;

namespace Halcyon.Region.CoreModules.World.LightShare
{
    /// <summary>The rule numbers of <c>llGetEnvironment</c> (the Second Life LSL wiki's constants: Documented there, not measured here).</summary>
    public static class EnvironmentRule
    {
        public const int SKY_AMBIENT = 0;
        public const int SKY_TEXTURE_DEFAULTS = 1;
        public const int SKY_CLOUDS = 2;
        public const int SKY_DOME = 4;
        public const int SKY_GAMMA = 5;
        public const int SKY_GLOW = 6;
        public const int SKY_LIGHT = 8;
        public const int SKY_MOON = 9;
        public const int SKY_PLANET = 10;
        public const int SKY_REFRACTION = 11;
        public const int SKY_STAR_BRIGHTNESS = 13;
        public const int SKY_SUN = 14;
        public const int SKY_TRACKS = 15;
        public const int SKY_REFLECTION_PROBE_AMBIANCE = 24;
        public const int WATER_BLUR_MULTIPLIER = 100;
        public const int WATER_FOG = 101;
        public const int WATER_FRESNEL = 102;
        public const int WATER_TEXTURE_DEFAULTS = 103;
        public const int WATER_NORMAL_SCALE = 104;
        public const int WATER_REFRACTION = 105;
        public const int WATER_WAVE_DIRECTION = 106;
        public const int ENVIRONMENT_DAYINFO = 200;

        // The rules only llSetEnvironment takes (the wiki's values); llGetEnvironment answers none of them.
        public const int SKY_CLOUD_TEXTURE = 19;
        public const int SKY_MOON_TEXTURE = 20;
        public const int SKY_SUN_TEXTURE = 21;
        public const int SKY_BLUE = 22;
        public const int SKY_HAZE = 23;
        public const int WATER_NORMAL_TEXTURE = 107;
    }

    /// <summary>
    /// What a script is told by <c>llGetEnvironment</c> (handoff brief 16 item 5): the sky and water of a day cycle at a moment and an altitude, as the values the LSL function lists. The frame in
    /// force is the interpolation of the track's two keyframes either side of the moment (numbers and vectors linearly, rotations by normalised linear interpolation, everything else from the earlier
    /// key). The values that the viewers compute from the atmosphere model rather than read from the settings (<c>SKY_LIGHT</c>'s fade colour and total ambient, the sun's and moon's own ambient and
    /// diffuse colours, the dome's offset and radius) are approximations, documented in docs/environment.md.
    /// </summary>
    public static class EnvironmentValues
    {
        /// <summary>The sky track at an altitude: 1 on the ground, 2 to 4 from the altitudes up; a track with no keys gives way to the one below.</summary>
        public static int SkyTrackAt(OSDMap day, double[] altitudes, double z)
        {
            int track = 1;
            for (int i = 0; i < altitudes.Length && i < 3; i++)
            {
                if (z >= altitudes[i])
                    track = i + 2;
            }
            OSDArray tracks = day["tracks"] as OSDArray;
            while (track > 1 && (tracks == null || tracks.Count <= track || !(tracks[track] is OSDArray t) || t.Count == 0))
                track--;
            return track;
        }

        /// <summary>The day's position (0 to 1) at a moment: the seconds since the epoch, moved by the offset, in a day of the given length.</summary>
        public static double DayPosition(double epochSeconds, int dayLength, int dayOffset)
        {
            double seconds = (epochSeconds + dayOffset) % dayLength;
            if (seconds < 0)
                seconds += dayLength;
            return seconds / dayLength;
        }

        /// <summary>The frame of a track at a day position, interpolated; null when the track has no usable key. A key names its frame by <c>key_name</c>, the only way a day cycle checked by <see cref="SettingsAsset"/> can: a key with only a <c>key_id</c> is refused there, as the viewers give it no frame either.</summary>
        public static OSDMap FrameAt(OSDMap day, int track, double position)
        {
            OSDArray tracks = day["tracks"] as OSDArray;
            OSDMap frames = day["frames"] as OSDMap;
            if (tracks == null || frames == null || tracks.Count <= track || !(tracks[track] is OSDArray keys))
                return null;

            List<(double At, OSDMap Frame)> list = new List<(double, OSDMap)>();
            foreach (OSD item in keys)
            {
                OSDMap key = item as OSDMap;
                if (key != null && key.TryGetValue("key_name", out OSD name) && frames.TryGetValue(name.AsString(), out OSD frame) && frame is OSDMap map)
                    list.Add((key["key_keyframe"].AsReal(), map));
            }
            if (list.Count == 0)
                return null;
            list.Sort((a, b) => a.At.CompareTo(b.At));
            if (list.Count == 1)
                return list[0].Frame;

            // The key at or before the position (wrapping round from the last key), and the one after it.
            int next = list.FindIndex(k => k.At > position);
            int previous;
            if (next < 0)
            {
                next = 0;
                previous = list.Count - 1;
            }
            else
            {
                previous = next == 0 ? list.Count - 1 : next - 1;
            }

            double from = list[previous].At, to = list[next].At;
            double span = to - from;
            double into = position - from;
            if (span <= 0)
                span += 1;
            if (into < 0)
                into += 1;
            double t = span <= 0 ? 0 : Math.Min(1, Math.Max(0, into / span));
            return Blend(list[previous].Frame, list[next].Frame, t);
        }

        private static bool IsNumber(OSD value) { return value.Type == OSDType.Real || value.Type == OSDType.Integer; }

        private static OSDMap Blend(OSDMap a, OSDMap b, double t)
        {
            OSDMap result = new OSDMap();
            foreach (KeyValuePair<string, OSD> pair in (IDictionary<string, OSD>)a)
            {
                OSD other = b.TryGetValue(pair.Key, out OSD o) ? o : null;
                result[pair.Key] = other == null ? pair.Value : BlendValue(pair.Key, pair.Value, other, t);
            }
            return result;
        }

        private static OSD BlendValue(string key, OSD a, OSD b, double t)
        {
            if (IsNumber(a) && IsNumber(b))
                return OSD.FromReal(a.AsReal() + (b.AsReal() - a.AsReal()) * t);
            if (a is OSDMap ma && b is OSDMap mb)
                return Blend(ma, mb, t);
            if (a is OSDArray xs && b is OSDArray ys && xs.Count == ys.Count && xs.Count > 0 && xs.All(IsNumber) && ys.All(IsNumber))
            {
                double[] x = xs.Select(v => v.AsReal()).ToArray(), y = ys.Select(v => v.AsReal()).ToArray();
                if (x.Length == 4 && key.EndsWith("_rotation", StringComparison.Ordinal))
                {
                    // A rotation: the shorter way round, then normalised.
                    double dot = x[0] * y[0] + x[1] * y[1] + x[2] * y[2] + x[3] * y[3];
                    double sign = dot < 0 ? -1 : 1;
                    double[] q = new double[4];
                    for (int i = 0; i < 4; i++)
                        q[i] = x[i] + (sign * y[i] - x[i]) * t;
                    double length = Math.Sqrt(q.Sum(v => v * v));
                    return new OSDArray(q.Select(v => (OSD)OSD.FromReal(length < 1e-9 ? v : v / length)).ToList());
                }
                return new OSDArray(x.Select((v, i) => (OSD)OSD.FromReal(v + (y[i] - v) * t)).ToList());
            }
            return a;
        }

        private static double Real(OSDMap map, string key, double fallback)
        {
            return map != null && map.TryGetValue(key, out OSD v) && IsNumber(v) ? v.AsReal() : fallback;
        }

        private static float F(double d) { return (float)d; }

        private static Vector3 Vec(OSDMap map, string key, Vector3 fallback)
        {
            if (map != null && map.TryGetValue(key, out OSD v) && v is OSDArray a && a.Count >= 3 && a.Take(3).All(IsNumber))
                return new Vector3(F(a[0].AsReal()), F(a[1].AsReal()), F(a[2].AsReal()));
            return fallback;
        }

        private static Quaternion Rot(OSDMap map, string key)
        {
            if (map != null && map.TryGetValue(key, out OSD v) && v is OSDArray a && a.Count == 4 && a.All(IsNumber))
                return new Quaternion(F(a[0].AsReal()), F(a[1].AsReal()), F(a[2].AsReal()), F(a[3].AsReal()));
            return Quaternion.Identity;
        }

        private static bool IsDefaultTexture(OSDMap map, string key, UUID standard)
        {
            if (map == null || !map.TryGetValue(key, out OSD v))
                return true;
            UUID id = v.AsUUID();
            return id == standard || (standard != UUID.Zero && id == UUID.Zero);
        }

        /// <summary>
        /// The values of the rules, in order, for the day at the moment and the altitude. False, with the first rule that is not one <c>llGetEnvironment</c> lists, when a rule is unknown.
        /// </summary>
        public static bool TryRead(OSDMap day, int dayLength, int dayOffset, double[] altitudes, double z, double epochSeconds, IReadOnlyList<int> rules, out List<object> values, out int badRule)
        {
            values = new List<object>();
            badRule = 0;

            double position = DayPosition(epochSeconds, dayLength, dayOffset);
            OSDMap sky = FrameAt(day, SkyTrackAt(day, altitudes, z), position) ?? DefaultEnvironments.ClearDaySky();
            OSDMap water = FrameAt(day, 0, position) ?? DefaultEnvironments.CalmWater();
            OSDMap haze = sky["legacy_haze"] as OSDMap;
            Vector3 ambient = Vec(haze, "ambient", new Vector3(0.8f, 0.8f, 0.8f));

            foreach (int rule in rules)
            {
                switch (rule)
                {
                    case EnvironmentRule.SKY_AMBIENT:
                        values.Add(ambient);
                        break;
                    case EnvironmentRule.SKY_TEXTURE_DEFAULTS:
                        values.Add(IsDefaultTexture(sky, "bloom_id", DefaultEnvironments.BloomTexture) ? 1 : 0);
                        values.Add(IsDefaultTexture(sky, "halo_id", DefaultEnvironments.HaloTexture) ? 1 : 0);
                        values.Add(IsDefaultTexture(sky, "rainbow_id", DefaultEnvironments.RainbowTexture) ? 1 : 0);
                        break;
                    case EnvironmentRule.SKY_CLOUDS:
                    {
                        OSDArray scroll = sky["cloud_scroll_rate"] as OSDArray;
                        values.Add(Vec(sky, "cloud_color", Vector3.Zero));
                        values.Add(F(Real(sky, "cloud_shadow", 0)));
                        values.Add(F(Real(sky, "cloud_scale", 0)));
                        values.Add(F(Real(sky, "cloud_variance", 0)));
                        values.Add(scroll != null && scroll.Count >= 2 ? new Vector3(F(scroll[0].AsReal()), F(scroll[1].AsReal()), 0) : Vector3.Zero);
                        values.Add(Vec(sky, "cloud_pos_density1", Vector3.Zero));
                        values.Add(Vec(sky, "cloud_pos_density2", Vector3.Zero));
                        values.Add(IsDefaultTexture(sky, "cloud_id", DefaultEnvironments.CloudTexture) ? 1 : 0);
                        break;
                    }
                    case EnvironmentRule.SKY_DOME:
                        // What a sky stores (dome_offset and dome_radius: what llSetEnvironment's SKY_DOME sets, so a set reads back); a sky that holds none answers the viewers' fixed dome
                        // (an offset of 0.96 and a radius of 15000 in the Windlight sky they keep): Recalled, not read from the settings.
                        values.Add(F(Real(sky, "dome_offset", 0.96)));
                        values.Add(F(Real(sky, "dome_radius", 15000)));
                        values.Add(F(Real(sky, "max_y", 1500)));
                        break;
                    case EnvironmentRule.SKY_GAMMA:
                        values.Add(F(Real(sky, "gamma", 1)));
                        break;
                    case EnvironmentRule.SKY_GLOW:
                    {
                        OSDArray glow = sky["glow"] as OSDArray;
                        values.Add(glow != null && glow.Count >= 3 ? F(glow[0].AsReal()) : 0f);
                        values.Add(glow != null && glow.Count >= 3 ? F(glow[2].AsReal()) : 0f);
                        break;
                    }
                    case EnvironmentRule.SKY_LIGHT:
                    {
                        // The direction the light comes from: the sun while it is up, the moon when it is not; the fade colour and the total ambient are approximated by the sun's colour and the ambient.
                        Vector3 sun = Vector3.UnitX * Rot(sky, "sun_rotation"), moon = Vector3.UnitX * Rot(sky, "moon_rotation");
                        values.Add(sun.Z > 0 ? sun : moon);
                        values.Add(Vec(sky, "sunlight_color", Vector3.Zero));
                        values.Add(ambient);
                        break;
                    }
                    case EnvironmentRule.SKY_MOON:
                    {
                        Quaternion q = Rot(sky, "moon_rotation");
                        float brightness = F(Real(sky, "moon_brightness", 0));
                        values.Add(q);
                        values.Add(F(Real(sky, "moon_scale", 1)));
                        values.Add(brightness);
                        values.Add(IsDefaultTexture(sky, "moon_id", DefaultEnvironments.MoonTexture) ? 1 : 0);
                        values.Add(Vector3.UnitX * q);
                        values.Add(ambient);
                        values.Add(new Vector3(brightness, brightness, brightness));
                        break;
                    }
                    case EnvironmentRule.SKY_PLANET:
                        values.Add(F(Real(sky, "planet_radius", 6360)));
                        values.Add(F(Real(sky, "sky_bottom_radius", 6360)));
                        values.Add(F(Real(sky, "sky_top_radius", 6420)));
                        break;
                    case EnvironmentRule.SKY_REFRACTION:
                        values.Add(F(Real(sky, "moisture_level", 0)));
                        values.Add(F(Real(sky, "droplet_radius", 800)));
                        values.Add(F(Real(sky, "ice_level", 0)));
                        break;
                    case EnvironmentRule.SKY_STAR_BRIGHTNESS:
                        values.Add(F(Real(sky, "star_brightness", 0)));
                        break;
                    case EnvironmentRule.SKY_SUN:
                    {
                        Quaternion q = Rot(sky, "sun_rotation");
                        Vector3 colour = Vec(sky, "sunlight_color", Vector3.Zero);
                        values.Add(q);
                        values.Add(F(Real(sky, "sun_scale", 1)));
                        values.Add(colour);
                        values.Add(IsDefaultTexture(sky, "sun_id", UUID.Zero) ? 1 : 0);
                        values.Add(Vector3.UnitX * q);
                        values.Add(ambient);
                        values.Add(colour);
                        break;
                    }
                    case EnvironmentRule.SKY_TRACKS:
                        for (int i = 0; i < 3; i++)
                            values.Add(F(i < altitudes.Length ? altitudes[i] : 0));
                        break;
                    case EnvironmentRule.SKY_REFLECTION_PROBE_AMBIANCE:
                        values.Add(F(Real(sky, "reflection_probe_ambiance", 0)));
                        break;
                    case EnvironmentRule.WATER_BLUR_MULTIPLIER:
                        values.Add(F(Real(water, "blur_multiplier", 0)));
                        break;
                    case EnvironmentRule.WATER_FOG:
                        values.Add(Vec(water, "water_fog_color", Vector3.Zero));
                        values.Add(F(Real(water, "water_fog_density", 0)));
                        values.Add(F(Real(water, "underwater_fog_mod", 0)));
                        break;
                    case EnvironmentRule.WATER_FRESNEL:
                        values.Add(F(Real(water, "fresnel_offset", 0)));
                        values.Add(F(Real(water, "fresnel_scale", 0)));
                        break;
                    case EnvironmentRule.WATER_TEXTURE_DEFAULTS:
                        values.Add(IsDefaultTexture(water, "normal_map", DefaultEnvironments.WaterNormalMap) ? 1 : 0);
                        values.Add(IsDefaultTexture(water, "transparent_texture", DefaultEnvironments.BlankTexture) ? 1 : 0);
                        break;
                    case EnvironmentRule.WATER_NORMAL_SCALE:
                        values.Add(Vec(water, "normal_scale", Vector3.Zero));
                        break;
                    case EnvironmentRule.WATER_REFRACTION:
                        values.Add(F(Real(water, "scale_above", 0)));
                        values.Add(F(Real(water, "scale_below", 0)));
                        break;
                    case EnvironmentRule.WATER_WAVE_DIRECTION:
                    {
                        OSDArray one = water["wave1_direction"] as OSDArray, two = water["wave2_direction"] as OSDArray;
                        values.Add(one != null && one.Count >= 2 ? new Vector3(F(one[0].AsReal()), F(one[1].AsReal()), 0) : Vector3.Zero);
                        values.Add(two != null && two.Count >= 2 ? new Vector3(F(two[0].AsReal()), F(two[1].AsReal()), 0) : Vector3.Zero);
                        break;
                    }
                    case EnvironmentRule.ENVIRONMENT_DAYINFO:
                        values.Add(dayLength);
                        values.Add(dayOffset);
                        values.Add(F(position * dayLength));
                        break;
                    default:
                        badRule = rule;
                        values = new List<object>();
                        return false;
                }
            }
            return true;
        }
    }
}
