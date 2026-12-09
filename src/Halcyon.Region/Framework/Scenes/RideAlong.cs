using System;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The constants of a standing rider's crossing with its ride (ADR 0050, handoff brief 63d-c). Numbers are chosen, not measured, and each is one constant: widening the reach later is this number and a deeper band,
    /// which a minor may do; narrowing it would take a behaviour away.
    /// </summary>
    public static class RideAlong
    {
        /// <summary>
        /// How far outside the region that holds it a riding avatar may be, in metres (ADR 0050 point 5): one land cell. The band of an access copy is as deep as this, in land cells (<see cref="BandDepth"/>).
        /// Nothing may assume the number is 4 or the band one cell deep.
        /// </summary>
        public const float Reach = 4f;

        /// <summary>The side of a land cell, in metres: the grain parcels have.</summary>
        public const float CellSize = 4f;

        /// <summary>The cells a land strip is: 256 m in cells.</summary>
        public const int CellsPerSide = 64;

        /// <summary>The depth of the band an access copy holds for a reach, in land cells: the reach rounded up to whole cells, at least one and at most the region's width.</summary>
        public static int BandDepth(float reach)
        {
            if (float.IsNaN(reach) || reach <= CellSize)
                return 1;
            int cells = (int)Math.Ceiling(Math.Min((double)reach, CellsPerSide * (double)CellSize) / CellSize);
            return Math.Min(Math.Max(cells, 1), CellsPerSide);
        }
    }
}
