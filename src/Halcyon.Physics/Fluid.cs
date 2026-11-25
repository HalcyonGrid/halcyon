using System;
using System.Numerics;

namespace Halcyon.Physics
{
    /// <summary>
    /// A fluid as data (ADR physics/0007 item 4, reading h): its density, its dynamic viscosity, its surface (a point and a normal: below it, against the normal, is the fluid) and its velocity at a point.
    /// The buoyancy and drag code takes a <see cref="Fluid"/>; the region's water body makes one (<see cref="Seawater"/>), and no other code knows the sea's density or its height. Fresh water, if it
    /// ever comes, is another fluid, not another constant.
    /// </summary>
    internal readonly struct Fluid
    {
        /// <summary>Seawater's density, kg/m^3: 1024.75 at 20 C and a salinity of 35 g/kg (J&amp;E Hall, JEH-ES-02-006), used as 1025 (ADR physics/0007 item 1).</summary>
        public const float SeawaterDensity = 1025f;

        /// <summary>Seawater's dynamic viscosity, Pa s, at the same conditions. Carried in the data; the pressure drag of the model does not use it.</summary>
        public const float SeawaterViscosity = 1.08e-3f;

        /// <summary>The cells of the current field (16 by 16, 16 m each, row y, column x).</summary>
        private const int CELLS = 16;

        public readonly float Density;
        public readonly float Viscosity;
        public readonly Vector3 SurfacePoint;
        public readonly Vector3 SurfaceNormal;

        private readonly LibreMetaverse.Vector2[] _cells;

        public Fluid(float density, float viscosity, Vector3 surfacePoint, Vector3 surfaceNormal, LibreMetaverse.Vector2[] cells)
        {
            Density = density;
            Viscosity = viscosity;
            SurfacePoint = surfacePoint;
            SurfaceNormal = surfaceNormal;
            _cells = cells != null && cells.Length >= CELLS * CELLS ? cells : null;
        }

        /// <summary>The region's sea: salt water to the region's water height (a flat surface with the normal up), moved by the region's currents (null: still).</summary>
        public static Fluid Seawater(float waterHeight, LibreMetaverse.Vector2[] currents)
        {
            return new Fluid(SeawaterDensity, SeawaterViscosity, new Vector3(0f, 0f, waterHeight), Vector3.UnitZ, currents);
        }

        /// <summary>How far above the surface a point is (negative: in the fluid), m, along the normal.</summary>
        public float HeightAbove(Vector3 point)
        {
            return Vector3.Dot(point - SurfacePoint, SurfaceNormal);
        }

        public bool Contains(Vector3 point)
        {
            return HeightAbove(point) < 0f;
        }

        /// <summary>
        /// The fluid's velocity at a point, m/s: the bilinear interpolation of the four cells round it, as the vehicles' currents have always been read (the cell of 16 m a point is in, and the next one
        /// east and north). Zero where there is no field.
        /// </summary>
        public Vector3 VelocityAt(Vector3 point)
        {
            if (_cells == null) return Vector3.Zero;

            int x0 = Math.Clamp((int)point.X / CELLS, 0, CELLS - 1);
            int y0 = Math.Clamp((int)point.Y / CELLS, 0, CELLS - 1);
            int x1 = Math.Min(x0 + 1, CELLS - 1);
            int y1 = Math.Min(y0 + 1, CELLS - 1);
            float dx = (point.X - x0 * CELLS) / CELLS;
            float dy = (point.Y - y0 * CELLS) / CELLS;

            float w00 = (1f - dx) * (1f - dy), w10 = dx * (1f - dy), w01 = dy * (1f - dx), w11 = dx * dy;
            LibreMetaverse.Vector2 c00 = _cells[y0 * CELLS + x0], c10 = _cells[y0 * CELLS + x1], c01 = _cells[y1 * CELLS + x0], c11 = _cells[y1 * CELLS + x1];
            float vx = c00.X * w00 + c10.X * w10 + c01.X * w01 + c11.X * w11;
            float vy = c00.Y * w00 + c10.Y * w10 + c01.Y * w01 + c11.Y * w11;
            return new Vector3(vx, vy, 0f);
        }
    }
}
