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

        public float llGetRegionTimeOfDay()
        {
            List<object> day = ReadEnvironmentRule(true, EnvironmentRule.ENVIRONMENT_DAYINFO);
            return day != null && day.Count > 2 && day[2] is float seconds ? seconds : 0f;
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
            double now = (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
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
