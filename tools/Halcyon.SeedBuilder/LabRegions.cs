using System;
using System.Collections.Generic;
using System.Linq;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>Where a lab region stands: alone, or in the 3 x 2 block of mutually adjacent cells.</summary>
    public enum LabGroup
    {
        /// <summary>No other lab region within one cell, diagonals included.</summary>
        Isolated,

        /// <summary>One of the six regions of the block.</summary>
        Block,
    }

    /// <summary>One region of the map lab (handoff brief 107): the table row.</summary>
    /// <param name="Number">The lab number, 1 to 0x0d (written as two hex digits).</param>
    /// <param name="Name">The region's name.</param>
    /// <param name="CellX">The grid cell, x.</param>
    /// <param name="CellY">The grid cell, y.</param>
    /// <param name="Group">Isolated or in the block.</param>
    /// <param name="Purpose">What the region is for, as a fact about its content.</param>
    public sealed record LabRegion(int Number, string Name, int CellX, int CellY, LabGroup Group, string Purpose)
    {
        /// <summary>The number as two lower-case hex digits: <c>01</c>, <c>0b</c>.</summary>
        public string Hex { get { return Number.ToString("x2"); } }

        /// <summary>The region's UUID: <c>5d8a2c10-0000-4000-8000-0000000c00NN</c>.</summary>
        public UUID Id { get { return new UUID("5d8a2c10-0000-4000-8000-0000000c00" + Hex); } }

        /// <summary>The archive file, <c>lab-NN.oar</c>.</summary>
        public string ArchiveName { get { return "lab-" + Hex + ".oar"; } }

        /// <summary>The land file <c>[Startup] seed_land</c> reads, <c>lab-NN.land.json</c> (only 06, 07 and 08 have one).</summary>
        public string LandFileName { get { return "lab-" + Hex + ".land.json"; } }

        /// <summary>The Compose service (and the region file's name under <c>config/regions</c>), <c>region-lab-NN</c>.</summary>
        public string Service { get { return "region-lab-" + Hex; } }

        /// <summary>The region process's HTTP and UDP port: 9002 for lab 01, one more for each of the next (the seed world's regions have 9000 and 9001).</summary>
        public int HttpPort { get { return LabWorld.FirstHttpPort + OrderIndex; } }

        /// <summary>The region process's admin API port: 9704 for lab 01 (the user server has 9701, the seed world's regions 9702 and 9703).</summary>
        public int AdminPort { get { return LabWorld.FirstAdminPort + OrderIndex; } }

        // Lab 01 is index 0 ... lab 0d is 12: the order of the table below (by number), so that adding a region never moves another's port.
        private int OrderIndex { get { return Number - 1; } }

        /// <summary>The lab's cell offset of this region from the cell (<paramref name="x"/>, <paramref name="y"/>), in cells.</summary>
        public bool IsAt(int x, int y) { return CellX == x && CellY == y; }
    }

    /// <summary>The cell offsets and sides of a region's boundary, in the compass the whole lab uses: +x is east, +y is north.</summary>
    public enum LabSide
    {
        East,
        West,
        North,
        South,
    }

    public static class LabSides
    {
        public static readonly LabSide[] All = { LabSide.East, LabSide.West, LabSide.North, LabSide.South };

        public static int Dx(LabSide side) { return side == LabSide.East ? 1 : side == LabSide.West ? -1 : 0; }

        public static int Dy(LabSide side) { return side == LabSide.North ? 1 : side == LabSide.South ? -1 : 0; }

        public static LabSide Opposite(LabSide side)
        {
            switch (side)
            {
                case LabSide.East: return LabSide.West;
                case LabSide.West: return LabSide.East;
                case LabSide.North: return LabSide.South;
                default: return LabSide.North;
            }
        }
    }

    /// <summary>The lab's table, and what is computed from it.</summary>
    public static class LabWorld
    {
        /// <summary>The port of lab 01's region process; lab NN has this plus NN - 1.</summary>
        public const int FirstHttpPort = 9002;

        /// <summary>The admin API port of lab 01's region process; lab NN has this plus NN - 1.</summary>
        public const int FirstAdminPort = 9704;

        /// <summary>The name of the lab's manifest in the output directory.</summary>
        public const string ManifestName = "maplab-manifest.json";

        /// <summary>
        /// The thirteen regions. 01 to 03, 07, 08, 0c and 0d are isolated; 04, 05, 06, 09, 0a and 0b are the block: the cells x 1020 to 1022 and y 1000 and 1001, every one adjacent to every other.
        /// </summary>
        public static readonly IReadOnlyList<LabRegion> Regions = new[]
        {
            new LabRegion(0x01, "Map Lab Terrain", 1010, 1000, LabGroup.Isolated, "terrain and water only: no objects at all"),
            new LabRegion(0x02, "Map Lab Shapes", 1010, 1010, LabGroup.Isolated, "every primitive shape, size, altitude and linkset arrangement"),
            // The one name with text outside ASCII (an accented letter and an emoji): names are utf8mb4.
            new LabRegion(0x03, "Map Lab Matériaux \U0001F3A8", 1010, 1020, LabGroup.Isolated, "textures, transparency, glow, missing and broken assets"),
            new LabRegion(0x04, "Map Lab Night", 1020, 1000, LabGroup.Block, "block: the shared scene under a night environment, and 200 lamps"),
            new LabRegion(0x05, "Map Lab Fog", 1021, 1000, LabGroup.Block, "block: the shared scene under dense fog and murky water"),
            new LabRegion(0x06, "Map Lab Dusk", 1020, 1001, LabGroup.Block, "block: the shared scene under a dusk cycle whose highest sun is at 0.62 of the day"),
            new LabRegion(0x07, "Map Lab Parcels", 1020, 1010, LabGroup.Isolated, "isolated: the shared scene, the default region environment"),
            new LabRegion(0x08, "Map Lab Parcels Locked", 1030, 1010, LabGroup.Isolated, "isolated: the shared scene under the fog of region 05"),
            new LabRegion(0x09, "Map Lab Offline", 1022, 1000, LabGroup.Block, "block: the edge kit and the terrain; to be stopped cleanly (stage 3)"),
            new LabRegion(0x0a, "Map Lab Crashed", 1022, 1001, LabGroup.Block, "block: the edge kit and the terrain; to be killed (stage 3)"),
            new LabRegion(0x0b, "Map Lab Edge", 1021, 1001, LabGroup.Block, "block: the shared scene under the default environment; the middle of the block"),
            new LabRegion(0x0c, "Map Lab Motion", 1040, 1010, LabGroup.Isolated, "isolated: bots, vehicles and physical prims, all moving all the time, at altitudes from the ground to 200 m"),
            new LabRegion(0x0d, "Map Lab PBR Terrain", 1010, 1030, LabGroup.Isolated, "isolated: textured PBR terrain (four materials with generated textures, one with a normal map and an ORM texture, an override with a transform on slot 2) on gentle hills; no objects"),
        };

        /// <summary>The regions this build writes archives for: all thirteen.</summary>
        public static IReadOnlyList<LabRegion> Built { get { return Regions; } }

        /// <summary>The block's regions.</summary>
        public static IReadOnlyList<LabRegion> Block { get { return Regions.Where(r => r.Group == LabGroup.Block).ToArray(); } }

        public static LabRegion ByNumber(int number)
        {
            return Regions.Single(r => r.Number == number);
        }

        /// <summary>The lab region at a cell, or null.</summary>
        public static LabRegion At(int cellX, int cellY)
        {
            return Regions.FirstOrDefault(r => r.IsAt(cellX, cellY));
        }

        /// <summary>The neighbour on a side (a lab region whose cell is next to this one's), or null.</summary>
        public static LabRegion Neighbour(LabRegion region, LabSide side)
        {
            return At(region.CellX + LabSides.Dx(side), region.CellY + LabSides.Dy(side));
        }

        /// <summary>The lab regions within one cell of <paramref name="region"/>, diagonals included, not the region itself.</summary>
        public static IReadOnlyList<LabRegion> Surrounding(LabRegion region)
        {
            return Regions.Where(r => r != region && Math.Abs(r.CellX - region.CellX) <= 1 && Math.Abs(r.CellY - region.CellY) <= 1).ToArray();
        }

        /// <summary>The cells of the seed world's two regions (A at 1000, 1000 and B at 1001, 1000).</summary>
        public static readonly (int X, int Y)[] TestRegionCells = { (1000, 1000), (1001, 1000) };

        /// <summary>True when the cell is within one cell, diagonals included, of a test region.</summary>
        public static bool NearATestRegion(int cellX, int cellY)
        {
            return TestRegionCells.Any(c => Math.Abs(c.X - cellX) <= 1 && Math.Abs(c.Y - cellY) <= 1);
        }
    }
}
