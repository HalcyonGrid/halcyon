using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// The edge kit (brief 107): what the block's regions carry across their shared boundaries, built from the block's layout. A region is the owner of what it carries (the object's root is inside it); the
    /// manifest names the regions an object reaches. Items 1 to 3 and 5 to 9 of the brief are objects, item 4 (unequal terrain at the seams) is <see cref="LabTerrain"/>.
    /// <para>A position along a boundary is <c>t</c> metres from the south or west end, the depth <c>d</c> is metres inside the owner (negative: outside it). East: x = 256 - d, y = t; west: x = d, y = t; north: y = 256 - d, x = t;
    /// south: y = d, x = t.</para>
    /// </summary>
    public static class LabEdgeKit
    {
        public const string StraightBox = "edge-kit/straight-box", OnBoundaryBox = "edge-kit/on-boundary-box", Bar = "edge-kit/bar", CornerBox = "edge-kit/corner-box", Megaprim = "edge-kit/four-way-megaprim",
            TallPrim = "edge-kit/four-way-tall-prim", LinksetNeighbour = "edge-kit/linkset-into-neighbour", LinksetThird = "edge-kit/linkset-into-three", AltitudeBelow = "edge-kit/altitude-255.5",
            AltitudeAbove = "edge-kit/altitude-256.5", WaterSeamBox = "edge-kit/water-seam-box", PhysicalPrim = "edge-kit/physical-prim", PhantomPrim = "edge-kit/phantom-prim", Column = "edge-kit/column-of-60";

        /// <summary>The lanes along a boundary (t, in metres) the items use.</summary>
        public const float StraightT = 20f, LinksetT = 80f, BarT = 128f, AltitudeBelowT = 136f, AltitudeAboveT = 148f, PhysicalT = 172f, PhantomT = 190f, OnBoundaryT = 236f;

        /// <summary>The size of a box of the straight crossings and the corners.</summary>
        public const float BoxSize = 20f;

        /// <summary>The altitude prims' heights above the owner's lowest ground under them, in metres.</summary>
        public const float AltitudeA = 255.5f, AltitudeB = 256.5f;

        /// <summary>The boxes of the column and their arrangement: 6 along the boundary, 10 high.</summary>
        public const int ColumnAlong = 6, ColumnHigh = 10;

        /// <summary>The region-local position for a depth and a distance along a side.</summary>
        public static (float X, float Y) Local(LabSide side, float depth, float t)
        {
            switch (side)
            {
                case LabSide.East: return (256f - depth, t);
                case LabSide.West: return (depth, t);
                case LabSide.North: return (t, 256f - depth);
                default: return (t, depth);
            }
        }

        /// <summary>The depth of the "centred exactly on the boundary" prim: the largest coordinate the owner stores (255.999) on the east and north sides, 0.0 on the west and south.</summary>
        public static float OnBoundaryDepth(LabSide side)
        {
            return side == LabSide.East || side == LabSide.North ? 0.001f : 0f;
        }

        public static void Build(LabBuilder lab, Func<LabRegion, float[,]> heightsOf)
        {
            LabRegion owner = lab.Region;
            foreach (LabSide side in LabSides.All)
            {
                LabRegion neighbour = LabWorld.Neighbour(owner, side);
                if (neighbour == null)
                    continue;
                float[,] theirs = heightsOf(neighbour);

                StraightCrossings(lab, side, neighbour, theirs);
                LinksetInto(lab, side, neighbour);
                Altitudes(lab, side, neighbour, theirs);
                PhysicalAndPhantom(lab, side, neighbour);
            }

            foreach (LabSide sx in new[] { LabSide.East, LabSide.West })
                foreach (LabSide sy in new[] { LabSide.North, LabSide.South })
                    Corner(lab, sx, sy);

            WaterSeam(lab, heightsOf);
            ColumnOf60(lab);
        }

        private static string SideName(LabSide side) { return side.ToString().ToLowerInvariant(); }

        private static (string, object)[] Facts(LabBuilder lab, LabSide side, LabRegion neighbour, float[,] theirs, float x, float y, params (string, object)[] more)
        {
            // Where the neighbour's samples are for the same stretch of the boundary: its row or column along the shared edge.
            (float nx, float ny) = Across(side, x, y);
            List<(string, object)> facts = new List<(string, object)>
            {
                ("side", SideName(side)),
                ("neighbour", neighbour.Hex),
                ("ownerGround", Math.Round(lab.Ground(x, y), 3)),
                ("neighbourGroundAtEdge", Math.Round(LabTerrain.GroundAt(theirs, nx, ny), 3)),
            };
            facts.AddRange(more);
            return facts.ToArray();
        }

        // The sample of the neighbour on the other side of the boundary from a point of the owner: its nearest edge sample, at the same distance along the boundary.
        private static (float X, float Y) Across(LabSide side, float x, float y)
        {
            switch (side)
            {
                case LabSide.East: return (0f, y);
                case LabSide.West: return (255f, y);
                case LabSide.North: return (x, 0f);
                default: return (x, 255f);
            }
        }

        // ---- items 1: straight crossings ------------------------------------------------------------------

        private static void StraightCrossings(LabBuilder lab, LabSide side, LabRegion neighbour, float[,] theirs)
        {
            (float x, float y) = Local(side, 1f, StraightT);
            lab.BoxOnGround(StraightBox, "Edge box " + SideName(side) + " 1 m inside", x, y, new Vector3(BoxSize, BoxSize, BoxSize), 0f, 0.9f, 0.45f, 0.2f, true,
                Facts(lab, side, neighbour, theirs, x, y, ("depthInside", 1.0)));

            float onBoundary = OnBoundaryDepth(side);
            (float bx, float by) = Local(side, onBoundary, OnBoundaryT);
            lab.BoxOnGround(OnBoundaryBox, "Edge box " + SideName(side) + " on the boundary", bx, by, new Vector3(BoxSize, BoxSize, BoxSize), 0f, 0.2f, 0.7f, 0.9f, true,
                Facts(lab, side, neighbour, theirs, bx, by, ("ownerCoordinate", side == LabSide.East || side == LabSide.North ? "255.999" : "0.0")));

            (float rx, float ry) = Local(side, 0.5f, BarT);
            Vector3 size = side == LabSide.East || side == LabSide.West ? new Vector3(1.5f, 200f, 1.5f) : new Vector3(200f, 1.5f, 1.5f);
            lab.BoxOnGround(Bar, "Edge bar " + SideName(side), rx, ry, size, 0.25f, 0.8f, 0.2f, 0.7f, true,
                Facts(lab, side, neighbour, theirs, rx, ry, ("depthInside", 0.5), ("length", 200.0)));
        }

        // ---- item 3: linksets -----------------------------------------------------------------------------

        private static void LinksetInto(LabBuilder lab, LabSide side, LabRegion neighbour)
        {
            // A root of half a metre 2 m inside, and three children 4 m on a side whose centres are 12, 25 and 40 m beyond the boundary: the root is in the owner and every child is in the neighbour.
            (float x, float y) = Local(side, 2f, LinksetT);
            float z = (float)lab.Ground(x, y) + 0.25f;
            SceneObjectGroup root = lab.Put(LinksetNeighbour, "Edge linkset " + SideName(side), RegionBuilder.Box(), new Vector3(0.5f, 0.5f, 0.5f), new Vector3(x, y, z), true,
                ("side", SideName(side)), ("neighbour", neighbour.Hex), ("children", 3), ("childDepths", "-12, -25, -40"));
            RegionBuilder.Colour(root.RootPart, 1f, 0.4f, 0.1f);
            foreach (float depth in new[] { -12f, -25f, -40f })
            {
                (float cx, float cy) = Local(side, depth, LinksetT);
                SceneObjectPart child = lab.Builder.Link(root, "Child " + Math.Abs(depth), RegionBuilder.Box(), new Vector3(4f, 4f, 4f), new Vector3(cx, cy, z + 2f));
                RegionBuilder.Colour(child, 1f, 0.6f, 0.2f);
            }
        }

        // ---- item 5: altitude across a seam ---------------------------------------------------------------

        private static void Altitudes(LabBuilder lab, LabSide side, LabRegion neighbour, float[,] theirs)
        {
            foreach ((string feature, float t, float above) in new[] { (AltitudeBelow, AltitudeBelowT, AltitudeA), (AltitudeAbove, AltitudeAboveT, AltitudeB) })
            {
                (float x, float y) = Local(side, 1f, t);
                // The footprint of the 6 m box, the part of it inside the owner.
                double lowest = side == LabSide.East || side == LabSide.West
                    ? (side == LabSide.East ? LabTerrain.LowestIn(lab.Heights, x - 3, 255, y - 3, y + 3) : LabTerrain.LowestIn(lab.Heights, 0, x + 3, y - 3, y + 3))
                    : (side == LabSide.North ? LabTerrain.LowestIn(lab.Heights, x - 3, x + 3, y - 3, 255) : LabTerrain.LowestIn(lab.Heights, x - 3, x + 3, 0, y + 3));
                (float nx, float ny) = Across(side, x, y);
                double neighbourLowest = side == LabSide.East || side == LabSide.West
                    ? LabTerrain.LowestIn(theirs, side == LabSide.East ? 0 : 255 - 3, side == LabSide.East ? 3 : 255, y - 3, y + 3)
                    : LabTerrain.LowestIn(theirs, x - 3, x + 3, side == LabSide.North ? 0 : 255 - 3, side == LabSide.North ? 3 : 255);
                float z = (float)lowest + above;
                SceneObjectGroup prim = lab.Put(feature, "Edge altitude " + above.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " " + SideName(side), RegionBuilder.Box(), new Vector3(6f, 6f, 6f), new Vector3(x, y, z), true,
                    ("side", SideName(side)), ("neighbour", neighbour.Hex), ("aboveOwnersLowestGround", above), ("ownerLowestGround", Math.Round(lowest, 3)),
                    ("neighbourLowestGroundAcross", Math.Round(neighbourLowest, 3)), ("neighbourGroundAtEdge", Math.Round(LabTerrain.GroundAt(theirs, nx, ny), 3)),
                    ("neighbourMinusOwner", Math.Round(neighbourLowest - lowest, 3)));
                RegionBuilder.Colour(prim.RootPart, 0.7f, 0.3f, 0.9f);
            }
        }

        // ---- item 8: excluded kinds ----------------------------------------------------------------------

        // The physical box is deliberately not at rest: it stands 1 m inside the boundary on the owner's ground and reaches 1 m over it, where the neighbour's ground differs (item 4), so the physics
        // pushes it across and back again for as long as the region runs. That is what the item is for (a physical object at an edge); a box that could never move would test nothing. The manifest says so
        // ("mayMove"), and a count of what a region stores must not expect the box in any one region: the container tests count it lab-wide.
        private static void PhysicalAndPhantom(LabBuilder lab, LabSide side, LabRegion neighbour)
        {
            (float px, float py) = Local(side, 1f, PhysicalT);
            SceneObjectGroup physical = lab.BoxOnGround(PhysicalPrim, "Edge physical " + SideName(side), px, py, new Vector3(4f, 4f, 4f), 1f, 0.2f, 0.9f, 0.4f, true,
                ("side", SideName(side)), ("neighbour", neighbour.Hex), ("physical", true), ("mayMove", true));
            RegionBuilder.Physical(physical);

            (float hx, float hy) = Local(side, 1f, PhantomT);
            SceneObjectGroup phantom = lab.BoxOnGround(PhantomPrim, "Edge phantom " + SideName(side), hx, hy, new Vector3(6f, 6f, 6f), 0f, 0.4f, 0.9f, 0.9f, true,
                ("side", SideName(side)), ("neighbour", neighbour.Hex), ("phantom", true));
            RegionBuilder.Phantom(phantom);
        }

        // ---- item 2: corners -------------------------------------------------------------------------------

        /// <summary>The lab regions that share the corner of <paramref name="region"/> on the sides <paramref name="sx"/> and <paramref name="sy"/>: the east or west neighbour, the north or south one and the diagonal one, those that exist.</summary>
        public static IReadOnlyList<LabRegion> CornerNeighbours(LabRegion region, LabSide sx, LabSide sy)
        {
            return new[]
            {
                LabWorld.At(region.CellX + LabSides.Dx(sx), region.CellY),
                LabWorld.At(region.CellX, region.CellY + LabSides.Dy(sy)),
                LabWorld.At(region.CellX + LabSides.Dx(sx), region.CellY + LabSides.Dy(sy)),
            }.Where(r => r != null).ToArray();
        }

        private static void Corner(LabBuilder lab, LabSide sx, LabSide sy)
        {
            LabRegion owner = lab.Region;
            IReadOnlyList<LabRegion> sharing = CornerNeighbours(owner, sx, sy);
            if (sharing.Count == 0)
                return;

            string corner = SideName(sy) + "-" + SideName(sx);
            string sharedWith = string.Join(",", sharing.Select(r => r.Hex));
            float cx = sx == LabSide.East ? 255f : 1f, cy = sy == LabSide.North ? 255f : 1f;
            lab.BoxOnGround(CornerBox, "Corner box " + corner, cx, cy, new Vector3(BoxSize, BoxSize, BoxSize), 0f, 0.95f, 0.8f, 0.1f, true,
                ("corner", corner), ("sharedWith", sharedWith), ("regionsAtCorner", sharing.Count + 1));

            if (sharing.Count >= 2)
            {
                // A linkset whose root is 16 m inside the corner and whose children reach into each of the other regions of the corner.
                float rx = sx == LabSide.East ? 240f : 16f, ry = sy == LabSide.North ? 240f : 16f;
                float z = (float)lab.Ground(rx, ry) + 0.25f;
                SceneObjectGroup root = lab.Put(LinksetThird, "Corner linkset " + corner, RegionBuilder.Box(), new Vector3(0.5f, 0.5f, 0.5f), new Vector3(rx, ry, z), true,
                    ("corner", corner), ("sharedWith", sharedWith), ("children", sharing.Count));
                RegionBuilder.Colour(root.RootPart, 0.1f, 0.9f, 0.5f);
                float outX = sx == LabSide.East ? 270f : -14f, outY = sy == LabSide.North ? 270f : -14f;
                List<(float, float)> places = new List<(float, float)>();
                if (LabWorld.At(owner.CellX + LabSides.Dx(sx), owner.CellY) != null) places.Add((outX, ry));
                if (LabWorld.At(owner.CellX, owner.CellY + LabSides.Dy(sy)) != null) places.Add((rx, outY));
                if (LabWorld.At(owner.CellX + LabSides.Dx(sx), owner.CellY + LabSides.Dy(sy)) != null) places.Add((outX, outY));
                int n = 0;
                foreach ((float x, float y) in places)
                {
                    SceneObjectPart child = lab.Builder.Link(root, "Child " + (++n), RegionBuilder.Box(), new Vector3(4f, 4f, 4f), new Vector3(x, y, z + 2f));
                    RegionBuilder.Colour(child, 0.3f, 1f, 0.6f);
                }
            }

            // A four-way corner (the owner and three others): the NE corner of the region at the south-west of the four gets the megaprim and the tall slender prim.
            if (sharing.Count == 3 && sx == LabSide.East && sy == LabSide.North)
            {
                float gz = (float)lab.Ground(246f, 246f);
                SceneObjectGroup mega = lab.Put(Megaprim, "Four-way megaprim", RegionBuilder.Box(), new Vector3(256f, 256f, 256f), new Vector3(246f, 246f, gz + 128f), true,
                    ("corner", corner), ("sharedWith", sharedWith), ("centredInsideCorner", 10.0), ("ground", Math.Round(gz, 3)));
                RegionBuilder.Colour(mega.RootPart, 0.6f, 0.6f, 0.9f, 0.5f);

                float tz = (float)lab.Ground(255.999, 255.999);
                SceneObjectGroup tall = lab.Put(TallPrim, "Four-way tall prim", RegionBuilder.Cylinder(), new Vector3(1f, 1f, 80f), new Vector3(255.999f, 255.999f, tz + 40f), true,
                    ("corner", corner), ("sharedWith", sharedWith), ("height", 80.0), ("ground", Math.Round(tz, 3)));
                RegionBuilder.Colour(tall.RootPart, 1f, 0.2f, 0.2f);
            }
        }

        // ---- item 6: water across a seam ---------------------------------------------------------------------

        private static void WaterSeam(LabBuilder lab, Func<LabRegion, float[,]> heightsOf)
        {
            LabRegion owner = lab.Region;
            // The two regions with different water heights are 05 (20 m) and 09 (30 m); each owns one box.
            if (owner.Number != 0x05 && owner.Number != 0x09)
                return;

            LabSide side = owner.Number == 0x05 ? LabSide.East : LabSide.West;
            LabRegion neighbour = LabWorld.Neighbour(owner, side);
            float t = owner.Number == 0x05 ? 232f : 190f;
            (float x, float y) = Local(side, 1f, t);
            float[,] theirs = heightsOf(neighbour);
            (float nx, float ny) = Across(side, x, y);
            // The neighbour's ground 3 m beyond its edge, where the box reaches.
            double theirGround = LabTerrain.GroundAt(theirs, side == LabSide.East ? 3.0 : 252.0, ny);
            SceneObjectGroup box = lab.BoxOnGround(WaterSeamBox, "Water seam box " + owner.Hex, x, y, new Vector3(BoxSize, BoxSize, BoxSize), 0f, 0.2f, 0.4f, 0.9f, true,
                ("side", SideName(side)), ("neighbour", neighbour.Hex), ("ownerGround", Math.Round(lab.Ground(x, y), 3)), ("ownerWater", LabTerrain.WaterOf(owner)),
                ("neighbourGround3mIn", Math.Round(theirGround, 3)), ("neighbourWater", LabTerrain.WaterOf(neighbour)),
                ("ownerCentreIsDry", lab.Ground(x, y) > LabTerrain.WaterOf(owner)), ("neighbourEdgeIsWet", theirGround < LabTerrain.WaterOf(neighbour)));
        }

        // ---- item 9: many at once -----------------------------------------------------------------------------

        private static void ColumnOf60(LabBuilder lab)
        {
            // Owned by 04, along its east boundary with 05: 6 along the boundary (10 m apart from t = 196) and 10 stacked (10 m apart from the ground), each 10 m on a side, centred 1 m inside, so each reaches 4 m into 05.
            if (lab.Region.Number != 0x04)
                return;

            for (int i = 0; i < ColumnAlong; i++)
                for (int k = 0; k < ColumnHigh; k++)
                {
                    float y = 196f + 10f * i, x = 255f;
                    float z = (float)lab.Ground(x, y) + 5f + 10f * k;
                    SceneObjectGroup box = lab.Put(Column, "Column box " + (i + 1) + "." + (k + 1), RegionBuilder.Box(), new Vector3(10f, 10f, 10f), new Vector3(x, y, z), true,
                        ("side", "east"), ("neighbour", "05"), ("row", i + 1), ("level", k + 1));
                    float shade = 0.4f + 0.05f * k;
                    RegionBuilder.Colour(box.RootPart, shade, shade, shade + 0.1f);
                }
        }
    }
}
