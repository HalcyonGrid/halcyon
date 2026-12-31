// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Interfaces
{
    /// <summary>
    /// One damage event as a script sees it (ADR scripting/0010 points 5 and 7): the source as the <c>llDetected*</c> functions describe it, and the amount, the type and the amount before any script changed it.
    /// </summary>
    public sealed class DamageDetail
    {
        public UUID Key;
        public string Name = string.Empty;
        public UUID Owner;
        public UUID Group;
        public UUID Rezzer;
        public Vector3 Position;
        public Quaternion Rotation = Quaternion.Identity;
        public Vector3 Velocity;

        /// <summary>The <c>llDetectedType</c> of the source (<c>ACTIVE</c>, <c>PASSIVE</c>, <c>SCRIPTED</c>).</summary>
        public int DetectedType;

        public int LinkNumber;

        /// <summary>The current amount: after the changes the scripts made so far, in an <c>on_damage</c> event; the final amount in a <c>final_damage</c> event.</summary>
        public float Amount;

        public int DamageType;

        /// <summary>The amount before any script changed it.</summary>
        public float Original;
    }

    /// <summary>
    /// What an <c>on_damage</c> handler's <c>llDetectedDamage</c> and <c>llAdjustDamage</c> reach: the region's open batch of damage events for one target (ADR scripting/0010 point 7), as the posting of the event shows
    /// it to the scripts it went to. Safe to call from the script engine's thread. Once the batch has settled a change is refused, and a read answers what was applied.
    /// </summary>
    public interface IDamageBatch
    {
        /// <summary>The number of events the handler was told of (<c>on_damage(n)</c>).</summary>
        int Count { get; }

        /// <summary>Whether a change still counts: false after the batch settled (the quarter second ended, or every script finished).</summary>
        bool IsOpen { get; }

        /// <summary>The event now, or null for an index outside 0 to <see cref="Count"/> - 1.</summary>
        DamageDetail Read(int index);

        /// <summary>
        /// Changes the amount of one event (the last change stands). False, with nothing changed, for an index outside the batch, a number that is not finite and a batch that settled. The region's bounds
        /// (<c>hal_damage_adjust_floor</c> and <c>hal_damage_adjust_ceiling</c>) are applied to the number. <paramref name="task"/> and <paramref name="script"/> say who changed it, for the combat log.
        /// </summary>
        bool Adjust(int index, float newAmount, UUID task, string script);
    }

    /// <summary>One <c>on_damage</c> or <c>final_damage</c> event for the scripts of a prim (<see cref="IScriptModule.PostDamageEvent"/>).</summary>
    public sealed class DamagePost
    {
        /// <summary><c>on_damage</c> or <c>final_damage</c>.</summary>
        public string EventName;

        /// <summary>The events the handler is told of, as of the posting: the argument of the handler is their number.</summary>
        public DamageDetail[] Details;

        /// <summary>The batch an <c>on_damage</c> event reads and changes; null for <c>final_damage</c>, which is read from <see cref="Details"/>.</summary>
        public IDamageBatch Batch;

        /// <summary>The engine calls this once for each script the event was posted to, when that script's event finished, was dropped, or the script stopped. The region settles a batch sooner for it; it never settles later.</summary>
        public Action Ended;
    }
}
