// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;
using LSL_Rotation = LibreMetaverse.Quaternion;
using LSL_Vector = LibreMetaverse.Vector3;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The day cycle functions of the LSL gap check (docs/lsl-coverage.md): the length, offset and time of day of the region and of the parcel the script is over, and the sun's and the moon's rotation
    /// there. Each is one read of what <c>llGetEnvironment</c> reads (<see cref="IExtEnvironment.ReadEnvironment"/>: <c>ENVIRONMENT_DAYINFO</c>, <c>SKY_SUN</c> and <c>SKY_MOON</c>), so a script and
    /// a viewer see one day. Read-only; any script may call them. With no extended environment module, or over no parcel, a parcel's answer is 0 or the zero rotation and nothing is said.
    /// </summary>
    public partial class LSLSystemAPI
    {
        public int llGetDayLength()
        {
            return DayInfo(false, 0, 0);
        }

        public int llGetDayOffset()
        {
            return DayInfo(false, 1, 0);
        }

        public int llGetRegionDayLength()
        {
            return DayInfo(true, 0, 0);
        }

        public int llGetRegionDayOffset()
        {
            return DayInfo(true, 1, 0);
        }

        /// <summary>
        /// The seconds since the region's environmental midnight or the region's uptime, whichever is smaller; the uptime when the region's sun is fixed (Documented: the viewer's keyword file; the
        /// wiki's page for it was not read, and the check request asks). The fixed-sun marker is the one the region has, <c>RegionSettings.FixedSun</c> (what the sun module and the estate tools use):
        /// the environment itself marks nothing, so a day cycle of one keyframe is not taken for a fixed sun (Halcyon's reading).
        /// </summary>
        public float llGetRegionTimeOfDay()
        {
            List<object> day = ReadEnvironmentRule(true, EnvironmentRule.ENVIRONMENT_DAYINFO);
            if (day == null || day.Count <= 2 || !(day[2] is float seconds))
                return 0f;

            float uptime = (float)Math.Max(0.0, EpochSeconds() - World.RegionStartTime);
            return World.RegionInfo.RegionSettings.FixedSun ? uptime : Math.Min(seconds, uptime);
        }

        public LSL_Rotation llGetSunRotation()
        {
            return SkyRotation(false, EnvironmentRule.SKY_SUN);
        }

        public LSL_Rotation llGetRegionSunRotation()
        {
            return SkyRotation(true, EnvironmentRule.SKY_SUN);
        }

        public LSL_Rotation llGetMoonRotation()
        {
            return SkyRotation(false, EnvironmentRule.SKY_MOON);
        }

        public LSL_Rotation llGetRegionMoonRotation()
        {
            return SkyRotation(true, EnvironmentRule.SKY_MOON);
        }

        /// <summary>
        /// The direction of the sun at the script's position (the parcel's day; the region's when the parcel has none): the forward (+X) axis of <see cref="llGetSunRotation"/> (Measured on the
        /// Second Life beta grid, 63-lsl-gap case sundirection). It used to be the vector the estate tools last set on the region (<c>RegionSettings.SunVector</c>), which the day cycle never moves.
        /// </summary>
        public LSL_Vector llGetSunDirection()
        {
            return ForwardOf(SkyRotation(false, EnvironmentRule.SKY_SUN));
        }

        public LSL_Vector llGetRegionSunDirection()
        {
            return ForwardOf(SkyRotation(true, EnvironmentRule.SKY_SUN));
        }

        /// <summary>The direction of the moon: the forward axis of <see cref="llGetMoonRotation"/> (the moon's is opposite the sun's in the default day: case moon-rot-axes).</summary>
        public LSL_Vector llGetMoonDirection()
        {
            return ForwardOf(SkyRotation(false, EnvironmentRule.SKY_MOON));
        }

        public LSL_Vector llGetRegionMoonDirection()
        {
            return ForwardOf(SkyRotation(true, EnvironmentRule.SKY_MOON));
        }

        /// <summary>The forward (+X) axis of a rotation: a vector of length 1.</summary>
        internal static LSL_Vector ForwardOf(LSL_Rotation rotation)
        {
            return LSL_Vector.UnitX * rotation;
        }

        /// <summary>Now, in seconds since the epoch, by the API's clock (<see cref="UtcNow"/>, which a test sets).</summary>
        private double EpochSeconds()
        {
            return (UtcNow() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        private int DayInfo(bool region, int index, int none)
        {
            List<object> day = ReadEnvironmentRule(region, EnvironmentRule.ENVIRONMENT_DAYINFO);
            return day != null && day.Count > index && day[index] is int value ? value : none;
        }

        private LSL_Rotation SkyRotation(bool region, int rule)
        {
            List<object> sky = ReadEnvironmentRule(region, rule);
            return sky != null && sky.Count > 0 && sky[0] is LSL_Rotation rotation ? rotation : LSL_Rotation.Identity;
        }

        /// <summary>
        /// One rule of the environment now, at the script's position (the parcel under it, and its height for the sky's track) or for the region; null when there is no environment module, no parcel
        /// under the script or the region side failed (its exception type only is logged).
        /// </summary>
        private List<object> ReadEnvironmentRule(bool region, int rule)
        {
            IExtEnvironment environment = World.RequestModuleInterface<IExtEnvironment>();
            if (environment == null)
                return null;

            LSL_Vector position = m_host.AbsolutePosition;
            LSL_Vector at = region ? new LSL_Vector(-1f, -1f, position.Z) : position;
            double now = EpochSeconds();
            try
            {
                EnvironmentReadStatus status = environment.ReadEnvironment(at, new[] { rule }, now, out List<object> values, out int bad);
                return status == EnvironmentReadStatus.Ok ? values : null;
            }
            catch (Exception e)
            {
                m_log.DebugFormat("[LSL]: an environment read failed on the region side ({0})", e.GetType().Name);
                return null;
            }
        }
    }
}
