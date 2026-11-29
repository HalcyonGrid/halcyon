using System;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// What a viewer's AgentFOV and AgentHeightWidth messages may say, and which of them to believe (handoff brief 105 batch S1-3). A viewer is not trusted: both messages are numbers it chose, they
    /// reach a script through <c>llGetCameraFOV</c>, <c>llGetCameraAspect</c> and <c>llWorldPosToHUD</c>, and a number that is NaN, infinite or absurd would flow into the script's arithmetic. So a
    /// value that is not a finite number (or a window with a zero side) is dropped and the previous value stays, and every other value is held to a range wider than any viewer's own controls.
    /// </summary>
    public static class ViewerCameraSettings
    {
        /// <summary>The smallest field of view kept, in radians (about 0.6 degrees: a viewer's own slider stops well above it).</summary>
        public const float MinFieldOfView = 0.01f;

        /// <summary>The largest field of view kept, in radians (just under pi: the projection of a flat lens ends at pi).</summary>
        public const float MaxFieldOfView = 3.1f;

        /// <summary>The narrowest window ratio kept, width over height (1 : 32: a window very much taller than wide).</summary>
        public const float MinAspect = 1f / 32f;

        /// <summary>The widest window ratio kept (32 : 1).</summary>
        public const float MaxAspect = 32f;

        /// <summary>Reads a field of view in radians: false (nothing to keep) for NaN or an infinity, else the value held to <see cref="MinFieldOfView"/> to <see cref="MaxFieldOfView"/>.</summary>
        public static bool TryReadFieldOfView(float sent, out float fieldOfView)
        {
            fieldOfView = 0f;
            if (float.IsNaN(sent) || float.IsInfinity(sent))
                return false;

            fieldOfView = Math.Min(MaxFieldOfView, Math.Max(MinFieldOfView, sent));
            return true;
        }

        /// <summary>Reads a window size in pixels as the ratio of width to height: false for a zero side, else the ratio held to <see cref="MinAspect"/> to <see cref="MaxAspect"/>.</summary>
        public static bool TryReadAspect(ushort width, ushort height, out float aspect)
        {
            aspect = 0f;
            if (width == 0 || height == 0)
                return false;

            aspect = Math.Min(MaxAspect, Math.Max(MinAspect, (float)width / height));
            return true;
        }
    }

    /// <summary>
    /// The generation counter a viewer puts on its AgentFOV and AgentHeightWidth messages, so that a message that arrives late (UDP does not keep order) does not overwrite a newer one. The first
    /// message of a circuit is always taken (a counter of 0 is as good as any); after it a message must be newer, with the 32-bit counter allowed to wrap round. Not thread safe: the client stack
    /// handles these packets one at a time.
    /// </summary>
    public sealed class ViewerGenCounter
    {
        private bool _any;
        private uint _last;

        /// <summary>True when a message that carries <paramref name="counter"/> is the newest so far (and then remembers it).</summary>
        public bool TakeIfNewer(uint counter)
        {
            if (_any && !(counter != _last && unchecked(counter - _last) < 0x80000000u))
                return false;

            _any = true;
            _last = counter;
            return true;
        }
    }
}
