using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Region.CoreModules.World.LightShare;
using LibreMetaverse.StructuredData;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// The region environments of the map lab (brief 107, stage 2): a night, a fog, a dusk, and region 08's fog (the same as 05's). Each is a day cycle built on the shipped default day
    /// (<see cref="DefaultEnvironments"/>: its sky and water frames, changed in the numbers that matter), written into the archive as its <c>environment/</c> entry, which a load applies through the environment store's own
    /// entry point (<c>EnvironmentState.ApplyArchiveEntry</c> to <c>ApplyTrusted</c>), so what is stored is what a viewer-set environment looks like (<c>source</c> 1). Region 0b and region 07 have no entry: the default.
    /// <para>What an archive cannot carry is the layer scripts put on an environment (<c>ExportRegionEnvironment</c> writes the day without it and a load applies the day only): the red water fog of the dusk region is
    /// not here (<see cref="ScriptOverridesOfDusk"/> is null).</para>
    /// </summary>
    public static class LabEnvironments
    {
        /// <summary>The azimuth of the sun and moon in every frame (the default day's).</summary>
        private const double Azimuth = 0.35;

        /// <summary>The red water fog the dusk region is to have as a script override: not carried by an archive.</summary>
        public static readonly string ScriptOverridesOfDusk = null;

        /// <summary>The kind of environment of a lab region: night, fog, dusk or default.</summary>
        public static string KindOf(int number)
        {
            switch (number)
            {
                case 4: return "night";
                case 5:
                case 8: return "fog";
                case 6: return "dusk";
                default: return "default";
            }
        }

        /// <summary>The day cycle of region <paramref name="number"/>, or null where it has the default.</summary>
        public static OSDMap DayCycle(int number)
        {
            switch (KindOf(number))
            {
                case "night": return Night();
                case "fog": return Fog();
                case "dusk": return Dusk();
                default: return null;
            }
        }

        /// <summary>The archive entry (LLSD XML, <c>{ environment: { day_cycle } }</c>) of region <paramref name="number"/>, or null for the default.</summary>
        public static string EntryXml(int number)
        {
            OSDMap day = DayCycle(number);
            return day == null ? null : OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = new OSDMap { ["day_cycle"] = day } });
        }

        // ---- building ------------------------------------------------------------------------------------------

        private static OSDMap Copy(OSDMap map) { return (OSDMap)OSDParser.DeserializeLLSDNotation(OSDParser.SerializeLLSDNotation(map)); }

        private static OSDArray V(params double[] v) { OSDArray a = new OSDArray(); foreach (double d in v) a.Add(OSD.FromReal(d)); return a; }

        private static OSDArray Rotation(double azimuth, double altitudeDegrees) { return DefaultEnvironments.Rotation(azimuth, altitudeDegrees * Math.PI / 180.0); }

        private static OSDMap Sky(string name, double sunDegrees, double[] sunlight, double[] ambient, double[] blueHorizon, double[] blueDensity, double hazeHorizon, double hazeDensity, double stars, double moon)
        {
            OSDMap sky = Copy(DefaultEnvironments.ClearDaySky());
            sky["name"] = OSD.FromString(name);
            sky["sun_rotation"] = Rotation(Azimuth, sunDegrees);
            sky["moon_rotation"] = Rotation(Azimuth + Math.PI, -sunDegrees);
            sky["sunlight_color"] = V(sunlight);
            sky["star_brightness"] = OSD.FromReal(stars);
            sky["moon_brightness"] = OSD.FromReal(moon);
            OSDMap haze = (OSDMap)sky["legacy_haze"];
            haze["ambient"] = V(ambient);
            haze["blue_horizon"] = V(blueHorizon);
            haze["blue_density"] = V(blueDensity);
            haze["haze_horizon"] = OSD.FromReal(hazeHorizon);
            haze["haze_density"] = OSD.FromReal(hazeDensity);
            return sky;
        }

        private static OSDMap Cycle(string name, IReadOnlyList<(double Key, OSDMap Sky)> skies, OSDMap water)
        {
            OSDMap frames = new OSDMap();
            OSDArray track = new OSDArray();
            foreach ((double key, OSDMap sky) in skies)
            {
                string frame = "sky:" + sky["name"].AsString();
                frames[frame] = sky;
                track.Add(new OSDMap { ["key_keyframe"] = OSD.FromReal(key), ["key_name"] = OSD.FromString(frame) });
            }
            string waterFrame = "water:" + water["name"].AsString();
            frames[waterFrame] = water;
            OSDArray waterTrack = new OSDArray { new OSDMap { ["key_keyframe"] = OSD.FromReal(0), ["key_name"] = OSD.FromString(waterFrame) } };
            return new OSDMap
            {
                ["type"] = OSD.FromString("daycycle"),
                ["name"] = OSD.FromString(name),
                ["tracks"] = new OSDArray { waterTrack, track, new OSDArray(), new OSDArray(), new OSDArray() },
                ["frames"] = frames,
            };
        }

        /// <summary>Night: the sun is below the horizon in every keyframe (from 10 to 60 degrees under), the moon is above it, the ambient is dark and the stars are out.</summary>
        private static OSDMap Night()
        {
            (double Key, double Sun, double Dark)[] frames = { (0.0, -10, 1.0), (0.25, -35, 0.7), (0.5, -60, 0.5), (0.75, -30, 0.8) };
            List<(double, OSDMap)> skies = new List<(double, OSDMap)>();
            int n = 0;
            foreach ((double key, double sun, double dark) in frames)
                skies.Add((key, Sky("Lab Night " + (++n), sun, new[] { 0.10 * dark, 0.12 * dark, 0.24 * dark, 0.0 }, new[] { 0.08 * dark, 0.10 * dark, 0.22 * dark }, new[] { 0.05, 0.07, 0.16 }, new[] { 0.03, 0.05, 0.12 }, 0.10, 0.4, 500, 0.8)));
            return Cycle("Lab Night", skies, Copy(DefaultEnvironments.CalmWater()));
        }

        /// <summary>Fog: a daytime sun, dense haze (4, the most the store takes, against the default's 0.7) and a murky green water fog.</summary>
        private static OSDMap Fog()
        {
            OSDMap sky = Sky("Lab Fog", 55, new[] { 0.95, 0.94, 0.90, 0.0 }, new[] { 0.70, 0.72, 0.70 }, new[] { 0.55, 0.57, 0.55 }, new[] { 0.40, 0.42, 0.40 }, 1.0, 4.0, 0, 0);
            ((OSDMap)sky["legacy_haze"])["density_multiplier"] = OSD.FromReal(0.002);
            OSDMap water = Copy(DefaultEnvironments.CalmWater());
            water["name"] = OSD.FromString("Lab Murky Water");
            water["water_fog_color"] = V(0.15, 0.35, 0.10);
            water["water_fog_density"] = OSD.FromReal(40);
            return Cycle("Lab Fog", new List<(double, OSDMap)> { (0.0, sky) }, water);
        }

        /// <summary>Dusk: six keyframes whose highest sun is at 0.62 of the day and 12 degrees up, orange light, the sun under the horizon at the ends.</summary>
        private static OSDMap Dusk()
        {
            (double Key, double Sun)[] frames = { (0.0, -20), (0.25, -8), (0.45, 5), (0.62, 12), (0.8, 2), (0.92, -15) };
            List<(double, OSDMap)> skies = new List<(double, OSDMap)>();
            int n = 0;
            foreach ((double key, double sun) in frames)
            {
                double glow = Math.Max(0.0, Math.Min(1.0, (sun + 20) / 32.0));
                skies.Add((key, Sky("Lab Dusk " + (++n), sun, new[] { 0.30 + 1.1 * glow, 0.20 + 0.6 * glow, 0.15 + 0.3 * glow, 0.0 }, new[] { 0.25 + 0.3 * glow, 0.20 + 0.2 * glow, 0.25 + 0.2 * glow },
                    new[] { 0.30 + 0.4 * glow, 0.22 + 0.25 * glow, 0.20 + 0.2 * glow }, new[] { 0.12 + 0.16 * glow, 0.14 + 0.2 * glow, 0.25 + 0.3 * glow }, 0.3, 0.8, sun < 0 ? 100 : 0, sun < 0 ? 0.3 : 0.1)));
            }
            return Cycle("Lab Dusk", skies, Copy(DefaultEnvironments.CalmWater()));
        }

        /// <summary>The default day with a murky green water fog: the environment of the stripe parcel.</summary>
        public static OSDMap MurkyStripe()
        {
            OSDMap day = Copy(DefaultEnvironments.DefaultDayCycle());
            day["name"] = OSD.FromString("Lab Murky Stripe");
            OSDMap water = WaterOf(day);
            water["water_fog_color"] = V(0.20, 0.30, 0.05);
            water["water_fog_density"] = OSD.FromReal(60);
            return day;
        }

        /// <summary>A small environment of its own for one parcel of the strip: one sky keyframe, the sun at a height that depends on <paramref name="index"/>, and the calm water.</summary>
        public static OSDMap Tiny(int index)
        {
            double sun = -10 + (index % 90);
            OSDMap sky = Sky("Lab Tiny Sky " + index, sun, new[] { 0.9, 0.8 - 0.002 * index, 0.6, 0.0 }, new[] { 0.4, 0.45, 0.5 }, new[] { 0.3, 0.4, 0.6 }, new[] { 0.2, 0.3, 0.5 }, 0.2, 0.7, 0, 0);
            OSDMap water = Copy(DefaultEnvironments.CalmWater());
            return Cycle("Lab Tiny " + index, new List<(double, OSDMap)> { (0.0, sky) }, water);
        }

        /// <summary>An environment as the archive's environment entry (and a parcel's in a land file) holds it: LLSD XML.</summary>
        public static string Xml(OSDMap day)
        {
            return OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = new OSDMap { ["day_cycle"] = day } });
        }

        // ---- reading ---------------------------------------------------------------------------------------------

        /// <summary>The sky frames of a day cycle's ground-level track, in keyframe order, with their keyframe positions (0 to 1).</summary>
        public static List<(double Key, OSDMap Sky)> SkyKeyframes(OSDMap day)
        {
            OSDMap frames = (OSDMap)day["frames"];
            return ((OSDArray)((OSDArray)day["tracks"])[1]).Cast<OSDMap>().Select(k => (k["key_keyframe"].AsReal(), (OSDMap)frames[k["key_name"].AsString()])).OrderBy(k => k.Item1).ToList();
        }

        /// <summary>The water frame of a day cycle's water track.</summary>
        public static OSDMap WaterOf(OSDMap day)
        {
            OSDMap frames = (OSDMap)day["frames"];
            return (OSDMap)frames[((OSDMap)((OSDArray)((OSDArray)day["tracks"])[0])[0])["key_name"].AsString()];
        }

        // The height of the direction a rotation turns the x axis to: z' = 2 (x z - w y), as DefaultEnvironments.Rotation builds it.
        private static double Degrees(OSD rotation)
        {
            OSDArray q = (OSDArray)rotation;
            double x = q[0].AsReal(), y = q[1].AsReal(), z = q[2].AsReal(), w = q[3].AsReal();
            return Math.Asin(Math.Max(-1.0, Math.Min(1.0, 2.0 * (x * z - w * y)))) * 180.0 / Math.PI;
        }

        /// <summary>How far the sun is above (or, negative, below) the horizon in a sky, in degrees.</summary>
        public static double SunAltitudeDegrees(OSD sunRotation) { return Degrees(sunRotation); }

        /// <summary>How far the moon is above the horizon in a sky, in degrees.</summary>
        public static double MoonAltitudeDegrees(OSD moonRotation) { return Degrees(moonRotation); }

        /// <summary>A summary of a region's environment for the manifest: facts about the day cycle.</summary>
        public static Dictionary<string, object> Summary(int number)
        {
            OSDMap day = DayCycle(number);
            Dictionary<string, object> summary = new Dictionary<string, object> { ["kind"] = KindOf(number) };
            if (day == null)
            {
                summary["entry"] = "none: the default environment";
                return summary;
            }

            List<(double Key, OSDMap Sky)> skies = SkyKeyframes(day);
            (double key, OSDMap sky) highest = skies.OrderByDescending(s => SunAltitudeDegrees(s.Sky["sun_rotation"])).First();
            OSDMap water = WaterOf(day);
            summary["entry"] = "the archive's environment entry, applied through the environment store (source 1)";
            summary["dayCycle"] = day["name"].AsString();
            summary["skyKeyframes"] = skies.Count;
            summary["keyframes"] = skies.Select(s => Math.Round(s.Key, 3)).ToArray();
            summary["highestSunKeyframe"] = Math.Round(highest.key, 3);
            summary["highestSunAltitudeDegrees"] = Math.Round(SunAltitudeDegrees(highest.sky["sun_rotation"]), 1);
            summary["lowestSunAltitudeDegrees"] = Math.Round(skies.Min(s => SunAltitudeDegrees(s.Sky["sun_rotation"])), 1);
            summary["hazeDensityMax"] = Math.Round(skies.Max(s => ((OSDMap)s.Sky["legacy_haze"])["haze_density"].AsReal()), 3);
            summary["waterFogColor"] = ((OSDArray)water["water_fog_color"]).Select(c => Math.Round(c.AsReal(), 3)).ToArray();
            summary["waterFogDensity"] = Math.Round(water["water_fog_density"].AsReal(), 3);
            return summary;
        }
    }
}
