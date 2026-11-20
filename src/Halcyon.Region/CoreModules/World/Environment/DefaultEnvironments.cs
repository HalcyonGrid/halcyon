// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Security.Cryptography;
using System.Text;
using LibreMetaverse;
using LibreMetaverse.StructuredData;

namespace Halcyon.Region.CoreModules.World.LightShare
{
    /// <summary>
    /// Halcyon's own default environments (handoff brief 16 item 4): a clear daytime sky, a calm water and a day cycle of one 24-hour day, written from the documented structure of a
    /// settings asset (docs/environment.md) with values chosen here, not taken from a viewer or from Second Life. They are shipped as assets of type 56 in
    /// <c>bin/assets/EnvironmentAssetSet</c> and in the library, with the fixed ids below, which never change once shipped (a changed asset takes a new id, as the asset store never
    /// replaces one); a test generates the files from this code and fails when they differ. A region that has no environment of its own answers with the day cycle, and a new settings item
    /// a viewer asks the simulator to make (a null transaction id) is given the asset of its kind.
    /// </summary>
    public static class DefaultEnvironments
    {
        /// <summary>The namespace of the ids: they are version 5 UUIDs of a name inside it, so they are the same in every grid and every build.</summary>
        private static readonly Guid IdNamespace = new Guid("c1d6f7a0-3a52-5b0e-9d6c-4e0a1f2b7c93");

        public static readonly UUID SkyAssetId = AssetId("sky:clear-day:1");
        public static readonly UUID WaterAssetId = AssetId("water:calm:1");
        public static readonly UUID DayCycleAssetId = AssetId("daycycle:halcyon-day:1");

        /// <summary>The textures the defaults point at are shipped with Halcyon (the texture asset sets): the bloom, the cloud and the moon, and the viewers' water normal map and blank texture.</summary>
        public static readonly UUID BloomTexture = new UUID("3c59f7fe-9dc8-47f9-8aaf-a9dd1fbc3bef");
        public static readonly UUID CloudTexture = new UUID("dc4b9f0b-d008-45c6-96a4-01dd947ac621");
        public static readonly UUID MoonTexture = new UUID("ec4b9f0b-d008-45c6-96a4-01dd947ac621");
        public static readonly UUID WaterNormalMap = new UUID("822ded49-9a6c-f61c-cb89-6df54f42cdf4");
        public static readonly UUID BlankTexture = new UUID("5748decc-f629-461c-9a36-a35a221fe21f");

        /// <summary>The ids as a lookup by the sub type a settings item carries.</summary>
        public static UUID AssetIdOf(SettingsKind kind)
        {
            switch (kind)
            {
                case SettingsKind.Sky: return SkyAssetId;
                case SettingsKind.Water: return WaterAssetId;
                default: return DayCycleAssetId;
            }
        }

        /// <summary>True for the id of one of the three shipped defaults (library assets any agent may use).</summary>
        public static bool IsDefaultAsset(UUID id)
        {
            return id == SkyAssetId || id == WaterAssetId || id == DayCycleAssetId;
        }

        public static string AssetNameOf(SettingsKind kind)
        {
            switch (kind)
            {
                case SettingsKind.Sky: return "Halcyon Clear Day";
                case SettingsKind.Water: return "Halcyon Calm Water";
                default: return "Halcyon Day";
            }
        }

        /// <summary>The checked-in file name of the default of a kind, in <c>bin/assets/EnvironmentAssetSet</c>.</summary>
        public static string FileNameOf(SettingsKind kind)
        {
            switch (kind)
            {
                case SettingsKind.Sky: return "clear-day-sky.llsd";
                case SettingsKind.Water: return "calm-water.llsd";
                default: return "halcyon-day.llsd";
            }
        }

        /// <summary>The settings of the default of a kind.</summary>
        public static OSDMap SettingsOf(SettingsKind kind)
        {
            switch (kind)
            {
                case SettingsKind.Sky: return ClearDaySky();
                case SettingsKind.Water: return CalmWater();
                default: return DefaultDayCycle();
            }
        }

        /// <summary>The bytes of the asset of a kind, exactly as the asset set file holds them.</summary>
        public static byte[] AssetBytesOf(SettingsKind kind)
        {
            return SettingsAsset.ToAssetBytes(SettingsOf(kind));
        }

        private static UUID AssetId(string name)
        {
            byte[] ns = IdNamespace.ToByteArray();
            // RFC 4122 wants the namespace in network byte order, which .NET's Guid.ToByteArray is not.
            System.Array.Reverse(ns, 0, 4);
            System.Array.Reverse(ns, 4, 2);
            System.Array.Reverse(ns, 6, 2);
            byte[] nameBytes = Encoding.UTF8.GetBytes(name);
            byte[] input = new byte[ns.Length + nameBytes.Length];
            Buffer.BlockCopy(ns, 0, input, 0, ns.Length);
            Buffer.BlockCopy(nameBytes, 0, input, ns.Length, nameBytes.Length);

            byte[] hash = SHA1.HashData(input);
            byte[] bytes = new byte[16];
            Buffer.BlockCopy(hash, 0, bytes, 0, 16);
            bytes[6] = (byte)((bytes[6] & 0x0f) | 0x50);
            bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);

            return new UUID(string.Format("{0:x2}{1:x2}{2:x2}{3:x2}-{4:x2}{5:x2}-{6:x2}{7:x2}-{8:x2}{9:x2}-{10:x2}{11:x2}{12:x2}{13:x2}{14:x2}{15:x2}",
                bytes[0], bytes[1], bytes[2], bytes[3], bytes[4], bytes[5], bytes[6], bytes[7], bytes[8], bytes[9], bytes[10], bytes[11], bytes[12], bytes[13], bytes[14], bytes[15]));
        }

        #region Layers of the atmosphere

        // A standard atmosphere: air thins by e-fold every 8 km, haze every 1.2 km, and ozone absorbs in two linear bands. Physical constants, not an artist's choice.
        public static OSDArray RayleighLayers() { return new OSDArray { Layer(0, 1, -1.0 / 8000, 0, 0) }; }

        public static OSDArray MieLayers() { return new OSDArray { Layer(0, 1, -1.0 / 1200, 0, 0, 0.8) }; }

        public static OSDArray AbsorptionLayers()
        {
            return new OSDArray { Layer(25000, 0, 0, -1.0 / 25000, -2.0 / 3), Layer(0, 0, 0, -1.0 / 15000, 8.0 / 3) };
        }

        private static OSDMap Layer(double width, double expTerm, double expScale, double linear, double constant, double? anisotropy = null)
        {
            OSDMap layer = new OSDMap
            {
                ["width"] = OSD.FromReal(width),
                ["exp_term"] = OSD.FromReal(expTerm),
                ["exp_scale"] = OSD.FromReal(expScale),
                ["linear_term"] = OSD.FromReal(linear),
                ["constant_term"] = OSD.FromReal(constant),
            };
            if (anisotropy != null)
                layer["anisotropy"] = OSD.FromReal(anisotropy.Value);
            return layer;
        }

        #endregion

        #region Sun and moon

        /// <summary>
        /// The rotation that turns the x axis to the direction of a body at <paramref name="azimuth"/> (counter-clockwise from east) and <paramref name="altitude"/> above the horizon, in radians,
        /// as the viewers read <c>sun_rotation</c> and <c>moon_rotation</c> (the direction is the x axis rotated by it): the shortest arc, as a list of x, y, z, w.
        /// </summary>
        public static OSDArray Rotation(double azimuth, double altitude)
        {
            double dx = Math.Cos(azimuth) * Math.Cos(altitude);
            double dy = Math.Sin(azimuth) * Math.Cos(altitude);
            double dz = Math.Sin(altitude);

            // axis = x cross d = (0, -dz, dy); angle = acos(x dot d)
            double ax = 0, ay = -dz, az = dy;
            double axisLength = Math.Sqrt(ax * ax + ay * ay + az * az);
            double angle = Math.Acos(Math.Max(-1, Math.Min(1, dx)));
            if (axisLength < 1e-9)
            {
                // d is on the x axis: no turn, or half a turn about z.
                return dx > 0 ? Numbers(0, 0, 0, 1) : Numbers(0, 0, 1, 0);
            }

            double s = Math.Sin(angle / 2) / axisLength;
            return Numbers(ax * s, ay * s, az * s, Math.Cos(angle / 2));
        }

        private static OSDArray Numbers(params double[] v)
        {
            OSDArray a = new OSDArray();
            foreach (double d in v)
                a.Add(OSD.FromReal(Math.Round(d, 6)));
            return a;
        }

        #endregion

        #region Sky

        /// <summary>One sky of the day: where the sun and moon are, and the colours of the air at that hour.</summary>
        private sealed class Hour
        {
            public string Name;
            public double SunAltitude;
            public double[] Sunlight;
            public double[] Ambient;
            public double[] BlueHorizon;
            public double[] BlueDensity;
            public double HazeHorizon;
            public double HazeDensity;
            public double[] CloudColor;
            public double Stars;
            public double MoonBrightness;
        }

        // The sun climbs from the east, crosses the sky a little to the south of overhead and sets in the west; the moon is opposite.
        private const double Azimuth = 0.35;

        private static readonly Hour Sunrise = new Hour
        {
            Name = "Halcyon Sunrise", SunAltitude = 0.09,
            Sunlight = new[] { 1.45, 0.95, 0.60, 0.0 }, Ambient = new[] { 0.55, 0.45, 0.45, 1.0 }, BlueHorizon = new[] { 0.70, 0.52, 0.45 }, BlueDensity = new[] { 0.30, 0.38, 0.62 },
            HazeHorizon = 0.30, HazeDensity = 0.8, CloudColor = new[] { 0.62, 0.50, 0.46, 0.0 }, Stars = 20, MoonBrightness = 0.2,
        };

        private static readonly Hour Noon = new Hour
        {
            Name = "Halcyon Clear Day", SunAltitude = 1.25,
            Sunlight = new[] { 0.95, 0.94, 0.90, 0.0 }, Ambient = new[] { 0.82, 0.88, 1.0, 1.0 }, BlueHorizon = new[] { 0.42, 0.56, 0.82 }, BlueDensity = new[] { 0.22, 0.42, 0.76 },
            HazeHorizon = 0.20, HazeDensity = 0.7, CloudColor = new[] { 0.78, 0.78, 0.80, 0.0 }, Stars = 0, MoonBrightness = 0.0,
        };

        private static readonly Hour Sunset = new Hour
        {
            Name = "Halcyon Sunset", SunAltitude = Math.PI - 0.09,
            Sunlight = new[] { 1.40, 0.80, 0.45, 0.0 }, Ambient = new[] { 0.50, 0.40, 0.45, 1.0 }, BlueHorizon = new[] { 0.72, 0.45, 0.38 }, BlueDensity = new[] { 0.28, 0.33, 0.58 },
            HazeHorizon = 0.32, HazeDensity = 0.8, CloudColor = new[] { 0.66, 0.46, 0.40, 0.0 }, Stars = 20, MoonBrightness = 0.2,
        };

        private static readonly Hour Midnight = new Hour
        {
            Name = "Halcyon Night", SunAltitude = 1.5 * Math.PI,
            Sunlight = new[] { 0.10, 0.12, 0.22, 0.0 }, Ambient = new[] { 0.08, 0.10, 0.20, 1.0 }, BlueHorizon = new[] { 0.05, 0.07, 0.16 }, BlueDensity = new[] { 0.03, 0.05, 0.12 },
            HazeHorizon = 0.10, HazeDensity = 0.4, CloudColor = new[] { 0.10, 0.11, 0.16, 0.0 }, Stars = 250, MoonBrightness = 0.8,
        };

        private static OSDMap SkyOf(Hour h)
        {
            OSDMap sky = new OSDMap
            {
                ["type"] = OSD.FromString("sky"),
                ["name"] = OSD.FromString(h.Name),
                ["bloom_id"] = OSD.FromUUID(BloomTexture),
                ["cloud_id"] = OSD.FromUUID(CloudTexture),
                ["moon_id"] = OSD.FromUUID(MoonTexture),
                ["sun_id"] = OSD.FromUUID(UUID.Zero),
                ["cloud_color"] = Numbers(h.CloudColor),
                ["cloud_pos_density1"] = Numbers(1.0, 0.5, 1.0, 0.0),
                ["cloud_pos_density2"] = Numbers(1.0, 0.5, 1.0, 0.0),
                ["cloud_scale"] = OSD.FromReal(0.4),
                ["cloud_scroll_rate"] = Numbers(0.25, 0.02),
                ["cloud_shadow"] = OSD.FromReal(0.25),
                ["cloud_variance"] = OSD.FromReal(0.0),
                ["gamma"] = OSD.FromReal(1.0),
                ["glow"] = Numbers(4.0, 0.002, -0.45, 1.0),
                ["max_y"] = OSD.FromReal(1500),
                ["sun_rotation"] = Rotation(Azimuth, h.SunAltitude),
                ["moon_rotation"] = Rotation(Azimuth, h.SunAltitude + Math.PI),
                ["moon_brightness"] = OSD.FromReal(h.MoonBrightness),
                ["star_brightness"] = OSD.FromReal(h.Stars),
                ["sunlight_color"] = Numbers(h.Sunlight),
                ["planet_radius"] = OSD.FromReal(6360),
                ["sky_bottom_radius"] = OSD.FromReal(6360),
                ["sky_top_radius"] = OSD.FromReal(6420),
                ["sun_arc_radians"] = OSD.FromReal(0.00045),
                ["moisture_level"] = OSD.FromReal(0),
                ["droplet_radius"] = OSD.FromReal(800),
                ["ice_level"] = OSD.FromReal(0),
                ["reflection_probe_ambiance"] = OSD.FromReal(0),
                ["rayleigh_config"] = RayleighLayers(),
                ["absorption_config"] = AbsorptionLayers(),
                ["mie_config"] = MieLayers(),
                ["legacy_haze"] = new OSDMap
                {
                    ["ambient"] = Numbers(h.Ambient[0], h.Ambient[1], h.Ambient[2]),
                    ["blue_density"] = Numbers(h.BlueDensity),
                    ["blue_horizon"] = Numbers(h.BlueHorizon),
                    ["density_multiplier"] = OSD.FromReal(0.0002),
                    ["distance_multiplier"] = OSD.FromReal(0.8),
                    ["haze_density"] = OSD.FromReal(h.HazeDensity),
                    ["haze_horizon"] = OSD.FromReal(h.HazeHorizon),
                },
            };
            return sky;
        }

        /// <summary>The default sky: the sun high in a clear sky, a little to the south of overhead.</summary>
        public static OSDMap ClearDaySky() { return SkyOf(Noon); }

        #endregion

        #region Water

        /// <summary>The default water: a calm, clear sea with small waves, turning blue-green with depth.</summary>
        public static OSDMap CalmWater()
        {
            return new OSDMap
            {
                ["type"] = OSD.FromString("water"),
                ["name"] = OSD.FromString("Halcyon Calm Water"),
                ["blur_multiplier"] = OSD.FromReal(0.04),
                ["water_fog_color"] = Numbers(0.03, 0.18, 0.28),
                ["water_fog_density"] = OSD.FromReal(2.0),
                ["underwater_fog_mod"] = OSD.FromReal(0.25),
                ["fresnel_offset"] = OSD.FromReal(0.5),
                ["fresnel_scale"] = OSD.FromReal(0.4),
                ["normal_map"] = OSD.FromUUID(WaterNormalMap),
                ["normal_scale"] = Numbers(2.0, 2.0, 2.0),
                ["scale_above"] = OSD.FromReal(0.03),
                ["scale_below"] = OSD.FromReal(0.2),
                ["transparent_texture"] = OSD.FromUUID(BlankTexture),
                ["wave1_direction"] = Numbers(1.05, -0.42),
                ["wave2_direction"] = Numbers(1.1, -1.16),
            };
        }

        #endregion

        #region Day cycle

        /// <summary>
        /// The default day cycle: one 24-hour day over its length (the day length and offset decide how long it is and where it starts): sunrise, noon, sunset and night as the four keyframes
        /// of the ground-level sky track at 0, 0.25, 0.5 and 0.75, and the calm water on the water track. The three higher sky tracks are empty: the viewers use the ground-level sky at every altitude.
        /// </summary>
        public static OSDMap DefaultDayCycle()
        {
            Hour[] hours = { Sunrise, Noon, Sunset, Midnight };
            OSDMap frames = new OSDMap();
            OSDArray skyTrack = new OSDArray();
            for (int i = 0; i < hours.Length; i++)
            {
                string frameName = "sky:" + hours[i].Name;
                frames[frameName] = SkyOf(hours[i]);
                skyTrack.Add(new OSDMap { ["key_keyframe"] = OSD.FromReal(i * 0.25), ["key_name"] = OSD.FromString(frameName) });
            }

            frames["water:Halcyon Calm Water"] = CalmWater();
            OSDArray waterTrack = new OSDArray { new OSDMap { ["key_keyframe"] = OSD.FromReal(0), ["key_name"] = OSD.FromString("water:Halcyon Calm Water") } };

            return new OSDMap
            {
                ["type"] = OSD.FromString("daycycle"),
                ["name"] = OSD.FromString("Halcyon Day"),
                ["tracks"] = new OSDArray { waterTrack, skyTrack, new OSDArray(), new OSDArray(), new OSDArray() },
                ["frames"] = frames,
            };
        }

        #endregion
    }
}
