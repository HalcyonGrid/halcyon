using System;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// The land of the two test regions, as one height field over the two of them side by side (columns 0 and 1; the second region's west edge is the first one's east edge; the field goes on in every direction, for the regions the crossing harness puts beside region A), so that the heights match
    /// along the seam by construction: A's heights at x = 255 and B's at x = 0 are one metre apart on the same smooth surface. Land is 25 m, water is 20 m (the region's default water height, so the
    /// archive carries no region settings). Every feature is a raised-cosine bump with a finite radius, so that the ground is exactly 25 m wherever no feature reaches: the build area of region A,
    /// and the places the stations stand on, are flat.
    /// </summary>
    public static class TerrainModel
    {
        /// <summary>A region is this many metres (and heights) on a side.</summary>
        public const int Size = 256;

        /// <summary>The level land is made at, in metres.</summary>
        public const double Land = 25.0;

        /// <summary>The water height (the region default), in metres.</summary>
        public const double Water = 20.0;

        /// <summary>
        /// The flat build area of region A, kept clear of objects: x from 150 to 230 and y from 20 to 100, 80 m by 80 m, at exactly <see cref="Land"/>.
        /// </summary>
        public const double BuildMinX = 150, BuildMaxX = 230, BuildMinY = 20, BuildMaxY = 100;

        /// <summary>
        /// The flat walk field of region B (column 1), kept clear of everything but the field's own objects: x from 104 to 204 and y from 104 to 156, at exactly <see cref="Land"/> (the pond and the hill of B stay clear of it).
        /// </summary>
        public const double FieldMinX = 104, FieldMaxX = 204, FieldMinY = 104, FieldMaxY = 156;

        /// <summary>
        /// The trench under the border path at the seam (brief 58): a rectangular dig in global metres, centred on the border (x = 256) and on the path (y = 128), with a flat floor
        /// <see cref="TrenchDepth"/> below the land: floor x 248 to 264 (8 m each side of the border) and y 118 to 138 (10 m each side of the path). The north, south and east edges are softened over
        /// <see cref="TrenchRim"/> m (a raised cosine: steep, on purpose, so that a fallen avatar sees a wall); the west end is a walk-out ramp <see cref="TrenchRamp"/> m long (a smoothstep, at most 0.4 m of
        /// rise for each metre). The floor is at 20 m, the region's water height. The dig is one function of the global x, so that the seam still matches by construction.
        /// </summary>
        public const double TrenchMinX = 248, TrenchMaxX = 264, TrenchMinY = 118, TrenchMaxY = 138, TrenchDepth = 5, TrenchRim = 3, TrenchRamp = 20;

        // How much of the trench's depth there is at (gx, y): 1 on the floor, 0 outside.
        private static double TrenchShare(double gx, double y)
        {
            double along;
            if (gx >= TrenchMinX && gx <= TrenchMaxX)
                along = 1.0;
            else if (gx < TrenchMinX)
            {
                double t = (TrenchMinX - gx) / TrenchRamp;
                along = t >= 1.0 ? 0.0 : 1.0 - t * t * (3.0 - 2.0 * t);
            }
            else
                along = RimShare(gx - TrenchMaxX);

            double across;
            if (y >= TrenchMinY && y <= TrenchMaxY)
                across = 1.0;
            else
                across = RimShare(y < TrenchMinY ? TrenchMinY - y : y - TrenchMaxY);

            return along * across;
        }

        private static double RimShare(double distance)
        {
            return distance >= TrenchRim ? 0.0 : 0.5 * (1.0 + Math.Cos(Math.PI * distance / TrenchRim));
        }

        // A feature: centre (global metres), radius, and the height it adds at the centre (negative digs).
        private readonly record struct Feature(double X, double Y, double Radius, double Height);

        private static readonly Feature[] Features =
        {
            // A's beach: the south-west corner slopes down below the water (the shore is about 47 m from the corner), 0.17 m of height per metre at the steepest.
            new Feature(0, 0, 95, -10),
            // A's hill, north-west: a slope up to 41 m, 0.46 m per metre at the steepest.
            new Feature(50, 200, 55, 16),
            // A low ridge that runs across the seam in the north (its centre is on the border): the ground the border path does not cross, for a walk over the seam.
            new Feature(256, 215, 30, 5),
            // B's pond: a hollow that holds water, in the south-east of B.
            new Feature(400, 70, 30, -8),
            // B's hill, in the north-east.
            new Feature(460, 200, 40, 10),
        };

        /// <summary>The height, in metres, of the ground at (<paramref name="x"/>, <paramref name="y"/>) of the region in <paramref name="column"/> (0 is region A, 1 is region B) of the row of region A and B.</summary>
        public static double HeightAt(int column, double x, double y)
        {
            return HeightAt(column, 0, x, y);
        }

        /// <summary>
        /// The height of the ground at (<paramref name="x"/>, <paramref name="y"/>) of the region in <paramref name="column"/> and <paramref name="row"/> of the one height field (column 0 row 0 is region A, column 1 is region B, column -1 is the region west of A, row 1 the one
        /// north of it and row -1 the one south: the earlier neighbours of the crossing harness, brief 123 item A9). The field is defined everywhere, so the ground of a region beside A is continuous with A's at the shared edge by construction, and the features
        /// that reach A's edges (the beach at the south-west corner, the hill in the north-west) go on into the neighbour.
        /// </summary>
        public static double HeightAt(int column, int row, double x, double y)
        {
            // The walk field is level by construction: no feature of the land is allowed to reach it, whatever the features become.
            if (column == 1 && row == 0 && x >= FieldMinX && x <= FieldMaxX && y >= FieldMinY && y <= FieldMaxY)
                return Land;

            double gx = column * (double)Size + x;
            double gy = row * (double)Size + y;
            double height = Land;
            foreach (Feature feature in Features)
            {
                double dx = gx - feature.X;
                double dy = gy - feature.Y;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                if (distance < feature.Radius)
                    height += feature.Height * 0.5 * (1.0 + Math.Cos(Math.PI * distance / feature.Radius));
            }
            return height - TrenchDepth * TrenchShare(gx, gy);
        }

        /// <summary>The height field of a region, <c>[x, y]</c> with x to the east and y to the north, one value per metre.</summary>
        public static float[,] Heights(int column, int row = 0)
        {
            float[,] heights = new float[Size, Size];
            for (int x = 0; x < Size; x++)
                for (int y = 0; y < Size; y++)
                    heights[x, y] = (float)HeightAt(column, row, x, y);
            return heights;
        }

        /// <summary>True when (<paramref name="x"/>, <paramref name="y"/>) of region A is inside the build area.</summary>
        public static bool InBuildArea(double x, double y)
        {
            return x >= BuildMinX && x <= BuildMaxX && y >= BuildMinY && y <= BuildMaxY;
        }
    }
}
