// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// What <c>llRezObjectWithParams</c> adds to a rez from a prim's inventory (handoff brief 105 batch S1-4): the one rez path of <see cref="Scene.RezObject(SceneObjectPart, TaskInventoryItem, bool, Vector3, Quaternion, Vector3, int?, out string, RezExtras)"/>
    /// takes it, so every permission, parcel, count, no-copy and throttle rule of <c>llRezObject</c> applies unchanged. It adds no way to pass a check: <see cref="AfterAdd"/> runs only after the object
    /// was accepted into the scene, so a flag it sets (temporary, physical, phantom) never changes what a check saw.
    /// </summary>
    public sealed class RezExtras
    {
        /// <summary>The start string the rezzed object keeps (<c>llGetStartString</c>); null or empty for none. Cut to <see cref="SceneObjectGroup.MaxStartStringBytes"/>.</summary>
        public string StartString;

        /// <summary>
        /// Called once for each object that was rezzed, in the scene and before its scripts start (so that the first event a script runs sees the flags, forces and sounds already set). It runs on
        /// the rezzing script's thread, holding no lock of the scene. An exception it throws is logged and does not undo the rez.
        /// </summary>
        public Action<SceneObjectGroup> AfterAdd;
    }

    /// <summary>The bounds a rez puts on what a script passes.</summary>
    public static class RezLimits
    {
        /// <summary>The fastest an object is started at (m/s): the engine's linear speed bound (the vehicle limit, 200 m/s), which is also what the wiki gives for a rez.</summary>
        public const float MaxVelocity = 200.0f;

        /// <summary>A velocity a rez may use: not a number or infinite components are zero, and the length is held to <see cref="MaxVelocity"/> (the direction is kept).</summary>
        public static Vector3 BoundVelocity(Vector3 velocity)
        {
            if (!float.IsFinite(velocity.X) || !float.IsFinite(velocity.Y) || !float.IsFinite(velocity.Z))
                return Vector3.Zero;
            float length = velocity.Length();
            if (!float.IsFinite(length))   // each component is finite and the squares overflow: the direction is still that of the largest
            {
                float largest = Math.Max(Math.Abs(velocity.X), Math.Max(Math.Abs(velocity.Y), Math.Abs(velocity.Z)));
                Vector3 scaled = velocity / largest;   // the largest component is now 1, so the length is 1 to 1.74
                return scaled * (MaxVelocity / scaled.Length());
            }
            return length > MaxVelocity ? velocity * (MaxVelocity / length) : velocity;
        }
    }
}
