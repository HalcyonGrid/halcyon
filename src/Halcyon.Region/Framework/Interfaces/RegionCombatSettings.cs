// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

namespace Halcyon.Region.Framework.Interfaces
{
    /// <summary>
    /// A region's combat settings as the region database holds them (the row of <c>regioncombat</c>, database region upgrade 8, handoff brief 123 item B6, ADR scripting/0010 points 2 and 13 and
    /// Amendments A5 to A7): the "entirely damage-enabled" switch the estate window's "Allow Damage" checkbox sets, Second Life's eight settings and the four <c>hal_</c> settings of Halcyon's own. A region with no
    /// row has every value at its default (<see cref="RegionCombatSettings()"/>), and the switch is off. The region's own copy is replaced whole when a setting changes, so a reader on another thread sees one
    /// consistent state; nothing writes a copy it has handed out.
    /// </summary>
    public sealed class RegionCombatSettings
    {
        /// <summary>Second Life's default regeneration, one point every six seconds.</summary>
        public const double DefaultHealthRegenRate = 1.0 / 6.0;

        /// <summary>The region is entirely damage-enabled (<c>REGION_FLAG_ALLOW_DAMAGE</c>, what the viewer is told, what the estate window's "Allow Damage" shows). Off by default.</summary>
        public bool EntireRegionDamage;

        /// <summary><c>allow_damage_adjust</c>: scripts may adjust damage (<c>on_damage</c> runs).</summary>
        public bool AllowDamageAdjust = true;

        /// <summary><c>restrict_combat_log</c>: scripts may not write to the combat log.</summary>
        public bool RestrictCombatLog;

        /// <summary><c>restore_health</c>: health goes back to 100 on death.</summary>
        public bool RestoreHealth = true;

        /// <summary><c>invulnerability_time</c>: seconds after a death in which the avatar can neither deal nor receive damage (0 to 60).</summary>
        public double InvulnerabilityTime;

        /// <summary><c>damage_throttle</c>: the most damage one source may do to one target in one second; 0 is none.</summary>
        public double DamageThrottle;

        /// <summary><c>health_regen_rate</c>: points a second (0 to 100); 0 is never.</summary>
        public double HealthRegenRate = DefaultHealthRegenRate;

        /// <summary><c>death_action</c>: 0 teleport home, 1 the parcel's landing point, 2 the region's telehub, 3 nothing.</summary>
        public int DeathAction;

        /// <summary><c>damage_limit</c>: the most damage one event may do; 0 is no limit.</summary>
        public double DamageLimit;

        /// <summary><c>hal_damage_adjust_floor</c> (A5): the least a script's <c>llAdjustDamage</c> may set; null is unset.</summary>
        public double? DamageAdjustFloor;

        /// <summary><c>hal_damage_adjust_ceiling</c> (A5): the most a script's <c>llAdjustDamage</c> may set; null is unset.</summary>
        public double? DamageAdjustCeiling;

        /// <summary><c>hal_heal_throttle</c> (A6): the most healing one target may take in one second, from all sources together; null is unset (not bounded).</summary>
        public double? HealThrottle;

        /// <summary><c>hal_impact_damage</c> (A7): the region's own impact damage (a prim that hits an avatar) is on. On by default.</summary>
        public bool ImpactDamage = true;

        public RegionCombatSettings Clone()
        {
            return (RegionCombatSettings)MemberwiseClone();
        }
    }
}
