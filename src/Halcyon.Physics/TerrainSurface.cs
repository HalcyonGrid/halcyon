using System;
using System.Collections.Generic;
using System.Numerics;

namespace Halcyon.Physics
{
    /// <summary>
    /// The top of the ground as the physics has it: the heights of the terrain's height field as Jolt stored them (it rounds them a little), and the two flat triangles of each 1 m cell, split along the
    /// diagonal from the south-west corner to the north-east one. Below it is inside the ground, at any depth. The field ends <see cref="JoltWorld.TerrainApron"/> metres outside the region, and past its
    /// end there is no ground.
    /// </summary>
    internal sealed class TerrainSurface
    {
        private readonly float[] _heights;   // [row (x) * _size + column (y)]
        private readonly int _size;
        private readonly int _origin;

        /// <param name="heights">The heights of the field's samples, <paramref name="size"/> of them along world y for each metre of world x.</param>
        /// <param name="origin">The world coordinate, on both axes, of the first sample.</param>
        public TerrainSurface(float[] heights, int size, int origin)
        {
            _heights = heights;
            _size = size;
            _origin = origin;

            Highest = float.MinValue;
            foreach (float height in heights) Highest = Math.Max(Highest, height);
        }

        /// <summary>The highest point of the whole field.</summary>
        public float Highest { get; }

        private float Sample(int x, int y)
        {
            return _heights[x * _size + y];
        }

        /// <summary>The ground's height at a point, or false where there is no ground.</summary>
        public bool TryGetHeight(float x, float y, out float height)
        {
            Vector3 normal;
            return TryGetHeight(x, y, out height, out normal);
        }

        /// <summary>The ground's height and its normal at a point, or false where there is no ground.</summary>
        public bool TryGetHeight(float x, float y, out float height, out Vector3 normal)
        {
            height = 0f;
            normal = Vector3.UnitZ;

            float along = x - _origin, across = y - _origin;
            if (!(along >= 0f && across >= 0f && along <= _size - 1 && across <= _size - 1)) return false;

            int column = Math.Min((int)along, _size - 2), row = Math.Min((int)across, _size - 2);
            float dx, dy, corner = Plane(column, row, along - column >= across - row, out dx, out dy);
            height = corner + dx * (along - column) + dy * (across - row);
            normal = Vector3.Normalize(new Vector3(-dx, -dy, 1f));
            return true;
        }

        /// <summary>One triangle of a cell: the height at the cell's south-west corner and the rise for each metre of x and of y.</summary>
        private float Plane(int x, int y, bool southEast, out float dx, out float dy)
        {
            float southWest = Sample(x, y), northEast = Sample(x + 1, y + 1);
            float other = southEast ? Sample(x + 1, y) : Sample(x, y + 1);
            dx = southEast ? other - southWest : northEast - other;
            dy = southEast ? northEast - other : other - southWest;
            return southWest;
        }

        /// <summary>
        /// Whether a point of a box may be deeper than <paramref name="allowed"/> in the ground, measured along the normal of a triangle under the box; false means that nothing inside the box is. Those
        /// normals are added to <paramref name="normals"/>, equal ones once, up to <paramref name="most"/> in all. A triangle is taken as the whole plane it lies in, so one that is named need not have anything under it.
        /// </summary>
        /// <param name="centre">The box's middle.</param>
        /// <param name="x">Its half extent along its own x axis, as a vector in the world; <paramref name="y"/> and <paramref name="z"/> the same.</param>
        public bool MayBeDeeperThan(float allowed, Vector3 centre, Vector3 x, Vector3 y, Vector3 z, int most, List<Vector3> normals)
        {
            Vector3 extents = Vector3.Abs(x) + Vector3.Abs(y) + Vector3.Abs(z);
            float bottom = centre.Z - extents.Z;
            if (bottom + allowed >= Highest) return false;

            bool may = false;

            int fromX = Math.Max((int)MathF.Floor(centre.X - extents.X - _origin), 0), toX = Math.Min((int)MathF.Floor(centre.X + extents.X - _origin), _size - 2);
            int fromY = Math.Max((int)MathF.Floor(centre.Y - extents.Y - _origin), 0), toY = Math.Min((int)MathF.Floor(centre.Y + extents.Y - _origin), _size - 2);

            for (int column = fromX; column <= toX; column++)
            {
                for (int row = fromY; row <= toY; row++)
                {
                    float highest = Math.Max(Math.Max(Sample(column, row), Sample(column + 1, row)), Math.Max(Sample(column, row + 1), Sample(column + 1, row + 1)));
                    if (bottom + allowed >= highest) continue;

                    for (int half = 0; half < 2; half++)
                    {
                        float dx, dy, corner = Plane(column, row, half == 0, out dx, out dy);
                        Vector3 up = new Vector3(-dx, -dy, 1f);
                        float length = up.Length();
                        float over = centre.Z - (corner + dx * (centre.X - _origin - column) + dy * (centre.Y - _origin - row));   // the centre's height over the plane, times length
                        float reach = MathF.Abs(Vector3.Dot(up, x)) + MathF.Abs(Vector3.Dot(up, y)) + MathF.Abs(Vector3.Dot(up, z));
                        if (reach - over <= allowed * length) continue;

                        may = true;
                        Vector3 normal = up / length;
                        bool known = false;
                        foreach (Vector3 each in normals) known |= Vector3.DistanceSquared(each, normal) < 1e-6f;
                        if (!known) normals.Add(normal);
                        if (normals.Count >= most) return true;
                    }
                }
            }

            return may;
        }
    }
}
