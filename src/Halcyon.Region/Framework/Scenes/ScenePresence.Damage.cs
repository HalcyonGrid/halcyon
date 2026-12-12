// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Region.CoreModules.Avatar.Combat;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>An avatar's health, its invulnerability after a death and impact damage (handoff brief 123 item B6, ADR scripting/0010 points 3, 10 and 15).</summary>
    public partial class ScenePresence
    {
        /// <summary>The value of the avatar's health when it was last changed, and when (the region's damage clock, milliseconds). Replaced whole, so a reader on another thread sees one consistent pair. Null is full health.</summary>
        private sealed class HealthRecord
        {
            public readonly float Value;
            public readonly long Stamp;

            public HealthRecord(float value, long stamp)
            {
                Value = value;
                Stamp = stamp;
            }
        }

        private HealthRecord m_healthRecord;

        /// <summary>The clock time (milliseconds) until which the avatar can neither deal nor receive damage; 0 when it is not invulnerable.</summary>
        private long m_invulnerableUntil;

        /// <summary>The clock time (milliseconds) until which the avatar's death action is taken to be on its way, and it takes nothing and dies no more; 0 when none (review of the damage build, L6).</summary>
        private long m_deathActionUntil;

        /// <summary>The clock time (milliseconds) the avatar's update by a crossing was applied, or 0 for an avatar that did not arrive by one: impact damage waits a second after it.</summary>
        private long m_crossingArrivedAt;

        /// <summary>
        /// The avatar's health, 0 to 100. What is kept is the value at the last change and when; the health read is that value plus what the region's rate regenerated since, so no timer runs for an avatar and a
        /// reader on any thread gets the value now. Only the region's frame (the damage module) changes it, and a crossing or a teleport that brings the avatar's health from the region it left.
        /// </summary>
        public float Health
        {
            get
            {
                HealthRecord record = Volatile.Read(ref m_healthRecord);
                if (record == null)
                    return DamageRules.MaxHealth;

                double rate = m_scene.CombatSettings.HealthRegenRate;
                if (!(rate > 0.0) || record.Value >= DamageRules.MaxHealth)
                    return record.Value;

                double elapsed = m_scene.DamageClock() - record.Stamp;
                if (elapsed <= 0.0)
                    return record.Value;

                return (float)Math.Min(DamageRules.MaxHealth, record.Value + rate * elapsed / 1000.0);
            }
            set
            {
                if (float.IsNaN(value))
                    return;

                value = Math.Max(0f, Math.Min(DamageRules.MaxHealth, value));
                if (value >= DamageRules.MaxHealth)
                {
                    Volatile.Write(ref m_healthRecord, null);
                    return;
                }

                Volatile.Write(ref m_healthRecord, new HealthRecord(value, m_scene.DamageClock()));
                m_scene.Damage?.Watch(this);
            }
        }

        /// <summary>Whether the avatar can neither deal nor receive damage now: the time after a death that the region's <c>invulnerability_time</c> sets, ended by sitting down (ADR scripting/0010 Amendment A9).</summary>
        internal bool IsInvulnerable
        {
            get
            {
                long until = Volatile.Read(ref m_invulnerableUntil);
                return until != 0 && m_scene.DamageClock() < until;
            }
        }

        /// <summary>The milliseconds of invulnerability left (0 when none), what a crossing carries.</summary>
        internal int InvulnerableMillisecondsLeft
        {
            get
            {
                long until = Volatile.Read(ref m_invulnerableUntil);
                if (until == 0)
                    return 0;

                long left = until - m_scene.DamageClock();
                return left <= 0 ? 0 : (int)Math.Min(left, int.MaxValue);
            }
        }

        /// <summary>Makes the avatar invulnerable for this many milliseconds from now; nothing for a time of 0 or less.</summary>
        internal void StartInvulnerability(int milliseconds)
        {
            if (milliseconds <= 0)
                return;

            Volatile.Write(ref m_invulnerableUntil, m_scene.DamageClock() + milliseconds);
        }

        /// <summary>
        /// Whether a death's action (home, the landing point, the telehub) was started not long ago and has not yet moved the avatar: it takes no damage and so cannot die again, and cannot start a second teleport. The time
        /// is bounded (<see cref="DamageRules.DeathActionGraceMilliseconds"/>) so that an avatar a failed teleport left where it was is an ordinary one again.
        /// </summary>
        internal bool IsInDeathAction
        {
            get
            {
                long until = Volatile.Read(ref m_deathActionUntil);
                return until != 0 && m_scene.DamageClock() < until;
            }
        }

        /// <summary>Notes that a death's action was started now.</summary>
        internal void StartDeathAction(int milliseconds)
        {
            Volatile.Write(ref m_deathActionUntil, m_scene.DamageClock() + milliseconds);
        }

        /// <summary>Ends the invulnerability a death gave: the avatar sat down (ADR scripting/0010 Amendment A9).</summary>
        internal void EndInvulnerability()
        {
            Volatile.Write(ref m_invulnerableUntil, 0);
        }

        /// <summary>
        /// The region's own impact damage (ADR scripting/0010 point 15 and Amendment A7), from a collision of a prim with the avatar: the physics thread asks, and a damage event is posted; nothing changes here. The prim's
        /// whole link set counts, as it always did.
        /// </summary>
        private void HandleImpact(SceneObjectPart part)
        {
            JoltPrim actor = part.ParentGroup?.RootPart?.PhysActor;
            if (actor != null)
                HandleImpact(part, actor.Velocity, actor.Mass);
        }

        /// <summary>
        /// The region's own impact damage: a prim of <paramref name="mass"/> kilograms moving at <paramref name="velocity"/> touched the avatar. It is a damage event of type -1 with the prim as its source, posted to the
        /// region's damage module, and only where the region allows it (<c>hal_impact_damage</c>), the avatar is not seated, it did not arrive by a crossing in the last second (a vehicle that crosses into damage land
        /// does not kill its riders), the prim is not the object the avatar stands on or rides, the prim has no damage of its own (a prim with damage hurts by its collision, and the two never add) and the avatar is not invulnerable. Whether damage is on where it stands is decided
        /// when the module applies the event.
        /// </summary>
        internal void HandleImpact(SceneObjectPart part, Vector3 velocity, float mass)
        {
            DamageModule module = m_scene.Damage;
            if (module == null || !m_scene.CombatSettings.ImpactDamage || !CanBeDamaged || IsInvulnerable)
                return;

            if (GetPosInfo().Parent != null)
                return;

            long arrived = Volatile.Read(ref m_crossingArrivedAt);
            if (arrived != 0 && m_scene.DamageClock() - arrived < DamageRules.CrossingGraceMilliseconds)
                return;

            // the object the avatar stands on or rides never hurts it by its speed: a boat does not kill the rider it carries (ADR 0050 records the ride; review of the damage build, M3)
            UUID root = part.ParentGroup?.RootPart?.UUID ?? part.UUID;
            JoltCharacter body = PhysicsActor;
            if (RidingGroupId == root || (body != null && body.RideRootUuid == root))
                return;

            // a prim with damage of its own, or an object with a prim that has, hurts by its collision: the two never add
            if (part.Damage != 0f || (part.ParentGroup != null && part.ParentGroup.HasDamagePrim))
                return;

            // NO_COLLIDE_OWNER and NO_COLLIDE_FAMILY: no collision with the owner, so no impact either
            if (CollisionRules.KeepsApart(part, this))
                return;

            // what counts is how fast the prim comes at the avatar, not how fast it goes through the region
            float amount = DamageRules.ImpactAmount(Vector3.Mag(velocity - Velocity), mass);
            if (amount <= 0f)
                return;

            module.Post(new DamageEvent
            {
                Target = UUID,
                Amount = amount,
                OriginalAmount = amount,
                Type = DamageEvent.ImpactType,
                Source = DamageSource.Impact,
                SourcePart = part.UUID,
                SourceOwner = part.OwnerID,
            });
        }

        /// <summary>What the update for a crossing or a teleport says of the avatar's health (ADR scripting/0010 points 3 and 17): the health missing from 100 now, and the invulnerability left. Both 0 when there is neither.</summary>
        private void FillHealth(AgentData cAgent)
        {
            float missing = DamageRules.MaxHealth - Health;
            cAgent.HealthMissing = missing > 0f ? missing : 0f;
            cAgent.InvulnerableMilliseconds = InvulnerableMillisecondsLeft;
        }

        /// <summary>
        /// Takes the health and the invulnerability an update brought from the region left, at this region's clock. An update with neither (a region of 10.0.x writes none) is full health and no invulnerability. A crossing
        /// also records when the avatar arrived, for the second after it in which impact does no damage.
        /// </summary>
        private void ApplyHealth(AgentData cAgent)
        {
            float missing = cAgent.HealthMissing;
            Health = float.IsNaN(missing) || missing <= 0f ? DamageRules.MaxHealth : DamageRules.MaxHealth - missing;

            if (cAgent.InvulnerableMilliseconds > 0)
                StartInvulnerability(cAgent.InvulnerableMilliseconds);
            else
                EndInvulnerability();

            if ((cAgent.LocomotionFlags & AgentLocomotionFlags.Crossing) != 0)
                Volatile.Write(ref m_crossingArrivedAt, Math.Max(1L, m_scene.DamageClock()));
        }
    }
}
