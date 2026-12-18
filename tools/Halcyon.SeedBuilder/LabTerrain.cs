using System;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>What a point of ground is, for the plants: the classes of the grove.</summary>
    public enum GroundClass
    {
        Land,
        Slope,
        Beach,
        ShallowWater,
        Highest,
        WaterLine,
        Pond,
    }

    /// <summary>
    /// The ground of the map lab (brief 107). Heights are metres, region-local, <c>[x, y]</c> with x to the east and y to the north, one sample a metre.
    /// <list type="bullet">
    /// <item><b>The scene ground</b> (<see cref="SceneGround"/>): level land at <see cref="Land"/> with a hill, a bump and a dip under the tower field, and a pond with a beach, all kept at least 20 m from every edge, so that
    /// where two regions meet both are flat and the same height. Regions 02, 03, 07, 08 and the block share it, so the shared scene stands on the same ground in each.</item>
    /// <item><b>The seams of the block</b> (<see cref="SeamOffset"/>): along every shared boundary the raised side is lifted by a function of the position along the boundary: nothing (a delta of 0 m), 5 m, and
    /// <see cref="CliffHeight"/> m (a cliff), each over a stretch of at least 40 m, falling off over <see cref="SeamFalloff"/> m away from the boundary; which side is raised alternates from one boundary to the next.</item>
    /// <item><b>The water seam</b> (<see cref="WaterHollows"/>): two hollows on the boundary of 05 and 09, which have different water heights, one wet in 05 and dry in 09 and one the other way.</item>
    /// <item><b>Region 01</b> (<see cref="Terrain01"/>): terrain extremes, nothing else.</item>
    /// </list>
    /// </summary>
    public static class LabTerrain
    {
        /// <summary>A region is this many metres on a side.</summary>
        public const int Size = TerrainModel.Size;

        /// <summary>The level land of the scene ground, in metres.</summary>
        public const double Land = 32.0;

        /// <summary>The water height of every lab region that does not say otherwise (the region default).</summary>
        public const double DefaultWater = 20.0;

        /// <summary>How much higher the raised side of a seam is on the cliff stretch.</summary>
        public const double CliffHeight = 110.0;

        /// <summary>The delta of the middle stretch of a seam.</summary>
        public const double SeamStep = 5.0;

        /// <summary>The distance from the boundary over which a seam's lift falls to nothing, in metres.</summary>
        public const double SeamFalloff = 24.0;

        // A feature of the scene ground: centre (region-local), radius, and the height it adds at the centre (negative digs).
        private readonly record struct Feature(double X, double Y, double Radius, double Height);

        private static readonly Feature[] SceneFeatures =
        {
            // The hill, north-east: a slope up to 62 m, 0.34 m of height for each metre at the steepest.
            new Feature(190, 196, 44, 30),
            // Under the tower field, north-west: a bump and a dip beside it, so the towers stand at different heights.
            new Feature(70, 185, 38, 12),
            new Feature(118, 176, 30, -9),
            // The pond, south-east: a hollow that holds water (the bottom is 6 m), with a beach where its slope crosses the water height.
            new Feature(176, 76, 52, -26),
        };

        /// <summary>The height of the scene ground at (<paramref name="x"/>, <paramref name="y"/>), region-local.</summary>
        public static double SceneGround(double x, double y)
        {
            double height = Land;
            foreach (Feature f in SceneFeatures)
                height += Bump(f, x, y);
            return height;
        }

        private static double Bump(Feature f, double x, double y)
        {
            double dx = x - f.X, dy = y - f.Y;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            return distance < f.Radius ? f.Height * 0.5 * (1.0 + Math.Cos(Math.PI * distance / f.Radius)) : 0.0;
        }

        // ---- the seams ---------------------------------------------------------------------------------------

        /// <summary>The lift along a seam at the distance <paramref name="t"/> from the boundary's start: 0 up to 56, 5 from 64 to 104, <see cref="CliffHeight"/> from 112 to 160, 0 from 168 (smooth steps between).</summary>
        public static double SeamPattern(double t)
        {
            if (t <= 56) return 0.0;
            if (t < 64) return SeamStep * Smooth((t - 56) / 8);
            if (t <= 104) return SeamStep;
            if (t < 112) return SeamStep + (CliffHeight - SeamStep) * Smooth((t - 104) / 8);
            if (t <= 160) return CliffHeight;
            if (t < 168) return CliffHeight * (1.0 - Smooth((t - 160) / 8));
            return 0.0;
        }

        private static double Smooth(double u)
        {
            return u * u * (3.0 - 2.0 * u);
        }

        private static double Falloff(double distance)
        {
            return distance >= SeamFalloff ? 0.0 : 0.5 * (1.0 + Math.Cos(Math.PI * distance / SeamFalloff));
        }

        /// <summary>
        /// True when, of the two regions that share a boundary, <paramref name="region"/> is the raised side. Along a boundary between columns <c>i</c> and <c>i + 1</c> in row <c>j</c> the east side is raised when
        /// <c>i + j</c> is even; along the boundary between the rows of a column <c>i</c> the north side is raised when <c>i</c> is even.
        /// </summary>
        public static bool IsRaised(LabRegion region, LabSide side)
        {
            LabRegion other = LabWorld.Neighbour(region, side);
            if (other == null)
                return false;

            int column = Math.Min(region.CellX, other.CellX) - 1020;
            int row = Math.Min(region.CellY, other.CellY) - 1000;
            if (side == LabSide.East || side == LabSide.West)
            {
                bool eastRaised = (column + row) % 2 == 0;
                return side == LabSide.West ? eastRaised : !eastRaised;
            }

            bool northRaised = column % 2 == 0;
            return side == LabSide.South ? northRaised : !northRaised;
        }

        /// <summary>The lift of <paramref name="region"/>'s ground at (<paramref name="x"/>, <paramref name="y"/>) from the seams on its sides.</summary>
        public static double SeamOffset(LabRegion region, double x, double y)
        {
            double total = 0.0;
            foreach (LabSide side in LabSides.All)
            {
                if (!IsRaised(region, side))
                    continue;

                switch (side)
                {
                    case LabSide.West: total += SeamPattern(y) * Falloff(x); break;
                    case LabSide.East: total += SeamPattern(y) * Falloff(Size - 1 - x); break;
                    case LabSide.South: total += SeamPattern(x) * Falloff(y); break;
                    default: total += SeamPattern(x) * Falloff(Size - 1 - y); break;
                }
            }
            return total;
        }

        // ---- the water seam ----------------------------------------------------------------------------------

        /// <summary>The water height of region 09 (the offline one): 30 m, where its neighbour 05 has the default 20 m.</summary>
        public const double HighWater = 30.0;

        /// <summary>A hollow of the water seam: the region, its centre, its radius, and the depth of its bottom below <see cref="Land"/>.</summary>
        public readonly record struct Hollow(int Number, double X, double Y, double Radius, double Depth);

        /// <summary>
        /// The two hollows on the boundary of 05 and 09: one at the east edge of 05 (below 05's water height of 20 m, and the ground at the same place on 09's side is dry, 32 m against 09's 30 m of water), and one at
        /// the west edge of 09 (below 09's 30 m, and the ground on 05's side is dry).
        /// </summary>
        public static readonly Hollow[] WaterHollows =
        {
            new Hollow(0x05, 252, 190, 20, 24),
            new Hollow(0x09, 4, 232, 16, 24),
        };

        private static double HollowDepth(LabRegion region, double x, double y)
        {
            double total = 0.0;
            foreach (Hollow h in WaterHollows)
            {
                if (h.Number != region.Number)
                    continue;
                double dx = x - h.X, dy = y - h.Y;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                if (distance < h.Radius)
                    total -= h.Depth * 0.5 * (1.0 + Math.Cos(Math.PI * distance / h.Radius));
            }
            return total;
        }

        /// <summary>The water height of a lab region: 40 m in 01, 30 m in 09, 20 m in every other (0d too).</summary>
        public static double WaterOf(LabRegion region)
        {
            return region.Number == 0x01 ? Water01 : region.Number == 0x09 ? HighWater : DefaultWater;
        }

        // ---- the heights -------------------------------------------------------------------------------------

        /// <summary>The height of a region's ground at a sample.</summary>
        public static double HeightAt(LabRegion region, int x, int y)
        {
            if (region.Number == 0x01)
                return Terrain01(x, y);
            if (region.Number == 0x0c)
                return TerrainMotion(x, y);
            if (region.Number == 0x0d)
                return TerrainPbr(x, y);

            double height = SceneGround(x, y);
            if (region.Group == LabGroup.Block)
                height += SeamOffset(region, x, y) + HollowDepth(region, x, y);
            return height;
        }

        /// <summary>The height field of a region, as the archive writes it.</summary>
        public static float[,] Heights(LabRegion region)
        {
            float[,] heights = new float[Size, Size];
            for (int x = 0; x < Size; x++)
                for (int y = 0; y < Size; y++)
                    heights[x, y] = (float)HeightAt(region, x, y);
            return heights;
        }

        /// <summary>The ground under (<paramref name="x"/>, <paramref name="y"/>) in region-local metres, by bilinear interpolation between the samples (the position is clamped to the region).</summary>
        public static double GroundAt(float[,] heights, double x, double y)
        {
            x = Math.Max(0.0, Math.Min(Size - 1.0, x));
            y = Math.Max(0.0, Math.Min(Size - 1.0, y));
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            int x1 = Math.Min(Size - 1, x0 + 1), y1 = Math.Min(Size - 1, y0 + 1);
            double fx = x - x0, fy = y - y0;
            double a = heights[x0, y0] * (1 - fx) + heights[x1, y0] * fx;
            double b = heights[x0, y1] * (1 - fx) + heights[x1, y1] * fx;
            return a * (1 - fy) + b * fy;
        }

        /// <summary>The lowest sample of a rectangle of the region (inclusive, clamped).</summary>
        public static double LowestIn(float[,] heights, double x0, double x1, double y0, double y1)
        {
            double lowest = double.MaxValue;
            for (int x = (int)Math.Max(0, Math.Floor(x0)); x <= (int)Math.Min(Size - 1, Math.Ceiling(x1)); x++)
                for (int y = (int)Math.Max(0, Math.Floor(y0)); y <= (int)Math.Min(Size - 1, Math.Ceiling(y1)); y++)
                    lowest = Math.Min(lowest, heights[x, y]);
            return lowest;
        }

        // ---- region 01 ---------------------------------------------------------------------------------------

        /// <summary>The water height of region 01 (the default is 20).</summary>
        public const double Water01 = 40.0;

        /// <summary>The level of the plain of region 01 between the features: 4 m under the water height.</summary>
        public const double Plain01 = 36.0;

        /// <summary>The height of the peak of region 01, in metres. The archive loader (RAW32), the terrain channel and the region database (a double) refuse no finite height; this is the highest the lab writes.</summary>
        public const double Peak01 = 500.0;

        /// <summary>The pit's floor: 0 m.</summary>
        public const double Pit01 = 0.0;

        /// <summary>The mesa of region 01: a flat top at <see cref="MesaTop01"/> with walls from sample to sample (a cliff of <c>MesaTop01 - Plain01</c> = 114 m).</summary>
        public const double MesaTop01 = 150.0;

        /// <summary>The flat area at 25 m.</summary>
        public const double Flat01 = 25.0;

        // The features of region 01, region-local metres. The waterline plateaus are 32 m square at exactly the water height and 0.01 m above and below it; the noise is 1 m on cells of 2 m.
        public static readonly (double X0, double X1, double Y0, double Y1) PlateauWater01 = (8, 40, 8, 40);
        public static readonly (double X0, double X1, double Y0, double Y1) PlateauAbove01 = (48, 80, 8, 40);
        public static readonly (double X0, double X1, double Y0, double Y1) PlateauBelow01 = (88, 120, 8, 40);
        public static readonly (double X0, double X1, double Y0, double Y1) FlatArea01 = (128, 160, 8, 40);
        public static readonly (double X0, double X1, double Y0, double Y1) Mesa01 = (40, 100, 60, 120);
        public static readonly (double X0, double X1, double Y0, double Y1) Noise01 = (8, 248, 150, 170);
        public static readonly (double X0, double X1, double Y0, double Y1) Slope01 = (8, 248, 180, 230);
        public static readonly (double X, double Y, double OuterRadius, double FloorRadius) PitCentre01 = (200, 24, 22, 8);
        public static readonly (double X, double Y, double Radius) PeakCentre01 = (224, 100, 30);

        /// <summary>The slope: from <see cref="Water01"/> at its west end to 100 m at its east end, in a straight line.</summary>
        public const double SlopeTop01 = 100.0;

        /// <summary>The noise's mean height and its amplitude (the peak to peak, 1 m).</summary>
        public const double NoiseMean01 = 30.0, NoiseAmplitude01 = 1.0;

        private static bool In((double X0, double X1, double Y0, double Y1) r, double x, double y)
        {
            return x >= r.X0 && x < r.X1 && y >= r.Y0 && y < r.Y1;
        }

        /// <summary>A fixed pseudo-random number in [0, 1) for a noise cell (a hash of its two indexes, the same on every machine).</summary>
        public static double NoiseCell(int cellX, int cellY)
        {
            unchecked
            {
                uint h = (uint)cellX * 374761393u + (uint)cellY * 668265263u + 0x9E3779B9u;
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFF) / (double)0x1000000;
            }
        }

        private static double Terrain01(int x, int y)
        {
            if (In(PlateauWater01, x, y)) return Water01;
            if (In(PlateauAbove01, x, y)) return Water01 + 0.01;
            if (In(PlateauBelow01, x, y)) return Water01 - 0.01;
            if (In(FlatArea01, x, y)) return Flat01;
            if (In(Mesa01, x, y)) return MesaTop01;
            if (In(Noise01, x, y)) return NoiseMean01 - NoiseAmplitude01 / 2 + NoiseAmplitude01 * NoiseCell(x / 2, y / 2);
            if (In(Slope01, x, y)) return Water01 + (SlopeTop01 - Water01) * (x - Slope01.X0) / (Slope01.X1 - Slope01.X0);

            double pitDistance = Math.Sqrt((x - PitCentre01.X) * (x - PitCentre01.X) + (y - PitCentre01.Y) * (y - PitCentre01.Y));
            if (pitDistance < PitCentre01.OuterRadius)
            {
                if (pitDistance <= PitCentre01.FloorRadius)
                    return Pit01;
                double u = (pitDistance - PitCentre01.FloorRadius) / (PitCentre01.OuterRadius - PitCentre01.FloorRadius);
                return Pit01 + (Plain01 - Pit01) * Smooth(u);
            }

            double peakDistance = Math.Sqrt((x - PeakCentre01.X) * (x - PeakCentre01.X) + (y - PeakCentre01.Y) * (y - PeakCentre01.Y));
            if (peakDistance < PeakCentre01.Radius)
                return Plain01 + (Peak01 - Plain01) * 0.5 * (1.0 + Math.Cos(Math.PI * peakDistance / PeakCentre01.Radius));

            return Plain01;
        }

        // ---- the motion region (0c) ------------------------------------------------------------------------------

        /// <summary>The level of the motion region's plain, in metres: 4 m above the default water height, so the ground never reaches the water.</summary>
        public const double PlainMotion = 24.0;

        /// <summary>The motion region's hill: centre (region-local), radius and height. The ground vehicle climbs it and the walking bots walk over it; the steepest slope is under 0.35 (19 degrees).</summary>
        public static readonly (double X, double Y, double Radius, double Height) HillMotion = (190, 60, 55, 12);

        /// <summary>The swell of the plain: 1.5 m up and down over about 250 m, so that nothing is flat and nothing is steep.</summary>
        public const double SwellMotion = 1.5;

        /// <summary>The ground of the motion region: a gentle swell and one hill, nothing else.</summary>
        public static double TerrainMotion(double x, double y)
        {
            double height = PlainMotion + SwellMotion * Math.Sin(x / 40.0) * Math.Cos(y / 50.0);
            height += Bump(new Feature(HillMotion.X, HillMotion.Y, HillMotion.Radius, HillMotion.Height), x, y);
            return height;
        }

        // ---- the textured PBR terrain region (0d) -----------------------------------------------------------------

        /// <summary>The PBR terrain region's ground at its south-west corner, and how much it rises to the north-east corner, in metres.</summary>
        public const double LowPbr = 23.0, RisePbr = 44.0;

        /// <summary>The hills on the rise: 3 m up and down.</summary>
        public const double HillsPbr = 3.0;

        /// <summary>
        /// The ground of the PBR terrain region: a smooth rise from 23 m in the south-west to about 69 m in the north-east, with low hills on it, so that the four height bands of a new region's terrain
        /// (a start height of 10 m and a range of 60 m, so 10 m to 70 m) all show above the water (20 m). The steepest slope is about 0.3.
        /// </summary>
        public static double TerrainPbr(double x, double y)
        {
            double t = Math.Max(0.0, Math.Min(1.0, (x + y) / (2.0 * (Size - 1))));
            double rise = t * t * (3.0 - 2.0 * t);
            return LowPbr + RisePbr * rise + HillsPbr * Math.Sin(x / 23.0) * Math.Cos(y / 29.0);
        }

        // ---- classes of ground (for the plants) ----------------------------------------------------------------

        /// <summary>The steepest rise of the ground in the 3 by 3 samples around a point, in metres per metre.</summary>
        public static double SlopeAt(float[,] heights, int x, int y)
        {
            double steepest = 0.0;
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = Math.Max(0, Math.Min(Size - 1, x + dx)), ny = Math.Max(0, Math.Min(Size - 1, y + dy));
                    double run = Math.Sqrt(dx * dx + dy * dy);
                    steepest = Math.Max(steepest, Math.Abs(heights[nx, ny] - heights[x, y]) / run);
                }
            return steepest;
        }
    }
}
