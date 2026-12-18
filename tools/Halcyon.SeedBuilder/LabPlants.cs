using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// The Linden plants (brief 107): the simulator's tree and grass objects. A plant is one prim whose shape has <see cref="PCode"/> <c>Tree</c> (255, the old tree), <c>NewTree</c> (111) or <c>Grass</c> (95) and whose
    /// <c>State</c> byte is the species (<c>Tree</c> for both tree codes, <c>Grass</c> for grass: the enumerations of the libraries the simulator uses). The simulator makes one phantom when a viewer rezzes it
    /// (<c>VegetationModule</c>), a tree's size is a default of 4 m (a cypress 10 m tall), and a plant is never a child of a linkset: all stored here as the module stores them. The simulator's own map-tile rule (<c>Scene.MarkMapTileTainted</c>)
    /// leaves plants out.
    /// <para><b>The grove</b>: one of every species, at two scales, spread over the ground classes; and one on the highest ground, on the water line and in the pond.
    /// <b>The edges</b>: on every side that has a neighbour (every side, for an isolated region), centred 1, 5 and 20 m inside at two scales, centred on the boundary, and a row along the boundary, and at every corner shared with another region.</para>
    /// <para><b>Which tree code.</b> Every tree is <c>Tree</c> (255), the code viewers draw. Viewers draw nothing for <c>NewTree</c> (111): Firestorm's <c>LLViewerObject::createObject</c> makes no object for
    /// <c>LL_PCODE_TREE_NEW</c> (the case returns NULL), and the simulator sends the code as stored. So <c>NewTree</c> is only in two trees at known places in region 02 (<see cref="BuildNotDrawn"/>), for a map
    /// renderer to show it leaves them out.</para>
    /// </summary>
    public static class LabPlants
    {
        public const string Grove = "plants/grove", GroveHighest = "plants/grove-highest", GroveWaterLine = "plants/grove-water-line", GrovePond = "plants/grove-pond", EdgeInside = "plants/edge-inside", EdgeBoundary = "plants/edge-on-boundary",
            EdgeRow = "plants/edge-row", ParcelBoundary = "plants/parcel-boundary", EdgeCorner = "plants/edge-corner", EdgeCornerExact = "plants/edge-corner-exact", NotDrawn = "plants/not-drawn";

        /// <summary>The scale of a large plant, as many times the default.</summary>
        public const float LargeFactor = 3f;

        /// <summary>Every tree species and every grass type the simulator defines, from the enumerations.</summary>
        public static readonly Tree[] TreeSpecies = Enum.GetValues<Tree>();
        public static readonly Grass[] GrassSpecies = Enum.GetValues<Grass>();

        /// <summary>The default scale a plant is made with: 4 m, a cypress 4 by 4 by 10; grass 1 m.</summary>
        public static Vector3 DefaultScale(PCode code, byte species)
        {
            if (code == PCode.Grass)
                return new Vector3(1f, 1f, 1f);
            return species == (byte)Tree.Cypress1 || species == (byte)Tree.Cypress2 ? new Vector3(4f, 4f, 10f) : new Vector3(4f, 4f, 4f);
        }

        /// <summary>A plant shape, as the vegetation module makes one.</summary>
        public static PrimitiveBaseShape Shape(PCode code, byte species, Vector3 scale)
        {
            PrimitiveBaseShape shape = new PrimitiveBaseShape();
            shape.PathCurve = 16;
            shape.PathEnd = 49900;
            shape.PCode = (byte)code;
            shape.Scale = scale;
            shape.State = species;
            return shape;
        }

        /// <summary>The name of a species, for the manifest.</summary>
        public static string SpeciesName(PCode code, byte species)
        {
            return code == PCode.Grass ? ((Grass)species).ToString() : ((Tree)species).ToString();
        }

        /// <summary>Places one plant (not cited here: the caller cites it).</summary>
        public static SceneObjectGroup Place(LabBuilder lab, string feature, PCode code, byte species, bool large, float x, float y, string note, bool crossing, params (string Name, object Value)[] facts)
        {
            Vector3 scale = DefaultScale(code, species);
            if (large)
                scale = new Vector3(scale.X * LargeFactor, scale.Y * LargeFactor, scale.Z * LargeFactor);
            float ground = (float)lab.Ground(x, y);
            string kind = code == PCode.Grass ? "Grass" : code == PCode.NewTree ? "Tree (code 111, not drawn)" : "Tree";
            SceneObjectGroup plant = lab.Put(feature, kind + " " + SpeciesName(code, species) + (large ? " large" : "") + (note.Length > 0 ? " " + note : ""), Shape(code, species, scale), scale, new Vector3(x, y, ground), crossing,
                new[] { ("plant", (object)kind), ("pcode", (object)(int)code), ("species", (object)SpeciesName(code, species)), ("state", (object)(int)species), ("large", (object)large), ("ground", (object)Math.Round(ground, 3)) }.Concat(facts).ToArray());
            RegionBuilder.Phantom(plant);
            return plant;
        }

        // ---- the grove -----------------------------------------------------------------------------------

        private static readonly GroundClass[] Spread = { GroundClass.Land, GroundClass.Slope, GroundClass.Beach, GroundClass.ShallowWater };

        public static void BuildGrove(LabBuilder lab)
        {
            double water = LabTerrain.WaterOf(lab.Region);
            Dictionary<GroundClass, List<(int X, int Y)>> sites = Sites(lab, water);
            Dictionary<GroundClass, int> used = new Dictionary<GroundClass, int>();

            (int X, int Y) Next(GroundClass c)
            {
                used.TryGetValue(c, out int n);
                used[c] = n + 1;
                List<(int X, int Y)> list = sites[c];
                if (list.Count == 0)
                    throw new InvalidOperationException("no " + c + " ground in " + lab.Region.Name);
                return list[n % list.Count];
            }

            int count = 0;
            foreach (Tree tree in TreeSpecies)
                foreach (bool large in new[] { false, true })
                {
                    GroundClass c = Spread[count++ % Spread.Length];
                    (int x, int y) = Next(c);
                    Place(lab, Grove, PCode.Tree, (byte)tree, large, x, y, "", false, ("groundClass", c.ToString()));
                }

            foreach (Grass grass in GrassSpecies)
                foreach (bool large in new[] { false, true })
                {
                    GroundClass c = Spread[count++ % Spread.Length];
                    (int x, int y) = Next(c);
                    Place(lab, Grove, PCode.Grass, (byte)grass, large, x, y, "", false, ("groundClass", c.ToString()));
                }

            (int hx, int hy) = Next(GroundClass.Highest);
            Place(lab, GroveHighest, PCode.Tree, (byte)Tree.Oak, true, hx, hy, "on the highest ground", false, ("groundClass", GroundClass.Highest.ToString()));
            (int wx, int wy) = Next(GroundClass.WaterLine);
            Place(lab, GroveWaterLine, PCode.Tree, (byte)Tree.Palm1, false, wx, wy, "on the water line", false, ("groundClass", GroundClass.WaterLine.ToString()), ("water", water));
            (int px, int py) = Next(GroundClass.Pond);
            Place(lab, GrovePond, PCode.Tree, (byte)Tree.Kelp1, false, px, py, "in the pond", false, ("groundClass", GroundClass.Pond.ToString()), ("water", water));
        }

        private static bool Clear(double x, double y)
        {
            foreach ((double x0, double x1, double y0, double y1) in LabScene.Footprints)
                if (x >= x0 && x <= x1 && y >= y0 && y <= y1)
                    return false;
            return true;
        }

        // The candidate sites of each class: the interior of the region, on a 4 m grid, kept clear of the scene's footprints and at least 5 m from each other.
        private static Dictionary<GroundClass, List<(int X, int Y)>> Sites(LabBuilder lab, double water)
        {
            Dictionary<GroundClass, List<(int X, int Y)>> sites = Enum.GetValues<GroundClass>().ToDictionary(c => c, c => new List<(int X, int Y)>());
            double highest = double.MinValue;
            (int, int) highestAt = (0, 0);
            for (int x = 28; x <= 228; x += 4)
                for (int y = 28; y <= 228; y += 4)
                {
                    double g = lab.Heights[x, y];
                    if (g > highest) { highest = g; highestAt = (x, y); }
                    if (!Clear(x, y))
                        continue;
                    double slope = LabTerrain.SlopeAt(lab.Heights, x, y);
                    GroundClass? c = null;
                    if (Math.Abs(g - water) < 0.12) c = GroundClass.WaterLine;
                    else if (g < water - 8) c = GroundClass.Pond;
                    else if (g >= water - 3 && g <= water - 0.3) c = GroundClass.ShallowWater;
                    else if (g >= water + 0.3 && g <= water + 3 && slope > 0.01) c = GroundClass.Beach;
                    else if (slope >= 0.2 && slope <= 0.5 && g > water + 3) c = GroundClass.Slope;
                    else if (slope < 0.02 && g > water + 1.5) c = GroundClass.Land;
                    if (c.HasValue)
                        sites[c.Value].Add((x, y));
                }

            sites[GroundClass.Highest].Add(highestAt);

            // The water line is rarely on a grid point: search the samples for the ones within 0.12 m of the water height.
            if (sites[GroundClass.WaterLine].Count == 0)
            {
                for (int x = 28; x <= 228 && sites[GroundClass.WaterLine].Count < 4; x++)
                    for (int y = 28; y <= 228 && sites[GroundClass.WaterLine].Count < 4; y++)
                        if (Clear(x, y) && Math.Abs(lab.Heights[x, y] - water) < 0.12)
                            sites[GroundClass.WaterLine].Add((x, y));
            }

            return sites.ToDictionary(p => p.Key, p => Spaced(p.Value));
        }

        private static List<(int X, int Y)> Spaced(List<(int X, int Y)> all)
        {
            List<(int X, int Y)> kept = new List<(int X, int Y)>();
            foreach ((int x, int y) in all)
                if (kept.All(k => (k.X - x) * (k.X - x) + (k.Y - y) * (k.Y - y) >= 25))
                    kept.Add((x, y));
            return kept;
        }

        // ---- the edges -----------------------------------------------------------------------------------

        public static void BuildEdges(LabBuilder lab)
        {
            LabRegion region = lab.Region;
            int index = 0;
            foreach (LabSide side in LabSides.All)
            {
                bool neighbourExists = LabWorld.Neighbour(region, side) != null;
                if (region.Group == LabGroup.Block && !neighbourExists)
                    continue;
                string neighbour = neighbourExists ? LabWorld.Neighbour(region, side).Hex : "none";
                string sideName = side.ToString().ToLowerInvariant();

                // Centred 1, 5 and 20 m inside, at the default scale and at the large one (12 m: it reaches over the boundary from 1 m and 5 m inside, and not from 20).
                float t = 12f;
                foreach (float depth in new[] { 1f, 5f, 20f })
                    foreach (bool large in new[] { false, true })
                    {
                        (float x, float y) = LabEdgeKit.Local(side, depth, t);
                        Place(lab, EdgeInside, PCode.Tree, (byte)TreeSpecies[index++ % TreeSpecies.Length], large, x, y, depth.ToString("0", CultureInfo.InvariantCulture) + " m inside " + sideName, true,
                            ("side", sideName), ("neighbour", neighbour), ("depthInside", (double)depth));
                        t += 12f;
                    }

                // Centred exactly on the boundary as the owner stores it (255.999 on the east and north sides, 0.0 on the west and south), a tree and a grass, large.
                foreach (PCode code in new[] { PCode.Tree, PCode.Grass })
                {
                    float onBoundary = LabEdgeKit.OnBoundaryDepth(side);
                    (float x, float y) = LabEdgeKit.Local(side, onBoundary, t);
                    byte species = code == PCode.Grass ? (byte)GrassSpecies[index % GrassSpecies.Length] : (byte)TreeSpecies[index % TreeSpecies.Length];
                    index++;
                    Place(lab, EdgeBoundary, code, species, true, x, y, "on the boundary " + sideName, true, ("side", sideName), ("neighbour", neighbour),
                        ("ownerCoordinate", side == LabSide.East || side == LabSide.North ? "255.999" : "0.0"));
                    t += 12f;
                }

                // A row along the boundary: twelve large trees 0.5 m inside, 16 m apart.
                for (int i = 0; i < 12; i++)
                {
                    (float x, float y) = LabEdgeKit.Local(side, 0.5f, 40f + 16f * i);
                    Place(lab, EdgeRow, PCode.Tree, (byte)TreeSpecies[index++ % TreeSpecies.Length], true, x, y, "row " + sideName + " " + (i + 1), true, ("side", sideName), ("neighbour", neighbour), ("depthInside", 0.5));
                }
            }

            foreach (LabSide sx in new[] { LabSide.East, LabSide.West })
                foreach (LabSide sy in new[] { LabSide.North, LabSide.South })
                {
                    IReadOnlyList<LabRegion> sharing = LabEdgeKit.CornerNeighbours(region, sx, sy);
                    if (region.Group == LabGroup.Block && sharing.Count == 0)
                        continue;
                    string corner = sy.ToString().ToLowerInvariant() + "-" + sx.ToString().ToLowerInvariant();
                    string sharedWith = string.Join(",", sharing.Select(r => r.Hex));
                    float cx = sx == LabSide.East ? 255f : 1f, cy = sy == LabSide.North ? 255f : 1f;
                    Place(lab, EdgeCorner, PCode.Tree, (byte)TreeSpecies[index++ % TreeSpecies.Length], true, cx, cy, "at the " + corner + " corner", true, ("corner", corner), ("sharedWith", sharedWith));
                    float ex = sx == LabSide.East ? 255.999f : 0f, ey = sy == LabSide.North ? 255.999f : 0f;
                    Place(lab, EdgeCornerExact, PCode.Tree, (byte)TreeSpecies[index++ % TreeSpecies.Length], true, ex, ey, "exactly at the " + corner + " corner", true, ("corner", corner), ("sharedWith", sharedWith));
                }
        }

        /// <summary>
        /// For the parcel regions (07, 08): plants centred exactly on the lines that split the region into the quadrants the parcels will be (x = 128 and y = 128), on each half of each line (so on the boundary of
        /// every pair of parcels that differ in their environments), one large tree each.
        /// </summary>
        public static void BuildParcelBoundaries(LabBuilder lab)
        {
            (float x, float y, string line)[] places = { (128f, 190f, "x = 128, north"), (128f, 60f, "x = 128, south"), (60f, 128f, "y = 128, west"), (200f, 128f, "y = 128, east") };
            int i = 0;
            foreach ((float x, float y, string line) in places)
                Place(lab, ParcelBoundary, PCode.Tree, (byte)TreeSpecies[i++ % TreeSpecies.Length], true, x, y, "on the parcel boundary " + line, false, ("line", line));
        }

        /// <summary>The two trees of the code viewers do not draw (<c>NewTree</c>, 111), in region 02 on open level ground at least 30 m from anything else: an oak at the default size and one three times it.</summary>
        public static readonly (float X, float Y, bool Large)[] NotDrawnPlaces = { (140f, 150f, false), (164f, 150f, true) };

        /// <summary>
        /// Region 02's two <c>NewTree</c> (111) oaks, at <see cref="NotDrawnPlaces"/>: viewers make no object for the code, so in-world the places look empty, and a map that follows the viewers leaves them out.
        /// They are the only trees of that code in the lab: every other tree is <c>Tree</c> (255).
        /// </summary>
        public static void BuildNotDrawn(LabBuilder lab)
        {
            int i = 0;
            foreach ((float x, float y, bool large) in NotDrawnPlaces)
                Place(lab, NotDrawn, PCode.NewTree, (byte)Tree.Oak, large, x, y, "sample " + ++i, false, ("drawnByViewers", false),
                    ("why", "viewers make no object for PCode 111 (Firestorm LLViewerObject::createObject: LL_PCODE_TREE_NEW returns NULL)"));
        }

        /// <summary>Every plant in a built region (root part with a plant PCode).</summary>
        public static bool IsPlant(SceneObjectGroup group)
        {
            return group.RootPart.Shape.PCode == (byte)PCode.Grass || group.RootPart.Shape.PCode == (byte)PCode.Tree || group.RootPart.Shape.PCode == (byte)PCode.NewTree;
        }
    }
}
