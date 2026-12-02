using System;

namespace Halcyon.Physics
{
    /// <summary>
    /// How often the air model's forces are applied (ADR physics/0007 item 6, "the load cadence"): every 1, 2, 4 or 8 steps, as an impulse of that many steps. The interval doubles when the physics frame
    /// overruns its budget and halves when there is room again.
    /// <para>
    /// The rule: the physics thread reports how long each simulate took; every <see cref="WindowFrames"/> frames (about a second) the mean of the window is judged. A mean above the budget
    /// (<see cref="BudgetMilliseconds"/>, the step's own 15 ms: the frame can no longer keep the step's cadence) doubles the interval, up to 8; a mean under half the budget halves it, down to 1. The gap between
    /// the two (a mean from 7.5 to 15 ms changes nothing) is the hysteresis: halving the interval doubles the air's own cost, which is at most 1.8 ms for a thousand bodies (brief 79a), so a frame that was under
    /// half its budget cannot overrun after it. Measured in brief 79c: see docs/physics-validation.md.
    /// </para>
    /// </summary>
    internal sealed class AirCadence
    {
        public const int MinInterval = 1;
        public const int MaxInterval = 8;

        /// <summary>Frames in one judging window: 66 steps of 15 ms, about a second.</summary>
        public const int WindowFrames = 66;

        /// <summary>The step's own length, ms: a frame that takes longer cannot keep the step's cadence (the physics heartbeat dilates time past 1.9 steps).</summary>
        public const double BudgetMilliseconds = JoltScene.TIMESTEP;

        private int _interval = MinInterval;
        private double _sum;
        private int _frames;

        /// <summary>The interval in use now: 1, 2, 4 or 8 steps.</summary>
        public int Interval
        {
            get { return System.Threading.Volatile.Read(ref _interval); }
        }

        /// <summary>When set (tests), the interval does not change by itself.</summary>
        public bool Pinned { get; set; }

        /// <summary>Holds the interval at a value (1, 2, 4 or 8) and stops it changing, for tests.</summary>
        public void Pin(int interval)
        {
            if (interval != 1 && interval != 2 && interval != 4 && interval != 8) throw new ArgumentOutOfRangeException(nameof(interval));
            Pinned = true;
            System.Threading.Volatile.Write(ref _interval, interval);
        }

        /// <summary>Reports one simulate's duration, ms. At the end of a window the interval may change.</summary>
        public void Observe(double frameMilliseconds)
        {
            _sum += frameMilliseconds;
            if (++_frames < WindowFrames) return;

            double mean = _sum / _frames;
            _sum = 0;
            _frames = 0;
            if (Pinned) return;

            int interval = _interval;
            if (mean > BudgetMilliseconds && interval < MaxInterval) interval *= 2;
            else if (mean < BudgetMilliseconds / 2 && interval > MinInterval) interval /= 2;

            System.Threading.Volatile.Write(ref _interval, interval);
        }
    }
}
