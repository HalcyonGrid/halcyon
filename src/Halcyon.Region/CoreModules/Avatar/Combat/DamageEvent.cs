// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.Combat
{
    /// <summary>Where a damage event came from (ADR scripting/0010 point 5): the three sources.</summary>
    public enum DamageSource
    {
        /// <summary>A collision with a prim whose damage is not 0 (stage 4).</summary>
        Collision,
        /// <summary><c>llDamage</c> (stage 3).</summary>
        Script,
        /// <summary>The region's own impact damage: a prim that hit an avatar, type <see cref="DamageEvent.ImpactType"/>.</summary>
        Impact,
    }

    /// <summary>One damage event: the target, the amount, the type, the original amount, and the source (ADR scripting/0010 point 5). It is handed to <see cref="DamageModule.Post"/> from any thread and applied on the region's frame.</summary>
    public sealed class DamageEvent
    {
        /// <summary><c>DAMAGE_TYPE_IMPACT</c>.</summary>
        public const int ImpactType = -1;

        /// <summary>The avatar that takes it, or, when <see cref="TargetIsObject"/>, the key of the root prim of the object that takes it.</summary>
        public UUID Target;

        /// <summary>The target is an object (ADR scripting/0010 point 6): its scripts are asked and nothing is applied to it, for the region never changes an object's health.</summary>
        public bool TargetIsObject;

        /// <summary>The amount: negative heals.</summary>
        public float Amount;

        /// <summary>The type (any integer: a label).</summary>
        public int Type;

        /// <summary>What the amount was before any script changed it.</summary>
        public float OriginalAmount;

        public DamageSource Source;

        /// <summary>The key of the prim the damage came from, or zero.</summary>
        public UUID SourcePart;

        /// <summary>The owner of the source, or zero.</summary>
        public UUID SourceOwner;

        /// <summary>What the target's scripts are told of the source (<c>llDetectedKey</c> and kin); null for an event with no prim behind it.</summary>
        public DamageSourceInfo SourceInfo;

        /// <summary>The same event with another amount (the one the scripts left); the original amount stays.</summary>
        internal DamageEvent WithAmount(float amount)
        {
            DamageEvent copy = (DamageEvent)MemberwiseClone();
            copy.Amount = amount;
            return copy;
        }
    }
}
