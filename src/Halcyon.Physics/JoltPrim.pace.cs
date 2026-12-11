//
// The pace a body held by a move target is going at (brief 123 item A5, stage C6 item 1; ADR 0050 point 13). A body that a script holds with llMoveToTarget is pulled towards the target by the
// move-target model, and its velocity at any one step is that pull's sawtooth plus whatever the step met (a rider's step, a contact at a region line). When such a body is suspended for a crossing, the
// reading of the last step is what the last update of the region left carries, what a viewer moves the body on by for the 100 ms or so of silence, and what the region entered resumes it with. Taken
// from one step it was once 0.8 m/s for a platform going at 2, with a sideways and an upward part: the platform seen to jerk. The pace of the body is what it covered over the tenth of a second before the last
// step: the last step is the one that met whatever began the crossing (the line, a rider's foot), and the displacement it made is part of what it met.
//
// Narrow: only a body that has a move target, while it is simulated. A body with none (a thrown ball, a vehicle) is reported as it was, by its last step.
//

using System;

namespace Halcyon.Physics
{
    public partial class JoltPrim
    {
        /// <summary>The steps of position kept: the newest is left out of the pace, and the seven intervals of a step before it are about a tenth of a second, the period of the script that sets a move target ten times a second.</summary>
        private const int PACE_SAMPLES = 9;

        private LibreMetaverse.Vector3[] _paceAt;
        private float[] _paceTime;
        private int _paceNext;
        private int _paceCount;
        private float _paceClock;

        /// <summary>Notes where the body is after a step, while it has a move target (the record starts again when it has none, and while the body is not in the world).</summary>
        private void RecordPace(float timeStep)
        {
            bool held;
            lock (_properties) held = _properties.MoveTargetTau != 0.0f;
            if (!held)
            {
                _paceCount = 0;
                return;
            }

            if (_paceAt == null)
            {
                _paceAt = new LibreMetaverse.Vector3[PACE_SAMPLES];
                _paceTime = new float[PACE_SAMPLES];
            }

            _paceClock += timeStep;
            _paceAt[_paceNext] = _position;
            _paceTime[_paceNext] = _paceClock;
            _paceNext = (_paceNext + 1) % PACE_SAMPLES;
            if (_paceCount < PACE_SAMPLES) _paceCount++;
        }

        /// <summary>The velocity the body covered its positions at, from the oldest of the steps kept to the one before the newest; false when it has not been held by a move target for the steps needed.</summary>
        internal bool TryMeasurePace(out LibreMetaverse.Vector3 pace)
        {
            pace = LibreMetaverse.Vector3.Zero;
            if (_paceAt == null || _paceCount < PACE_SAMPLES) return false;

            int newest = (_paceNext + PACE_SAMPLES - 2) % PACE_SAMPLES, oldest = _paceNext;
            float span = _paceTime[newest] - _paceTime[oldest];
            if (!(span > 0.05f)) return false;

            pace = (_paceAt[newest] - _paceAt[oldest]) / span;
            return true;
        }

        /// <summary>The body is suspended (a crossing): what it reports from now is its pace, when it has one, and not the reading of its last step.</summary>
        private void ReportThePaceWhileSuspended()
        {
            lock (_terseConsistencyLock)
            {
                if (!TryMeasurePace(out LibreMetaverse.Vector3 pace)) return;

                _velocity = pace;
                _acceleration = LibreMetaverse.Vector3.Zero;
            }
        }
    }
}
