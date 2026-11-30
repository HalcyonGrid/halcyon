// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The one place a sound's volume and radius are made safe (security review of the link sound batch, handoff brief 105): every sound entry point (the one-prim and the link sound
    /// functions, <c>PRIM_COLLISION_SOUND</c>, <c>llCollisionSound</c>, the rez parameters) and every stored or loaded value goes through it, because a comparison
    /// like <c>v &gt; 1</c> is false for NaN and <see cref="Math.Max(float, float)"/> returns NaN for NaN, so a clamp written that way lets one through to every viewer and into the stored object.
    /// </summary>
    public static class SoundLimits
    {
        /// <summary>The radius of a prim that was never given one, in metres (what <c>llSetSoundRadius</c>'s prim has had from the start).</summary>
        public const float DefaultRadius = 20.0f;

        /// <summary>
        /// The largest cutoff radius kept, in metres. Second Life's pages for <c>llSetSoundRadius</c> and <c>llLinkSetSoundRadius</c> state no range (Proposed): a viewer's camera is never
        /// farther than its draw distance, at most 1024 m, so a larger radius cuts off nothing a smaller one would not. 0 is "no cutoff" and is kept.
        /// </summary>
        public const float MaxRadius = 1024.0f;

        /// <summary>
        /// What a stored or loaded value is made of: a number that is NaN or infinite is <paramref name="fallback"/>, any other is kept exactly as it is. A stored form is a contract (AGENTS.md rule 5):
        /// a value that an older build wrote and that is a number is read back and written back unchanged, so the range is held where a script sets a value, not where a store loads one.
        /// </summary>
        public static float FiniteOr(float value, float fallback)
        {
            return float.IsFinite(value) ? value : fallback;
        }

        /// <summary>A volume as a viewer may be sent it and a prim may keep it: 0 to 1, and a value that is not a number or is infinite is 0 (silence), not full volume.</summary>
        public static float Volume(float volume)
        {
            if (!float.IsFinite(volume))
                return 0.0f;
            return volume < 0.0f ? 0.0f : (volume > 1.0f ? 1.0f : volume);
        }

        /// <summary>As <see cref="Volume(float)"/>, for the callers that hold a double.</summary>
        public static float Volume(double volume)
        {
            if (!double.IsFinite(volume))
                return 0.0f;
            return volume < 0.0 ? 0.0f : (volume > 1.0 ? 1.0f : (float)volume);
        }

        /// <summary>
        /// A cutoff radius in metres: a value that is not a number or is infinite is the default (<see cref="DefaultRadius"/>), a negative one is 0 (no cutoff, as 0 is),
        /// and one above <see cref="MaxRadius"/> is the maximum.
        /// </summary>
        public static float Radius(float radius)
        {
            if (!float.IsFinite(radius))
                return DefaultRadius;
            return radius < 0.0f ? 0.0f : (radius > MaxRadius ? MaxRadius : radius);
        }
    }
}
