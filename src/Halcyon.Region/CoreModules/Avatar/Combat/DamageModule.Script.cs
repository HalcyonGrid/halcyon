// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.Combat
{
    /// <summary><c>llDamage</c>: the gates of a call and its throttle (ADR scripting/0010 point 8 and Amendments A1, A2 and A4).</summary>
    public sealed partial class DamageModule
    {
        /// <summary>What one calling object and one recipient have used of their throttle: the tokens left at the stamp (twenty at most, ten more a second) and when the script was last told.</summary>
        private sealed class Bucket
        {
            public double Tokens = DamageRules.ThrottleBurst;
            public long Stamp;
            public long LastWarning = long.MinValue;
        }

        private readonly Dictionary<(UUID Caller, UUID Recipient), Bucket> m_throttle = new Dictionary<(UUID, UUID), Bucket>();
        private long m_lastThrottlePrune;

        /// <summary>
        /// A call of <c>llDamage</c>: every gate of the call, the throttle, and the event handed to <see cref="Post"/>. Exactly one of <paramref name="avatar"/> and <paramref name="target"/> is given: what the script
        /// may see, found by the script's own filter (a hidden avatar is not there). Safe from the script engine's thread. A gate that stops the call says nothing; only the throttle is told.
        /// </summary>
        public ScriptDamageOutcome PostScriptDamage(SceneObjectPart caller, ScenePresence avatar, SceneObjectPart target, float amount, int damageType)
        {
            Scene scene = m_scene;
            SceneObjectGroup callerGroup = caller?.ParentGroup;
            if (scene == null || callerGroup == null || callerGroup.IsDeleted || callerGroup.RootPart == null || float.IsNaN(amount) || float.IsInfinity(amount))
                return ScriptDamageOutcome.Dropped;

            // Damage is on at the caller's prim (an attachment is where its wearer is), and its owner is not invulnerable (such an avatar neither deals nor receives damage).
            if (!DamageRules.IsOnAt(scene, callerGroup.RootPart.GetWorldPosition()) || DamageRules.OwnerIsInvulnerable(scene, caller.OwnerID))
                return ScriptDamageOutcome.Dropped;

            UUID recipient;
            Vector3 where;
            UUID bannedAvatar = UUID.Zero;
            bool exempt = amount < 0f;
            bool isObject = avatar == null;

            if (!isObject)
            {
                // The same region, a root avatar damage can reach: not a child, not provisional, not held, not on its way to another region.
                if (!ReferenceEquals(scene.GetScenePresence(avatar.UUID), avatar) || avatar.IsChildAgent || !avatar.CanBeDamaged || avatar.IsInTransit)
                    return ScriptDamageOutcome.Dropped;

                recipient = avatar.UUID;
                bannedAvatar = avatar.UUID;
                where = avatar.AbsolutePosition;
                if (!DamageRules.IsOnAt(scene, where))
                    return ScriptDamageOutcome.Dropped;

                // Its wearer, a sitter on the caller's own object: the object hurts what it carries without limit.
                SceneObjectPart seat = avatar.GetSitTargetPart();
                exempt |= (callerGroup.IsAttachment && callerGroup.AttachedAvatar == avatar.UUID)
                    || (seat != null && ReferenceEquals(seat.ParentGroup, callerGroup));
            }
            else
            {
                SceneObjectGroup group = target?.ParentGroup;
                // An attachment is the avatar's: a worn object takes no hit of its own, the avatar does (an attachment's key looks like a missing key; review of the damage build, L3)
                if (group == null || group.IsDeleted || group.RootPart == null || group.IsAttachment || !ReferenceEquals(scene.GetSceneObjectPart(target.UUID), target))
                    return ScriptDamageOutcome.Dropped;

                // An object that handles neither damage event and carries nobody has nothing to be told.
                if ((group.GroupScriptEvents & (ScriptEvents.on_damage | ScriptEvents.final_damage)) == 0 && !group.HasSittingAvatars)
                    return ScriptDamageOutcome.Dropped;

                recipient = group.RootPart.UUID;
                where = group.RootPart.GetWorldPosition();
                if (!DamageRules.IsOnAt(scene, where))
                    return ScriptDamageOutcome.Dropped;
            }

            // A ban of the target at its parcel, or of the caller's owner there, stops it both ways (A4).
            if (DamageRules.BansStopDamage(scene, bannedAvatar, where, caller.OwnerID))
                return ScriptDamageOutcome.Dropped;

            if (!exempt && IsParcelHolder(scene, where, caller, callerGroup))
                exempt = true;

            if (!exempt)
            {
                ScriptDamageOutcome throttled = TakeToken(callerGroup.RootPart.UUID, recipient, scene.DamageClock());
                if (throttled != ScriptDamageOutcome.Delivered)
                    return throttled;
            }

            Post(new DamageEvent
            {
                Target = recipient,
                TargetIsObject = isObject,
                Amount = amount,
                OriginalAmount = amount,
                Type = damageType,
                Source = DamageSource.Script,
                SourcePart = caller.UUID,
                SourceOwner = caller.OwnerID,
                SourceInfo = DamageSourceInfo.FromPart(caller),
            });
            return ScriptDamageOutcome.Delivered;
        }

        /// <summary>The caller is the parcel's owner's, or owned by or set to the parcel's group: such an object is not throttled where the parcel is.</summary>
        private static bool IsParcelHolder(Scene scene, Vector3 where, SceneObjectPart caller, SceneObjectGroup callerGroup)
        {
            ILandObject parcel = scene.LandChannel?.GetLandObject(Math.Clamp(where.X, 0f, 255.99f), Math.Clamp(where.Y, 0f, 255.99f));
            if (parcel == null)
                return false;

            UUID owner = parcel.landData.OwnerID, group = parcel.landData.GroupID;
            UUID callerOwner = caller.OwnerID, callerSetTo = callerGroup.RootPart.GroupID;
            if (owner != UUID.Zero && callerOwner == owner)
                return true;

            return group != UUID.Zero && (callerOwner == group || callerSetTo == group);
        }

        /// <summary>One token of the pair's throttle: <see cref="ScriptDamageOutcome.Delivered"/> when there was one, else a warning at most once a second, and silence between.</summary>
        private ScriptDamageOutcome TakeToken(UUID caller, UUID recipient, long now)
        {
            lock (m_throttle)
            {
                if (!m_throttle.TryGetValue((caller, recipient), out Bucket bucket))
                {
                    bucket = new Bucket { Stamp = now };
                    m_throttle[(caller, recipient)] = bucket;
                }

                double elapsed = Math.Max(0L, now - bucket.Stamp);
                bucket.Tokens = Math.Min(DamageRules.ThrottleBurst, bucket.Tokens + elapsed * DamageRules.ThrottlePerSecond / 1000.0);
                bucket.Stamp = now;

                if (bucket.Tokens >= 1.0)
                {
                    bucket.Tokens -= 1.0;
                    return ScriptDamageOutcome.Delivered;
                }

                if (bucket.LastWarning == long.MinValue || now - bucket.LastWarning >= 1000)
                {
                    bucket.LastWarning = now;
                    return ScriptDamageOutcome.ThrottledWarn;
                }

                return ScriptDamageOutcome.Throttled;
            }
        }

        /// <summary>Forgets the pairs that have had two seconds of quiet (a full bucket is the start of a new one), a few times a minute.</summary>
        private void PruneThrottle(long now)
        {
            if (now - m_lastThrottlePrune < 10_000)
                return;
            m_lastThrottlePrune = now;

            lock (m_throttle)
            {
                if (m_throttle.Count == 0)
                    return;

                List<(UUID, UUID)> idle = null;
                foreach (KeyValuePair<(UUID Caller, UUID Recipient), Bucket> pair in m_throttle)
                {
                    if (now - pair.Value.Stamp >= 2000)
                        (idle ??= new List<(UUID, UUID)>()).Add(pair.Key);
                }

                if (idle != null)
                {
                    foreach ((UUID, UUID) key in idle)
                        m_throttle.Remove(key);
                }
            }
        }
    }
}
