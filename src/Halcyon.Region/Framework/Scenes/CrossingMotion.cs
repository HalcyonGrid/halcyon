using System;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// How far an avatar that crossed a border has moved on by the time the region entered has it (ADR 0045 point 2, handoff brief 63c-3 item 1): its velocity times the time it was suspended in the region it
    /// left plus the time the region entered has held the update. The viewer extrapolates the same way, and the result is the same as simulating a steady motion.
    /// </summary>
    public static class CrossingMotion
    {
        /// <summary>The most the position is moved on, as <c>MakeRootAgent</c> always limited it: a crossing that took longer is not extrapolated further.</summary>
        public const float MaxSeconds = 3f;

        /// <summary>
        /// <paramref name="suspendedMilliseconds"/> is what the region left sent (a number that is not finite or is negative counts for nothing: it is the sender's word); <paramref name="sinceReceiptMilliseconds"/>
        /// is this region's own clock.
        /// </summary>
        public static Vector3 MovedOn(Vector3 position, Vector3 velocity, float suspendedMilliseconds, float sinceReceiptMilliseconds)
        {
            float suspended = float.IsFinite(suspendedMilliseconds) && suspendedMilliseconds > 0f ? suspendedMilliseconds : 0f;
            float own = float.IsFinite(sinceReceiptMilliseconds) && sinceReceiptMilliseconds > 0f ? sinceReceiptMilliseconds : 0f;
            float seconds = Math.Min((suspended + own) / 1000f, MaxSeconds);
            return position + (velocity * seconds);
        }
    }
}
