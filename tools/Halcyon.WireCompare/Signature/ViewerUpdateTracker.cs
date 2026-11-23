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
        private long _currentSeq = -1;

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
                r.StartsOrigin = true;
                return r;
            }

            if (e.Correction > ViewerUpdateRecord.SnapMetres)
            {
                r.Snap = true;
                _origin = null;
                return r;
            }

            r.Position = Relative(e.Position, _origin);
            r.Predicted = Relative(e.Predicted, _origin);
            r.Correction = e.Correction;
            return r;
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
            // Positions of a region are a few hundred metres; the viewer reports a position in a region frame or a parent's, and nothing beyond a million.
            const double Limit = ViewerUpdateJson.MaxMagnitude;
            return e.RegionSeq >= 0 && e.RegionSeq <= ViewerUpdateRecord.MaxRegionSeq
                && Math.Abs(e.PacketId) < (1L << 40)
                && double.IsFinite(e.TimeDilation) && double.IsFinite(e.Correction) && Math.Abs(e.Correction) <= Limit
                && (e.Stale || (Vector(e.Position, 3, Limit) && Vector(e.Predicted, 3, Limit)))
                && (e.Stale || (Vector(e.Velocity, 3, Limit) && Vector(e.Acceleration, 3, Limit) && Vector(e.Rotation, 4, Limit)));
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
