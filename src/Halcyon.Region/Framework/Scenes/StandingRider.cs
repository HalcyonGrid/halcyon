using Halcyon.Physics;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// A standing rider that goes with its ride when the ride crosses (ADR 0050 point 6, handoff brief 63d-c stage C5): the avatar, its character, the link set it rides, its place in the frame of that link set's root and its
    /// velocities, all recorded before anything is suspended, and the region it goes to.
    /// </summary>
    public sealed class StandingRider
    {
        public ScenePresence Presence { get; set; }

        public JoltCharacter Character { get; set; }

        /// <summary>The ride: the id of the link set's root.</summary>
        public UUID Group { get; set; }

        /// <summary>Where on the ride it stood, in the frame of the ride's root.</summary>
        public Vector3 Place { get; set; }

        /// <summary>Where it stood, in this region's frame.</summary>
        public Vector3 Position { get; set; }

        public Vector3 Velocity { get; set; }

        public Vector3 OwnVelocity { get; set; }

        public Vector3 FloorVelocity { get; set; }

        /// <summary>The region it goes to.</summary>
        public ulong Destination { get; set; }

        /// <summary>Set when the ride was refused by the region entered: the ride's own end of the transit resumes its riders together with it (one command), and the rider's transit leaves them be.</summary>
        public volatile bool GroupResumes;

        /// <summary><see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> when its physics was told to suspend (0 before): the region entered counts the time nobody simulated it from here.</summary>
        public long SuspendedAt { get; set; }
    }
}
