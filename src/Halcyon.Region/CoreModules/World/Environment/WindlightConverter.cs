// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using LibreMetaverse;
using LibreMetaverse.StructuredData;

namespace Halcyon.Region.CoreModules.World.LightShare
{
    /// <summary>
    /// A region's legacy Windlight settings made into an EEP day cycle, once (handoff brief 16 item 4). The stored form is what a Windlight viewer posted to <c>EnvironmentSettings</c> and the
    /// legacy capability hands back: an LLSD array of <c>[ {regionID, messageID}, [[time, "sky name"], ...], { "sky name": {legacy sky}, ... }, {legacy water} ]</c>. The rules are the
    /// viewers' own translation (<c>LLSettingsSky::translateLegacySettings</c>, <c>LLSettingsWater::translateLegacySettings</c> and <c>LLSettingsVODay::buildFromLegacyMessage</c>, documented in
    /// docs/environment.md), written again here: each Windlight value is a one-element vector in the old format and a plain number in the new, a colour is three components, the cloud scroll
    /// rate is stored 10 higher and is zeroed where its enable flag is off, the star brightness (0 to 2) is multiplied by 250 (0 to 500), and the sun and moon directions come from the
    /// east and sun angles (the moon opposite the sun). What cannot be carried over (the legacy <c>preset_num</c>, <c>lightnorm</c> when the angles are present, a keyframe that names a sky the
    /// message does not hold) is dropped and reported in <see cref="WindlightResult.Notes"/>. Everything not in Windlight (the atmosphere, the textures of the sun, moon, cloud and bloom) takes
    /// the default sky's value.
    /// </summary>
    public static class WindlightConverter
    {
        /// <summary>A legacy row was written by a viewer before any check existed: a generous limit, then the same checks as any settings.</summary>
        public const int MaxLegacyBytes = 1024 * 1024;

        public static WindlightResult Convert(string legacyLlsd)
        {
            WindlightResult result = new WindlightResult();
            if (!LlsdGuard.TryParse(legacyLlsd, MaxLegacyBytes, out OSD parsed, out string error))
            {
                result.Error = "the legacy settings cannot be read: " + error;
                return result;
            }

            OSDArray message = parsed as OSDArray;
            if (message == null || message.Count < 4 || !(message[1] is OSDArray keyframes) || !(message[2] is OSDMap skies) || !(message[3] is OSDMap water))
            {
                result.Error = "the legacy settings are not a day cycle, its skies and a water";
                return result;
            }

            try
            {
                OSDMap frames = new OSDMap();
                foreach (KeyValuePair<string, OSD> sky in (IDictionary<string, OSD>)skies)
                {
                    if (!(sky.Value is OSDMap legacySky))
                    {
                        result.Notes.Add("the sky '" + Short(sky.Key) + "' is not a map and was dropped");
                        continue;
                    }
                    OSDMap eep = Sky(legacySky, "sky:" + sky.Key, result.Notes);
                    frames["sky:" + sky.Key] = eep;
                }

                OSDMap eepWater = Water(water, "water:Region Water");
                frames["water:Region Water"] = eepWater;

                OSDArray skyTrack = new OSDArray();
                foreach (OSD item in keyframes)
                {
                    OSDArray pair = item as OSDArray;
                    if (pair == null || pair.Count < 2 || !IsNumber(pair[0]))
                    {
                        result.Notes.Add("a keyframe of the day was not a time and a name and was dropped");
                        continue;
                    }
                    string name = "sky:" + pair[1].AsString();
                    if (!frames.ContainsKey(name))
                    {
                        result.Notes.Add("a keyframe names the sky '" + Short(pair[1].AsString()) + "', which the message does not hold: dropped");
                        continue;
                    }
                    skyTrack.Add(new OSDMap { ["key_keyframe"] = OSD.FromReal(Math.Min(1, Math.Max(0, pair[0].AsReal()))), ["key_name"] = OSD.FromString(name) });
                }

                if (skyTrack.Count == 0 && frames.Count > 1)
                {
                    // A day with no usable keyframe: the first sky alone, fixed.
                    string first = ((IDictionary<string, OSD>)frames).Keys.First(k => k.StartsWith("sky:", StringComparison.Ordinal));
                    skyTrack.Add(new OSDMap { ["key_keyframe"] = OSD.FromReal(0), ["key_name"] = OSD.FromString(first) });
                    result.Notes.Add("the day had no usable keyframe: the first sky is used all day");
                }

                OSDMap day = new OSDMap
                {
                    ["type"] = OSD.FromString("daycycle"),
                    ["name"] = OSD.FromString("Region (converted from Windlight)"),
                    ["tracks"] = new OSDArray
                    {
                        new OSDArray { new OSDMap { ["key_keyframe"] = OSD.FromReal(0), ["key_name"] = OSD.FromString("water:Region Water") } },
                        skyTrack,
                        new OSDArray(), new OSDArray(), new OSDArray(),
                    },
                    ["frames"] = frames,
                };

                SettingsCheck check = SettingsAsset.CheckParsed(day);
                if (!check.Ok)
                {
                    result.Error = "the converted day cycle is not valid: " + check.Error;
                    return result;
                }
                result.DayCycle = check.Settings;
            }
            catch (Exception e) when (e is InvalidOperationException || e is FormatException || e is InvalidCastException)
            {
                result.Error = "the legacy settings could not be converted";
            }
            return result;
        }

        private static string Short(string text)
        {
            return text == null ? string.Empty : (text.Length > 40 ? text.Substring(0, 40) : text);
        }

        private static bool IsNumber(OSD value) { return value.Type == OSDType.Real || value.Type == OSDType.Integer; }

        /// <summary>The first number of a legacy value: a one-element (or longer) vector in the old format, a plain number in some.</summary>
        private static double? First(OSDMap map, string key)
        {
            if (!map.TryGetValue(key, out OSD value))
                return null;
            if (value is OSDArray array)
                return array.Count > 0 && IsNumber(array[0]) ? array[0].AsReal() : (double?)null;
            return IsNumber(value) ? value.AsReal() : (double?)null;
        }

        private static OSDArray Components(OSDMap map, string key, int count)
        {
            if (!map.TryGetValue(key, out OSD value) || !(value is OSDArray array) || array.Count < count || !array.Take(count).All(IsNumber))
                return null;
            OSDArray result = new OSDArray();
            for (int i = 0; i < count; i++)
                result.Add(OSD.FromReal(array[i].AsReal()));
            return result;
        }

        private static void Set(OSDMap target, string key, OSD value)
        {
            if (value != null)
                target[key] = value;
        }

        private static OSD Real(double? value) { return value == null ? null : OSD.FromReal(value.Value); }

        /// <summary>One legacy sky over the default sky.</summary>
        private static OSDMap Sky(OSDMap legacy, string name, List<string> notes)
        {
            OSDMap sky = DefaultEnvironments.ClearDaySky();
            sky["name"] = OSD.FromString(name);

            // The haze of Windlight stays whole in legacy_haze, where the viewers read it.
            OSDMap haze = new OSDMap();
            Set(haze, "ambient", Components(legacy, "ambient", 3));
            Set(haze, "blue_density", Components(legacy, "blue_density", 3));
            Set(haze, "blue_horizon", Components(legacy, "blue_horizon", 3));
            Set(haze, "density_multiplier", Real(First(legacy, "density_multiplier")));
            Set(haze, "distance_multiplier", Real(First(legacy, "distance_multiplier")));
            Set(haze, "haze_density", Real(First(legacy, "haze_density")));
            Set(haze, "haze_horizon", Real(First(legacy, "haze_horizon")));
            if (haze.Count > 0)
                sky["legacy_haze"] = haze;

            Set(sky, "cloud_color", Components(legacy, "cloud_color", 3));
            Set(sky, "cloud_pos_density1", Components(legacy, "cloud_pos_density1", 3));
            Set(sky, "cloud_pos_density2", Components(legacy, "cloud_pos_density2", 3));
            Set(sky, "cloud_scale", Real(First(legacy, "cloud_scale")));
            Set(sky, "cloud_shadow", Real(First(legacy, "cloud_shadow")));
            Set(sky, "gamma", Real(First(legacy, "gamma")));
            Set(sky, "glow", Components(legacy, "glow", 3));
            Set(sky, "max_y", Real(First(legacy, "max_y")));
            Set(sky, "sunlight_color", Components(legacy, "sunlight_color", 4) ?? Components(legacy, "sunlight_color", 3));

            OSDArray scroll = Components(legacy, "cloud_scroll_rate", 2);
            if (scroll != null)
            {
                double x = scroll[0].AsReal() - 10, y = scroll[1].AsReal() - 10;
                if (legacy.TryGetValue("enable_cloud_scroll", out OSD enabled) && enabled is OSDArray flags && flags.Count >= 2)
                {
                    if (!flags[0].AsBoolean())
                        x = 0;
                    if (!flags[1].AsBoolean())
                        y = 0;
                }
                sky["cloud_scroll_rate"] = new OSDArray { OSD.FromReal(x), OSD.FromReal(y) };
            }

            double? stars = First(legacy, "star_brightness");
            if (stars != null)
                sky["star_brightness"] = OSD.FromReal(Math.Min(500, Math.Max(0, stars.Value * 250)));

            double? east = First(legacy, "east_angle");
            double? sunAngle = First(legacy, "sun_angle");
            double azimuth, altitude;
            if (east != null && sunAngle != null)
            {
                azimuth = -east.Value;
                altitude = sunAngle.Value;
                SetSunAndMoon(sky, azimuth, altitude);
            }
            else if (Components(legacy, "lightnorm", 3) is OSDArray lightnorm)
            {
                // Only a message with no angles: the direction the light shines from, as the viewers turn it back into angles.
                altitude = Math.Asin(Math.Max(-1, Math.Min(1, lightnorm[2].AsReal())));
                azimuth = Math.Atan2(lightnorm[1].AsReal(), lightnorm[0].AsReal());
                SetSunAndMoon(sky, azimuth, altitude);
                notes.Add("the sky '" + Short(name) + "' had no sun angles: its sun is taken from lightnorm");
            }
            else
            {
                notes.Add("the sky '" + Short(name) + "' had no sun position: the default is used");
            }

            return sky;
        }

        /// <summary>The moon was diametrically opposite the sun in Windlight.</summary>
        private static void SetSunAndMoon(OSDMap sky, double azimuth, double altitude)
        {
            sky["sun_rotation"] = DefaultEnvironments.Rotation(azimuth, altitude);
            sky["moon_rotation"] = DefaultEnvironments.Rotation(azimuth + Math.PI, -altitude);
        }

        /// <summary>The id a viewer has built in for its default water normal map; a legacy row's usual value.</summary>
        private static readonly UUID ViewerDefaultWaterNormalMap = new UUID("822ded49-9a6c-f61c-cb89-6df54f42cdf4");

        private static OSDMap Water(OSDMap legacy, string name)
        {
            OSDMap water = DefaultEnvironments.CalmWater();
            water["name"] = OSD.FromString(name);

            Set(water, "blur_multiplier", Real(First(legacy, "blurMultiplier")));
            Set(water, "water_fog_color", Components(legacy, "waterFogColor", 3));
            Set(water, "water_fog_density", Real(First(legacy, "waterFogDensity")));
            Set(water, "underwater_fog_mod", Real(First(legacy, "underWaterFogMod")));
            Set(water, "fresnel_offset", Real(First(legacy, "fresnelOffset")));
            Set(water, "fresnel_scale", Real(First(legacy, "fresnelScale")));
            Set(water, "normal_scale", Components(legacy, "normScale", 3));
            Set(water, "scale_above", Real(First(legacy, "scaleAbove")));
            Set(water, "scale_below", Real(First(legacy, "scaleBelow")));
            Set(water, "wave1_direction", Components(legacy, "wave1Dir", 2));
            Set(water, "wave2_direction", Components(legacy, "wave2Dir", 2));
            if (legacy.TryGetValue("normalMap", out OSD map) && (map.Type == OSDType.UUID || (map.Type == OSDType.String && UUID.TryParse(map.AsString(), out _))))
            {
                // A row nearly always names the id a viewer has built in for its default water. Halcyon serves nothing under it (handoff brief 100: a viewer's texture cache is shared by every grid), so that
                // exact id becomes Halcyon's own normal map, which the default water already holds; any other id is the region's own choice and is kept.
                UUID chosen = map.AsUUID();
                if (chosen != ViewerDefaultWaterNormalMap)
                    water["normal_map"] = OSD.FromUUID(chosen);
            }

            return water;
        }
    }

    /// <summary>The outcome of <see cref="WindlightConverter.Convert"/>: a checked day cycle, or an error that names nothing of the stored text.</summary>
    public sealed class WindlightResult
    {
        public OSDMap DayCycle;
        public string Error;
        public List<string> Notes = new List<string>();

        public bool Ok { get { return Error == null && DayCycle != null; } }
    }
}
