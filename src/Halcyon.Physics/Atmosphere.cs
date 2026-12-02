using System;

namespace Halcyon.Physics
{
    /// <summary>
    /// The air's density by height (ADR physics/0007 item 1): the International Standard Atmosphere (ISO 2533:1975; U.S. Standard Atmosphere, 1976), from sea level (the region's water height) with a
    /// lapse rate of 6.5 K a kilometre to 11 km and isothermal above. The differences between geometric and geopotential height are ignored.
    /// </summary>
    internal static class Atmosphere
    {
        /// <summary>The density at sea level, kg/m^3 (288.15 K, 101 325 Pa).</summary>
        public const float SeaLevelDensity = 1.225f;

        /// <summary>The top of the troposphere, m.</summary>
        public const float TropopauseHeight = 11000f;

        /// <summary>The density at 11 km, kg/m^3.</summary>
        public const float TropopauseDensity = 0.3639f;

        /// <summary>
        /// The density of the air <paramref name="height"/> metres above sea level, kg/m^3: 1.225 (1 - 2.2558e-5 h)^4.2559 to 11 km (0.81 at 4096 m, 0.51 at 8192 m), then 0.3639 exp(-(h - 11000) / 6341.6).
        /// A height below sea level (a body under the sea, which the sea's own buoyancy and drag treat) is taken as sea level.
        /// </summary>
        public static float AirDensity(float height)
        {
            if (!(height > 0f)) return SeaLevelDensity;

            if (height <= TropopauseHeight)
                return (float)(SeaLevelDensity * Math.Pow(1.0 - 2.2558e-5 * height, 4.2559));

            return (float)(TropopauseDensity * Math.Exp(-(height - TropopauseHeight) / 6341.6));
        }
    }
}
