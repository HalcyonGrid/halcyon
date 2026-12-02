using System;
using System.Numerics;

namespace Halcyon.Physics
{
    /// <summary>
    /// The region's wind and current fields: 16 by 16 cells of 16 m (row y, column x), each a horizontal velocity, read bilinearly from the four cells round a point exactly as the vehicles
    /// have always read them (<c>VehicleDynamics.BuildWindData</c>): the cell a point is in and the next one east and north, clamped at the last. One reading for the sea's currents and the
    /// air's wind (ADR physics/0007 items 4 and 6).
    /// </summary>
    internal static class CellField
    {
        public const int Cells = 16;

        /// <summary>The cell size, m.</summary>
        public const float CellSize = 16f;

        /// <summary>The index of the cell a point's coordinate is in (clamped to the field).</summary>
        public static int CellOf(float coordinate)
        {
            return Math.Clamp((int)coordinate / (int)CellSize, 0, Cells - 1);
        }

        /// <summary>
        /// The field's velocity at a point, m/s (vertical component zero): the bilinear interpolation of the four cells round it. Zero where there is no field.
        /// </summary>
        public static Vector3 Sample(LibreMetaverse.Vector2[] cells, Vector3 point)
        {
            if (cells == null || cells.Length < Cells * Cells) return Vector3.Zero;

            int x0 = CellOf(point.X);
            int y0 = CellOf(point.Y);
            int x1 = Math.Min(x0 + 1, Cells - 1);
            int y1 = Math.Min(y0 + 1, Cells - 1);
            float dx = (point.X - x0 * CellSize) / CellSize;
            float dy = (point.Y - y0 * CellSize) / CellSize;

            float w00 = (1f - dx) * (1f - dy), w10 = dx * (1f - dy), w01 = dy * (1f - dx), w11 = dx * dy;
            LibreMetaverse.Vector2 c00 = cells[y0 * Cells + x0], c10 = cells[y0 * Cells + x1], c01 = cells[y1 * Cells + x0], c11 = cells[y1 * Cells + x1];
            float vx = c00.X * w00 + c10.X * w10 + c01.X * w01 + c11.X * w11;
            float vy = c00.Y * w00 + c10.Y * w10 + c01.Y * w01 + c11.Y * w11;
            return new Vector3(vx, vy, 0f);
        }
    }
}
