using System;
using Halcyon.Configuration;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The limits on animated mesh objects a region announces and enforces (handoff brief 15 session 2, <c>docs/animated-mesh.md</c>), read from <c>[AnimatedObjects]</c>.
    /// Read by the region (<see cref="Scene"/>) and by the <c>SimulatorFeatures</c> module, so that what a viewer is told is what the region holds it to.
    /// </summary>
    public sealed class AnimatedObjectSettings
    {
        /// <summary>The section the settings are read from.</summary>
        public const string Section = "AnimatedObjects";

        /// <summary>
        /// Whether the region does animated mesh at all. Off, the key is not announced, an object cannot be marked animated, and the object animation functions do nothing.
        /// </summary>
        public bool Enabled { get; private set; } = true;

        /// <summary>
        /// The triangle budget of one animated linkset, announced as <c>AnimatedObjectMaxTris</c>: the viewer greys out the checkbox for an object over it. The region refuses an object that is
        /// certainly over it (see <c>AnimatedObjectRules</c>: it knows vertices, not triangles). Recalled for Second Life: 100000 for the first release of animesh.
        /// </summary>
        public int MaxTriangles { get; private set; } = 100000;

        /// <summary>
        /// How many animated objects one avatar may wear (marked animated, and running animations), announced as <c>MaxAgentAnimatedObjectAttachments</c>.
        /// </summary>
        public int MaxAgentAttachments { get; private set; } = 2;

        /// <summary>
        /// How many animated objects may have an animation running at once in the region. Starting an animation on one more is refused with a message on the debug channel.
        /// </summary>
        public int MaxRunningObjects { get; private set; } = 100;

        /// <summary>
        /// How many animations may run on one prim at once.
        /// </summary>
        public int MaxAnimationsPerPrim { get; private set; } = 16;

        /// <summary>
        /// The shortest time between two <c>ObjectAnimation</c> messages for one prim, in milliseconds. Changes made inside it are coalesced into one message with the state at its end,
        /// so a script that starts and stops animations in a loop costs each observer at most one message per prim per interval.
        /// </summary>
        public int UpdateIntervalMs { get; private set; } = 250;

        /// <summary>
        /// The most <c>ObjectAnimation</c> messages one viewer is sent in one interval, whatever the number of prims that changed. The interval's other changes wait, in the order they
        /// came, and are sent in the intervals that follow (each with its state at that time, so a later change to a prim that is waiting is what is sent). One animated linkset can be
        /// 255 prims with a script in each, and each prim is its own message; this bounds what that costs each observer.
        /// </summary>
        public int MaxMessagesPerViewerPerInterval { get; private set; } = 32;

        public static AnimatedObjectSettings FromConfig(IConfigSource source)
        {
            AnimatedObjectSettings settings = new AnimatedObjectSettings();
            IConfig config = source == null ? null : source.Configs[Section];
            if (config == null)
                return settings;

            settings.Enabled = config.GetBoolean("Enabled", settings.Enabled);
            settings.MaxTriangles = Clamp(config.GetInt("MaxTriangles", settings.MaxTriangles), 1, 10000000);
            settings.MaxAgentAttachments = Clamp(config.GetInt("MaxAgentAttachments", settings.MaxAgentAttachments), 0, 38);
            settings.MaxRunningObjects = Clamp(config.GetInt("MaxRunningObjects", settings.MaxRunningObjects), 0, 100000);
            settings.MaxAnimationsPerPrim = Clamp(config.GetInt("MaxAnimationsPerPrim", settings.MaxAnimationsPerPrim), 1, 64);
            settings.UpdateIntervalMs = Clamp(config.GetInt("UpdateIntervalMs", settings.UpdateIntervalMs), 10, 10000);
            settings.MaxMessagesPerViewerPerInterval = Clamp(config.GetInt("MaxMessagesPerViewerPerInterval", settings.MaxMessagesPerViewerPerInterval), 1, 1000);
            return settings;
        }

        private static int Clamp(int value, int min, int max)
        {
            return Math.Max(min, Math.Min(max, value));
        }
    }
}
