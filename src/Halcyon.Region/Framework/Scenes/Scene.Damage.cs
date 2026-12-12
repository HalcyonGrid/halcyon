// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Globalization;
using System.Threading;
using LibreMetaverse;
using Halcyon.Region.CoreModules.Avatar.Combat;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>The region's damage state: its combat settings, the clock health and invulnerability are read by, and the module that applies damage (handoff brief 123 item B6, ADR scripting/0010).</summary>
    public partial class Scene
    {
        private RegionCombatSettings m_combatSettings = new RegionCombatSettings();

        /// <summary>The region's combat settings (<c>regioncombat</c>), never null. The object read is never changed afterwards: a change replaces it (<see cref="ChangeCombatSettings"/>).</summary>
        public RegionCombatSettings CombatSettings
        {
            get { return Volatile.Read(ref m_combatSettings); }
        }

        /// <summary>The module that applies damage in this region, or null in a scene that has not started it (damage then does nothing).</summary>
        public DamageModule Damage { get; internal set; }

        /// <summary>The clock (milliseconds) health regeneration, invulnerability, the health messages' rate and the crossing's grace are read from; tests set one.</summary>
        internal Func<long> DamageClock = () => Environment.TickCount64;

        /// <summary>Changes the combat settings: the change is made on a copy, stored, and then published whole. Returns false, and changes nothing, when the store failed.</summary>
        public bool ChangeCombatSettings(Action<RegionCombatSettings> change)
        {
            lock (m_combatLock)
            {
                RegionCombatSettings next = CombatSettings.Clone();
                change(next);
                try
                {
                    m_storageManager?.DataStore?.StoreRegionCombat(RegionInfo.RegionID, next);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[DAMAGE]: the combat settings of region {0} could not be stored ({1}): not changed", RegionInfo.RegionID, e.GetType().Name);
                    return false;
                }

                Volatile.Write(ref m_combatSettings, next);
                return true;
            }
        }

        private readonly object m_combatLock = new object();

        /// <summary>
        /// A damage prim made where damage is off carries no damage, for the life of the object (ADR scripting/0010 Amendment A3 and its review): when damage is off where the new object is, or where whoever made it is
        /// (<paramref name="makerPosition"/>: the rezzing object's root, or the avatar who rezzed, dropped or copied it), the object is barred from damage (<see cref="BarDamage"/>). So a weapon fired from a safe zone into
        /// damage land does not hurt, whatever its script calls afterwards. Where damage is on at both nothing changes. An attachment is not barred: it delivers no damage while it is worn, and dropping it asks again.
        /// </summary>
        internal void BarDamageWhereOff(SceneObjectGroup group, Vector3? makerPosition)
        {
            if (group == null || group.RootPart == null || group.IsAttachment)
                return;

            if (DamageRules.IsOnAt(this, group.RootPart.GetWorldPosition()) && (!makerPosition.HasValue || DamageRules.IsOnAt(this, makerPosition.Value)))
                return;

            BarDamage(group);
        }

        /// <summary>Bars damage from an object: the bit on its root, and the damage of every prim cleared (a read of <c>PRIM_DAMAGE</c> says 0, and an object taken back stores 0).</summary>
        internal static void BarDamage(SceneObjectGroup group)
        {
            group.RootPart.DamageBarred = true;
            group.ForEachPart(part => part.Damage = 0f);
        }

        /// <summary>Where whoever made a new object is: the root of the object that rezzed it, or the avatar who rezzed it from the viewer; null when neither is known.</summary>
        private Vector3? MakerPosition(IClientAPI remoteClient, UUID? rezzedByObjectPart)
        {
            if (rezzedByObjectPart.HasValue)
                return GetSceneObjectPart(rezzedByObjectPart.Value)?.ParentGroup?.RootPart?.GetWorldPosition();

            if (remoteClient != null)
                return GetScenePresence(remoteClient.AgentId)?.AbsolutePosition;

            return null;
        }

        /// <summary>
        /// What <c>llGetEnv</c> answers for a combat setting (ADR scripting/0010 point 13 and Amendments A5 to A7), as text: a switch is 1 or 0, a number is its shortest exact text with a decimal point (<c>0.0</c>,
        /// <c>0.25</c>, <c>30.0</c>), <c>death_action</c> is a whole number and a <c>hal_</c> bound that is not set is an empty string. False for a name that is not a combat setting.
        /// </summary>
        private bool TryGetCombatEnv(string name, out string value)
        {
            RegionCombatSettings s = CombatSettings;
            switch (name)
            {
                case "allow_damage_adjust": value = Switch(s.AllowDamageAdjust); return true;
                case "restrict_combat_log": value = Switch(s.RestrictCombatLog); return true;
                case "restore_health": value = Switch(s.RestoreHealth); return true;
                case "invulnerability_time": value = Number(s.InvulnerabilityTime); return true;
                case "damage_throttle": value = Number(s.DamageThrottle); return true;
                case "health_regen_rate": value = Number(s.HealthRegenRate); return true;
                case "death_action": value = s.DeathAction.ToString(CultureInfo.InvariantCulture); return true;
                case "damage_limit": value = Number(s.DamageLimit); return true;
                case "hal_damage_adjust_floor": value = s.DamageAdjustFloor.HasValue ? Number(s.DamageAdjustFloor.Value) : string.Empty; return true;
                case "hal_damage_adjust_ceiling": value = s.DamageAdjustCeiling.HasValue ? Number(s.DamageAdjustCeiling.Value) : string.Empty; return true;
                case "hal_heal_throttle": value = s.HealThrottle.HasValue ? Number(s.HealThrottle.Value) : string.Empty; return true;
                case "hal_impact_damage": value = Switch(s.ImpactDamage); return true;
                default: value = null; return false;
            }
        }

        private static string Switch(bool on)
        {
            return on ? "1" : "0";
        }

        private static string Number(double number)
        {
            string text = number.ToString("R", CultureInfo.InvariantCulture);
            return text.IndexOfAny(new[] { '.', 'E', 'e' }) < 0 ? text + ".0" : text;
        }

        /// <summary>Reads the region's row of <c>regioncombat</c> at start. No row, or a store that cannot be read, is the defaults with the whole-region switch off.</summary>
        private void LoadCombatSettings()
        {
            try
            {
                RegionCombatSettings stored = m_storageManager.DataStore.LoadRegionCombat(RegionInfo.RegionID);
                if (stored != null)
                    Volatile.Write(ref m_combatSettings, stored);
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[DAMAGE]: the combat settings of region {0} could not be read ({1}): the defaults apply, with damage on only where a parcel says so", RegionInfo.RegionID, e.GetType().Name);
            }
        }
    }
}
