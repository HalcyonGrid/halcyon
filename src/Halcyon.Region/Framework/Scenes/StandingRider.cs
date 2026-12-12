using System.Threading.Tasks;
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

        private int m_letGo;

        /// <summary>The ride let this rider go (<see cref="Scene.LetGoOfRider"/>): its transit could not begin, or it is another transit's. Nothing of the ride resumes or tells it anything from then on.</summary>
        public bool IsLetGo
        {
            get { return System.Threading.Volatile.Read(ref m_letGo) != 0; }
        }

        /// <summary>Marks the rider let go; true the first time only, so that a rider is let go, and its character resumed, once.</summary>
        internal bool TryLetGo()
        {
            return System.Threading.Interlocked.Exchange(ref m_letGo, 1) == 0;
        }

        /// <summary>
        /// Set for a rider whose viewer is late (ADR 0050 point 12): a provisional root or a held standing avatar. It has no avatar transit: it goes after the object as an avatar on foot passes on (ADR 0048 point 12), in its
        /// own grid-key call, once <see cref="ObjectResult"/> says the object is in the region entered.
        /// </summary>
        public bool Late { get; set; }

        /// <summary>For a late rider that is a provisional root: the crossing it runs (the pass-on is of that crossing, and is dropped when it has changed).</summary>
        internal ScenePresence.ProvisionalState Provisional { get; set; }

        /// <summary>For a late rider: the object's result, told when the region entered has decided it (true: the ride is there).</summary>
        internal TaskCompletionSource<bool> ObjectResult { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
