// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.Combat
{
    /// <summary>Where damage is on, who a ban protects, the impact rule, and the constants of the damage system (handoff brief 123 item B6, ADR scripting/0010 points 2, 7, 8, 15 and Amendments A4 and A7).</summary>
    public static class DamageRules
    {
        /// <summary>An avatar's health runs from 0 to this.</summary>
        public const float MaxHealth = 100f;

        /// <summary>A batch waits this long for the target's own scripts (stage 3).</summary>
        public const int SettleMilliseconds = 250;

        /// <summary><c>llDamage</c>: calls allowed at once for each calling object and recipient (stage 3).</summary>
        public const int ThrottleBurst = 20;

        /// <summary><c>llDamage</c>: calls refilled each second (stage 3).</summary>
        public const int ThrottlePerSecond = 10;

        /// <summary>Events in one batch, and events waiting for one target (stage 3).</summary>
        public const int BatchSize = 64, MaxWaiting = 256;

        /// <summary>The most events of one source that wait for one target's open batch: a fair share of <see cref="MaxWaiting"/>, so that one source cannot fill the queue (review of the damage build, H2).</summary>
        public const int MaxWaitingPerSource = 32;

        /// <summary>After a death whose action sends the avatar away (home, a landing point, the telehub) the avatar takes no damage for this long, or until the action is over: it cannot die again before it is gone (review of the damage build, L6).</summary>
        public const int DeathActionGraceMilliseconds = 5000;

        /// <summary>The channel the combat log is said on (<c>COMBAT_CHANNEL</c>).</summary>
        public const int CombatChannel = 2147483646;

        /// <summary>The speaker's key of the combat log (<c>COMBAT_LOG_ID</c>): nobody else may speak with it on <see cref="CombatChannel"/>.</summary>
        public static readonly UUID CombatLogId = new UUID("45e0fcfa-2268-4490-a51c-3e51bdfe80d1");

        /// <summary>A combat log message is at most this many bytes (Second Life's limit of a listen's text).</summary>
        public const int CombatLogMaxBytes = 1023;

        /// <summary>The combat log is said at most once in this many milliseconds for a region (four times a second); a death is said at once.</summary>
        public const int CombatLogIntervalMilliseconds = 250;

        /// <summary>The most log lines waiting to be said; more are dropped and counted (<see cref="DamageDropReason.LogFull"/>).</summary>
        public const int CombatLogMaxPending = 256;

        /// <summary>The viewer is told of a change of health at most this often for one avatar: four times a second.</summary>
        public const int HealthMessageIntervalMilliseconds = 250;

        /// <summary>Impact damage never comes in the first second after an avatar arrived by a crossing (A7).</summary>
        public const int CrossingGraceMilliseconds = 1000;

        /// <summary>The momentum (kg m/s) that kills a full-health avatar by impact: today's rule, unchanged (ADR scripting/0010 point 15).</summary>
        public const float KillForce = 3000f;

        /// <summary>
        /// Whether an avatar is damageable (ADR scripting/0010 point 12): a root avatar that damage can reach (not provisional, held, in transit or in the grace after a death's action) and that is not invulnerable, where damage is on, and not seated on a seat that gives no damage. (A ban that protects it depends on the source's owner, which a sensor has not got, and is not asked.) The detected type's
        /// <c>DAMAGEABLE</c> bit and the sensor's narrowing ask this.
        /// </summary>
        public static bool IsDamageable(Scene scene, ScenePresence avatar)
        {
            if (avatar == null || avatar.IsChildAgent || !avatar.CanBeDamaged || avatar.IsInvulnerable || !IsOnAt(scene, avatar.AbsolutePosition))
                return false;

            SceneObjectPart seat = avatar.GetSitTargetPart();
            return seat == null || !seat.SitNoDamage;
        }

        /// <summary>Whether an object is damageable (ADR scripting/0010 point 12): damage is on at its root and one of its scripts handles <c>on_damage</c> or <c>final_damage</c> in its current state.</summary>
        public static bool IsDamageable(Scene scene, SceneObjectGroup group)
        {
            if (group == null || group.IsDeleted || group.RootPart == null)
                return false;

            return (group.GroupScriptEvents & (ScriptEvents.on_damage | ScriptEvents.final_damage)) != 0 && IsOnAt(scene, group.RootPart.GetWorldPosition());
        }

        /// <summary>The viewer's most damage by impact that counts for nothing: under one point.</summary>
        public const float ImpactFloor = 1f;

        /// <summary>
        /// Whether damage is on at a position of the region (ADR scripting/0010 point 2 and Amendment A3): the region's old setting (<c>RegionSettings.AllowDamage</c>) is on, and either the region's own switch
        /// (what the estate window's "Allow Damage" sets) or the damage flag of the parcel at the position is on. Height plays no part: a parcel's flag applies at every height. A position with no parcel (outside the
        /// region, or a region with no land yet) is decided by the switch alone.
        /// </summary>
        public static bool IsOnAt(Scene scene, Vector3 position)
        {
            if (!scene.RegionInfo.RegionSettings.AllowDamage)
                return false;

            if (scene.CombatSettings.EntireRegionDamage)
                return true;

            ILandObject parcel = ParcelAt(scene, position);
            return parcel != null && (parcel.landData.Flags & (uint)ParcelFlags.AllowDamage) != 0;
        }

        /// <summary>
        /// Whether a ban stops damage to <paramref name="targetAvatar"/> (zero for an object) at <paramref name="targetPosition"/> from a source owned by <paramref name="sourceOwner"/> (zero for none), both ways
        /// (ADR scripting/0010 Amendment A4, a deliberate difference from Second Life): the target is banned from the parcel at its position (it takes no damage there), or the source's owner is banned from that parcel
        /// (what it does there is not delivered). A bot is banned where its owner is, as it is let onto land as its owner is. One function, so that every source of damage asks the same thing.
        /// </summary>
        public static bool BansStopDamage(Scene scene, UUID targetAvatar, Vector3 targetPosition, UUID sourceOwner)
        {
            ILandObject parcel = ParcelAt(scene, targetPosition);
            if (parcel == null)
                return false;

            return (targetAvatar != UUID.Zero && IsBanned(scene, parcel, targetAvatar))
                || (sourceOwner != UUID.Zero && IsBanned(scene, parcel, sourceOwner));
        }

        /// <summary>
        /// Whether an invulnerable avatar owns the source of a damage event (ADR scripting/0010 point 6: an invulnerable avatar neither receives damage nor deals it, and damage whose source it owns is dropped). An owner
        /// that is not in this region, or that is not a root avatar here, is not invulnerable here: invulnerability belongs to the region that holds the avatar.
        /// </summary>
        public static bool OwnerIsInvulnerable(Scene scene, UUID owner)
        {
            if (owner == UUID.Zero)
                return false;

            ScenePresence presence = scene.GetScenePresence(owner);
            return presence != null && !presence.IsChildAgent && presence.IsInvulnerable;
        }

        private static bool IsBanned(Scene scene, ILandObject parcel, UUID avatar)
        {
            if (parcel.isBannedFromLand(avatar))
                return true;

            ScenePresence presence = scene.GetScenePresence(avatar);
            return presence != null && presence.IsBot && presence.OwnerID != UUID.Zero && parcel.isBannedFromLand(presence.OwnerID);
        }

        /// <summary>The parcel at a position, with one just outside the region taken as the nearest one; null when there is none.</summary>
        private static ILandObject ParcelAt(Scene scene, Vector3 position)
        {
            ILandChannel channel = scene.LandChannel;
            if (channel == null || float.IsNaN(position.X) || float.IsNaN(position.Y))
                return null;

            return channel.GetLandObject(Math.Clamp(position.X, 0f, 255.99f), Math.Clamp(position.Y, 0f, 255.99f));
        }

        /// <summary>What an impact by a body of <paramref name="mass"/> kilograms at <paramref name="speed"/> metres a second costs: its momentum as a share of <see cref="KillForce"/>, and nothing under one point.</summary>
        public static float ImpactAmount(float speed, float mass)
        {
            double damage = (double)speed * mass * 100.0 / KillForce;
            if (!double.IsFinite(damage) || damage < ImpactFloor)
                return 0f;

            return (float)Math.Min(damage, float.MaxValue);
        }
    }
}
