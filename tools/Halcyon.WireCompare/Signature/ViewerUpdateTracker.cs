using System;
using System.Collections.Generic;

namespace Halcyon.WireCompare.Signature
{
    /// <summary>
    /// One <c>record</c> event of the viewer patch as it arrives (brief 57, FSTest version 1): absolute positions in the region's frame and the wall clock. It exists for the moment between the viewer's pipe and
    /// <see cref="ViewerUpdateTracker"/> and is never written anywhere.
    /// </summary>
    internal sealed class ViewerEvent
    {
        /// <summary>Microseconds since the Unix epoch.</summary>
        public double TimeMicros { get; set; }

        public long PacketId { get; set; }

        public long RegionSeq { get; set; }

        public bool Full { get; set; }

        public bool Stale { get; set; }

        public double[] Position { get; set; }

        public double[] Velocity { get; set; }

        public double[] Acceleration { get; set; }

        public double[] Rotation { get; set; }

        public double[] Predicted { get; set; }

        public double Correction { get; set; }

        public double TimeDilation { get; set; }
    }

    /// <summary>
    /// Turns the viewer's absolute events into the relative <see cref="ViewerUpdateRecord"/>s of the closed schema, **before anything is written** (the driver log holds only these): a stay begins with the first update the
    /// viewer applied, with every change of the circuit count and after a snap, and every position of the stay is written minus the stay's first position. Packet numbers are written relative to the first of their circuit count.
    /// An event that is not in the contract's shape (a number that is not finite, a vector of the wrong length, a magnitude no region holds) is dropped and counted, and changes nothing.
    /// </summary>
    internal sealed class ViewerUpdateTracker
    {
        private readonly Dictionary<long, long> _packetBases = new Dictionary<long, long>();
        private double[] _origin;
        private double[] _previous;
        private long _currentSeq = -1;

        // Bounds of what a region holds and an avatar does. An event beyond any of them is not in the contract's shape and is dropped, so that nothing a viewer sends can reach the line writer's limit.
        private const double PositionLimit = 20_000;
        private const double VelocityLimit = 2_000;
        private const double AccelerationLimit = 100_000;
        private const double RotationLimit = 10;
        private const double CorrectionLimit = 100_000;
        private const double MaxTimeDilation = 2;

        /// <summary>Events dropped because they were not in the contract's shape.</summary>
        public int Dropped { get; private set; }

        public ViewerUpdateRecord Next(ViewerEvent e)
        {
            ArgumentNullException.ThrowIfNull(e);
            if (!Valid(e))
            {
                Dropped++;
                return null;
            }

            if (!_packetBases.TryGetValue(e.RegionSeq, out long baseId))
            {
                _packetBases[e.RegionSeq] = baseId = e.PacketId;
            }

            ViewerUpdateRecord r = new ViewerUpdateRecord
            {
                RegionSeq = (int)e.RegionSeq,
                PacketId = e.PacketId - baseId,
                Full = e.Full,
                Stale = e.Stale,
                TimeDilation = e.TimeDilation,
            };
            if (e.Stale)
                return r;

            r.Velocity = Floats(e.Velocity);
            r.Acceleration = Floats(e.Acceleration);
            r.Rotation = Floats(e.Rotation);
            if (e.RegionSeq != _currentSeq)
            {
                // The positions of another circuit are in another region's frame: a new stay, and the prediction (the old frame's) is not a correction.
                _currentSeq = e.RegionSeq;
                _origin = null;
            }

            if (_origin == null)
            {
                _origin = e.Position;
                _previous = e.Position;
                r.StartsOrigin = true;
                return r;
            }

            // A correction or a move between two applied updates of more than a walk's worth is a change of frame (a seat, a local teleport, a crossing) and not a correction: it carries no number, because after a frame change the position is the
            // stay's own origin and the distance is where the avatar was (a seat near the region corner would otherwise write both), and the next update begins a stay.
            if (e.Correction > ViewerUpdateRecord.SnapMetres || Distance(e.Position, _previous) > ViewerUpdateRecord.SnapMetres)
            {
                r.Snap = true;
                _origin = null;
                _previous = null;
                return r;
            }

            _previous = e.Position;
            r.Position = Relative(e.Position, _origin);
            r.Predicted = Relative(e.Predicted, _origin);
            r.Correction = e.Correction;
            return r;
        }

        private static double Distance(double[] a, double[] b)
        {
            double dx = a[0] - b[0];
            double dy = a[1] - b[1];
            double dz = a[2] - b[2];
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        private static float[] Floats(double[] v)
        {
            float[] f = new float[v.Length];
            for (int i = 0; i < v.Length; i++)
                f[i] = (float)v[i];
            return f;
        }

        private static float[] Relative(double[] v, double[] origin)
        {
            return new[] { (float)(v[0] - origin[0]), (float)(v[1] - origin[1]), (float)(v[2] - origin[2]) };
        }

        private static bool Valid(ViewerEvent e)
        {
            return e.RegionSeq >= 0 && e.RegionSeq <= ViewerUpdateRecord.MaxRegionSeq
                && e.PacketId >= 0 && e.PacketId < (1L << 40)
                && double.IsFinite(e.TimeDilation) && e.TimeDilation >= 0 && e.TimeDilation <= MaxTimeDilation
                && double.IsFinite(e.Correction) && e.Correction >= 0 && e.Correction <= CorrectionLimit
                && (e.Stale || (Vector(e.Position, 3, PositionLimit) && Vector(e.Predicted, 3, PositionLimit)))
                && (e.Stale || (Vector(e.Velocity, 3, VelocityLimit) && Vector(e.Acceleration, 3, AccelerationLimit) && Vector(e.Rotation, 4, RotationLimit)));
        }

        private static bool Vector(double[] v, int count, double limit)
        {
            if (v == null || v.Length != count)
                return false;
            foreach (double x in v)
            {
                if (!double.IsFinite(x) || Math.Abs(x) > limit)
                    return false;
            }

            return true;
        }
    }
}
