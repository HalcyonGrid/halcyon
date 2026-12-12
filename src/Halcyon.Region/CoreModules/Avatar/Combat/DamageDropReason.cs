// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

namespace Halcyon.Region.CoreModules.Avatar.Combat
{
    /// <summary>Why the region dropped a damage event it had accepted (ADR scripting/0010 point 16, counted by <c>halcyon.region.damage.dropped</c>).</summary>
    public enum DamageDropReason
    {
        /// <summary>The module's inbox held more events than a frame can bring in.</summary>
        InboxFull,

        /// <summary>The target already had 256 events waiting for its open batch.</summary>
        WaitingFull,

        /// <summary>The target left the region (or died, or was removed) with events waiting or an open batch.</summary>
        TargetLeft,

        /// <summary>The region's <c>damage_throttle</c> or <c>hal_heal_throttle</c> left nothing of an event to apply (a source had done all it may to the target in the last second, or all sources together had healed all the target may take).</summary>
        Throttled,

        /// <summary>The combat log already held its most waiting events (<see cref="DamageRules.CombatLogMaxPending"/>) when another was logged: the log line is dropped, the damage itself is not.</summary>
        LogFull,
    }

    /// <summary>What <c>DamageModule.PostScriptDamage</c> did with a call of <c>llDamage</c>.</summary>
    public enum ScriptDamageOutcome
    {
        /// <summary>A gate stopped it: nothing is delivered and nothing is said.</summary>
        Dropped,

        /// <summary>It is in the module's inbox: the next frame takes it.</summary>
        Delivered,

        /// <summary>The recipient is over the throttle: dropped, and the script is to be told on the debug channel (at most once a second for the pair).</summary>
        ThrottledWarn,

        /// <summary>Over the throttle and the script was told within the last second: dropped silently.</summary>
        Throttled,
    }
}
