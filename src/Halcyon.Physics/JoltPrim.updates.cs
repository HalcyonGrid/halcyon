//
// When a vehicle is sent to viewers (brief 123 item A7 part a). A viewer holds the last terse update it was sent and moves the body on from it in a straight line by the update's velocity, and
// turns it by the update's angular velocity, until the next one lands. The rule that sent a physical body when its measured acceleration moved by more than 3% of its speed read the wall
// clock to measure it, which made it noisy where a vehicle goes on steadily (a car circling at a steady rate was sent 37 times a second, one pulling away 68) and blind where a fast vehicle bends
// gently (a sled at 40 m/s turning at 0.1 rad/s changes its velocity by 0.7% a step: it was sent once a second, and a straight-line viewer was 1.8 m off). So a vehicle is sent by what a viewer
// would show instead: when the straight-line extrapolation of what was last sent is VEHICLE_POSITION_TOLERANCE from the body, or the turned-on rotation VEHICLE_ROTATION_TOLERANCE, at
// most every VEHICLE_FRAMES_BETWEEN_UPDATES steps; the tick of once a second (frame % NOMINAL_FPS) stays, and stopping, waking and the first update are sent as they were. The
// acceleration and angular velocity the body reports to scripts (llGetAccel, llGetOmega) are not touched: only when the update is asked for changes, never what it says.
//

using System;

namespace Halcyon.Physics
{
    public partial class JoltPrim
    {
        /// <summary>How far, in metres, a viewer's straight-line extrapolation of the last update sent may be from a vehicle before another is sent.</summary>
        internal const float VEHICLE_POSITION_TOLERANCE = 0.1f;

        /// <summary>How far, in radians, the rotation a viewer shows from the last update sent may be from a vehicle's before another is sent (1.1 degrees).</summary>
        internal const float VEHICLE_ROTATION_TOLERANCE = 0.02f;

        /// <summary>The fewest steps between two updates sent for a vehicle by this rule: at 15 ms a step, 16 a second at most.</summary>
        internal const int VEHICLE_FRAMES_BETWEEN_UPDATES = 4;

        private bool _sentValid;
        private LibreMetaverse.Vector3 _sentPosition;
        private LibreMetaverse.Quaternion _sentRotation;
        private LibreMetaverse.Vector3 _sentVelocity;
        private LibreMetaverse.Vector3 _sentSpin;
        private double _vehicleClock;
        private double _sentAt;
        private int _framesSinceSent;

        /// <summary>Records what a viewer will have to go on after the update just asked for: the values the region gathers (<see cref="GatherTerseUpdate"/>) and the simulated time they are of.</summary>
        protected override void NoteTerseUpdateRequested()
        {
            lock (_terseConsistencyLock)
            {
                LibreMetaverse.Vector3 acceleration;
                GatherTerseUpdate(out _sentPosition, out _sentRotation, out _sentVelocity, out acceleration, out _sentSpin);
                _sentAt = _vehicleClock;
                _framesSinceSent = 0;
                _sentValid = true;
            }
        }

        /// <summary>
        /// Whether this step asks for a terse update. For a body that is not a vehicle, whether its velocity, acceleration or spin changed, as it always was; for a vehicle that is moving, whether a viewer
        /// holding the last update sent would now be too far from it. Called every step from <see cref="SyncWithPhysics"/>, after the position, rotation and velocity are read from the body.
        /// </summary>
        private bool WantsATerseUpdate(VelocityStatus velChanged, bool isSleeping, float timeStep)
        {
            if (!IsVehicle)
            {
                return velChanged != VelocityStatus.NoChange;
            }

            lock (_terseConsistencyLock)
            {
                _vehicleClock += timeStep;
                _framesSinceSent++;

                if (!_sentValid || isSleeping || (velChanged & VelocityStatus.Zeroed) != 0)
                {
                    // the first update, going to sleep and stopping are sent as they were: a viewer has to be told it stopped
                    return velChanged != VelocityStatus.NoChange || !_sentValid;
                }

                if (_framesSinceSent < VEHICLE_FRAMES_BETWEEN_UPDATES) return false;

                float dt = (float)(_vehicleClock - _sentAt);
                if ((_position - (_sentPosition + _sentVelocity * dt)).Length() > VEHICLE_POSITION_TOLERANCE) return true;

                return TurnedOnRotationError(_sentRotation, _sentSpin, dt, _rotation) > VEHICLE_ROTATION_TOLERANCE;
            }
        }

        /// <summary>The angle, in radians, between <paramref name="actual"/> and <paramref name="sent"/> turned in the world frame about the axis of <paramref name="spin"/> by its length times <paramref name="dt"/> (what a viewer shows).</summary>
        internal static float TurnedOnRotationError(LibreMetaverse.Quaternion sent, LibreMetaverse.Vector3 spin, float dt, LibreMetaverse.Quaternion actual)
        {
            float speed = spin.Length();
            LibreMetaverse.Quaternion shown = sent;
            if (speed > 1e-6f)
            {
                shown = LibreMetaverse.Quaternion.CreateFromAxisAngle(spin / speed, speed * dt) * sent;
            }

            double dot = Math.Abs(actual.X * shown.X + actual.Y * shown.Y + actual.Z * shown.Z + actual.W * shown.W) / Math.Sqrt(
                (actual.X * actual.X + actual.Y * actual.Y + actual.Z * actual.Z + actual.W * actual.W) *
                (shown.X * shown.X + shown.Y * shown.Y + shown.Z * shown.Z + shown.W * shown.W));
            return (float)(2.0 * Math.Acos(Math.Min(1.0, dot)));
        }
    }
}
